using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using MFFemulator.DevTools;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;
using MFFemulator.Game.Inventory;
using MFFemulator.Infrastructure.Accounts;
using MFFemulator.Infrastructure.Persistence;
using MFFemulator.Server.Protocol;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace MFFemulator.Tests;

public sealed partial class AccountProgressionWebTests
{
    private static readonly string Content = Path.Combine(AppContext.BaseDirectory, "content", "12.4.1");

    [Fact]
    public async Task MailboxListsBothSourcesAndClaimsOnlyEligibleAttachments()
    {
        using var fixture = await Fixture.Create();
        var clock = new FixedClock(DateTimeOffset.Parse("2026-12-18T14:00:00Z"));
        string batchWire;
        JsonObject batch;
        long energyMail;
        await using (var server = fixture.Start(clock))
        {
            using var http = server.CreateClient();
            var accounts = Admin(server);
            var session = await accounts.OpenSelectedGameSessionAsync();
            var mailbox = server.Services.GetRequiredService<MailboxService>();
            var ids = (await accounts.ExecuteAsync(session.Binding, (account, now) => new[]
            {
                mailbox.QueueNormal(account, 10, now, now + 60, new MailReward(2, 0, 14)),
                mailbox.QueueNormal(account, 10, now, now + 60, new MailReward(3, 0, 31)),
                mailbox.QueueNormal(account, 10, now, now + 60, new MailReward(100, 9701, 2)),
                mailbox.QueueNormal(account, 10, now, now + 60, new MailReward(100, 9701, 3)),
                mailbox.QueueNormal(account, 10, now - 60, now, new MailReward(3, 0, 999)),
            }))!;
            var selector = $"GetEmblemCollectionReward?collectionID=3&reward={Encode("78")}&cKey=mail-both";
            var queued = await Send(http, session, selector);
            Assert.Equal(5, (int)queued["desc"]!["unreadMailCount"]!);
            var login = await Send(http, session, "Login");
            Assert.Equal(5, (int)login["desc"]!["unreadMailCount"]!);
            energyMail = ids[0];

            var before = await Read(accounts, session);
            batchWire = "AcquireMailItems?category=2&includeEnergy=0&cKey=batch";
            batch = await Send(http, session, batchWire);
            var desc = batch["desc"]!;
            Assert.Equal(ids[1..4], desc["mailNoList"]!.AsArray().Select(x => (long)x!));
            Assert.Equal(2, (int)desc["unreadMailCount"]!);
            Assert.Equal(before.Balances.Single(x => x.Resource == "gcoin").Amount + 31, (long)desc["coin"]!);
            var changed = Assert.Single(desc["updateItemList"]!.AsArray())!;
            Assert.Equal(before.Items.Single(x => x.ItemId == 9701).Quantity + 5, (long)changed["qty"]!);
            var listed = (await Send(http, session, "GetMailList"))["desc"]!["mailList"]!.AsArray();
            Assert.Equal(new[] { 2, 307 }, listed.Select(x => (int)x!["aType"]!));
        }
        await using (var server = fixture.Start(clock))
        {
            using var http = server.CreateClient();
            var session = await Admin(server).OpenSelectedGameSessionAsync();
            Assert.True(JsonNode.DeepEquals(batch, await Send(http, session, batchWire)));
            var single = await Send(http, session, $"AcquireMailItem?mailNo={energyMail}&chosenType=2&cKey=energy");
            Assert.Equal(1, (int)single["desc"]!["unreadMailCount"]!);
            Assert.Equal((long)batch["desc"]!["energy"]! + 14, (long)single["desc"]!["energy"]!);
            var emptyBatch = await Send(http, session, "AcquireMailItems?category=2&includeEnergy=1&cKey=after");
            Assert.Empty(emptyBatch["desc"]!["mailNoList"]!.AsArray());
        }
    }

    [Fact]
    public async Task CurrentHeroFragmentSelectorIsClaimedThroughMailbox()
    {
        using var fixture = await Fixture.Create();
        await using var server = fixture.Start();
        using var http = server.CreateClient();
        var accounts = Admin(server);
        var session = await accounts.OpenSelectedGameSessionAsync();
        var mailbox = server.Services.GetRequiredService<MailboxService>();
        var choice = server.Services.GetRequiredService<MailboxContent>().Selectors[2160][0];
        var seeded = await accounts.ExecuteAsync(session.Binding, (account, now) =>
            new[] { mailbox.QueueItemSelector(account, 252, now, now + 86_400, 2160) });
        var number = Assert.Single(seeded!);
        var listed = (await Send(http, session, "GetMailList"))["desc"]!["mailList"]!.AsArray();
        Assert.Equal(2160, (int)Assert.Single(listed)!["aID"]!);
        var batch = await Send(http, session, "AcquireMailItems?category=2&includeEnergy=1&cKey=skip-selector");
        Assert.Empty(batch["desc"]!["mailNoList"]!.AsArray());
        var request = $"AcquireMailItem?mailNo={number}&chosenType=1&pickItemID={choice.Value}&cKey=fragment";
        var acquired = await Send(http, session, request);
        Assert.Equal(choice.Quantity, (int)acquired["desc"]!["attachList"]![0]!["qty"]!);
        Assert.Equal(choice.Value, (int)acquired["desc"]!["updateItemList"]![0]!["id"]!);
        Assert.Equal(0, (int)(await Send(http, session, "Login"))["desc"]!["unreadMailCount"]!);
        Assert.True(JsonNode.DeepEquals(acquired, await Send(http, session, request)));
    }

