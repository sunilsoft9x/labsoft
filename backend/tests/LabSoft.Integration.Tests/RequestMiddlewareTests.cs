using System.Security.Claims;
using System.Text;
using System.Text.Json.Nodes;
using LabSoft.Domain;
using LabSoft.Domain.Entities;
using LabSoft.Infrastructure.Persistence;
using LabSoft.WebApi.Middleware;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Testcontainers.PostgreSql;

namespace LabSoft.Integration.Tests;

public sealed class RequestMiddlewareTests
{
    [Fact]
    public async Task RequestMiddleware_ReplaysIdempotentResponse_RetriesTransactions_AndClearsPooledScope()
    {
        await using var postgres = new PostgreSqlBuilder("postgres:18.7-bookworm")
            .WithDatabase("labsoft")
            .WithUsername("labsoft_owner")
            .WithPassword("labsoft_test_password")
            .Build();
        await postgres.StartAsync();

        var connectionString = new NpgsqlConnectionStringBuilder(postgres.GetConnectionString())
        {
            MaxPoolSize = 1
        }.ConnectionString;
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<AppDbContext>(options =>
            options.UseNpgsql(connectionString).UseSnakeCaseNamingConvention());
        services.AddScoped<TxRunner>();
        await using var serviceProvider = services.BuildServiceProvider();

        var departmentAId = Guid.CreateVersion7();
        var departmentBId = Guid.CreateVersion7();
        var labAId = Guid.CreateVersion7();
        var labBId = Guid.CreateVersion7();
        var labCId = Guid.CreateVersion7();
        var staffAId = Guid.CreateVersion7();
        var departmentHeadId = Guid.CreateVersion7();

        await using (var setupScope = serviceProvider.CreateAsyncScope())
        {
            var db = setupScope.ServiceProvider.GetRequiredService<AppDbContext>();
            await db.Database.MigrateAsync();
            db.Departments.AddRange(
                new Department { Id = departmentAId, Code = "DEPT-A", Name = "Department A" },
                new Department { Id = departmentBId, Code = "DEPT-B", Name = "Department B" });
            db.Labs.AddRange(
                new Lab
                {
                    Id = labAId,
                    DepartmentId = departmentAId,
                    Code = "LAB-A",
                    ShortCode = "A",
                    Name = "Lab A",
                    Location = "A"
                },
                new Lab
                {
                    Id = labBId,
                    DepartmentId = departmentBId,
                    Code = "LAB-B",
                    ShortCode = "B",
                    Name = "Lab B",
                    Location = "B"
                },
                new Lab
                {
                    Id = labCId,
                    DepartmentId = departmentBId,
                    Code = "LAB-C",
                    ShortCode = "C",
                    Name = "Lab C",
                    Location = "C",
                    Status = LabStatus.Archived
                });
            db.StaffUsers.AddRange(
                new StaffUser
                {
                    Id = staffAId,
                    Email = "staff-a@chitkara.edu.in",
                    FullName = "Staff A"
                },
                new StaffUser
                {
                    Id = departmentHeadId,
                    Email = "head-b@chitkara.edu.in",
                    FullName = "Department Head B"
                });
            db.StaffLabRoles.Add(new StaffLabRole
            {
                UserId = staffAId,
                LabId = labAId,
                Role = LabRole.LabAttendant
            });
            db.StaffDepartmentRoles.Add(new StaffDepartmentRole
            {
                UserId = departmentHeadId,
                DepartmentId = departmentBId,
                Role = DepartmentRole.DepartmentHead
            });
            await db.SaveChangesAsync();
        }

        var endpointCalls = 0;
        RequestDelegate endpoint = async context =>
        {
            endpointCalls++;
            var db = context.RequestServices.GetRequiredService<AppDbContext>();
            var labIds = await db.Database
                .SqlQueryRaw<string>("SELECT current_setting('app.lab_ids', true) AS \"Value\"")
                .SingleAsync(context.RequestAborted);
            db.AdminAuditLog.Add(new AdminAuditLogEntry { Action = "TestWrite", Entity = "test" });
            await db.SaveChangesAsync(context.RequestAborted);
            context.Response.StatusCode = StatusCodes.Status201Created;
            context.Response.ContentType = "application/json";
            await context.Response.WriteAsync(
                System.Text.Json.JsonSerializer.Serialize(new { labIds }),
                context.RequestAborted);
        };
        var idempotencyMiddleware = new IdempotencyMiddleware(endpoint);
        var scopeMiddleware = new DbScopeMiddleware(context =>
            idempotencyMiddleware.InvokeAsync(
                context,
                context.RequestServices.GetRequiredService<AppDbContext>()));

        var firstResponse = await SendRequestAsync(
            serviceProvider,
            scopeMiddleware,
            staffAId,
            "request-1",
            """{"value":1}""");
        var repeatedResponse = await SendRequestAsync(
            serviceProvider,
            scopeMiddleware,
            staffAId,
            "request-1",
            """{"value":1}""");

        Assert.Equal(StatusCodes.Status201Created, firstResponse.StatusCode);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(firstResponse.Body), JsonNode.Parse(repeatedResponse.Body)));
        Assert.Equal(1, endpointCalls);
        Assert.Contains(labAId.ToString(), firstResponse.Body, StringComparison.OrdinalIgnoreCase);

        var conflictingResponse = await SendRequestAsync(
            serviceProvider,
            scopeMiddleware,
            staffAId,
            "request-1",
            """{"value":2}""");
        Assert.Equal(StatusCodes.Status409Conflict, conflictingResponse.StatusCode);
        Assert.Equal(1, endpointCalls);

        var departmentHeadResponse = await SendRequestAsync(
            serviceProvider,
            scopeMiddleware,
            departmentHeadId,
            "request-2",
            """{"value":3}""");
        Assert.Equal(StatusCodes.Status201Created, departmentHeadResponse.StatusCode);
        Assert.Contains(labBId.ToString(), departmentHeadResponse.Body, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(labCId.ToString(), departmentHeadResponse.Body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(labAId.ToString(), departmentHeadResponse.Body, StringComparison.OrdinalIgnoreCase);

        var retryEndpointCalls = 0;
        RequestDelegate retryEndpoint = async context =>
        {
            retryEndpointCalls++;
            using var reader = new StreamReader(context.Request.Body, Encoding.UTF8, leaveOpen: true);
            var requestBody = await reader.ReadToEndAsync(context.RequestAborted);
            if (retryEndpointCalls == 1)
            {
                var db = context.RequestServices.GetRequiredService<AppDbContext>();
                await db.Database.ExecuteSqlRawAsync(
                    "DO $$ BEGIN RAISE EXCEPTION 'retry after body read' USING ERRCODE = '40001'; END $$;",
                    context.RequestAborted);
            }

            var retryDb = context.RequestServices.GetRequiredService<AppDbContext>();
            retryDb.AdminAuditLog.Add(new AdminAuditLogEntry { Action = "RetryBody", Entity = "test" });
            await retryDb.SaveChangesAsync(context.RequestAborted);
            context.Response.StatusCode = StatusCodes.Status201Created;
            context.Response.ContentType = "application/json";
            await context.Response.WriteAsync(
                System.Text.Json.JsonSerializer.Serialize(new { requestBody }),
                context.RequestAborted);
        };
        var retryIdempotency = new IdempotencyMiddleware(retryEndpoint);
        var retryScope = new DbScopeMiddleware(context =>
            retryIdempotency.InvokeAsync(
                context,
                context.RequestServices.GetRequiredService<AppDbContext>()));
        var retryResponse = await SendRequestAsync(
            serviceProvider,
            retryScope,
            staffAId,
            "retry-after-body",
            """{"retry":true}""");
        Assert.Equal(StatusCodes.Status201Created, retryResponse.StatusCode);
        Assert.Equal(2, retryEndpointCalls);
        Assert.Equal(
            """{"retry":true}""",
            JsonNode.Parse(retryResponse.Body)?["requestBody"]?.GetValue<string>());

        var conflictEndpointCalls = 0;
        RequestDelegate conflictEndpoint = async context =>
        {
            conflictEndpointCalls++;
            var db = context.RequestServices.GetRequiredService<AppDbContext>();
            db.AdminAuditLog.Add(new AdminAuditLogEntry { Action = "ConflictWrite", Entity = "test" });
            await db.SaveChangesAsync(context.RequestAborted);
            context.Response.StatusCode = conflictEndpointCalls == 1
                ? StatusCodes.Status409Conflict
                : StatusCodes.Status201Created;
            context.Response.ContentType = "application/json";
            await context.Response.WriteAsync(
                conflictEndpointCalls == 1 ? """{"message":"retry"}""" : """{"accepted":true}""",
                context.RequestAborted);
        };
        var conflictIdempotency = new IdempotencyMiddleware(conflictEndpoint);
        var conflictScope = new DbScopeMiddleware(context =>
            conflictIdempotency.InvokeAsync(
                context,
                context.RequestServices.GetRequiredService<AppDbContext>()));
        var rejectedResponse = await SendRequestAsync(
            serviceProvider,
            conflictScope,
            staffAId,
            "retry-conflict",
            """{"value":4}""");
        var acceptedResponse = await SendRequestAsync(
            serviceProvider,
            conflictScope,
            staffAId,
            "retry-conflict",
            """{"value":4}""");
        Assert.Equal(StatusCodes.Status409Conflict, rejectedResponse.StatusCode);
        Assert.Equal(StatusCodes.Status201Created, acceptedResponse.StatusCode);
        Assert.Equal(2, conflictEndpointCalls);

        await using (var verificationScope = serviceProvider.CreateAsyncScope())
        {
            var db = verificationScope.ServiceProvider.GetRequiredService<AppDbContext>();
            Assert.Equal(2, await db.AdminAuditLog.CountAsync(entry => entry.Action == "TestWrite"));
            Assert.Equal(1, await db.AdminAuditLog.CountAsync(entry => entry.Action == "RetryBody"));
            Assert.Equal(1, await db.AdminAuditLog.CountAsync(entry => entry.Action == "ConflictWrite"));
            Assert.Equal(4, await db.IdempotencyRecords.CountAsync());
            Assert.Contains(
                await db.IdempotencyRecords.AsNoTracking().Select(record => record.Key).ToListAsync(),
                key => key == "retry-conflict");

            var runner = verificationScope.ServiceProvider.GetRequiredService<TxRunner>();
            var attempts = 0;
            var retriedScope = await runner.RunAsync(
                new DatabaseScope([labAId], BypassRls: false),
                async cancellationToken =>
                {
                    attempts++;
                    if (attempts == 1)
                    {
                        await db.Database.ExecuteSqlRawAsync(
                            "DO $$ BEGIN RAISE EXCEPTION 'retry transaction' USING ERRCODE = '40001'; END $$;",
                            cancellationToken);
                    }

                    return await db.Database
                        .SqlQueryRaw<string>(
                            """
                            SELECT current_setting('transaction_isolation') || '|' ||
                                   current_setting('app.lab_ids', true) AS "Value"
                            """)
                        .SingleAsync(cancellationToken);
                });
            Assert.Equal(2, attempts);
            Assert.Equal($"read committed|{labAId}", retriedScope);
        }

        await using var pooledConnection = new NpgsqlConnection(connectionString);
        await pooledConnection.OpenAsync();
        await using var command = new NpgsqlCommand("SELECT current_setting('app.lab_ids', true)", pooledConnection);
        var pooledScope = await command.ExecuteScalarAsync();
        Assert.True(pooledScope is null or DBNull || string.IsNullOrEmpty(Convert.ToString(pooledScope)));
    }

    private static async Task<(int StatusCode, string Body)> SendRequestAsync(
        ServiceProvider serviceProvider,
        DbScopeMiddleware middleware,
        Guid userId,
        string idempotencyKey,
        string requestBody)
    {
        await using var scope = serviceProvider.CreateAsyncScope();
        var context = new DefaultHttpContext
        {
            RequestServices = scope.ServiceProvider
        };
        context.User = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, userId.ToString())],
            authenticationType: "test"));
        context.Request.Method = HttpMethods.Post;
        context.Request.Path = "/api/test";
        context.Request.ContentType = "application/json";
        context.Request.Headers["Idempotency-Key"] = idempotencyKey;
        context.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(requestBody));
        await using var responseBody = new MemoryStream();
        context.Response.Body = responseBody;

        await middleware.InvokeAsync(
            context,
            scope.ServiceProvider.GetRequiredService<AppDbContext>(),
            scope.ServiceProvider.GetRequiredService<TxRunner>());

        responseBody.Position = 0;
        using var reader = new StreamReader(responseBody, Encoding.UTF8);
        return (context.Response.StatusCode, await reader.ReadToEndAsync());
    }
}
