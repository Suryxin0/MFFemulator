using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Alliance;
using MFFemulator.Game.Characters;
using MFFemulator.Game.Warzone;
using MFFemulator.Server.Protocol.Timeline;

namespace MFFemulator.Server.Protocol.Warzone;

internal static class WarzoneRosterResponses
{
    internal static JsonObject Badge(JsonObject player)
    {
        var badge = new JsonObject();
        foreach (var field in new[] { "bTime", "prevLeague", "prevRank", "prevScore" })
            Copy(badge, field, player, field);
        return badge;
    }

    internal static JsonObject Summary(WarzonePeer peer)
    {
        var result = Identity(peer.Account);
        if (peer.Alliance is { } alliance) result["alliance"] = PlayerProfile.EncodeNickname(alliance);
        if (peer.AllianceGrade is { } grade) result["memberGrade"] = grade;
        if (WarzoneService.SavedPlayer(peer.Account) is { } progress)
        {
            Copy(result, "score", progress, "score");
            result["wzBadge"] = Badge(progress);
        }
        return result;
    }

    internal static JsonObject Opponent(WarzonePeer peer)
    {
        var result = Identity(peer.Account);
        var progress = WarzoneService.SavedPlayer(peer.Account)!;
        if (peer.Alliance is { } alliance) result["allianceName"] = PlayerProfile.EncodeNickname(alliance);
        foreach (var (field, source) in new (string, string)[]
                 {
                     ("bestScore", "bbScore"), ("bestWinStreak", "bwsCount"), ("totalTrophy", "tTrophy"),
                     ("totalWin", "twCount"), ("totalLose", "tlCount"), ("win", "wCount"),
                     ("lose", "lCount"), ("winStreak", "wsCount"), ("score", "score"), ("rank", "rank"),
                 }) Copy(result, field, progress, source);
        result["wzBadge"] = Badge(progress);
        result["heroList"] = HeroRows(Roster(peer.Account, progress));
        return result;
    }

    internal static JsonObject BattleRoster(WarzonePeer peer, int cardGroup, AllianceContent allianceContent)
        => BattleRoster(peer, cardGroup, allianceContent, null);

    internal static JsonObject BattleRoster(WarzonePeer peer, int cardGroup, AllianceContent allianceContent, WarzoneDeck? deck)
    {
        var account = peer.Account;
        var progress = WarzoneService.SavedPlayer(account)!;
        if (deck is not null)
        {
            progress["defaultDeck"] = new JsonArray(deck.Slots.Select(slot => (JsonNode?)JsonValue.Create(slot.Save())).ToArray());
            progress["teamBuffPreset"] = deck.TeamBuffPreset;
        }
        var heroes = Roster(account, progress);
        var strikerGroups = heroes.Select(hero => (int?)hero.Details["strikerSlot"]).OfType<int>().Where(id => id > 0).ToHashSet();
        var strikers = RosterCharacters(account).Where(hero => strikerGroups.Contains((int?)hero.Details["gid"] ?? 0)).ToArray();
        var relevantGroups = heroes.Concat(strikers).Select(hero => (int?)hero.Details["gid"]).ToHashSet();
        var result = Identity(account);
        result["wzDeck"] = progress["defaultDeck"]!.DeepClone();
        result["hList"] = HeroRows(heroes);
        result["shList"] = HeroRows(strikers);
        result["wzBadge"] = Badge(progress);
        if (peer.Alliance is { } name) result["aName"] = PlayerProfile.EncodeNickname(name);
        if (peer.AllianceExperience is { } experience) result["aLevel"] = allianceContent.Level(experience);
        Copy(result, "bScore", progress, "score");
        if ((int?)progress["wCount"] is int wins && (int?)progress["lCount"] is int losses) result["pCount"] = (long)wins + losses;
        if (Read(account, "costumeInfo") is JsonArray costumes)
            result["cosList"] = new JsonArray(costumes.OfType<JsonObject>().Where(row => relevantGroups.Contains((int?)row["gid"]))
                .Select(row => row.DeepClone()).ToArray());
        foreach (var nameField in new[] { "aro", "squadCollection" })
            if (Read(account, nameField) is { } saved) result[nameField] = saved;
        Copy(result, "CBList", Read(account, ComicCardService.CollectionField), "CBList");
        Copy(result, "cRList", Read(account, "stageCollection"), "claimed");
        Copy(result, "emblemList", Read(account, EmblemService.StateField), "emblemList");
        TimelineRosterResponses.WriteBattleEquipment(result, account, cardGroup, heroes.Concat(strikers).Select(hero => hero.Character));
        WriteChips(result, account, (int?)progress["teamBuffPreset"]);
        return result;
    }

