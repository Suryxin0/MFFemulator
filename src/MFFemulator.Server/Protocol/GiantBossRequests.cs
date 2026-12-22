using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.GiantBoss;
using MFFemulator.Game.Inventory;
using MFFemulator.Game.Story;
using MFFemulator.Infrastructure.Accounts;
using static MFFemulator.Server.Protocol.WarFields;

namespace MFFemulator.Server.Protocol;

internal sealed class GiantBossRequests(AccountAdministration accounts, GiantBossLobby lobby,
    GiantBossRoomHost host, GiantBossRooms rooms, GiantBossBattleService battles, GiantBossContent content,
    FuturePassService pass, StageCollectionService collection, ILogger<GiantBossRequests> log)
{
    public async Task<JsonObject?> HandleAsync(string operation, AccountSession session,
        IReadOnlyDictionary<string, string> fields, long now, CancellationToken token)
    {
        log.LogInformation("Solo raid operation {Operation}", operation);
        if (operation == "UpdateDeckWorldRaidMulti")
        {
            if (Decode(fields.GetValueOrDefault("updateDeck")) is not { } decks) return null;
            var fingerprint = fields.ContainsKey("cKey") ? MutationFingerprint.For(fields) : null;
            return await lobby.SaveAsync(session, decks, fingerprint, ReplyWithLobby, token);
        }
        if (operation == "StartWorldRaidMulti")
        {
            var hasRoom = Number(fields, "roomNo", out var room);
            var hasRaid = Number(fields, "raidID", out var raid);
            var requested = content.Stages.GetValueOrDefault(raid);
            if (!hasRoom || requested is null)
            {
                log.LogWarning("Solo raid start fields: room={Room} raid={Raid} known={Known}",
                    hasRoom, hasRaid, requested is not null);
                return null;
            }
            // The room adapter emits only one human member. Resolve the solo row for this day's difficulty.
            var stage = requested.Participants == 1 ? requested : content.Stages.Values.SingleOrDefault(row =>
                row.Participants == 1 && row.Day == requested.Day && row.Difficulty == requested.Difficulty);
            if (stage is null) return null;
            log.LogInformation("Solo raid start: requested table size={Size}, solo stage={Stage}", requested.Participants, stage.Stage);
            if (ExtraRewards(fields.GetValueOrDefault("uIDnHeroListnBP"), session.AccountId,
                    content.Difficulties[stage.Difficulty].RewardBoost) is not { } extra ||
                rooms.Prepare(session, room, stage.Id, extra) is not { } match) return null;
            if (await battles.StartAsync(session, match, token) is not { } start)
            {
                log.LogWarning("Solo raid transaction returned no start; boost in range={InRange}", extra <= content.MaximumExtraRewards);
                return null;
            }
            var current = await accounts.LoadGameAccountAsync(session, token);
            return current is null ? null : Reply(now, new JsonObject
            {
                ["gameKey"] = int.Parse(start.GameKey, CultureInfo.InvariantCulture),
                ["stageID"] = start.Stage.Stage, ["ugi"] = CurrencyChanges.Project(current)
            });
        }
        if (operation == "FinishWorldRaidMulti")
        {
            if (fields.GetValueOrDefault("gameKey") is not { } key ||
                await battles.FinishAsync(session, key, token) is not { } result) return null;
            if (result.MatchId is { } settled) rooms.Settled(settled);
            var current = await accounts.LoadGameAccountAsync(session, token);
            return current is null ? null : Finish(current, result, now);
        }
        var account = await accounts.LoadGameAccountAsync(session, token);
        if (account is not null && rooms.Port > 0)
        {
            if (operation == "GetChatLoginHash")
            {
                var ticket = Convert.ToHexStringLower(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16));
                await host.RegisterAsync(account, token, ticket);
                return Reply(now, new JsonObject
                {
                    ["uID"] = account.Id, ["nick"] = PlayerProfile.EncodedNickname(account),
                    ["chatLoginKey"] = ticket, ["chatLoginTimestamp"] = now, ["ugi"] = CurrencyChanges.Project(account)
                });
            }
            await host.RegisterAsync(account, token);
            if (operation == "GetWorldRaidMultiServerlist")
                return Reply(now, new JsonObject
                {
                    ["serverList"] = new JsonArray(new JsonObject
                        { ["host"] = "127.0.0.1", ["port"] = rooms.Port, ["x"] = "0.0", ["y"] = "0.0" }),
                    ["version"] = $"local_gbr_{rooms.Port}", ["update"] = 1,
                    ["ugi"] = CurrencyChanges.Project(account)
                });
        }
        if (operation is "GetChatLoginHash" or "GetWorldRaidMultiServerlist") return null;
        return account is null ? null : ReplyWithLobby(account, now);
    }

    public void WriteLobby(JsonObject desc, Account account, long now)
    {
        desc["dayOfWeek"] = GiantBossLobby.DayOfWeek(now);
        var info = lobby.View(account, now);
        if (rooms.Port > 0)
        {
            var bonus = new JsonArray();
            foreach (var difficulty in content.Difficulties.Keys.Order())
                bonus.Add(new JsonObject { [difficulty.ToString(CultureInfo.InvariantCulture)] =
                    new JsonArray(battles.WeeklyBonusHeroes(difficulty, now).Select(id => (JsonNode?)JsonValue.Create(id)).ToArray()) });
            info["bonusHeroes"] = bonus;
        }
        desc["wrmpi"] = info;
    }

    private JsonObject Finish(Account account, GiantBossFinished result, long now)
    {
        var updated = result.Items.Select(item => item.InstanceId).ToHashSet();
        var cycles = new JsonArray();
        foreach (var cycle in result.Cycles)
        {
            var rewards = RewardRows(cycle.Rewards);
            foreach (var item in rewards.OfType<JsonObject>())
            {
                item["jp"] = 0;
                item["ahgi"] = 0;
            }
            cycles.Add(new JsonObject { ["loop"] = cycle.Number + 1, ["rewardList"] = rewards });
        }
        var desc = new JsonObject
        {
            ["finishType"] = result.Outcome switch { GiantBossOutcome.Victory => 1, GiantBossOutcome.Defeat => 2, _ => 3 },
            ["rewardCnt"] = cycles.Count, ["multiRaidRewards"] = cycles, ["collectionReward"] = new JsonArray(),
            ["updateItemList"] = new JsonArray(account.Items.Where(item => updated.Contains(item.InstanceId))
                .Select(item => (JsonNode)InventoryChanges.ProjectItem(item)).ToArray()),
            ["ugi"] = CurrencyChanges.Project(account)
        };
        WriteLobby(desc, account, now);
        if (result.ShieldExperience is { } shield)
        {
            var info = JsonNode.Parse(account.Progress.Single(p => p.Name == "accountInfo").ValueJson)!;
            desc["sLv"] = info["sLv"]?.DeepClone();
            desc["sExp"] = info["sExp"]?.DeepClone();
            if (!result.IsReplay) desc["addShieldExp"] = shield.Added;
        }
        if (result.PassPoints > 0)
        {
            if (!result.IsReplay) desc["addFuturePassPoint"] = result.PassPoints;
            desc["futurePassInfo"] = pass.Info(account, now);
        }
        if (result.Archive is { } drop)
        {
            var view = collection.Project(account);
            StageCollectionRequests.WriteDrop(desc, drop with
            {
                Quantity = view.Quantities.GetValueOrDefault(drop.ItemId),
                Points = view.Points.GetValueOrDefault(drop.GroupId)
            });
        }
        return Reply(now, desc);
    }

    // The supplied client adapter uses uid:heroes:bp. Room membership and heroes come from the live room.
    private int? ExtraRewards(string? encoded, long uid, int cost)
    {
        if (string.IsNullOrEmpty(encoded)) return 0;
        string raw;
        try
        {
            raw = encoded.IndexOfAny([':', '-', '_', ',']) >= 0
                ? encoded : Encoding.ASCII.GetString(Convert.FromBase64String(encoded));
        }
        catch (FormatException)
        {
            log.LogWarning("Solo raid player selection encoding unknown");
            return null;
        }
        var ownerMatched = false;
        foreach (var entry in raw.Trim().Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = entry.Split(['_', ':', '-'], StringSplitOptions.TrimEntries);
            if (!long.TryParse(parts[0], CultureInfo.InvariantCulture, out var owner) || owner != uid) continue;
            ownerMatched = true;
            if (parts.Length < 5) return 0;
            if (!Parse(parts[^1], out var bp)) continue;
            if (bp >= cost && cost > 0 && bp % cost == 0) return bp / cost;
            if (bp >= 0 && bp <= content.MaximumExtraRewards + 1) return Math.Max(0, bp - 1);
        }
        // Count numeric fields and delimiters only. Never log player values or raw requests.
        log.LogWarning("Solo raid selection: owner={Owner} numeric fields={Count} colons={Colons} dashes={Dashes} commas={Commas} other={Other}",
            ownerMatched, System.Text.RegularExpressions.Regex.Count(raw, "[0-9]+"), raw.Count(c => c == ':'),
            raw.Count(c => c == '-'), raw.Count(c => c == ','), raw.Count(c => !char.IsAsciiDigit(c) && !":-,_".Contains(c)));
        return null;
    }

    private JsonObject ReplyWithLobby(Account account, long now)
    {
        var desc = new JsonObject { ["ugi"] = CurrencyChanges.Project(account) };
        WriteLobby(desc, account, now);
        return Reply(now, desc);
    }

    private static GiantBossDeck[]? Decode(string? encoded)
    {
        if (encoded is null) return null;
        string raw;
        try { raw = Encoding.ASCII.GetString(Convert.FromBase64String(encoded)); }
        catch (FormatException) { return null; }
        if (raw.Length == 0) return [];

        var result = new List<GiantBossDeck>();
        foreach (var row in raw.Split(','))
        {
            var parts = row.Split(':');
            if (parts.Length != 4 || !Parse(parts[0], out var number) ||
                !Parse(parts[2], out var dealer) || !Parse(parts[3], out var buff)) return null;
            var members = parts[1].Length > 0 ? parts[1].Split('-') : [];
            var heroes = new int[members.Length];
            for (var i = 0; i < members.Length; i++)
                if (!Parse(members[i], out heroes[i])) return null;
            result.Add(new GiantBossDeck(number, heroes, dealer, buff));
        }
        return result.ToArray();
    }

    private static bool Parse(string raw, out int value) =>
        int.TryParse(raw, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value);
}