    [Fact]
    public async Task RandomMailOpeningCreatesExactlyOneResultMailAndDefersTheCredit()
    {
        using var fixture = await Fixture.Create();
        await using var server = fixture.Start();
        using var http = server.CreateClient();
        var accounts = Admin(server);
        var session = await accounts.OpenSelectedGameSessionAsync();
        var mailbox = server.Services.GetRequiredService<MailboxService>();
        var seeded = await accounts.ExecuteAsync(session.Binding, (account, now) =>
            new[] { mailbox.QueueRandom(account, 70, now, now + 86_400, 13577) });
        var number = Assert.Single(seeded!);
        var before = await Send(http, session, "Login");
        var request = $"AcquireMailItem?mailNo={number}&chosenType=2&cKey=random-open";
        var opened = await Send(http, session, request);
        var desc = opened["desc"]!;
        var reward = (int)desc["sendMailItem"]!["qty"]!;
        var balance = (long)before["desc"]!["ugi"]!["gcoin"]!;
        Assert.Equal(balance, (long)desc["coin"]!);
        Assert.Equal(1, (int)desc["unreadMailCount"]!);
        Assert.True(JsonNode.DeepEquals(opened, await Send(http, session, request)));
        var result = Assert.Single((await Send(http, session, "GetMailList"))["desc"]!["mailList"]!.AsArray())!;
        Assert.Equal(35, (int)result["sType"]!);
        Assert.Equal(reward, (int)result["aQty"]!);
        Assert.NotEqual(number, (long)result["no"]!);
        var paid = await Send(http, session, "AcquireMailItems?category=2&includeEnergy=1&cKey=receive-result");
        Assert.Equal(balance + reward, (long)paid["desc"]!["coin"]!);
        Assert.Equal(0, (int)paid["desc"]!["unreadMailCount"]!);
    }

    [Fact]
    public async Task AgentMaterialsAndPointsPersistAndResetOnlyChargesOnce()
    {
        using var fixture = await Fixture.Create();
        await using var server = fixture.Start();
        using var http = server.CreateClient();
        var accounts = Admin(server);
        var session = await accounts.OpenSelectedGameSessionAsync();
        var data = server.Services.GetRequiredService<AgentContent>();
        var definitions = server.Services.GetRequiredService<ItemIndexContent>().Items;
        var token = definitions.Single(x => x.ItemId == data.TokenItemId);
        var material = definitions.First(x => x.ItemType == 120 && x.Grade == 1);
        var rule = data.EnchantMaterials.Single(x => x.ItemType == material.ItemType && x.ItemGrade == material.Grade);
        var ids = (await accounts.ExecuteAsync(session.Binding, (account, _) => new[]
        {
            InventoryChanges.Add(account, token.ItemId, token.ItemType, token.MaxStack, token.MaxStack).Single().InstanceId,
            InventoryChanges.Add(account, material.ItemId, material.ItemType, material.MaxStack, 40).Single().InstanceId,
        }))!;
        var before = (await Send(http, session, "Login"))["desc"]!;
        var previous = before["aro"]!;
        var point = data.Abilities.Keys.Min();
        var select = $"SelectAgentSkill?select={Encode($"{point}:2")}&cKey=select";
        var selected = (await Send(http, session, select))["desc"]!["aro"]!;
        Assert.Equal(point, (int)selected["agal"]![0]!["agsId"]!);
        Assert.Equal((int)previous["agsp"]! - 2, (int)selected["agsp"]!);
        var upgrade = $"UpgradeAgentEnchantEXP?tokenISN={ids[0]}&items={Encode($"{ids[1]}:20")}&cKey=enhance";
        var enhanced = (await Send(http, session, upgrade))["desc"]!;
        Assert.Equal(20 * rule.Exp, (int)enhanced["aro"]!["agee"]!);
        Assert.Equal(1, (int)enhanced["aro"]!["agel"]!);
        Assert.Equal((int)selected["agsp"]! + 1, (int)enhanced["aro"]!["agsp"]!);
        Assert.Equal(token.MaxStack - 20 * rule.Cost, (int)enhanced["updateItemList"]![1]!["qty"]!);
        const string reset = "ResetAgentSkill?cKey=reset";
        var resetReply = await Send(http, session, reset);
        var relogin = await accounts.OpenSelectedGameSessionAsync();
        Assert.True(JsonNode.DeepEquals(resetReply, await Send(http, relogin, reset)));
        var after = (await Send(http, relogin, "Login"))["desc"]!;
        Assert.Equal((long)before["ugi"]!["gcoin"]! - data.ResetGold, (long)after["ugi"]!["gcoin"]!);
        Assert.Empty(after["aro"]!["agal"]!.AsArray());
        Assert.Equal((int)after["aro"]!["aglv"]! - 1, (int)after["aro"]!["agsp"]!);
        Assert.Equal(20, (await Read(accounts, relogin)).Items.Single(x => x.InstanceId == ids[1]).Quantity);

        var peer = await accounts.CreateAsync("Other Agent");
        var ranks = (await Send(http, relogin, "GetAgentLevelRank?version=0"))["desc"]!;
        Assert.Equal(1, (int)ranks["agmyrank"]!["rank"]!);
        Assert.Equal(new[] { relogin.Binding.AccountId, peer }, ranks["agrank"]!.AsArray().Select(x => (long)x!["uid"]!));
        Assert.Equal((int)after["aro"]!["aglv"]!, (int)ranks["agrank"]![0]!["aglv"]!);
    }

