using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Photodock.Core.Catalog;
using Photodock.Device;

namespace Photodock.App;

/// <summary>Puts Windows shell thumbnails into recycled list containers; the bitmap lives only while its container shows the item.</summary>
internal static class Thumbnails
{
    private static readonly SemaphoreSlim Gate = new(4, 4);

    public static async Task LoadAsync(Image image, string path, uint size)
    {
        image.Tag = path;
        image.Source = null;
        await Gate.WaitAsync();
        try
        {
            // Fast scrolling recycles the container before its turn comes; skip those.
            if (!Equals(image.Tag, path)) return;
            var cloudOnly = MediaFiles.IsCloudOnly(File.GetAttributes(path));
            using var stream = await ShellThumbnails.GetAsync(path, size, cloudOnly);
            if (stream is null || !Equals(image.Tag, path)) return;
            var bitmap = new BitmapImage();
            await bitmap.SetSourceAsync(stream);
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
}
