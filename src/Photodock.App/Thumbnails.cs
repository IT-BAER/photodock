using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Photodock.Core.Catalog;
using Photodock.Device;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace Photodock.App;

/// <summary>Puts Windows shell thumbnails into recycled list containers; the bitmap lives only while its container shows the item.</summary>
internal static class Thumbnails
{
    private static readonly SemaphoreSlim Gate = new(4, 4);

    public static async Task LoadAsync(Image image, string path, uint size)
    {
        Clear(image);
        image.Tag = path;
        await Gate.WaitAsync();
        try
        {
            // Fast scrolling recycles the container before its turn comes; skip those.
            if (!Equals(image.Tag, path)) return;
            using var stream = await ShellThumbnails.GetAsync(path, size);
            if (stream is null || !Equals(image.Tag, path)) return;
            var bitmap = await DecodeAsync(stream);
            if (Equals(image.Tag, path)) image.Source = bitmap;
        }
        catch (Exception)
        {
            // Deleted file or no thumbnail: the tile stays blank.
        }
        finally
        {
            Gate.Release();
        }
    }

    public static void Clear(Image image)
    {
        image.Tag = null;
        image.Source = null;
    }

    /// <summary>
    /// The finished pixels. Never dispose the source or its pixels: WinUI copies them on its own thread, and a closed bitmap ends the app there (0x80000013).
    /// </summary>
    public static async Task<SoftwareBitmapSource> DecodeAsync(IRandomAccessStream stream)
    {
        // Off the UI thread for the same reason as ShellThumbnails.GetAsync.
        var pixels = await Task.Run(async () =>
        {
            var decoder = await BitmapDecoder.CreateAsync(stream);
            return await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
                new BitmapTransform(), ExifOrientationMode.RespectExifOrientation, ColorManagementMode.ColorManageToSRgb);
        });
        var source = new SoftwareBitmapSource();
        await source.SetBitmapAsync(pixels);
        return source;
    }
}
