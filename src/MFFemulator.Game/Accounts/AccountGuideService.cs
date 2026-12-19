using System.Text.Json.Nodes;
using MFFemulator.Game.Characters;

namespace MFFemulator.Game.Accounts;

public sealed record TutorialProgress(long Now, JsonArray Completed, JsonObject Currency);

public sealed class AccountGuideService(IHeroGrowthAccountStore accounts, TutorialContent content)
{
    private const string Field = "tutorials";

    public static TutorialProgress Read(Account account, long now) =>
        new(now, AccountProgressFragments.Read(account, Field)?.AsArray() ?? new JsonArray(),
            CurrencyChanges.Project(account));

    public bool CanComplete(int id) => content.Tutorials.ContainsKey(id);

    public Task<TutorialProgress?> FinishAsync(AccountSession session, int id, CancellationToken cancellationToken) =>
        accounts.ExecuteGrowthAsync<TutorialProgress>(session, (account, _, now, _) =>
        {
            if (!CanComplete(id)) return Task.FromResult<TutorialProgress?>(null);
            var progress = Read(account, now);
            if (!progress.Completed.Any(x => (int?)x == id))
            {
                progress.Completed.Add(id);
                AccountProgressFragments.Save(account, Field, progress.Completed);
            }
            return Task.FromResult<TutorialProgress?>(progress);
        }, cancellationToken);
}
