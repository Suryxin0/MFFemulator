using System.Text.Json;
using MFFemulator.Game.Inventory;

namespace MFFemulator.Game.Accounts;

public sealed record EventDiceGroup(int Id, int HeroStart, int VillainStart);

public sealed class EventDiceContent
{
    private sealed record Source(int SchemaVersion, string SourceVersion, string BundleSha256, EventDiceGroup[] Groups);
    private readonly IReadOnlyDictionary<int, EventDiceGroup> groups;

    private EventDiceContent(IReadOnlyDictionary<int, EventDiceGroup> groups) => this.groups = groups;

    public static EventDiceContent Load(string path, ItemIndexContent items)
    {
        using var input = File.OpenRead(path);
        var source = JsonSerializer.Deserialize<Source>(input, JsonSerializerOptions.Web);
        if (source is not { SchemaVersion: 1, Groups.Length: > 0 } ||
            source.SourceVersion != items.ClientVersion || source.BundleSha256 != items.Source.BundleSha256)
            throw new InvalidDataException("Event dice tables do not match the active content.");
        if (source.Groups.Any(group => group.Id <= 0 || group.HeroStart <= 0 || group.VillainStart <= 0) ||
            source.Groups.DistinctBy(group => group.Id).Count() != source.Groups.Length)
            throw new InvalidDataException("Event dice tables contain invalid or duplicate groups.");

        return new EventDiceContent(source.Groups.ToDictionary(group => group.Id));
    }

    public EventDiceGroup? Find(int id) => groups.GetValueOrDefault(id);
}
