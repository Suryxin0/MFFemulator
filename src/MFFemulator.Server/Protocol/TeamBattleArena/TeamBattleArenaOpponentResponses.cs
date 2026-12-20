using System.Text;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Alliance;
using MFFemulator.Game.Characters;
using MFFemulator.Game.TeamBattleArena;
using MFFemulator.Game.Warzone;
using MFFemulator.Server.Protocol.Timeline;
using MFFemulator.Server.Protocol.Warzone;

namespace MFFemulator.Server.Protocol.TeamBattleArena;

internal static class TeamBattleArenaOpponentResponses
{
    internal static JsonObject Identity(TeamBattleArenaIdentity player)
    {
        var desc = new JsonObject
        {
            ["uID"] = player.Id, ["nick"] = PlayerProfile.EncodeNickname(player.Name),
            ["score"] = player.Score,
        };
        if (player.IconId is int icon) desc["repIconId"] = icon;
        if (player.HeroId is long hero) desc["repHeroId"] = hero;
        if (player.AllianceName is { } alliance) desc["allianceName"] = PlayerProfile.EncodeNickname(alliance);
        return desc;
    }

    internal static JsonObject Rank(TeamBattleArenaRank entry)
    {
        var row = Identity(TeamBattleArenaBattles.Identity(entry.Peer.Account, entry.Peer.AllianceName, entry.Player.Score));
        row["leagueID"] = entry.Player.League;
        row["rank"] = entry.Rank;
        return row;
    }

    internal static JsonObject Roster(TeamBattleArenaPeer peer, TeamBattleArenaLineup lineup, TeamBattleArenaPlayer player,
        int cardGroup, AllianceContent allianceContent)
    {
        var account = peer.Account;
        var row = Identity(TeamBattleArenaBattles.Identity(account, peer.AllianceName, player.Score));
        row["league"] = player.League;
        row["deckSettingInfo"] = EncodeDeck(lineup);
        if (lineup.HiddenTeam is int hidden) row["hiddenDeckIdx"] = hidden;
        if (peer.AllianceExperience is long experience) row["allianceLevel"] = allianceContent.Level(experience);

        var rosterGroups = lineup.Teams.SelectMany(team => team).Where(group => group > 0).ToHashSet();
        var owned = account.Characters.Select(hero => (Character: hero, Details: JsonNode.Parse(hero.DetailsJson)!.AsObject())).ToArray();
        var heroes = owned.Where(hero => rosterGroups.Contains((int?)hero.Details["gid"] ?? 0)).ToArray();
        var strikerGroups = heroes.Select(hero => (int?)hero.Details["strikerSlot"] ?? 0).Where(group => group > 0).ToHashSet();
        var strikers = owned.Where(hero => strikerGroups.Contains((int?)hero.Details["gid"] ?? 0)).ToArray();
        row["heroInfo"] = new JsonArray(new JsonObject { ["heroList"] = HeroRows(heroes) });
        row["shList"] = HeroRows(strikers);
        rosterGroups.UnionWith(strikerGroups);
        if (Read(account, "costumeInfo") is JsonArray costumes)
            row["cosList"] = new JsonArray(costumes.OfType<JsonObject>()
                .Where(costume => rosterGroups.Contains((int?)costume["gid"] ?? 0)).Select(costume => costume.DeepClone()).ToArray());

        foreach (var field in new[] { "aro", "squadCollection" })
            if (Read(account, field) is { } saved) row[field] = saved;
        if (Read(account, ComicCardService.CollectionField)?["CBList"] is { } cardCollection) row["CBList"] = cardCollection.DeepClone();
        if (Read(account, "stageCollection")?["claimed"] is { } collected) row["cRList"] = collected.DeepClone();
        if (Read(account, EmblemService.StateField)?["emblemList"] is { } emblems) row["emblemList"] = emblems.DeepClone();
        if (WarzoneService.SavedPlayer(account) is { } warzone) row["wzBadge"] = WarzoneRosterResponses.Badge(warzone);

        TimelineRosterResponses.WriteBattleEquipment(row, account, cardGroup, heroes.Concat(strikers).Select(hero => hero.Character));
        WriteTeamBuffs(row, account, lineup.Presets);
        return row;
    }

    internal static string EncodeDeck(TeamBattleArenaLineup lineup) => Convert.ToBase64String(Encoding.ASCII.GetBytes(
        string.Join('-', lineup.Teams.Select(team => string.Join(',', team)))));

    private static JsonArray HeroRows(IEnumerable<(AccountCharacter Character, JsonObject Details)> heroes) => new(heroes.Select(hero =>
    {
        var details = hero.Details.DeepClone().AsObject();
        details["id"] = hero.Character.CharacterId;
        details["lv"] = hero.Character.Level;
        details["exp"] = hero.Character.Experience;
        return (JsonNode)details;
    }).ToArray());

    private static void WriteTeamBuffs(JsonObject result, Account account, int[] configuredPresets)
    {
        var state = JarvisService.SavedState(account);
        if (state?["teamBuffPresetList"] is not JsonArray presets || state["teamBuffItemList"] is not JsonArray chips) return;
        var itemsById = chips.OfType<JsonObject>().Where(row => (int?)row["id"] > 0).ToDictionary(row => (int)row["id"]!);
        var used = new HashSet<int>();
        var decks = new JsonArray();
        for (var index = 0; index < configuredPresets.Length; index++)
        {
            var preset = presets.OfType<JsonObject>().FirstOrDefault(row => (int?)row["presetNo"] == configuredPresets[index]);
            if (preset?["slots"] is not JsonArray slots) continue;
            var ids = slots.Select(slot => (int?)slot ?? 0).Where(itemsById.ContainsKey).ToArray();
            used.UnionWith(ids);
            decks.Add(new JsonObject
            {
                ["deckNo"] = index + 1, ["teamBuffList"] = new JsonArray(ids.Select(id => (JsonNode?)JsonValue.Create(id)).ToArray()),
            });
        }
        result["teamBuffInfo"] = decks;
        result["teamBuffItem"] = new JsonArray(used.Order().Select(id => (JsonNode)new JsonObject
        {
            ["id"] = id, ["upgradeLevel"] = itemsById[id]["upgradeLevel"]?.DeepClone(),
            ["optionData"] = itemsById[id]["optionData"]?.DeepClone(),
        }).ToArray());
    }

    private static JsonNode? Read(Account account, string field) =>
        account.Progress.SingleOrDefault(row => row.Name == field) is { } value ? JsonNode.Parse(value.ValueJson) : null;
}