    private static void WriteChips(JsonObject result, Account account, int? number)
    {
        var state = JarvisService.SavedState(account);
        if (number is null || state?["teamBuffPresetList"] is not JsonArray presets ||
            presets.OfType<JsonObject>().SingleOrDefault(row => (int?)row["presetNo"] == number)?["slots"] is not JsonArray slots ||
            state["teamBuffItemList"] is not JsonArray chips) return;
        var equipped = slots.OfType<JsonValue>().Select(row => (int)row).Where(id => id > 0).ToHashSet();
        var items = chips.OfType<JsonObject>().Where(row => (int?)row["id"] is int id && equipped.Contains(id)).ToArray();
        result["teamBuffItem"] = new JsonArray(items.Select(row => (JsonNode)new JsonObject
        {
            ["id"] = row["id"]?.DeepClone(), ["upgradeLevel"] = row["upgradeLevel"]?.DeepClone(),
            ["optionData"] = row["optionData"]?.DeepClone(),
        }).ToArray());
        result["teamBuffList"] = new JsonArray(items.Select(row => row["id"]?.DeepClone()).ToArray());
    }

    internal static JsonObject Identity(Account account)
    {
        var result = new JsonObject { ["uID"] = account.Id, ["nick"] = PlayerProfile.EncodedNickname(account) };
        var profile = Read(account, "accountInfo");
        Copy(result, "repHeroId", profile, "repHeroId");
        Copy(result, "repIconId", profile, "repIconId");
        return result;
    }

    private static (AccountCharacter Character, JsonObject Details)[] Roster(Account account, JsonObject progress)
    {
        var slots = progress["defaultDeck"]!.AsArray().OfType<JsonValue>()
            .Select(value => value.TryGetValue<string>(out var text) ? WarzoneDeckSlot.Parse(text) : null)
            .OfType<WarzoneDeckSlot>().Where(row => row.HeroGroup > 0).OrderBy(row => row.DeckSlot);
        return slots.DistinctBy(row => row.HeroGroup).Join(RosterCharacters(account), row => (int?)row.HeroGroup,
            row => (int?)row.Details["gid"], (_, row) => row).ToArray();
    }

    private static IEnumerable<(AccountCharacter Character, JsonObject Details)> RosterCharacters(Account account) =>
        account.Characters.Select(character => (character, JsonNode.Parse(character.DetailsJson)!.AsObject()));

    private static JsonArray HeroRows(IEnumerable<(AccountCharacter Character, JsonObject Details)> heroes) => new(heroes.Select(hero =>
    {
        var details = hero.Details.DeepClone().AsObject();
        details["id"] = hero.Character.CharacterId;
        details["lv"] = hero.Character.Level;
        details["exp"] = hero.Character.Experience;
        return (JsonNode)details;
    }).ToArray());

    private static JsonNode? Read(Account account, string field) => account.Progress.SingleOrDefault(row => row.Name == field) is { } row ?
        JsonNode.Parse(row.ValueJson) : null;

    private static void Copy(JsonObject destination, string key, JsonNode? source, string field)
    {
        if (source?[field] is { } value) destination[key] = value.DeepClone();
    }
}
