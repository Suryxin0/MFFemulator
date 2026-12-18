using System.Text.Json.Nodes;
using MFFemulator.Game.Accounts;
using MFFemulator.Game.Characters;
using MFFemulator.Infrastructure.Accounts;

namespace MFFemulator.Server.Protocol;

internal sealed class SharedInventoryDispatcher(AccountAdministration accounts, Iso8Service iso8, UruService uru,
    UruContent uruItems, ArtifactService artifacts, SpecialEquipmentService special, ComicCardService cards, SwordService swords)
{
    private enum Owner { Iso8, Uru, Artifact, Special, Card, Sword }

    public async Task<JsonObject?> ExecuteAsync(AccountSession session, string operation,
        IReadOnlyDictionary<string, string> parameters, Iso8InventoryAction action, CancellationToken cancellationToken)
    {
        var account = await accounts.LoadGameAccountAsync(session, cancellationToken);
        if (account is null) return null;
        var serials = action switch
        {
            SetIso8Lock x => new[] { x.Serial },
            SellIso8 x => x.Quantities.Keys.ToArray(),
            ConvertIso8 x => x.Serials,
            _ => [],
        };
        var items = account.Items.ToDictionary(x => x.InstanceId);
        var owners = serials.Select(serial => items.TryGetValue(serial, out var item) ? Classify(item, action) : null)
            .Distinct().ToArray();
        var fingerprint = MutationFingerprint.For(parameters);
        if (owners is [Owner owner])
            return await ExecuteOwner(owner, session, operation, parameters, fingerprint, action, cancellationToken);

        // Consumed ISNs cannot be classified. Each domain checks its existing
        // receipt before touching inventory, so this order also handles replay.
        // Keep the existing behavior when a request has no single known owner.
        foreach (var candidate in Enum.GetValues<Owner>())
        {
            if (await ExecuteOwner(candidate, session, operation, parameters, fingerprint, action, cancellationToken) is { } reply)
                return reply;
        }
        return null;
    }

    private Owner? Classify(AccountItem item, Iso8InventoryAction action) => item.ItemType switch
    {
        var type when Iso8Service.IsIso8(type) => Owner.Iso8,
        304 or 319 when action is SellIso8 => Owner.Iso8,
        var type when action is not ConvertIso8 && uruItems.Items.TryGetValue(item.ItemId, out var definition) &&
            definition.Type == type => Owner.Uru,
        ArtifactService.ItemType => Owner.Artifact,
        SpecialEquipmentService.InventoryType => Owner.Special,
        9 when action is SellIso8 => Owner.Special,
        ComicCardService.ItemType => Owner.Card,
        SwordService.BlankType or SwordService.ItemType => Owner.Sword,
        SwordService.GrowthType when action is SellIso8 => Owner.Sword,
        _ => null,
    };

    private Task<JsonObject?> ExecuteOwner(Owner owner, AccountSession session, string operation,
        IReadOnlyDictionary<string, string> parameters, string fingerprint, Iso8InventoryAction action,
        CancellationToken token) => owner switch
    {
        Owner.Iso8 => iso8.ChangeInventoryAsync(session, operation, parameters, action, token),
        Owner.Uru => action switch
        {
            SetIso8Lock x => uru.SetLockAsync(session, operation, parameters, x.Serial, x.Locked, token),
            SellIso8 x => uru.SellAsync(session, operation, parameters, x.Quantities, token),
            _ => Task.FromResult<JsonObject?>(null),
        },
        Owner.Artifact => action switch
        {
            SetIso8Lock x => artifacts.SetLockAsync(session, operation, parameters, x.Serial, x.Locked, token),
            SellIso8 x => artifacts.SellAsync(session, operation, parameters, x.Quantities, token),
            ConvertIso8 x => artifacts.ConvertAsync(session, operation, parameters, x.Serials, token),
            _ => Task.FromResult<JsonObject?>(null),
        },
        Owner.Special => special.ExecuteAsync(session, operation, fingerprint, action switch
        {
            SetIso8Lock x => new LockSpecialGear(x.Serial, x.Locked),
            SellIso8 x => new SellSpecialGear(x.Quantities),
            ConvertIso8 x => new ConvertSpecialGear(x.Serials),
            _ => throw new ArgumentOutOfRangeException(nameof(action)),
        }, token),
        Owner.Card => cards.ExecuteAsync(session, operation, fingerprint, action switch
        {
            SetIso8Lock x => new LockComicCard(x.Serial, x.Locked),
            SellIso8 x => new SellComicCards(x.Quantities),
            ConvertIso8 x => new ConvertComicCards(x.Serials),
            _ => throw new ArgumentOutOfRangeException(nameof(action)),
        }, token),
        Owner.Sword => swords.ExecuteAsync(session, operation, fingerprint, action switch
        {
            SetIso8Lock x => new LockSword(x.Serial, x.Locked),
            SellIso8 x => new SellSwords(x.Quantities),
            ConvertIso8 x => new ConvertSwordMaterials(x.Serials),
            _ => throw new ArgumentOutOfRangeException(nameof(action)),
        }, token),
        _ => throw new ArgumentOutOfRangeException(nameof(owner)),
    };
}
