using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using OpenTelemetry;
using OpenTelemetry.Exporter;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace Reservely.Observability;

public static class ServiceTelemetry
{
    public static void AddReservelyTelemetry(this IHostApplicationBuilder builder, string service)
    {
        var value = builder.Configuration["Telemetry:Endpoint"];
        if (string.IsNullOrWhiteSpace(value)) return;

        var local = builder.Environment.IsDevelopment() || builder.Environment.IsEnvironment("Testing");
        if (!Uri.TryCreate(value, UriKind.Absolute, out var origin) ||
            (origin.Scheme != "https" && !(local && origin.Scheme == "http")) ||
            origin.UserInfo != "" || origin.PathAndQuery != "/" || origin.Fragment != "")
            throw new InvalidOperationException("Telemetry:Endpoint requires an HTTPS origin without credentials or path.");

        var version = typeof(ServiceTelemetry).Assembly.GetName().Version!.ToString();
        var instance = Guid.NewGuid().ToString("N");
        ResourceBuilder Resource() => ResourceBuilder.CreateEmpty().AddTelemetrySdk()
            .AddService(service, serviceVersion: version, serviceInstanceId: instance)
            .AddAttributes([new("deployment.environment.name", builder.Environment.EnvironmentName)]);

        builder.Services.AddOpenTelemetry()
            .WithTracing(traces => traces
                .SetResourceBuilder(Resource())
                .AddSource("Microsoft.AspNetCore", "System.Net.Http", "Reservely.Messaging")
                .AddProcessor(new SafeSpanProcessor())
                .AddOtlpExporter(options =>
                {
                    ConfigureExporter(options, new Uri(origin, "/v1/traces"));
                    options.ExportProcessorType = ExportProcessorType.Batch;
                    options.BatchExportProcessorOptions = new()
                    {
                        MaxQueueSize = 1024, MaxExportBatchSize = 128,
                        ScheduledDelayMilliseconds = 5000, ExporterTimeoutMilliseconds = 3000
                    };
                }))
            .WithMetrics(metrics => metrics
                .SetResourceBuilder(Resource())
                .AddMeter("Microsoft.AspNetCore.Hosting", "System.Net.Http", "Reservely.Messaging",
                    "Reservely.Search", "Reservely.Search.Projection", "Reservely.Notification",
                    "Reservely.Inventory", "Reservely.Reservation")
                // Exemplars can retain attributes excluded by a metric view.
                .SetExemplarFilter(ExemplarFilterType.AlwaysOff)
                .AddView(instrument => new MetricStreamConfiguration
                {
                    CardinalityLimit = 256,
                    TagKeys = instrument.Meter.Name switch
                    {
                        "Microsoft.AspNetCore.Hosting" => ["http.request.method", "http.route", "http.response.status_code"],
                        "System.Net.Http" => ["http.request.method", "http.response.status_code"],
                        "Reservely.Notification" or "Reservely.Inventory" or "Reservely.Reservation" => ["outcome"],
                        _ => []
                    }
                })
                .AddOtlpExporter((options, reader) =>
                {
                    ConfigureExporter(options, new Uri(origin, "/v1/metrics"));
                    reader.PeriodicExportingMetricReaderOptions.ExportIntervalMilliseconds = 15000;
                    reader.PeriodicExportingMetricReaderOptions.ExportTimeoutMilliseconds = 3000;
                }));
    }

    private static void ConfigureExporter(OtlpExporterOptions options, Uri endpoint)
    {
        options.Protocol = OtlpExportProtocol.HttpProtobuf;
        options.Endpoint = endpoint;
        options.TimeoutMilliseconds = 2000;
        options.HttpClientFactory = () => new HttpClient(new HttpClientHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false
        }) { Timeout = TimeSpan.FromSeconds(2) };
    }
}
