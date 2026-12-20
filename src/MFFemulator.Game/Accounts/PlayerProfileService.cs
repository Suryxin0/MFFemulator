using System.Text.Json.Nodes;
using MFFemulator.Game.Characters;
using MFFemulator.Game.Inventory;

namespace MFFemulator.Game.Accounts;

public sealed class PlayerProfileService(IAccountReceiptStore receipts, IGameAccountStore accounts)
{
    public const int NicknameTicketType = 306;
    public const string OptionsFragment = "playerOptions";

    public static bool IsNicknameTicket(int itemId) => itemId is 8001 or 8002;

    public Task<JsonObject?> RenameAsync(AccountSession session, long serial, string nickname, string? fingerprint,
        Func<InventoryAmount, long, JsonObject> respond, CancellationToken cancellationToken) =>
        receipts.ExecuteGrowthAsync<JsonObject>(session, async (account, store, now, token) =>
        {
            var receiptKey = fingerprint is null ? null : $"player-profile:rename:{fingerprint}";
            if (receiptKey is not null && await store.FindAsync(receiptKey, token) is { } saved)
                return JsonNode.Parse(saved.ValueJson)!.AsObject();
            var ticket = account.Items.SingleOrDefault(item => item.InstanceId == serial &&
                item.ItemType == NicknameTicketType && IsNicknameTicket(item.ItemId));
            if (ticket is not { Quantity: > 0 }) return null;

            var consumed = InventoryChanges.Consume(account, ticket, 1);
            PlayerProfile.Rename(account, nickname);
            var response = respond(consumed, now);
            if (receiptKey is not null)
                store.Add(new HeroGrowthReceipt { RequestKey = receiptKey, ValueJson = response.ToJsonString() });
            return response;
        }, cancellationToken);

    public Task<JsonObject?> SaveOptionsAsync(AccountSession session, bool serverPush,
        Func<long, JsonObject> respond, CancellationToken cancellationToken) =>
        accounts.ExecuteAsync<JsonObject>(session, (account, now) =>
        {
            var options = AccountProgressFragments.Read(account, OptionsFragment) as JsonObject ?? new JsonObject();
            if ((bool?)options["serverPush"] != serverPush)
            {
                options["serverPush"] = serverPush;
                AccountProgressFragments.Save(account, OptionsFragment, options);
            }
            return respond(now);
        }, cancellationToken);
}
