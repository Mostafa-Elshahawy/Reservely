using Reservely.ArchitectureTests.Infrastructure;

namespace Reservely.ArchitectureTests;

public sealed class SolutionLayoutTests
{
    [Fact]
    public void RootSolutionContainsEveryBackendProject()
    {
        var solutionPath = Path.Combine(RepositoryPaths.Backend, "Reservely.sln");
        var solution = File.ReadAllText(solutionPath).Replace('\\', '/');
        var backendProjects = Directory
            .EnumerateFiles(RepositoryPaths.Backend, "*.csproj", SearchOption.AllDirectories)
            .Where(path => !IsBuildOutput(path))
            .Select(path => Path.GetRelativePath(RepositoryPaths.Backend, path).Replace('\\', '/'))
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        Assert.NotEmpty(backendProjects);
        foreach (var project in backendProjects)
        {
            Assert.Contains($"\"{project}\"", solution, StringComparison.OrdinalIgnoreCase);
        }
    }

    private static bool IsBuildOutput(string path)
    {
        var relativePath = Path.GetRelativePath(RepositoryPaths.Backend, path);
        var segments = relativePath.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return segments.Any(segment =>
            segment.Equals("bin", StringComparison.OrdinalIgnoreCase) ||
            segment.Equals("obj", StringComparison.OrdinalIgnoreCase));
    }
}
