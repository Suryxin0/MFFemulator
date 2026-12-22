using MFFemulator.Game.Accounts;

namespace MFFemulator.Server.Protocol;

internal sealed class GiantBossRoomHost(IConfiguration config, GiantBossRooms rooms,
    ILogger<GiantBossProudNetServer> roomLog, TimeProvider clock) : IHostedService, IAsyncDisposable
{
    private GiantBossProudNetServer? server;

    public Task StartAsync(CancellationToken token)
    {
        var enabled = config.GetValue("MFF:GiantBoss:Enabled", config["MFF:GiantBoss:Archive"] is { Length: > 0 });
        if (!enabled) return Task.CompletedTask;
        var port = config.GetValue("MFF:GiantBoss:Port", 10015);
        server = new GiantBossProudNetServer(roomLog, rooms.Observe, clock);
        server.Start(port, token);
        rooms.SetPort(server.Port);
        return Task.CompletedTask;
    }

    public Task RegisterAsync(Account account, CancellationToken token, string? ticket = null)
    {
        server?.Register(account, ticket);
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken token) => DisposeAsync().AsTask();

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref server, null) is not { } running) return;
        try
        {
            await running.DisposeAsync();
        }
        finally
        {
            rooms.SetPort(0);
        }
    }
}