    [Fact]
    public async Task CatalogTutorialCompletionPreservesExistingProgressAndSurvivesRelogin()
    {
        using var fixture = await Fixture.Create();
        await using var server = fixture.Start();
        using var http = server.CreateClient();
        var accounts = Admin(server);
        var session = await accounts.OpenSelectedGameSessionAsync();
        var login = await Send(http, session, "Login");
        var original = login["desc"]!["tutorials"]!.AsArray().Select(x => (int)x!).ToArray();
        var jarvis = login["desc"]![JarvisService.StateField];
        var visited = new[] { 141, 121, 126, 157, 153, 187, 188, 189 };
        Assert.All(visited, id => Assert.DoesNotContain(id, original));
        var expected = original.ToList();
        foreach (var tutorial in visited)
        {
            var command = $"FinishTutorial?tutoID={tutorial}&cKey=guide-{tutorial}";
            var response = await Send(http, session, command);
            Assert.Equal(0, (int)response["err"]!);
            var completed = response["desc"]!["tutorials"]!.AsArray().Select(x => (int)x!);
            expected.Add(tutorial);
            Assert.Equal(expected, completed);
            Assert.True(JsonNode.DeepEquals(response["desc"], (await Send(http, session, command))["desc"]));
        }
        var close = await Send(http, session, "FinishTutorial?tutoID=0");
        Assert.Equal(expected, close["desc"]!["tutorials"]!.AsArray().Select(x => (int)x!));
        var unknown = await Send(http, session, "FinishTutorial?tutoID=2147483647", error: 1);
        Assert.Equal(1, (int)unknown["err"]!);
        var relogin = await Send(http, await accounts.OpenSelectedGameSessionAsync(), "Login");
        Assert.Equal(expected,
            relogin["desc"]!["tutorials"]!.AsArray().Select(x => (int)x!));
        Assert.True(JsonNode.DeepEquals(jarvis, relogin["desc"]![JarvisService.StateField]));
    }

    [Fact]
    public async Task SwordEnchantReplaysAcrossLoginAndRestartButNewRequestsSpendAgain()
    {
        using var fixture = await Fixture.Create();
        string replay;
        JsonObject first;
        long sword;
        long rune;
        GameSession session;
        await using (var server = fixture.Start())
        {
            using var http = server.CreateClient();
            var accounts = Admin(server);
            session = await accounts.OpenSelectedGameSessionAsync();
            var rules = server.Services.GetRequiredService<SwordContent>();
            var before = await Read(accounts, session);
            var blank = before.Items.Single(x => x.ItemId == rules.BlankId);
            rune = before.Items.Single(x => x.ItemId == 9702).InstanceId;
            replay = $"EnchantSword?isn={blank.InstanceId}&materialISN={rune}&cKey=first";
            first = await Send(http, session, replay);
            sword = (long)first["desc"]!["enchantItemISN"]!;
            Assert.Equal(3, first["desc"]!["updateItemList"]!.AsArray().Count);
            Assert.True(JsonNode.DeepEquals(first, await Send(http, session, replay)));
            var second = await Send(http, session, $"EnchantSword?isn={sword}&materialISN={rune}&cKey=second");
            Assert.Equal(2, (int)second["desc"]!["updateItemList"]![0]!["enLv"]!);
            var relogin = await accounts.OpenSelectedGameSessionAsync();
            Assert.True(JsonNode.DeepEquals(first, await Send(http, relogin, replay)));
            var third = await Send(http, relogin, $"EnchantSword?isn={sword}&materialISN={rune}&cKey=third");
            Assert.Equal(3, (int)third["desc"]!["updateItemList"]![0]!["enLv"]!);
            var after = await Read(accounts, relogin);
            Assert.Equal(500 - rules.Enchant.Values.Where(x => x.Level <= 3).Sum(x => x.MaterialQty),
                after.Items.Single(x => x.InstanceId == rune).Quantity);
            Assert.Equal(blank.Quantity - 1, after.Items.Single(x => x.InstanceId == blank.InstanceId).Quantity);
        }
        await using (var server = fixture.Start())
        {
            using var http = server.CreateClient();
            Assert.True(JsonNode.DeepEquals(first, await Send(http, session, replay)));
            var accounts = Admin(server);
            var state = await Read(accounts, await accounts.OpenSelectedGameSessionAsync());
            Assert.Equal(3, (int)JsonNode.Parse(state.Items.Single(x => x.InstanceId == sword).DetailsJson)!["enLv"]!);
        }
    }

