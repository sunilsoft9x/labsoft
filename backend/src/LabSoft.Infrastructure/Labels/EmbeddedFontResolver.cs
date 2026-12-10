using System.Reflection;
using PdfSharp.Fonts;

namespace LabSoft.Infrastructure.Labels;

/// <summary>
/// Provides embedded Apache-2.0 Roboto font bytes to PDFsharp so label PDFs render identically
/// without relying on operating-system fonts.
/// </summary>
public sealed class EmbeddedFontResolver : IFontResolver
{
    public const string FamilyName = "Roboto";
    private const string RegularFaceName = "Roboto-Regular";
    private const string BoldFaceName = "Roboto-Bold";

    private static readonly Lock RegistrationLock = new();
    private static readonly Lazy<byte[]> RegularBytes = new(() => LoadFontResource("Roboto-Regular.ttf"));
    private static readonly Lazy<byte[]> BoldBytes = new(() => LoadFontResource("Roboto-Bold.ttf"));

    /// <summary>Registers this resolver once per process if no resolver has been configured yet.</summary>
    public static void EnsureRegistered()
    {
        if (GlobalFontSettings.FontResolver is EmbeddedFontResolver)
        {
            return;
        }

        lock (RegistrationLock)
        {
            GlobalFontSettings.FontResolver ??= new EmbeddedFontResolver();
        }
    }

    public FontResolverInfo? ResolveTypeface(string familyName, bool bold, bool italic)
    {
        return new FontResolverInfo(bold ? BoldFaceName : RegularFaceName);
    }

    public byte[]? GetFont(string faceName) => faceName switch
    {
        BoldFaceName => BoldBytes.Value,
        _ => RegularBytes.Value
    };

    private static byte[] LoadFontResource(string fileName)
    {
        var assembly = typeof(EmbeddedFontResolver).Assembly;
        var resourceName = assembly.GetManifestResourceNames()
            .SingleOrDefault(name => name.EndsWith(fileName, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException($"Embedded font resource '{fileName}' was not found.");

        using var stream = assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"Unable to open embedded font resource '{resourceName}'.");
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return memory.ToArray();
    }
}
