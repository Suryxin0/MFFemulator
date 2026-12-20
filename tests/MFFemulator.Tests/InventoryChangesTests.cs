using MFFemulator.Game.Accounts;
using MFFemulator.Game.Inventory;

namespace MFFemulator.Tests;

public sealed class InventoryChangesTests
{
    [Fact]
    public void RetiringAndAllocatingSerialPreserveUnknownWatermarkMetadata()
    {
        var account = new Account { Id = 1, Label = "test", TemplateId = "test" };
        var state = new AccountProgress { AccountId = 1, Name = "inventorySerial",
            ValueJson = """{"last":10,"future":[null,1]}""" };
        account.Progress.Add(state);
        var item = Assert.Single(InventoryChanges.Add(account, 115, 601, 100, 1));
        InventoryChanges.Consume(account, item, 1);
        Assert.Equal(12, Assert.Single(InventoryChanges.Add(account, 115, 601, 100, 1)).InstanceId);
        Assert.Equal("""{"last":12,"future":[null,1]}""", state.ValueJson);
    }

    [Theory]
    [InlineData(100, 0L, 2500)]
    [InlineData(100, 998L, 2)]
    [InlineData(102, 999L, 1)]
    [InlineData(302, 1200L, 3000)]
    [InlineData(110, 999L, 1)]
    public void UnlimitedSentinelKeepsOneStackAcross999WithoutReplacingItsIdentity(
        int type, long initial, int quantity)
    {
        var account = new Account { Id = 9, Label = "stack", TemplateId = "test" };
        const string details = "{\"lockYN\":1,\"extra\":null}";
        if (initial > 0)
            account.Items.Add(new AccountItem { AccountId = 9, InstanceId = 88,
                ItemId = 1001, ItemType = type, Quantity = initial, DetailsJson = details });
        var changed = Assert.Single(InventoryChanges.Add(account, 1001, type, 999, quantity));
        Assert.Same(changed, Assert.Single(account.Items));
        Assert.Equal(initial + quantity, changed.Quantity);
        if (initial > 0)
        {
            Assert.Equal(88, changed.InstanceId);
            Assert.Equal(details, changed.DetailsJson);
            Assert.Empty(account.Progress); // No serial was allocated by stacking.
        }
    }

    [Fact]
    public void HistoricalSplitStacksAndOtherItemsKeepTheirSerialsAndUnknownFields()
    {
        var account = new Account { Id = 9, Label = "legacy stacks", TemplateId = "test",
            Items = new[] { (88L, 999L), (89L, 999L), (90L, 502L) }.Select(x => new AccountItem
            { AccountId = 9, InstanceId = x.Item1, ItemId = 1001, ItemType = 100,
                Quantity = x.Item2, DetailsJson = "{\"lockYN\":1,\"extra\":null}" }).ToList() };
        account.Items.Add(new AccountItem { AccountId = 9, InstanceId = 91, ItemId = 1002,
            ItemType = 100, Quantity = 10, DetailsJson = "{}" });
        var changed = Assert.Single(InventoryChanges.Add(account, 1001, 100, 999, 3000));
        Assert.Equal(88, changed.InstanceId);
        Assert.Equal(new long[] { 3999, 999, 502, 10 }, account.Items.Select(x => x.Quantity));
        Assert.Equal(new long[] { 88, 89, 90, 91 }, account.Items.Select(x => x.InstanceId));
        Assert.Equal("{\"lockYN\":1,\"extra\":null}", changed.DetailsJson);
        Assert.Empty(account.Progress);
    }

    [Fact]
    public void FiniteAndSingleInstanceMetadataRetainTheirExistingBehavior()
    {
        var account = new Account { Label = "finite", TemplateId = "test" };
        InventoryChanges.Add(account, 115, 601, 100, 250);
        Assert.Equal(new long[] { 100, 100, 50 }, account.Items.Select(x => x.Quantity));
        var instances = InventoryChanges.Add(account, 1002, 106, 1, 2);
        Assert.Equal(2, instances.Count);
        Assert.All(instances, x => Assert.Equal(1, x.Quantity));
        Assert.Equal(5, account.Items.Select(x => x.InstanceId).Distinct().Count());
    }

    [Theory]
    [InlineData(222, 601, 10000)]
    [InlineData(292, 601, 10000)]
    [InlineData(414, 601, 10000)]
    [InlineData(1001, 100, 100)]
    public void RawMaximaOutsideTheClientLimitListDoNotSplitStacks(int id, int type, int maximum)
    {
        var account = new Account { Label = "stack", TemplateId = "test" };
        var first = Assert.Single(InventoryChanges.Add(account, id, type, maximum, 50_000));
        var second = Assert.Single(InventoryChanges.Add(account, id, type, maximum, 100));
        Assert.Same(first, second);
        Assert.Equal(50_100, Assert.Single(account.Items).Quantity);
    }
}
