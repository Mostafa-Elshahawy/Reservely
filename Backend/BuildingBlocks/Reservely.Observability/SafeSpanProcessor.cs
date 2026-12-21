using System.Diagnostics;
using OpenTelemetry;

namespace Reservely.Observability;

internal sealed class SafeSpanProcessor : BaseProcessor<Activity>
{
    public override void OnEnd(Activity span)
    {
        // The OTLP exporter also serializes event attributes, links, status text and trace state.
        // Drop spans with unreviewed events or links rather than forwarding arbitrary payloads.
        if (span.Links.Any() || span.Events.Any(e => e.Name != "retry" || e.Tags.Any()))
        {
            span.ActivityTraceFlags &= ~ActivityTraceFlags.Recorded;
            return;
        }

        span.TraceStateString = null;
        span.SetStatus(span.Status);
        foreach (var (key, _) in span.TagObjects.ToArray())
        {
            if (key is not ("http.request.method" or "http.response.status_code" or "http.route" or
                "messaging.system" or "messaging.operation.type" or "reservely.publish.outcome" or
                "reservely.delivery.decision" or "reservely.notification.outcome"))
                span.SetTag(key, null);
        }

        span.DisplayName = span.Kind switch
        {
            ActivityKind.Server => span.GetTagItem("http.route") as string ?? "HTTP server",
            ActivityKind.Client when span.Source.Name == "Reservely.Messaging" => "rabbitmq settle",
            ActivityKind.Client => "HTTP client",
            ActivityKind.Producer => "rabbitmq send",
            ActivityKind.Consumer => "rabbitmq process",
            _ => "internal"
        };
    }
}
