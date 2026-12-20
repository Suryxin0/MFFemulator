using System.Text.Json;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Story;

namespace MFFemulator.Game.Warzone;

public sealed partial class WarzoneBattleService
{
    public Task CloseSeasonsAsync(AccountSession session, long now, CancellationToken cancellationToken)
    {
        if (!content.Seasons.Any(season => IsDue(season, now))) return Task.CompletedTask;
        return accounts.ExecuteWarzoneAsync<JsonObject>(session, async (account, _, _, store, at, token) =>
            await CloseDueSeasonsAsync(account, store, at, token) ? new JsonObject() : null, cancellationToken);
    }

    private async Task<bool> CloseDueSeasonsAsync(Account caller, IWarzonePeerStore store, long now, CancellationToken token)
    {
        var due = content.Seasons.Where(season => IsDue(season, now)).ToArray();
        if (due.Length == 0) return false;
        var changed = false;
        var participants = await store.WithWarzoneStateAsync(token);
        foreach (var season in due)
        {
            var standings = Standings(participants, season.Id);
            var positions = standings.ToDictionary(row => row.Account.Id);
            foreach (var participant in participants)
            {
                var snapshot = FindSeason(State(participant), season.Id);
                if ((bool?)snapshot?["participated"] != true || snapshot!["closed"] is not null) continue;
                var account = participant.Id == caller.Id ? caller : (await store.FindAsync(participant.Id, token))?.Account;
                if (account is null || participant.Generation != account.Generation) continue;
                var state = State(account);
                var stats = FindSeason(state, season.Id);
                if (stats is null || stats["closed"] is not null) continue;
                var ranked = positions.GetValueOrDefault(account.Id) ?? new WarzoneStanding(account, (int)stats["score"]!, 0,
                    (int?)stats["wins"] ?? 0, (int?)stats["losses"] ?? 0);
                Seal(account, state, stats, season, ranked, standings.Length, now);
                changed = true;
            }
        }
        return changed;
    }

    private void Seal(Account account, JsonObject state, JsonObject stats, WarzoneSeason season, WarzoneStanding place, int count, long now)
    {
        var league = content.LeagueAt(place.Score);
        var rewards = place.Rank > 0 ? SeasonRows(season.Id, 1, place.Rank) : [];
        if (place.Rank > 0 && rewards.Length == 0) rewards = SeasonRows(season.Id, 3, league);
        var pending = new List<WarReward>();
        var issued = new List<WarReward>();
        foreach (var row in rewards.Where(row => row.Items.Quantity > 0))
        {
            var prize = row.Items;
            var mail = new MailReward(prize.Type, prize.Value, prize.Quantity);
            if (prize.Type == 300 ? prize.Quantity == 1 && mailbox.SupportsRandomPool(prize.Value) : mailbox.SupportsShopReward(mail))
            {
                mailbox.QueueGift(account, now, mail);
                issued.Add(prize);
            }
            else
                pending.Add(prize);
        }
        stats["closed"] = new JsonObject
        {
            ["rank"] = place.Rank, ["score"] = place.Score, ["league"] = league, ["population"] = count,
            ["wins"] = place.Wins, ["losses"] = place.Losses, ["issued"] = JsonSerializer.SerializeToNode(issued),
            ["pending"] = JsonSerializer.SerializeToNode(pending),
        };
        var player = WarzoneService.ReadPlayer(account);
        if (place.Rank > 0 && ((int?)state["lastClosedSeason"] ?? 0) < season.Id)
        {
            state["lastClosedSeason"] = season.Id;
            player["prevRank"] = place.Rank;
            player["prevScore"] = place.Score;
            player["prevLeague"] = league;
            AccountProgressFragments.Save(account, WarzoneService.PlayerField, player);
        }
        Save(account, state);
    }

    private WarzoneFightReward[] SeasonRows(int season, int type, int value)
    {
        var candidates = content.Rewards.Where(row => row.EarnType == type && row.Minimum <= value && value <= row.Maximum);
        var exact = candidates.Where(row => row.Season == season).ToArray();
        return exact.Length > 0 ? exact : candidates.Where(row => row.Season == 0).ToArray();
    }

    // Use a close only for seasons with an observed rank calculation duration.
    private static bool IsDue(WarzoneSeason season, long now) =>
        season.RankCalculationSeconds is { } delay && now > season.EndsAt + delay;
}
