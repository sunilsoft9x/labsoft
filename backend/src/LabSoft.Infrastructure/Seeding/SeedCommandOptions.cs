namespace LabSoft.Infrastructure.Seeding;

public enum SeedEnvironment
{
    Development,
    Production
}

public sealed record SeedCommandOptions(
    SeedEnvironment Environment,
    string? LabsPath,
    string? SuperAdminEmail)
{
    public static SeedCommandOptions Parse(IReadOnlyList<string> args)
    {
        string? environment = null;
        string? labsPath = null;
        string? superAdminEmail = null;

        for (var index = 0; index < args.Count; index++)
        {
            var option = args[index];
            if (option is not ("--env" or "--labs" or "--superadmin-email"))
            {
                throw new SeedException($"Unknown seed option '{option}'.");
            }

            if (index + 1 >= args.Count || args[index + 1].StartsWith("--", StringComparison.Ordinal))
            {
                throw new SeedException($"Seed option '{option}' requires a value.");
            }

            var value = args[++index].Trim();
            if (string.IsNullOrWhiteSpace(value))
            {
                throw new SeedException($"Seed option '{option}' requires a non-empty value.");
            }

            switch (option)
            {
                case "--env":
                    if (environment is not null)
                    {
                        throw new SeedException("Seed option '--env' may only be specified once.");
                    }

                    environment = value;
                    break;
                case "--labs":
                    if (labsPath is not null)
                    {
                        throw new SeedException("Seed option '--labs' may only be specified once.");
                    }

                    labsPath = value;
                    break;
                case "--superadmin-email":
                    if (superAdminEmail is not null)
                    {
                        throw new SeedException("Seed option '--superadmin-email' may only be specified once.");
                    }

                    superAdminEmail = value;
                    break;
            }
        }

        var parsedEnvironment = environment?.ToLowerInvariant() switch
        {
            "dev" => SeedEnvironment.Development,
            "prod" => SeedEnvironment.Production,
            null => throw new SeedException("Seed requires '--env dev' or '--env prod'."),
            _ => throw new SeedException("Seed environment must be 'dev' or 'prod'.")
        };

        if (parsedEnvironment == SeedEnvironment.Production && labsPath is null)
        {
            throw new SeedException("Production seed requires '--labs <path>'.");
        }

        return new SeedCommandOptions(parsedEnvironment, labsPath, superAdminEmail);
    }
}

public sealed class SeedException(string message, Exception? innerException = null)
    : Exception(message, innerException);
