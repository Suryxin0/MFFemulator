using MFFemulator.Game.Accounts;
using Microsoft.EntityFrameworkCore;

namespace MFFemulator.Infrastructure.Accounts;

public sealed partial class AccountAdministration
{
    public async Task<Account[]> ReadHeroStrengthCandidatesAsync(CancellationToken token)
    {
        await using var db = await contexts.CreateDbContextAsync(token);
        return await db.Accounts.AsNoTracking().AsSplitQuery().Include(account => account.Characters)
            .Include(account => account.Progress.Where(row => row.Name == PlayerProfile.NicknameFragment))
            .ToArrayAsync(token);
    }
}
