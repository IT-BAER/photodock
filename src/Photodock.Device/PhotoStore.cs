using Photodock.Core.Editing;
using SkiaSharp;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Streams;

namespace Photodock.Device;

public enum PhotoFormat { Jpeg, Png, WebP }

/// <summary>A decoded photo (upright, sRGB) with the file data a saved copy keeps.</summary>
public sealed class LoadedPhoto(SKBitmap pixels, BitmapPropertySet metadata, bool animated) : IDisposable
{
    public SKBitmap Pixels { get; } = pixels;
    internal BitmapPropertySet Metadata { get; } = metadata;

    /// <summary>More than one frame; only the first is edited, so the file must not be overwritten.</summary>
    public bool Animated { get; } = animated;

    public void Dispose() => Pixels.Dispose();
}

/// <summary>Reads photos for the editor through Windows (including HEIC) and writes them.</summary>
public static class PhotoStore
{
    private const string DateTaken = "System.Photo.DateTaken";

    // Copied to a saved JPEG. Orientation is left out on purpose: the pixels are already upright.
    private static readonly string[] KeptMetadata =
    [
        DateTaken, "System.Photo.CameraManufacturer", "System.Photo.CameraModel", "System.Photo.FNumber", "System.Photo.ExposureTime",
        "System.Photo.ISOSpeed", "System.Photo.FocalLength", "System.Photo.LensModel",
        "System.GPS.LatitudeRef", "System.GPS.LatitudeNumerator", "System.GPS.LatitudeDenominator",
        "System.GPS.LongitudeRef", "System.GPS.LongitudeNumerator", "System.GPS.LongitudeDenominator",
        "System.GPS.AltitudeRef", "System.GPS.AltitudeNumerator", "System.GPS.AltitudeDenominator",
        "System.Title", "System.Author", "System.Comment", "System.Keywords", "System.Copyright", "System.Rating",
    ];

    public static PhotoFormat? FormatOf(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".jpg" or ".jpeg" => PhotoFormat.Jpeg,
        ".png" => PhotoFormat.Png,
        ".webp" => PhotoFormat.WebP,
        _ => null,
    };

    public static string ExtensionOf(PhotoFormat format) => format switch
    {
        PhotoFormat.Png => ".png",
        PhotoFormat.WebP => ".webp",
        _ => ".jpg",
    };

