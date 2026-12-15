using System.Text.Json;
using System.Text.Json.Nodes;
using Reservely.Messaging.RabbitMq;

namespace Reservely.Messaging.IntegrationTests;

public sealed class TopologyTests
{
    private static Stream OpenDefinitions()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "global.json")))
            root = root.Parent;
        return File.OpenRead(Path.Combine(root!.FullName, "deploy", "rabbitmq", "definitions.json"));
    }

    [Fact]
    public void AllSixContractsRouteToExactlyOneQueueWithDeadLetterRetention()
    {
        using var stream = OpenDefinitions();
        TopologyManifest.Validate(stream);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("extra")]
    [InlineData("vhost")]
    [InlineData("loop")]
    [InlineData("ttl")]
    [InlineData("drop")]
    [InlineData("auth")]
    public void RejectsTopologyDrift(string fault)
    {
        using var stream = OpenDefinitions();
        var root = JsonNode.Parse(stream)!;
        var bindings = root["bindings"]!.AsArray();
        switch (fault)
        {
            case "missing": bindings.RemoveAt(0); break;
            case "extra": bindings.Add(bindings[0]!.DeepClone()); break;
            case "vhost": root["queues"]![0]!["vhost"] = "/"; break;
            case "loop": bindings.Last()!["destination"] = "notification.reservations.v1"; break;
            case "ttl": root["queues"]![0]!["arguments"]!["x-message-ttl"] = 10; break;
            case "drop": root["policies"]![0]!["definition"]!["overflow"] = "drop-head"; break;
            case "auth": root["users"] = new JsonArray(); break;
        }

        using var altered = new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(root));
        Assert.Throws<InvalidDataException>(() => TopologyManifest.Validate(altered));
    }
}
