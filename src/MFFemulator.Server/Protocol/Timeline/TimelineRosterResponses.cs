using System.Globalization;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;
using MFFemulator.Game.Timeline;

namespace MFFemulator.Server.Protocol.Timeline;

internal static class TimelineRosterResponses
{
    private static readonly string[] HeroSummary = ["gid", "grade", "pg", "aLv", "attrLv"];
    private static readonly string[] CardFields = ["quality", "opt", "awakenColor", "awakenOptionData", "bonusOptionData"];
    private static readonly string[] EquipmentFields = ["enLv", "opt"];

    internal static JsonObject Opponent(TimelinePlayer player, TimelineRoster roster,
        TimelineState state, TimelineContent content, bool full)
    {
        var account = player.Account;
        var profile = Read(account, "accountInfo");
        var arena = TimelineState.Arena(account);
        var savedLeader = JsonNode.Parse(roster.Leader.DetailsJson);
        var desc = new JsonObject
        {
            ["uID"] = account.Id, ["nick"] = PlayerProfile.EncodedNickname(account),
            ["repIconId"] = profile?["repIconId"]?.DeepClone(), ["shieldLevel"] = profile?["sLv"]?.DeepClone(),
            ["startIdx"] = roster.StartIndex, ["leaderHeroID"] = roster.Leader.CharacterId,
            ["leaderHeroLv"] = roster.Leader.Level, ["leaderHeroPg"] = savedLeader?["pg"]?.DeepClone(),
            ["aLv"] = savedLeader?["aLv"]?.DeepClone(),
            ["arenaPoint"] = state.Points(account), ["leagueID"] = state.League(account),
        };
        foreach (var field in new[] { "maxArenaPoint", "maxLeagueID", "firstChallengeCount", "firstCount", "topCount",
            "maxWinStreak", "winStreak", "weeklyWinCount", "weeklyLoseCount", "totalWinCount", "totalLoseCount" })
            if (arena?[field] is { } value) desc[field] = value.DeepClone();
        if (Read(account, "aro") is { } agent) desc["aro"] = agent;
        if (player.Alliance is { } alliance) desc["gName"] = PlayerProfile.EncodeNickname(alliance);

        var groups = new HashSet<int>();
        var strikerGroups = new HashSet<int>();
        for (var index = 0; index < roster.Heroes.Count; index++)
        {
            if (roster.Heroes[index] is not { } character) continue;
            var details = JsonNode.Parse(character.DetailsJson)!.AsObject();
            if ((int?)details["gid"] is int group) groups.Add(group);
            if ((int?)details["strikerSlot"] is > 0 and var strikerGroup) strikerGroups.Add(strikerGroup);
            desc[$"hero{index + 1}"] = Hero(character, details, full);
        }

        var strikers = strikerGroups.Count == 0 ? [] : account.Characters
            .Select(character => (Character: character, Details: JsonNode.Parse(character.DetailsJson)!.AsObject()))
            .Where(row => (int?)row.Details["gid"] is int group && strikerGroups.Contains(group)).ToArray();
        groups.UnionWith(strikerGroups);
        if (strikers.Length != 0)
            desc["strikerHeroList"] = new JsonArray(strikers.Select(row => (JsonNode)Hero(row.Character, row.Details, full: true)).ToArray());
        if (Read(account, "costumeInfo") is JsonArray costumes)
            desc["cosList"] = new JsonArray(costumes.OfType<JsonObject>()
                .Where(row => (int?)row["gid"] is int id && groups.Contains(id))
                .Select(row => row.DeepClone()).ToArray());
        WriteBattleEquipment(desc, account, content.CardGroup, full ? roster.Heroes.Concat(strikers.Select(row => row.Character)) : null);
        if (Read(account, ComicCardService.CollectionField)?["CBList"] is { } cards)
            desc["CBList"] = cards.DeepClone();
        if (Read(account, "stageCollection")?["claimed"] is { } claimed)
            desc["cRList"] = claimed.DeepClone();
        if (Read(account, EmblemService.StateField)?["emblemList"] is { } emblems)
            desc["emblemList"] = emblems.DeepClone();
        if (Read(account, SquadService.Field) is JsonArray squads) desc["squadCollection"] = squads;
        return desc;
    }

    internal static void WriteBattleEquipment(JsonObject output, Account account, int group, IEnumerable<AccountCharacter?>? isoHeroes)
    {
        var profile = Read(account, "accountInfo");
        var cardGroup = group.ToString(CultureInfo.InvariantCulture);
        var cardDeck = (int?)Read(account, "cardContents")?[cardGroup] ?? 1;
        output["cardData"] = Items(account, DeckSlots(profile?["cardDeck"], cardDeck), CardFields, type => type == ComicCardService.ItemType);
        output["swordData"] = Items(account, DeckSlots(profile?["swordDeck"], 1), EquipmentFields,
            type => type == SwordService.ItemType, sword: true);
        if (isoHeroes is not null) output["isoData"] = Items(account, IsoSlots(isoHeroes), EquipmentFields, Iso8Service.IsIso8);
    }

