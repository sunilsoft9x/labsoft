using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using LabSoft.Application.Authorization;
using LabSoft.Infrastructure.Persistence;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;

namespace LabSoft.WebApi.Backups;

/// <summary>Report an attempted backup upload from the trusted backup service.</summary>
public sealed record BackupStatusRequest(
    string Destination,
    bool Ok,
    long SizeBytes,
    string? Error,
    string? FileName);

public static partial class BackupStatusEndpoints
{
    private const string DefaultHostTokenFile = "/run/secrets/backup_host_token";

    [GeneratedRegex("^[a-z0-9][a-z0-9_-]{0,62}$", RegexOptions.CultureInvariant)]
    private static partial Regex DestinationPattern();

    public static void MapBackupStatusEndpoints(this WebApplication app)
    {
        app.MapPost("/api/admin/backup-status", RecordAsync)
            .WithName("RecordBackupStatus")
            .WithSummary("Record a backup destination result")
            .WithDescription("Accepts upload status from the backup service using its Docker-secret bearer token.")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status503ServiceUnavailable);

        app.MapGet("/api/admin/backup-status", ListAsync)
            .RequireAuthorization()
            .WithName("ListBackupStatus")
            .WithSummary("List backup destination status")
            .WithDescription("Returns the latest upload attempt and last successful backup for each destination.")
            .Produces<IReadOnlyList<BackupDestinationResponse>>()
            .Produces(StatusCodes.Status403Forbidden);
    }

    private static async Task<Results<NoContent, ValidationProblem, StatusCodeHttpResult, UnauthorizedHttpResult>> RecordAsync(
        BackupStatusRequest? request,
        IConfiguration configuration,
        IBackupStatusService service,
        HttpContext context,
        ILoggerFactory loggerFactory,
        CancellationToken cancellationToken)
    {
        var authorization = context.Request.Headers.Authorization.ToString();
        var suppliedToken = authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
            ? authorization["Bearer ".Length..]
            : string.Empty;
        if (suppliedToken.Length == 0)
        {
            return TypedResults.Unauthorized();
        }

        var tokenFile = configuration["Backup:HostTokenFile"] ?? DefaultHostTokenFile;
        string expectedToken;
        try
        {
            expectedToken = (await File.ReadAllTextAsync(tokenFile, cancellationToken)).Trim();
        }
        catch (IOException exception)
        {
            loggerFactory.CreateLogger("BackupStatusEndpoints")
                .LogError(exception, "Cannot read backup host token file {TokenFile}.", tokenFile);
            return TypedResults.StatusCode(StatusCodes.Status503ServiceUnavailable);
        }
        catch (UnauthorizedAccessException exception)
        {
            loggerFactory.CreateLogger("BackupStatusEndpoints")
                .LogError(exception, "Cannot read backup host token file {TokenFile}.", tokenFile);
            return TypedResults.StatusCode(StatusCodes.Status503ServiceUnavailable);
        }

        if (string.IsNullOrEmpty(expectedToken) || !TokensMatch(expectedToken, suppliedToken))
        {
            return TypedResults.Unauthorized();
        }

        // Validate only after the caller has proved it holds the backup host token.
        if (request is null || !IsValid(request))
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                ["request"] = ["Destination, size, error, or file name is invalid."]
            });
        }

        await service.RecordAsync(
            new BackupStatusReport(request.Destination, request.Ok, request.SizeBytes, request.Error, request.FileName),
            cancellationToken);
        return TypedResults.NoContent();
    }

    private static async Task<Results<Ok<IReadOnlyList<BackupDestinationResponse>>, ForbidHttpResult>> ListAsync(
        ICurrentUser currentUser,
        AppDbContext db,
        IBackupStatusService service,
        CancellationToken cancellationToken)
    {
        var isSuperAdmin = !currentUser.IsStudent && await db.StaffUsers.AsNoTracking().AnyAsync(
            user => user.Id == currentUser.UserId && user.IsActive && user.IsSuperAdmin,
            cancellationToken);
        if (!isSuperAdmin)
        {
            return TypedResults.Forbid();
        }

        return TypedResults.Ok(await service.GetAllAsync(cancellationToken));
    }

    private static bool IsValid(BackupStatusRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Destination) ||
            !DestinationPattern().IsMatch(request.Destination) ||
            request.SizeBytes < 0 ||
            request.Error?.Length > 1000)
        {
            return false;
        }

        if (!request.Ok)
        {
            return !string.IsNullOrWhiteSpace(request.Error) && request.FileName is null;
        }

        return request.SizeBytes > 0 &&
            request.Error is null &&
            request.FileName is { Length: <= 128 } fileName &&
            fileName.StartsWith("labsoft_", StringComparison.Ordinal) &&
            fileName.EndsWith(".dump.age", StringComparison.Ordinal) &&
            Path.GetFileName(fileName) == fileName;
    }

    private static bool TokensMatch(string expectedToken, string suppliedToken)
    {
        var expectedHash = SHA256.HashData(Encoding.UTF8.GetBytes(expectedToken));
        var suppliedHash = SHA256.HashData(Encoding.UTF8.GetBytes(suppliedToken));
        return CryptographicOperations.FixedTimeEquals(expectedHash, suppliedHash);
    }
}
