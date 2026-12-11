using System.Data;
using System.Globalization;
using System.Net.Mail;
using System.Text.Json.Serialization;
using LabSoft.Domain.Entities;
using LabSoft.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace LabSoft.Infrastructure.Registry;

public sealed record StudentRegistryImportResult(int Added, int Updated, int Deactivated);

/// <summary>
/// FullSync treats the file as the complete registry: students missing from it are deactivated
/// (subject to the mass-deactivation guard). AddUpdateOnly adds and updates the students in the
/// file and never deactivates anyone (the Lab Incharge mode, decided by Sunil 2026-12-11).
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<StudentImportMode>))]
public enum StudentImportMode { FullSync, AddUpdateOnly }

public sealed record StudentRegistryRecord(
    string RollNo,
    string Email,
    string FullName,
    string Program,
    string Batch,
    int? Semester);

public sealed record StudentImportRowPreview(
    string RollNo,
    string FullName,
    string Email,
    IReadOnlyList<string> ChangedFields);

/// <summary>
/// What an import would do (preview) or did (apply). Updated counts existing students whose details
/// change or who are reactivated; Unchanged counts existing students the file matches exactly.
/// </summary>
public sealed record StudentRegistryImportPlan(
    StudentImportMode Mode,
    int Rows,
    int Added,
    int Updated,
    int Unchanged,
    int Deactivated,
    int ActiveBefore,
    bool NeedsMassDeactivationApproval,
    IReadOnlyList<StudentImportRowPreview> AddedSample,
    IReadOnlyList<StudentImportRowPreview> UpdatedSample,
    IReadOnlyList<StudentImportRowPreview> DeactivatedSample);

public sealed class StudentRegistryImporter(AppDbContext db)
{
    public const int SampleSize = 25;
    public const int MassDeactivationAbsoluteLimit = 200;

    private const string FileLabel = "Student registry";

    private static readonly string[] RequiredHeaders =
        ["roll_no", "email", "full_name", "program", "batch", "semester"];

    /// <summary>
    /// CLI path (<c>students import --csv</c>): full sync in its own serializable transaction.
    /// </summary>
    public async Task<StudentRegistryImportResult> ImportAsync(
        Stream csvStream,
        CancellationToken cancellationToken = default,
        bool allowMassDeactivation = false)
    {
        var records = await ParseAsync(csvStream, cancellationToken);

        await using var transaction = await db.Database.BeginTransactionAsync(
            IsolationLevel.Serializable,
            cancellationToken);
        var plan = await ApplyAsync(records, StudentImportMode.FullSync, allowMassDeactivation, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new StudentRegistryImportResult(plan.Added, plan.Updated + plan.Unchanged, plan.Deactivated);
    }

    /// <summary>Reads and validates the whole file. Throws with every row problem found.</summary>
    public static async Task<IReadOnlyList<StudentRegistryRecord>> ParseAsync(
        Stream csvStream,
        CancellationToken cancellationToken = default)
    {
        var (csv, rows) = await RegistryCsv.ReadAsync(
            csvStream, FileLabel, RequiredHeaders, [], cancellationToken);
        var records = new List<StudentRegistryRecord>();
        var rollNumbers = new HashSet<string>(StringComparer.Ordinal);
        var emails = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var row in rows)
        {
            var line = row.LineNumber;
            var rollNo = row.Value("roll_no");
            var fullName = row.Value("full_name");
            var program = row.Value("program");
            var batch = row.Value("batch");
            var semesterText = row.Value("semester");
            var rowOk = true;

            if (rollNo.Length != 10 || rollNo.Any(character => character is < '0' or > '9'))
            {
                csv.AddError($"{FileLabel} CSV row {line} has an invalid 10-digit roll_no.");
                rowOk = false;
            }
            else if (!rollNumbers.Add(rollNo))
            {
                csv.AddError($"{FileLabel} CSV contains duplicate roll_no '{rollNo}' (row {line}).");
                rowOk = false;
            }

            if (!TryNormalizeEmail(row.Value("email"), out var email))
            {
                csv.AddError($"{FileLabel} CSV row {line} has an invalid Chitkara email.");
                rowOk = false;
            }
            else if (!emails.Add(email))
            {
                csv.AddError($"{FileLabel} CSV contains duplicate email '{email}' (row {line}).");
                rowOk = false;
            }

            if (string.IsNullOrWhiteSpace(fullName) ||
                string.IsNullOrWhiteSpace(program) ||
                string.IsNullOrWhiteSpace(batch))
            {
                csv.AddError($"{FileLabel} CSV row {line} has a blank required value.");
                rowOk = false;
            }

            int? semester = null;
            if (semesterText.Length > 0)
            {
                if (!int.TryParse(semesterText, NumberStyles.None, CultureInfo.InvariantCulture, out var value) ||
                    value is < 1 or > 12)
                {
                    csv.AddError($"{FileLabel} CSV row {line} has an invalid semester.");
                    rowOk = false;
                }
                else
                {
                    semester = value;
                }
            }

            if (rowOk)
            {
                records.Add(new StudentRegistryRecord(rollNo, email, fullName, program, batch, semester));
            }
        }

        if (csv.ErrorCount > 0)
        {
            throw new StudentRegistryImportException(csv.Errors, csv.ErrorCount);
        }

        if (records.Count == 0)
        {
            throw new StudentRegistryImportException($"{FileLabel} CSV must contain at least one student.");
        }

        return records;
    }

