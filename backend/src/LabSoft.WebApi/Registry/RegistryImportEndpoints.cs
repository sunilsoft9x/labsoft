using LabSoft.Application.Authorization;
using LabSoft.Domain;
using LabSoft.Infrastructure.Authorization;
using LabSoft.Infrastructure.Persistence;
using LabSoft.Infrastructure.Registry;
using Microsoft.EntityFrameworkCore;

namespace LabSoft.WebApi.Registry;

/// <summary>
/// Web CSV upload of the student registry and of staff. The CSV travels as text in a JSON body so
/// the usual CSRF and Idempotency-Key handling applies. Every import is previewed first; the apply
/// call re-validates the same file and refuses if the database moved on since the preview.
/// </summary>
public sealed record StudentImportRequest(
    string? Csv,
    string? Mode,
    bool AllowMassDeactivation = false,
    int? ExpectedDeactivated = null,
    string? FileName = null);

public sealed record StaffImportRequest(string? Csv, string? FileName = null);

public sealed record RegistryImportAccessResponse(
    bool CanImportStaff,
    bool CanImportStudents,
    IReadOnlyList<string> StudentModes);

public static class RegistryImportEndpoints
{
    /// <summary>About 50,000 student rows; the nginx body limit is 10 MB.</summary>
    public const int MaxCsvCharacters = 8 * 1024 * 1024;

    public static void MapRegistryImportEndpoints(this WebApplication app)
    {
        app.MapGet("/api/admin/imports/access", GetAccessAsync)
            .RequireAuthorization()
            .WithName("GetRegistryImportAccess");
        app.MapPost("/api/admin/students/import/preview", PreviewStudentsAsync)
            .RequireAuthorization()
            .WithName("PreviewStudentImport");
        app.MapPost("/api/admin/students/import", ApplyStudentsAsync)
            .RequireAuthorization()
            .WithName("ApplyStudentImport");
        app.MapPost("/api/admin/staff/import/preview", PreviewStaffAsync)
            .RequireAuthorization()
            .WithName("PreviewStaffImport");
        app.MapPost("/api/admin/staff/import", ApplyStaffAsync)
            .RequireAuthorization()
            .WithName("ApplyStaffImport");
    }

    private static async Task<IResult> GetAccessAsync(
        ICurrentUser currentUser,
        AppDbContext db,
        CancellationToken cancellationToken)
    {
        if (currentUser.IsStudent || !await db.StaffUsers.AsNoTracking()
                .AnyAsync(staff => staff.Id == currentUser.UserId && staff.IsActive, cancellationToken))
        {
            return TypedResults.Forbid();
        }

        var access = await ImportAccess.ResolveAsync(currentUser, db, cancellationToken);
        return TypedResults.Ok(new RegistryImportAccessResponse(
            access.CanImportStaff,
            access.StudentModes.Count > 0,
            access.StudentModes.Select(mode => mode.ToString()).ToList()));
    }

    private static async Task<IResult> PreviewStudentsAsync(
        StudentImportRequest request,
        ICurrentUser currentUser,
        AppDbContext db,
        CancellationToken cancellationToken)
    {
        var access = await ImportAccess.ResolveAsync(currentUser, db, cancellationToken);
        if (access.StudentModes.Count == 0)
        {
            return TypedResults.Forbid();
        }

        if (!TryResolveMode(request.Mode, access, out var mode, out var modeProblem))
        {
            return modeProblem;
        }

        if (CsvTooLargeOrMissing(request.Csv) is { } csvProblem)
        {
            return csvProblem;
        }

        try
        {
            var records = await StudentRegistryImporter.ParseAsync(CsvStream(request.Csv!), cancellationToken);
            var plan = await new StudentRegistryImporter(db).PreviewAsync(records, mode, cancellationToken);
            return TypedResults.Ok(plan);
        }
        catch (StudentRegistryImportException exception)
        {
            return InvalidCsv(exception);
        }
    }

