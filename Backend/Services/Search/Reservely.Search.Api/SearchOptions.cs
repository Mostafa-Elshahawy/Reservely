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

    internal static Uri Origin(string? value, bool allowInsecure)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) ||
            !(uri.Scheme == "https" || allowInsecure && uri.Scheme == "http") ||
            uri.UserInfo.Length != 0 || uri.PathAndQuery != "/" || uri.Fragment.Length != 0)
            throw new InvalidOperationException("Configure a private HTTPS origin.");
        return uri;
    }

    internal static string Secret(string? value) =>
        string.IsNullOrWhiteSpace(value) || value.StartsWith("replace", StringComparison.OrdinalIgnoreCase)
            || value.Any(char.IsControl)
            ? throw new InvalidOperationException("Configure a non-placeholder Search credential.")
            : value;

    internal static void ValidateRedis(string? value, bool allowInsecure)
    {
        StackExchange.Redis.ConfigurationOptions options;
        try { options = StackExchange.Redis.ConfigurationOptions.Parse(value ?? ""); }
        catch (Exception ex) when (ex is ArgumentException or FormatException or OverflowException)
        {
            throw new InvalidOperationException("Invalid Search Redis settings.");
        }
        if (options.EndPoints.Count == 0 || !allowInsecure && !options.Ssl)
            throw new InvalidOperationException("Configure a private Redis endpoint with TLS.");
        Secret(options.Password);
    }
}
