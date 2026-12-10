using System.Net;
using Microsoft.AspNetCore.HttpOverrides;

namespace LabSoft.WebApi.Hosting;

/// <summary>
/// Guide 6.2: nginx overwrites X-Forwarded-For (LAN: TCP peer; tunnel: CF-Connecting-IP) and sets
/// X-Forwarded-Proto. The API trusts those headers only from nginx's static compose address
/// (<c>Proxy:NginxIp</c>), so audit rows and rate-limit partitions use the real client IP and HTTPS
/// cookies work behind TLS termination. Without <c>Proxy:NginxIp</c> no forwarded header is trusted.
/// </summary>
public static class ForwardedHeadersSetup
{
    public const string NginxIpKey = "Proxy:NginxIp";

    public static IServiceCollection AddNginxForwardedHeaders(this IServiceCollection services)
    {
        services.AddOptions<ForwardedHeadersOptions>().Configure<IConfiguration>((options, configuration) =>
        {
            options.KnownProxies.Clear();
            options.KnownIPNetworks.Clear();
            options.ForwardLimit = 1; // nginx is the only hop the API trusts
            options.ForwardedHeaders = ForwardedHeaders.None;

            var configured = configuration[NginxIpKey];
            if (string.IsNullOrWhiteSpace(configured))
            {
                return;
            }

            if (!IPAddress.TryParse(configured, out var nginx))
            {
                throw new InvalidOperationException($"{NginxIpKey} must be an IP address.");
            }

            options.KnownProxies.Add(nginx);
            options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
        });
        return services;
    }
}
