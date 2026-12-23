using Photodock.Core.Heif;

namespace Photodock.Core.Import;

/// <summary>Replaces imported HEIC photos with JPEG files, which every program can open.</summary>
public static class HeicImport
{
    public static bool IsHeic(string path) => Path.GetExtension(path).ToLowerInvariant() is ".heic" or ".heif" or ".hif";

    /// <summary>The HEIC photos among the copies of an import, without those that the phone also saved as JPEG: a second JPEG would show the same shot twice.</summary>
    public static IReadOnlyList<string> WithoutJpeg(IReadOnlyList<string> copies)
    {
        var jpegs = copies.Where(c => Path.GetExtension(c).ToLowerInvariant() is ".jpg" or ".jpeg").Select(c => Path.ChangeExtension(c, null)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return [.. copies.Where(c => IsHeic(c) && !jpegs.Contains(Path.ChangeExtension(c, null)))];
    }

    /// <param name="progress">Number of photos that are done.</param>
    /// <returns>Number of photos that stay HEIC, because of a stop or because a JPEG cannot hold them.</returns>
    public static int Replace(IReadOnlyList<string> photos, string importFolder, ImportedRecord record, IProgress<int>? progress = null, CancellationToken ct = default)
    {
        if (photos.Count == 0) return 0;
        long? note = null;
        try
        {
            // After a crash the next start then finds the temporary file.
            note = record.BeginImport(importFolder, photos.Select(p => (Path.GetFileName(p), (ulong)new FileInfo(p).Length)));
        }
        catch (Exception)
        {
            // Without the note only a temporary file after a crash would stay unnoticed.
        }
        var kept = 0;
        for (var i = 0; i < photos.Count; i++)
        {
            if (ct.IsCancellationRequested)
            {
                kept += photos.Count - i;
                break;
            }
            try
            {
                Replace(photos[i], ct);
            }
            catch (Exception)
            {
                kept++;
            }
            progress?.Report(i + 1);
        }
        try
        {
            if (note is { } id) record.EndImport(id);
        }
        catch (Exception)
        {
            // The next start looks for temporary files and finds none.
        }
        return kept;
    }

    /// <summary>Writes the JPEG next to the photo. The photo is deleted only when the JPEG is complete on the disk under its final name.</summary>
    /// <returns>Path of the JPEG.</returns>
    public static string Replace(string photo, CancellationToken ct = default)
    {
        var folder = Path.GetDirectoryName(photo)!;
        var jpeg = HeicToJpeg.Convert(File.ReadAllBytes(photo), ct);
        var temp = Path.Combine(folder, $"~{Guid.NewGuid():N}{ImportedRecord.TemporaryExtension}");
        string target;
        try
        {
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                file.Write(jpeg);
                file.Flush(flushToDisk: true);
            }
            File.SetCreationTimeUtc(temp, File.GetCreationTimeUtc(photo));
            File.SetLastWriteTimeUtc(temp, File.GetLastWriteTimeUtc(photo));
            if (!File.ReadAllBytes(temp).AsSpan().SequenceEqual(jpeg)) throw new IOException("The JPEG was not written correctly.");
            target = PhoneFiles.FreePaths(folder, [Path.GetFileNameWithoutExtension(photo) + ".jpg"])[0];
            File.Move(temp, target);
        }
        catch
        {
            File.Delete(temp);
            throw;
        }
        try
        {
            ImportVerifier.FlushToDisk(target);
            File.Delete(photo);
        }
        catch
        {
            // Both files would show the same photo twice, and the HEIC is the one that is certainly complete.
            if (IsReadable(photo)) File.Delete(target);
            throw;
        }
        return target;
    }

    /// <summary>A network share can report a deleted file as present for a while, so only its content proves it.</summary>
    private static bool IsReadable(string path)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            file.CopyTo(Stream.Null);
            return file.Length > 0;
        }
        catch (Exception)
        {
            return false;
        }
    }
}
