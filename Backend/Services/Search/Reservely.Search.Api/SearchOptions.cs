namespace Reservely.Search.Api;

public enum SearchRole { Api, Projector, Rebuild }

public sealed record SearchOptions(SearchRole Role)
{
    public static SearchRole ParseRole(string? role) => role switch
    {
        null or "api" => SearchRole.Api,
        "projector" => SearchRole.Projector,
        "rebuild" => SearchRole.Rebuild,
        _ => throw new InvalidOperationException("Search:Role must be api, projector or rebuild.")
    };
}
