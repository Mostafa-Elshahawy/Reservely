namespace Reservely.ArchitectureTests.Infrastructure;

internal static class RepositoryPaths
{
    public static string Root { get; } = FindRepositoryRoot();

    public static string Backend { get; } = Path.Combine(Root, "Backend");

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "global.json")) &&
                Directory.Exists(Path.Combine(directory.FullName, "Backend")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate the repository root.");
    }
}
