using System.Text.Json;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Inventory;

namespace MFFemulator.Tests;

public sealed class MutationContractTests
{
    private static Account State() => new() { Id = 3, Label = "contract", TemplateId = "test",
        Balances = [new() { AccountId = 3, Resource = "gcoin", Amount = 10 }],
        Items = [new() { AccountId = 3, InstanceId = 1, ItemId = 7, ItemType = 100, Quantity = 10, DetailsJson = "{}" }] };

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    public void InvalidStackMetadataFailsBeforeAnyMutation(int maximum)
    {
        var account = State(); var before = JsonSerializer.Serialize(account);
        Assert.Throws<ArgumentOutOfRangeException>(() => InventoryChanges.Add(account, 8, 100, maximum, 4));
        Assert.Equal(before, JsonSerializer.Serialize(account));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(11)]
    public void InvalidConsumptionDoesNotMoveWatermarkOrQuantity(long quantity)
    {
        var account = State(); var before = JsonSerializer.Serialize(account);
        Assert.ThrowsAny<Exception>(() => InventoryChanges.Consume(account, account.Items[0], quantity));
        Assert.Equal(before, JsonSerializer.Serialize(account));
    }

    [Fact]
    public void ForeignAndDetachedItemsAndNegativeGrantAreRejectedBeforeMutation()
    {
        var account = State(); var foreign = State().Items[0]; var before = JsonSerializer.Serialize(account);
        Assert.Throws<InvalidOperationException>(() => InventoryChanges.Consume(account, foreign, 1));
        account.Items[0].AccountId = 99;
        Assert.Throws<InvalidOperationException>(() => InventoryChanges.Consume(account, account.Items[0], 1));
        account.Items[0].AccountId = 3;
        Assert.Throws<ArgumentOutOfRangeException>(() => InventoryChanges.Add(account, 8, 100, 999, -1));
        Assert.Empty(InventoryChanges.Add(account, 8, 100, 999, 0));
        Assert.Equal(before, JsonSerializer.Serialize(account));
    }

    [Fact]
    public void CheckedCurrencyChangesPreserveValueOnOverflowAndDoNotInventAffordabilityPolicy()
    {
        var account = State();
        Assert.Equal(0, CurrencyChanges.Spend(account, "gcoin", 10));
        // This pins existing behavior, not a desired new economy rule. Whether
        // underfunded requests should fail is a separate client-evidence decision.
        Assert.Equal(-1, CurrencyChanges.Spend(account, "gcoin", 1));
        CurrencyChanges.Add(account, "gcoin", long.MaxValue);
        var before = account.Balances[0].Amount;
        Assert.Throws<OverflowException>(() => CurrencyChanges.Add(account, "gcoin", 2));
        Assert.Equal(before, account.Balances[0].Amount);
        Assert.Throws<ArgumentOutOfRangeException>(() => CurrencyChanges.Spend(account, "gcoin", -1));
        Assert.Equal(before, account.Balances[0].Amount);
    }
}
