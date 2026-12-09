namespace LabSoft.Infrastructure.Registry;

public sealed record StudentRegistryImportOptions(string CsvPath)
{
    public static StudentRegistryImportOptions Parse(IReadOnlyList<string> args)
    {
        if (args.Count != 2 || args[0] != "--csv" || string.IsNullOrWhiteSpace(args[1]))
        {
            throw new StudentRegistryImportException("Student import requires '--csv <path>'.");
        }

        return new StudentRegistryImportOptions(args[1]);
    }
}

public sealed class StudentRegistryImportException(string message, Exception? innerException = null)
    : Exception(message, innerException);
