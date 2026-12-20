using System.Text.Json.Nodes;
using MFFemulator.Game.Characters;
using MFFemulator.Game.Inventory;
using MFFemulator.Game.Story;

namespace MFFemulator.Game.Accounts;

public sealed class SpecialIconService(IAccountReceiptStore transactions, IReadOnlySet<int> supported)
{
    public const int ItemType = 324;

    public Task<JsonObject?> UseAsync(AccountSession session, long serial, string? fingerprint,
        Func<InventoryAmount, int, long, JsonObject> respond, CancellationToken token) =>
        ExecuteAsync(session, "use-icon", fingerprint, (account, now) =>
        {
            var item = account.Items.SingleOrDefault(row => row.ItemType == ItemType && row.InstanceId == serial);
            if (item is not { Quantity: > 0 } || !supported.Contains(item.ItemId)) return null;
            var consumed = InventoryChanges.Consume(account, item, 1);
            var icons = EpicQuestService.SpecialIcons(account);
            if (!icons.Any(value => (int?)value == item.ItemId))
            {
                icons.Add(item.ItemId);
                AccountProgressFragments.Save(account, "repIconList", icons);
            }
            return respond(consumed, item.ItemId, now);
        }, token);

    public Task<JsonObject?> SelectAsync(AccountSession session, int icon, string? fingerprint,
        Func<int, long, JsonObject> respond, CancellationToken token) =>
        ExecuteAsync(session, "select-icon", fingerprint, (account, now) =>
        {
            if (icon != 0 && !EpicQuestService.SpecialIcons(account).Any(value => (int?)value == icon)) return null;
            var profile = AccountProgressFragments.Read(account, "accountInfo")!.AsObject();
            profile["repIconId"] = icon;
            AccountProgressFragments.Save(account, "accountInfo", profile);
            return respond(icon, now);
        }, token);

    private Task<JsonObject?> ExecuteAsync(AccountSession session, string operation, string? fingerprint,
        Func<Account, long, JsonObject?> execute, CancellationToken token) =>
        transactions.ExecuteGrowthAsync<JsonObject>(session, async (account, receipts, now, cancellationToken) =>
        {
            // The original two operations were registered under the cinematic receipt prefix.
            var key = fingerprint is null ? null : $"cinematic:{operation}:{fingerprint}";
            if (key is not null && await receipts.FindAsync(key, cancellationToken) is { } previous)
                return JsonNode.Parse(previous.ValueJson)!.AsObject();
            var response = execute(account, now);
            if (response is not null && key is not null)
                receipts.Add(new HeroGrowthReceipt { RequestKey = key, ValueJson = response.ToJsonString() });
            return response;
        }, token);
}
