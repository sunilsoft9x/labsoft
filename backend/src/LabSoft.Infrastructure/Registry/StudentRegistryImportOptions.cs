namespace LabSoft.Infrastructure.Registry;

public sealed record StudentRegistryImportOptions(string CsvPath, bool AllowMassDeactivation = false)
{
    public static StudentRegistryImportOptions Parse(IReadOnlyList<string> args)
    {
        string? csvPath = null;
        var allowMassDeactivation = false;
        for (var index = 0; index < args.Count; index++)
        {
            switch (args[index])
            {
                case "--csv":
                    if (csvPath is not null)
                    {
                        throw new StudentRegistryImportException("Student import option '--csv' may only be specified once.");
                    }

                    if (index + 1 >= args.Count || args[index + 1].StartsWith("--", StringComparison.Ordinal))
                    {
                        throw new StudentRegistryImportException("Student import option '--csv' requires a path.");
                    }

                    csvPath = args[++index].Trim();
                    if (string.IsNullOrWhiteSpace(csvPath))
                    {
                        throw new StudentRegistryImportException("Student import option '--csv' requires a non-empty path.");
                    }

                    break;
                case "--allow-mass-deactivation":
                    if (allowMassDeactivation)
                    {
                        throw new StudentRegistryImportException(
                            "Student import option '--allow-mass-deactivation' may only be specified once.");
                    }

                    allowMassDeactivation = true;
                    break;
                default:
                    throw new StudentRegistryImportException($"Unknown student import option '{args[index]}'.");
            }
        }

        if (csvPath is null)
        {
            throw new StudentRegistryImportException("Student import requires '--csv <path>'.");
        }

        return new StudentRegistryImportOptions(csvPath, allowMassDeactivation);
    }
}

public sealed class StudentRegistryImportException : RegistryImportException
{
    public StudentRegistryImportException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }

    public StudentRegistryImportException(IReadOnlyList<string> errors, int totalErrors)
        : base(errors, totalErrors)
    {
    }

    /// <summary>True when the only reason for refusal is the mass-deactivation guard.</summary>
    public bool MassDeactivationBlocked { get; init; }
}
