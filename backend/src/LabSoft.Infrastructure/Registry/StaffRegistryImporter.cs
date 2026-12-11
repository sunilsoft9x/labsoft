using System.Net;
using System.Net.Mail;
using System.Text.Json;
using LabSoft.Domain;
using LabSoft.Domain.Entities;
using LabSoft.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace LabSoft.Infrastructure.Registry;

public sealed record StaffRegistryRecord(long Line, string Email, string FullName, string? LabCode, LabRole? Role);

public sealed record StaffImportRowPreview(string Email, string FullName, string? LabCode, string? Role, string Change);

/// <summary>
/// What a staff import would do (preview) or did (apply). The staff import only adds: it creates
/// staff users, updates names, and adds lab roles. It never deactivates staff, removes or changes a
/// role, or grants SuperAdmin or Admin.
/// </summary>
public sealed record StaffRegistryImportPlan(
    int Rows,
    int StaffAdded,
    int StaffUpdated,
    int StaffUnchanged,
    int RolesAdded,
    int RolesUnchanged,
    IReadOnlyList<StaffImportRowPreview> Sample);

public sealed record StaffRegistryImportOutcome(StaffRegistryImportPlan Plan, IReadOnlyList<Guid> AffectedUserIds);

public sealed class StaffRegistryImportException : RegistryImportException
{
    public StaffRegistryImportException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }

    public StaffRegistryImportException(IReadOnlyList<string> errors, int totalErrors)
        : base(errors, totalErrors)
    {
    }
}

/// <summary>Who is importing and where they may assign roles. Null sets mean every lab.</summary>
public sealed record StaffImportActor(
    Guid UserId,
    IReadOnlySet<Guid>? AssignableLabIds,
    IReadOnlySet<Guid>? InchargeAssignableLabIds,
    IPAddress? ClientIp);

public sealed class StaffRegistryImporter(AppDbContext db)
{
    public const int SampleSize = 50;

    private const string FileLabel = "Staff";

    private static readonly string[] RequiredHeaders = ["email", "full_name"];
    private static readonly string[] OptionalHeaders = ["lab_code", "role"];

    public static async Task<IReadOnlyList<StaffRegistryRecord>> ParseAsync(
        Stream csvStream,
        CancellationToken cancellationToken = default)
    {
        var (csv, rows) = await RegistryCsv.ReadAsync(
            csvStream, FileLabel, RequiredHeaders, OptionalHeaders, cancellationToken);
        var records = new List<StaffRegistryRecord>();
        var namesByEmail = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var labAssignments = new HashSet<(string Email, string Lab)>();

        foreach (var row in rows)
        {
            var line = row.LineNumber;
            var fullName = row.Value("full_name");
            var labCode = row.Value("lab_code");
            var roleText = row.Value("role");
            var rowOk = true;

            if (!TryNormalizeChitkaraEmail(row.Value("email"), out var email))
            {
                csv.AddError($"{FileLabel} CSV row {line} needs a valid @chitkara.edu.in email.");
                rowOk = false;
            }

            if (string.IsNullOrWhiteSpace(fullName))
            {
                csv.AddError($"{FileLabel} CSV row {line} has a blank full_name.");
                rowOk = false;
            }

            LabRole? role = null;
            if (labCode.Length > 0 || roleText.Length > 0)
            {
                if (labCode.Length == 0 || roleText.Length == 0)
                {
                    csv.AddError($"{FileLabel} CSV row {line} must give both lab_code and role, or neither.");
                    rowOk = false;
                }
                else if (!Enum.GetNames<LabRole>().Contains(roleText, StringComparer.OrdinalIgnoreCase))
                {
                    csv.AddError(
                        $"{FileLabel} CSV row {line} has role '{roleText}'; use LabIncharge, LabInstructor or LabAttendant.");
                    rowOk = false;
                }
                else
                {
                    role = Enum.Parse<LabRole>(roleText, ignoreCase: true);
                }
            }

            if (rowOk)
            {
                if (namesByEmail.TryGetValue(email, out var otherName) &&
                    !string.Equals(otherName, fullName, StringComparison.Ordinal))
                {
                    csv.AddError($"{FileLabel} CSV row {line} gives '{email}' a different full_name from an earlier row.");
                    rowOk = false;
                }
                else if (role is not null &&
                    !labAssignments.Add((email.ToLowerInvariant(), labCode.ToUpperInvariant())))
                {
                    csv.AddError($"{FileLabel} CSV row {line} repeats lab '{labCode}' for '{email}'.");
                    rowOk = false;
                }
            }

            if (rowOk)
            {
                namesByEmail.TryAdd(email, fullName);
                records.Add(new StaffRegistryRecord(line, email, fullName, role is null ? null : labCode, role));
            }
        }

        if (csv.ErrorCount > 0)
        {
            throw new StaffRegistryImportException(csv.Errors, csv.ErrorCount);
        }

        if (records.Count == 0)
        {
            throw new StaffRegistryImportException($"{FileLabel} CSV must contain at least one staff member.");
        }

        return records;
    }

