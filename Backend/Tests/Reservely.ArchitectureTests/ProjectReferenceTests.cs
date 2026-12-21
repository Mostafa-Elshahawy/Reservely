using System.Xml.Linq;
using Reservely.ArchitectureTests.Infrastructure;

namespace Reservely.ArchitectureTests;

public sealed class ProjectReferenceTests
{
    [Theory]
    [InlineData("Reservely.API")]
    [InlineData("Reservely.Infrastructure")]
    [InlineData("Reserverly.Application")]
    [InlineData("Reserverly.Domain")]
    [InlineData("Reservely.API.IntegrationTests")]
    public void LegacyProjectsAreRetired(string project)
    {
        Assert.False(File.Exists(Path.Combine(RepositoryPaths.Backend, project, project + ".csproj")));
        Assert.DoesNotContain(project + ".csproj", File.ReadAllText(Path.Combine(RepositoryPaths.Backend, "Reservely.sln")));
    }

    [Theory]
    [InlineData("Auth")]
    [InlineData("Inventory")]
    [InlineData("Reservation")]
    public void ApiHostsReferenceObservabilityAndOnlyPermittedDependencies(string owner)
    {
        var root = Path.Combine(RepositoryPaths.Backend, "Services", owner);
        var host = Path.Combine(root, $"Reservely.{owner}.Api");
        var references = ReadProjectReferences(Path.Combine(host, $"Reservely.{owner}.Api.csproj"));
        Assert.Contains(Block("Observability"), references.Select(reference => Path.GetFullPath(Path.Combine(host, reference))));
        Assert.All(references, reference =>
        {
            var path = Path.GetFullPath(Path.Combine(host, reference));
            Assert.True(IsWithin(path, root) || path == Block("Observability") ||
                (owner is "Inventory" or "Reservation" && path == Block("Messaging")), reference);
        });
    }

    [Theory]
    [InlineData("Search", "Reservely.Search.Api")]
    [InlineData("Notification", "Reservely.Notification.Worker")]
    public void WorkerAndSearchReferenceOnlySharedBlocks(string owner, string project)
    {
        var host = Path.Combine(RepositoryPaths.Backend, "Services", owner, project);
        var references = ReadProjectReferences(Path.Combine(host, project + ".csproj"))
            .Select(reference => Path.GetFullPath(Path.Combine(host, reference)));
        Assert.Equal([Block("Contracts"), Block("Messaging"), Block("Observability")], references.Order());
    }

    [Fact]
    public void GatewayReferencesOnlyObservability()
    {
        var gatewayProject = Path.Combine(
            RepositoryPaths.Backend,
            "Gateway",
            "Reservely.Gateway",
            "Reservely.Gateway.csproj");

        var references = ReadProjectReferences(gatewayProject);

        Assert.Equal(Block("Observability"), Path.GetFullPath(Path.Combine(
            Path.GetDirectoryName(gatewayProject)!, Assert.Single(references))));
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
            var ownerRoot = GetOwnerRoot(serviceProject, servicesRoot);
            foreach (var reference in ReadProjectReferences(serviceProject))
            {
                var referencedProject = Path.GetFullPath(
                    Path.Combine(Path.GetDirectoryName(serviceProject)!, reference));
                Assert.True(
                    IsWithin(referencedProject, ownerRoot) ||
                    IsWithin(referencedProject, buildingBlocksRoot),
                    $"{Path.GetFileName(serviceProject)} references disallowed project {reference}.");
            }
        }
    }

    [Fact]
    public void OwnerInfrastructureReferencesOnlyItsDomainProject()
    {
        var servicesRoot = Path.Combine(RepositoryPaths.Backend, "Services");
        var infrastructureProjects = Directory.Exists(servicesRoot)
            ? Directory.EnumerateFiles(
                servicesRoot,
                "*.Infrastructure.csproj",
                SearchOption.AllDirectories)
            : [];

        foreach (var infrastructureProject in infrastructureProjects)
        {
            var ownerRoot = GetOwnerRoot(infrastructureProject, servicesRoot);
            var ownerName = Path.GetFileName(ownerRoot);
            var expectedDomainProject = Path.GetFullPath(Path.Combine(
                ownerRoot,
                $"Reservely.{ownerName}.Domain",
                $"Reservely.{ownerName}.Domain.csproj"));
            var references = ReadProjectReferences(infrastructureProject)
                .Select(reference => Path.GetFullPath(Path.Combine(
                    Path.GetDirectoryName(infrastructureProject)!,
                    reference)))
                .ToArray();

            string[] expected = ownerName is "Inventory" or "Reservation"
                ? [expectedDomainProject, Block("Contracts"), Block("Messaging")] : [expectedDomainProject];
            Assert.Equal(expected.Order(), references.Order());
        }
    }

    [Fact]
    public void ReferencePathsUsePortableSeparators()
    {
        var project = XDocument.Parse("""
            <Project><ItemGroup>
              <ProjectReference Include="..\Domain\Domain.csproj" />
              <ProjectReference Include="../Other/Other.csproj" />
            </ItemGroup></Project>
            """);

        Assert.Equal(["../Domain/Domain.csproj", "../Other/Other.csproj"], ReadProjectReferences(project));
    }

    private static string Block(string name) => Path.Combine(RepositoryPaths.Backend,
        "BuildingBlocks", $"Reservely.{name}", $"Reservely.{name}.csproj");

    [Fact]
    public void SharedLibrariesAndDomainsDoNotDependOnServices()
    {
        var contracts = XDocument.Load(Block("Contracts"));
        Assert.Empty(ReadProjectReferences(Block("Observability")));
        Assert.Empty(ReadProjectReferences(contracts));
        Assert.Empty(contracts.Descendants("PackageReference"));
        Assert.Equal(Block("Contracts"), Path.GetFullPath(Path.Combine(
            Path.GetDirectoryName(Block("Messaging"))!, Assert.Single(ReadProjectReferences(Block("Messaging"))))));
        foreach (var domain in Directory.EnumerateFiles(Path.Combine(RepositoryPaths.Backend, "Services"),
                     "*.Domain.csproj", SearchOption.AllDirectories))
            Assert.Empty(ReadProjectReferences(domain));
    }

    private static string[] ReadProjectReferences(string projectPath) =>
        ReadProjectReferences(XDocument.Load(projectPath));

    private static string[] ReadProjectReferences(XDocument project) =>
        project
            .Descendants("ProjectReference")
            .Select(reference => (string?)reference.Attribute("Include"))
            .Where(reference => !string.IsNullOrWhiteSpace(reference))
            .Select(reference => reference!.Replace('\\', '/'))
            .ToArray();

    private static bool IsWithin(string candidatePath, string parentPath) =>
        candidatePath.StartsWith(
            parentPath + Path.DirectorySeparatorChar,
            StringComparison.OrdinalIgnoreCase);

    private static string GetOwnerRoot(string projectPath, string servicesRoot)
    {
        var relativePath = Path.GetRelativePath(servicesRoot, projectPath);
        var ownerName = relativePath.Split(
            Path.DirectorySeparatorChar,
            Path.AltDirectorySeparatorChar)[0];
        return Path.GetFullPath(Path.Combine(servicesRoot, ownerName));
    }
}
