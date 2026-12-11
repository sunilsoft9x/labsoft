using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using LabSoft.Domain;
using LabSoft.Domain.Entities;
using LabSoft.Infrastructure.Ledger;
using LabSoft.Infrastructure.Reports;
using LabSoft.WebApi.Authentication;
using Microsoft.EntityFrameworkCore;
using static LabSoft.Api.Tests.AuthorizationMatrixTests;

namespace LabSoft.Api.Tests;

public sealed partial class AuthenticationTests
{
    [Fact]
    public async Task EveryRouteEnforcesTheAuthorizationMatrix()
    {
        var principals = Enum.GetValues<MatrixPrincipal>();
        var failures = new List<string>();
        foreach (var principal in principals)
        {
            var scenario = new AuthenticationTests();
            await scenario.InitializeAsync();
            try
            {
                var ids = await scenario.SeedMatrixAsync();
                await scenario.RunMatrixAsync(principal, ids, failures);
            }
            finally
            {
                await scenario.DisposeAsync();
            }
        }

        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    private async Task<MatrixIds> SeedMatrixAsync()
    {
        var ids = new MatrixIds(Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(),
            Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(),
            Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        await using var db = NewOwnerContext();
        db.Labs.Add(new Lab
        {
            Id = foreignLabId, DepartmentId = otherDepartmentId, Code = "MATRIX-B",
            ShortCode = "MB", Name = "Foreign matrix lab", Location = "Test"
        });
        db.Labs.Add(new Lab
        {
            Id = transferLabId, DepartmentId = departmentId, Code = "MATRIX-C",
            ShortCode = "MC", Name = "Transfer matrix lab", Location = "Test"
        });
        db.StaffLabRoles.Add(new StaffLabRole { UserId = staffId, LabId = transferLabId, Role = LabRole.LabIncharge });
        db.StaffLabRoles.Add(new StaffLabRole { UserId = observerId, LabId = foreignLabId, Role = LabRole.LabIncharge });
        db.Units.Add(new Unit { Code = "pcs", Label = "pieces", AllowsFraction = false });
        db.Courses.Add(new Course
        {
            Id = ids.Course, DepartmentId = departmentId, CourseCode = "MATRIX",
            CourseName = "Matrix course", Vertical = "Test"
        });
        db.LabCourseMappings.Add(new LabCourseMapping { LabId = labId, CourseId = ids.Course, IsPrimary = true });
        db.StorageLocations.Add(new StorageLocation
        {
            Id = ids.Location, LabId = labId, Level = StorageLocationLevel.Almirah, Code = "MATRIX"
        });
        var item = new Item
        {
            Id = ids.Item, LabId = labId, Sku = "MATRIX-ITEM", Name = "Matrix item", Category = "Test",
            Kind = ItemKind.Returnable, Tracking = ItemTracking.Serialised, UnitCode = "pcs", LocationId = ids.Location
        };
        var asset = new AssetUnit
        {
            Id = ids.Asset, LabId = labId, ItemId = ids.Item, AssetTag = "MATRIX-ASSET",
            Status = AssetUnitStatus.Issued
        };
        db.Items.Add(item);
        db.AssetUnits.Add(asset);
        var now = DateTime.UtcNow;
        db.Issues.Add(new Issue
        {
            Id = ids.OpenIssue, LabId = labId, DepartmentId = departmentId, StudentId = studentId,
            IssueType = IssueType.Hourly, Status = IssueStatus.Issued, IssuedBy = staffId,
            IdentificationMethod = IdentificationMethod.RollNoTyped, IssuedAt = now, DueAt = now.AddHours(1)
        });
        db.IssueLines.Add(new IssueLine
        {
            Id = ids.Line, IssueId = ids.OpenIssue, LabId = labId, ItemId = ids.Item,
            AssetUnitId = ids.Asset, QuantityIssued = 1, QuantityIncident = 1, LineStatus = IssueLineStatus.Closed
        });
        db.RefreshTokens.Add(new RefreshToken
        {
            UserId = staffId,
            FamilyId = Guid.CreateVersion7(),
            TokenHash = SHA256.HashData(System.Text.Encoding.UTF8.GetBytes("matrix-refresh-token")),
            ExpiresAt = DateTime.UtcNow.AddYears(1)
        });
        db.Incidents.Add(new Incident
        {
            Id = ids.Incident, LabId = labId, IssueLineId = ids.Line, Type = IncidentType.Damaged,
            Quantity = 1, Notes = "Authorization matrix incident", Status = IncidentStatus.Reported,
            ReportedBy = observerId, ReportedAt = now
        });
        db.PurchaseOrders.Add(new PurchaseOrder
        {
            Id = ids.PurchaseOrder, LabId = labId, PoNumber = "MATRIX-EXISTING-PO",
            VendorName = "Matrix vendor", Status = PurchaseOrderStatus.Draft, RequestedBy = instructorId
        });
        db.PurchaseOrderLines.Add(new PurchaseOrderLine
        {
            Id = ids.PurchaseOrderLine, PoId = ids.PurchaseOrder, ItemId = ids.Item,
            QuantityOrdered = 2, UnitCost = 1
        });
        var ledger = new LedgerWriter(db);
        await ledger.ApplyAsync(item, null, StockAction.OpeningBalance, 1, 1, "Seed", ids.Item,
            departmentId, actorId: staffId);
        await ledger.ApplyAsync(item, asset, StockAction.Issue, 0, -1, "Issue", ids.OpenIssue,
            departmentId, actorId: staffId);
        db.Stocktakes.Add(new Stocktake
        {
            Id = ids.Stocktake,
            LabId = labId,
            Status = StocktakeStatus.Draft,
            CountedBy = instructorId,
            CountedAt = now
        });
        db.ReportExportJobs.Add(new ReportExportJob
        {
            Id = ids.ExportJob, OwnerId = staffId, ReportType = "stock-register", Format = "pdf",
            FiltersJson = "{}", LabIds = [labId], CostLabIds = [labId]
        });
        db.StocktakeLines.Add(new StocktakeLine
        {
            StocktakeId = ids.Stocktake,
            ItemId = ids.Item,
            CountedQty = 1,
            ExpectedAvailable = 0,
            SnapshotSequence = 2,
            CountedAssetUnitIds = [ids.Asset],
            ExpectedAssetUnitIds = []
        });
        await db.SaveChangesAsync();
        return ids;
    }

    private async Task RunMatrixAsync(MatrixPrincipal principal, MatrixIds ids, List<string> failures)
    {
        using var client = CreateClient();
        var (email, subject) = Identity(principal);
        if (principal != MatrixPrincipal.Anonymous)
        {
            using var login = await Login(client, IssueToken(email, subject));
            Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        }

        var routes = Matrix.OrderBy(route => route.Pattern switch
        {
            "/api/departments/{departmentId:guid}/courses/{courseId:guid}/deactivate" => 1,
            "/api/labs/{labId:guid}/purchase-orders" => 2,
            "/api/purchase-orders/{id:guid}" => 3,
            "/api/purchase-orders/{id:guid}/request" => 4,
            "/api/purchase-orders/{id:guid}/approve" => 5,
            "/api/purchase-orders/{id:guid}/receipts" => 6,
            "/api/labs/{labId:guid}/staff/{userId:guid}" when route.Method == "PUT" => 7,
            "/api/labs/{labId:guid}/staff/{userId:guid}" when route.Method == "DELETE" => 8,
            "/api/departments/{id:guid}/heads/{userId:guid}" when route.Method == "PUT" => 9,
            "/api/departments/{id:guid}/heads/{userId:guid}" when route.Method == "DELETE" => 10,
            "/api/auth/google" => 11,
            "/api/auth/logout" => 12,
            "/api/auth/mobile/google" => 13,
            "/api/auth/mobile/refresh" => 14,
            _ => 0
        });
        foreach (var route in routes)
        {
            var path = MatrixPath(route.Pattern, ids);
            var method = new HttpMethod(route.Method);
            var body = MatrixBody(route, ids, email, subject);
            HttpResponseMessage response;
            if (route.Pattern == "/api/auth/google" && principal == MatrixPrincipal.Anonymous)
            {
                using var publicClient = CreateClient();
                response = await publicClient.PostAsJsonAsync(path, body);
            }
            else if (method == HttpMethod.Get)
            {
                response = await client.GetAsync(path);
            }
            else if (principal == MatrixPrincipal.Anonymous || route.Pattern == "/api/auth/google")
            {
                using var request = new HttpRequestMessage(method, path);
                if (body is not null) request.Content = JsonContent.Create(body);
                response = await client.SendAsync(request);
            }
            else
            {
                response = await Mutate(client, method, path, body);
            }

            using (response)
            {
                var allowed = Allowed(route.Access).Contains(principal);
                var hidden = route.Pattern.Contains("/scan/", StringComparison.Ordinal) ||
                    route.Pattern.EndsWith("/ledger", StringComparison.Ordinal) ||
                    route.Pattern.EndsWith("/assets", StringComparison.Ordinal) ||
                    // Routes addressed by a resource id (no labId): RLS hides other labs' rows, so 404 is the
                    // correct denial and avoids revealing that the id exists (Guide 4.10).
                    route.Pattern.StartsWith("/api/issue-requests/", StringComparison.Ordinal) ||
                    route.Pattern.StartsWith("/api/issues/", StringComparison.Ordinal) ||
                    route.Pattern.StartsWith("/api/issue-lines/", StringComparison.Ordinal) ||
                    route.Pattern.StartsWith("/api/incidents/", StringComparison.Ordinal) ||
                    route.Pattern.StartsWith("/api/purchase-orders/", StringComparison.Ordinal) ||
                    route.Pattern.StartsWith("/api/stocktakes/", StringComparison.Ordinal) ||
                    route.Pattern.StartsWith("/api/exports/", StringComparison.Ordinal) ||
                    route.Pattern.Equals("/api/transfers", StringComparison.Ordinal) ||
                    route.Pattern.Equals("/api/labels", StringComparison.Ordinal);
                var valid = route.Access == Access.BackupHostToken
                    ? response.StatusCode == HttpStatusCode.Unauthorized
                    : allowed
                    ? response.StatusCode is not (HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden) &&
                        (!hidden || response.StatusCode != HttpStatusCode.NotFound) &&
                        (int)response.StatusCode < 500
                    : principal == MatrixPrincipal.Anonymous
                        ? response.StatusCode == HttpStatusCode.Unauthorized
                        : response.StatusCode == HttpStatusCode.Forbidden ||
                          (hidden && principal != MatrixPrincipal.Student && response.StatusCode == HttpStatusCode.NotFound);
                if (!valid)
                    failures.Add($"{principal} {route.Method} {path}: expected {(allowed ? "allowed" : "denied")}, got {(int)response.StatusCode} {response.StatusCode}");
            }
        }
    }

    private string MatrixPath(string pattern, MatrixIds ids)
    {
        var path = Regex.Replace(pattern, @"\{([^}:]+)(?::[^}]+)?\}", match =>
            match.Groups[1].Value switch
            {
                "documentName" => "v1",
                "type" => "stock-register",
                "jobId" => ids.ExportJob.ToString(),
                "labId" => labId.ToString(),
                "targetLabId" => transferLabId.ToString(),
                "departmentId" => departmentId.ToString(),
                "itemId" => ids.Item.ToString(),
                "id" when pattern.StartsWith("/api/purchase-orders/", StringComparison.Ordinal) =>
                    ids.PurchaseOrder.ToString(),
                "id" when pattern.StartsWith("/api/stocktakes/", StringComparison.Ordinal) =>
                    ids.Stocktake.ToString(),
                "courseId" => ids.Course.ToString(),
                "issueId" => issueId.ToString(),
                "id" when pattern.StartsWith("/api/issue-lines/", StringComparison.Ordinal) => ids.Line.ToString(),
                "id" when pattern.StartsWith("/api/incidents/", StringComparison.Ordinal) => ids.Incident.ToString(),
                "userId" when pattern.StartsWith("/api/staff/", StringComparison.Ordinal) => instructorId.ToString(),
                "userId" when pattern.Contains("/absence", StringComparison.Ordinal) => staffId.ToString(),
                "userId" when pattern.StartsWith("/api/labs/", StringComparison.Ordinal) => instructorId.ToString(),
                "userId" => headId.ToString(),
                "id" => departmentId.ToString(),
                "code" => "LS1:I:MATRIX-ITEM",
                _ => throw new InvalidOperationException($"Unknown route parameter: {match.Value}")
            });
        return path switch
        {
            "/api/students/lookup" => $"{path}?roll=2110999999",
            "/api/students/search" => $"{path}?q=matrix",
            _ => path
        };
    }

    private object? MatrixBody(RouteCase route, MatrixIds ids, string email, string subject) => route.Pattern switch
    {
        "/api/auth/google" => new { idToken = IssueToken(email, subject) },
        "/api/staff" when route.Method == "POST" => new { email = "matrix-new-staff@chitkara.edu.in", fullName = "Matrix New Staff", isSuperAdmin = false },
        "/api/staff/{userId:guid}" when route.Method == "PUT" => new { fullName = "Matrix Instructor", isSuperAdmin = false, isActive = true },
        "/api/labs/{labId:guid}/staff/{userId:guid}" when route.Method == "PUT" =>
            new { role = "LabInstructor", overrides = new[] { new { permission = "cost.view", effect = "grant" } } },
        "/api/auth/mobile/google" => new
        {
            idToken = IssueToken(
                email == "student@chitkara.edu.in" ? "staff@chitkara.edu.in" : email,
                email == "student@chitkara.edu.in" ? "matrix-mobile-staff" : subject)
        },
        "/api/auth/mobile/refresh" => new { refreshToken = "matrix-refresh-token" },
        "/api/labs/{labId:guid}/staff/{userId:guid}/absence" => new { until = (DateTimeOffset?)null },
        "/api/departments" or "/api/departments/{id:guid}" =>
            new { code = route.Method == "POST" ? "NEW-MATRIX" : "TEST", name = "Test" },
        "/api/departments/{departmentId:guid}/labs" or "/api/departments/{departmentId:guid}/labs/{labId:guid}" =>
            new { code = route.Method == "POST" ? "NEW-MATRIX-LAB" : "TEST-LAB", shortCode = route.Method == "POST" ? "NM" : "T", name = "Test lab", location = "Test" },
        "/api/departments/{departmentId:guid}/courses" or "/api/departments/{departmentId:guid}/courses/{courseId:guid}" =>
            new { courseCode = route.Method == "POST" ? "NEW-MATRIX" : "MATRIX", courseName = "Matrix course", vertical = "Test" },
        "/api/labs/{labId:guid}/courses/{courseId:guid}" when route.Method == "PUT" => new { isPrimary = true },
        "/api/labs/{labId:guid}/settings" => new { hourlyDefaultMin = 120, hourlyMaxExtensionMin = 60, daysDefault = 7, daysMax = 60, openTime = "09:00:00", closeTime = "17:00:00", workingDays = new[] { 1, 2, 3, 4, 5 } },
        "/api/students/me" when route.Method == "PATCH" => new { phone = "1234567890" },
        "/api/labs/{labId:guid}/items" or "/api/labs/{labId:guid}/items/{itemId:guid}" when route.Method != "GET" =>
            new { sku = route.Method == "POST" ? "NEW-MATRIX-ITEM" : "MATRIX-ITEM", name = "Matrix item", category = "Test", kind = "Returnable", tracking = "Serialised", unitCode = "pcs", locationId = ids.Location, minThreshold = 0 },
        "/api/labs/{labId:guid}/locations" when route.Method == "POST" => new { level = "Almirah", code = "NEW-MATRIX" },
        "/api/labs/{labId:guid}/stocktakes" when route.Method == "POST" =>
            new { locationId = (Guid?)null, notes = "Matrix count",
                lines = new[] { new { itemId = ids.Item, countedQty = (decimal?)null, assetUnitIds = new[] { ids.Asset } } } },
        "/api/stocktakes/{id:guid}/apply" => new { reason = "Authorization matrix decision" },
        "/api/transfers" => new { fromItemId = ids.Item, toLabId = transferLabId, assetUnitId = ids.Asset, reason = "Matrix transfer" },
        "/api/labs/{labId:guid}/items/{itemId:guid}/shelf-writeoffs" => new { qty = 1, assetUnitIds = new[] { ids.Asset }, reason = "Matrix writeoff" },
        "/api/admin/students/import/preview" or "/api/admin/students/import" => new
        {
            csv = "roll_no,email,full_name,program,batch,semester\n2110999990,matrix-import@chitkara.edu.in,Matrix Import,BE,2026,1\n"
        },
        "/api/admin/staff/import/preview" or "/api/admin/staff/import" => new
        {
            csv = "email,full_name\nmatrix-new-staff@chitkara.edu.in,Matrix New Staff\n"
        },
        "/api/labels" => new { itemIds = new[] { ids.Item }, format = "50x25" },
        "/api/reports/{type}/exports" => new { filters = new { labId }, format = "pdf" },
        "/api/labs/{labId:guid}/issues" => new { studentId, courseId = ids.Course, identificationMethod = "RollNoTyped", lines = new[] { new { itemId = ids.Item, qty = 1, assetUnitId = ids.Asset } } },
        "/api/labs/{labId:guid}/issue-requests" => new { studentId, identificationMethod = "RollNoTyped", durationDays = 1, lines = new[] { new { itemId = ids.Item, qty = 1 } } },
        "/api/issue-requests/{issueId:guid}" => new { durationDays = 1, lines = new[] { new { itemId = ids.Item, qty = 1 } } },
        "/api/issue-requests/{issueId:guid}/handover" => new { lines = new[] { new { itemId = ids.Item, qty = 1, assetUnitId = ids.Asset } } },
        "/api/issues/{issueId:guid}/extend" => new { days = 1 },
        "/api/issue-lines/{id:guid}/return" => new { qtyReturned = 1 },
        "/api/issue-lines/{id:guid}/incidents" => new { type = "Damaged", quantity = 1, notes = "Matrix report" },
        "/api/incidents/{id:guid}/decision" => new { decision = "WriteOff", notes = "Matrix decision" },
        "/api/labs/{labId:guid}/purchase-orders" =>
            new { poNumber = "MATRIX-NEW-PO", vendorName = "Matrix vendor", notes = "New order",
                lines = new[] { new { itemId = ids.Item, quantityOrdered = 1, unitCost = 1 } } },
        "/api/purchase-orders/{id:guid}" =>
            new { vendorName = "Updated vendor", notes = "Updated order",
                lines = new[] { new { itemId = ids.Item, quantityOrdered = 2, unitCost = 1 } } },
        "/api/purchase-orders/{id:guid}/receipts" =>
            new { lines = new[] { new { lineId = ids.PurchaseOrderLine, quantityReceived = 2, unitCost = 1,
                assetTags = new[] { "MATRIX-RECEIPT-1", "MATRIX-RECEIPT-2" } } } },
        _ => null
    };

    private static HashSet<MatrixPrincipal> Allowed(Access access) => access switch
    {
        Access.Public => [.. Enum.GetValues<MatrixPrincipal>()],
        Access.BackupHostToken => [],
        Access.AnyIdentity => [.. Enum.GetValues<MatrixPrincipal>().Where(p => p != MatrixPrincipal.Anonymous)],
        Access.Staff => [MatrixPrincipal.SuperAdmin, MatrixPrincipal.DepartmentHeadOwn, MatrixPrincipal.DepartmentHeadOther,
            MatrixPrincipal.Incharge, MatrixPrincipal.Instructor, MatrixPrincipal.Attendant, MatrixPrincipal.ForeignLabStaff],
        Access.StaffWithLabRole => [MatrixPrincipal.SuperAdmin, MatrixPrincipal.Incharge, MatrixPrincipal.Instructor,
            MatrixPrincipal.Attendant, MatrixPrincipal.ForeignLabStaff],
        Access.Student => [MatrixPrincipal.Student],
        Access.SuperAdmin => [MatrixPrincipal.SuperAdmin],
        Access.AdminOrDepartmentHead => [MatrixPrincipal.SuperAdmin, MatrixPrincipal.DepartmentHeadOwn, MatrixPrincipal.DepartmentHeadOther],
        // ForeignLabStaff is a Lab Incharge of another lab, so it may run an add/update-only student import.
        Access.StudentImporter => [MatrixPrincipal.SuperAdmin, MatrixPrincipal.Incharge, MatrixPrincipal.ForeignLabStaff],
        Access.StaffImporter => [MatrixPrincipal.SuperAdmin],
        Access.StaffManagerAny => [MatrixPrincipal.SuperAdmin, MatrixPrincipal.DepartmentHeadOwn, MatrixPrincipal.DepartmentHeadOther,
            MatrixPrincipal.Incharge, MatrixPrincipal.ForeignLabStaff],
        Access.StaffManager => [MatrixPrincipal.SuperAdmin, MatrixPrincipal.DepartmentHeadOwn, MatrixPrincipal.Incharge],
        Access.ReportsExporter => [MatrixPrincipal.SuperAdmin, MatrixPrincipal.DepartmentHeadOwn, MatrixPrincipal.Incharge],
        Access.ExportOwner => [MatrixPrincipal.Incharge],
        Access.DepartmentManager or Access.DepartmentLabManager or Access.LabsManager =>
            [MatrixPrincipal.SuperAdmin, MatrixPrincipal.DepartmentHeadOwn],
        Access.DepartmentLabReader or Access.LabReader =>
            [MatrixPrincipal.SuperAdmin, MatrixPrincipal.DepartmentHeadOwn, MatrixPrincipal.Incharge, MatrixPrincipal.Instructor, MatrixPrincipal.Attendant],
        Access.SettingsEditor or Access.AbsenceManager =>
            [MatrixPrincipal.SuperAdmin, MatrixPrincipal.DepartmentHeadOwn, MatrixPrincipal.Incharge],
        Access.ItemsEditor or Access.DaysApprover => [MatrixPrincipal.SuperAdmin, MatrixPrincipal.Incharge],
        Access.IncidentApprover => [MatrixPrincipal.SuperAdmin, MatrixPrincipal.Incharge],
        Access.StocktakeCounter =>
            [MatrixPrincipal.SuperAdmin, MatrixPrincipal.Incharge, MatrixPrincipal.Instructor, MatrixPrincipal.Attendant],
        Access.StocktakeApplier => [MatrixPrincipal.SuperAdmin, MatrixPrincipal.Incharge],
        Access.StocktakeCanceller => [MatrixPrincipal.SuperAdmin, MatrixPrincipal.Incharge, MatrixPrincipal.Instructor],
        Access.TransferApprover => [MatrixPrincipal.SuperAdmin, MatrixPrincipal.DepartmentHeadOwn, MatrixPrincipal.Incharge],
        Access.PoRequester => [MatrixPrincipal.SuperAdmin, MatrixPrincipal.Incharge, MatrixPrincipal.Instructor],
        Access.PoApprover => [MatrixPrincipal.SuperAdmin, MatrixPrincipal.Incharge],
        Access.PoReceiver => [MatrixPrincipal.SuperAdmin, MatrixPrincipal.Incharge, MatrixPrincipal.Instructor],
        Access.IncidentReporter =>
            [MatrixPrincipal.SuperAdmin, MatrixPrincipal.Incharge, MatrixPrincipal.Instructor, MatrixPrincipal.Attendant],
        Access.DaysRequester => [MatrixPrincipal.SuperAdmin, MatrixPrincipal.Incharge, MatrixPrincipal.Instructor],
        // The seeded requester is the Incharge; other requesters are tested separately.
        Access.RequestCanceller => [MatrixPrincipal.SuperAdmin, MatrixPrincipal.Incharge],
        Access.HourlyIssuer or Access.ReturnProcessor =>
            [MatrixPrincipal.SuperAdmin, MatrixPrincipal.Incharge, MatrixPrincipal.Instructor, MatrixPrincipal.Attendant],
        _ => throw new ArgumentOutOfRangeException(nameof(access), access, "No principal mapping.")
    };

    private static (string Email, string Subject) Identity(MatrixPrincipal principal) => principal switch
    {
        MatrixPrincipal.SuperAdmin => ("admin@chitkara.edu.in", "matrix-admin"),
        MatrixPrincipal.DepartmentHeadOwn => ("head@chitkara.edu.in", "matrix-head"),
        MatrixPrincipal.DepartmentHeadOther => ("other-head@chitkara.edu.in", "matrix-other-head"),
        MatrixPrincipal.Incharge => ("staff@chitkara.edu.in", "matrix-incharge"),
        MatrixPrincipal.Instructor => ("instructor@chitkara.edu.in", "matrix-instructor"),
        MatrixPrincipal.Attendant => ("attendant@chitkara.edu.in", "matrix-attendant"),
        MatrixPrincipal.ForeignLabStaff => ("observer@chitkara.edu.in", "matrix-foreign"),
        MatrixPrincipal.Student or MatrixPrincipal.Anonymous => ("student@chitkara.edu.in", "matrix-student"),
        _ => throw new ArgumentOutOfRangeException(nameof(principal))
    };

    private sealed record MatrixIds(
        Guid Item, Guid Asset, Guid Location, Guid Course, Guid OpenIssue, Guid Line, Guid Incident,
        Guid PurchaseOrder, Guid PurchaseOrderLine, Guid Stocktake, Guid ExportJob);

    private enum MatrixPrincipal
    {
        SuperAdmin, DepartmentHeadOwn, DepartmentHeadOther, Incharge, Instructor, Attendant, ForeignLabStaff, Student, Anonymous
    }
}
