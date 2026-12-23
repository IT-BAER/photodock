using Microsoft.Data.Sqlite;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Photodock.Core.Catalog;
using Photodock.Device;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;

namespace Photodock.App;

/// <summary>What the user can do with photos, shared by the grid (one or many) and the full view (one).</summary>
internal static class PhotoActions
{
    private static readonly Dictionary<nint, IReadOnlyList<IStorageItem>> Sharing = [];
    private static int _dialogs;

    /// <summary>True while one of these dialogs is open, so page shortcuts such as Delete leave its text box alone.</summary>
    public static bool IsDialogOpen => _dialogs > 0;

    /// <param name="album">The album the photos are shown in, if any.</param>
    /// <param name="favorite">False where the page has its own heart button.</param>
    public static MenuFlyout Menu(IReadOnlyList<PhotoItem> items, XamlRoot root, Album? album, bool favorite, Action rename, Action delete)
    {
        var paths = items.Select(i => i.Path).ToList();
        var menu = new MenuFlyout();
        void Add(string key, string glyph, Action action)
        {
            var entry = new MenuFlyoutItem { Text = Strings.Get(key), Icon = new FontIcon { Glyph = glyph } };
            entry.Click += (_, _) => action();
            menu.Items.Add(entry);
        }

        // Favorites and albums list only photos in the catalog; a photo opened from "Dieser PC" may not be in it.
        var indexed = paths.All(App.Catalog.Covers);
        if (favorite && indexed)
        {
            var all = items.All(i => i.IsFavorite);
            Add(all ? "RemoveFavorite" : "AddFavorite", all ? "\uEB52" : "\uEB51", () => App.Save(() => App.Catalog.SetFavorite(paths, !all)));
        }
        var albums = new MenuFlyoutSubItem { Text = Strings.Get("AddToAlbum"), Icon = new FontIcon { Glyph = "\uE7AA" } };
        foreach (var a in App.Catalog.Albums)
        {
            var entry = new MenuFlyoutItem { Text = a.Name };
            entry.Click += (_, _) => App.Save(() => App.Catalog.AddToAlbum(a.Id, paths));
            albums.Items.Add(entry);
        }
        if (albums.Items.Count > 0) albums.Items.Add(new MenuFlyoutSeparator());
        var create = new MenuFlyoutItem { Text = Strings.Get("NewAlbum"), Icon = new FontIcon { Glyph = "\uE710" } };
        create.Click += async (_, _) =>
        {
            if (await CreateAlbumAsync(root) is { } created) App.Save(() => App.Catalog.AddToAlbum(created.Id, paths));
        };
        albums.Items.Add(create);
        if (indexed) menu.Items.Add(albums);
        if (album is not null) Add("RemoveFromAlbum", "\uE738", () => App.Save(() => App.Catalog.RemoveFromAlbum(album.Id, paths)));

        if (menu.Items.Count > 0) menu.Items.Add(new MenuFlyoutSeparator());
        Add("Copy", "\uE8C8", () => _ = CopyAsync(items, root));
        Add("Share", "\uE72D", () => _ = ShareAsync(items, root));
        if (items.Count == 1)
        {
            Add("Rename", "\uE8AC", rename);
            Add("ShowInExplorer", "\uE838", () => ShellFiles.ShowInExplorer(paths[0]));
            if (!items[0].IsVideo) Add("SetWallpaper", "\uE771", () => _ = SetWallpaperAsync(paths[0], root));
        }
        menu.Items.Add(new MenuFlyoutSeparator());
        Add("Delete", "\uE74D", delete);
        return menu;
    }

    public static Task CopyAsync(IReadOnlyList<PhotoItem> items, XamlRoot root) => TryAsync(root, async () =>
    {
        var data = new DataPackage { RequestedOperation = DataPackageOperation.Copy };
        data.SetStorageItems(await FilesAsync(items));
        Clipboard.SetContent(data);
        // Keeps the files on the clipboard after Photodock closes.
        Clipboard.Flush();
    });