    private static async Task<IResult> ApplyStudentsAsync(
        StudentImportRequest request,
        ICurrentUser currentUser,
        AppDbContext db,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var access = await ImportAccess.ResolveAsync(currentUser, db, cancellationToken);
        if (access.StudentModes.Count == 0)
        {
            return TypedResults.Forbid();
        }

        if (!TryResolveMode(request.Mode, access, out var mode, out var modeProblem))
        {
            return modeProblem;
        }

        if (CsvTooLargeOrMissing(request.Csv) is { } csvProblem)
        {
            return csvProblem;
        }

        if (mode == StudentImportMode.FullSync && request.ExpectedDeactivated is null)
        {
            return TypedResults.Problem(
                statusCode: StatusCodes.Status400BadRequest,
                title: "preview_required",
                detail: "Preview the file first; a full sync must state how many students the preview said it would deactivate.");
        }

        StudentRegistryImportPlan plan;
        try
        {
            var records = await StudentRegistryImporter.ParseAsync(CsvStream(request.Csv!), cancellationToken);
            plan = await new StudentRegistryImporter(db).ApplyAsync(
                records,
                mode,
                allowMassDeactivation: mode == StudentImportMode.FullSync && request.AllowMassDeactivation,
                cancellationToken);
        }
        catch (StudentRegistryImportException exception) when (exception.MassDeactivationBlocked)
        {
            return TypedResults.Problem(
                statusCode: StatusCodes.Status409Conflict,
                title: "mass_deactivation_needs_approval",
                detail: "This file would deactivate more students than the safe limit (10% of active students or 200). " +
                    "Tick 'Allow mass deactivation' after checking the preview if this is intended.");
        }
        catch (StudentRegistryImportException exception)
        {
            return InvalidCsv(exception);
        }

        if (mode == StudentImportMode.FullSync && plan.Deactivated != request.ExpectedDeactivated)
        {
            // Returning a non-2xx status rolls the request transaction back, so nothing is applied.
            return TypedResults.Problem(
                statusCode: StatusCodes.Status409Conflict,
                title: "registry_changed",
                detail: $"The preview said {request.ExpectedDeactivated} students would be deactivated, but the import now " +
                    $"would deactivate {plan.Deactivated}. Nothing was changed; preview the file again.");
        }

        db.AdminAuditLog.Add(new LabSoft.Domain.Entities.AdminAuditLogEntry
        {
            ActorId = currentUser.UserId,
            Action = "StudentRegistryImported",
            Entity = "students",
            After = System.Text.Json.JsonSerializer.SerializeToDocument(new
            {
                mode = plan.Mode.ToString(),
                fileName = TrimFileName(request.FileName),
                plan.Rows,
                plan.Added,
                plan.Updated,
                plan.Unchanged,
                plan.Deactivated,
                allowMassDeactivation = mode == StudentImportMode.FullSync && request.AllowMassDeactivation
            }),
            ClientIp = httpContext.Connection.RemoteIpAddress
        });
        await db.SaveChangesAsync(cancellationToken);
        return TypedResults.Ok(plan);
    }

    private static async Task<IResult> PreviewStaffAsync(
        StaffImportRequest request,
        ICurrentUser currentUser,
        AppDbContext db,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var access = await ImportAccess.ResolveAsync(currentUser, db, cancellationToken);
        if (!access.CanImportStaff)
        {
            return TypedResults.Forbid();
        }

        if (CsvTooLargeOrMissing(request.Csv) is { } csvProblem)
        {
            return csvProblem;
        }

        try
        {
            var records = await StaffRegistryImporter.ParseAsync(CsvStream(request.Csv!), cancellationToken);
            var plan = await new StaffRegistryImporter(db).PreviewAsync(
                records, access.StaffActor(httpContext), cancellationToken);
            return TypedResults.Ok(plan);
        }
        catch (StaffRegistryImportException exception)
        {
            return InvalidCsv(exception);
        }
    }

    private static async Task<IResult> ApplyStaffAsync(
        StaffImportRequest request,
        ICurrentUser currentUser,
        AppDbContext db,
        PermissionCache permissionCache,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var access = await ImportAccess.ResolveAsync(currentUser, db, cancellationToken);
        if (!access.CanImportStaff)
        {
            return TypedResults.Forbid();
        }

        if (CsvTooLargeOrMissing(request.Csv) is { } csvProblem)
        {
            return csvProblem;
        }

        try
        {
            var records = await StaffRegistryImporter.ParseAsync(CsvStream(request.Csv!), cancellationToken);
            var outcome = await new StaffRegistryImporter(db).ApplyAsync(
                records, access.StaffActor(httpContext), cancellationToken);
            foreach (var userId in outcome.AffectedUserIds)
            {
                permissionCache.InvalidateUser(userId);
            }

            return TypedResults.Ok(outcome.Plan);
        }
        catch (StaffRegistryImportException exception)
        {
            return InvalidCsv(exception);
        }
    }

