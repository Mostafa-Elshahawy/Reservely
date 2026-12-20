using System.Net;
using System.Text.Json.Nodes;

namespace Reservely.Search.IntegrationTests.Infrastructure;

internal sealed class RecordingHandler(params string[] replies) : HttpMessageHandler
{
    public List<(string Path, JsonNode? Body)> Requests { get; } = [];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        Requests.Add((request.RequestUri!.PathAndQuery, request.Content is null
            ? null : JsonNode.Parse(await request.Content.ReadAsStringAsync(ct))));
        return new(HttpStatusCode.OK) { Content = new StringContent(replies[Requests.Count - 1]) };
    }
}
