namespace BCentral.Hub.Core.Config;

// Where contract/ is. The schema file is read from the contract directory and never copied into
// hub/ (tasks/CONVENTIONS.md): in the image it is /contract (BCENTRAL_CONTRACT), on a
// workstation it is the repository's contract/ next to hub/, found by walking up from the
// running assembly, so tests and `dotnet run` need no configuration.
public static class ContractLocator
{
    public const string EnvironmentVariable = "BCENTRAL_CONTRACT";
    public const string SchemaFileName = "journal.schema.json";
    private const string ImagePath = "/contract";

    public static string Resolve(string? configured)
    {
        if (!string.IsNullOrEmpty(configured))
        {
            return Require(configured);
        }
        var fromEnvironment = Environment.GetEnvironmentVariable(EnvironmentVariable);
        if (!string.IsNullOrEmpty(fromEnvironment))
        {
            return Require(fromEnvironment);
        }
        if (File.Exists(Path.Combine(ImagePath, SchemaFileName)))
        {
            return ImagePath;
        }
        var fromTree = WalkUp(AppContext.BaseDirectory) ?? WalkUp(Directory.GetCurrentDirectory());
        return fromTree ?? throw new FileNotFoundException(
            $"contract/{SchemaFileName} was not found: set {EnvironmentVariable}, or run from inside the repository");
    }

    private static string Require(string directory)
    {
        var full = Path.GetFullPath(directory);
        if (!File.Exists(Path.Combine(full, SchemaFileName)))
        {
            throw new FileNotFoundException($"{Path.Combine(full, SchemaFileName)} does not exist");
        }
        return full;
    }

    private static string? WalkUp(string start)
    {
        var directory = new DirectoryInfo(start);
        while (directory is not null)
        {
            var candidate = Path.Combine(directory.FullName, "contract");
            if (File.Exists(Path.Combine(candidate, SchemaFileName)))
            {
                return candidate;
            }
            directory = directory.Parent;
        }
        return null;
    }
}
