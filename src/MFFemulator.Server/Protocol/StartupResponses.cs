using System.Text;
using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;

namespace MFFemulator.Server.Protocol;

public sealed class StartupResponses
{
    private readonly JsonObject templates;

    public StartupResponses(string templatePath)
    {
        templates = JsonNode.Parse(File.ReadAllText(templatePath))!["responses"]!.AsObject();
    }

    public JsonObject PreLogin(GameSession session, long now)
    {
        var response = Copy("PreLogin", now);
        var desc = response["desc"]!.AsObject();
        desc["uID"] = session.Binding.AccountId;
        desc["sessID"] = session.Binding.Token + session.PacketKey[..8];
        desc["cID"] = session.ClientId + session.PacketKey[8..];
        desc["apkToken"] = session.ApkToken;
        desc["tek"] = session.TicketKey;
        desc["nick"] = Convert.ToBase64String(Encoding.UTF8.GetBytes($"Agent{session.Binding.AccountId}"));
        return response;
    }

    public JsonObject CheckAccount(long now) => Copy("CheckAccount", now);

    public JsonObject GetVersion(long now) => Copy("GetVersion", now);

    public JsonObject IamAlive(long now) => Copy("IamAlive", now);

    public JsonObject Login(string operation, long now) => Copy(operation, now);

    private JsonObject Copy(string operation, long now)
    {
        var response = templates[operation]!.DeepClone().AsObject();
        response["now"] = now;
        return response;
    }
}
