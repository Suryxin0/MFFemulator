using System.Text.Json.Nodes;
using MFFemulator.Game.Inventory;
using Microsoft.Extensions.DependencyInjection;

namespace MFFemulator.Tests;

public sealed partial class AccountProgressionWebTests
{
    [Theory]
    [InlineData(13670, 14, 1020005, 30)]
    [InlineData(13671, 24, 1020005, 60)]
    public async Task PublishedSupplyCanBeOpenedFromItsNativeInventorySlot(int supplyId, int candidates,
        int firstItem, int firstQuantity)
    {
        using var fixture = await Fixture.Create();
        string operation;
        JsonObject receipt;
        long initialQuantity;

        await using (var server = fixture.Start(draw: _ => 0))
        {
            using var http = server.CreateClient();
            var accounts = Admin(server);
            var session = await accounts.OpenSelectedGameSessionAsync();
            var catalogue = server.Services.GetRequiredService<ItemPackageContent>();
            var inventory = server.Services.GetRequiredService<RewardInventory>();
            var pool = catalogue.Draws[supplyId];
            Assert.Equal(candidates, pool.Length);
            Assert.Equal(1_000_000, pool.Sum(row => row.Weight));
            Assert.All(pool, row => Assert.True(inventory.CanGrantFixed(row.Type, row.Value)));
            var itemIndex = server.Services.GetRequiredService<ItemIndexContent>();
            var box = itemIndex.Items.Single(row => row.ItemId == supplyId);
            initialQuantity = (await Read(accounts, session)).Items.Where(item => item.ItemId == firstItem).Sum(item => item.Quantity);
            var serial = (await accounts.ExecuteAsync(session.Binding, (account, _) =>
                new[] { InventoryChanges.Add(account, box.ItemId, box.ItemType, box.MaxStack, 1).Single().InstanceId }))![0];
            operation = $"UseItem?itemType=300&isn={serial}&cnt=1&cKey=published-supply-{supplyId}";
            receipt = await Send(http, session, operation);
            Assert.Equal(serial, (long)receipt["desc"]!["isn"]!);
            Assert.Equal(0, (long)receipt["desc"]!["itemQty"]!);
            var attached = Assert.Single(receipt["desc"]!["attachedItemList"]!.AsArray())!;
            Assert.Equal(firstItem, (int)attached["value"]!);
            Assert.Equal(firstQuantity, (int)attached["qty"]!);
            var after = await Read(accounts, session);
            Assert.DoesNotContain(after.Items, row => row.InstanceId == serial);
            Assert.Equal(initialQuantity + firstQuantity, after.Items.Where(item => item.ItemId == firstItem).Sum(item => item.Quantity));
        }

        await using (var restarted = fixture.Start(draw: upper => upper - 1))
        {
            using var http = restarted.CreateClient();
            var accounts = Admin(restarted);
            var session = await accounts.OpenSelectedGameSessionAsync();
            Assert.True(JsonNode.DeepEquals(receipt, await Send(http, session, operation)));
            Assert.Equal(initialQuantity + firstQuantity,
                (await Read(accounts, session)).Items.Where(item => item.ItemId == firstItem).Sum(item => item.Quantity));
        }
    }

    [Fact]
    public async Task SupplyWithMissingOddsUsesOneChancePerCompleteCandidate()
    {
        const int supplyId = 1034;
        const int candidateCount = 11;
        using var fixture = await Fixture.Create();
        var limits = new List<int>();
        await using var server = fixture.Start(draw: limit => { limits.Add(limit); return 0; });
        using var http = server.CreateClient();
        var accounts = Admin(server);
        var session = await accounts.OpenSelectedGameSessionAsync();
        var catalogue = server.Services.GetRequiredService<ItemPackageContent>();
        var pool = catalogue.Draws[supplyId];
        Assert.Equal(candidateCount, pool.Length);
        Assert.All(pool, row => Assert.Equal(1, row.Weight));
        var staged = (await accounts.ExecuteAsync(session.Binding, (account, _) => new[]
        {
            InventoryChanges.Add(account, supplyId, 300, 1, 1).Single().InstanceId,
            account.Balances.Single(row => row.Resource == "gcoin").Amount,
        }))!;
        limits.Clear();
        var operation = $"UseItem?itemType=300&isn={staged[0]}&cnt=1&cKey=equal-odds-supply";
        var receipt = await Send(http, session, operation);
        Assert.Equal(candidateCount, Assert.Single(limits));
        var reward = Assert.Single(receipt["desc"]!["attachedItemList"]!.AsArray())!;
        Assert.Equal(3, (int)reward["type"]!);
        Assert.Equal(10_000, (int)reward["qty"]!);
        var account = await Read(accounts, session);
        Assert.Equal(staged[1] + 10_000, account.Balances.Single(row => row.Resource == "gcoin").Amount);
        Assert.DoesNotContain(account.Items, row => row.InstanceId == staged[0]);
        Assert.True(JsonNode.DeepEquals(receipt, await Send(http, session, operation)));
        Assert.Single(limits);
    }
}
