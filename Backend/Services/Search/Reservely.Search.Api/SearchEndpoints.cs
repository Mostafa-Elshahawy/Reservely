using System.Diagnostics;
using Reservely.Search.Api.Features.SearchFlights;
using Reservely.Search.Api.Infrastructure;

namespace Reservely.Search.Api;

internal static class SearchEndpoints
{
    public static void MapSearch(this WebApplication app)
    {
        app.MapGet("/health/live", () => Results.Ok());
        app.MapGet("/health/ready", async (IFlightIndex index, CancellationToken ct) =>
        {
            await index.ResolveAsync(ct);
            return Results.Ok();
        }).AddEndpointFilter(ObserveAsync);

        var group = app.MapGroup("/api/search").AddEndpointFilter(ObserveAsync);
        group.MapGet("/cities", async (HttpRequest request, IFlightIndex index, CancellationToken ct) =>
        {
            var parsed = QueryParser.Cities(request.Query);
            if (parsed.Value == null) return Results.ValidationProblem(parsed.Errors);
            return Results.Ok(new { items = await index.SuggestAsync(parsed.Value, ct) });
        });
        group.MapGet("/flights", async (HttpRequest request, SearchReader reader, TimeProvider clock, CancellationToken ct) =>
        {
            var parsed = QueryParser.Flights(request.Query, clock.GetUtcNow());
            if (parsed.Value == null) return Results.ValidationProblem(parsed.Errors);
            var page = await reader.ReadAsync(parsed.Value, ct);
            SearchMetrics.Age.Record(Math.Max(0, (clock.GetUtcNow() - page.ProjectionAsOfUtc).TotalSeconds));
            return Results.Ok(page);
        });
    }

    private static async ValueTask<object?> ObserveAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var start = Stopwatch.GetTimestamp();
        context.HttpContext.Response.Headers.CacheControl = "no-store";
        try { return await next(context); }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException or TimeoutException)
        {
            SearchMetrics.Unavailable.Add(1);
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        }
        finally { SearchMetrics.Duration.Record(Stopwatch.GetElapsedTime(start).TotalMilliseconds); }
    }
}