    public async Task<StaffRegistryImportPlan> PreviewAsync(
        IReadOnlyList<StaffRegistryRecord> records,
        StaffImportActor actor,
        CancellationToken cancellationToken = default) =>
        (await ComputeAsync(records, actor, tracked: false, cancellationToken)).Plan;

    /// <summary>Applies the import inside the caller's (request) transaction and audits every change.</summary>
    public async Task<StaffRegistryImportOutcome> ApplyAsync(
        IReadOnlyList<StaffRegistryRecord> records,
        StaffImportActor actor,
        CancellationToken cancellationToken = default)
    {
        if (db.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("Staff import must run inside a transaction.");
        }

        await db.Database.ExecuteSqlRawAsync(
            "SELECT pg_advisory_xact_lock(hashtextextended('labsoft:staff-registry-import', 0))",
            cancellationToken);

        var computed = await ComputeAsync(records, actor, tracked: true, cancellationToken);
        var now = DateTime.UtcNow;
        var affected = new HashSet<Guid>();

        foreach (var (email, fullName) in computed.NewUsers)
        {
            var user = new StaffUser
            {
                Email = email,
                FullName = fullName,
                IsSuperAdmin = false,
                IsActive = true,
                CreatedAt = now,
                UpdatedAt = now
            };
            db.StaffUsers.Add(user);
            computed.UsersByEmail[email.ToLowerInvariant()] = user;
            Audit(actor, "StaffProvisioned", "staff_users", user.Id, null, new
            {
                user.Email,
                user.FullName,
                user.IsSuperAdmin,
                user.IsActive,
                source = "csv"
            });
        }

        foreach (var (user, fullName) in computed.Renames)
        {
            var before = new { user.FullName, user.IsSuperAdmin, user.IsActive };
            user.FullName = fullName;
            user.UpdatedAt = now;
            affected.Add(user.Id);
            Audit(actor, "StaffUpdated", "staff_users", user.Id, before, new
            {
                user.FullName,
                user.IsSuperAdmin,
                user.IsActive,
                source = "csv"
            });
        }

        foreach (var (email, labId, role) in computed.NewRoles)
        {
            var user = computed.UsersByEmail[email.ToLowerInvariant()];
            db.StaffLabRoles.Add(new StaffLabRole { UserId = user.Id, LabId = labId, Role = role });
            affected.Add(user.Id);
            Audit(actor, "LabStaffUpdated", "staff_lab_roles", user.Id, null, new
            {
                labId,
                userId = user.Id,
                role = role.ToString(),
                overrides = Array.Empty<object>(),
                source = "csv"
            });
        }

        Audit(actor, "StaffCsvImported", "staff_users", null, null, new
        {
            computed.Plan.Rows,
            computed.Plan.StaffAdded,
            computed.Plan.StaffUpdated,
            computed.Plan.RolesAdded
        });

        await db.SaveChangesAsync(cancellationToken);
        return new StaffRegistryImportOutcome(computed.Plan, affected.ToList());
    }

    private void Audit(StaffImportActor actor, string action, string entity, Guid? entityId, object? before, object after) =>
        db.AdminAuditLog.Add(new AdminAuditLogEntry
        {
            ActorId = actor.UserId,
            Action = action,
            Entity = entity,
            EntityId = entityId,
            Before = before is null ? null : JsonSerializer.SerializeToDocument(before),
            After = JsonSerializer.SerializeToDocument(after),
            ClientIp = actor.ClientIp
        });

