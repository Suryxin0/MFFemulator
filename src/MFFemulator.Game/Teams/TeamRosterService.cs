using System.Text.Json;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;

namespace MFFemulator.Game.Teams;

public sealed record TeamRosterRules(string SourceVersion, string BundleSha256, int[] DeckPrices)
{
    public static TeamRosterRules Load(string path, string sourceVersion, string hash)
    {
        var rules = JsonSerializer.Deserialize<TeamRosterRules>(File.ReadAllText(path), JsonSerializerOptions.Web);
        if (rules is null || rules.SourceVersion != sourceVersion || rules.BundleSha256 != hash ||
            rules.DeckPrices is not { Length: > 0 } || rules.DeckPrices.Any(price => price < 0))
            throw new InvalidDataException("Team deck prices do not match the active content.");
        return rules;
    }
}

public abstract record TeamRosterAction;
public sealed record UnlockTeamDeck : TeamRosterAction;
public sealed record SetTeamStriker(int Target, int Striker, bool Equip) : TeamRosterAction;
public sealed record SetRepresentative(long Hero) : TeamRosterAction;
public sealed record TeamRosterChange(int? PurchasedDecks = null, JsonObject? Currency = null,
    JsonObject? Hero = null, long? Representative = null);

public sealed class TeamRosterService(IHeroGrowthAccountStore accounts, TeamRosterRules rules)
{
    public Task<JsonObject?> ExecuteAsync(AccountSession session, TeamRosterAction action, string? fingerprint,
        Func<TeamRosterChange, long, JsonObject> respond, CancellationToken cancellationToken) =>
        accounts.ExecuteGrowthAsync<JsonObject>(session, async (account, receipts, now, token) =>
        {
            var key = fingerprint is null ? null : $"team:{action.GetType().Name}:{fingerprint}";
            if (key is not null && await receipts.FindAsync(key, token) is { } saved)
                return JsonNode.Parse(saved.ValueJson)!.AsObject();
            var result = action switch
            {
                UnlockTeamDeck => Unlock(account),
                SetTeamStriker striker => Striker(account, striker),
                SetRepresentative representative => Representative(account, representative.Hero),
                _ => null,
            };
            if (result is null) return null;
            var response = respond(result, now);
            if (key is not null)
                receipts.Add(new HeroGrowthReceipt { RequestKey = key, ValueJson = response.ToJsonString() });
            return response;
        }, cancellationToken);

    private TeamRosterChange? Unlock(Account account)
    {
        var profile = AccountProgressFragments.Read(account, "accountInfo")!.AsObject();
        var purchased = (int?)profile["numDecksPurchased"] ?? 0;
        if (purchased < 0 || purchased >= rules.DeckPrices.Length ||
            !CurrencyChanges.TrySpendCrystals(account, rules.DeckPrices[purchased])) return null;
        profile["numDecksPurchased"] = ++purchased;
        AccountProgressFragments.Save(account, "accountInfo", profile);
        return new(PurchasedDecks: purchased, Currency: CurrencyChanges.Project(account));
    }

    private static TeamRosterChange? Striker(Account account, SetTeamStriker action)
    {
        var roster = account.Characters.Select(hero => (Hero: hero, Data: JsonNode.Parse(hero.DetailsJson)!.AsObject()))
            .ToDictionary(row => (int)row.Data["gid"]!);
        if (!roster.TryGetValue(action.Target, out var target) ||
            action.Equip && !roster.ContainsKey(action.Striker)) return null;
        if (!action.Equip && (int?)target.Data["strikerSlot"] is { } current && current != action.Striker && current != 0)
            return new(Hero: HeroGrowthService.Snapshot(target.Hero));
        target.Data["strikerSlot"] = action.Equip ? action.Striker : 0;
        target.Hero.DetailsJson = target.Data.ToJsonString();
        return new(Hero: HeroGrowthService.Snapshot(target.Hero));
    }

    private static TeamRosterChange? Representative(Account account, long hero)
    {
        if (!account.Characters.Any(character => character.CharacterId == hero)) return null;
        var profile = AccountProgressFragments.Read(account, "accountInfo")!.AsObject();
        profile["repHeroId"] = hero;
        AccountProgressFragments.Save(account, "accountInfo", profile);
        return new(Representative: hero);
    }
}
