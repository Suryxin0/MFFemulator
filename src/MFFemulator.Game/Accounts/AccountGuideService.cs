using System.Text.Json.Nodes;
using MFFemulator.Game.Characters;

namespace MFFemulator.Game.Accounts;

public sealed record TutorialProgress(long Now, JsonArray Completed, JsonObject Currency);
public sealed record GuidePopupProgress(long Now, string Field, JsonNode Value);

public sealed class AccountGuideService(IHeroGrowthAccountStore accounts, TutorialContent content)
{
    private const string Field = "tutorials";
    public const string GrowthMissionField = "growthMissionInfo";
    public const string TipPopupField = "guideTipPopUpList";
    public const string TipRewardField = "guideTipRewardList";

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

    public Task<GuidePopupProgress?> AcknowledgeGrowthMissionAsync(AccountSession session, JsonObject initial,
        CancellationToken cancellationToken) =>
        accounts.ExecuteGrowthAsync<GuidePopupProgress>(session, (account, _, now, _) =>
        {
            var progress = AccountProgressFragments.Read(account, GrowthMissionField)?.AsObject() ?? initial;
            if ((int?)progress["popUpCount"] is not > 0)
            {
                progress["popUpCount"] = 1;
                AccountProgressFragments.Save(account, GrowthMissionField, progress);
            }
            return Task.FromResult<GuidePopupProgress?>(new(now, GrowthMissionField, progress));
        }, cancellationToken);

    public Task<GuidePopupProgress?> AcknowledgeTipsAsync(AccountSession session, IReadOnlyList<int> ids,
        CancellationToken cancellationToken) =>
        accounts.ExecuteGrowthAsync<GuidePopupProgress>(session, (account, _, now, _) =>
        {
            var progress = AccountProgressFragments.Read(account, TipPopupField)?.AsArray() ?? new JsonArray();
            var seen = progress.Select(value => (int)value!).ToHashSet();
            var initialCount = progress.Count;
            foreach (var id in ids)
                if (seen.Add(id)) progress.Add(id);
            if (progress.Count != initialCount)
                AccountProgressFragments.Save(account, TipPopupField, progress);
            return Task.FromResult<GuidePopupProgress?>(new(now, TipPopupField, progress));
        }, cancellationToken);
}
