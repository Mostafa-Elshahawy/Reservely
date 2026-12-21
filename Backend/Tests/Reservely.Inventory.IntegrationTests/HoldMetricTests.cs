using System.Diagnostics.Metrics;
using Xunit;

namespace Reservely.Inventory.IntegrationTests;

[CollectionDefinition("Inventory metrics", DisableParallelization = true)]
public sealed class InventoryMetricCollection;

[Collection("Inventory metrics")]
public sealed class HoldMetricTests : HoldFixture
{
    [Fact]
    public async Task CommittedHoldsIgnoreReplaysAndCountExpiryOnce()
    {
        var outcomes = new List<string>();
        using var listener = new MeterListener();
        listener.InstrumentPublished = (i, l) =>
        {
            if (i.Meter.Name == "Reservely.Inventory" && i.Name == "inventory.holds") l.EnableMeasurementEvents(i);
        };
        listener.SetMeasurementEventCallback<long>((_, value, tags, _) =>
        {
            Assert.Equal(1, value);
            var tag = Assert.Single(tags.ToArray());
            Assert.Equal("outcome", tag.Key);
            outcomes.Add(Assert.IsType<string>(tag.Value));
        });
        listener.Start();
        var request = Request;
        await Store.CreateAsync(request, Ct);
        await Store.CreateAsync(request, Ct);
        var rejected = Request;
        await Store.CreateAsync(rejected, Ct);
        await Store.CreateAsync(rejected, Ct);
        Clock.Now = Clock.Now.AddMinutes(6);
        await Store.ExpireAsync(Ct);
        await Store.ExpireAsync(Ct);
        Assert.Equal(["active", "sold_out", "expired"], outcomes);
    }
}
