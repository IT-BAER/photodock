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
            var cloudOnly = MediaFiles.IsCloudOnly(File.GetAttributes(path));
            using var stream = await ShellThumbnails.GetAsync(path, size, cloudOnly);
            if (stream is null || !Equals(image.Tag, path)) return;
            var bitmap = await DecodeAsync(stream);
            if (Equals(image.Tag, path)) Show(image, bitmap);
            else bitmap.Dispose();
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
        Show(image, null);
    }

    private static void Show(Image image, SoftwareBitmapSource? bitmap)
    {
        var shown = image.Source as SoftwareBitmapSource;
        image.Source = bitmap;
        shown?.Dispose();
    }

    /// <summary>
    /// The finished pixels. Not BitmapImage: with grid and filmstrip full of them, WinUI 3.3.0 closed the app
    /// after a photo was opened (0xC000027B, 0x8000FFFF).
    /// </summary>
    public static async Task<SoftwareBitmapSource> DecodeAsync(IRandomAccessStream stream)
    {
        var decoder = await BitmapDecoder.CreateAsync(stream);
        // Not disposed here: with a closed bitmap WinUI ended the app when the page came back to the screen.
        var pixels = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
            new BitmapTransform(), ExifOrientationMode.RespectExifOrientation, ColorManagementMode.ColorManageToSRgb);
        var source = new SoftwareBitmapSource();
        await source.SetBitmapAsync(pixels);
        return source;
    }
}
