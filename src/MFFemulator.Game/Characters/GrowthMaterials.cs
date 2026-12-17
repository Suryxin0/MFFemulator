using System.Text;
using MFFemulator.Game.Accounts;

namespace MFFemulator.Game.Characters;

internal static class GrowthMaterials
{
    internal static bool TryDecode(string? input, out string value)
    {
        value = "";
        if (input is null) return false;
        try { value = Encoding.ASCII.GetString(Convert.FromBase64String(input)); return true; }
        catch (FormatException) { return false; }
    }

    internal static bool TrySerials(string text, out long[] serials)
    {
        var values = text.Split(',');
        serials = new long[values.Length];
        for (var i = 0; i < values.Length; i++)
            if (!long.TryParse(values[i], out serials[i]) || serials[i] <= 0) return false;
        serials = serials.Distinct().ToArray();
        return true;
    }

    internal static List<(AccountItem Item, long Amount)>? SelectMaterials(Account account,
        IReadOnlyList<long> serials, IEnumerable<EquipmentMaterial> requirements)
    {
        var result = new List<(AccountItem, long)>();
        var bySerial = account.Items.ToDictionary(i => i.InstanceId);
        foreach (var batch in requirements.GroupBy(m => (m.Id, m.Type)))
        {
            var remaining = batch.Sum(m => m.Quantity);
            foreach (var serial in serials)
            {
                if (!bySerial.TryGetValue(serial, out var item) || item.ItemId != batch.Key.Id || item.ItemType != batch.Key.Type)
                    continue;
                var use = Math.Min(remaining, item.Quantity);
                if (use <= 0) continue;
                result.Add((item, use)); remaining -= use;
                if (remaining == 0) break;
            }
            if (remaining != 0) return null;
        }
        return result;
    }
}
