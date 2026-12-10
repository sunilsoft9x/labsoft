using System.Security.Cryptography;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using LabSoft.Domain.Entities;
using LabSoft.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace LabSoft.WebApi.Middleware;

public sealed class IdempotencyMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context, AppDbContext db)
    {
        var cancellationToken = context.RequestAborted;
        if (!IsMutatingMethod(context.Request.Method) ||
            context.Request.Path.Equals("/api/auth/google") ||
            context.Request.Path.Equals("/api/auth/mobile/google") ||
            context.Request.Path.Equals("/api/auth/mobile/refresh") ||
            context.Request.Path.Equals("/api/auth/logout") ||
            context.Request.Path.Equals("/api/labels") ||
            context.User.Identity?.IsAuthenticated != true)
        {
            await next(context);
            return;
        }

        var userIdClaim = context.User.FindFirstValue(ClaimTypes.NameIdentifier)
            ?? context.User.FindFirstValue("sub");
        if (!Guid.TryParse(userIdClaim, out var userId))
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        if (!context.Request.Headers.TryGetValue("Idempotency-Key", out var keyValues) ||
            keyValues.Count != 1 ||
            string.IsNullOrWhiteSpace(keyValues[0]))
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        var key = keyValues[0]!;
        var requestHash = await ComputeRequestHashAsync(context.Request, cancellationToken);
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))",
            cancellationToken);

        var existing = await db.IdempotencyRecords
            .AsNoTracking()
            .SingleOrDefaultAsync(record => record.Key == key, cancellationToken);
        if (existing is not null)
        {
            if (existing.UserId != userId ||
                !CryptographicOperations.FixedTimeEquals(existing.RequestHash, requestHash))
            {
                await WriteConflictAsync(context, cancellationToken);
                return;
            }

            context.Response.StatusCode = existing.ResponseStatus;
            context.Response.ContentType = "application/json";
            if (existing.ResponseStatus is not StatusCodes.Status204NoContent and not StatusCodes.Status304NotModified)
            {
                await context.Response.WriteAsync(existing.ResponseBody.RootElement.GetRawText(), cancellationToken);
            }

            return;
        }

        await using var responseBody = new MemoryStream();
        var originalBody = context.Response.Body;
        context.Response.Body = responseBody;
        try
        {
            await next(context);
        }
        finally
        {
            context.Response.Body = originalBody;
        }

        var responseBytes = responseBody.ToArray();
        if (context.Response.StatusCode is >= StatusCodes.Status200OK and < StatusCodes.Status300MultipleChoices)
        {
            using var jsonBody = responseBytes.Length == 0
                ? JsonDocument.Parse("null")
                : JsonDocument.Parse(responseBytes);
            db.IdempotencyRecords.Add(new IdempotencyRecord
            {
                Key = key,
                UserId = userId,
                RequestHash = requestHash,
                ResponseStatus = context.Response.StatusCode,
                ResponseBody = jsonBody
            });
            await db.SaveChangesAsync(cancellationToken);
        }

        await originalBody.WriteAsync(responseBytes, cancellationToken);
    }

    private static bool IsMutatingMethod(string method) =>
        HttpMethods.IsPost(method) ||
        HttpMethods.IsPut(method) ||
        HttpMethods.IsPatch(method) ||
        HttpMethods.IsDelete(method);

    private static async Task<byte[]> ComputeRequestHashAsync(
        HttpRequest request,
        CancellationToken cancellationToken)
    {
        request.Body.Position = 0;

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var prefix = Encoding.UTF8.GetBytes(
            $"{request.Method}\n{request.PathBase}{request.Path}{request.QueryString}\n{request.ContentType}\n");
        hash.AppendData(prefix);

        var buffer = new byte[81920];
        int bytesRead;
        while ((bytesRead = await request.Body.ReadAsync(buffer, cancellationToken)) > 0)
        {
            hash.AppendData(buffer.AsSpan(0, bytesRead));
        }

        request.Body.Position = 0;
        return hash.GetHashAndReset();
    }

    private static async Task WriteConflictAsync(HttpContext context, CancellationToken cancellationToken)
    {
        context.Response.StatusCode = StatusCodes.Status409Conflict;
        context.Response.ContentType = "application/problem+json";
        await context.Response.WriteAsync(
            """{"title":"The Idempotency-Key was already used for a different request."}""",
            cancellationToken);
    }
}
