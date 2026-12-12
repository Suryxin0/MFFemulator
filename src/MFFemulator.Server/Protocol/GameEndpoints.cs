using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using MFFemulator.Infrastructure.Accounts;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Net.Http.Headers;

namespace MFFemulator.Server.Protocol;

public static class GameEndpoints
{
    public static void MapGameEndpoints(this WebApplication app)
    {
        app.MapPost("/NM/GetVersion", (StartupResponses responses, MffPacketCodec codec, TimeProvider clock) =>
            Results.Bytes(codec.WriteResponse(
                responses.GetVersion(clock.GetUtcNow().ToUnixTimeSeconds()).ToJsonString(), null, true),
                "application/octet-stream"));
        app.MapPost("/NM/PreLogin", PreLoginAsync);
        app.MapPost("/NM/FF", DispatchAsync);
    }

    private static async Task<IResult> PreLoginAsync(
        AccountAdministration accounts, StartupResponses responses, MffPacketCodec codec,
        TimeProvider clock, CancellationToken cancellationToken)
    {
        try
        {
            var session = await accounts.OpenSelectedGameSessionAsync(cancellationToken);
            var response = responses.PreLogin(session, clock.GetUtcNow().ToUnixTimeSeconds());
            return Results.Bytes(codec.WriteResponse(response.ToJsonString(), null, false), "application/octet-stream");
        }
        catch (InvalidOperationException)
        {
            return Results.Problem("请先在管理网页创建并选择账号。", statusCode: 503);
        }
    }

    private static async Task<IResult> DispatchAsync(
        HttpRequest request, AccountAdministration accounts, StartupResponses responses,
        MffPacketCodec codec, AccountResponses accountResponses, TimeProvider clock,
        ILoggerFactory loggers, CancellationToken cancellationToken)
    {
        try
        {
            var packet = await ReadBinaryPartAsync(request, cancellationToken);
            var frame = codec.ReadFrame(packet);
            var session = await accounts.ResolveGameSessionAsync(frame.SessionToken, cancellationToken);
            if (session is null && frame.SessionToken != MffPacketCodec.EmptySessionToken && frame.SessionToken.Length != 0)
            {
                return Results.StatusCode(401);
            }

            var decoded = codec.ReadRequest(frame, session?.PacketKey);
            var now = clock.GetUtcNow().ToUnixTimeSeconds();
            var logger = loggers.CreateLogger("MFFemulator.GameProtocol");
            logger.LogInformation("Game operation {Operation}, account {AccountId}", decoded.Operation, session?.Binding.AccountId);
            switch (decoded.Operation)
            {
                case "Login" or "Login2" or "SyncData" or "RenewData" or "AttendanceInfo" or "ViewEnhancedHeroRank" or "GetAchievementList" when session is not null:
                    var account = await accounts.LoadGameAccountAsync(session.Binding, cancellationToken);
                    if (account is null) return Results.StatusCode(401);
                    var login = accountResponses.Project(decoded.Operation, account, now);
                    return Results.Bytes(codec.WriteResponse(login.ToJsonString(), session.PacketKey,
                        decoded.Operation is "Login" or "Login2"),
                        "application/octet-stream");
                case "ChangeNMSCommonLog" when session is not null:
                    return Results.Bytes(codec.WriteResponse(responses.Copy(decoded.Operation, now).ToJsonString(),
                        session.PacketKey, false), "application/octet-stream");
                case "CheckAccount":
                    return Results.Bytes(codec.WriteResponse(responses.CheckAccount(now).ToJsonString(), null, false),
                        "application/octet-stream");
                case "IamAlive" when session is not null:
                    return Results.Bytes(codec.WriteResponse(responses.IamAlive(now).ToJsonString(), session.PacketKey, false),
                        "application/octet-stream");
                default:
                    // The client distinguishes game errors from HTTP transport failures.
                    // Keep unsupported operations explicit through its normal error callback.
                    var unsupported = new JsonObject
                    {
                        ["err"] = 1,
                        ["now"] = now,
                        ["desc"] = "unsupported local operation"
                    };
                    return Results.Bytes(codec.WriteResponse(unsupported.ToJsonString(), session?.PacketKey, false),
                        "application/octet-stream");
            }
        }
        catch (Exception error) when (error is InvalidDataException or CryptographicException
            or DecoderFallbackException or FormatException)
        {
            return Results.StatusCode(400);
        }
    }

    private static async Task<byte[]> ReadBinaryPartAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        if (!MediaTypeHeaderValue.TryParse(request.ContentType, out var contentType)
            || !contentType.MediaType.Equals("multipart/form-data", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("请求应为 multipart/form-data。");
        }
        var boundary = HeaderUtilities.RemoveQuotes(contentType.Boundary).Value;
        if (string.IsNullOrEmpty(boundary)) throw new InvalidDataException("请求缺少 multipart boundary。");
        var reader = new MultipartReader(boundary, request.Body);
        while (await reader.ReadNextSectionAsync(cancellationToken) is { } section)
        {
            if (ContentDispositionHeaderValue.TryParse(section.ContentDisposition, out var disposition)
                && HeaderUtilities.RemoveQuotes(disposition.Name).Value == "bin")
            {
                using var buffer = new MemoryStream();
                await section.Body.CopyToAsync(buffer, cancellationToken);
                return buffer.ToArray();
            }
        }
        throw new InvalidDataException("请求缺少 bin 部分。");
    }
}