    /// <summary>Dry run: works out what <see cref="ApplyAsync"/> would do. Writes nothing.</summary>
    public async Task<StudentRegistryImportPlan> PreviewAsync(
        IReadOnlyList<StudentRegistryRecord> records,
        StudentImportMode mode,
        CancellationToken cancellationToken = default)
    {
        var students = await db.Students.AsNoTracking().ToListAsync(cancellationToken);
        return Compute(students, records, mode).Plan;
    }

    /// <summary>
    /// Applies the import inside the caller's transaction (the CLI opens a serializable one; web
    /// requests run in the request transaction). A transaction-scoped advisory lock serialises
    /// concurrent imports.
    /// </summary>
    public async Task<StudentRegistryImportPlan> ApplyAsync(
        IReadOnlyList<StudentRegistryRecord> records,
        StudentImportMode mode,
        bool allowMassDeactivation,
        CancellationToken cancellationToken = default)
    {
        if (db.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("Student registry import must run inside a transaction.");
        }

        await db.Database.ExecuteSqlRawAsync(
            "SELECT pg_advisory_xact_lock(hashtextextended('labsoft:student-registry-import', 0))",
            cancellationToken);

        var students = await db.Students.ToListAsync(cancellationToken);
        var computed = Compute(students, records, mode);
        var plan = computed.Plan;

        if (plan.NeedsMassDeactivationApproval && !allowMassDeactivation)
        {
            throw new StudentRegistryImportException(
                $"Import would deactivate {plan.Deactivated} of {plan.ActiveBefore} active students, exceeding the safe limit. " +
                "Pass '--allow-mass-deactivation' to explicitly allow this import.")
            {
                MassDeactivationBlocked = true
            };
        }

        var now = DateTime.UtcNow;
        foreach (var (student, record) in computed.Matched)
        {
            student.Email = record.Email;
            student.FullName = record.FullName;
            student.Program = record.Program;
            student.Batch = record.Batch;
            student.Semester = record.Semester;
            student.IsActive = true;
            student.RegistrySyncedAt = now;
            student.UpdatedAt = now;
        }

        foreach (var record in computed.ToAdd)
        {
            db.Students.Add(new Student
            {
                RollNo = record.RollNo,
                Email = record.Email,
                FullName = record.FullName,
                Program = record.Program,
                Batch = record.Batch,
                Semester = record.Semester,
                IsActive = true,
                RegistrySyncedAt = now,
                UpdatedAt = now
            });
        }

        foreach (var student in computed.ToDeactivate)
        {
            student.IsActive = false;
            student.UpdatedAt = now;
        }

        await db.SaveChangesAsync(cancellationToken);
        return plan;
    }

    public static bool ExceedsMassDeactivationLimit(int deactivated, int activeBefore) =>
        deactivated > activeBefore / 10 || deactivated > MassDeactivationAbsoluteLimit;

