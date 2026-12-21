namespace Photodock.Core.Import;

public static class ImportSelector
{
    /// <summary>Items on the device that Photodock has not imported from that device before, in device order.</summary>
    public static IReadOnlyList<ImportItemKey> SelectNew(IEnumerable<ImportItemKey> onDevice, ImportedRecord record, string deviceId) =>
        onDevice.Where(item => !record.Contains(deviceId, item)).ToList();

    /// <summary>Phone keys of the <paramref name="selected"/> items that Windows reports as <paramref name="imported"/>, in selection order.</summary>
    /// <remarks>Windows names imported items by their destination path and may rename a copy, so a name that fits nowhere is matched by
    /// size and date. A copy that then fits several items is not matched: none of them may count as imported by mistake.</remarks>
    public static IReadOnlyList<ImportItemKey> MatchImported(IEnumerable<ImportItemKey> selected, IEnumerable<ImportItemKey> imported)
    {
        var items = selected.ToList();
        var copies = imported.ToLookup(i => (i.SizeInBytes, i.Date.UtcTicks), i => Path.GetFileName(i.Name));
        var matched = new HashSet<int>();
        foreach (var group in Enumerable.Range(0, items.Count).GroupBy(i => (items[i].SizeInBytes, items[i].Date.UtcTicks)))
        {
            var names = copies[group.Key].ToList();
            var open = new List<int>();
            foreach (var i in group)
            {
                var at = names.FindIndex(n => n.Equals(items[i].Name, StringComparison.OrdinalIgnoreCase));
                if (at < 0) open.Add(i);
                else
                {
                    names.RemoveAt(at);
                    matched.Add(i);
                }
            }
            if (names.Count >= open.Count) matched.UnionWith(open);
        }
        return items.Where((_, i) => matched.Contains(i)).ToList();
    }
}
