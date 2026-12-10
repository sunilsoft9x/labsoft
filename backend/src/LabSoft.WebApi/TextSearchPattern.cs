namespace LabSoft.WebApi;

internal static class TextSearchPattern
{
    internal const string EscapeCharacter = "\\";

    internal static string Escape(string value) =>
        value.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("%", "\\%", StringComparison.Ordinal)
            .Replace("_", "\\_", StringComparison.Ordinal);

    internal static string Contains(string value) => $"%{Escape(value)}%";
}