    private static Task ShareAsync(IReadOnlyList<PhotoItem> items, XamlRoot root) => TryAsync(root, async () =>
    {
        var window = App.Window!.Handle;
        var files = await FilesAsync(items);
        if (!Sharing.ContainsKey(window))
            DataTransferManagerInterop.GetForWindow(window).DataRequested += (_, e) =>
            {
                var shared = Sharing[window];
                e.Request.Data.Properties.Title = shared.Count == 1 ? shared[0].Name : Strings.Format("ItemCount", shared.Count);
                e.Request.Data.SetStorageItems(shared);
            };
        Sharing[window] = files;
        DataTransferManagerInterop.ShowShareUIForWindow(window);
    });

    private static Task SetWallpaperAsync(string path, XamlRoot root) => TryAsync(root, () => Task.Run(() => ShellFiles.SetWallpaper(path)));

    /// <summary>Asks for a new name; returns the new path, or null when nothing was renamed.</summary>
    /// <param name="release">Called right before the file is moved, so a page can close it.</param>
    public static async Task<string?> RenameAsync(PhotoItem item, XamlRoot root, Action? release = null)
    {
        string? renamed = null;
        await PromptAsync(root, "Rename", Path.GetFileNameWithoutExtension(item.Name), name =>
        {
            release?.Invoke();
            try
            {
                var result = PhotoFile.Rename(item.Path, name);
                if (result.Problem != RenameProblem.None)
                    return Strings.Get(result.Problem == RenameProblem.Exists ? "NameExists" : "NameInvalid");
                renamed = result.Path;
                if (result.Path != item.Path) App.Save(() => App.Catalog.FileRenamed(item.Path, result.Path));
                return null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return e.Message;
            }
        });
        return renamed;
    }

    /// <summary>Asks, then moves the files to the recycle bin; returns the paths that are gone.</summary>
    public static async Task<IReadOnlyList<string>> DeleteAsync(IReadOnlyList<PhotoItem> items, XamlRoot root, Action? release = null)
    {
        var text = items.Count == 1 ? Strings.Format("DeleteOne", items[0].Name) : Strings.Format("DeleteMany", items.Count);
        if (!ShellFiles.WindowsAsksBeforeDelete() && !await ConfirmAsync(root, Strings.Get("DeleteTitle"), text, Strings.Get("Delete"))) return [];
        release?.Invoke();
        IReadOnlyList<string> gone = [];
        await TryAsync(root, async () => gone = await ShellFiles.RecycleAsync(items.Select(i => i.Path).ToList(), App.Window!.Handle));
        if (gone.Count > 0) App.Save(() => App.Catalog.FilesDeleted(gone));
        return gone;
    }

    /// <summary>After an interrupted import: names the copies that Windows left incomplete and offers to remove them.</summary>
    public static async Task OfferUnfinishedAsync(XamlRoot root, IReadOnlyList<long>? ids = null)
    {
        IReadOnlyList<(long Id, IReadOnlyList<string> Files)> imports;
        try
        {
            imports = await Task.Run(() => ids?.SelectMany(id => App.ImportedRecord.FindUnfinished(id)).ToList() ?? App.ImportedRecord.FindUnfinished());
        }
        catch (Exception)
        {
            return; // Asked again at the next start.
        }
        var files = imports.SelectMany(i => i.Files).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var remove = false;
        if (files.Count > 0)
        {
            while (IsDialogOpen) await Task.Delay(100);
            var names = string.Join('\n', files.Take(5).Select(Path.GetFileName)) + (files.Count > 5 ? "\n…" : "");
            remove = await ConfirmAsync(root, Strings.Get("UnfinishedTitle"), Strings.Format("UnfinishedText", files.Count, names), Strings.Get("MoveToRecycleBin"));
            if (remove)
            {
                IReadOnlyList<string> gone = [];
                await TryAsync(root, async () => gone = await ShellFiles.RecycleAsync(files, App.Window!.Handle));
                if (gone.Count > 0) App.Save(() => App.Catalog.FilesDeleted(gone));
            }
        }
        // Copies that could not be removed are named again at the next start.
        var ended = await Task.Run(() => imports.Where(i => !remove || !i.Files.Any(File.Exists)).ToList());
        foreach (var import in ended) App.Save(() => App.ImportedRecord.EndImport(import.Id));
    }