    private static ComputedImport Compute(
        IReadOnlyList<Student> students,
        IReadOnlyList<StudentRegistryRecord> imported,
        StudentImportMode mode)
    {
        var existingByRoll = students.ToDictionary(student => student.RollNo, StringComparer.Ordinal);
        var importedRolls = imported.Select(student => student.RollNo).ToHashSet(StringComparer.Ordinal);
        var emailOwners = students
            .GroupBy(student => student.Email, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.OrdinalIgnoreCase);

        var errors = new List<string>();
        var errorCount = 0;
        foreach (var record in imported)
        {
            if (emailOwners.TryGetValue(record.Email, out var owners) &&
                owners.FirstOrDefault(owner => owner.RollNo != record.RollNo) is { } owner)
            {
                errorCount++;
                if (errors.Count < RegistryCsv.MaxReportedErrors)
                {
                    errors.Add($"Email '{record.Email}' is already assigned to roll number '{owner.RollNo}'.");
                }
            }
        }

        if (errorCount > 0)
        {
            throw new StudentRegistryImportException(errors, errorCount);
        }

        var matched = new List<(Student Student, StudentRegistryRecord Record)>();
        var toAdd = new List<StudentRegistryRecord>();
        var addedSample = new List<StudentImportRowPreview>();
        var updatedSample = new List<StudentImportRowPreview>();
        var updated = 0;
        var unchanged = 0;
        foreach (var record in imported)
        {
            if (existingByRoll.TryGetValue(record.RollNo, out var student))
            {
                matched.Add((student, record));
                var changed = ChangedFields(student, record);
                if (changed.Count == 0)
                {
                    unchanged++;
                }
                else
                {
                    updated++;
                    if (updatedSample.Count < SampleSize)
                    {
                        updatedSample.Add(new(record.RollNo, record.FullName, record.Email, changed));
                    }
                }
            }
            else
            {
                toAdd.Add(record);
                if (addedSample.Count < SampleSize)
                {
                    addedSample.Add(new(record.RollNo, record.FullName, record.Email, []));
                }
            }
        }

        var activeBefore = students.Count(student => student.IsActive);
        var toDeactivate = mode == StudentImportMode.FullSync
            ? students.Where(student => student.IsActive && !importedRolls.Contains(student.RollNo))
                .OrderBy(student => student.RollNo, StringComparer.Ordinal)
                .ToList()
            : [];
        var plan = new StudentRegistryImportPlan(
            mode,
            imported.Count,
            toAdd.Count,
            updated,
            unchanged,
            toDeactivate.Count,
            activeBefore,
            ExceedsMassDeactivationLimit(toDeactivate.Count, activeBefore),
            addedSample,
            updatedSample,
            toDeactivate.Take(SampleSize)
                .Select(student => new StudentImportRowPreview(student.RollNo, student.FullName, student.Email, []))
                .ToList());
        return new ComputedImport(plan, matched, toAdd, toDeactivate);
    }

    private static List<string> ChangedFields(Student student, StudentRegistryRecord record)
    {
        var changed = new List<string>();
        if (!student.IsActive)
        {
            changed.Add("reactivated");
        }

        if (!string.Equals(student.Email, record.Email, StringComparison.Ordinal))
        {
            changed.Add("email");
        }

        if (!string.Equals(student.FullName, record.FullName, StringComparison.Ordinal))
        {
            changed.Add("full_name");
        }

        if (!string.Equals(student.Program, record.Program, StringComparison.Ordinal))
        {
            changed.Add("program");
        }

        if (!string.Equals(student.Batch, record.Batch, StringComparison.Ordinal))
        {
            changed.Add("batch");
        }

        if (student.Semester != record.Semester)
        {
            changed.Add("semester");
        }

        return changed;
    }

    private static bool TryNormalizeEmail(string email, out string normalized)
    {
        normalized = string.Empty;
        if (string.IsNullOrWhiteSpace(email))
        {
            return false;
        }

        try
        {
            var address = new MailAddress(email);
            if (!string.Equals(address.Address, email, StringComparison.OrdinalIgnoreCase) ||
                !address.Address.EndsWith("@chitkara.edu.in", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            normalized = address.Address.ToLowerInvariant();
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private sealed record ComputedImport(
        StudentRegistryImportPlan Plan,
        List<(Student Student, StudentRegistryRecord Record)> Matched,
        List<StudentRegistryRecord> ToAdd,
        List<Student> ToDeactivate);
}
