using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media.Imaging;
using Photodock.Device;
using Windows.Storage.Streams;

namespace Photodock.App;

/// <summary>One phone item in the import gallery. Its picture is decoded only while the tile is in view.</summary>
public sealed partial class ImportTile(PhoneItem item, SemaphoreSlim thumbnailGate) : INotifyPropertyChanged
{
    private InMemoryRandomAccessStream? _encoded;
    private bool _inView;
    private bool _loading;
    private bool _failed;

    public PhoneItem Item { get; } = item;
    public string Name => Item.Key.Name;
    public double Opacity => Item.IsNew ? 1.0 : 0.45;
    public Visibility VideoVisibility => Item.IsVideo ? Visibility.Visible : Visibility.Collapsed;
    public SoftwareBitmapSource? Thumbnail { get; private set; }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Screen readers read this for the grid item.</summary>
    public override string ToString() => Name;

    /// <summary>The tile came into view. The phone is read once; MTP serves one request at a time, so loads share one gate.</summary>
    public async Task ShowThumbnailAsync()
    {
        _inView = true;
        if (_loading || _failed || Thumbnail is not null) return;
        _loading = true;
        await thumbnailGate.WaitAsync();
        try
        {
            if (!_inView) return;
            if (_encoded is null)
            {
                // Off the UI thread for the same reason as ShellThumbnails.GetAsync.
                _encoded = await Task.Run(async () =>
                {
                    using var stream = await Item.OpenThumbnailAsync();
                    if (stream is null) return null;
                    var copy = new InMemoryRandomAccessStream();
                    await RandomAccessStream.CopyAsync(stream, copy);
                    return copy;
                });
            }
            if (_encoded is null)
            {
                _failed = true;
                return;
            }
            _encoded.Seek(0);
            var bitmap = await Thumbnails.DecodeAsync(_encoded);
            if (_inView) SetThumbnail(bitmap);
        }
        catch (Exception)
        {
            // The tile stays blank; the file itself still imports. A failed read is tried again at the next view.
            _failed = _encoded is not null;
        }
        finally
        {
            _loading = false;
            thumbnailGate.Release();
        }
    }

    /// <summary>The tile left the view.</summary>
    public void HideThumbnail()
    {
        _inView = false;
        if (Thumbnail is not null) SetThumbnail(null);
    }

    private void SetThumbnail(SoftwareBitmapSource? bitmap)
    {
        Thumbnail = bitmap;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Thumbnail)));
    }
}

/// <summary>Tiles taken on one day, shown under a date header.</summary>
public sealed class TileGroup(string header, IEnumerable<ImportTile> tiles) : List<ImportTile>(tiles)
{
    public string Header { get; } = header;

    public override string ToString() => Header;
}