    internal static JsonObject Rank(TimelineRank entry, bool social, bool challengerPage)
    {
        var player = entry.Player;
        var account = player.Account;
        var profile = Read(account, "accountInfo");
        var rank = TimelineState.PersistedRank(account);
        var roster = TimelineRoster.Read(account);
        var row = new JsonObject
        {
            ["uID"] = account.Id, ["nick"] = PlayerProfile.EncodedNickname(account),
            ["sLv"] = profile?["sLv"]?.DeepClone(),
            ["repHeroId"] = profile?["repHeroId"]?.DeepClone(), ["repIconId"] = profile?["repIconId"]?.DeepClone(),
        };
        if (!social)
        {
            row["rank"] = entry.Place;
            row["userCnt"] = entry.Count;
            row["arenaPoint"] = entry.Points;
        }
        foreach (var field in new[] { "prevRank", "prevUserCnt", "prevLeagueID" })
            if (rank?[field] is { } value) row[field] = value.DeepClone();
        var arena = TimelineState.Arena(account);
        foreach (var field in new[] { "firstChallengeCount", "firstCount", "topCount", "buffList" })
            if (arena?[field] is { } value) row[field] = value.DeepClone();
        if (player.Alliance is { } alliance)
        {
            var displayName = PlayerProfile.EncodeNickname(alliance);
            row["gName"] = displayName;
            row["alliance"] = displayName;
        }
        if (player.LastLoginAt is { } login) row["llTime"] = login;
        if (Read(account, "vip")?["vl"] is { } vip) row["vl"] = vip.DeepClone();
        if (roster is { Leader: var leader })
        {
            var hero = JsonNode.Parse(leader.DetailsJson)!;
            row["leaderHeroID"] = leader.CharacterId;
            row["hID"] = leader.CharacterId;
            row["lv"] = leader.Level;
            foreach (var field in new[] { "gid", "grade", "aLv" })
                if (hero[field] is { } value) row[field] = value.DeepClone();
            if (challengerPage)
                for (var position = 0; position < roster.Heroes.Count; position++)
                    if (roster.Heroes[position] is { } teammate)
                    {
                        row[$"hero{position + 1}"] = Hero(teammate, JsonNode.Parse(teammate.DetailsJson)!.AsObject(), full: false);
                    }
        }
        return row;
    }

    private static JsonObject Hero(AccountCharacter character, JsonObject details, bool full)
    {
        var row = full ? details : Select(details, HeroSummary);
        row["id"] = character.CharacterId;
        row["lv"] = character.Level;
        if (full) row["exp"] = character.Experience;
        return row;
    }

    private static JsonObject Select(JsonObject from, IEnumerable<string> fields)
    {
        var result = new JsonObject();
        foreach (var field in fields)
            if (from.TryGetPropertyValue(field, out var value))
                result[field] = value?.DeepClone();
        return result;
    }

    private static IEnumerable<long> DeckSlots(JsonNode? decks, int number) =>
        decks is JsonObject && decks[number.ToString(CultureInfo.InvariantCulture)] is JsonArray slots
            ? slots.Select(slot => (long?)slot ?? 0).Where(serial => serial > 0)
            : [];

    private static IEnumerable<long> IsoSlots(IEnumerable<AccountCharacter?> heroes)
    {
        foreach (var hero in heroes.OfType<AccountCharacter>())
        {
            if (JsonNode.Parse(hero.DetailsJson)?["isoDeckList"] is not JsonArray decks) continue;
            foreach (var deck in decks.OfType<JsonObject>())
            {
                if (deck["slots"] is not JsonValue slots || !slots.TryGetValue<string>(out var serials)) continue;
                foreach (var value in serials.Split(','))
                    if (long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var serial) && serial > 0)
                        yield return serial;
            }
        }
    }

    private static JsonArray Items(Account account, IEnumerable<long> equipped, string[] fields, Func<int, bool> validType, bool sword = false)
    {
        var inventory = account.Items.Where(row => validType(row.ItemType)).ToDictionary(row => row.InstanceId);
        return new JsonArray(equipped.Distinct().Select(serial => inventory.GetValueOrDefault(serial)).OfType<AccountItem>()
            .Select(item =>
            {
                var details = JsonNode.Parse(item.DetailsJson)!.AsObject();
                var row = Select(details, fields);
                row["id"] = item.ItemId;
                row["isn"] = item.InstanceId;
                if (sword && row.Remove("enLv", out var enchant)) row["enchantLv"] = enchant;
                return (JsonNode)row;
            }).ToArray());
    }

    private static JsonNode? Read(Account account, string name) =>
        account.Progress.SingleOrDefault(row => row.Name == name) is { } fragment ? JsonNode.Parse(fragment.ValueJson) : null;
}
