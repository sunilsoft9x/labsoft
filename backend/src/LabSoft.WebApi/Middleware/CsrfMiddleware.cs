using Microsoft.AspNetCore.Antiforgery;

namespace LabSoft.WebApi.Middleware;

public sealed class CsrfMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context, IAntiforgery antiforgery)
    {
        // This machine endpoint validates its own backup-host token; browser cookies cannot authorize it.
        if (!HttpMethods.IsGet(context.Request.Method) &&
            !HttpMethods.IsHead(context.Request.Method) &&
            !HttpMethods.IsOptions(context.Request.Method) &&
            !HttpMethods.IsTrace(context.Request.Method) &&
            !context.Request.Path.Equals("/api/auth/google") &&
            !context.Request.Path.Equals("/api/auth/mobile/google") &&
            !context.Request.Path.Equals("/api/auth/mobile/refresh") &&
            !context.Request.Path.Equals("/api/admin/backup-status") &&
            !UsesBearerToken(context))
        {
            try
            {
                await antiforgery.ValidateRequestAsync(context);
            }
            catch (AntiforgeryValidationException)
            {
                context.Response.StatusCode = StatusCodes.Status400BadRequest;
                await context.Response.WriteAsJsonAsync(new { title = "Invalid antiforgery token." });
                return;
            }
        }

        await next(context);
    }

    // A request with a Bearer header is authenticated only by the mobile JWT scheme (the cookie is
    // ignored), and browsers never attach that header cross-site on their own, so it cannot be a
    // CSRF vector. Without this exemption the mobile app could not make any mutating call.
    private static bool UsesBearerToken(HttpContext context) =>
        context.Request.Headers.Authorization.ToString()
            .StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase);
}
