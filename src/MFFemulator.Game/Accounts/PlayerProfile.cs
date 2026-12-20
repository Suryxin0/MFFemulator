using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MFFemulator.Game.Accounts;

public static class PlayerProfile
{
    public const string NicknameFragment = "localPlayerNickname";

    public static string Nickname(Account account) => Nickname(account.Id,
        account.Progress.SingleOrDefault(row => row.Name == NicknameFragment)?.ValueJson);

    public static string Nickname(long accountId, string? savedNicknameJson) =>
        (savedNicknameJson is null ? null : JsonSerializer.Deserialize<string>(savedNicknameJson)) ?? $"Agent{accountId}";

    public static string EncodedNickname(Account account) => EncodeNickname(Nickname(account));

    public static string EncodedNickname(long accountId, string? savedNicknameJson) =>
        EncodeNickname(Nickname(accountId, savedNicknameJson));

    public static string EncodeNickname(string nickname) => Convert.ToBase64String(Encoding.UTF8.GetBytes(nickname));

    internal static void Rename(Account account, string nickname) =>
        AccountProgressFragments.Save(account, NicknameFragment, JsonValue.Create(nickname));
}
