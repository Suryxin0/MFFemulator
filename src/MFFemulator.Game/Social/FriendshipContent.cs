using System.Text.Json;

namespace MFFemulator.Game.Social;

public sealed record FriendshipContent(string SourceVersion, string BundleSha256, int RecommendationLimit)
{
    public static FriendshipContent Load(string path) =>
        JsonSerializer.Deserialize<FriendshipContent>(File.ReadAllText(path), JsonSerializerOptions.Web)
        ?? throw new InvalidDataException("Friendship content is missing.");
}