    [Fact]
    public async Task SwordBatchUndoAndDisassemblyReturnFinalStacksAndRespectClientCandidates()
    {
        using var fixture = await Fixture.Create();
        await using var server = fixture.Start();
        using var http = server.CreateClient();
        var accounts = Admin(server);
        var session = await accounts.OpenSelectedGameSessionAsync();
        var state = await Read(accounts, session);
        var rules = server.Services.GetRequiredService<SwordContent>();
        var rune = state.Items.Single(x => x.ItemId == 9701).InstanceId;
        var levelOne = state.Items.Where(x => x.ItemId == rules.SwordId && EnchantLevel(x) == 1).OrderBy(x => x.InstanceId).ToArray();
        var locked = levelOne[0].InstanceId;
        await Send(http, session, $"ItemLockAndUnLock?isn={locked}&ltype=1&cKey=lock");
        var batch = await Send(http, session, $"BatchEnchantSword?enchantLevel=1&enchantCount=1&materialISN={rune}&filterList=7,6,7,7,7,7&isAutoDisassemble=1&cKey=batch");
        var batchDesc = batch["desc"]!;
        Assert.Equal(levelOne[1].InstanceId, (long)batchDesc["enchantItemISN"]![0]!);
        Assert.Equal(1, (int)batchDesc["disassembleCount"]!);
        Assert.Equal(0, (int)batchDesc["updateItemList2"]![0]!["qty"]!);
        Assert.Equal(500 - rules.Enchant[2].MaterialQty + rules.Breaks[2].RewardQty,
            (int)batchDesc["updateItemList2"]![1]!["qty"]!);
        var fromBlanks = await Send(http, session, $"BatchEnchantSword?enchantLevel=0&enchantCount=2&materialISN={rune}&filterList=&isAutoDisassemble=0&cKey=blank");
        Assert.Contains(fromBlanks["desc"]!["updateItemList"]!.AsArray(), x => (int)x!["id"]! == rules.BlankId && (int)x["qty"]! == 23);
        var single = await Send(http, session, $"EnchantSword?isn={locked}&materialISN={rune}&cKey=locked-single");
        Assert.Equal(2, (int)single["desc"]!["updateItemList"]![0]!["enLv"]!);
        var ticket = state.Items.Single(x => x.ItemId == rules.UndoItemId).InstanceId;
        var undo = await Send(http, session, $"EnchantSwordUndo?isn={locked}&materialIsn={ticket}&cKey=undo");
        Assert.Equal(1, (int)undo["desc"]!["updateItemList"]![0]!["enLv"]!);
        Assert.Equal(9, (int)undo["desc"]!["updateItemList"]![1]!["qty"]!);

        var list = Encode($"{locked},{levelOne[2].InstanceId}");
        var disassembly = await Send(http, session, $"DisassembleSword?items={list}&filterList=&cKey=break");
        Assert.Equal(3, disassembly["desc"]!["updateItemList"]!.AsArray().Count);
        Assert.Equal(2, (int)disassembly["desc"]!["disassembleCount"]!);
    }

    [Fact]
    public async Task SwordReplacementConversionAndRerollKeepReferencesConsistentAndReplayAfterConsumption()
    {
        using var fixture = await Fixture.Create();
        await using var server = fixture.Start();
        using var http = server.CreateClient();
        var accounts = Admin(server);
        var session = await accounts.OpenSelectedGameSessionAsync();
        var state = await Read(accounts, session);
        var rules = server.Services.GetRequiredService<SwordContent>();
        var normal = state.Items.Where(x => x.ItemId == rules.SwordId && EnchantLevel(x) == rules.MaxLevel).OrderBy(x => x.InstanceId).ToArray();
        var specials = state.Items.Where(x => x.ItemId == rules.Forms[2]).OrderBy(x => x.InstanceId).ToArray();
        var solo = await Send(http, session, $"ConvertSpecialSword?isn={normal[0].InstanceId}&cKey=single");
        Assert.Equal(rules.Forms[1], (int)solo["desc"]!["updateItemList"]![0]!["id"]!);
        var batch = await Send(http, session, "BatchConvertSpecialSword?convertCount=2&cKey=batch");
        Assert.Equal(2, batch["desc"]!["updateItemList"]!.AsArray().Count);

        await Send(http, session, $"EquipSword?isn={specials[0].InstanceId}&slotNo=2&cKey=equip");
        var replace = await Send(http, session, $"EquipSword?isn={specials[1].InstanceId}&slotNo=2&cKey=replace");
        Assert.Equal(specials[1].InstanceId, (long)replace["desc"]!["swordDeck"]!["1"]![2]!);
        Assert.DoesNotContain((await Read(accounts, session)).Items, x => x.InstanceId == specials[0].InstanceId);
        var oldOpt = ((string)JsonNode.Parse(specials[1].DetailsJson)!["opt"]!).Split(',');
        var reroll = await Send(http, session, $"ChangeSwordOption?isn={specials[1].InstanceId}&materialISN={specials[2].InstanceId}&optionChangeLock={Encode("3")}&cKey=roll");
        var results = reroll["desc"]!["updateItemList"]!;
        var newOpt = ((string)results[0]!["opt"]!).Split(',');
        Assert.Equal(oldOpt[2], newOpt[2]);
        Assert.Equal(oldOpt.Select(x => x.Split('-')[0]), newOpt.Select(x => x.Split('-')[0]));
        Assert.Equal(0, (int)results[1]!["qty"]!);
        var remove = await Send(http, session, $"UnequipSword?isn={specials[1].InstanceId}&slotNo=2&cKey=remove");
        Assert.Equal(10_000 - rules.Enchant[rules.MaxLevel].RemovePrice - rules.FixPrices[1], (long)remove["desc"]!["ugi"]!["gcashFree"]!);
        var convertRequest = $"ConvertItem?materialISN={Encode(specials[1].InstanceId.ToString())}&cKey=materials";
        var converted = await Send(http, session, convertRequest);
        Assert.Equal(rules.Conversion.ResultItemId, (int)converted["desc"]!["updateItemList"]![0]!["id"]!);
        var newSession = await accounts.OpenSelectedGameSessionAsync();
        Assert.True(JsonNode.DeepEquals(converted, await Send(http, newSession, convertRequest)));
        var blank = state.Items.Single(x => x.ItemId == rules.BlankId);
        var sale = await Send(http, newSession, $"SellSeveralItems?isnList={Encode($"{blank.InstanceId}:2")}&cKey=sale");
        Assert.Equal(23, (int)sale["desc"]!["success"]![0]!["itemQty"]!);
        var after = await Read(accounts, newSession);
        var projected = server.Services.GetRequiredService<AccountResponses>().Project("Login", after, 0);
        Assert.Equal(0, (long)projected["desc"]!["accountInfo"]!["swordDeck"]!["1"]![2]!);
    }

