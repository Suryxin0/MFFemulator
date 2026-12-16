using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;

namespace MFFemulator.Game.Teams;

public sealed record TeamContent(JsonObject Response)
{
    public static TeamContent Load(string path) => new(
        JsonNode.Parse(File.ReadAllText(path))!["response"]!.AsObject());
}

// Migrated from openmff/server/app/team_transaction.py:prepare_change_deck.
// Persist the same accountInfo fields and project the real captured response
// shape. Legacy policy checks and their synthetic game errors are not imported.
public sealed class TeamService(IGameAccountStore accounts, TeamContent content)
{
    public Task<JsonObject?> ChangeDeckAsync(AccountSession session,
        IReadOnlyDictionary<string, string> parameters, CancellationToken cancellationToken = default) =>
        accounts.ExecuteAsync<JsonObject>(session, (account, now) =>
        {
            if (!parameters.TryGetValue("heroID", out var heroesText)
                || !parameters.TryGetValue("startIdx", out var indexesText)
                || !parameters.TryGetValue("curDeck", out var deckText)) return null;
            // These are complete hero IDs, unlike StartStory's Base64 group IDs.
            var heroes = heroesText.Split(',').Select(x => long.Parse(x, CultureInfo.InvariantCulture)).ToArray();
            var indexes = indexesText.Split(',').Select(x => int.Parse(x, CultureInfo.InvariantCulture)).ToArray();
            var deck = int.Parse(deckText, CultureInfo.InvariantCulture);
            var receiptFragment = account.Progress.SingleOrDefault(x => x.Name == "teamReceipts");
            var receipts = receiptFragment is null ? new JsonObject()
                : JsonNode.Parse(receiptFragment.ValueJson)!.AsObject();
            var key = parameters.GetValueOrDefault("cKey");
            var signature = key is null ? null : Convert.ToHexString(SHA256.HashData(
                Encoding.UTF8.GetBytes($"{heroesText}:{deckText}:{indexesText}:{key}")));
            if (signature is not null && receipts[signature] is { } previous)
                return previous.DeepClone().AsObject();

            var profileFragment = account.Progress.Single(x => x.Name == "accountInfo");
            var profile = JsonNode.Parse(profileFragment.ValueJson)!.AsObject();
            profile["heroID"] = new JsonArray(heroes.Select(x => (JsonNode)JsonValue.Create(x)!).ToArray());
            profile["curDeckNo"] = deck;
            profile["startIdx"] = new JsonArray(indexes.Select(x => (JsonNode)JsonValue.Create(x)!).ToArray());
            profileFragment.ValueJson = profile.ToJsonString();

            var response = content.Response.DeepClone().AsObject();
            response["now"] = now;
            var desc = response["desc"]!.AsObject();
            desc["heroID"] = profile["heroID"]!.DeepClone();
            desc["curDeck"] = deck;
            desc["startIdx"] = profile["startIdx"]!.DeepClone();
            var ugi = JsonNode.Parse(account.Progress.Single(x => x.Name == "ugi").ValueJson)!.AsObject();
            foreach (var balance in account.Balances) ugi[balance.Resource] = balance.Amount;
            desc["ugi"] = ugi;
            if (signature is not null)
            {
                receipts[signature] = response.DeepClone();
                if (receiptFragment is null)
                    account.Progress.Add(new AccountProgress { AccountId = account.Id,
                        Name = "teamReceipts", ValueJson = receipts.ToJsonString() });
                else receiptFragment.ValueJson = receipts.ToJsonString();
            }
            return response;
        }, cancellationToken);
}
