using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Reservely.Search.Api.Infrastructure;

public sealed record ElasticsearchResponse(HttpStatusCode Status, JsonElement Body)
{
    public JsonElement RequireSuccess() => (int)Status is >= 200 and < 300
        ? Body : throw new HttpRequestException("Elasticsearch request failed.", null, Status);
}

public sealed class ElasticsearchClient(HttpClient http)
{
    public const string Alias = "reservely-flights";
    public const string ControlId = "_projection";
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        NumberHandling = JsonNumberHandling.Strict
    };

    public async Task<ElasticsearchResponse> SendAsync(HttpMethod method, string path,
        object? body, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(path) || path.StartsWith('/') || path.Contains('\\') ||
            path.Contains("..") || Uri.TryCreate(path, UriKind.Absolute, out _))
            throw new ArgumentException("Expected an internal relative path.", nameof(path));

        using var request = new HttpRequestMessage(method, path)
        {
            Content = body switch
            {
                null => null,
                HttpContent content => content,
                _ => JsonContent.Create(body, body.GetType(), options: Json)
            }
        };
        using var response = await http.SendAsync(request, ct);
        if (response.Content.Headers.ContentLength == 0) return new(response.StatusCode, default);
        try
        {
            var json = await response.Content.ReadFromJsonAsync<JsonElement>(Json, ct);
            return new(response.StatusCode, json);
        }
        catch (JsonException) when (!response.IsSuccessStatusCode)
        {
            return new(response.StatusCode, default);
        }
    }
}