    public static async Task<Album?> CreateAlbumAsync(XamlRoot root)
    {
        Album? album = null;
        await PromptAsync(root, "NewAlbum", "", name => (album = App.Catalog.CreateAlbum(name)) is null ? Strings.Get("AlbumNameTaken") : null);
        return album;
    }

    public static Task RenameAlbumAsync(Album album, XamlRoot root) =>
        PromptAsync(root, "Rename", album.Name, name => App.Catalog.RenameAlbum(album.Id, name) ? null : Strings.Get("AlbumNameTaken"));

    public static async Task DeleteAlbumAsync(Album album, XamlRoot root)
    {
        if (await ConfirmAsync(root, Strings.Get("DeleteAlbum"), Strings.Format("DeleteAlbumText", album.Name, album.Count), Strings.Get("DeleteAlbum")))
            App.Save(() => App.Catalog.DeleteAlbum(album.Id));
    }

    private static async Task<IReadOnlyList<IStorageItem>> FilesAsync(IReadOnlyList<PhotoItem> items)
    {
        var files = new List<IStorageItem>();
        foreach (var item in items) files.Add(await Task.Run(() => StorageFile.GetFileFromPathAsync(item.Path).AsTask()));
        return files;
    }

    /// <summary>A name dialog that stays open while <paramref name="apply"/> returns an error text.</summary>
    private static async Task PromptAsync(XamlRoot root, string titleKey, string value, Func<string, string?> apply)
    {
        var box = new TextBox { Text = value };
        var error = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["SystemFillColorCriticalBrush"],
            Visibility = Visibility.Collapsed,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(box, Strings.Get("Name"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetLiveSetting(error, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Assertive);
        var dialog = Dialog(root, Strings.Get(titleKey), new StackPanel { Spacing = 8, Children = { box, error } }, Strings.Get("Ok"));
        dialog.PrimaryButtonClick += (_, e) =>
        {
            string? problem;
            try
            {
                problem = apply(box.Text);
            }
            catch (SqliteException ex)
            {
                problem = NotSaved(ex);
            }
            if (problem is null) return;
            e.Cancel = true;
            error.Text = problem;
            error.Visibility = Visibility.Visible;
        };
        dialog.Opened += (_, _) =>
        {
            box.Focus(FocusState.Programmatic);
            box.SelectAll();
        };
        await ShowAsync(dialog);
    }

    public static async Task<bool> ConfirmAsync(XamlRoot root, string title, string text, string action) =>
        await ShowAsync(Dialog(root, title, new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap }, action)) == ContentDialogResult.Primary;

    /// <summary>Shows what went wrong instead of throwing.</summary>
    public static async Task TryAsync(XamlRoot root, Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (Exception e)
        {
            var dialog = Dialog(root, Strings.Get("ActionFailed"), new TextBlock { Text = e.Message, TextWrapping = TextWrapping.Wrap }, null);
            await ShowAsync(dialog);
        }
    }

    public static async Task ShowNotSavedAsync(XamlRoot root, Exception e)
    {
        // Only one dialog can be open; the change may come from one.
        while (IsDialogOpen) await Task.Delay(100);
        await ShowAsync(Dialog(root, Strings.Get("ActionFailed"), new TextBlock { Text = NotSaved(e), TextWrapping = TextWrapping.Wrap }, null));
    }

    private static string NotSaved(Exception e) => Strings.Get("NotSaved") + "\n\n" + e.Message;

    public static ContentDialog Dialog(XamlRoot root, string title, UIElement content, string? primary) => new()
    {
        XamlRoot = root,
        Title = title,
        Content = content,
        PrimaryButtonText = primary ?? "",
        CloseButtonText = Strings.Get(primary is null ? "Close" : "Cancel"),
        DefaultButton = primary is null ? ContentDialogButton.Close : ContentDialogButton.Primary,
        Style = (Style)Application.Current.Resources["DefaultContentDialogStyle"],
    };

    public static async Task<ContentDialogResult> ShowAsync(ContentDialog dialog)
    {
        _dialogs++;
        try
        {
            return await dialog.ShowAsync();
        }
        finally
        {
            _dialogs--;
        }
    }
}