    private async Task<ComputedStaffImport> ComputeAsync(
        IReadOnlyList<StaffRegistryRecord> records,
        StaffImportActor actor,
        bool tracked,
        CancellationToken cancellationToken)
    {
        var lowerEmails = records.Select(record => record.Email.ToLowerInvariant()).Distinct().ToList();
        var usersQuery = tracked ? db.StaffUsers : db.StaffUsers.AsNoTracking();
        var existingUsers = await usersQuery
            .Where(user => lowerEmails.Contains(user.Email.ToLower()))
            .ToListAsync(cancellationToken);
        var usersByEmail = existingUsers.ToDictionary(user => user.Email.ToLowerInvariant(), StringComparer.Ordinal);

        var labCodes = records.Where(record => record.LabCode is not null)
            .Select(record => record.LabCode!.ToUpperInvariant())
            .Distinct()
            .ToList();
        var labs = await db.Labs.AsNoTracking()
            .Where(lab => labCodes.Contains(lab.Code.ToUpper()))
            .ToListAsync(cancellationToken);
        var labsByCode = labs.ToDictionary(lab => lab.Code.ToUpperInvariant(), StringComparer.Ordinal);
        var labIds = labs.Select(lab => lab.Id).ToList();
        var userIds = existingUsers.Select(user => user.Id).ToList();
        var existingRoles = await db.StaffLabRoles.AsNoTracking()
            .Where(role => labIds.Contains(role.LabId) && userIds.Contains(role.UserId))
            .ToListAsync(cancellationToken);
        var rolesByUserLab = existingRoles.ToDictionary(role => (role.UserId, role.LabId), role => role.Role);

        var errors = new List<string>();
        var errorCount = 0;
        void Error(string message)
        {
            errorCount++;
            if (errors.Count < RegistryCsv.MaxReportedErrors)
            {
                errors.Add(message);
            }
        }

        var sample = new List<StaffImportRowPreview>();
        void Sample(StaffRegistryRecord record, string change)
        {
            if (sample.Count < SampleSize)
            {
                sample.Add(new(record.Email, record.FullName, record.LabCode, record.Role?.ToString(), change));
            }
        }

        var newUsers = new List<(string Email, string FullName)>();
        var renames = new List<(StaffUser User, string FullName)>();
        var newRoles = new List<(string Email, Guid LabId, LabRole Role)>();
        var seenEmails = new HashSet<string>(StringComparer.Ordinal);
        var unchangedUsers = 0;
        var unchangedRoles = 0;

        foreach (var record in records)
        {
            var key = record.Email.ToLowerInvariant();
            usersByEmail.TryGetValue(key, out var existing);
            var firstRowForEmail = seenEmails.Add(key);

            if (existing is not null && !existing.IsActive)
            {
                if (firstRowForEmail)
                {
                    Error($"Row {record.Line}: '{existing.Email}' is a deactivated staff user. Reactivate them on the Staff screen first.");
                }

                continue;
            }

            if (firstRowForEmail)
            {
                if (existing is null)
                {
                    newUsers.Add((record.Email, record.FullName));
                    Sample(record, "new staff");
                }
                else if (!string.Equals(existing.FullName, record.FullName, StringComparison.Ordinal))
                {
                    renames.Add((existing, record.FullName));
                    Sample(record, $"name changes from '{existing.FullName}'");
                }
                else
                {
                    unchangedUsers++;
                }
            }

            if (record.Role is not LabRole role || record.LabCode is null)
            {
                continue;
            }

            if (!labsByCode.TryGetValue(record.LabCode.ToUpperInvariant(), out var lab))
            {
                Error($"Row {record.Line}: no lab has code '{record.LabCode}'.");
                continue;
            }

            if (lab.Status != LabStatus.Active)
            {
                Error($"Row {record.Line}: lab '{lab.Code}' is archived.");
                continue;
            }

            if (actor.AssignableLabIds is not null && !actor.AssignableLabIds.Contains(lab.Id))
            {
                Error($"Row {record.Line}: you cannot assign staff to lab '{lab.Code}'.");
                continue;
            }

            if (role == LabRole.LabIncharge &&
                actor.InchargeAssignableLabIds is not null &&
                !actor.InchargeAssignableLabIds.Contains(lab.Id))
            {
                Error($"Row {record.Line}: you cannot appoint a Lab Incharge in lab '{lab.Code}'.");
                continue;
            }

            if (existing is not null && existing.Id == actor.UserId)
            {
                Error($"Row {record.Line}: you cannot change your own roles.");
                continue;
            }

            if (existing is not null && rolesByUserLab.TryGetValue((existing.Id, lab.Id), out var currentRole))
            {
                if (currentRole == role)
                {
                    unchangedRoles++;
                }
                else
                {
                    Error($"Row {record.Line}: '{existing.Email}' is already {currentRole} in lab '{lab.Code}'. " +
                        "Change roles on the lab's Staff screen.");
                }

                continue;
            }

            newRoles.Add((record.Email, lab.Id, role));
            Sample(record, $"becomes {role} in {lab.Code}");
        }

        if (errorCount > 0)
        {
            throw new StaffRegistryImportException(errors, errorCount);
        }

        var plan = new StaffRegistryImportPlan(
            records.Count,
            newUsers.Count,
            renames.Count,
            unchangedUsers,
            newRoles.Count,
            unchangedRoles,
            sample);
        return new ComputedStaffImport(plan, usersByEmail, newUsers, renames, newRoles);
    }

    /// <summary>Same rule as staff provisioning on /admin: keep the local part, lowercase the domain.</summary>
    public static bool TryNormalizeChitkaraEmail(string? rawEmail, out string normalizedEmail)
    {
        normalizedEmail = string.Empty;
        if (string.IsNullOrWhiteSpace(rawEmail))
        {
            return false;
        }

        var trimmed = rawEmail.Trim();
        try
        {
            var address = new MailAddress(trimmed);
            if (!string.Equals(address.Address, trimmed, StringComparison.OrdinalIgnoreCase) ||
                !address.Address.EndsWith("@chitkara.edu.in", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            var atIndex = address.Address.LastIndexOf('@');
            if (atIndex <= 0)
            {
                return false;
            }

            normalizedEmail = $"{address.Address[..atIndex]}@chitkara.edu.in";
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private sealed record ComputedStaffImport(
        StaffRegistryImportPlan Plan,
        Dictionary<string, StaffUser> UsersByEmail,
        List<(string Email, string FullName)> NewUsers,
        List<(StaffUser User, string FullName)> Renames,
        List<(string Email, Guid LabId, LabRole Role)> NewRoles);
}
