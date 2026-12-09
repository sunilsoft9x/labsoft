using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace LabSoft.WebApi.Authentication;

public static class DevIdentityProvider
{
    public const string DefaultDiscoveryUrl = "https://accounts.google.com/.well-known/openid-configuration";
    public const string DiscoveryUrlConfigKey = "Authentication:GoogleDiscoveryUrl";

    public static IServiceCollection AddGoogleOidcConfiguration(this IServiceCollection services)
    {
        services.AddHostedService<StartupValidationService>();
        services.AddSingleton<IConfigurationManager<OpenIdConnectConfiguration>>(sp =>
        {
            var configuration = sp.GetRequiredService<IConfiguration>();
            var environment = sp.GetRequiredService<IHostEnvironment>();
            var discoveryUrl = ResolveDiscoveryUrl(configuration, environment);
            var isDevOverride = environment.IsDevelopment() &&
                                !string.Equals(discoveryUrl, DefaultDiscoveryUrl, StringComparison.Ordinal);
            var retriever = new HttpDocumentRetriever { RequireHttps = !isDevOverride };
            return new ConfigurationManager<OpenIdConnectConfiguration>(
                discoveryUrl,
                new OpenIdConnectConfigurationRetriever(),
                retriever);
        });
        return services;
    }

    public static string ResolveDiscoveryUrl(IConfiguration configuration, IHostEnvironment environment)
    {
        var configured = configuration[DiscoveryUrlConfigKey];
        if (string.IsNullOrWhiteSpace(configured))
        {
            return DefaultDiscoveryUrl;
        }

        if (!environment.IsDevelopment())
        {
            throw new InvalidOperationException(
                $"{DiscoveryUrlConfigKey} is permitted only in the Development environment.");
        }

        if (!Uri.TryCreate(configured, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
            (!string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase) &&
             !string.Equals(uri.Host, "127.0.0.1", StringComparison.Ordinal)))
        {
            throw new InvalidOperationException(
                $"{DiscoveryUrlConfigKey} in Development must be an http/https URL hosted on localhost or 127.0.0.1.");
        }

        return configured;
    }

    private sealed class StartupValidationService(
        IConfiguration configuration,
        IHostEnvironment environment) : IHostedService
    {
        public Task StartAsync(CancellationToken cancellationToken)
        {
            _ = ResolveDiscoveryUrl(configuration, environment);
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