    [Fact]
    public async Task GrowthSwordCanRerollWithOrWithoutLocksAndSellWithBlanks()
    {
        using var fixture = await Fixture.Create();
        string sale;
        JsonObject sold;
        long material;
        await using (var server = fixture.Start())
        {
            using var http = server.CreateClient();
            var accounts = Admin(server);
            var session = await accounts.OpenSelectedGameSessionAsync();
            var rules = server.Services.GetRequiredService<SwordContent>();
            var before = await Read(accounts, session);
            var blank = before.Items.Single(x => x.ItemId == rules.BlankId);
            var normal = before.Items.Where(x => x.ItemId == rules.SwordId && EnchantLevel(x) == rules.MaxLevel).ToArray();
            var target = before.Items.First(x => x.ItemId == rules.Forms[1]).InstanceId;
            var converted = await Send(http, session,
                $"ConvertItem?materialISN={Encode(string.Join(',', normal.Select(x => x.InstanceId)))}&cKey=convert-grown");
            var stack = converted["desc"]!["updateItemList"]!.AsArray().Single(x =>
                (int)x!["type"]! == SwordService.GrowthType)!;
            material = (long)stack["isn"]!;
            Assert.Equal(4, (int)stack["qty"]!);
            Assert.Equal(0, (int)stack["enLv"]!);

            var unlocked = $"ChangeSwordOption?isn={target}&materialISN={material}&optionChangeLock=&cKey=growth-unlocked";
            var first = await Send(http, session, unlocked);
            Assert.Equal(3, (int)first["desc"]!["updateItemList"]![1]!["qty"]!);
            var options = ((string)first["desc"]!["updateItemList"]![0]!["opt"]!).Split(',');
            var locked = $"ChangeSwordOption?isn={target}&materialISN={material}&optionChangeLock={Encode("2,4")}&cKey=growth-locked";
            var second = await Send(http, session, locked);
            var next = ((string)second["desc"]!["updateItemList"]![0]!["opt"]!).Split(',');
            Assert.Equal(options[1], next[1]);
            Assert.Equal(options[3], next[3]);
            Assert.Equal(2, (int)second["desc"]!["updateItemList"]![1]!["qty"]!);
            Assert.Equal(10_000 - rules.FixPrices[2], (long)second["desc"]!["ugi"]!["gcashFree"]!);
            Assert.True(JsonNode.DeepEquals(second, await Send(http, session, locked)));

            sale = $"SellSeveralItems?isnList={Encode($"{blank.InstanceId}:3,{material}:2")}&cKey=growth-sale";
            sold = await Send(http, session, sale);
            Assert.Equal(blank.Quantity - 3, (long)sold["desc"]!["success"]![0]!["itemQty"]!);
            Assert.Equal(0, (int)sold["desc"]!["success"]![1]!["itemQty"]!);
            Assert.Equal((long)second["desc"]!["ugi"]!["gcoin"]! + 3 * rules.SellPrices[blank.ItemId] +
                2 * rules.SellPrices[rules.Conversion.ResultItemId], (long)sold["desc"]!["coin"]!);
        }
        await using (var server = fixture.Start())
        {
            using var http = server.CreateClient();
            var accounts = Admin(server);
            var session = await accounts.OpenSelectedGameSessionAsync();
            Assert.True(JsonNode.DeepEquals(sold, await Send(http, session, sale)));
            Assert.DoesNotContain((await Read(accounts, session)).Items, x => x.InstanceId == material);
        }
    }

