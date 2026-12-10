namespace LabSoft.Infrastructure.Labels;

/// <summary>Supported label sheet and single-label PDF layouts.</summary>
public enum LabelFormat
{
    Thermal50x25,
    A4MultiUp65
}

/// <summary>Content rendered onto a single inventory, asset, or storage location label.</summary>
public sealed record LabelSpec(
    string Payload,
    string Title,
    string Subtitle,
    string CodeText);
