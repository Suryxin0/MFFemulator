using MFFemulator.Game.Accounts;
using MFFemulator.Game.Story;
using MFFemulator.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace MFFemulator.Infrastructure.Accounts;

internal sealed class StoryRunStore(GameDbContext db, AccountSession session) : IStoryRunStore
{
    public Task<StoryRun?> FindAsync(string gameKey, CancellationToken cancellationToken = default) =>
        db.StoryRuns.SingleOrDefaultAsync(x => x.AccountId == session.AccountId
            && x.Generation == session.Generation && x.GameKey == gameKey, cancellationToken);

    public Task<StoryRun?> FindStartAsync(string requestKey, CancellationToken cancellationToken = default) =>
        (from receipt in db.StoryStarts
         join run in db.StoryRuns
             on new { receipt.AccountId, receipt.Generation, receipt.GameKey }
             equals new { run.AccountId, run.Generation, run.GameKey }
         where receipt.AccountId == session.AccountId && receipt.Generation == session.Generation
             && receipt.RequestKey == requestKey
         select run).SingleOrDefaultAsync(cancellationToken);

    public void Add(StoryRun run, string? requestKey)
    {
        run.AccountId = session.AccountId;
        run.Generation = session.Generation;
        db.StoryRuns.Add(run);
        if (requestKey is not null)
            db.StoryStarts.Add(new StoryStartReceipt { AccountId = session.AccountId,
                Generation = session.Generation, RequestKey = requestKey, GameKey = run.GameKey });
    }
}
