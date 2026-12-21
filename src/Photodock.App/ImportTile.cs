using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Photodock.Device;

namespace Photodock.App;

/// <summary>One phone item in the import gallery, with its thumbnail loaded on demand.</summary>
public sealed partial class ImportTile(PhoneItem item, SemaphoreSlim thumbnailGate) : INotifyPropertyChanged
{
    private bool _loadStarted;

    public PhoneItem Item { get; } = item;
    public string Name => Item.Key.Name;
    public double Opacity => Item.IsNew ? 1.0 : 0.45;
    public Visibility VideoVisibility => Item.IsVideo ? Visibility.Visible : Visibility.Collapsed;
    public ImageSource? Thumbnail { get; private set; }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Screen readers read this for the grid item.</summary>
    public override string ToString() => Name;

    /// <summary>Loads the thumbnail once. MTP serves one request at a time, so loads share one gate.</summary>
    public async Task LoadThumbnailAsync()
    {
        if (_loadStarted || Item.Thumbnail is null) return;
        _loadStarted = true;
        await thumbnailGate.WaitAsync();
        try
        {
            using var stream = await Item.Thumbnail.OpenReadAsync();
            var bitmap = new BitmapImage { DecodePixelWidth = 320 };
            await bitmap.SetSourceAsync(stream);
            Thumbnail = bitmap;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Thumbnail)));
        }
        catch (Exception)
        {
            // A missing thumbnail leaves the tile blank; the file itself still imports.
        }
        finally
        {
            thumbnailGate.Release();
        }
    }
}

/// <summary>Tiles taken on one day, shown under a date header.</summary>
public sealed class TileGroup(string header, IEnumerable<ImportTile> tiles) : List<ImportTile>(tiles)
{
    public string Header { get; } = header;

    public override string ToString() => Header;
}
