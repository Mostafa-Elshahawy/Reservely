using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Reservely.Gateway.IntegrationTests.Infrastructure;

public sealed class StubUpstream : IAsyncDisposable
{
    private readonly WebApplication _application;
    private int _isReady = 1;
    private int _requestCount;

    private StubUpstream(WebApplication application, Uri baseAddress)
    {
        _application = application;
        BaseAddress = baseAddress;
    }

    public Uri BaseAddress { get; }

    public int RequestCount => Volatile.Read(ref _requestCount);

    public bool IsReady
    {
        get => Volatile.Read(ref _isReady) == 1;
        set => Volatile.Write(ref _isReady, value ? 1 : 0);
    }

    public string? CreatedLocationPath { get; set; }

    public bool AddWildcardCorsHeader { get; set; }

    public static async Task<StubUpstream> StartAsync(CancellationToken cancellationToken)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = Environments.Development
        });
        builder.WebHost.UseUrls("http://127.0.0.1:0");

        var application = builder.Build();
        StubUpstream? upstream = null;

        application.MapGet("/health/ready", context =>
        {
            Interlocked.Increment(ref upstream!._requestCount);
            context.Response.StatusCode = upstream.IsReady
                ? StatusCodes.Status200OK
                : StatusCodes.Status503ServiceUnavailable;
            return Task.CompletedTask;
        });

        application.Map("/{**path}", async context =>
        {
            Interlocked.Increment(ref upstream!._requestCount);
            if (upstream.AddWildcardCorsHeader)
            {
                context.Response.Headers.AccessControlAllowOrigin = "*";
                context.Response.Headers.AccessControlAllowCredentials = "true";
                context.Response.Headers.AccessControlExposeHeaders = "X-Upstream";
            }

            if (upstream.CreatedLocationPath is not null &&
                HttpMethods.IsPost(context.Request.Method))
            {
                context.Response.StatusCode = StatusCodes.Status201Created;
                context.Response.Headers.Location = new Uri(
                    upstream.BaseAddress,
                    upstream.CreatedLocationPath).ToString();
                return;
            }

            await context.Response.WriteAsJsonAsync(new UpstreamRequest(
                context.Request.Method,
                context.Request.Path.Value ?? string.Empty,
                context.Request.QueryString.Value ?? string.Empty,
                context.Request.Headers["X-Correlation-ID"].ToString()),
                cancellationToken: context.RequestAborted);
        });

        await application.StartAsync(cancellationToken);

        var addresses = application.Services
            .GetRequiredService<IServer>()
            .Features
            .Get<IServerAddressesFeature>()
            ?.Addresses;
        var address = addresses?.Single()
            ?? throw new InvalidOperationException("The upstream server did not publish an address.");

        upstream = new StubUpstream(application, new Uri(address));
        return upstream;
    }

    public async ValueTask DisposeAsync()
    {
        await _application.StopAsync();
        await _application.DisposeAsync();
    }
}

public sealed record UpstreamRequest(
    string Method,
    string Path,
    string QueryString,
    string CorrelationId);
