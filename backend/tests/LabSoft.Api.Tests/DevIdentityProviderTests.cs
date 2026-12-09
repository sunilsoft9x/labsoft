using LabSoft.WebApi.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;

namespace LabSoft.Api.Tests;

public sealed class DevIdentityProviderTests
{
    [Fact]
    public void ProductionWithGoogleDiscoveryUrl_RefusesToStart()
    {
        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Production");
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Db"] = "Host=localhost;Database=labsoft;Username=labsoft_app;Password=placeholder",
                ["Google:ClientIds:0"] = "web-client",
                [DevIdentityProvider.DiscoveryUrlConfigKey] = "http://localhost:5099/.well-known/openid-configuration"
            }));
        });

        var exception = Assert.Throws<InvalidOperationException>(() => factory.CreateClient());
        Assert.Contains(DevIdentityProvider.DiscoveryUrlConfigKey, exception.Message, StringComparison.Ordinal);
        Assert.Contains("Development", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("https://accounts.evil.example/.well-known/openid-configuration")]
    [InlineData("http://192.168.1.50:5099/.well-known/openid-configuration")]
    [InlineData("file:///etc/passwd")]
    public void DevelopmentWithNonLocalhostGoogleDiscoveryUrl_RefusesToStart(string discoveryUrl)
    {
        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development");
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Db"] = "Host=localhost;Database=labsoft;Username=labsoft_app;Password=placeholder",
                ["Google:ClientIds:0"] = "web-client",
                [DevIdentityProvider.DiscoveryUrlConfigKey] = discoveryUrl
            }));
        });

        var exception = Assert.Throws<InvalidOperationException>(() => factory.CreateClient());
        Assert.Contains("localhost", exception.Message, StringComparison.Ordinal);
    }
}