    /// <remarks>Off the UI thread for the same reason as <see cref="ShellThumbnails.GetAsync"/>.</remarks>
    public static Task<LoadedPhoto> LoadAsync(string path) => Task.Run(async () =>
    {
        var file = await StorageFile.GetFileFromPathAsync(path);
        using var stream = await file.OpenReadAsync();
        var decoder = await BitmapDecoder.CreateAsync(stream);
        var data = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, new BitmapTransform(),
            ExifOrientationMode.RespectExifOrientation, ColorManagementMode.ColorManageToSRgb);
        var bitmap = PhotoRenderer.NewBitmap((int)decoder.OrientedPixelWidth, (int)decoder.OrientedPixelHeight);
        data.DetachPixelData().CopyTo(bitmap.GetPixelSpan());

        var metadata = new BitmapPropertySet();
        foreach (var key in KeptMetadata)
        {
            try
            {
                foreach (var (name, value) in await decoder.BitmapProperties.GetPropertiesAsync([key])) metadata[name] = value;
            }
            catch (Exception)
            {
                // The format does not have this property.
            }
        }
        return new LoadedPhoto(bitmap, metadata, decoder.FrameCount > 1 && FormatOf(path) is not PhotoFormat.Jpeg);
    });

    /// <summary>The finished file in memory. Metadata is kept in JPEG only.</summary>
    public static async Task<byte[]> EncodeAsync(SKBitmap photo, PhotoFormat format, int quality, LoadedPhoto original)
    {
        if (format == PhotoFormat.WebP) return PhotoRenderer.EncodeWebP(photo, quality);

        using var stream = new InMemoryRandomAccessStream();
        var options = new BitmapPropertySet();
        if (format == PhotoFormat.Jpeg)
            options["ImageQuality"] = new BitmapTypedValue(quality / 100f, Windows.Foundation.PropertyType.Single);
        var encoder = await BitmapEncoder.CreateAsync(format == PhotoFormat.Jpeg ? BitmapEncoder.JpegEncoderId : BitmapEncoder.PngEncoderId, stream, options);
        using var opaque = format == PhotoFormat.Jpeg ? OnWhite(photo) : null;
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, format == PhotoFormat.Jpeg ? BitmapAlphaMode.Ignore : BitmapAlphaMode.Premultiplied,
            (uint)photo.Width, (uint)photo.Height, 96, 96, (opaque ?? photo).Bytes);
        if (format == PhotoFormat.Jpeg)
            foreach (var (name, value) in original.Metadata)
            {
                try
                {
                    await encoder.BitmapProperties.SetPropertiesAsync(new BitmapPropertySet { [name] = value });
                }
                catch (Exception)
                {
                    // One value the encoder refuses must not cost the user the photo.
                }
            }
        await encoder.FlushAsync();
        var bytes = new byte[stream.Size];
        stream.Seek(0);
        using var reader = new DataReader(stream);
        await reader.LoadAsync((uint)bytes.Length);
        reader.ReadBytes(bytes);
        return bytes;
    }

    /// <summary>Writes a new file; fails if the name is taken. <paramref name="taken"/> becomes the file date when the file itself cannot say when it was taken.</summary>
    public static async Task SaveNewAsync(string path, byte[] content, LoadedPhoto original, DateTime taken)
    {
        var temp = await WriteTempAsync(path, content, original, taken);
        await FinishAsync(temp, () => File.Move(temp, path, overwrite: false));
    }

    /// <summary>Writes a file the user picked in a save dialog, where Windows already asked about replacing.</summary>
    public static async Task ExportAsync(string path, byte[] content, LoadedPhoto original, DateTime taken)
    {
        var temp = await WriteTempAsync(path, content, original, taken);
        await FinishAsync(temp, () => File.Move(temp, path, overwrite: true));
    }

    /// <summary>
    /// Puts the content in place of the original, which goes to the recycle bin. The new file is complete on disk before
    /// the original is touched. False when Windows did not move the original (the user said no); it is unchanged then.
    /// </summary>
    public static async Task<bool> ReplaceAsync(string path, byte[] content, LoadedPhoto original, DateTime taken, nint owner)
    {
        var temp = await WriteTempAsync(path, content, original, taken);
        IReadOnlyList<string> gone = [];
        try
        {
            gone = await ShellFiles.RecycleAsync([path], owner);
        }
        finally
        {
            if (gone.Count == 0) File.Delete(temp);
        }
        if (gone.Count == 0) return false;
        try
        {
            File.Move(temp, path, overwrite: false);
        }
        catch (Exception e)
        {
            // The temporary file is the only edited version now, so it stays and the message names it.
            throw new IOException($"{e.Message} ({temp})", e);
        }
        return true;
    }

    private static async Task FinishAsync(string temp, Action move)
    {
        try
        {
            await Task.Run(move);
        }
        catch
        {
            File.Delete(temp);
            throw;
        }
    }

    private static async Task<string> WriteTempAsync(string target, byte[] content, LoadedPhoto original, DateTime taken)
    {
        // Same folder, so the final move is a rename; the extension keeps it out of the catalog.
        var temp = Path.Combine(Path.GetDirectoryName(target)!, $"~{Guid.NewGuid():N}.photodock");
        try
        {
            await using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16, FileOptions.WriteThrough | FileOptions.Asynchronous))
                await file.WriteAsync(content);
            // One second later than the original, so Windows makes a new thumbnail for a replaced file.
            if (FormatOf(target) != PhotoFormat.Jpeg || !original.Metadata.ContainsKey(DateTaken))
                File.SetLastWriteTime(temp, taken.AddSeconds(1));
            return temp;
        }
        catch
        {
            File.Delete(temp);
            throw;
        }
    }

    private static SKBitmap OnWhite(SKBitmap photo)
    {
        var result = PhotoRenderer.NewBitmap(photo.Width, photo.Height);
        using var canvas = new SKCanvas(result);
        canvas.Clear(SKColors.White);
        canvas.DrawBitmap(photo, 0, 0, new SKSamplingOptions(SKFilterMode.Nearest));
        canvas.Flush();
        return result;
    }
}
