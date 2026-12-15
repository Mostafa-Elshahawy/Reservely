using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Reservely.Contracts;

namespace Reservely.Messaging.RabbitMq;

public static class TopologyManifest
{
    internal const string Events = "reservely.events";
    internal const string Vhost = "/reservely";
    private const string Dead = "reservely.dead";
    private const string Search = "search.flights.v1";
    private const string Notifications = "notification.reservations.v1";

    public static void Validate(Stream definitions)
    {
        if (JsonNode.Parse(definitions) is not JsonObject { Count: 5 } root ||
            EventRoutes.All.Values.Distinct().Count() != 6)
            throw new InvalidDataException("Unexpected broker manifest or contract set.");

        Verify("vhosts", [new { name = Vhost }]);
        Verify("exchanges", new[] { Events, Dead }.Select(name => new
        {
            name, vhost = Vhost, type = "direct", durable = true, auto_delete = false,
            @internal = false, arguments = new { }
        }));
        string[] sources = [Search, Notifications];
        Verify("queues", sources.Concat(sources.Select(q => q + ".dead")).Select(name =>
        {
            var arguments = new JsonObject { ["x-queue-type"] = "quorum" };
            if (name.EndsWith(".dead", StringComparison.Ordinal))
                arguments["x-delivery-limit"] = -1;
            return new { name, vhost = Vhost, durable = true, auto_delete = false, arguments };
        }));
        Verify("bindings", EventRoutes.All.Values.Select(route =>
                Binding(Events, route, route.StartsWith("inventory.", StringComparison.Ordinal) ? Search : Notifications))
            .Concat(sources.Select(queue => Binding(Dead, queue, queue + ".dead"))));
        Verify("policies", [Policy(Search), Policy(Notifications), Policy(null)]);

        void Verify(string section, IEnumerable<object> required)
        {
            var expected = required.Select(value => JsonSerializer.SerializeToNode(value)).ToArray();
            if (root[section] is not JsonArray items || items.Count != expected.Length ||
                expected.Any(value => items.Count(item => JsonNode.DeepEquals(item, value)) != 1))
                throw new InvalidDataException($"Unexpected broker {section}.");
        }
    }

    private static object Binding(string source, string routing_key, string destination) =>
        new { source, vhost = Vhost, routing_key, destination, destination_type = "queue", arguments = new { } };

    private static JsonObject Policy(string? source)
    {
        var limits = new JsonObject
        {
            ["max-length"] = 100_000, ["max-length-bytes"] = 512 * 1024 * 1024, ["overflow"] = "reject-publish"
        };
        if (source != null)
        {
            limits["delivery-limit"] = 10;
            limits["dead-letter-strategy"] = "at-least-once";
            limits["dead-letter-exchange"] = Dead;
            limits["dead-letter-routing-key"] = source;
        }
        return new JsonObject
        {
            ["name"] = source ?? "dead-capacity", ["vhost"] = Vhost,
            ["apply-to"] = "quorum_queues", ["priority"] = 10, ["definition"] = limits,
            ["pattern"] = source != null ? $"^{Regex.Escape(source)}$" :
                $@"^({Regex.Escape(Search)}|{Regex.Escape(Notifications)})\.dead$"
        };
    }
}
