using System.Reflection;
using System.Text.Json;

namespace LabSoft.WebApi.Cloudflare;

/// <summary>
/// The Cloudflare Access Bypass paths, loaded from ops/cloudflare/access-bypass.json (embedded at build),
/// the same file that drives the Cloudflare dashboard setup. Matching follows Cloudflare's path rules:
/// "/x" matches exactly "/x"; "/x/*" matches anything below "/x/" but not "/x" itself.
/// </summary>
public sealed class AccessBypassList
{
    public const string ResourceName = "LabSoft.WebApi.Cloudflare.access-bypass.json";

    private readonly string[] exact;
    private readonly string[] prefixes;

    public AccessBypassList(IEnumerable<string> patterns, IEnumerable<string>? mobileSignInPaths = null)
    {
        MobileSignInPaths = (mobileSignInPaths ?? []).ToArray();
        Patterns = patterns.ToArray();
        foreach (var pattern in Patterns)
        {
            if (!pattern.StartsWith('/') || pattern.Contains("..", StringComparison.Ordinal) ||
                pattern.IndexOf('*') is var star && star >= 0 && (star != pattern.Length - 1 || !pattern.EndsWith("/*", StringComparison.Ordinal)))
            {
                throw new InvalidOperationException($"Unsupported Access bypass pattern '{pattern}'. Use '/path' or '/path/*'.");
            }
        }

        exact = Patterns.Where(p => !p.EndsWith("/*", StringComparison.Ordinal)).ToArray();
        prefixes = Patterns.Where(p => p.EndsWith("/*", StringComparison.Ordinal)).Select(p => p[..^1]).ToArray();
    }

    public IReadOnlyList<string> Patterns { get; }

    /// <summary>API paths a mobile-path request may call without a Bearer token (sign-in and refresh).</summary>
    public IReadOnlyList<string> MobileSignInPaths { get; }

    public static AccessBypassList LoadEmbedded()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"Embedded resource {ResourceName} is missing.");
        using var document = JsonDocument.Parse(stream);
        static IEnumerable<string> Strings(JsonElement array) => array.EnumerateArray()
            .Select(element => element.GetString() ?? throw new InvalidOperationException("Null path in access-bypass.json."));
        return new AccessBypassList(Strings(document.RootElement.GetProperty("bypass")),
            Strings(document.RootElement.GetProperty("mobile").GetProperty("signInPaths")));
    }

    /// <summary>Case-sensitive, like Cloudflare's path match. The path is the decoded request path.</summary>
    public bool IsBypassed(PathString path)
    {
        var value = path.Value ?? "/";
        // Never let encoded or dot segments sneak a staff path under a bypassed prefix.
        if (value.Contains("/../", StringComparison.Ordinal) || value.EndsWith("/..", StringComparison.Ordinal) ||
            value.Contains("/./", StringComparison.Ordinal) || value.Contains('%') || value.Contains('\\'))
        {
            return false;
        }

        return exact.Contains(value, StringComparer.Ordinal) ||
               prefixes.Any(prefix => value.StartsWith(prefix, StringComparison.Ordinal) && value.Length > prefix.Length);
    }
}
