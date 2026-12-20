using System.Net;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;
using MFFemulator.Game.Inventory;
using MFFemulator.Infrastructure.Accounts;
using MFFemulator.Server.Catalog;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace MFFemulator.Tests;

public sealed partial class ShopWebTests
{
    [Fact]
    public async Task CompleteMixedAndFixedHeroPackagesUseTheProductMailbox()
    {
        const int mixed = 5005, fixedHero = 10002;
        int[] fixedMaterials = [5014, 5015, 5016];
        var path = TestDirectory();
        try
        {
            await using var server = new Host(path, new ShopClock());
            using var client = server.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
            var accounts = server.Services.GetRequiredService<AccountAdministration>();
            var accountId = await accounts.CreateAsync("Package delivery");
            await accounts.SelectAsync(accountId);
            var session = await accounts.OpenSelectedGameSessionAsync();
            var gm = server.Services.GetRequiredService<GameMasterDelivery>();
            Assert.Equal(GrantRoute.Package, await gm.GrantAsync(accountId, session.Binding.Generation, mixed));
            Assert.Equal(GrantRoute.Package, await gm.GrantAsync(accountId, session.Binding.Generation, fixedHero));
            foreach (var package in fixedMaterials)
            {
                var page = await client.GetStringAsync($"/Items?accountId={accountId}&query={package}");
                var itemInput = page.IndexOf($"name=\"itemId\" value=\"{package}\"", StringComparison.Ordinal);
                Assert.True(itemInput >= 0);
                var formEnd = page.IndexOf("</form>", itemInput, StringComparison.Ordinal);
                var itemForm = WebUtility.HtmlDecode(page[itemInput..formEnd]);
                Assert.Contains("发到邮箱（商品）", itemForm);
                Assert.DoesNotContain("发到背包", itemForm);
                using var form = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["__RequestVerificationToken"] = Field(page, "__RequestVerificationToken"),
                    ["accountId"] = accountId.ToString(),
                    ["generation"] = session.Binding.Generation.ToString(),
                    ["itemId"] = package.ToString(),
                    ["query"] = package.ToString(),
                    ["quantity"] = package == 5014 ? "2" : "1",
                });
                using var response = await client.PostAsync("/Items?handler=Grant", form);
                Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            }
            var wrapperIds = fixedMaterials.Append(mixed).Append(fixedHero).ToHashSet();
            Assert.DoesNotContain((await accounts.ReadGameMasterStateAsync(accountId))!.Items,
                item => wrapperIds.Contains(item.ItemId));
            foreach (var package in wrapperIds)
            {
                var boxes = (await Send(client, session, "GetMailList?"))["desc"]!["mailList"]!.AsArray();
                var entries = boxes.OfType<JsonObject>().Where(row => (int?)row["aID"] == package).ToArray();
                Assert.Equal(package == 5014 ? 2 : 1, entries.Length);
                foreach (var entry in entries)
                {
                    Assert.Equal(30, (int)entry["sType"]!);
                    Assert.Equal(103, (int)entry["aType"]!);
                    Assert.Equal(1, (int)entry["aQty"]!);
                    var request = $"AcquireMailItem?mailNo={entry["no"]}&chosenType=2&cKey=take-gm-package-{entry["no"]}";
                    var reply = await Send(client, session, request);
                    Assert.Equal(package, (int)reply["desc"]!["packageID"]!);
                    Assert.True(JsonNode.DeepEquals(reply, await Send(client, session, request)));
                }
            }
            var mail = (await Send(client, session, "GetMailList?"))["desc"]!["mailList"]!.AsArray();
            Assert.Single(mail, row => (int?)row?["aID"] == 2161 && (int?)row?["aType"] == 307);
            var pendingHero = Assert.Single(mail, row => (int?)row?["aType"] == 200)!;
            Assert.Null(pendingHero["heroPackage"]);
            var got = await Send(client, session, $"AcquireMailItem?mailNo={pendingHero["no"]}&chosenType=0&cKey=take-fixed-hero");
            Assert.Single(got["desc"]!["newHeroList"]!.AsArray());
        }
        finally { RemoveDirectory(path); }
    }

    [Fact]
    public async Task PaidPackageHeroSelectionSurvivesLeavingThePickerAndRestart()
    {
        const int goods = 62605, selector = 2101;
        var path = TestDirectory();
        var clock = new ShopClock();
        try
        {
            await using (var server = new Host(path, clock))
            {
                var management = server.Services.GetRequiredService<LocalShopConfiguration>();
                management.SetContents(goods, management.Pending().Revision, [new ShopReward(307, selector, 1)]);
            }

            GameSession session;
            long mailNo;
            int selectedHero;
            await using (var server = new Host(path, clock))
            using (var client = server.CreateClient())
            {
                var accounts = server.Services.GetRequiredService<AccountAdministration>();
                var accountId = await accounts.CreateAsync("Selector test");
                await accounts.SelectAsync(accountId);
                session = await accounts.OpenSelectedGameSessionAsync();
                await accounts.ExecuteAsync<JsonObject>(session.Binding, (account, _) =>
                {
                    ShopPoints.SetBalance(account, 10_000);
                    return new JsonObject();
                });
                var before = (await accounts.LoadGameAccountAsync(session.Binding))!.Characters.Select(hero => hero.CharacterId).ToArray();
                var available = server.Services.GetRequiredService<MailboxContent>().HeroSelectors[selector];
                var forms = server.Services.GetRequiredService<HigherGrowthContent>().Heroes;
                var beforeGroups = before.Select(hero => forms[hero].Group).ToHashSet();
                selectedHero = available.Keys.First(hero => !beforeGroups.Contains(forms[hero].Group));

                var purchase = (await Send(client, session, $"BuyGoods?goodsID={goods}&guID=0&cKey=package-hero-choice"))["desc"]!;
                Assert.Equal(0, (int)purchase["isSendMail"]!);
                var mail = (await Send(client, session, "GetMailList?"))["desc"]!["mailList"]!.AsArray();
                var product = Assert.Single(mail, row => (int?)row?["aType"] == 103)!;
                var take = $"AcquireMailItem?mailNo={product["no"]}&chosenType=2&cKey=take-product-for-picker";
                var claimed = await Send(client, session, take);
                var posted = Assert.Single(claimed["desc"]!["newMailList"]!.AsArray())!;
                Assert.Equal(selector, (int)posted["id"]!);
                Assert.Equal(307, (int)posted["type"]!);
                Assert.True(JsonNode.DeepEquals(claimed, await Send(client, session, take)));
                mail = (await Send(client, session, "GetMailList?"))["desc"]!["mailList"]!.AsArray();
                mailNo = (long)Assert.Single(mail, row => (int?)row?["aID"] == selector)!["no"]!;
                Assert.Equal(before, (await accounts.LoadGameAccountAsync(session.Binding))!.Characters.Select(hero => hero.CharacterId));
            }

            await using var restored = new Host(path, clock);
            using var second = restored.CreateClient();
            var pending = (await Send(second, session, "GetMailList?"))["desc"]!["mailList"]!.AsArray();
            Assert.Single(pending, row => (long?)row?["no"] == mailNo);
            var choose = $"AcquireMailItem?mailNo={mailNo}&pickItemID={selectedHero}&chosenType=0&cKey=pick-only-one-hero";
            var result = await Send(second, session, choose);
            var heroRow = Assert.Single(result["desc"]!["newHeroList"]!.AsArray())!;
            Assert.Equal(selectedHero, (int)heroRow["id"]!);
            Assert.True(JsonNode.DeepEquals(result, await Send(second, session, choose)));
            pending = (await Send(second, session, "GetMailList?"))["desc"]!["mailList"]!.AsArray();
            Assert.DoesNotContain(pending, row => (long?)row?["no"] == mailNo);
        }
        finally { RemoveDirectory(path); }
    }
}
