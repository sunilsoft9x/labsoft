using System.Text.Json;
using LabSoft.Application.Authorization;
using LabSoft.Domain;
using LabSoft.Domain.Entities;
using LabSoft.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace LabSoft.WebApi.Organization;

/// <summary>Department details used to create or update a department.</summary>
public sealed record DepartmentRequest(string Code, string Name, string? HodEmail, decimal? WriteoffEscalationValue);
/// <summary>Lab details used to create or update a lab.</summary>
public sealed record LabRequest(string Code, string ShortCode, string Name, string? Description, string Location);
/// <summary>Course details used to create or update a course.</summary>
public sealed record CourseRequest(string CourseCode, string CourseName, string Vertical);
/// <summary>Lab course mapping options.</summary>
public sealed record MappingRequest(bool IsPrimary);
/// <summary>Lab loan and working-hours settings.</summary>
public sealed record SettingsRequest(int HourlyDefaultMin, int HourlyMaxExtensionMin, int DaysDefault,
    int DaysMax, TimeOnly OpenTime, TimeOnly CloseTime, int[] WorkingDays);
/// <summary>A department.</summary>
public sealed record DepartmentResponse(Guid Id, string Code, string Name, string? HodEmail,
    decimal? WriteoffEscalationValue, string Status);
/// <summary>A laboratory.</summary>
public sealed record LabResponse(Guid Id, Guid DepartmentId, string Code, string ShortCode, string Name,
    string? Description, string Location, string Status);
/// <summary>A course.</summary>
public sealed record CourseResponse(Guid Id, Guid DepartmentId, string CourseCode, string CourseName,
    string Vertical, bool IsActive);
/// <summary>A course assigned to a lab.</summary>
public sealed record MappingResponse(
    Guid LabId,
    Guid CourseId,
    bool IsPrimary,
    string? CourseCode = null,
    string? CourseName = null,
    bool IsActive = true);
/// <summary>Resolved lab settings.</summary>
public sealed record SettingsResponse(Guid? LabId, int HourlyDefaultMin, int HourlyMaxExtensionMin,
    int DaysDefault, int DaysMax, TimeOnly OpenTime, TimeOnly CloseTime, int[] WorkingDays);

public static class OrganizationEndpoints
{
    public static void MapOrganizationEndpoints(this WebApplication app)
    {
        var routes = app.MapGroup("/api").RequireAuthorization();
        routes.MapGet("/departments", ListDepartments);
        routes.MapGet("/departments/{id:guid}", GetDepartment);
        routes.MapPost("/departments", CreateDepartment);
        routes.MapPut("/departments/{id:guid}", UpdateDepartment);
        routes.MapPost("/departments/{id:guid}/archive", ArchiveDepartment);
        routes.MapPut("/departments/{id:guid}/heads/{userId:guid}", AppointHead);
        routes.MapGet("/departments/{departmentId:guid}/labs", ListLabs);
        routes.MapGet("/departments/{departmentId:guid}/labs/{labId:guid}", GetLab);
        routes.MapPost("/departments/{departmentId:guid}/labs", CreateLab);
        routes.MapPut("/departments/{departmentId:guid}/labs/{labId:guid}", UpdateLab);
        routes.MapPost("/labs/{labId:guid}/move-to/{departmentId:guid}", MoveLab);
        routes.MapPost("/labs/{labId:guid}/archive", ArchiveLab);
        routes.MapGet("/departments/{departmentId:guid}/courses", ListCourses);
        routes.MapGet("/departments/{departmentId:guid}/courses/{courseId:guid}", GetCourse);
        routes.MapPost("/departments/{departmentId:guid}/courses", CreateCourse);
        routes.MapPut("/departments/{departmentId:guid}/courses/{courseId:guid}", UpdateCourse);
        routes.MapPost("/departments/{departmentId:guid}/courses/{courseId:guid}/deactivate", DeactivateCourse);
        routes.MapGet("/labs/{labId:guid}/courses", ListMappings);
        routes.MapPut("/labs/{labId:guid}/courses/{courseId:guid}", PutMapping);
        routes.MapDelete("/labs/{labId:guid}/courses/{courseId:guid}", DeleteMapping);
        routes.MapGet("/labs/{labId:guid}/settings", GetSettings);
        routes.MapPut("/labs/{labId:guid}/settings", PutSettings);
    }

