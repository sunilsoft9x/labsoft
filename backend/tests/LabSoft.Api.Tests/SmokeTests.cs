using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace LabSoft.Api.Tests;

public sealed class SmokeTests(WebApplicationFactory<Program> factory)
    : IClassFixture<WebApplicationFactory<Program>>
{
    [Fact]
    public async Task HealthLive_ReturnsOk()
    {
        using var client = factory.CreateClient();
        var response = await client.GetAsync("/health/live");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task HealthLive_SkipsDatabaseMiddlewares()
    {
        using var healthFactory = factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureServices(services =>
                services.Remove(services.Single(descriptor => descriptor.ImplementationType == typeof(LabSoft.WebApi.OutboxScheduler))));
            builder.ConfigureAppConfiguration((_, configuration) =>
                configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ConnectionStrings:Db"] =
                        "Host=127.0.0.1;Port=1;Database=unavailable;Username=unavailable;Password=unavailable"
                }));
        });
        using var client = healthFactory.CreateClient();

        var response = await client.GetAsync("/health/live");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }
}
