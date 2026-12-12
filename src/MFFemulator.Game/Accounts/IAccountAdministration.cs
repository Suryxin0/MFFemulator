namespace MFFemulator.Game.Accounts;

public sealed record AccountSummary(
    long Id, string Label, string TemplateId, long CreatedAt, int Generation,
    int CharacterCount, int ItemCount, bool IsSelected);

public sealed record AccountSession(string Token, long AccountId, int Generation);

public sealed record GameSession(
    AccountSession Binding, string PacketKey, string ClientId, string ApkToken, string TicketKey);

public interface IAccountAdministration
{
    Task<IReadOnlyList<AccountSummary>> ListAsync(CancellationToken cancellationToken = default);
    Task<long> CreateAsync(string label, CancellationToken cancellationToken = default);
    Task RenameAsync(long accountId, string label, CancellationToken cancellationToken = default);
    Task SelectAsync(long accountId, CancellationToken cancellationToken = default);
    Task<string> ResetAsync(long accountId, CancellationToken cancellationToken = default);
}
