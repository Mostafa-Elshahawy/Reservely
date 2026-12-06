using System.Xml.Linq;
using Reservely.ArchitectureTests.Infrastructure;

namespace Reservely.ArchitectureTests;

public sealed class ProjectReferenceTests
{
    [Fact]
    public void GatewayHasNoProjectReferences()
    {
        var gatewayProject = Path.Combine(
            RepositoryPaths.Backend,
            "Gateway",
            "Reservely.Gateway",
            "Reservely.Gateway.csproj");

        var references = ReadProjectReferences(gatewayProject);

        Assert.Empty(references);
    }

    [Fact]
    public void ServicesDoNotReferenceSiblingServices()
    {
        var servicesRoot = Path.Combine(RepositoryPaths.Backend, "Services");
        if (!Directory.Exists(servicesRoot))
        {
            return;
        }

        var buildingBlocksRoot = Path.GetFullPath(
            Path.Combine(RepositoryPaths.Backend, "BuildingBlocks"));
        var serviceProjects = Directory.EnumerateFiles(
            servicesRoot,
            "*.csproj",
            SearchOption.AllDirectories);

        foreach (var serviceProject in serviceProjects)
        {
            foreach (var reference in ReadProjectReferences(serviceProject))
            {
                var referencedProject = Path.GetFullPath(
                    Path.Combine(Path.GetDirectoryName(serviceProject)!, reference));
                Assert.True(
                    IsWithin(referencedProject, buildingBlocksRoot),
                    $"{Path.GetFileName(serviceProject)} references disallowed project {reference}.");
            }
        }
    }

    private static string[] ReadProjectReferences(string projectPath) =>
        XDocument.Load(projectPath)
            .Descendants("ProjectReference")
            .Select(reference => (string?)reference.Attribute("Include"))
            .Where(reference => !string.IsNullOrWhiteSpace(reference))
            .Cast<string>()
            .ToArray();

    private static bool IsWithin(string candidatePath, string parentPath) =>
        candidatePath.StartsWith(
            parentPath + Path.DirectorySeparatorChar,
            StringComparison.OrdinalIgnoreCase);
}