    private static bool TryResolveMode(
        string? requested,
        ImportAccess access,
        out StudentImportMode mode,
        out IResult problem)
    {
        problem = TypedResults.Empty;
        mode = access.StudentModes[0];
        if (string.IsNullOrWhiteSpace(requested))
        {
            return true;
        }

        if (!Enum.TryParse(requested.Trim(), ignoreCase: false, out mode) || !Enum.IsDefined(mode))
        {
            problem = TypedResults.Problem(
                statusCode: StatusCodes.Status400BadRequest,
                title: "invalid_mode",
                detail: "Mode must be FullSync or AddUpdateOnly.");
            return false;
        }

        if (!access.StudentModes.Contains(mode))
        {
            problem = TypedResults.Forbid();
            return false;
        }

        return true;
    }

    private static IResult? CsvTooLargeOrMissing(string? csv)
    {
        if (string.IsNullOrWhiteSpace(csv))
        {
            return TypedResults.Problem(
                statusCode: StatusCodes.Status400BadRequest,
                title: "invalid_csv",
                detail: "Choose a CSV file to upload.");
        }

        return csv.Length > MaxCsvCharacters
            ? TypedResults.Problem(
                statusCode: StatusCodes.Status413PayloadTooLarge,
                title: "csv_too_large",
                detail: "The CSV file is too large. Split it into smaller files.")
            : null;
    }

    private static MemoryStream CsvStream(string csv) => new(System.Text.Encoding.UTF8.GetBytes(csv));

    private static string? TrimFileName(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return null;
        }

        var name = Path.GetFileName(fileName.Trim());
        return name.Length > 200 ? name[..200] : name;
    }

    private static IResult InvalidCsv(RegistryImportException exception) =>
        TypedResults.Problem(
            statusCode: StatusCodes.Status400BadRequest,
            title: "invalid_csv",
            detail: exception.Message,
            extensions: new Dictionary<string, object?>
            {
                ["problems"] = exception.Errors,
                ["totalProblems"] = exception.TotalErrors
            });
}

/// <summary>
/// Who may import what (Spec 3.2a, decided by Sunil 2026-12-11). Staff: SuperAdmin and Admin.
/// Students: SuperAdmin and Admin run a full sync or add/update; a Lab Incharge of an active lab may
/// only add and update, because students are university-wide and not tied to a lab.
/// </summary>
internal sealed record ImportAccess(Guid UserId, bool CanImportStaff, IReadOnlyList<StudentImportMode> StudentModes)
{
    public static readonly ImportAccess None = new(Guid.Empty, false, []);

    public StaffImportActor StaffActor(HttpContext httpContext) =>
        new(UserId, AssignableLabIds: null, InchargeAssignableLabIds: null, httpContext.Connection.RemoteIpAddress);

    public static async Task<ImportAccess> ResolveAsync(
        ICurrentUser currentUser,
        AppDbContext db,
        CancellationToken cancellationToken)
    {
        if (currentUser.IsStudent)
        {
            return None;
        }

        var staff = await db.StaffUsers.AsNoTracking()
            .Where(user => user.Id == currentUser.UserId && user.IsActive)
            .Select(user => new { user.IsSuperAdmin, user.IsAdmin })
            .SingleOrDefaultAsync(cancellationToken);
        if (staff is null)
        {
            return None;
        }

        if (staff.IsSuperAdmin || staff.IsAdmin)
        {
            return new ImportAccess(
                currentUser.UserId,
                CanImportStaff: true,
                [StudentImportMode.FullSync, StudentImportMode.AddUpdateOnly]);
        }

        var isIncharge = await (
            from role in db.StaffLabRoles.AsNoTracking()
            join lab in db.Labs.AsNoTracking() on role.LabId equals lab.Id
            where role.UserId == currentUser.UserId &&
                role.Role == LabRole.LabIncharge &&
                lab.Status == LabStatus.Active
            select role).AnyAsync(cancellationToken);
        return isIncharge
            ? new ImportAccess(currentUser.UserId, CanImportStaff: false, [StudentImportMode.AddUpdateOnly])
            : None;
    }
}
