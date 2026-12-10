using Microsoft.AspNetCore.Antiforgery;

namespace LabSoft.WebApi.Middleware;

public sealed class CsrfMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context, IAntiforgery antiforgery)
    {
        if (!HttpMethods.IsGet(context.Request.Method) &&
            !HttpMethods.IsHead(context.Request.Method) &&
            !HttpMethods.IsOptions(context.Request.Method) &&
            !HttpMethods.IsTrace(context.Request.Method) &&
            !context.Request.Path.Equals("/api/auth/google") &&
            !context.Request.Path.Equals("/api/auth/mobile/google") &&
            !context.Request.Path.Equals("/api/auth/mobile/refresh"))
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
}
