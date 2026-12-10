using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using LabSoft.Domain;
using LabSoft.Domain.Entities;
using LabSoft.Infrastructure.Persistence;
using LabSoft.Infrastructure.Ledger;
using LabSoft.Infrastructure.Reports;
using LabSoft.WebApi.Authentication;
using LabSoft.WebApi.Organization;
using LabSoft.WebApi.Students;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using Npgsql;
using Testcontainers.PostgreSql;

namespace LabSoft.Api.Tests;

public sealed partial class AuthenticationTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer postgres = new PostgreSqlBuilder("postgres:18.7-bookworm")
        .WithDatabase("labsoft").WithUsername("labsoft_owner").WithPassword("labsoft_test_password").Build();
    private readonly RSA rsa = RSA.Create(2048);
    private readonly byte[] mobileSigningKey = RandomNumberGenerator.GetBytes(48);
    private readonly Guid staffId = Guid.CreateVersion7();
    private readonly Guid headId = Guid.CreateVersion7();
    private readonly Guid observerId = Guid.CreateVersion7();
    private readonly Guid instructorId = Guid.CreateVersion7();
    private readonly Guid attendantId = Guid.CreateVersion7();
    private readonly Guid foreignLabId = Guid.CreateVersion7();
    private readonly Guid transferLabId = Guid.CreateVersion7();
    private readonly Guid matrixItemId = Guid.CreateVersion7();
    private readonly Guid labId = Guid.CreateVersion7();
    private readonly Guid departmentId = Guid.CreateVersion7();
    private readonly Guid studentId = Guid.CreateVersion7();
    private readonly Guid issueId = Guid.CreateVersion7();
    private readonly Guid otherDepartmentId = Guid.CreateVersion7();
    private readonly Guid otherHeadId = Guid.CreateVersion7();
    private readonly Guid adminId = Guid.CreateVersion7();
    private readonly Guid courseId = Guid.CreateVersion7();
    private WebApplicationFactory<Program> factory = null!;
    private string ownerConnection = null!;

    public async Task InitializeAsync()
    {
        await postgres.StartAsync();
        ownerConnection = postgres.GetConnectionString();
        var dbOptions = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(ownerConnection).UseSnakeCaseNamingConvention().Options;
        await using (var db = new AppDbContext(dbOptions))
        {
            await db.Database.MigrateAsync();
            await db.Database.ExecuteSqlRawAsync("ALTER ROLE labsoft_app WITH PASSWORD 'labsoft_test_password'");
            db.Departments.AddRange(new Department { Id = departmentId, Code = "TEST", Name = "Test" },
                new Department { Id = otherDepartmentId, Code = "OTHER", Name = "Other" });
            db.Labs.Add(new Lab { Id = labId, DepartmentId = departmentId, Code = "TEST-LAB", ShortCode = "T", Name = "Test lab", Location = "Test" });
            db.StaffUsers.AddRange(
                new StaffUser { Id = staffId, Email = "staff@chitkara.edu.in", FullName = "Staff" },
                new StaffUser { Id = headId, Email = "head@chitkara.edu.in", FullName = "Head" },
                new StaffUser { Id = observerId, Email = "observer@chitkara.edu.in", FullName = "Observer" },
                new StaffUser { Id = instructorId, Email = "instructor@chitkara.edu.in", FullName = "Instructor" },
                new StaffUser { Id = attendantId, Email = "attendant@chitkara.edu.in", FullName = "Attendant" },
                new StaffUser { Id = otherHeadId, Email = "other-head@chitkara.edu.in", FullName = "Other Head" },
                new StaffUser { Id = adminId, Email = "admin@chitkara.edu.in", FullName = "Admin", IsSuperAdmin = true });
            db.StaffLabRoles.AddRange(
                new StaffLabRole { UserId = staffId, LabId = labId, Role = LabRole.LabIncharge },
                new StaffLabRole { UserId = instructorId, LabId = labId, Role = LabRole.LabInstructor },
                new StaffLabRole { UserId = attendantId, LabId = labId, Role = LabRole.LabAttendant });
            db.StaffDepartmentRoles.Add(new StaffDepartmentRole { UserId = headId, DepartmentId = departmentId, Role = DepartmentRole.DepartmentHead });
            db.StaffDepartmentRoles.Add(new StaffDepartmentRole { UserId = otherHeadId, DepartmentId = otherDepartmentId, Role = DepartmentRole.DepartmentHead });
            db.Courses.Add(new Course { Id = courseId, DepartmentId = otherDepartmentId, CourseCode = "OTHER-1", CourseName = "Other course", Vertical = "Test" });
            db.LabSettings.Add(new LabSettings());
            db.Students.Add(new Student
            {
                Id = studentId,
                RollNo = "2110999999",
                Email = "student@chitkara.edu.in",
                FullName = "Test Student",
                Program = "Test",
                Batch = "2026"
            });
            db.Issues.Add(new Issue
            {
                Id = issueId,
                LabId = labId,
                DepartmentId = departmentId,
                StudentId = studentId,
                IssueType = IssueType.Days,
                Status = IssueStatus.Requested,
                RequestedBy = staffId
            });
            await db.SaveChangesAsync();
        }

        var applicationConnection = new NpgsqlConnectionStringBuilder(ownerConnection)
        {
            Username = "labsoft_app",
            Password = "labsoft_test_password"
        }.ConnectionString;
        var configuration = new OpenIdConnectConfiguration();
        configuration.SigningKeys.Add(new RsaSecurityKey(rsa) { KeyId = "test-key" });
        factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development");
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Db"] = applicationConnection,
                ["Google:ClientIds:0"] = "web-client",
                ["Google:ClientIds:1"] = "android-client",
                ["Authentication:GoogleHostedDomain"] = "chitkara.edu.in",
                ["Authentication:MobileJwtSigningKey"] = Convert.ToBase64String(mobileSigningKey)
            }));
            builder.ConfigureServices(services =>
            {
                services.Remove(services.Single(descriptor => descriptor.ImplementationType == typeof(LabSoft.WebApi.OutboxScheduler)));
                services.RemoveAll<IConfigurationManager<OpenIdConnectConfiguration>>();
                services.AddSingleton<IConfigurationManager<OpenIdConnectConfiguration>>(new TestDiscovery(configuration));
                services.RemoveAll<TimeProvider>();
                services.AddSingleton<TimeProvider>(new FixedIssueClock());
                services.RemoveAll<IReportExportQueue>();
                services.AddSingleton<IReportExportQueue, TestReportExportQueue>();
            });
        });
    }

    public async Task DisposeAsync()
    {
        await factory.DisposeAsync();
        rsa.Dispose();
        await postgres.DisposeAsync();
    }

    [Fact]
    public async Task GoogleLogin_ValidatesSignedClaimsAndAccountBinding()
    {
        using var client = CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await Login(client, IssueToken(hostedDomain: "other.edu"))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Login(client, IssueToken(verified: false))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Login(client, IssueToken(audience: "wrong-client"))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Login(client, IssueToken(issuer: "https://evil.example"))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Login(client, IssueToken(expires: DateTime.UtcNow.AddMinutes(-1)))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Login(client, IssueToken(email: "unknown@chitkara.edu.in"))).StatusCode);

        var success = await Login(client, IssueToken());
        Assert.Equal(HttpStatusCode.OK, success.StatusCode);
        var cookie = Assert.Single(success.Headers.GetValues("Set-Cookie"), x => x.StartsWith("__Host-labsoft=", StringComparison.Ordinal));
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("secure", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=lax", cookie, StringComparison.OrdinalIgnoreCase);
        var body = await success.Content.ReadAsStringAsync();
        Assert.DoesNotContain("token", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("subject-one", body, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Forbidden, (await Login(client, IssueToken(subject: "subject-two"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/me")).StatusCode);
    }

    [Fact]
    public async Task MobileGoogleLogin_RefreshRotationReuseRevokesFamilyAndStudentsAreRefused()
    {
        using var client = CreateClient();
        using var loginResponse = await client.PostAsJsonAsync(
            "/api/auth/mobile/google",
            new { idToken = IssueToken() });

        Assert.Equal(HttpStatusCode.OK, loginResponse.StatusCode);
        var firstPair = await loginResponse.Content.ReadFromJsonAsync<JsonElement>();
        var firstAccessToken = firstPair.GetProperty("accessToken").GetString()!;
        var firstRefreshToken = firstPair.GetProperty("refreshToken").GetString()!;

        var handler = new JsonWebTokenHandler();
        var accessValidation = await handler.ValidateTokenAsync(firstAccessToken, new TokenValidationParameters
        {
            ValidIssuer = "labsoft-api",
            ValidAudience = "labsoft-mobile",
            IssuerSigningKey = new SymmetricSecurityKey(mobileSigningKey),
            ValidateLifetime = false
        });
        Assert.True(accessValidation.IsValid);
        Assert.Equal(staffId.ToString(), accessValidation.ClaimsIdentity.FindFirst("sub")?.Value);
        Assert.Equal("staff", accessValidation.ClaimsIdentity.FindFirst("kind")?.Value);
        var accessJwt = handler.ReadJsonWebToken(firstAccessToken);
        Assert.Equal(TimeSpan.FromMinutes(15), accessJwt.ValidTo - accessJwt.ValidFrom);
        using (var meRequest = new HttpRequestMessage(HttpMethod.Get, "/api/me"))
        {
            meRequest.Headers.Add("Authorization", $"Bearer {firstAccessToken}");
            using var meResponse = await client.SendAsync(meRequest);
            Assert.Equal(HttpStatusCode.OK, meResponse.StatusCode);
        }

        // Mutating calls from the app carry no antiforgery token; the bearer header replaces it.
        using (var mutatingRequest = new HttpRequestMessage(
            HttpMethod.Post, $"/api/stocktakes/{Guid.NewGuid()}/cancel"))
        {
            mutatingRequest.Headers.Add("Authorization", $"Bearer {firstAccessToken}");
            mutatingRequest.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
            using var mutatingResponse = await client.SendAsync(mutatingRequest);
            Assert.Equal(HttpStatusCode.NotFound, mutatingResponse.StatusCode);
        }

        await using (var db = NewOwnerContext())
        {
            var firstStoredToken = await db.RefreshTokens.SingleAsync(token =>
                token.TokenHash.SequenceEqual(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(firstRefreshToken))));
            Assert.Equal(TimeSpan.FromDays(30), firstStoredToken.ExpiresAt - firstStoredToken.CreatedAt);
            Assert.Null(firstStoredToken.UsedAt);
        }

        using var refreshResponse = await client.PostAsJsonAsync(
            "/api/auth/mobile/refresh",
            new { refreshToken = firstRefreshToken });
        Assert.Equal(HttpStatusCode.OK, refreshResponse.StatusCode);
        var secondPair = await refreshResponse.Content.ReadFromJsonAsync<JsonElement>();
        var secondRefreshToken = secondPair.GetProperty("refreshToken").GetString()!;
        Assert.NotEqual(firstRefreshToken, secondRefreshToken);

        using var reuseResponse = await client.PostAsJsonAsync(
            "/api/auth/mobile/refresh",
            new { refreshToken = firstRefreshToken });
        Assert.Equal(HttpStatusCode.Unauthorized, reuseResponse.StatusCode);

        await using (var db = NewOwnerContext())
        {
            var family = await db.RefreshTokens.OrderBy(token => token.CreatedAt).ToListAsync();
            Assert.Equal(2, family.Count);
            Assert.Single(family.Select(token => token.FamilyId).Distinct());
            Assert.All(family, token => Assert.NotNull(token.RevokedAt));
            Assert.Equal(1, family.Count(token => token.UsedAt is not null));
        }

        using var revokedRefreshResponse = await client.PostAsJsonAsync(
            "/api/auth/mobile/refresh",
            new { refreshToken = secondRefreshToken });
        Assert.Equal(HttpStatusCode.Unauthorized, revokedRefreshResponse.StatusCode);

        using var studentResponse = await client.PostAsJsonAsync(
            "/api/auth/mobile/google",
            new { idToken = IssueToken(email: "student@chitkara.edu.in", subject: "student-subject") });
        Assert.Equal(HttpStatusCode.Forbidden, studentResponse.StatusCode);

        using var unknownRefreshResponse = await client.PostAsJsonAsync(
            "/api/auth/mobile/refresh",
            new { refreshToken = "unknown-refresh-token" });
        Assert.Equal(HttpStatusCode.Unauthorized, unknownRefreshResponse.StatusCode);

        await using (var db = NewOwnerContext())
        {
            await db.StaffUsers.Where(user => user.Id == staffId)
                .ExecuteUpdateAsync(setters => setters.SetProperty(user => user.IsActive, false));
        }

        using var inactiveMeRequest = new HttpRequestMessage(HttpMethod.Get, "/api/me");
        inactiveMeRequest.Headers.Add("Authorization", $"Bearer {firstAccessToken}");
        using var inactiveMeResponse = await client.SendAsync(inactiveMeRequest);
        Assert.Equal(HttpStatusCode.Unauthorized, inactiveMeResponse.StatusCode);
    }

    [Fact]
    public async Task Me_ReturnsDepartmentHeadModesAndActiveInchargeAvailability()
    {
        using var client = CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/me")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Login(client, IssueToken(email: "head@chitkara.edu.in"))).StatusCode);
        var me = await client.GetFromJsonAsync<MeResponse>("/api/me");
        var lab = Assert.Single(me!.Labs);
        Assert.Equal(labId, lab.Id);
        Assert.True(lab.InchargeAvailable);
        Assert.Equal("view", lab.Permissions["items.edit"]);
        Assert.Equal("fallback", lab.Permissions["issue.days.approve"]);
        Assert.Equal("full", lab.Permissions["cost.view"]);
        Assert.DoesNotContain("departments.manage", lab.Permissions.Keys);
        await using (var db = NewOwnerContext())
        {
            await db.StaffUsers.Where(u => u.Id == staffId).ExecuteUpdateAsync(s => s.SetProperty(u => u.IsActive, false));
        }
        me = await client.GetFromJsonAsync<MeResponse>("/api/me");
        Assert.False(Assert.Single(me!.Labs).InchargeAvailable);
    }

    [Fact]
    public async Task AuthorizationMatrix_LabReadsAndStudentPortalMatchEveryPrincipal()
    {
        await using (var db = NewOwnerContext())
        {
            db.Labs.Add(new Lab
            {
                Id = foreignLabId,
                DepartmentId = otherDepartmentId,
                Code = "FOREIGN-LAB",
                ShortCode = "F",
                Name = "Foreign lab",
                Location = "Test"
            });
            db.StaffLabRoles.Add(new StaffLabRole
            {
                UserId = observerId,
                LabId = foreignLabId,
                Role = LabRole.LabIncharge
            });
            db.Units.Add(new Unit { Code = "pcs", Label = "pieces", AllowsFraction = false });
            db.Items.Add(new Item
            {
                Id = matrixItemId,
                LabId = labId,
                Sku = "MATRIX-ITEM",
                Name = "Authorization matrix item",
                Category = "Test",
                Kind = ItemKind.Returnable,
                Tracking = ItemTracking.Bulk,
                UnitCode = "pcs",
                AverageUnitCost = 10m
            });
            await db.SaveChangesAsync();
        }

        var actors = new[]
        {
            new MatrixActor("SuperAdmin", "admin@chitkara.edu.in", "matrix-admin", HttpStatusCode.OK),
            new MatrixActor("DepartmentHeadOwn", "head@chitkara.edu.in", "matrix-head-own", HttpStatusCode.OK),
            new MatrixActor("DepartmentHeadOther", "other-head@chitkara.edu.in", "matrix-head-other", HttpStatusCode.Forbidden),
            new MatrixActor("Incharge", "staff@chitkara.edu.in", "matrix-incharge", HttpStatusCode.OK),
            new MatrixActor("Instructor", "instructor@chitkara.edu.in", "matrix-instructor", HttpStatusCode.OK),
            new MatrixActor("Attendant", "attendant@chitkara.edu.in", "matrix-attendant", HttpStatusCode.OK),
            new MatrixActor("ForeignLabStaff", "observer@chitkara.edu.in", "matrix-foreign", HttpStatusCode.Forbidden),
            new MatrixActor("Student", "student@chitkara.edu.in", "matrix-student", HttpStatusCode.Forbidden)
        };

        foreach (var actor in actors)
        {
            using var client = CreateClient();
            Assert.Equal(HttpStatusCode.OK, (await Login(client, IssueToken(actor.Email, actor.Subject))).StatusCode);

            var items = await client.GetAsync($"/api/labs/{labId}/items");
            Assert.Equal(actor.ExpectedLabReadStatus, items.StatusCode);

            var profile = await client.GetAsync("/api/students/me");
            Assert.Equal(actor.Name == "Student" ? HttpStatusCode.OK : HttpStatusCode.Forbidden, profile.StatusCode);

            var departments = await client.GetAsync("/api/departments");
            Assert.Equal(actor.Name == "Student" ? HttpStatusCode.Forbidden : HttpStatusCode.OK, departments.StatusCode);
        }

        using var anonymous = CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync($"/api/labs/{labId}/items")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/students/me")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/departments")).StatusCode);
    }

    [Fact]
    public async Task Session_RequiresAntiforgeryAndLogoutRevokesStoredTicket()
    {
        using var client = CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await Login(client, IssueToken(audience: "android-client"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync("/api/auth/logout", null)).StatusCode);
        var csrf = await client.GetFromJsonAsync<AntiforgeryResponse>("/api/antiforgery");
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/logout");
        request.Headers.Add("X-CSRF-TOKEN", csrf!.RequestToken);
        Assert.Equal(HttpStatusCode.NoContent, (await client.SendAsync(request)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/me")).StatusCode);
        await using var db = NewOwnerContext();
        Assert.Equal(0, await db.Database.SqlQueryRaw<int>("SELECT count(*)::int AS \"Value\" FROM auth_sessions").SingleAsync());
    }

    [Fact]
    public async Task Login_IsRateLimited()
    {
        using var client = CreateClient();
        for (var i = 0; i < 10; i++)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await Login(client, IssueToken(verified: false))).StatusCode);
        }
        Assert.Equal(HttpStatusCode.TooManyRequests, (await Login(client, IssueToken())).StatusCode);
    }

    [Fact]
    public async Task InchargeAbsence_AuthorizesDepartmentHeadAuditsChangesAndUpdatesAvailability()
    {
        using var client = CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await Login(client, IssueToken(email: "head@chitkara.edu.in"))).StatusCode);

        Assert.Equal(HttpStatusCode.Forbidden,
            (await ApproveIssueAsync(client, "head-approve-while-incharge-available")).StatusCode);

        var absentUntil = DateTimeOffset.UtcNow.AddDays(1);
        Assert.Equal(HttpStatusCode.NoContent,
            (await SetAbsenceAsync(client, "head-set-absence", absentUntil)).StatusCode);
        var me = await client.GetFromJsonAsync<MeResponse>("/api/me");
        Assert.False(Assert.Single(me!.Labs).InchargeAvailable);

        Assert.Equal(HttpStatusCode.NoContent,
            (await ApproveIssueAsync(client, "head-approve-as-fallback")).StatusCode);
        await using (var db = NewOwnerContext())
        {
            var issue = await db.Issues.AsNoTracking().SingleAsync(record => record.Id == issueId);
            Assert.Equal(IssueStatus.Approved, issue.Status);
            Assert.Equal(headId, issue.ApprovedBy);
            Assert.True(issue.IsFallback);

            var audit = await db.AdminAuditLog.AsNoTracking()
                .Where(entry => entry.ActorId == headId && entry.EntityId == staffId)
                .OrderBy(entry => entry.Sequence)
                .ToListAsync();
            var entry = Assert.Single(audit);
            Assert.Equal("InchargeAbsenceChanged", entry.Action);
            Assert.Equal("staff_lab_roles", entry.Entity);
            Assert.Equal(staffId, entry.EntityId);
            Assert.Equal(
                absentUntil.ToUnixTimeMilliseconds(),
                new DateTimeOffset(entry.After!.RootElement.GetProperty("absentUntil").GetDateTime()).ToUnixTimeMilliseconds());
        }

        Assert.Equal(HttpStatusCode.BadRequest,
            (await SetAbsenceAsync(client, "head-invalid-absence", DateTimeOffset.UtcNow.AddDays(61))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent,
            (await SetAbsenceAsync(client, "head-clear-absence", null)).StatusCode);
        me = await client.GetFromJsonAsync<MeResponse>("/api/me");
        Assert.True(Assert.Single(me!.Labs).InchargeAvailable);

        await using (var db = NewOwnerContext())
        {
            Assert.Equal(2, await db.AdminAuditLog.AsNoTracking()
                .CountAsync(entry => entry.ActorId == headId && entry.EntityId == staffId));
        }

        using var observer = CreateClient();
        Assert.Equal(HttpStatusCode.OK,
            (await Login(observer, IssueToken(email: "observer@chitkara.edu.in", subject: "observer-subject"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await SetAbsenceAsync(observer, "observer-set-absence", absentUntil)).StatusCode);
    }

    [Fact]
    public async Task DepartmentArchiveAndLabCreation_RespectDepartmentOwnership()
    {
        using var head = CreateClient();
        using var admin = CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await Login(head, IssueToken(email: "head@chitkara.edu.in", subject: "head"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Login(admin, IssueToken(email: "admin@chitkara.edu.in", subject: "admin"))).StatusCode);
        var lab = new LabRequest("NEW-LAB", "NEW", "New lab", null, "Room");
        Assert.Equal(HttpStatusCode.Forbidden, (await Mutate(head, HttpMethod.Post, $"/api/departments/{otherDepartmentId}/labs", lab)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await Mutate(head, HttpMethod.Post, $"/api/departments/{departmentId}/labs", lab)).StatusCode);
        var archive = await Mutate(admin, HttpMethod.Post, $"/api/departments/{departmentId}/archive");
        Assert.Equal(HttpStatusCode.Conflict, archive.StatusCode);
        Assert.Contains("active_labs", await archive.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Departments_AdminCreatesUpdatesAppointsHeadAndArchivesEmptyDepartment()
    {
        using var admin = CreateClient();
        using var head = CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await Login(admin, IssueToken(email: "admin@chitkara.edu.in", subject: "admin"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Login(head, IssueToken(email: "head@chitkara.edu.in", subject: "head"))).StatusCode);
        var department = new DepartmentRequest("NEW", "New department", null, null);
        Assert.Equal(HttpStatusCode.Forbidden, (await Mutate(head, HttpMethod.Post, "/api/departments", department)).StatusCode);
        var created = await Mutate(admin, HttpMethod.Post, "/api/departments", department);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var createdDepartment = await created.Content.ReadFromJsonAsync<DepartmentResponse>();
        Assert.NotNull(createdDepartment);
        var path = $"/api/departments/{createdDepartment.Id}";
        Assert.Equal(HttpStatusCode.OK, (await Mutate(admin, HttpMethod.Put, path, department with { Name = "Updated" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Mutate(admin, HttpMethod.Put, $"{path}/heads/{headId}")).StatusCode);
        await using (var db = NewOwnerContext())
        {
            Assert.True(await db.StaffDepartmentRoles.AnyAsync(x => x.UserId == headId && x.DepartmentId == createdDepartment.Id));
            Assert.True(await db.AdminAuditLog.AnyAsync(x => x.EntityId == headId && x.Action == "DepartmentHeadAppointed"));
        }
        Assert.Equal(HttpStatusCode.OK, (await Mutate(admin, HttpMethod.Post, $"{path}/archive")).StatusCode);
    }

    [Fact]
    public async Task Mappings_UseLabDepartmentAuthorizationAndAllowOnlyOnePrimaryActiveCourse()
    {
        using var labHead = CreateClient();
        using var courseHead = CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await Login(labHead, IssueToken(email: "head@chitkara.edu.in", subject: "head"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Login(courseHead, IssueToken(email: "other-head@chitkara.edu.in", subject: "other"))).StatusCode);
        var path = $"/api/labs/{labId}/courses/{courseId}";
        Assert.Equal(HttpStatusCode.Forbidden, (await Mutate(courseHead, HttpMethod.Put, path, new MappingRequest(true))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Mutate(labHead, HttpMethod.Put, path, new MappingRequest(true))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Mutate(courseHead, HttpMethod.Delete, path)).StatusCode);

        var secondId = Guid.CreateVersion7();
        await using (var db = NewOwnerContext())
        {
            db.Courses.Add(new Course
            {
                Id = secondId,
                DepartmentId = departmentId,
                CourseCode = "SECOND",
                CourseName = "Second",
                Vertical = "Test"
            });
            await db.SaveChangesAsync();
        }
        Assert.Equal(HttpStatusCode.Conflict,
            (await Mutate(labHead, HttpMethod.Put, $"/api/labs/{labId}/courses/{secondId}", new MappingRequest(true))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Mutate(courseHead, HttpMethod.Post,
            $"/api/departments/{otherDepartmentId}/courses/{courseId}/deactivate")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await Mutate(labHead, HttpMethod.Put, path, new MappingRequest(false))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Mutate(labHead, HttpMethod.Delete, path)).StatusCode);

        var thirdId = Guid.CreateVersion7();
        await using (var db = NewOwnerContext())
        {
            db.Courses.Add(new Course { Id = thirdId, DepartmentId = departmentId, CourseCode = "THIRD",
                CourseName = "Third", Vertical = "Test" });
            await db.SaveChangesAsync();
        }
        var results = await Task.WhenAll(
            Mutate(labHead, HttpMethod.Put, $"/api/labs/{labId}/courses/{secondId}", new MappingRequest(true)),
            Mutate(labHead, HttpMethod.Put, $"/api/labs/{labId}/courses/{thirdId}", new MappingRequest(true)));
        Assert.Single(results, response => response.StatusCode == HttpStatusCode.OK);
        Assert.Single(results, response => response.StatusCode == HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task LabMove_RequiresAdminAndPreservesHistoryMappingsAndAudits()
    {
        var itemId = Guid.CreateVersion7();
        var locationId = Guid.CreateVersion7();
        await using (var db = NewOwnerContext())
        {
            db.Units.Add(new Unit { Code = "pcs", Label = "Pieces" });
            db.LabCourseMappings.Add(new LabCourseMapping { LabId = labId, CourseId = courseId });
            db.StaffLabRoles.Add(new StaffLabRole { LabId = labId, UserId = headId, Role = LabRole.LabInstructor });
            db.StorageLocations.Add(new StorageLocation
            {
                Id = locationId,
                LabId = labId,
                Level = StorageLocationLevel.Almirah,
                Code = "LOCATION"
            });
            var item = new Item
            {
                Id = itemId,
                LabId = labId,
                Sku = "ITEM",
                Name = "Item",
                Category = "Test",
                Kind = ItemKind.Returnable,
                Tracking = ItemTracking.Bulk,
                UnitCode = "pcs"
            };
            db.Items.Add(item);
            await db.SaveChangesAsync();
            await new LedgerWriter(db).ApplyAsync(item, null, StockAction.OpeningBalance, 1, 1,
                "Test", itemId, departmentId);
            await db.SaveChangesAsync();
        }
        using var head = CreateClient();
        using var admin = CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await Login(head, IssueToken(email: "head@chitkara.edu.in", subject: "head"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Login(admin, IssueToken(email: "admin@chitkara.edu.in", subject: "admin"))).StatusCode);
        var settings = new SettingsRequest(120, 60, 7, 60, new TimeOnly(9, 0), new TimeOnly(17, 0), [1, 2, 3, 4, 5]);
        Assert.Equal(HttpStatusCode.OK, (await Mutate(head, HttpMethod.Put, $"/api/labs/{labId}/settings", settings)).StatusCode);
        var path = $"/api/labs/{labId}/move-to/{otherDepartmentId}";
        Assert.Equal(HttpStatusCode.Forbidden, (await Mutate(head, HttpMethod.Post, path)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Mutate(admin, HttpMethod.Post, path)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Mutate(head, HttpMethod.Put, $"/api/labs/{labId}/settings", settings)).StatusCode);
        await using var verify = NewOwnerContext();
        Assert.Equal(otherDepartmentId, (await verify.Labs.SingleAsync(x => x.Id == labId)).DepartmentId);
        Assert.Equal(departmentId, (await verify.Issues.SingleAsync(x => x.Id == issueId)).DepartmentId);
        Assert.Equal(departmentId, (await verify.StockLedger.SingleAsync(x => x.ItemId == itemId)).DepartmentId);
        Assert.True(await verify.LabCourseMappings.AnyAsync(x => x.LabId == labId && x.CourseId == courseId));
        Assert.True(await verify.StorageLocations.AnyAsync(x => x.Id == locationId && x.LabId == labId));
        Assert.True(await verify.StaffLabRoles.AnyAsync(x => x.LabId == labId && x.UserId == headId));
        var audit = await verify.AdminAuditLog.SingleAsync(x => x.EntityId == labId && x.Action == "LabMoved");
        Assert.Equal(adminId, audit.ActorId);
        Assert.Equal(departmentId, audit.Before!.RootElement.GetProperty("departmentId").GetGuid());
        Assert.Equal(otherDepartmentId, audit.After!.RootElement.GetProperty("departmentId").GetGuid());
    }

    [Fact]
    public async Task LabArchive_RequiresNoOpenIssuesIncidentsStockOrAssets()
    {
        using var head = CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await Login(head, IssueToken(email: "head@chitkara.edu.in", subject: "head"))).StatusCode);
        using var otherHead = CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await Login(otherHead, IssueToken(email: "other-head@chitkara.edu.in", subject: "other"))).StatusCode);
        var path = $"/api/labs/{labId}/archive";
        Assert.Equal(HttpStatusCode.Forbidden, (await Mutate(otherHead, HttpMethod.Post, path)).StatusCode);
        async Task AssertConflict(string reason)
        {
            var response = await Mutate(head, HttpMethod.Post, path);
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            Assert.Contains(reason, await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }
        await AssertConflict("open_issues");
        var itemId = Guid.CreateVersion7();
        var lineId = Guid.CreateVersion7();
        var incidentId = Guid.CreateVersion7();
        var assetId = Guid.CreateVersion7();
        await using (var db = NewOwnerContext())
        {
            await db.Issues.Where(x => x.Id == issueId).ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, IssueStatus.Rejected));
            db.Units.Add(new Unit { Code = "pcs", Label = "Pieces" });
            var item = new Item
            {
                Id = itemId,
                LabId = labId,
                Sku = "ITEM",
                Name = "Item",
                Category = "Test",
                Kind = ItemKind.Returnable,
                Tracking = ItemTracking.Bulk,
                UnitCode = "pcs"
            };
            db.Items.Add(item);
            await db.SaveChangesAsync();
            await new LedgerWriter(db).ApplyAsync(item, null, StockAction.OpeningBalance, 1, 1, "Test", itemId, departmentId);
            db.IssueLines.Add(new IssueLine { Id = lineId, IssueId = issueId, LabId = labId, ItemId = itemId, QuantityIssued = 1 });
            db.Incidents.Add(new Incident
            {
                Id = incidentId,
                LabId = labId,
                IssueLineId = lineId,
                Type = IncidentType.Damaged,
                Quantity = 1,
                Notes = "test",
                ReportedBy = staffId
            });
            await db.SaveChangesAsync();
        }
        await AssertConflict("open_incidents");
        await using (var db = NewOwnerContext())
            await db.Incidents.Where(x => x.Id == incidentId).ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, IncidentStatus.Recovered));
        await AssertConflict("stock_remaining");
        await using (var db = NewOwnerContext())
        {
            var item = await db.Items.SingleAsync(x => x.Id == itemId);
            await new LedgerWriter(db).ApplyAsync(item, null, StockAction.StocktakeAdjustment, -1, -1, "Test", itemId, departmentId);
            db.AssetUnits.Add(new AssetUnit { Id = assetId, ItemId = itemId, LabId = labId, AssetTag = "TEST-ASSET" });
            await db.SaveChangesAsync();
        }
        await AssertConflict("stock_remaining");
        await using (var db = NewOwnerContext())
            await db.AssetUnits.Where(x => x.Id == assetId).ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, AssetUnitStatus.WrittenOff));
        var poId = Guid.CreateVersion7();
        await using (var db = NewOwnerContext())
        {
            db.PurchaseOrders.Add(new PurchaseOrder
            {
                Id = poId,
                LabId = labId,
                PoNumber = "PO-1",
                VendorName = "Vendor",
                Status = PurchaseOrderStatus.Draft,
                RequestedBy = staffId
            });
            await db.SaveChangesAsync();
        }
        await AssertConflict("open_purchase_orders");
        await using (var db = NewOwnerContext())
            await db.PurchaseOrders.Where(x => x.Id == poId).ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, PurchaseOrderStatus.Cancelled));
        Assert.Equal(HttpStatusCode.OK, (await Mutate(head, HttpMethod.Post, path)).StatusCode);
        await using var verify = NewOwnerContext();
        Assert.Equal(LabStatus.Archived, (await verify.Labs.SingleAsync(x => x.Id == labId)).Status);
        Assert.False(await verify.StaffLabRoles.AnyAsync(x => x.LabId == labId));
        Assert.True(await verify.AdminAuditLog.AnyAsync(x => x.Action == "LabAssignmentEnded" && x.EntityId == staffId));
    }

    [Fact]
    public async Task CoursesAndSettings_EnforceOwnershipAndValidateOverrides()
    {
        using var head = CreateClient();
        using var incharge = CreateClient();
        using var otherHead = CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await Login(head, IssueToken(email: "head@chitkara.edu.in", subject: "head"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Login(incharge, IssueToken(email: "staff@chitkara.edu.in", subject: "incharge"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Login(otherHead, IssueToken(email: "other-head@chitkara.edu.in", subject: "other"))).StatusCode);
        var course = new CourseRequest("MY-COURSE", "My course", "Test");
        Assert.Equal(HttpStatusCode.Forbidden, (await Mutate(head, HttpMethod.Post,
            $"/api/departments/{otherDepartmentId}/courses", course)).StatusCode);
        var created = await Mutate(head, HttpMethod.Post, $"/api/departments/{departmentId}/courses", course);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var createdCourse = await created.Content.ReadFromJsonAsync<CourseResponse>();
        Assert.NotNull(createdCourse);
        var coursePath = $"/api/departments/{departmentId}/courses/{createdCourse.Id}";
        Assert.Equal(HttpStatusCode.Forbidden, (await Mutate(otherHead, HttpMethod.Put, coursePath, course)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Mutate(head, HttpMethod.Put, coursePath, course with { CourseName = "Updated" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Mutate(head, HttpMethod.Post, $"{coursePath}/deactivate")).StatusCode);
        await using (var db = NewOwnerContext())
            Assert.False((await db.Courses.SingleAsync(x => x.Id == createdCourse.Id)).IsActive);

        var settings = await incharge.GetFromJsonAsync<SettingsResponse>($"/api/labs/{labId}/settings");
        Assert.NotNull(settings);
        Assert.Null(settings.LabId);
        var request = new SettingsRequest(120, 60, 7, 60, new TimeOnly(9, 0), new TimeOnly(17, 0), [1, 2, 3, 4, 5]);
        Assert.Equal(HttpStatusCode.Forbidden, (await Mutate(otherHead, HttpMethod.Put, $"/api/labs/{labId}/settings", request)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Mutate(incharge, HttpMethod.Put,
            $"/api/labs/{labId}/settings", request with { DaysDefault = 61 })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Mutate(incharge, HttpMethod.Put, $"/api/labs/{labId}/settings", request)).StatusCode);
        settings = await incharge.GetFromJsonAsync<SettingsResponse>($"/api/labs/{labId}/settings");
        Assert.Equal(labId, settings!.LabId);
        Assert.Equal(60, settings.DaysMax);
    }

    [Fact]
    public async Task StudentProfile_StudentReadsOnlyOwnHoldsAndCanUpdateOnlyContactPreferences()
    {
        var otherStudentId = Guid.CreateVersion7();
        await using (var db = NewOwnerContext())
        {
            db.Students.Add(new Student
            {
                Id = otherStudentId,
                RollNo = "2110999998",
                Email = "other-student@chitkara.edu.in",
                FullName = "Other Student",
                Program = "Test",
                Batch = "2026"
            });
            db.StudentHolds.AddRange(
                new StudentHold { StudentId = studentId, LabId = labId, Reason = StudentHoldReason.Manual },
                new StudentHold { StudentId = studentId, LabId = null, Reason = StudentHoldReason.Overdue },
                new StudentHold { StudentId = otherStudentId, LabId = null, Reason = StudentHoldReason.Damage });
            await db.SaveChangesAsync();
        }

        using var client = CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await Login(client,
            IssueToken(email: "student@chitkara.edu.in", subject: "student-subject"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/students/lookup?roll=2110999999")).StatusCode);

        var profile = await client.GetFromJsonAsync<JsonElement>("/api/students/me");
        Assert.Equal(studentId, profile.GetProperty("id").GetGuid());
        Assert.Equal("Test Student", profile.GetProperty("fullName").GetString());
        Assert.Equal(2, profile.GetProperty("activeHolds").GetArrayLength());
        var defaultPrefs = profile.GetProperty("notifyPrefs");
        Assert.True(defaultPrefs.GetProperty("predue").GetBoolean());
        Assert.True(defaultPrefs.GetProperty("receipts").GetBoolean());

        var updated = await Mutate(client, HttpMethod.Patch, "/api/students/me", new
        {
            phone = "+919876543210",
            notifyPrefs = new { predue = false, receipts = false },
            fullName = "Attempted Name Change",
            isActive = false
        });
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        var updatedProfile = await updated.Content.ReadFromJsonAsync<StudentProfileResponse>();
        Assert.NotNull(updatedProfile);
        Assert.False(updatedProfile.NotifyPrefs.GetProperty("predue").GetBoolean());
        Assert.False(updatedProfile.NotifyPrefs.GetProperty("receipts").GetBoolean());

        await using var verify = NewOwnerContext();
        var student = await verify.Students.AsNoTracking().SingleAsync(record => record.Id == studentId);
        Assert.Equal("+919876543210", student.Phone);
        Assert.False(student.NotifyPrefs.RootElement.GetProperty("predue").GetBoolean());
        Assert.False(student.NotifyPrefs.RootElement.GetProperty("receipts").GetBoolean());
        Assert.Equal("Test Student", student.FullName);
        Assert.True(student.IsActive);

        Assert.Equal(HttpStatusCode.BadRequest,
            (await Mutate(client, HttpMethod.Patch, "/api/students/me", new { phone = "12345" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await Mutate(client, HttpMethod.Patch, "/api/students/me",
                new { notifyPrefs = new { overdue = false } })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await Mutate(client, HttpMethod.Patch, "/api/students/me",
                new { notifyPrefs = new { predue = "false" } })).StatusCode);
    }

    [Fact]
    public async Task StudentLookup_IsStaffOnlyAndRateLimited()
    {
        await using (var db = NewOwnerContext())
        {
            await db.Issues.Where(issue => issue.Id == issueId).ExecuteUpdateAsync(setters => setters
                .SetProperty(issue => issue.Status, IssueStatus.Issued)
                .SetProperty(issue => issue.IssuedAt, DateTime.UtcNow)
                .SetProperty(issue => issue.DueAt, DateTime.UtcNow.AddHours(1)));
            db.StudentHolds.Add(new StudentHold
            {
                StudentId = studentId,
                LabId = labId,
                Reason = StudentHoldReason.Manual
            });
            await db.SaveChangesAsync();
        }

        using var client = CreateClient();
        Assert.Equal(HttpStatusCode.OK,
            (await Login(client, IssueToken(subject: "staff-subject"))).StatusCode);

        var lookupResponse = await client.GetAsync("/api/students/lookup?roll=2110999999");
        Assert.Equal(HttpStatusCode.OK, lookupResponse.StatusCode);
        var lookup = await lookupResponse.Content.ReadFromJsonAsync<StudentLookupResponse>();
        Assert.NotNull(lookup);
        Assert.Equal(studentId, lookup.Id);
        Assert.Equal("2110999999", lookup.RollNo);
        Assert.Single(lookup.ActiveHolds);
        Assert.Single(lookup.OpenIssues);

        for (var i = 1; i < 10; i++)
        {
            Assert.Equal(HttpStatusCode.OK,
                (await client.GetAsync("/api/students/lookup?roll=2110999999")).StatusCode);
        }

        Assert.Equal(HttpStatusCode.TooManyRequests,
            (await client.GetAsync("/api/students/lookup?roll=2110999999")).StatusCode);
    }

    [Fact]
    public async Task InventoryScan_ResolvesTypedCodesAndHidesForeignLabAndCosts()
    {
        var foreignLabId = Guid.CreateVersion7();
        var secondLabItemId = Guid.CreateVersion7();
        var almirahId = Guid.CreateVersion7();
        var shelfId = Guid.CreateVersion7();
        var boxId = Guid.CreateVersion7();
        var itemId = Guid.CreateVersion7();
        var assetId = Guid.CreateVersion7();
        var secondLabAssetId = Guid.CreateVersion7();
        const string boxCode = "T13-BOX-01";

        await using (var db = NewOwnerContext())
        {
            if (!await db.Units.AnyAsync(unit => unit.Code == "pcs"))
            {
                db.Units.Add(new Unit { Code = "pcs", Label = "Pieces" });
            }

            db.Labs.Add(new Lab
            {
                Id = foreignLabId,
                DepartmentId = otherDepartmentId,
                Code = $"T13-{Guid.CreateVersion7():N}",
                ShortCode = $"T{Guid.CreateVersion7():N}"[..8],
                Name = "Foreign test lab",
                Location = "Test"
            });
            db.StaffLabRoles.Add(new StaffLabRole
            {
                UserId = observerId,
                LabId = labId,
                Role = LabRole.LabInstructor
            });
            db.StaffLabRoles.Add(new StaffLabRole
            {
                UserId = staffId,
                LabId = foreignLabId,
                Role = LabRole.LabIncharge
            });
            db.StorageLocations.AddRange(
                new StorageLocation
                {
                    Id = almirahId,
                    LabId = labId,
                    Level = StorageLocationLevel.Almirah,
                    Code = $"T13-ALM-{Guid.CreateVersion7():N}"
                },
                new StorageLocation
                {
                    Id = shelfId,
                    LabId = labId,
                    Level = StorageLocationLevel.Shelf,
                    ParentId = almirahId,
                    Code = $"T13-SHF-{Guid.CreateVersion7():N}"
                },
                new StorageLocation
                {
                    Id = boxId,
                    LabId = labId,
                    Level = StorageLocationLevel.Box,
                    ParentId = shelfId,
                    Code = boxCode
                });
            db.Items.AddRange(
                new Item
                {
                    Id = itemId,
                    LabId = labId,
                    Sku = "T13-ITEM",
                    Name = "Test item",
                    Category = "Test",
                    Kind = ItemKind.Returnable,
                    Tracking = ItemTracking.Serialised,
                    UnitCode = "pcs",
                    LocationId = boxId,
                    AverageUnitCost = 25.5m
                },
                new Item
                {
                    Id = secondLabItemId,
                    LabId = foreignLabId,
                    Sku = "T13-ITEM",
                    Name = "Second lab item",
                    Category = "Test",
                    Kind = ItemKind.Returnable,
                    Tracking = ItemTracking.Serialised,
                    UnitCode = "pcs"
                });
            db.AssetUnits.AddRange(
                new AssetUnit
                {
                    Id = assetId,
                    ItemId = itemId,
                    LabId = labId,
                    AssetTag = "T13-ASSET",
                    SerialNo = "SERIAL-13",
                    AcquisitionCost = 45.25m
                },
                new AssetUnit
                {
                    Id = secondLabAssetId,
                    ItemId = secondLabItemId,
                    LabId = foreignLabId,
                    AssetTag = "T13-ASSET-B",
                    SerialNo = "SERIAL-13-B",
                    AcquisitionCost = 55.25m
                });
            await db.SaveChangesAsync();
        }

        using var incharge = CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await Login(incharge, IssueToken())).StatusCode);
        using var observer = CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await Login(observer,
            IssueToken(email: "observer@chitkara.edu.in", subject: "observer-subject"))).StatusCode);

        var itemScan = await incharge.GetFromJsonAsync<JsonElement>(
            $"/api/labs/{labId}/scan/LS1:I:T13-ITEM");
        Assert.Equal("item", itemScan.GetProperty("type").GetString());
        Assert.Equal(itemId, itemScan.GetProperty("item").GetProperty("id").GetGuid());
        Assert.Equal("T13-ITEM", itemScan.GetProperty("item").GetProperty("sku").GetString());
        Assert.Equal(25.5m, itemScan.GetProperty("item").GetProperty("averageUnitCost").GetDecimal());

        var secondLabItemScan = await incharge.GetFromJsonAsync<JsonElement>(
            $"/api/labs/{foreignLabId}/scan/LS1:I:T13-ITEM");
        Assert.Equal("item", secondLabItemScan.GetProperty("type").GetString());
        Assert.Equal(secondLabItemId, secondLabItemScan.GetProperty("item").GetProperty("id").GetGuid());

        var assetScan = await incharge.GetFromJsonAsync<JsonElement>(
            $"/api/labs/{labId}/scan/LS1:A:T13-ASSET");
        Assert.Equal("asset", assetScan.GetProperty("type").GetString());
        Assert.Equal("T13-ASSET", assetScan.GetProperty("assetUnit").GetProperty("assetTag").GetString());

        var assetFromWrongLab = await incharge.GetAsync(
            $"/api/labs/{labId}/scan/LS1:A:T13-ASSET-B");
        Assert.Equal(HttpStatusCode.NotFound, assetFromWrongLab.StatusCode);
        var secondLabAssetScan = await incharge.GetFromJsonAsync<JsonElement>(
            $"/api/labs/{foreignLabId}/scan/LS1:A:T13-ASSET-B");
        Assert.Equal("asset", secondLabAssetScan.GetProperty("type").GetString());
        Assert.Equal("T13-ASSET-B", secondLabAssetScan.GetProperty("assetUnit").GetProperty("assetTag").GetString());

        var locationScan = await incharge.GetFromJsonAsync<JsonElement>(
            $"/api/labs/{labId}/scan/LS1:L:{boxCode}");
        Assert.Equal("location", locationScan.GetProperty("type").GetString());
        Assert.Equal("Box", locationScan.GetProperty("location").GetProperty("level").GetString());

        var studentScan = await incharge.GetFromJsonAsync<JsonElement>(
            $"/api/labs/{labId}/scan/2110999999");
        Assert.Equal("student", studentScan.GetProperty("type").GetString());
        Assert.Equal("2110999999", studentScan.GetProperty("student").GetProperty("rollNo").GetString());

        var unauthorizedLabScan = await observer.GetAsync(
            $"/api/labs/{foreignLabId}/scan/LS1:I:T13-ITEM");
        Assert.Equal(HttpStatusCode.NotFound, unauthorizedLabScan.StatusCode);

        var hiddenCost = await observer.GetFromJsonAsync<JsonElement>(
            $"/api/labs/{labId}/scan/LS1:I:T13-ITEM");
        Assert.False(hiddenCost.GetProperty("item").TryGetProperty("averageUnitCost", out _));
        var hiddenAssetCost = await observer.GetFromJsonAsync<JsonElement>(
            $"/api/labs/{labId}/scan/LS1:A:T13-ASSET");
        Assert.False(hiddenAssetCost.GetProperty("assetUnit").TryGetProperty("acquisitionCost", out _));

        var itemList = await observer.GetFromJsonAsync<JsonElement>($"/api/labs/{labId}/items");
        Assert.Contains(itemList.EnumerateArray(), entry =>
            entry.GetProperty("id").GetGuid() == itemId &&
            !entry.TryGetProperty("averageUnitCost", out _));

        var locationTree = await incharge.GetFromJsonAsync<JsonElement>($"/api/labs/{labId}/locations");
        var root = Assert.Single(locationTree.EnumerateArray(), entry =>
            entry.GetProperty("id").GetGuid() == almirahId);
        var shelf = Assert.Single(root.GetProperty("children").EnumerateArray());
        var box = Assert.Single(shelf.GetProperty("children").EnumerateArray());
        Assert.Equal(boxId, box.GetProperty("id").GetGuid());

        var createItemResponse = await Mutate(incharge, HttpMethod.Post, $"/api/labs/{labId}/items", new
        {
            sku = "T13-CREATED",
            name = "Created item",
            description = (string?)null,
            category = "Test",
            kind = "Returnable",
            tracking = "Bulk",
            unitCode = "pcs",
            locationId = boxId,
            minThreshold = 2m,
            maxQtyPerStudent = 4m,
            batchNo = (string?)null,
            expiryDate = (DateOnly?)null,
            totalQty = 9m,
            availableQty = 9m,
            averageUnitCost = 99m
        });
        Assert.Equal(HttpStatusCode.Created, createItemResponse.StatusCode);
        var createdItem = await createItemResponse.Content.ReadFromJsonAsync<JsonElement>();
        var createdItemId = createdItem.GetProperty("id").GetGuid();
        Assert.Equal($"/api/labs/{labId}/items/{createdItemId}",
            createItemResponse.Headers.Location?.OriginalString);

        await using var verify = NewOwnerContext();
        var persistedItem = await verify.Items.AsNoTracking().SingleAsync(record => record.Id == createdItemId);
        Assert.Equal(0m, persistedItem.TotalQty);
        Assert.Equal(0m, persistedItem.AvailableQty);
        Assert.Equal(0m, persistedItem.AverageUnitCost);
        Assert.Equal(4m, persistedItem.MaxQtyPerStudent);
        Assert.Equal(4m, createdItem.GetProperty("maxQtyPerStudent").GetDecimal());

        var updateItemResponse = await Mutate(incharge, HttpMethod.Put,
            $"/api/labs/{labId}/items/{createdItemId}", new
            {
                sku = "T13-CREATED",
                name = "Updated item",
                description = (string?)null,
                category = "Test",
                kind = "Returnable",
                tracking = "Bulk",
                unitCode = "pcs",
                locationId = boxId,
                minThreshold = 3m,
                maxQtyPerStudent = 5m,
                batchNo = (string?)null,
                expiryDate = (DateOnly?)null,
                totalQty = 7m,
                availableQty = 7m,
                averageUnitCost = 101m
            });
        Assert.Equal(HttpStatusCode.OK, updateItemResponse.StatusCode);
        var getItemResponse = await incharge.GetFromJsonAsync<JsonElement>(
            $"/api/labs/{labId}/items/{createdItemId}");
        Assert.Equal("Updated item", getItemResponse.GetProperty("name").GetString());
        Assert.Equal(5m, getItemResponse.GetProperty("maxQtyPerStudent").GetDecimal());
        await using (var verifyUpdate = NewOwnerContext())
        {
            var updatedItem = await verifyUpdate.Items.AsNoTracking()
                .SingleAsync(record => record.Id == createdItemId);
            Assert.Equal(0m, updatedItem.TotalQty);
            Assert.Equal(0m, updatedItem.AvailableQty);
            Assert.Equal(3m, updatedItem.MinThreshold);
            Assert.Equal(0m, updatedItem.AverageUnitCost);
            Assert.Equal(5m, updatedItem.MaxQtyPerStudent);
            Assert.Equal(2, await verifyUpdate.AdminAuditLog.CountAsync(entry =>
                entry.EntityId == createdItemId && entry.Action == "item.limit.update"));
        }

        var createdAlmirahResponse = await Mutate(incharge, HttpMethod.Post,
            $"/api/labs/{labId}/locations", new
            {
                level = "Almirah",
                parentId = (Guid?)null,
                code = "T13-NEW-ALM",
                description = "Created by API"
            });
        Assert.Equal(HttpStatusCode.Created, createdAlmirahResponse.StatusCode);
        var createdAlmirah = await createdAlmirahResponse.Content.ReadFromJsonAsync<JsonElement>();
        var createdAlmirahId = createdAlmirah.GetProperty("id").GetGuid();

        var createdShelfResponse = await Mutate(incharge, HttpMethod.Post,
            $"/api/labs/{labId}/locations", new
            {
                level = "Shelf",
                parentId = createdAlmirahId,
                code = "T13-NEW-SHF",
                description = (string?)null
            });
        Assert.Equal(HttpStatusCode.Created, createdShelfResponse.StatusCode);
        var createdShelf = await createdShelfResponse.Content.ReadFromJsonAsync<JsonElement>();
        var createdShelfId = createdShelf.GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.BadRequest, (await Mutate(incharge, HttpMethod.Post,
            $"/api/labs/{labId}/locations", new
            {
                level = "Box",
                parentId = createdAlmirahId,
                code = "T13-INVALID-BOX",
                description = (string?)null
            })).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await Mutate(incharge, HttpMethod.Post,
            $"/api/labs/{labId}/locations", new
            {
                level = "Box",
                parentId = createdShelfId,
                code = "T13-NEW-BOX",
                description = (string?)null
            })).StatusCode);
    }

    [Fact]
    public async Task HourlyIssue_EnforcesHoldsPermissionsAssetsRollbackAndIdempotency()
    {
        var itemId = Guid.CreateVersion7();
        var assetId = Guid.CreateVersion7();
        var holdId = Guid.CreateVersion7();
        await using (var db = NewOwnerContext())
        {
            db.Units.Add(new Unit { Code = "pcs", Label = "Pieces" });
            var item = new Item
            {
                Id = itemId, LabId = labId, Sku = "ISSUE-ASSET", Name = "Asset",
                Category = "Test", Kind = ItemKind.Returnable,
                Tracking = ItemTracking.Serialised, UnitCode = "pcs"
            };
            db.Items.Add(item);
            db.AssetUnits.Add(new AssetUnit { Id = assetId, ItemId = itemId, LabId = labId, AssetTag = "ISSUE-ASSET-1" });
            db.StudentHolds.Add(new StudentHold { Id = holdId, StudentId = studentId, Reason = StudentHoldReason.Manual });
            await db.SaveChangesAsync();
            await new LedgerWriter(db).ApplyAsync(item, null, StockAction.OpeningBalance,
                1, 1, "test", Guid.NewGuid(), departmentId);
            await db.SaveChangesAsync();
        }

        using var incharge = CreateClient();
        using var observer = CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await Login(incharge, IssueToken())).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Login(observer,
            IssueToken(email: "observer@chitkara.edu.in", subject: "observer-subject"))).StatusCode);
        var path = $"/api/labs/{labId}/issues";
        var request = new
        {
            studentId, courseId = (Guid?)null, identificationMethod = "RollNoTyped",
            durationMinutes = (int?)null, purpose = "Test",
            lines = new[] { new { itemId, qty = 1m, assetUnitId = (Guid?)assetId } }
        };
        Assert.Equal(HttpStatusCode.Forbidden, (await Mutate(observer, HttpMethod.Post, path, request)).StatusCode);
        var held = await Mutate(incharge, HttpMethod.Post, path, request);
        Assert.Equal(HttpStatusCode.Conflict, held.StatusCode);
        Assert.Equal("student_hold", (await held.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("title").GetString());
        await using (var db = NewOwnerContext())
        {
            var hold = await db.StudentHolds.SingleAsync(h => h.Id == holdId);
            hold.ClearedAt = DateTime.UtcNow;
            await db.SaveChangesAsync();
        }

        var invalid = new
        {
            studentId, courseId = (Guid?)null, identificationMethod = "IdCardScan",
            lines = new[]
            {
                new { itemId, qty = 1m, assetUnitId = (Guid?)assetId },
                new { itemId, qty = 1m, assetUnitId = (Guid?)Guid.NewGuid() }
            }
        };
        Assert.Equal(HttpStatusCode.Conflict, (await Mutate(incharge, HttpMethod.Post, path, invalid)).StatusCode);
        var missingAsset = new
        {
            studentId, courseId = (Guid?)null, identificationMethod = "IdCardScan",
            lines = new[] { new { itemId, qty = 1m, assetUnitId = (Guid?)Guid.NewGuid() } }
        };
        var missingAssetResponse = await Mutate(incharge, HttpMethod.Post, path, missingAsset);
        Assert.Equal(HttpStatusCode.Conflict, missingAssetResponse.StatusCode);
        Assert.Equal("invalid_asset", (await missingAssetResponse.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("title").GetString());
        var nullLine = new { studentId, identificationMethod = "IdCardScan", lines = new object?[] { null } };
        Assert.Equal(HttpStatusCode.Conflict, (await Mutate(incharge, HttpMethod.Post, path, nullLine)).StatusCode);
        await using (var db = NewOwnerContext())
        {
            Assert.Equal(1m, (await db.Items.SingleAsync(i => i.Id == itemId)).AvailableQty);
            Assert.Equal(AssetUnitStatus.Available, (await db.AssetUnits.SingleAsync(a => a.Id == assetId)).Status);
            Assert.Equal(0, await db.StockLedger.CountAsync(l => l.ItemId == itemId && l.Action == StockAction.Issue));
            Assert.Empty(await db.NotificationOutbox.ToListAsync());
        }

        var key = Guid.NewGuid().ToString();
        var first = await Mutate(incharge, HttpMethod.Post, path, request, key);
        var repeated = await Mutate(incharge, HttpMethod.Post, path, request, key);
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.Created, repeated.StatusCode);
        var firstBody = await first.Content.ReadFromJsonAsync<JsonElement>();
        var repeatBody = await repeated.Content.ReadFromJsonAsync<JsonElement>();
        var createdId = firstBody.GetProperty("id").GetGuid();
        Assert.Equal(createdId, repeatBody.GetProperty("id").GetGuid());
        await using var verify = NewOwnerContext();
        Assert.Equal(0m, (await verify.Items.SingleAsync(i => i.Id == itemId)).AvailableQty);
        Assert.Equal(AssetUnitStatus.Issued, (await verify.AssetUnits.SingleAsync(a => a.Id == assetId)).Status);
        Assert.Single(await verify.IssueLines.Where(l => l.IssueId == createdId && l.AssetUnitId == assetId).ToListAsync());
        Assert.Single(await verify.StockLedger.Where(l => l.ItemId == itemId && l.Action == StockAction.Issue).ToListAsync());
        Assert.Single(await verify.NotificationOutbox.Where(o => o.DedupeKey == $"issue-receipt:{createdId}").ToListAsync());
    }

    [Fact]
    public async Task ReturnSettlement_EnforcesPermissionAndRejectsSecondSettlement()
    {
        var itemId = Guid.CreateVersion7();
        await using (var db = NewOwnerContext())
        {
            db.Units.Add(new Unit { Code = "m", Label = "Metres", AllowsFraction = true });
            var item = new Item
            {
                Id = itemId, LabId = labId, Sku = "RETURN-SOLDER", Name = "Solder",
                Category = "Test", Kind = ItemKind.Consumable, Tracking = ItemTracking.Bulk, UnitCode = "m"
            };
            db.Items.Add(item);
            await db.SaveChangesAsync();
            await new LedgerWriter(db).ApplyAsync(item, null, StockAction.OpeningBalance,
                500, 500, "test", Guid.NewGuid(), departmentId);
            await db.SaveChangesAsync();
        }
        using var incharge = CreateClient();
        using var head = CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await Login(incharge, IssueToken())).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Login(head,
            IssueToken(email: "head@chitkara.edu.in", subject: "head-subject"))).StatusCode);
        var issueResponse = await Mutate(incharge, HttpMethod.Post, $"/api/labs/{labId}/issues", new
        {
            studentId, identificationMethod = "RollNoTyped",
            lines = new[] { new { itemId, qty = 10m, assetUnitId = (Guid?)null } }
        });
        Assert.Equal(HttpStatusCode.Created, issueResponse.StatusCode);
        var issueId = (await issueResponse.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        Guid lineId;
        await using (var db = NewOwnerContext())
            lineId = await db.IssueLines.Where(l => l.IssueId == issueId).Select(l => l.Id).SingleAsync();
        var path = $"/api/issue-lines/{lineId}/return";
        Assert.Equal(HttpStatusCode.Forbidden, (await Mutate(head, HttpMethod.Post, path, new { qtyReturned = 6m })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Mutate(incharge, HttpMethod.Post, path, new { })).StatusCode);
        var key = Guid.NewGuid().ToString();
        var first = await Mutate(incharge, HttpMethod.Post, path, new { qtyReturned = 6m }, key);
        var replay = await Mutate(incharge, HttpMethod.Post, path, new { qtyReturned = 6m }, key);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        // Replays come from jsonb, which normalises whitespace and key order; compare as JSON, not bytes.
        Assert.True(System.Text.Json.Nodes.JsonNode.DeepEquals(
            System.Text.Json.Nodes.JsonNode.Parse(await first.Content.ReadAsStringAsync()),
            System.Text.Json.Nodes.JsonNode.Parse(await replay.Content.ReadAsStringAsync())));
        var duplicate = await Mutate(incharge, HttpMethod.Post, path, new { qtyReturned = 6m });
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        Assert.Equal("line_closed", (await duplicate.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("title").GetString());
        await using var verify = NewOwnerContext();
        var saved = await verify.Items.SingleAsync(i => i.Id == itemId);
        Assert.Equal(496m, saved.TotalQty);
        Assert.Equal(496m, saved.AvailableQty);
        Assert.Equal(3, await verify.StockLedger.CountAsync(l => l.ItemId == itemId && l.Action != StockAction.OpeningBalance));
    }

    [Fact]
    public async Task ItemLimit_RejectsInvalidValuesAndCanBeCleared()
    {
        await using (var db = NewOwnerContext())
        {
            db.Units.Add(new Unit { Code = "pcs", Label = "Pieces" });
            await db.SaveChangesAsync();
        }
        using var incharge = CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await Login(incharge, IssueToken())).StatusCode);
        var path = $"/api/labs/{labId}/items";
        object Item(decimal? limit) => new
        {
            sku = "LIMIT-TEST", name = "Limit test", category = "Test",
            kind = "Returnable", tracking = "Bulk", unitCode = "pcs",
            minThreshold = 0m, maxQtyPerStudent = limit
        };
        Assert.Equal(HttpStatusCode.BadRequest, (await Mutate(incharge, HttpMethod.Post, path, Item(0))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Mutate(incharge, HttpMethod.Post, path, Item(1.0001m))).StatusCode);
        var created = await Mutate(incharge, HttpMethod.Post, path, Item(2));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var update = await Mutate(incharge, HttpMethod.Put, $"{path}/{id}", Item(null));
        Assert.Equal(HttpStatusCode.OK, update.StatusCode);
        Assert.Equal(JsonValueKind.Null, (await update.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("maxQtyPerStudent").ValueKind);
        await using var verify = NewOwnerContext();
        Assert.Null((await verify.Items.SingleAsync(i => i.Id == id)).MaxQtyPerStudent);
    }

    [Fact]
    public async Task OpenApiDocument_ListsInventoryEndpoints()
    {
        using var client = CreateClient();

        var response = await client.GetAsync("/openapi/v1.json");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var document = await response.Content.ReadFromJsonAsync<JsonElement>();
        var paths = document.GetProperty("paths");
        Assert.True(paths.TryGetProperty("/api/labs/{labId}/scan/{code}", out _));
        Assert.True(paths.TryGetProperty("/api/labs/{labId}/items", out _));
        Assert.True(paths.TryGetProperty("/api/labs/{labId}/locations", out _));
    }

    private static async Task<HttpResponseMessage> Mutate(HttpClient client, HttpMethod method, string path, object? body = null, string? idempotencyKey = null)
    {
        var antiforgery = await client.GetFromJsonAsync<AntiforgeryResponse>("/api/antiforgery");
        using var request = new HttpRequestMessage(method, path);
        if (body is not null) request.Content = JsonContent.Create(body);
        request.Headers.Add("X-CSRF-TOKEN", antiforgery!.RequestToken);
        request.Headers.Add("Idempotency-Key", idempotencyKey ?? Guid.NewGuid().ToString());
        return await client.SendAsync(request);
    }

    private HttpClient CreateClient() => factory.CreateClient(new WebApplicationFactoryClientOptions
    {
        BaseAddress = new Uri("https://localhost"),
        AllowAutoRedirect = false,
        HandleCookies = true
    });

    private AppDbContext NewOwnerContext() => new(new DbContextOptionsBuilder<AppDbContext>()
        .UseNpgsql(ownerConnection).UseSnakeCaseNamingConvention().Options);

    private static Task<HttpResponseMessage> Login(HttpClient client, string token) =>
        client.PostAsJsonAsync("/api/auth/google", new { idToken = token });

    private async Task<HttpResponseMessage> SetAbsenceAsync(
        HttpClient client,
        string idempotencyKey,
        DateTimeOffset? until)
    {
        var antiforgery = await client.GetFromJsonAsync<AntiforgeryResponse>("/api/antiforgery");
        var request = new HttpRequestMessage(HttpMethod.Put, $"/api/labs/{labId}/staff/{staffId}/absence")
        {
            Content = JsonContent.Create(new { until })
        };
        request.Headers.Add("X-CSRF-TOKEN", antiforgery!.RequestToken);
        request.Headers.Add("Idempotency-Key", idempotencyKey);
        return await client.SendAsync(request);
    }

    private async Task<HttpResponseMessage> ApproveIssueAsync(HttpClient client, string idempotencyKey)
    {
        var antiforgery = await client.GetFromJsonAsync<AntiforgeryResponse>("/api/antiforgery");
        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/issue-requests/{issueId}/approve");
        request.Headers.Add("X-CSRF-TOKEN", antiforgery!.RequestToken);
        request.Headers.Add("Idempotency-Key", idempotencyKey);
        return await client.SendAsync(request);
    }

    private string IssueToken(
        string email = "staff@chitkara.edu.in", string subject = "subject-one", string hostedDomain = "chitkara.edu.in",
        bool verified = true, string audience = "web-client", string issuer = "https://accounts.google.com", DateTime? expires = null)
    {
        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = issuer,
            Audience = audience,
            IssuedAt = DateTime.UtcNow.AddMinutes(-2),
            NotBefore = DateTime.UtcNow.AddMinutes(-2),
            Expires = expires ?? DateTime.UtcNow.AddMinutes(10),
            Subject = new ClaimsIdentity([
                new Claim("sub", subject),
                new Claim("email", email),
                new Claim("hd", hostedDomain),
                new Claim("email_verified", verified ? "true" : "false", ClaimValueTypes.Boolean)
            ]),
            SigningCredentials = new SigningCredentials(new RsaSecurityKey(rsa) { KeyId = "test-key" }, SecurityAlgorithms.RsaSha256)
        };
        return new JsonWebTokenHandler().CreateToken(descriptor);
    }

    private sealed record MatrixActor(
        string Name,
        string Email,
        string Subject,
        HttpStatusCode ExpectedLabReadStatus);

    private sealed class TestDiscovery(OpenIdConnectConfiguration configuration) : IConfigurationManager<OpenIdConnectConfiguration>
    {
        public Task<OpenIdConnectConfiguration> GetConfigurationAsync(CancellationToken cancel) => Task.FromResult(configuration);
        public void RequestRefresh() { }
    }

    private sealed class FixedIssueClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 12, 7, 6, 0, 0, TimeSpan.Zero);
    }
}
