using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;

namespace MFFemulator.Game.Characters;

public static class HeroAgentGrowth
{
    public static JsonObject Snapshot(Account account, HeroGrowthContent content) =>
        account.Progress.SingleOrDefault(p => p.Name == "aro") is { } current
            ? JsonNode.Parse(current.ValueJson)!.AsObject() : content.AgentTemplate.DeepClone().AsObject();

    public static JsonObject Add(Account account, HeroGrowthContent content, long delta)
    {
        var state = Snapshot(account, content);
        if (delta == 0) return state;
        var exp = checked((long)state["agge"]! + delta);
        var level = content.AgentLevels.OrderBy(x => x.Level).FirstOrDefault(x => exp < x.MaximumExp)?.Level
            ?? content.AgentLevels.Max(x => x.Level);
        state["agsp"] = checked((long)state["agsp"]! + level - (int)state["aggl"]!);
        state["agge"] = exp;
        state["aggl"] = level;
        state["aglv"] = checked(level + (int)state["agel"]!);
        if (account.Progress.SingleOrDefault(p => p.Name == "aro") is { } current)
            current.ValueJson = state.ToJsonString();
        else
            account.Progress.Add(new AccountProgress { AccountId = account.Id, Name = "aro", ValueJson = state.ToJsonString() });
        return state;
    }
}
