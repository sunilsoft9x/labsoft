using LabSoft.WebApi.Authentication;
using Microsoft.Extensions.Configuration;

namespace LabSoft.Api.Tests;

public sealed class GoogleClientIdsTests
{
    private static IConfiguration Config(params string?[] ids) => new ConfigurationBuilder()
        .AddInMemoryCollection(ids.Select((id, index) =>
            new KeyValuePair<string, string?>($"Google:ClientIds:{index}", id)))
        .Build();

    [Fact]
    public void EmptySlotsFromComposeAreSkipped()
    {
        // compose.yaml passes web, Android and iOS client ids; GOOGLE_IOS_CLIENT_ID is usually empty.
        Assert.Equal(["web-client", "android-client"], GoogleTokenValidator.ConfiguredAudiences(Config("web-client", "android-client", "")));
        Assert.Equal(["web-client"], GoogleTokenValidator.ConfiguredAudiences(Config("web-client", " ", null)));
    }

    [Fact]
    public void NoClientIdAtAllIsAConfigurationError()
    {
        Assert.Throws<InvalidOperationException>(() => GoogleTokenValidator.ConfiguredAudiences(Config()));
        Assert.Throws<InvalidOperationException>(() => GoogleTokenValidator.ConfiguredAudiences(Config("", "  ")));
    }
}
