using System.Text.Json;

namespace MFFemulator.Game.Accounts;

public sealed record TutorialContent(string SourceVersion, string BundleSha256, IReadOnlyDictionary<int, int> Tutorials)
{
    public static TutorialContent Load(string path, string sourceVersion, string bundleSha256)
    {
        var content = JsonSerializer.Deserialize<TutorialContent>(File.ReadAllText(path), JsonSerializerOptions.Web);
        if (content is null || content.SourceVersion != sourceVersion || content.BundleSha256 != bundleSha256 ||
            content.Tutorials is not { Count: > 0 } || content.Tutorials.Any(entry => entry.Key <= 0 || entry.Value < 0))
            throw new InvalidDataException("Tutorial content does not match the active client data.");
        return content;
    }
}