    [Fact]
    public async Task JarvisConsumesDataAndInventorySeparatelyAndPersistsPresetAcrossRestart()
    {
        using var fixture = await Fixture.Create();
        var preset = "2:";
        long accountId;
        string upgradeRequest;
        JsonObject upgraded;
        await using (var server = fixture.Start())
        {
            using var http = server.CreateClient();
            var accounts = Admin(server);
            var session = await accounts.OpenSelectedGameSessionAsync();
            accountId = session.Binding.AccountId;
            var rules = server.Services.GetRequiredService<JarvisContent>();
            var before = await Read(accounts, session);
            var state = Saved(before, JarvisService.StateField);
            var ids = state["teamBuffItemList"]!.AsArray().Select(x => (int)x!["id"]!).ToArray();
            var chip = rules.Chips[ids[0]];
            var upgrade = rules.Upgrades[chip.TeamBuffItemId].Single(x => x.Upgrade == 1);
            var serials = string.Concat(upgrade.MaterialIds.Where(x => x != 0 && x != chip.MaterialId)
                .Select(id => before.Items.Single(i => i.ItemId == id).InstanceId + ","));
            upgradeRequest = $"UpgradeTeamBuffItem?teamBuffID={chip.TeamBuffItemId}&materialISNList={Encode(serials)}&cKey=upgrade";
            upgraded = await Send(http, session, upgradeRequest);
            var grown = upgraded["desc"]![JarvisService.StateField]!;
            Assert.Equal(24, (int)grown["teamBuffDataList"]![0]!["itemQty"]!);
            Assert.Equal(1, (int)grown["teamBuffItemList"]![0]!["upgradeLevel"]!);
            Assert.NotEmpty(upgraded["desc"]!["updateItemList"]!.AsArray());
            Assert.True(JsonNode.DeepEquals(upgraded, await Send(http, session, upgradeRequest)));
            var rolled = await Send(http, session, $"ChangeTeamBuffOption?teamBuffID={chip.TeamBuffItemId}&materialISNList=&cKey=roll1");
            Assert.Equal(23, (int)rolled["desc"]![JarvisService.StateField]!["teamBuffDataList"]![0]!["itemQty"]!);
            var relogin = await accounts.OpenSelectedGameSessionAsync();
            var rolled2 = await Send(http, relogin, $"ChangeTeamBuffOption?teamBuffID={chip.TeamBuffItemId}&materialISNList=&cKey=roll2");
            Assert.Equal(22, (int)rolled2["desc"]![JarvisService.StateField]!["teamBuffDataList"]![0]!["itemQty"]!);
            preset += string.Join('-', ids);
            await Send(http, relogin, $"SaveTeamBuffPreset?changePresetRawData={Encode(preset)}&cKey=preset");
            await Send(http, relogin, $"TeamBuffDataLockUnLock?dataID={chip.MaterialId}&lockYN=1&cKey=lock");
            var broken = await Send(http, relogin, $"BreakTeamBuffData?breakData={Encode($"{chip.MaterialId}:2")}&cKey=break");
            Assert.Equal(20, (int)broken["desc"]![JarvisService.StateField]!["teamBuffDataList"]![0]!["itemQty"]!);
            Assert.Single(broken["desc"]!["attachedItemList"]!.AsArray());
        }
        await using (var server = fixture.Start())
        {
            using var http = server.CreateClient();
            var accounts = Admin(server);
            var session = await accounts.OpenSelectedGameSessionAsync();
            Assert.True(JsonNode.DeepEquals(upgraded, await Send(http, session, upgradeRequest)));
            var projection = server.Services.GetRequiredService<AccountResponses>().Project("Login", await Read(accounts, session), 0);
            Assert.Equal(2, (int)projection["desc"]![JarvisService.StateField]!["teamBuffPresetList"]![0]!["presetNo"]!);
            Assert.Equal(3, projection["desc"]![JarvisService.StateField]!["teamBuffPresetList"]![0]!["slots"]!.AsArray().Count);
            var other = await accounts.CreateAsync("Independent");
            Assert.NotEqual(accountId, other);
            await accounts.SelectAsync(other);
            var unrelated = await Read(accounts, await accounts.OpenSelectedGameSessionAsync());
            Assert.DoesNotContain(unrelated.Progress, row => row.Name == JarvisService.StateField);
        }
    }

    [Fact]
    public async Task JarvisRollsBackBothStockTypesAndGoldWhenReceiptWriteFails()
    {
        using var fixture = await Fixture.Create();
        await using var server = fixture.Start();
        using var http = server.CreateClient();
        var accounts = Admin(server);
        var session = await accounts.OpenSelectedGameSessionAsync();
        var before = await Read(accounts, session);
        var state = Saved(before, JarvisService.StateField);
        var id = (int)state["teamBuffItemList"]![0]!["id"]!;
        var material = before.Items.Single(x => x.ItemId == 9931);
        var request = $"UpgradeTeamBuffItem?teamBuffID={id}&materialISNList={Encode(material.InstanceId + ",")}&cKey=rollback";
        var factory = server.Services.GetRequiredService<IDbContextFactory<GameDbContext>>();
        await using (var db = await factory.CreateDbContextAsync())
            await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER account_progression_test_failure BEFORE INSERT ON HeroGrowthReceipts BEGIN SELECT RAISE(ABORT, 'fixture'); END");
        await Send(http, session, request, HttpStatusCode.BadRequest);
        var failed = await Read(accounts, session);
        Assert.True(JsonNode.DeepEquals(state, Saved(failed, JarvisService.StateField)));
        Assert.Equal(material.Quantity, failed.Items.Single(x => x.InstanceId == material.InstanceId).Quantity);
        Assert.Equal(before.Balances.Single(x => x.Resource == "gcoin").Amount, failed.Balances.Single(x => x.Resource == "gcoin").Amount);
        await using (var db = await factory.CreateDbContextAsync())
            await db.Database.ExecuteSqlRawAsync("DROP TRIGGER account_progression_test_failure");
        var reply = await Send(http, session, request);
        Assert.Equal(1, (int)reply["desc"]![JarvisService.StateField]!["teamBuffItemList"]![0]!["upgradeLevel"]!);
    }

