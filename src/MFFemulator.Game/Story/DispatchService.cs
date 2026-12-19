using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;

namespace MFFemulator.Game.Story;

public sealed record DispatchAssignment(int Slot, int HeroGroup);

public sealed class DispatchService(IHeroGrowthAccountStore accounts, WarContent content)
{
    private const string Chapters = "dispatchChapterList";
    private const string Objectives = "dispatchObjectives";

    public JsonArray Assignments(Account account) =>
        AccountProgressFragments.Read(account, Chapters)?.AsArray() ?? new JsonArray();

    public Task<JsonObject?> AssignAsync(AccountSession session, int chapter, IReadOnlyList<DispatchAssignment> assignments,
        string? fingerprint, Func<JsonObject, long, JsonObject> respond, CancellationToken cancellationToken) =>
        accounts.ExecuteGrowthAsync<JsonObject>(session, async (account, receipts, now, token) =>
        {
            var key = fingerprint is null ? null : "dispatch:assign:" + fingerprint;
            if (key is not null && await receipts.FindAsync(key, token) is { } previous)
                return JsonNode.Parse(previous.ValueJson)!.AsObject();
            if (!content.DispatchSlots.ContainsKey((chapter, 1))) return null;
            var clears = StoryClearProgress.Project(account);
            var roster = account.Characters.Select(hero => (int)JsonNode.Parse(hero.DetailsJson)!["gid"]!).ToHashSet();
            if (assignments.Any(x => !roster.Contains(x.HeroGroup) ||
                    !content.DispatchSlots.TryGetValue((chapter, x.Slot), out var slot) ||
                    slot.RequiredStage != 0 && !StoryClearProgress.HasCleared(clears, slot.RequiredStage)) ||
                assignments.Select(x => x.Slot).Distinct().Count() != assignments.Count)
                return null;

            var chapters = Assignments(account);
            var row = chapters.OfType<JsonObject>().SingleOrDefault(x => (int?)x["no"] == chapter);
            if (row is null)
            {
                row = new JsonObject { ["no"] = chapter };
                chapters.Add(row);
            }
            var heroes = new JsonArray(assignments.OrderBy(x => x.Slot).Select(x => (JsonNode)new JsonObject
                { ["slotNo"] = x.Slot, ["heroGroupId"] = x.HeroGroup }).ToArray());
            if (!JsonNode.DeepEquals(row["dispatchHeroList"], heroes))
            {
                row["dispatchHeroList"] = heroes;
                row["lastRewardTimestamp"] = assignments.Count > 0 ? now : 0;
                AccountProgressFragments.Save(account, Chapters, chapters);
            }
            var response = respond(row.DeepClone().AsObject(), now);
            if (key is not null) receipts.Add(new HeroGrowthReceipt { RequestKey = key, ValueJson = response.ToJsonString() });
            return response;
        }, cancellationToken);

    internal static AccountCharacter[] BattleTeam(Account account)
    {
        var profile = AccountProgressFragments.Read(account, "accountInfo")!;
        var deck = (int?)profile["curDeckNo"] ?? 0;
        if (deck <= 0 || profile["heroID"] is not JsonArray slots || deck > slots.Count / 3)
            return [];
        var ids = slots.Skip((deck - 1) * 3).Take(3).Select(slot => (long?)slot).ToHashSet();
        return account.Characters.Where(hero => ids.Contains(hero.CharacterId)).ToArray();
    }

    internal JsonArray RecordClear(Account account, WarBattleFinish battle, JsonObject started)
    {
        var changed = new JsonArray();
        if (!content.DispatchObjectives.Contains(battle.Stage)) return changed;
        var groups = (started["dispatchTeam"] as JsonArray)?.Select(group => (int)group!).ToHashSet() ?? [];
        var traits = (started["dispatchForms"] as JsonArray)?
            .Select(form => content.DispatchHeroes.GetValueOrDefault((long)form!)).OfType<DispatchHeroTraits>()
            .ToArray() ?? [];
        var saved = AccountProgressFragments.Read(account, Objectives)?.AsObject() ?? new JsonObject();
        foreach (var objective in content.DispatchObjectives[battle.Stage])
        {
            var target = objective.Target;
            var value = objective.Value2;
            var reached = objective.Condition switch
            {
                79 => objective.Value1 == battle.Stage && battle.ClearTime > 0 && battle.ClearTime <= value,
                80 => value == battle.Stage && groups.Contains(objective.Value1),
                198 => battle.SurvivedHeroes >= target,
                199 => battle.RemainingHealthPercent > target,
                200 => traits.Count(hero => hero.Class == value) >= target,
                201 => traits.Count(hero => hero.Gender == value) >= target,
                202 => traits.Count(hero => hero.Camp == value) >= target,
                203 => traits.Count(hero => hero.Species == value) >= target,
                204 => traits.Count(hero => hero.Abilities.Contains(value)) >= target,
                _ => false,
            };
            var id = objective.Id.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (!reached || saved.ContainsKey(id)) continue;
            var row = new JsonObject { ["achID"] = objective.Id, ["acc"] = objective.Target, ["state"] = 1 };
            saved.Add(id, row);
            changed.Add(row.DeepClone());
        }
        if (changed.Count > 0) AccountProgressFragments.Save(account, Objectives, saved);
        return changed;
    }

    public void WriteObjectives(Account account, JsonObject achievementList)
    {
        if (AccountProgressFragments.Read(account, Objectives) is not JsonObject saved) return;
        var progress = achievementList["progressList"]!.AsArray();
        var known = progress.OfType<JsonObject>().Select(x => (int?)x["achID"]).ToHashSet();
        foreach (var entry in saved.Select(x => x.Value!).Where(x => !known.Contains((int?)x["achID"])))
            progress.Add(entry.DeepClone());
    }
}
