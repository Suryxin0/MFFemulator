using MFFemulator.Game.Accounts;

namespace MFFemulator.Game.Story;

public interface IStoryAccountStore
{
    Task<T?> ExecuteStoryAsync<T>(AccountSession session,
        Func<Account, IStoryRunStore, long, CancellationToken, Task<T?>> operation,
        CancellationToken cancellationToken = default) where T : class;
}

public interface IStoryRunStore
{
    Task<StoryRun?> FindAsync(string gameKey, CancellationToken cancellationToken = default);
    Task<StoryRun?> FindStartAsync(string requestKey, CancellationToken cancellationToken = default);
    void Add(StoryRun run, string? requestKey);
}

public sealed class StoryRun
{
    public long AccountId { get; set; }
    public int Generation { get; set; }
    public required string GameKey { get; set; }
    public int StageId { get; set; }
    // One run's original JSON, including unknown fields and both wire receipts.
    public required string ValueJson { get; set; }
}

public sealed class StoryStartReceipt
{
    public long AccountId { get; set; }
    public int Generation { get; set; }
    public required string RequestKey { get; set; }
    public required string GameKey { get; set; }
}
