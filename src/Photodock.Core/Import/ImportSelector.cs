namespace Photodock.Core.Import;

public static class ImportSelector
{
    /// <summary>True when the photo, or a RAW file or video that belongs to it, was not imported from this device before, converted or not.</summary>
    /// <param name="parts">All files of one photo, the shown one first.</param>
    public static bool IsNew(IReadOnlyList<ImportItemKey> parts, ImportedRecord record, string deviceId) =>
        parts.Where((p, i) => i == 0 || PhoneFiles.IsMedia(p.Name)).Any(p => !record.Contains(deviceId, p) && !ConvertedCopy.OtherForms(p).Any(o => record.Contains(deviceId, o)));

    /// <summary>The <paramref name="photos"/> of which every file is complete among <paramref name="copies"/>.</summary>
    /// <param name="photos">All files of each photo.</param>
    /// <param name="copies">Files on disk with their size and last change. Windows gives a copy the date of the photo only when it is complete.</param>
    public static IReadOnlyList<IReadOnlyList<ImportItemKey>> Finished(IReadOnlyCollection<IReadOnlyList<ImportItemKey>> photos, IEnumerable<ImportItemKey> copies)
    {
        var done = MatchImported(photos.SelectMany(p => p), copies).ToHashSet();
        return photos.Where(p => p.All(done.Contains)).ToList();
    }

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
