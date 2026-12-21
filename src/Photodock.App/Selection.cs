using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Data;

namespace Photodock.App;

internal static class Selection
{
    /// <summary>
    /// Adds the wanted items to the selection in runs: one by one, 5,000 items block the window for 6 seconds.
    /// <paramref name="shown"/> is every item in the order of the list.
    /// </summary>
    public static void SelectWhere<T>(this ListViewBase list, IReadOnlyList<T> shown, Func<T, bool> wanted)
    {
        var start = 0;
        for (var i = 0; i <= shown.Count; i++)
        {
            if (i < shown.Count && wanted(shown[i])) continue;
            if (i > start) list.SelectRange(new ItemIndexRange(start, (uint)(i - start)));
            start = i + 1;
        }
    }
}
