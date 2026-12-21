using Photodock.Core.Catalog;
using Windows.Storage;
using Windows.Storage.FileProperties;
using Windows.Storage.Streams;

namespace Photodock.Device;

/// <summary>Reads date taken and camera model through the Windows property system (the same data Explorer shows).</summary>
public sealed class ShellMetadataReader : IMetadataReader
{
    private const string DateTaken = "System.Photo.DateTaken";
    private const string DateEncoded = "System.Media.DateEncoded";
    private const string CameraModel = "System.Photo.CameraModel";

    public async Task<PhotoMetadata> ReadAsync(string path, CancellationToken ct)
    {
        var file = await StorageFile.GetFileFromPathAsync(path).AsTask(ct);
        var props = await file.Properties.RetrievePropertiesAsync([DateTaken, DateEncoded, CameraModel]).AsTask(ct);
        var date = props.TryGetValue(DateTaken, out var t) && t is DateTimeOffset taken ? taken
            : props.TryGetValue(DateEncoded, out var e) && e is DateTimeOffset encoded ? encoded
            : (DateTimeOffset?)null;
        var camera = props.TryGetValue(CameraModel, out var c) && c is string model && model.Trim() is { Length: > 0 } m ? m : null;
        return new PhotoMetadata(date?.LocalDateTime, camera);
    }
}

public static class ShellThumbnails
{
    /// <summary>
    /// The Windows thumbnail (shell cache, works for HEIC and video). For cloud-only files only an
    /// already cached thumbnail is returned, so scrolling never downloads a file; null when there is none.
    /// </summary>
    /// <remarks>Off the UI thread: opening a StorageFile can wait for another process and handle window messages meanwhile; during a layout pass WinUI then ends the app (0x8000FFFF).</remarks>
    public static Task<IRandomAccessStream?> GetAsync(string path, uint size) => Task.Run<IRandomAccessStream?>(async () =>
    {
        var cloudOnly = MediaFiles.IsCloudOnly(File.GetAttributes(path));
        var file = await StorageFile.GetFileFromPathAsync(path);
        var options = cloudOnly ? ThumbnailOptions.ReturnOnlyIfCached : ThumbnailOptions.UseCurrentScale;
        var thumb = await file.GetThumbnailAsync(ThumbnailMode.SingleItem, size, options);
        return thumb is { Size: > 0 } ? thumb : null;
    });
}