    [Fact]
    public async Task EmblemGrowthAndCollectionPersistAndDailySupportUsesThePreview()
    {
        using var fixture = await Fixture.Create();
        var clock = new FixedClock(DateTimeOffset.Parse("2026-12-18T14:59:00Z"));
        await using var server = fixture.Start(clock);
        using var http = server.CreateClient();
        var accounts = Admin(server);
        var session = await accounts.OpenSelectedGameSessionAsync();
        var rules = server.Services.GetRequiredService<EmblemContent>();
        var before = await Read(accounts, session);
        var read = await Send(http, session, "GetCharacterEmblemInfo?cKey=read");
        var login = await Send(http, session, "Login");
        Assert.True(JsonNode.DeepEquals(read["desc"]![EmblemService.StateField],
            login["desc"]![EmblemService.StateField]));
        var emblem = (int)read["desc"]![EmblemService.StateField]!["emblemList"]![0]!["emblemID"]!;
        var materials = before.Items.Single(x => x.ItemId == rules.Emblems[emblem].MapId);
        var common = before.Items.Single(x => x.ItemId == 9821);
        var request = $"LevelUpEmblem?emblemID={emblem}&targetLevel=31&material1ISN={materials.InstanceId}&material2ISN={common.InstanceId}&cKey=level";
        var growth = await Send(http, session, request);
        Assert.Equal(31, (int)growth["desc"]!["emblemInfo"]!["level"]!);
        Assert.True(JsonNode.DeepEquals(growth, await Send(http, session, request)));
        Assert.Equal(materials.Quantity - rules.Levels.Where(x => x.Key > 1 && x.Key <= 31).Sum(x => x.Value.MaterialQty1),
            (long)growth["desc"]!["updateItemList"]![0]!["qty"]!);

        var claim = await Send(http, session, $"GetEmblemCollectionReward?collectionID=1&reward={Encode("6")}&cKey=claim");
        Assert.Single(claim["desc"]!["attachedItemList"]!.AsArray());
        var relogin = await accounts.OpenSelectedGameSessionAsync();
        var currentEmblems = (await Send(http, relogin, "Login"))["desc"]![EmblemService.StateField]!["emblemList"]!.AsArray();
        Assert.Equal(31, (int)currentEmblems.Single(x => (int)x!["emblemID"]! == emblem)!["level"]!);
        Assert.True(JsonNode.DeepEquals(claim, await Send(http, relogin, $"GetEmblemCollectionReward?collectionID=1&reward={Encode("6")}&cKey=claim")));
        var support = await Send(http, relogin, $"GetEmblemCollectionReward?collectionID=1&reward={Encode("12")}&cKey=unlock");
        Assert.Equal(1, (int)support["desc"]!["slotRewardInfo"]![0]!["newSlot"]!);
        var preview = support["desc"]!["emblemInfo"]!["supportSlot"]![0]!;
        var collected = await Send(http, relogin, "GetEmblemSupportSlotReward?cKey=day-one");
        Assert.Equal((int)preview["rewardValue"]!, (int)collected["desc"]!["attachedItemList"]![0]!["value"]!);
        Assert.Empty((await Send(http, relogin, "GetEmblemSupportSlotReward?cKey=day-one-repeat"))["desc"]!["attachedItemList"]!.AsArray());
        clock.Now = clock.Now.AddMinutes(2);
        var tomorrow = await Send(http, relogin, "GetEmblemSupportSlotReward?cKey=day-two");
        Assert.Single(tomorrow["desc"]!["attachedItemList"]!.AsArray());
        Assert.True(JsonNode.DeepEquals(collected, await Send(http, relogin, "GetEmblemSupportSlotReward?cKey=day-one")));
    }

    [Fact]
    public async Task AllRandomEmblemPoolsAwardAnUsableInstanceWithOneSavedClaim()
    {
        using var fixture = await Fixture.Create();
        await using var server = fixture.Start();
        using var http = server.CreateClient();
        var accounts = Admin(server);
        var session = await accounts.OpenSelectedGameSessionAsync();
        var rules = server.Services.GetRequiredService<EmblemContent>();
        var opened = new HashSet<int>();
        foreach (var threshold in rules.Rewards.Where(x => x.Key != 1).SelectMany(x => x.Value)
            .Where(x => x.RewardType == 300).Where(x => opened.Add(x.RewardValue)))
        {
            var pool = rules.Pools[threshold.RewardValue];
            var request = $"GetEmblemCollectionReward?collectionID={threshold.CollectionId}&reward={Encode(threshold.GradeTotal.ToString())}&cKey=random-{threshold.RewardValue}";
            var reply = await Send(http, session, request);
            var desc = reply["desc"]!;
            var attachment = Assert.Single(desc["attachedItemList"]!.AsArray())!;
            var id = (int)attachment["value"]!;
            var row = Assert.Single(desc["updateItemList"]!.AsArray())!;
            Assert.Equal(id, (int)row["id"]!);
            Assert.Contains(pool.Candidates, x => x.ItemId == id);
            Assert.Equal(1, (int)attachment["qty"]!);
            if ((int)row["type"]! != 122) Assert.False(string.IsNullOrWhiteSpace((string?)row["opt"]));
            var serial = (long)row["isn"]!;
            Assert.Contains((await Read(accounts, session)).Items, x => x.InstanceId == serial && x.ItemId == id);
            Assert.True(JsonNode.DeepEquals(reply, await Send(http, session, request)));
            var retried = await Send(http, session, request.Replace("cKey=random-", "cKey=claimed-"));
            Assert.Empty(retried["desc"]!["attachedItemList"]!.AsArray());
        }
        Assert.Equal(6, opened.Count);
        var brilliant = rules.Pools[13608];
        Assert.Equal("local", brilliant.Source);
        Assert.Equal(10, brilliant.Candidates.Length);
        Assert.All(brilliant.Candidates, x => Assert.Equal(100_000, x.Weight));
    }

