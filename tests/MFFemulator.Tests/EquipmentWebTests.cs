using System.Text;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;
using MFFemulator.Infrastructure.Accounts;
using MFFemulator.Server.Protocol;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace MFFemulator.Tests;

public sealed class EquipmentWebTests
{
    [Fact]
    public async Task EncryptedEquipmentAndTypeRequestsPersistAndReplayAfterHostRestart()
    {
        var directory = Path.Combine(Path.GetTempPath(), "mff-equipment-http", Guid.NewGuid().ToString("N"));
        string token, key;
        JsonObject automatic, crystal;
        const string cashRequest = "AutoEnchantEquipment?heroGroupID=1&equipType=2&useCash=1&cKey=cash-random";
        try
        {
            await using (var server = new Server(directory))
            {
                using var client = server.CreateClient();
                var accounts = server.Services.GetRequiredService<AccountAdministration>();
                await accounts.CreateAsync("Equipment HTTP");
                var session = await accounts.OpenSelectedGameSessionAsync(); token = session.Binding.Token; key = session.PacketKey;
                var content = server.Services.GetRequiredService<EquipmentContent>();
                await accounts.ExecuteAsync<JsonObject>(session.Binding, (account, _) =>
                {
                    var hero = account.Characters.Single(x => (int?)JsonNode.Parse(x.DetailsJson)?["gid"] == 1);
                    hero.Level = 80;
                    var details = JsonNode.Parse(hero.DetailsJson)!;
                    details["pg"] = 1;
                    details["attrLv"] = 0;
                    details["equipments"]![0]!["id"] = content.Equipment.Values.Single(x => x.Group == 1 && x.Slot == 1 && x.Rank == 5).Id;
                    details["equipments"]![1]!["id"] = content.Equipment.Values.Single(x => x.Group == 1 && x.Slot == 2 && x.Rank == 17).Id;
                    details["equipments"]![1]!["ep"] = 92592;
                    hero.DetailsJson = details.ToJsonString();
                    account.Balances.Single(x => x.Resource == "gcashFree").Amount = 10000;
                    account.Balances.Single(x => x.Resource == "gcoin").Amount = 10000000;
                    foreach (var m in content.Transitions.Values.SelectMany(x => x.Materials).GroupBy(x => x.Id).Select(x => x.First()))
                        account.Items.Add(new AccountItem { AccountId = account.Id, InstanceId = 10000 + m.Id,
                            ItemId = m.Id, ItemType = m.Type, Quantity = 1000000, DetailsJson = "{\"lockYN\":0}" });
                    var types = server.Services.GetRequiredService<HeroTypeContent>();
                    foreach (var m in types.Rules.Values.DistinctBy(x => x.MaterialId))
                        if (account.Items.All(x => x.ItemId != m.MaterialId))
                            account.Items.Add(new AccountItem { AccountId = account.Id, InstanceId = 10000 + m.MaterialId,
                                ItemId = m.MaterialId, ItemType = m.MaterialType, Quantity = 1000000, DetailsJson = "{}" });
                    var ticket = types.Tickets.First();
                    account.Items.Add(new AccountItem { AccountId = account.Id, InstanceId = 10000 + ticket.Key,
                        ItemId = ticket.Key, ItemType = 321, Quantity = 1, DetailsJson = "{}" });
                    return new JsonObject();
                });
                var rule = content.Transitions[content.Equipment.Values.Single(x => x.Group == 1 && x.Slot == 1 && x.Rank == 5).Id];
                var isn = Convert.ToBase64String(Encoding.ASCII.GetBytes(string.Join(',', rule.Materials.Select(x => 10000 + x.Id))));
                var manual = await Send(client, $"EnchantEquipment?heroGroupID=1&equipType=1&useCash=0&isn={isn}&cKey=manual", token, key);
                Assert.Equal(6, content.Equipment[(int)manual["desc"]!["equipItem"]!["id"]!].Rank);
                automatic = await Send(client, "AutoEnchantEquipment?heroGroupID=1&equipType=1&useCash=0&cKey=auto", token, key);
                Assert.Equal(15, content.Equipment[(int)automatic["desc"]!["equipItem"]!["id"]!].Rank);
                Assert.True((int)automatic["desc"]!["tryCount"]! > 1);
                Assert.Null(automatic["desc"]!["addEP"]);
                crystal = await Send(client, cashRequest, token, key);
                var cashDesc = crystal["desc"]!;
                var cashRank = content.Equipment[(int)cashDesc["equipItem"]!["id"]!];
                Assert.Equal(18, cashRank.Rank);
                Assert.Null(cashDesc["addEP"]);
                Assert.Empty(cashDesc["item"]!.AsArray());
                var cashEdge = content.Transitions.Values.Single(x => x.Target == cashRank.Id);
                Assert.Equal(10000 - (int)cashDesc["tryCount"]! * cashEdge.Cash, (long)cashDesc["ugi"]!["gcashFree"]!);
                Assert.Equal((long)automatic["desc"]!["coin"]!, (long)cashDesc["coin"]!);
                var option = await Send(client, "ChangeEquipmentOption?heroGroupID=1&equipType=1&flag=0&targetOptionType=0&cKey=option", token, key);
                Assert.Equal(1, (int)option["desc"]!["totalTry"]!);
                Assert.NotEmpty((string)option["desc"]!["curOpt"]!);
                var typeContent = server.Services.GetRequiredService<HeroTypeContent>();
                var heroId = (await accounts.LoadGameAccountAsync(session.Binding))!.Characters
                    .Single(x => (int?)JsonNode.Parse(x.DetailsJson)?["gid"] == 1).CharacterId;
                var typeRule = typeContent.Rules[$"{typeContent.Heroes[heroId]}:1"];
                var encoded = Convert.ToBase64String(Encoding.ASCII.GetBytes((10000 + typeRule.MaterialId).ToString()));
                var typeResult = await Send(client, $"EnchantHeroAttribute?heroGroupID=1&isn={encoded}&cKey=type", token, key);
                Assert.Equal(1, (int)typeResult["desc"]!["attrLv"]!);
                Assert.True((bool)typeResult["desc"]!["success"]!);
                var typeTicket = typeContent.Tickets.First();
                var ticketResult = await Send(client, $"UseItem?heroGroupID=1&itemType=321&isn={10000 + typeTicket.Key}&cKey=type-ticket", token, key);
                Assert.Equal(typeTicket.Value, (int)ticketResult["desc"]!["attrLv"]!);
            }
            await using (var server = new Server(directory))
            {
                using var client = server.CreateClient();
                var replay = await Send(client, "AutoEnchantEquipment?heroGroupID=1&equipType=1&useCash=0&cKey=auto", token, key);
                Assert.True(JsonNode.DeepEquals(automatic, replay));
                Assert.True(JsonNode.DeepEquals(crystal, await Send(client, cashRequest, token, key)));
                var login = await Send(client, "Login?", token, key, true);
                var hero = login["desc"]!["heroList"]!.AsArray().Single(x => (int)x!["gid"]! == 1)!;
                Assert.Equal((int)automatic["desc"]!["equipItem"]!["id"]!, (int)hero["equipments"]![0]!["id"]!);
                Assert.Equal((int)crystal["desc"]!["equipItem"]!["id"]!, (int)hero["equipments"]![1]!["id"]!);
                Assert.Equal((long)crystal["desc"]!["ugi"]!["gcashFree"]!, (long)login["desc"]!["ugi"]!["gcashFree"]!);
                Assert.True((int)hero["attrLv"]! >= 2);
            }
        }
        finally { SqliteConnection.ClearAllPools(); Directory.Delete(directory, true); }
    }

    private static async Task<JsonObject> Send(HttpClient client, string request, string token, string key, bool compressed = false)
    {
        var codec = new MffPacketCodec();
        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent(codec.WriteRequest(request, key, token)), "bin", "packet.bin");
        using var response = await client.PostAsync("/NM/FF", form);
        response.EnsureSuccessStatusCode();
        var result = JsonNode.Parse(codec.ReadResponse(await response.Content.ReadAsByteArrayAsync(), key, compressed))!.AsObject();
        Assert.Equal(0, (int)result["err"]!);
        return result;
    }
    private sealed class Server(string path) : WebApplicationFactory<Program>
    { protected override void ConfigureWebHost(IWebHostBuilder builder) => builder.UseSetting("MFF:DataDirectory", path); }
}
