using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;
using MFFemulator.Game.Inventory;
using MFFemulator.Infrastructure.Accounts;

namespace MFFemulator.DevTools;

internal static class MailboxAgentFixture
{
    internal static async Task<DevelopmentScenario> CreateAsync(AccountAdministration accounts, string content, ItemIndexContent index)
    {
        string PathFor(string name) => Path.Combine(content, name);
        var emblem = EmblemContent.Load(PathFor("emblem-content.json.gz"), index);
        var artifact = ArtifactContent.Load(PathFor("artifact-content.json"), index);
        var cards = ComicCardContent.Load(PathFor("comic-card-content.json.gz"), index);
        var shield = new ShieldProgression(ShieldLevelContent.Load(PathFor("shield-level-content.json"), index.ClientVersion,
            index.Source.BundleSha256));
        var rewards = new RewardInventory(index, new Iso8Service(accounts, Iso8Content.Load(PathFor("iso8-content.json"))),
            new SpecialEquipmentService(accounts, SpecialEquipmentContent.Load(PathFor("special-equipment-content.json"), index), index),
            new ArtifactService(accounts, artifact, index, ArtifactPrimaryWeights.Load(PathFor("artifact-primary-weights.json"), artifact)),
            new ComicCardService(accounts, cards, index, ComicCardProbabilities.Load(PathFor("official-probability-catalog.json.gz"), cards)),
            shield);
        var mailbox = new MailboxService(accounts, emblem, MailboxContent.Load(PathFor("mailbox-content.json.gz"), index), rewards,
            new EmblemService(accounts, emblem, index, rewards));
        var agent = AgentContent.Load(PathFor("agent-content.json.gz"), index);
        const string name = "mailbox-agent";
        var id = await accounts.CreateAsync("[DEV ONLY] " + name);
        await accounts.SelectAsync(id);
        var session = await accounts.OpenSelectedSessionAsync();
        await accounts.ExecuteAsync(session, (account, now) =>
        {
            var expires = now + 30 * 86_400;
            mailbox.QueueNormal(account, 10, now, expires, new MailReward(2, 0, 50));
            mailbox.QueueNormal(account, 10, now, expires, new MailReward(3, 0, 100_000));
            mailbox.QueueNormal(account, 10, now, expires, new MailReward(4, 0, 25));
            mailbox.QueueNormal(account, 150, now, expires, new MailReward(6, 0, 500));
            mailbox.QueueNormal(account, 70, now, expires, new MailReward(100, agent.TokenItemId, 5_000));
            mailbox.QueueItemSelector(account, 252, now, expires, 2160);
            mailbox.QueueRandom(account, 70, now, expires, 13577);
            foreach (var item in index.Items.Where(x => x.ItemId == agent.TokenItemId || x.ItemType == 120))
                InventoryChanges.Add(account, item.ItemId, item.ItemType, item.MaxStack,
                    item.ItemId == agent.TokenItemId ? item.MaxStack : 20);
            CurrencyChanges.Add(account, "gcoin", 5_000_000);
            account.Progress.Add(new AccountProgress { AccountId = account.Id, Name = "developmentScenario",
                ValueJson = new JsonObject { ["name"] = name, ["synthetic"] = true,
                    ["notice"] = "Artificial inbox deliveries and Agent materials for development acceptance." }.ToJsonString() });
            return new JsonObject();
        });
        var state = await accounts.LoadGameAccountAsync(session) ?? throw new InvalidOperationException("Missing fixture account.");
        var hero = state.Characters.OrderBy(x => x.CharacterId).First();
        return new(id, name, (int?)JsonNode.Parse(hero.DetailsJson)?["tier"] ?? 1, hero.Level, 0, 0, hero.CharacterId);
    }
}
