using System.Text.Json;
using MFFemulator.Game.Accounts;

namespace MFFemulator.Infrastructure.Content;

public static class StarterTemplateLoader
{
    public static AccountTemplate Load(string path)
    {
        using var stream = File.OpenRead(path);
        var template = JsonSerializer.Deserialize<AccountTemplate>(stream, JsonSerializerOptions.Web)
            ?? throw new InvalidDataException("新号模板为空。");
        if (string.IsNullOrWhiteSpace(template.Id)
            || template.Characters.Count == 0
            || template.Characters.Select(x => x.CharacterId).Distinct().Count() != template.Characters.Count
            || template.Items.Select(x => x.InstanceId).Distinct().Count() != template.Items.Count
            || template.Balances.Select(x => x.Resource).Distinct().Count() != template.Balances.Count
            || template.Progress.Select(x => x.Name).Distinct().Count() != template.Progress.Count)
        {
            throw new InvalidDataException("新号模板缺少身份、角色或包含重复条目。");
        }
        foreach (var fragment in template.Characters.Select(x => x.DetailsJson)
            .Concat(template.Items.Select(x => x.DetailsJson)).Concat(template.Progress.Select(x => x.ValueJson)))
        {
            using var document = JsonDocument.Parse(fragment);
        }
        return template;
    }
}
