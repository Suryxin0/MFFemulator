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

public sealed class HigherGrowthWebTests
{
    [Fact]
    public async Task EncryptedWholeFirstPotentialChainReplaysAfterHostRestart()
    {
        var directory = Path.Combine(Path.GetTempPath(), "mff-higher-http", Guid.NewGuid().ToString("N"));
        string token, key;
        JsonObject final;
        string finalRequest;
        try
        {
            await using (var server = new Server(directory))
            {
                using var client = server.CreateClient();
                var accounts = server.Services.GetRequiredService<AccountAdministration>();
                await accounts.CreateAsync("Higher HTTP");
                var session = await accounts.OpenSelectedGameSessionAsync(); token = session.Binding.Token; key = session.PacketKey;
                var content = server.Services.GetRequiredService<HigherGrowthContent>();
                var equipment = server.Services.GetRequiredService<EquipmentContent>();
                var basic = server.Services.GetRequiredService<HeroGrowthContent>();
                await accounts.ExecuteAsync<JsonObject>(session.Binding, (account, _) =>
                {
                    var details = basic.Summons[2].Hero.DeepClone().AsObject();
                    foreach (var n in new[] { "id", "lv", "exp" }) details.Remove(n);
                    details["grade"] = 6; details["aLv"] = 6; details["psp"] = 100000;
                    var form = content.Heroes[1000206];
                    details["mLv"] = 60;
                    details["skill"] = new JsonArray(form.Skills.Take(6).Select(x => (JsonNode)JsonValue.Create(x)!).ToArray());
                    foreach (var e in details["equipments"]!.AsArray())
                        e!["id"] = equipment.Equipment.Values.Single(x => x.Group == 2 && x.Rank == 25 && x.Slot == (int)e["type"]!).Id;
                    account.Characters.Add(new AccountCharacter { AccountId = account.Id, CharacterId = form.Id,
                        Level = 60, Experience = 0, DetailsJson = details.ToJsonString() });
                    account.Balances.Single(x => x.Resource == "gcoin").Amount = 100000000;
                    account.Items.Clear();
                    foreach (var item in content.Tiers["2:1"].Materials.Concat(content.Tiers["2:2"].Materials)
                        .Concat(content.Potentials.Values.SelectMany(x => x.Materials.Select(m => new EquipmentMaterial(m.Id, m.Type, 1))))
                        .DistinctBy(x => x.Id))
                        account.Items.Add(new AccountItem { AccountId = account.Id, InstanceId = item.Id, ItemId = item.Id,
                            ItemType = item.Type, Quantity = 1000000, DetailsJson = "{\"lockYN\":0}" });
                    return new JsonObject();
                });
                var serials = B64(string.Join(',', content.Tiers["2:1"].Materials.Select(x => x.Id)));
                var t2 = await Send(client, $"UpgradeHeroTier?heroGroupID=2&isn={serials}&cKey=t2", token, key);
                Assert.Equal(1000226, (long)t2["desc"]!["hero"]!["id"]!);
                var opened = await Send(client, "OpenHeroPotential?heroGroupID=2&cKey=open", token, key);
                Assert.Equal(1, (int)opened["desc"]!["hero"]![0]!["pg"]!);
                for (var pg = 1; pg < 6; pg++)
                {
                    var row = content.Potentials[$"2:{pg}"]; var material = row.Materials[0];
                    var qty = (row.SuccessPoints + material.Points - 1) / material.Points;
                    var enhanced = await Send(client, $"UpgradeHeroPotential?heroGroupID=2&cnt={qty}&data={B64($"{material.Id}-{qty}")}&cKey=enhance{pg}", token, key);
                    Assert.Equal(1, (int)enhanced["desc"]!["upgradeRet"]!);
                    var leveled = await Send(client, $"PHUseHeroMap?heroGroupID=2&cnt=10000&data={B64("1000002-10000")}&cKey=level{pg}", token, key);
                    Assert.Equal((int)enhanced["desc"]!["hero"]![0]!["mLv"]!, (int)leveled["desc"]!["hero"]![0]!["lv"]!);
                }
                serials = B64(string.Join(',', content.Tiers["2:2"].Materials.Select(x => x.Id)));
                finalRequest = $"UpgradeHeroTier?heroGroupID=2&isn={serials}&cKey=t3";
                final = await Send(client, finalRequest, token, key);
                Assert.Equal(1000236, (long)final["desc"]!["hero"]!["id"]!);
            }
            await using (var server = new Server(directory))
            {
                using var client = server.CreateClient();
                Assert.True(JsonNode.DeepEquals(final, await Send(client, finalRequest, token, key)));
                var login = await Send(client, "Login?", token, key, true);
                var hero = login["desc"]!["heroList"]!.AsArray().Single(x => (int)x!["gid"]! == 2)!;
                Assert.Equal(1000236, (long)hero["id"]!); Assert.Equal(70, (int)hero["lv"]!); Assert.Equal(6, (int)hero["pg"]!);
                Assert.Equal((long)final["desc"]!["ugi"]!["gcoin"]!, (long)login["desc"]!["ugi"]!["gcoin"]!);
            }
        }
        finally { SqliteConnection.ClearAllPools(); Directory.Delete(directory, true); }
    }

    private static string B64(string text) => Convert.ToBase64String(Encoding.ASCII.GetBytes(text));
    private static async Task<JsonObject> Send(HttpClient client, string text, string token, string key, bool compressed = false)
    {
        var codec = new MffPacketCodec();
        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent(codec.WriteRequest(text, key, token)), "bin", "packet.bin");
        using var response = await client.PostAsync("/NM/FF", form); response.EnsureSuccessStatusCode();
        var result = JsonNode.Parse(codec.ReadResponse(await response.Content.ReadAsByteArrayAsync(), key, compressed))!.AsObject();
        Assert.Equal(0, (int)result["err"]!); return result;
    }
    private sealed class Server(string path) : WebApplicationFactory<Program>
    { protected override void ConfigureWebHost(IWebHostBuilder builder) => builder.UseSetting("MFF:DataDirectory", path); }
}
