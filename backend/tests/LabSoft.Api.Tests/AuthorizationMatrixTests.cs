using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace LabSoft.Api.Tests;

public sealed class AuthorizationMatrixTests(WebApplicationFactory<Program> factory)
    : IClassFixture<WebApplicationFactory<Program>>
{
    internal static readonly RouteCase[] Matrix =
    [
        new("GET", "/health/live", Access.Public),
        new("GET", "/health/ready", Access.Public),
        new("GET", "/openapi/{documentName}.json", Access.Public),
        new("POST", "/api/auth/google", Access.Public),
        new("POST", "/api/auth/mobile/google", Access.Public),
        new("POST", "/api/auth/mobile/refresh", Access.Public),
        new("GET", "/api/antiforgery", Access.Public),
        new("GET", "/api/me", Access.AnyIdentity),
        new("POST", "/api/auth/logout", Access.AnyIdentity),
        new("GET", "/api/staff", Access.StaffManagerAny),
        new("POST", "/api/staff", Access.SuperAdmin),
        new("PUT", "/api/staff/{userId:guid}", Access.SuperAdmin),
        new("GET", "/api/labs/{labId:guid}/staff", Access.LabReader),
        new("PUT", "/api/labs/{labId:guid}/staff/{userId:guid}", Access.StaffManager),
        new("DELETE", "/api/labs/{labId:guid}/staff/{userId:guid}", Access.StaffManager),
        new("PUT", "/api/labs/{labId:guid}/staff/{userId:guid}/absence", Access.AbsenceManager),
        new("GET", "/api/labs/{labId:guid}/issue-requests", Access.LabReader),
        new("POST", "/api/issue-requests/{issueId:guid}/approve", Access.DaysApprover),
        new("POST", "/api/issue-requests/{issueId:guid}/reject", Access.DaysApprover),
        new("PUT", "/api/issue-requests/{issueId:guid}", Access.DaysRequester),
        new("POST", "/api/issue-requests/{issueId:guid}/cancel", Access.RequestCanceller),
        new("POST", "/api/issue-requests/{issueId:guid}/handover", Access.HourlyIssuer),
        new("POST", "/api/issues/{issueId:guid}/extend", Access.DaysApprover),
        new("POST", "/api/labs/{labId:guid}/issue-requests", Access.DaysRequester),
        new("GET", "/api/labs/{labId:guid}/purchase-orders", Access.LabReader),
        new("POST", "/api/labs/{labId:guid}/purchase-orders", Access.PoRequester),
        new("PUT", "/api/purchase-orders/{id:guid}", Access.PoRequester),
        new("POST", "/api/purchase-orders/{id:guid}/request", Access.PoRequester),
        new("POST", "/api/purchase-orders/{id:guid}/approve", Access.PoApprover),
        new("POST", "/api/purchase-orders/{id:guid}/receipts", Access.PoReceiver),
        new("GET", "/api/departments", Access.Staff),
        new("GET", "/api/departments/{id:guid}", Access.Staff),
        new("POST", "/api/departments", Access.SuperAdmin),
        new("PUT", "/api/departments/{id:guid}", Access.SuperAdmin),
        new("POST", "/api/departments/{id:guid}/archive", Access.SuperAdmin),
        new("PUT", "/api/departments/{id:guid}/heads/{userId:guid}", Access.SuperAdmin),
        new("DELETE", "/api/departments/{id:guid}/heads/{userId:guid}", Access.SuperAdmin),
        new("GET", "/api/departments/{departmentId:guid}/labs", Access.Staff),
        new("GET", "/api/departments/{departmentId:guid}/labs/{labId:guid}", Access.DepartmentLabReader),
        new("POST", "/api/departments/{departmentId:guid}/labs", Access.LabsManager),
        new("PUT", "/api/departments/{departmentId:guid}/labs/{labId:guid}", Access.LabsManager),
        new("POST", "/api/labs/{labId:guid}/move-to/{departmentId:guid}", Access.SuperAdmin),
        new("POST", "/api/labs/{labId:guid}/archive", Access.LabsManager),
        new("POST", "/api/labs/{labId:guid}/merge-into/{targetLabId:guid}", Access.LabsManager),
        new("POST", "/api/transfers", Access.TransferApprover),
        new("POST", "/api/labs/{labId:guid}/items/{itemId:guid}/shelf-writeoffs", Access.IncidentApprover),
        new("GET", "/api/labs/{labId:guid}/stocktakes", Access.LabReader),
        new("POST", "/api/labs/{labId:guid}/stocktakes", Access.StocktakeCounter),
        new("GET", "/api/stocktakes/{id:guid}", Access.LabReader),
        new("POST", "/api/stocktakes/{id:guid}/apply", Access.StocktakeApplier),
        new("POST", "/api/stocktakes/{id:guid}/cancel", Access.StocktakeCanceller),
        new("GET", "/api/departments/{departmentId:guid}/courses", Access.Staff),
        new("GET", "/api/departments/{departmentId:guid}/courses/{courseId:guid}", Access.Staff),
        new("POST", "/api/departments/{departmentId:guid}/courses", Access.DepartmentManager),
        new("PUT", "/api/departments/{departmentId:guid}/courses/{courseId:guid}", Access.DepartmentManager),
        new("POST", "/api/departments/{departmentId:guid}/courses/{courseId:guid}/deactivate", Access.DepartmentManager),
        new("GET", "/api/labs/{labId:guid}/courses", Access.LabReader),
        new("PUT", "/api/labs/{labId:guid}/courses/{courseId:guid}", Access.DepartmentLabManager),
        new("DELETE", "/api/labs/{labId:guid}/courses/{courseId:guid}", Access.DepartmentLabManager),
        new("GET", "/api/labs/{labId:guid}/settings", Access.LabReader),
        new("PUT", "/api/labs/{labId:guid}/settings", Access.SettingsEditor),
        new("GET", "/api/students/lookup", Access.Staff),
        new("GET", "/api/students/search", Access.StaffWithLabRole),
        new("GET", "/api/admin/registry-status", Access.AdminOrDepartmentHead),
        new("GET", "/api/admin/backup-status", Access.SuperAdmin),
        new("GET", "/api/admin/imports/access", Access.Staff),
        new("POST", "/api/admin/students/import/preview", Access.StudentImporter),
        new("POST", "/api/admin/students/import", Access.StudentImporter),
        new("POST", "/api/admin/staff/import/preview", Access.StaffImporter),
        new("POST", "/api/admin/staff/import", Access.StaffImporter),
        // Machine endpoint: no user identity; the backup service proves itself with a Docker-secret bearer token.
        new("POST", "/api/admin/backup-status", Access.BackupHostToken),
        new("GET", "/api/students/me", Access.Student),
        new("PATCH", "/api/students/me", Access.Student),
        new("GET", "/api/students/me/issues", Access.Student),
        new("GET", "/api/units", Access.Staff),
        new("GET", "/api/labs/{labId:guid}/scan/{code}", Access.LabReader),
        new("GET", "/api/labs/{labId:guid}/items", Access.LabReader),
        new("GET", "/api/labs/{labId:guid}/items/{itemId:guid}", Access.LabReader),
        new("POST", "/api/labs/{labId:guid}/items", Access.ItemsEditor),
        new("PUT", "/api/labs/{labId:guid}/items/{itemId:guid}", Access.ItemsEditor),
        new("GET", "/api/labs/{labId:guid}/items/{itemId:guid}/ledger", Access.LabReader),
        new("GET", "/api/labs/{labId:guid}/items/{itemId:guid}/assets", Access.LabReader),
        new("GET", "/api/labs/{labId:guid}/locations", Access.LabReader),
        new("POST", "/api/labs/{labId:guid}/locations", Access.ItemsEditor),
        new("POST", "/api/labels", Access.ItemsEditor),
        new("GET", "/api/reports/{type}", Access.Staff),
        new("POST", "/api/reports/{type}/exports", Access.ReportsExporter),
        new("GET", "/api/exports", Access.Staff),
        new("GET", "/api/exports/{jobId:guid}", Access.ExportOwner),
        new("GET", "/api/labs/{labId:guid}/issues", Access.LabReader),
        new("POST", "/api/labs/{labId:guid}/issues", Access.HourlyIssuer),
        new("POST", "/api/issue-lines/{id:guid}/return", Access.ReturnProcessor),
        new("GET", "/api/labs/{labId:guid}/incidents", Access.LabReader),
        new("POST", "/api/issue-lines/{id:guid}/incidents", Access.IncidentReporter),
        new("POST", "/api/incidents/{id:guid}/decision", Access.IncidentApprover)
    ];

    [Fact]
    public async Task EveryRegisteredRouteHasOneAuthorizationMatrixEntry()
    {
        using var client = factory.CreateClient();
        _ = await client.GetAsync("/health/live");

        var actual = factory.Server.Services.GetRequiredService<EndpointDataSource>()
            .Endpoints
            .OfType<RouteEndpoint>()
            .SelectMany(endpoint =>
            {
                var methods = endpoint.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods;
                return methods is null
                    ? []
                    : methods.Select(method => new RouteKey(method, endpoint.RoutePattern.RawText!));
            })
            .ToHashSet();
        var expected = Matrix.Select(route => new RouteKey(route.Method, route.Pattern)).ToHashSet();

        Assert.Equal(expected.OrderBy(route => route.Pattern).ThenBy(route => route.Method),
            actual.OrderBy(route => route.Pattern).ThenBy(route => route.Method));
        Assert.Equal(Matrix.Length, expected.Count);
        Assert.All(Matrix, entry => Assert.NotEqual(Access.Unspecified, entry.Access));
    }

    [Fact]
    public async Task AnonymousRequestsAreRejectedByEveryProtectedRoute()
    {
        using var client = factory.CreateClient();
        _ = await client.GetAsync("/health/live");

        var endpoints = factory.Server.Services.GetRequiredService<EndpointDataSource>()
            .Endpoints
            .OfType<RouteEndpoint>()
            .Where(endpoint => endpoint.RoutePattern.RawText?.StartsWith("/api/", StringComparison.Ordinal) == true);

        foreach (var endpoint in endpoints)
        {
            var pattern = endpoint.RoutePattern.RawText!;
            var methods = endpoint.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods;
            Assert.NotNull(methods);

            var access = Matrix.Single(entry => entry.Pattern == pattern &&
                methods.Contains(entry.Method)).Access;
            var isPublic = access == Access.Public;
            var hasAuthorization = endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>().Count > 0;
            Assert.Equal(!isPublic && access != Access.BackupHostToken, hasAuthorization);
            // The backup-host route needs a database to reach its own token check, which this factory has
            // not got; ExecutableAuthorizationMatrixTests asserts its 401 for every principal against PostgreSQL.
            if (isPublic || access == Access.BackupHostToken)
            {
                continue;
            }

            foreach (var method in methods)
            {
                var path = Regex.Replace(pattern, @"\{([^}:]+)(?::[^}]+)?\}", match =>
                    match.Groups[1].Value.Equals("code", StringComparison.Ordinal)
                        ? "matrix-test"
                        : "00000000-0000-0000-0000-000000000001");
                using var response = await client.SendAsync(new HttpRequestMessage(new HttpMethod(method), path));
                Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            }
        }
    }

    private readonly record struct RouteKey(string Method, string Pattern);
    internal sealed record RouteCase(string Method, string Pattern, Access Access);

    internal enum Access
    {
        Unspecified,
        ReportsExporter,
        ExportOwner,
        Public,
        BackupHostToken,
        AnyIdentity,
        Staff,
        Student,
        SuperAdmin,
        AdminOrDepartmentHead,
        StudentImporter,
        StaffImporter,
        StaffManagerAny,
        StaffManager,
        DepartmentManager,
        DepartmentLabReader,
        DepartmentLabManager,
        LabsManager,
        LabReader,
        SettingsEditor,
        ItemsEditor,
        StaffWithLabRole,
        HourlyIssuer,
        ReturnProcessor,
        DaysApprover,
        DaysRequester,
        RequestCanceller,
        AbsenceManager,
        IncidentReporter,
        IncidentApprover,
        StocktakeCounter,
        StocktakeApplier,
        StocktakeCanceller,
        TransferApprover,
        PoRequester,
        PoApprover,
        PoReceiver
    }
}