    private static async Task<bool> IsStaff(ICurrentUser user, AppDbContext db, CancellationToken ct) =>
        !user.IsStudent && await db.StaffUsers.AsNoTracking().AnyAsync(x => x.Id == user.UserId && x.IsActive, ct);

    private static async Task<bool> IsAdmin(ICurrentUser user, AppDbContext db, CancellationToken ct) =>
        !user.IsStudent && await db.StaffUsers.AsNoTracking().AnyAsync(x => x.Id == user.UserId && x.IsActive && x.IsSuperAdmin, ct);

    private static async Task<bool> ManagesDepartment(Guid departmentId, ICurrentUser user, AppDbContext db, CancellationToken ct) =>
        await IsAdmin(user, db, ct) || (!user.IsStudent &&
            await db.StaffDepartmentRoles.AsNoTracking().AnyAsync(x => x.UserId == user.UserId &&
                x.DepartmentId == departmentId && x.Role == DepartmentRole.DepartmentHead, ct) &&
            await IsStaff(user, db, ct));

    private static async Task<bool> CanReadLab(Lab lab, ICurrentUser user, AppDbContext db, CancellationToken ct) =>
        await ManagesDepartment(lab.DepartmentId, user, db, ct) ||
        (await IsStaff(user, db, ct) && await db.StaffLabRoles.AsNoTracking()
            .AnyAsync(x => x.UserId == user.UserId && x.LabId == lab.Id, ct));

    private static DepartmentResponse DepartmentDto(Department d) =>
        new(d.Id, d.Code, d.Name, d.HodEmail, d.WriteoffEscalationValue, d.Status.ToString());
    private static LabResponse LabDto(Lab l) =>
        new(l.Id, l.DepartmentId, l.Code, l.ShortCode, l.Name, l.Description, l.Location, l.Status.ToString());
    private static CourseResponse CourseDto(Course c) =>
        new(c.Id, c.DepartmentId, c.CourseCode, c.CourseName, c.Vertical, c.IsActive);
    private static SettingsResponse SettingsDto(LabSettings s) =>
        new(s.LabId, s.HourlyDefaultMin, s.HourlyMaxExtensionMin, s.DaysDefault, s.DaysMax,
            s.OpenTime, s.CloseTime, s.WorkingDays);
    private static IResult BadInput(string message) => TypedResults.Problem(statusCode: 400, title: message);
    private static IResult Conflict(string reason) => TypedResults.Problem(statusCode: 409, title: reason);
    private static bool Valid(string? value) => !string.IsNullOrWhiteSpace(value);

    private static async Task<Department?> LockDepartment(AppDbContext db, Guid id, CancellationToken ct) =>
        await db.Departments.FromSqlInterpolated($"SELECT * FROM departments WHERE id = {id} FOR UPDATE").SingleOrDefaultAsync(ct);
    private static async Task<Lab?> LockLab(AppDbContext db, Guid id, CancellationToken ct) =>
        await db.Labs.FromSqlInterpolated($"SELECT * FROM labs WHERE id = {id} FOR UPDATE").SingleOrDefaultAsync(ct);
    private static async Task<Course?> LockCourse(AppDbContext db, Guid id, CancellationToken ct) =>
        await db.Courses.FromSqlInterpolated($"SELECT * FROM courses WHERE id = {id} FOR UPDATE").SingleOrDefaultAsync(ct);