    [Fact]
    public async Task EmblemSelectorCanBeClosedAndChosenAfterRestartExactlyOnce()
    {
        using var fixture = await Fixture.Create();
        JsonObject queued;
        long number;
        int itemId;
        var claim = $"GetEmblemCollectionReward?collectionID=3&reward={Encode("78")}&cKey=earn-selector";
        await using (var server = fixture.Start())
        {
            using var http = server.CreateClient();
            var accounts = Admin(server);
            var session = await accounts.OpenSelectedGameSessionAsync();
            var rule = server.Services.GetRequiredService<EmblemContent>().Pools[2306];
            itemId = rule.Candidates[0].ItemId;
            queued = await Send(http, session, claim);
            Assert.Equal(1, (int)queued["desc"]!["isSendMail"]!);
            Assert.Empty(queued["desc"]!["updateItemList"]!.AsArray());
            Assert.True(JsonNode.DeepEquals(queued, await Send(http, session, claim)));
            var mail = await Send(http, session, "GetMailList?cKey=list");
            var row = Assert.Single(mail["desc"]!["mailList"]!.AsArray())!;
            Assert.Equal(307, (int)row["aType"]!);
            Assert.Equal(2306, (int)row["aID"]!);
            number = (long)row["no"]!;
        }
        JsonObject selected;
        var use = $"AcquireMailItem?mailNo={number}&pickItemID={itemId}&chosenType=2&cKey=pick";
        await using (var server = fixture.Start())
        {
            using var http = server.CreateClient();
            var accounts = Admin(server);
            var session = await accounts.OpenSelectedGameSessionAsync();
            Assert.True(JsonNode.DeepEquals(queued, await Send(http, session, claim)));
            var mail = await Send(http, session, "GetMailList?cKey=list-after-restart");
            Assert.Equal(number, (long)Assert.Single(mail["desc"]!["mailList"]!.AsArray())!["no"]!);
            await Send(http, session, $"AcquireMailItem?mailNo={number}&pickItemID=2505&chosenType=2&cKey=wrong-item", error: 1);
            var factory = server.Services.GetRequiredService<IDbContextFactory<GameDbContext>>();
            await using (var db = await factory.CreateDbContextAsync())
                await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER emblem_choice_test_failure BEFORE INSERT ON HeroGrowthReceipts BEGIN SELECT RAISE(ABORT, 'fixture'); END");
            await Send(http, session, use, HttpStatusCode.BadRequest);
            Assert.DoesNotContain((await Read(accounts, session)).Items, x => x.ItemId == itemId);
            var afterFailure = await Send(http, session, "GetMailList?cKey=list-after-failure");
            Assert.Single(afterFailure["desc"]!["mailList"]!.AsArray());
            await using (var db = await factory.CreateDbContextAsync())
                await db.Database.ExecuteSqlRawAsync("DROP TRIGGER emblem_choice_test_failure");
            selected = await Send(http, session, use);
            Assert.Equal(0, (int)selected["desc"]!["unreadMailCount"]!);
            var reward = Assert.Single(selected["desc"]!["updateItemList"]!.AsArray())!;
            Assert.Equal(itemId, (int)reward["id"]!);
            Assert.InRange((int)reward["enLv"]!, 1, 7);
            Assert.Equal(6, ((string)reward["opt"]!).Split(',').Length);
            Assert.True(JsonNode.DeepEquals(selected, await Send(http, session, use)));
            var after = await Read(accounts, session);
            Assert.Single(after.Items, x => x.ItemId == itemId);
            Assert.Empty((await Send(http, session, "GetMailList?cKey=empty"))["desc"]!["mailList"]!.AsArray());

            var other = await accounts.CreateAsync("Separate selector account");
            await accounts.SelectAsync(other);
            var unrelated = await accounts.OpenSelectedGameSessionAsync();
            await Send(http, unrelated, use, error: 1);
            Assert.Empty((await Send(http, unrelated, "GetMailList?cKey=other"))["desc"]!["mailList"]!.AsArray());
        }
    }

    private static int EnchantLevel(AccountItem item) => (int)JsonNode.Parse(item.DetailsJson)!["enLv"]!;
    private static string Encode(string value) => Uri.EscapeDataString(Convert.ToBase64String(Encoding.ASCII.GetBytes(value)));
    private static JsonNode Saved(Account account, string key) => JsonNode.Parse(account.Progress.Single(x => x.Name == key).ValueJson)!;
    private static AccountAdministration Admin(WebApplicationFactory<Program> server) => server.Services.GetRequiredService<AccountAdministration>();
    private static async Task<Account> Read(AccountAdministration accounts, GameSession session) => (await accounts.LoadGameAccountAsync(session.Binding))!;

    private static async Task<JsonObject> Send(HttpClient client, GameSession session, string wire,
        HttpStatusCode status = HttpStatusCode.OK, int error = 0)
    {
        var codec = new MffPacketCodec();
        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent(codec.WriteRequest(wire, session.PacketKey, session.Binding.Token)), "bin", "packet.bin");
        using var response = await client.PostAsync("/NM/FF", form);
        Assert.Equal(status, response.StatusCode);
        if (status != HttpStatusCode.OK) return new JsonObject();
        var result = JsonNode.Parse(codec.ReadResponse(await response.Content.ReadAsByteArrayAsync(), session.PacketKey,
            wire.Split('?')[0] is "Login" or "Login2" or "GetGoodsList" or "GetShieldLevelUpInfo"))!.AsObject();
        Assert.Equal(error, (int)result["err"]!);
        return result;
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Fixture : IDisposable
    {
        private static readonly string Root = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "mff-account-progression"));
        private string Folder { get; } = Path.Combine(Root, Guid.NewGuid().ToString("N"));
        public static async Task<Fixture> Create()
        {
            var fixture = new Fixture();
            try { await DevelopmentScenarios.CreateAsync(fixture.Folder, Content, accountProgression: true); return fixture; }
            catch { fixture.Dispose(); throw; }
        }

        public WebApplicationFactory<Program> Start(TimeProvider? clock = null, Func<int, int>? draw = null) => new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseSetting("MFF:DataDirectory", Folder);
                if (clock is not null) builder.ConfigureServices(services => services.AddSingleton(clock));
                if (draw is not null) builder.ConfigureServices(services => services.AddSingleton(draw));
            });

        public void Dispose()
        {
            SqliteConnection.ClearAllPools();
            if (Path.GetDirectoryName(Path.GetFullPath(Folder)) == Root && Directory.Exists(Folder))
                Directory.Delete(Folder, true);
        }
    }
}
