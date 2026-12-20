using System.Globalization;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Inventory;

namespace MFFemulator.Server.Protocol;

internal static class FriendProfileResponses
{
    private static readonly string[] VisibleProfileFields =
    [
        "achievementLv", "achievementPoint", "cardDeck", "curDeckNo", "heroID", "numCardDecksPurchased",
        "repHeroId", "repIconId", "sExp", "sLv", "startIdx", "swordDeck",
    ];

    internal static JsonObject Project(Account account, long now)
    {
        var profile = Read(account, "accountInfo")?.AsObject() ?? new JsonObject();
        var publicProfile = new JsonObject { ["nick"] = PlayerProfile.EncodedNickname(account) };
        foreach (var field in VisibleProfileFields)
            if (profile.TryGetPropertyValue(field, out var value))
                publicProfile[field] = value?.DeepClone();

        var heroes = new JsonArray(account.Characters.OrderBy(row => row.CharacterId).Select(row =>
        {
            var hero = JsonNode.Parse(row.DetailsJson)!.AsObject();
            hero["id"] = row.CharacterId;
            hero["lv"] = row.Level;
            hero["exp"] = row.Experience;
            return (JsonNode)hero;
        }).ToArray());
        var references = EquippedSerials(publicProfile, heroes.OfType<JsonObject>());
        var desc = new JsonObject
        {
            ["accountInfo"] = publicProfile,
            ["heroList"] = heroes,
            ["inventory"] = new JsonArray(account.Items.Where(item => references.Contains(item.InstanceId))
                .OrderBy(item => item.InstanceId).Select(item => (JsonNode)InventoryChanges.ProjectItem(item)).ToArray()),
        };
        Copy("aro", "aro");
        Copy("costumeInfo", "cosList");
        Copy("cardContents", "cardContents");
        return WarFields.Reply(now, desc);

        void Copy(string saved, string field)
        {
            if (Read(account, saved) is { } value) desc[field] = value;
        }
    }

    private static HashSet<long> EquippedSerials(JsonObject profile, IEnumerable<JsonObject> heroes)
    {
        var references = new HashSet<long>();
        foreach (var name in new[] { "cardDeck", "swordDeck" })
        {
            if (profile[name] is not JsonObject layouts) continue;
            foreach (var slots in layouts.Select(row => row.Value).OfType<JsonArray>())
                foreach (var slot in slots)
                    if (slot is JsonValue value && value.TryGetValue<long>(out var serial) && serial > 0)
                        references.Add(serial);
        }

        foreach (var hero in heroes)
        {
            if (hero["isoDeckList"] is not JsonArray deckList) continue;
            foreach (var deck in deckList.OfType<JsonObject>())
            {
                if ((string?)deck["slots"] is not { } slots) continue;
                foreach (var value in slots.Split(','))
                    if (long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var serial) && serial > 0)
                        references.Add(serial);
            }
        }

        return references;
    }

    private static JsonNode? Read(Account account, string name) =>
        account.Progress.SingleOrDefault(row => row.Name == name) is { } fragment ? JsonNode.Parse(fragment.ValueJson) : null;
}
