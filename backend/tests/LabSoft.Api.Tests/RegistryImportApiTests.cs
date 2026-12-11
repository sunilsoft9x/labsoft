using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using LabSoft.Domain;
using LabSoft.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace LabSoft.Api.Tests;

public sealed partial class AuthenticationTests
{
    private const string StudentHeader = "roll_no,email,full_name,program,batch,semester\n";

    [Fact]
    public async Task StudentImport_PreviewWritesNothingAndApplyMatchesPreview()
    {
        using var admin = CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await Login(admin, IssueToken("admin@chitkara.edu.in", "imp-admin"))).StatusCode);
        await SeedStudentsAsync(19);

        // 20 active students; the file keeps 19 of them (seeded student 2110999999 is missing) and adds one.
        var csv = StudentHeader + string.Join('\n', Enumerable.Range(0, 19).Select(i =>
            $"21109990{i:D2},import{i}@chitkara.edu.in,{(i == 0 ? "Renamed Student" : $"Import {i}")},BE,2026,1")) +
            "\n2110999100,brand-new@chitkara.edu.in,Brand New,BE,2027,\n";

        var preview = await Mutate(admin, HttpMethod.Post, "/api/admin/students/import/preview", new { csv, mode = "FullSync" });
        Assert.Equal(HttpStatusCode.OK, preview.StatusCode);
        var plan = await preview.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("FullSync", plan.GetProperty("mode").GetString());
        Assert.Equal(1, plan.GetProperty("added").GetInt32());
        Assert.Equal(1, plan.GetProperty("updated").GetInt32());
        Assert.Equal(18, plan.GetProperty("unchanged").GetInt32());
        Assert.Equal(1, plan.GetProperty("deactivated").GetInt32());
        Assert.False(plan.GetProperty("needsMassDeactivationApproval").GetBoolean());
        Assert.Equal("2110999999", plan.GetProperty("deactivatedSample")[0].GetProperty("rollNo").GetString());
        Assert.Contains("full_name", plan.GetProperty("updatedSample")[0].GetProperty("changedFields")
            .EnumerateArray().Select(field => field.GetString()));

        await using (var db = NewOwnerContext())
        {
            Assert.Equal(20, await db.Students.CountAsync(student => student.IsActive));
            Assert.False(await db.Students.AnyAsync(student => student.RollNo == "2110999100"));
        }

        // A full sync must carry the preview's deactivation count.
        var noPreview = await Mutate(admin, HttpMethod.Post, "/api/admin/students/import", new { csv, mode = "FullSync" });
        Assert.Equal(HttpStatusCode.BadRequest, noPreview.StatusCode);

        // A stale preview is refused and nothing changes.
        var stale = await Mutate(admin, HttpMethod.Post, "/api/admin/students/import",
            new { csv, mode = "FullSync", expectedDeactivated = 0 });
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal("registry_changed", (await stale.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("title").GetString());
        await using (var db = NewOwnerContext())
        {
            Assert.False(await db.Students.AnyAsync(student => student.RollNo == "2110999100"));
        }

        var apply = await Mutate(admin, HttpMethod.Post, "/api/admin/students/import",
            new { csv, mode = "FullSync", expectedDeactivated = 1, fileName = "registry.csv" });
        Assert.Equal(HttpStatusCode.OK, apply.StatusCode);
        await using (var db = NewOwnerContext())
        {
            Assert.True(await db.Students.AnyAsync(student => student.RollNo == "2110999100" && student.IsActive));
            Assert.False(await db.Students.Where(student => student.Id == studentId).Select(student => student.IsActive).SingleAsync());
            Assert.Equal("Renamed Student", await db.Students.Where(student => student.RollNo == "2110999000")
                .Select(student => student.FullName).SingleAsync());
            var audit = await db.AdminAuditLog.SingleAsync(entry => entry.Action == "StudentRegistryImported");
            Assert.Equal(adminId, audit.ActorId);
            Assert.Equal("registry.csv", audit.After!.RootElement.GetProperty("fileName").GetString());
        }
    }

    [Fact]
    public async Task StudentImport_MassDeactivationNeedsExplicitApproval()
    {
        using var admin = CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await Login(admin, IssueToken("admin@chitkara.edu.in", "imp-mass"))).StatusCode);
        await SeedStudentsAsync(9);

        // 10 active students; keeping only one would deactivate nine.
        var csv = StudentHeader + "2110999000,import0@chitkara.edu.in,Import 0,BE,2026,1\n";
        var preview = await Mutate(admin, HttpMethod.Post, "/api/admin/students/import/preview", new { csv, mode = "FullSync" });
        var plan = await preview.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(plan.GetProperty("needsMassDeactivationApproval").GetBoolean());
        Assert.Equal(9, plan.GetProperty("deactivated").GetInt32());

        var refused = await Mutate(admin, HttpMethod.Post, "/api/admin/students/import",
            new { csv, mode = "FullSync", expectedDeactivated = 9 });
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal("mass_deactivation_needs_approval",
            (await refused.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("title").GetString());
        await using (var db = NewOwnerContext())
        {
            Assert.Equal(10, await db.Students.CountAsync(student => student.IsActive));
        }

        var allowed = await Mutate(admin, HttpMethod.Post, "/api/admin/students/import",
            new { csv, mode = "FullSync", expectedDeactivated = 9, allowMassDeactivation = true });
        Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
        await using (var db = NewOwnerContext())
        {
            Assert.Equal(1, await db.Students.CountAsync(student => student.IsActive));
        }
    }

    [Fact]
    public async Task StudentImport_InchargeMayOnlyAddAndUpdate()
    {
        using var incharge = CreateClient();
        using var instructor = CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await Login(incharge, IssueToken("staff@chitkara.edu.in", "imp-incharge"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Login(instructor, IssueToken("instructor@chitkara.edu.in", "imp-instructor"))).StatusCode);

        var access = await incharge.GetFromJsonAsync<JsonElement>("/api/admin/imports/access");
        Assert.False(access.GetProperty("canImportStaff").GetBoolean());
        Assert.Equal(["AddUpdateOnly"], access.GetProperty("studentModes").EnumerateArray().Select(m => m.GetString()));

        var csv = StudentHeader + "2110999101,class-list@chitkara.edu.in,Class List,BE,2027,2\n";
        Assert.Equal(HttpStatusCode.Forbidden, (await Mutate(incharge, HttpMethod.Post,
            "/api/admin/students/import/preview", new { csv, mode = "FullSync" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Mutate(instructor, HttpMethod.Post,
            "/api/admin/students/import/preview", new { csv })).StatusCode);

        var preview = await (await Mutate(incharge, HttpMethod.Post, "/api/admin/students/import/preview", new { csv }))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("AddUpdateOnly", preview.GetProperty("mode").GetString());
        Assert.Equal(0, preview.GetProperty("deactivated").GetInt32());

        var apply = await Mutate(incharge, HttpMethod.Post, "/api/admin/students/import", new { csv });
        Assert.Equal(HttpStatusCode.OK, apply.StatusCode);
        await using var db = NewOwnerContext();
        Assert.True(await db.Students.AnyAsync(student => student.RollNo == "2110999101" && student.IsActive));
        Assert.True(await db.Students.Where(student => student.Id == studentId).Select(student => student.IsActive).SingleAsync());
    }

    [Fact]
    public async Task StudentImport_ReportsEveryRowProblem()
    {
        using var admin = CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await Login(admin, IssueToken("admin@chitkara.edu.in", "imp-errors"))).StatusCode);
        var csv = StudentHeader +
            "123,bad@chitkara.edu.in,Short Roll,BE,2026,1\n" +
            "2110999200,someone@gmail.com,Wrong Domain,BE,2026,1\n" +
            "2110999201,ok@chitkara.edu.in,Bad Semester,BE,2026,13\n";
        var response = await Mutate(admin, HttpMethod.Post, "/api/admin/students/import/preview", new { csv });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("invalid_csv", problem.GetProperty("title").GetString());
        Assert.Equal(3, problem.GetProperty("totalProblems").GetInt32());
        var problems = problem.GetProperty("problems").EnumerateArray().Select(p => p.GetString()!).ToList();
        Assert.Contains(problems, p => p.Contains("row 2", StringComparison.Ordinal) && p.Contains("roll_no", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.Contains("row 3", StringComparison.Ordinal) && p.Contains("email", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.Contains("row 4", StringComparison.Ordinal) && p.Contains("semester", StringComparison.Ordinal));
    }

    [Fact]
    public async Task StaffImport_AddsStaffAndRolesOnlyAndIsSuperAdminOnly()
    {
        using var admin = CreateClient();
        using var incharge = CreateClient();
        using var newcomer = CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await Login(admin, IssueToken("admin@chitkara.edu.in", "staff-imp-admin"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Login(incharge, IssueToken("staff@chitkara.edu.in", "staff-imp-incharge"))).StatusCode);

        var csv = "email,full_name,lab_code,role\n" +
            "new.teacher@chitkara.edu.in,New Teacher,TEST-LAB,LabInstructor\n" +
            "new.teacher@chitkara.edu.in,New Teacher,,\n" +
            "instructor@chitkara.edu.in,Instructor Renamed,TEST-LAB,LabInstructor\n";

        Assert.Equal(HttpStatusCode.Forbidden, (await Mutate(incharge, HttpMethod.Post,
            "/api/admin/staff/import/preview", new { csv })).StatusCode);

        var previewResponse = await Mutate(admin, HttpMethod.Post, "/api/admin/staff/import/preview", new { csv });
        Assert.Equal(HttpStatusCode.OK, previewResponse.StatusCode);
        var preview = await previewResponse.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(1, preview.GetProperty("staffAdded").GetInt32());
        Assert.Equal(1, preview.GetProperty("staffUpdated").GetInt32());
        Assert.Equal(1, preview.GetProperty("rolesAdded").GetInt32());
        Assert.Equal(1, preview.GetProperty("rolesUnchanged").GetInt32());
        await using (var db = NewOwnerContext())
        {
            Assert.False(await db.StaffUsers.AnyAsync(user => user.Email == "new.teacher@chitkara.edu.in"));
        }

        var apply = await Mutate(admin, HttpMethod.Post, "/api/admin/staff/import", new { csv });
        Assert.Equal(HttpStatusCode.OK, apply.StatusCode);
        await using (var db = NewOwnerContext())
        {
            var created = await db.StaffUsers.SingleAsync(user => user.Email == "new.teacher@chitkara.edu.in");
            Assert.True(created.IsActive);
            Assert.False(created.IsSuperAdmin);
            Assert.True(await db.StaffLabRoles.AnyAsync(role =>
                role.UserId == created.Id && role.LabId == labId && role.Role == LabRole.LabInstructor));
            Assert.Equal("Instructor Renamed", await db.StaffUsers.Where(user => user.Id == instructorId)
                .Select(user => user.FullName).SingleAsync());
            Assert.True(await db.AdminAuditLog.AnyAsync(entry => entry.Action == "StaffProvisioned" && entry.EntityId == created.Id));
            Assert.True(await db.AdminAuditLog.AnyAsync(entry => entry.Action == "StaffCsvImported" && entry.ActorId == adminId));
        }

        // The new staff member can sign in and sees the lab.
        Assert.Equal(HttpStatusCode.OK,
            (await Login(newcomer, IssueToken("new.teacher@chitkara.edu.in", "staff-imp-newcomer"))).StatusCode);

        // Existing roles are never changed by an import, and you cannot touch your own roles.
        var conflicting = "email,full_name,lab_code,role\n" +
            "attendant@chitkara.edu.in,Attendant,TEST-LAB,LabIncharge\n" +
            "admin@chitkara.edu.in,Admin,TEST-LAB,LabIncharge\n" +
            "someone@chitkara.edu.in,Someone,NO-SUCH-LAB,LabAttendant\n";
        var refused = await Mutate(admin, HttpMethod.Post, "/api/admin/staff/import/preview", new { csv = conflicting });
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        var problem = await refused.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(3, problem.GetProperty("totalProblems").GetInt32());
        await using (var db = NewOwnerContext())
        {
            Assert.Equal(LabRole.LabAttendant, await db.StaffLabRoles
                .Where(role => role.UserId == attendantId && role.LabId == labId).Select(role => role.Role).SingleAsync());
        }
    }

    [Fact]
    public async Task AdminRole_IsSetBySuperAdminAndGrantsImportsOnly()
    {
        using var superAdmin = CreateClient();
        using var adminUser = CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await Login(superAdmin, IssueToken("admin@chitkara.edu.in", "role-super"))).StatusCode);

        var created = await Mutate(superAdmin, HttpMethod.Post, "/api/staff",
            new { email = "registry.admin@chitkara.edu.in", fullName = "Registry Admin", isSuperAdmin = false, isAdmin = true });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var createdBody = await created.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(createdBody.GetProperty("isAdmin").GetBoolean());
        var registryAdminId = createdBody.GetProperty("id").GetGuid();

        Assert.Equal(HttpStatusCode.OK,
            (await Login(adminUser, IssueToken("registry.admin@chitkara.edu.in", "role-admin"))).StatusCode);
        var me = await adminUser.GetFromJsonAsync<JsonElement>("/api/me");
        Assert.True(me.GetProperty("isAdmin").GetBoolean());
        Assert.False(me.GetProperty("isSuperAdmin").GetBoolean());

        var access = await adminUser.GetFromJsonAsync<JsonElement>("/api/admin/imports/access");
        Assert.True(access.GetProperty("canImportStaff").GetBoolean());
        Assert.Equal(["FullSync", "AddUpdateOnly"],
            access.GetProperty("studentModes").EnumerateArray().Select(m => m.GetString()));

        // Admin may import staff and run a full student sync...
        Assert.Equal(HttpStatusCode.OK, (await Mutate(adminUser, HttpMethod.Post, "/api/admin/staff/import",
            new { csv = "email,full_name,lab_code,role\nvia.admin@chitkara.edu.in,Via Admin,TEST-LAB,LabAttendant\n" })).StatusCode);
        var csv = StudentHeader + "2110999999,student@chitkara.edu.in,Student,BE,2026,1\n";
        var plan = await (await Mutate(adminUser, HttpMethod.Post, "/api/admin/students/import/preview",
            new { csv, mode = "FullSync" })).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("FullSync", plan.GetProperty("mode").GetString());

        // ...but holds no other SuperAdmin power.
        Assert.Equal(HttpStatusCode.Forbidden, (await Mutate(adminUser, HttpMethod.Post, "/api/staff",
            new { email = "x@chitkara.edu.in", fullName = "X", isSuperAdmin = false })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Mutate(adminUser, HttpMethod.Post, "/api/departments",
            new { code = "ADM", name = "Admin dept" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await adminUser.GetAsync("/api/admin/backup-status")).StatusCode);

        // Updating without isAdmin keeps it; SuperAdmin can then turn it off.
        Assert.Equal(HttpStatusCode.OK, (await Mutate(superAdmin, HttpMethod.Put, $"/api/staff/{registryAdminId}",
            new { fullName = "Registry Admin 2", isSuperAdmin = false, isActive = true })).StatusCode);
        await using (var db = NewOwnerContext())
        {
            Assert.True(await db.StaffUsers.Where(u => u.Id == registryAdminId).Select(u => u.IsAdmin).SingleAsync());
        }

        Assert.Equal(HttpStatusCode.OK, (await Mutate(superAdmin, HttpMethod.Put, $"/api/staff/{registryAdminId}",
            new { fullName = "Registry Admin 2", isSuperAdmin = false, isActive = true, isAdmin = false })).StatusCode);
        var accessAfter = await adminUser.GetFromJsonAsync<JsonElement>("/api/admin/imports/access");
        Assert.False(accessAfter.GetProperty("canImportStaff").GetBoolean());
        Assert.False(accessAfter.GetProperty("canImportStudents").GetBoolean());
    }

    private async Task SeedStudentsAsync(int count)
    {
        await using var db = NewOwnerContext();
        db.Students.AddRange(Enumerable.Range(0, count).Select(i => new Student
        {
            RollNo = $"21109990{i:D2}",
            Email = $"import{i}@chitkara.edu.in",
            FullName = $"Import {i}",
            Program = "BE",
            Batch = "2026",
            Semester = 1
        }));
        await db.SaveChangesAsync();
    }
}
