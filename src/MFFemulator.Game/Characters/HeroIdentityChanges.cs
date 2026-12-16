using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;

namespace MFFemulator.Game.Characters;

// Only the references evidenced in the current accountInfo contract. Do not
// rewrite historical receipts, arbitrary JSON numbers or costume identities.
public static class HeroIdentityChanges
{
    public static long? Replace(Account account, AccountCharacter previous, AccountCharacter replacement)
    {
        var fragment = account.Progress.Single(x => x.Name == "accountInfo");
        var profile = JsonNode.Parse(fragment.ValueJson)!.AsObject();
        if (profile["heroID"] is JsonArray deck)
            for (var i = 0; i < deck.Count; i++)
                if ((long?)deck[i] == previous.CharacterId) deck[i] = replacement.CharacterId;
        long? representative = null;
        if ((long?)profile["repHeroId"] == previous.CharacterId)
            profile["repHeroId"] = representative = replacement.CharacterId;
        fragment.ValueJson = profile.ToJsonString();
        account.Characters.Remove(previous);
        account.Characters.Add(replacement);
        return representative;
    }
}
