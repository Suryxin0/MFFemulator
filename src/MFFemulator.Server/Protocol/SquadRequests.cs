using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Inventory;

namespace MFFemulator.Server.Protocol;

internal static class SquadRequests
{
    public static SquadAction? Parse(string operation, IReadOnlyDictionary<string, string> fields)
    {
        bool Number(string field, out int value) =>
            int.TryParse(fields.GetValueOrDefault(field), System.Globalization.CultureInfo.InvariantCulture, out value);

        if (operation == "GetSquadCollectionAchieveReward" && Number("achieveID", out var achievement))
            return new ClaimSquadAchievement(achievement);
        if (!Number("squadID", out var squad)) return null;
        if (operation == "UpgradeSquadCollection" && Number("tokenType", out var tokenType) && tokenType is 0 or 1 &&
            long.TryParse(fields.GetValueOrDefault("isn"), System.Globalization.CultureInfo.InvariantCulture, out var token))
            return new UpgradeSquadSpecial(squad, token, tokenType == 1);
        if (!Number("achieveID", out achievement) || !Number("optionID", out var skill)) return null;
        return operation switch
        {
            "ChangeSquadCollectionOption" => new ChangeSquadOption(squad, achievement, skill),
            "LevelUpSquadCollectionOption" when Number("optionSlot", out var slot) && Number("targetLevel", out var level) =>
                new LevelSquadOption(squad, achievement, skill, slot, level),
            _ => null,
        };
    }

    public static JsonObject Project(Account account, SquadResult result, long now)
    {
        var desc = new JsonObject
        {
            ["updateSquad"] = result.Squad.DeepClone(),
            ["ugi"] = CurrencyChanges.Project(account),
        };
        if (result.ConsumedToken is { } token) desc["tokenInfo"] = InventoryChanges.ProjectItem(token);
        if (result.NewLevel is { } level)
        {
            desc["newSquadLv"] = level;
            desc["newSquadSpecialOption"] = result.NewSkill;
        }
        if (result.GrantedItems is { } items)
        {
            desc["updateItemList"] = new JsonArray(items.Select(x => (JsonNode?)InventoryChanges.ProjectItem(x)).ToArray());
            desc["attachedItemList"] = result.RewardQuantity == 0 ? new JsonArray() : new JsonArray(new JsonObject
            {
                ["type"] = 100, ["value"] = result.RewardItem, ["qty"] = result.RewardQuantity,
                ["orderID"] = 0, ["id"] = 0, ["hl"] = 0,
            });
        }
        return new() { ["err"] = 0, ["now"] = now, ["desc"] = desc };
    }
}