    private static async Task<bool> SaveUnique(AppDbContext db, CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            return false;
        }
    }

    private static async Task<IResult> ListDepartments(ICurrentUser user, AppDbContext db, bool? includeArchived, CancellationToken ct)
    {
        if (!await IsStaff(user, db, ct)) return TypedResults.Forbid();
        var list = await db.Departments.AsNoTracking().Where(x => includeArchived == true || x.Status == DepartmentStatus.Active)
            .OrderBy(x => x.Name).ToListAsync(ct);
        return TypedResults.Ok(list.Select(DepartmentDto));
    }

    private static async Task<IResult> GetDepartment(Guid id, ICurrentUser user, AppDbContext db, CancellationToken ct)
    {
        if (!await IsStaff(user, db, ct)) return TypedResults.Forbid();
        var department = await db.Departments.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct);
        return department is null ? TypedResults.NotFound() : TypedResults.Ok(DepartmentDto(department));
    }

    private static bool ValidDepartment(DepartmentRequest r) =>
        Valid(r.Code) && Valid(r.Name) && (r.HodEmail is null || r.HodEmail.EndsWith("@chitkara.edu.in", StringComparison.Ordinal)) &&
        r.WriteoffEscalationValue is null or >= 0;

    private static async Task<IResult> CreateDepartment(DepartmentRequest request, ICurrentUser user, AppDbContext db, CancellationToken ct)
    {
        if (!await IsAdmin(user, db, ct)) return TypedResults.Forbid();
        if (!ValidDepartment(request)) return BadInput("Invalid department.");
        if (await db.Departments.AnyAsync(x => x.Code == request.Code, ct)) return Conflict("duplicate_code");
        var department = new Department
        {
            Code = request.Code,
            Name = request.Name,
            HodEmail = request.HodEmail,
            WriteoffEscalationValue = request.WriteoffEscalationValue
        };
        db.Departments.Add(department);
        if (!await SaveUnique(db, ct)) return Conflict("duplicate_code");
        return TypedResults.Created($"/api/departments/{department.Id}", DepartmentDto(department));
    }

    private static async Task<IResult> UpdateDepartment(Guid id, DepartmentRequest request, ICurrentUser user, AppDbContext db, CancellationToken ct)
    {
        if (!await IsAdmin(user, db, ct)) return TypedResults.Forbid();
        if (!ValidDepartment(request)) return BadInput("Invalid department.");
        var department = await LockDepartment(db, id, ct);
        if (department is null) return TypedResults.NotFound();
        if (await db.Departments.AnyAsync(x => x.Id != id && x.Code == request.Code, ct)) return Conflict("duplicate_code");
        department.Code = request.Code; department.Name = request.Name; department.HodEmail = request.HodEmail;
        department.WriteoffEscalationValue = request.WriteoffEscalationValue; department.UpdatedAt = DateTime.UtcNow;
        if (!await SaveUnique(db, ct)) return Conflict("duplicate_code");
        return TypedResults.Ok(DepartmentDto(department));
    }

    private static async Task<IResult> ArchiveDepartment(Guid id, ICurrentUser user, AppDbContext db, CancellationToken ct)
    {
        if (!await IsAdmin(user, db, ct)) return TypedResults.Forbid();
        var department = await LockDepartment(db, id, ct);
        if (department is null) return TypedResults.NotFound();
        if (await db.Labs.AnyAsync(x => x.DepartmentId == id && x.Status == LabStatus.Active, ct)) return Conflict("active_labs");
        if (department.Status == DepartmentStatus.Active)
        {
            department.Status = DepartmentStatus.Archived; department.ArchivedAt = DateTime.UtcNow;
            department.ArchivedBy = user.UserId; department.UpdatedAt = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
        }
        return TypedResults.Ok(DepartmentDto(department));
    }

    private static async Task<IResult> AppointHead(Guid id, Guid userId, ICurrentUser user, AppDbContext db, HttpContext http, CancellationToken ct)
    {
        if (!await IsAdmin(user, db, ct)) return TypedResults.Forbid();
        if (await LockDepartment(db, id, ct) is null ||
            !await db.StaffUsers.AnyAsync(x => x.Id == userId && x.IsActive, ct)) return TypedResults.NotFound();
        if (!await db.StaffDepartmentRoles.AnyAsync(x => x.UserId == userId && x.DepartmentId == id, ct))
        {
            db.StaffDepartmentRoles.Add(new StaffDepartmentRole { UserId = userId, DepartmentId = id, Role = DepartmentRole.DepartmentHead });
            db.AdminAuditLog.Add(new AdminAuditLogEntry
            {
                ActorId = user.UserId,
                Action = "DepartmentHeadAppointed",
                Entity = "staff_department_roles",
                EntityId = userId,
                After = JsonSerializer.SerializeToDocument(new { departmentId = id }),
                ClientIp = http.Connection.RemoteIpAddress
            });
            await db.SaveChangesAsync(ct);
        }
        return TypedResults.Ok();
    }

    private static async Task<IResult> ListLabs(Guid departmentId, bool? includeArchived, ICurrentUser user, AppDbContext db, CancellationToken ct)
    {
        if (!await IsStaff(user, db, ct)) return TypedResults.Forbid();
        var manage = await ManagesDepartment(departmentId, user, db, ct);
        var labs = await db.Labs.AsNoTracking().Where(x => x.DepartmentId == departmentId &&
            (includeArchived == true || x.Status == LabStatus.Active) &&
            (manage || db.StaffLabRoles.Any(r => r.UserId == user.UserId && r.LabId == x.Id)))
            .OrderBy(x => x.Name).ToListAsync(ct);
        return TypedResults.Ok(labs.Select(LabDto));
    }

    private static async Task<IResult> GetLab(Guid departmentId, Guid labId, ICurrentUser user, AppDbContext db, CancellationToken ct)
    {
        var lab = await db.Labs.AsNoTracking().SingleOrDefaultAsync(x => x.Id == labId && x.DepartmentId == departmentId, ct);
        if (lab is null) return TypedResults.NotFound();
        return await CanReadLab(lab, user, db, ct) ? TypedResults.Ok(LabDto(lab)) : TypedResults.Forbid();
    }

    private static bool ValidLab(LabRequest r) => Valid(r.Code) && Valid(r.ShortCode) && Valid(r.Name) && Valid(r.Location);

    private static async Task<IResult> CreateLab(Guid departmentId, LabRequest request, ICurrentUser user, AppDbContext db, CancellationToken ct)
    {
        if (!await ManagesDepartment(departmentId, user, db, ct)) return TypedResults.Forbid();
        if (!ValidLab(request)) return BadInput("Invalid lab.");
        var department = await LockDepartment(db, departmentId, ct);
        if (department is null) return TypedResults.NotFound();
        if (department.Status != DepartmentStatus.Active) return Conflict("department_archived");
        if (await db.Labs.AnyAsync(x => x.Code == request.Code || x.ShortCode == request.ShortCode, ct)) return Conflict("duplicate_code");
        var lab = new Lab
        {
            DepartmentId = departmentId,
            Code = request.Code,
            ShortCode = request.ShortCode,
            Name = request.Name,
            Description = request.Description,
            Location = request.Location
        };
        db.Labs.Add(lab);
        if (!await SaveUnique(db, ct)) return Conflict("duplicate_code");
        return TypedResults.Created($"/api/departments/{departmentId}/labs/{lab.Id}", LabDto(lab));
    }

    private static async Task<IResult> UpdateLab(Guid departmentId, Guid labId, LabRequest request, ICurrentUser user, IPermissionService permissions, AppDbContext db, CancellationToken ct)
    {
        var lab = await LockLab(db, labId, ct);
        if (lab is null || lab.DepartmentId != departmentId) return TypedResults.NotFound();
        if (!await ManagesDepartment(lab.DepartmentId, user, db, ct) ||
            !await permissions.HasAsync(user.UserId, labId, Perm.LabsManage, ct)) return TypedResults.Forbid();
        if (lab.Status != LabStatus.Active) return Conflict("lab_archived");
        if (!ValidLab(request)) return BadInput("Invalid lab.");
        if (await db.Labs.AnyAsync(x => x.Id != labId && (x.Code == request.Code || x.ShortCode == request.ShortCode), ct))
            return Conflict("duplicate_code");
        lab.Code = request.Code; lab.ShortCode = request.ShortCode; lab.Name = request.Name;
        lab.Description = request.Description; lab.Location = request.Location; lab.UpdatedAt = DateTime.UtcNow;
        if (!await SaveUnique(db, ct)) return Conflict("duplicate_code");
        return TypedResults.Ok(LabDto(lab));
    }

    private static async Task<IResult> MoveLab(Guid labId, Guid departmentId, ICurrentUser user, AppDbContext db, HttpContext http, CancellationToken ct)
    {
        if (!await IsAdmin(user, db, ct)) return TypedResults.Forbid();
        var target = await LockDepartment(db, departmentId, ct);
        var lab = await LockLab(db, labId, ct);
        if (target is null || lab is null) return TypedResults.NotFound();
        if (target.Status != DepartmentStatus.Active || lab.Status != LabStatus.Active) return Conflict("archived");
        if (lab.DepartmentId != departmentId)
        {
            var oldDepartmentId = lab.DepartmentId;
            lab.DepartmentId = departmentId; lab.UpdatedAt = DateTime.UtcNow;
            db.AdminAuditLog.Add(new AdminAuditLogEntry
            {
                ActorId = user.UserId,
                Action = "LabMoved",
                Entity = "labs",
                EntityId = lab.Id,
                Before = JsonSerializer.SerializeToDocument(new { departmentId = oldDepartmentId }),
                After = JsonSerializer.SerializeToDocument(new { departmentId }),
                ClientIp = http.Connection.RemoteIpAddress
            });
            await db.SaveChangesAsync(ct);
        }
        return TypedResults.Ok(LabDto(lab));
    }

    private static async Task<IResult> ArchiveLab(Guid labId, ICurrentUser user, IPermissionService permissions, AppDbContext db, HttpContext http, CancellationToken ct)
    {
        var lab = await LockLab(db, labId, ct);
        if (lab is null) return TypedResults.NotFound();
        if (!await ManagesDepartment(lab.DepartmentId, user, db, ct) ||
            !await permissions.HasAsync(user.UserId, labId, Perm.LabsManage, ct)) return TypedResults.Forbid();
        if (await db.Issues.AnyAsync(x => x.LabId == labId &&
            (x.Status == IssueStatus.Requested || x.Status == IssueStatus.Approved ||
             x.Status == IssueStatus.Issued || x.Status == IssueStatus.PartiallyReturned), ct)) return Conflict("open_issues");
        if (await db.Incidents.AnyAsync(x => x.LabId == labId && x.Status == IncidentStatus.Reported, ct)) return Conflict("open_incidents");
        if (await db.Items.AnyAsync(x => x.LabId == labId && x.TotalQty != 0, ct) ||
            await db.AssetUnits.AnyAsync(x => x.LabId == labId && x.Status != AssetUnitStatus.WrittenOff, ct)) return Conflict("stock_remaining");
        if (await db.PurchaseOrders.AnyAsync(x => x.LabId == labId && x.Status != PurchaseOrderStatus.Received &&
            x.Status != PurchaseOrderStatus.Cancelled, ct)) return Conflict("open_purchase_orders");
        if (lab.Status == LabStatus.Active)
        {
            lab.Status = LabStatus.Archived; lab.ArchivedAt = DateTime.UtcNow; lab.ArchivedBy = user.UserId; lab.UpdatedAt = DateTime.UtcNow;
            var roles = await db.StaffLabRoles.Where(x => x.LabId == labId).ToListAsync(ct);
            foreach (var role in roles)
                db.AdminAuditLog.Add(new AdminAuditLogEntry
                {
                    ActorId = user.UserId,
                    Action = "LabAssignmentEnded",
                    Entity = "staff_lab_roles",
                    EntityId = role.UserId,
                    Before = JsonSerializer.SerializeToDocument(new { labId, role = role.Role.ToString() }),
                    ClientIp = http.Connection.RemoteIpAddress
                });
            var overrides = await db.StaffPermissionOverrides.Where(x => x.LabId == labId).ToListAsync(ct);
            foreach (var item in overrides)
                db.AdminAuditLog.Add(new AdminAuditLogEntry
                {
                    ActorId = user.UserId,
                    Action = "LabPermissionOverrideRemoved",
                    Entity = "staff_permission_overrides",
                    EntityId = item.UserId,
                    Before = JsonSerializer.SerializeToDocument(new { labId, item.Permission, effect = item.Effect.ToString() }),
                    ClientIp = http.Connection.RemoteIpAddress
                });
            db.StaffPermissionOverrides.RemoveRange(overrides);
            db.StaffLabRoles.RemoveRange(roles);
            await db.SaveChangesAsync(ct);
        }
        return TypedResults.Ok(LabDto(lab));
    }

    private static async Task<IResult> ListCourses(Guid departmentId, ICurrentUser user, AppDbContext db, CancellationToken ct)
    {
        if (!await IsStaff(user, db, ct)) return TypedResults.Forbid();
        var courses = await db.Courses.AsNoTracking().Where(x => x.DepartmentId == departmentId).OrderBy(x => x.CourseName).ToListAsync(ct);
        return TypedResults.Ok(courses.Select(CourseDto));
    }

    private static async Task<IResult> GetCourse(Guid departmentId, Guid courseId, ICurrentUser user, AppDbContext db, CancellationToken ct)
    {
        if (!await IsStaff(user, db, ct)) return TypedResults.Forbid();
        var course = await db.Courses.AsNoTracking().SingleOrDefaultAsync(x => x.Id == courseId && x.DepartmentId == departmentId, ct);
        return course is null ? TypedResults.NotFound() : TypedResults.Ok(CourseDto(course));
    }

    private static bool ValidCourse(CourseRequest r) => Valid(r.CourseCode) && Valid(r.CourseName) && Valid(r.Vertical);

    private static async Task<IResult> CreateCourse(Guid departmentId, CourseRequest request, ICurrentUser user, AppDbContext db, CancellationToken ct)
    {
        if (!await ManagesDepartment(departmentId, user, db, ct)) return TypedResults.Forbid();
        if (!ValidCourse(request)) return BadInput("Invalid course.");
        var department = await LockDepartment(db, departmentId, ct);
        if (department is null) return TypedResults.NotFound();
        if (department.Status != DepartmentStatus.Active) return Conflict("department_archived");
        if (await db.Courses.AnyAsync(x => x.CourseCode == request.CourseCode, ct)) return Conflict("duplicate_code");
        var course = new Course
        {
            DepartmentId = departmentId,
            CourseCode = request.CourseCode,
            CourseName = request.CourseName,
            Vertical = request.Vertical
        };
        db.Courses.Add(course);
        if (!await SaveUnique(db, ct)) return Conflict("duplicate_code");
        return TypedResults.Created($"/api/departments/{departmentId}/courses/{course.Id}", CourseDto(course));
    }

    private static async Task<IResult> UpdateCourse(Guid departmentId, Guid courseId, CourseRequest request, ICurrentUser user, AppDbContext db, CancellationToken ct)
    {
        var course = await LockCourse(db, courseId, ct);
        if (course is null || course.DepartmentId != departmentId) return TypedResults.NotFound();
        if (!await ManagesDepartment(course.DepartmentId, user, db, ct)) return TypedResults.Forbid();
        if (!ValidCourse(request)) return BadInput("Invalid course.");
        if (await db.Courses.AnyAsync(x => x.Id != courseId && x.CourseCode == request.CourseCode, ct)) return Conflict("duplicate_code");
        course.CourseCode = request.CourseCode; course.CourseName = request.CourseName; course.Vertical = request.Vertical;
        if (!await SaveUnique(db, ct)) return Conflict("duplicate_code");
        return TypedResults.Ok(CourseDto(course));
    }

    private static async Task<IResult> DeactivateCourse(Guid departmentId, Guid courseId, ICurrentUser user, AppDbContext db, CancellationToken ct)
    {
        var course = await LockCourse(db, courseId, ct);
        if (course is null || course.DepartmentId != departmentId) return TypedResults.NotFound();
        if (!await ManagesDepartment(course.DepartmentId, user, db, ct)) return TypedResults.Forbid();
        course.IsActive = false; await db.SaveChangesAsync(ct); return TypedResults.Ok(CourseDto(course));
    }

    private static async Task<IResult> ListMappings(Guid labId, ICurrentUser user, AppDbContext db, CancellationToken ct)
    {
        var lab = await db.Labs.AsNoTracking().SingleOrDefaultAsync(x => x.Id == labId, ct);
        if (lab is null) return TypedResults.NotFound();
        if (!await CanReadLab(lab, user, db, ct)) return TypedResults.Forbid();
        var mappings = await (
            from mapping in db.LabCourseMappings.AsNoTracking()
            join course in db.Courses.AsNoTracking() on mapping.CourseId equals course.Id
            where mapping.LabId == labId
            orderby mapping.IsPrimary descending, course.CourseCode
            select new MappingResponse(
                mapping.LabId,
                mapping.CourseId,
                mapping.IsPrimary,
                course.CourseCode,
                course.CourseName,
                course.IsActive))
            .ToListAsync(ct);
        return TypedResults.Ok(mappings);
    }

    private static async Task<IResult> PutMapping(Guid labId, Guid courseId, MappingRequest request, ICurrentUser user, IPermissionService permissions, AppDbContext db, CancellationToken ct)
    {
        var lab = await LockLab(db, labId, ct);
        if (lab is null) return TypedResults.NotFound();
        if (!await ManagesDepartment(lab.DepartmentId, user, db, ct) ||
            !await permissions.HasAsync(user.UserId, labId, Perm.LabsManage, ct)) return TypedResults.Forbid();
        if (lab.Status != LabStatus.Active) return Conflict("lab_archived");
        var course = await LockCourse(db, courseId, ct);
        if (course is null || !course.IsActive) return Conflict("course_inactive_or_missing");
        if (request.IsPrimary && await db.LabCourseMappings.AnyAsync(x => x.LabId == labId && x.CourseId != courseId && x.IsPrimary, ct))
            return Conflict("primary_mapping_exists");
        var mapping = await db.LabCourseMappings.SingleOrDefaultAsync(x => x.LabId == labId && x.CourseId == courseId, ct);
        if (mapping is null) { mapping = new LabCourseMapping { LabId = labId, CourseId = courseId }; db.LabCourseMappings.Add(mapping); }
        mapping.IsPrimary = request.IsPrimary;
        await db.SaveChangesAsync(ct);
        return TypedResults.Ok(new MappingResponse(labId, courseId, mapping.IsPrimary, course.CourseCode, course.CourseName, course.IsActive));
    }

    private static async Task<IResult> DeleteMapping(Guid labId, Guid courseId, ICurrentUser user, IPermissionService permissions, AppDbContext db, CancellationToken ct)
    {
        var lab = await LockLab(db, labId, ct);
        if (lab is null) return TypedResults.NotFound();
        if (!await ManagesDepartment(lab.DepartmentId, user, db, ct) ||
            !await permissions.HasAsync(user.UserId, labId, Perm.LabsManage, ct)) return TypedResults.Forbid();
        if (lab.Status != LabStatus.Active) return Conflict("lab_archived");
        var mapping = await db.LabCourseMappings.SingleOrDefaultAsync(x => x.LabId == labId && x.CourseId == courseId, ct);
        if (mapping is null) return TypedResults.NotFound();
        db.LabCourseMappings.Remove(mapping); await db.SaveChangesAsync(ct); return TypedResults.NoContent();
    }

    private static async Task<IResult> GetSettings(Guid labId, ICurrentUser user, AppDbContext db, CancellationToken ct)
    {
        var lab = await db.Labs.AsNoTracking().SingleOrDefaultAsync(x => x.Id == labId, ct);
        if (lab is null) return TypedResults.NotFound();
        if (!await CanReadLab(lab, user, db, ct)) return TypedResults.Forbid();
        var settings = await db.LabSettings.AsNoTracking().SingleOrDefaultAsync(x => x.LabId == labId, ct)
            ?? await db.LabSettings.AsNoTracking().SingleOrDefaultAsync(x => x.LabId == null, ct);
        return settings is null ? TypedResults.Problem(statusCode: 500, title: "Global lab settings are missing.") : TypedResults.Ok(SettingsDto(settings));
    }

    private static async Task<IResult> PutSettings(Guid labId, SettingsRequest request, ICurrentUser user, IPermissionService service, AppDbContext db, CancellationToken ct)
    {
        var lab = await LockLab(db, labId, ct);
        if (lab is null) return TypedResults.NotFound();
        if (!await IsStaff(user, db, ct) || !await service.HasAsync(user.UserId, labId, Perm.SettingsEdit, ct))
            return TypedResults.Forbid();
        if (lab.Status != LabStatus.Active) return Conflict("lab_archived");
        if (request.HourlyDefaultMin is < 15 or > 720 || request.HourlyMaxExtensionMin is < 0 or > 480 ||
            request.DaysDefault is < 1 or > 180 || request.DaysMax is < 1 or > 180 || request.DaysDefault > request.DaysMax ||
            request.OpenTime >= request.CloseTime || request.WorkingDays is null || request.WorkingDays.Length == 0 ||
            request.WorkingDays.Any(x => x is < 1 or > 7) || request.WorkingDays.Distinct().Count() != request.WorkingDays.Length)
            return BadInput("Invalid lab settings.");
        var settings = await db.LabSettings.SingleOrDefaultAsync(x => x.LabId == labId, ct);
        if (settings is null) { settings = new LabSettings { LabId = labId }; db.LabSettings.Add(settings); }
        settings.HourlyDefaultMin = request.HourlyDefaultMin; settings.HourlyMaxExtensionMin = request.HourlyMaxExtensionMin;
        settings.DaysDefault = request.DaysDefault; settings.DaysMax = request.DaysMax; settings.OpenTime = request.OpenTime;
        settings.CloseTime = request.CloseTime; settings.WorkingDays = request.WorkingDays; settings.UpdatedBy = user.UserId;
        settings.UpdatedAt = DateTime.UtcNow; await db.SaveChangesAsync(ct); return TypedResults.Ok(SettingsDto(settings));
    }
}
