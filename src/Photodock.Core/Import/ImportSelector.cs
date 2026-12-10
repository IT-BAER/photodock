namespace Photodock.Core.Import;

public static class ImportSelector
{
    /// <summary>Items on the device that Photodock has not imported from that device before, in device order.</summary>
    public static IReadOnlyList<ImportItemKey> SelectNew(IEnumerable<ImportItemKey> onDevice, ImportedRecord record, string deviceId) =>
        onDevice.Where(item => !record.Contains(deviceId, item)).ToList();

    /// <summary>Phone keys of the <paramref name="selected"/> items that Windows reports as <paramref name="imported"/>, in selection order.</summary>
    /// <remarks>Windows names imported items by their destination path, so the match uses size and date only.</remarks>
    public static IReadOnlyList<ImportItemKey> MatchImported(IEnumerable<ImportItemKey> selected, IEnumerable<ImportItemKey> imported)
    {
        var pending = imported.GroupBy(i => (i.SizeInBytes, i.Date.UtcTicks)).ToDictionary(g => g.Key, g => g.Count());
        var matched = new List<ImportItemKey>();
        foreach (var item in selected)
        {
            var key = (item.SizeInBytes, item.Date.UtcTicks);
            if (pending.TryGetValue(key, out var left) && left > 0)
            {
                pending[key] = left - 1;
                matched.Add(item);
            }
        }
        return matched;
    }
}
