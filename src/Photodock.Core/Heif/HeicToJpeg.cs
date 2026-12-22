using System.Buffers.Binary;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using SkiaSharp;

namespace Photodock.Core.Heif;

/// <summary>Turns a HEIC photo into a JPEG file with the same Exif data and colour profile.</summary>
public static class HeicToJpeg
{
    private const int Quality = 95;

    // The mean difference of the finished JPEG to the decoded photo; far above what quality 95 loses, even with much noise.
    private const double MaxDifference = 8;

    /// <summary>The JPEG was decoded again and compared with the photo.</summary>
    /// <exception cref="NotSupportedException">The photo has parts that Photodock cannot read or a JPEG cannot hold.</exception>
    public static byte[] Convert(byte[] heic, CancellationToken ct = default)
    {
        var file = new HeifFile(heic);
        using var photo = Decode(file, out var primaries, ct);
        ct.ThrowIfCancellationRequested();
        // A photo without a profile that uses the colours of modern phone screens: a JPEG without a profile would look pale.
        using var space = file.ColourProfile is null && primaries == 12 ? SKColorSpace.CreateRgb(SKColorSpaceTransferFn.Srgb, SKColorSpaceXyz.DisplayP3) : null;
        using var plain = photo.PeekPixels();
        using var pixels = space is null ? plain : plain.WithColorSpace(space);
        using var encoded = pixels.Encode(new SKJpegEncoderOptions(Quality, SKJpegEncoderDownsample.Downsample420, SKJpegEncoderAlphaOption.Ignore))
            ?? throw new InvalidOperationException("JPEG encoder failed.");
        var jpeg = AddMetadata(encoded.AsSpan(), file.Exif is { } exif ? UprightExif(exif, photo.Width, photo.Height) : null, file.Xmp is { } xmp ? PlainXmp(xmp, file.Turns != 0) : null, file.ColourProfile);
        ct.ThrowIfCancellationRequested();
        Verify(jpeg, photo);
        return jpeg;
    }

    /// <summary>The photo, upright, in its own colour space.</summary>
    internal static SKBitmap Decode(HeifFile file, out int primaries, CancellationToken ct = default)
    {
        byte[][]? planes = null;
        int tileWidth = 0, tileHeight = 0;
        (int Primaries, int Transfer, int Matrix, bool FullRange) colours = default;
        var halfWidth = (file.Width + 1) / 2;
        var halfHeight = (file.Height + 1) / 2;
        var setup = new Lock();
        var tileLimit = file.Tiles.Count == 1 ? file.Width * (long)file.Height + (1 << 22) : 1 << 24;
        try
        {
            Parallel.For(0, file.Tiles.Count, new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = Environment.ProcessorCount }, index =>
            {
                var tile = HevcPicture.Decode(file.Tiles[index], tileLimit);
                var s = tile.Sequence;
                int width = s.Width - s.CropLeft - s.CropRight, height = s.Height - s.CropTop - s.CropBottom;
                lock (setup)
                {
                    if (planes is null)
                    {
                        (tileWidth, tileHeight) = (width, height);
                        var covered = (long)tileWidth * file.Columns >= file.Width && (long)tileHeight * file.Rows >= file.Height;
                        // Only the last row and column may stick out.
                        if (!covered || (long)tileWidth * (file.Columns - 1) >= file.Width || (long)tileHeight * (file.Rows - 1) >= file.Height
                            || (file.Tiles.Count > 1 && ((tileWidth | tileHeight) & 1) != 0)) throw new InvalidDataException("Tile size.");
                        colours = ColoursOf(file.Colours, s);
                        planes = tile.Planes.Length == 1 ? [new byte[file.Width * file.Height]]
                            : [new byte[file.Width * file.Height], new byte[halfWidth * halfHeight], new byte[halfWidth * halfHeight]];
                    }
                    else if (width != tileWidth || height != tileHeight || tile.Planes.Length != planes.Length) throw new InvalidDataException("Tile size.");
                }
                int left = index % file.Columns * tileWidth, top = index / file.Columns * tileHeight;
                for (var p = 0; p < planes.Length; p++)
                {
                    var sub = p == 0 ? 0 : 1;
                    Copy(tile.Planes[p], s.CropLeft >> sub, s.CropTop >> sub, (p == 0 ? s.BitDepthLuma : s.BitDepthChroma) - 8,
                        planes[p], p == 0 ? file.Width : halfWidth, p == 0 ? file.Height : halfHeight, left >> sub, top >> sub, (width + sub) >> sub, (height + sub) >> sub);
                }
            });
        }
        catch (AggregateException e)
        {
            throw e.InnerExceptions[0];
        }
        primaries = colours.Primaries;
        return ToBitmap(planes!, file.Width, file.Height, file.Turns, colours.Matrix, colours.FullRange, ct);
    }

    /// <summary>The file has priority; what it leaves open (2) comes from the picture data.</summary>
    private static (int Primaries, int Transfer, int Matrix, bool FullRange) ColoursOf((int Primaries, int Transfer, int Matrix, bool FullRange)? file, SequenceParameters s)
    {
        static int Known(int? first, int second) => first is { } value and not 2 ? value : second;
        var primaries = Known(file?.Primaries, s.Primaries);
        var transfer = Known(file?.Transfer, s.Transfer);
        if (transfer is not (1 or 2 or 6 or 13) || primaries is not (1 or 2 or 5 or 6 or 12)) throw new NotSupportedException("HDR picture.");
        // Without a matrix Windows itself shows large and small files differently.
        var matrix = Known(file?.Matrix, s.Matrix);
        if (matrix == 2) throw new NotSupportedException("Colour matrix is unknown.");
        return (primaries, transfer, matrix, file?.FullRange ?? s.FullRange ?? throw new NotSupportedException("Colour range is unknown."));
    }

    private static void Copy(Plane source, int sourceLeft, int sourceTop, int shift, byte[] target, int stride, int rows, int left, int top, int width, int height)
    {
        width = Math.Min(width, stride - left);
        height = Math.Min(height, rows - top);
        var round = shift == 0 ? 0 : 1 << (shift - 1);
        for (var y = 0; y < height; y++)
        {
            var from = source.Samples.AsSpan((sourceTop + y) * source.Width + sourceLeft, width);
            var to = target.AsSpan((top + y) * stride + left, width);
            for (var x = 0; x < to.Length; x++) to[x] = (byte)Math.Min(255, (from[x] + round) >> shift);
        }
    }

    /// <remarks>Each colour value is repeated for its 2 x 2 pixels, and the JPEG encoder averages the same pixels again, so no colour detail is lost.</remarks>
    private static SKBitmap ToBitmap(byte[][] planes, int width, int height, int turns, int matrix, bool fullRange, CancellationToken ct)
    {
        var (kr, kb) = matrix switch
        {
            1 => (0.2126, 0.0722),
            5 or 6 => (0.299, 0.114),
            _ => throw new NotSupportedException("Colour matrix."),
        };
        const int bits = 16;
        int Fixed(double value) => (int)Math.Round(value * (1 << bits));
        var gain = fullRange ? 1.0 : 255.0 / 219;
        var chromaGain = fullRange ? 1.0 : 255.0 / 224;
        int luma = Fixed(gain), black = fullRange ? 0 : 16;
        int crToR = Fixed(2 * (1 - kr) * chromaGain), cbToB = Fixed(2 * (1 - kb) * chromaGain);
        int crToG = Fixed(2 * (1 - kr) * kr / (1 - kr - kb) * chromaGain), cbToG = Fixed(2 * (1 - kb) * kb / (1 - kr - kb) * chromaGain);

        var turned = (turns & 1) != 0;
        var bitmap = new SKBitmap(new SKImageInfo(turned ? height : width, turned ? width : height, SKColorType.Bgra8888, SKAlphaType.Opaque));
        try
        {
            var address = bitmap.GetPixels();
            var size = bitmap.ByteCount;
            var stride = bitmap.Width;
            var (start, step, next) = turns switch
            {
                0 => (0, 1, stride),
                1 => ((width - 1) * stride, -stride, 1),
                2 => (width * height - 1, -1, -stride),
                _ => (height - 1, stride, -1),
            };
            Parallel.For(0, height, new ParallelOptions { CancellationToken = ct }, y =>
            {
                Span<uint> pixels;
                unsafe
                {
                    pixels = new Span<uint>((void*)address, size / 4);
                }
                var row = planes[0].AsSpan(y * width, width);
                var half = y / 2 * ((width + 1) / 2);
                var target = start + y * next;
                for (var x = 0; x < row.Length; x++, target += step)
                {
                    var value = (row[x] - black) * luma + (1 << (bits - 1));
                    int cb = 0, cr = 0;
                    if (planes.Length > 1) (cb, cr) = (planes[1][half + x / 2] - 128, planes[2][half + x / 2] - 128);
                    var r = Math.Clamp((value + crToR * cr) >> bits, 0, 255);
                    var g = Math.Clamp((value - cbToG * cb - crToG * cr) >> bits, 0, 255);
                    var b = Math.Clamp((value + cbToB * cb) >> bits, 0, 255);
                    pixels[target] = 0xFF000000 | (uint)r << 16 | (uint)g << 8 | (uint)b;
                }
            });
            return bitmap;
        }
        catch
        {
            bitmap.Dispose();
            throw;
        }
    }

    /// <summary>The pixels are already upright, and the size may have changed sides. The small preview goes, because it is not turned.</summary>
    internal static byte[] UprightExif(byte[] exif, int width, int height)
    {
        var data = (byte[])exif.Clone();
        var little = data[0] == 'I';
        int U16(int at) => little ? BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(at)) : BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(at));
        uint U32(int at) => little ? BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(at)) : BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(at));
        void Write(int at, uint value, bool wide)
        {
            if (wide && little) BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(at), value);
            else if (wide) BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(at), value);
            else if (little) BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(at), (ushort)value);
            else BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(at), (ushort)value);
        }

        void Visit(uint offset, bool main)
        {
            var at = checked((int)offset);
            var count = U16(at);
            at += 2;
            for (var i = 0; i < count; i++, at += 12)
            {
                var wide = U16(at + 2) == 4;
                switch (U16(at))
                {
                    case 0x0112 when main:
                        Write(at + 8, 1, wide);
                        break;
                    case 0xA002 when !main:
                        Write(at + 8, (uint)width, wide);
                        break;
                    case 0xA003 when !main:
                        Write(at + 8, (uint)height, wide);
                        break;
                    case 0x8769 when main:
                        Visit(U32(at + 8), false);
                        break;
                }
            }
            if (main) Write(at, 0, true);
        }
        Visit(U32(4), true);
        return data;
    }

    /// <summary>XMP metadata without the entries that describe the HEIC file: its rotation, motion video and brightness map.</summary>
    /// <returns>Null when nothing else is left.</returns>
    internal static byte[]? PlainXmp(byte[] xmp, bool turned)
    {
        const string rdf = "http://www.w3.org/1999/02/22-rdf-syntax-ns#";
        const string regions = "http://www.metadataworkinggroup.com/schemas/regions/";
        string[] ofTheFile =
        [
            "http://ns.google.com/photos/1.0/camera/", "http://ns.google.com/photos/1.0/container/", "http://ns.adobe.com/hdr-gain-map/", "http://ns.adobe.com/hdrgm/", "http://ns.apple.com/HDRGainMap/",
            "http://ns.apple.com/pixeldatainfo/", "http://ns.adobe.com/xmp/note/",
        ];
        bool IsOfTheFile(XName name) => ofTheFile.Any(n => name.NamespaceName.StartsWith(n, StringComparison.OrdinalIgnoreCase))
            || name == XName.Get("Orientation", "http://ns.adobe.com/tiff/1.0/");
        XElement root;
        try
        {
            // The reader refuses document types, so entities cannot blow up the text.
            using var reader = XmlReader.Create(new StringReader(Encoding.UTF8.GetString(xmp).Trim('\uFEFF', '\0', ' ', '\r', '\n', '\t')));
            root = XDocument.Load(reader).Root!;
        }
        catch (XmlException e)
        {
            throw new NotSupportedException("Metadata.", e);
        }
        var descriptions = root.DescendantsAndSelf(XName.Get("RDF", rdf)).Elements(XName.Get("Description", rdf)).ToList();
        if (descriptions.Count == 0 && root.Descendants().Any(e => !e.HasElements && e.Name.LocalName != "RDF")) throw new NotSupportedException("Metadata.");
        var names = root.DescendantsAndSelf().SelectMany(e => e.Attributes().Select(a => a.Name).Prepend(e.Name)).ToList();
        if (names.Any(n => n.NamespaceName.StartsWith("http://ns.google.com/photos/1.0/depthmap/") || n.NamespaceName.StartsWith("http://ns.google.com/photos/dd/")))
            throw new NotSupportedException("Depth data.");
        // The areas of faces belong to the picture before it is turned.
        if (turned && names.Contains(XName.Get("Name", regions))) throw new NotSupportedException("Named faces in a turned photo.");
        if (turned) descriptions.Elements(XName.Get("Regions", regions)).Remove();
        descriptions.Attributes().Where(a => !a.IsNamespaceDeclaration && IsOfTheFile(a.Name)).Remove();
        descriptions.Elements().Where(e => IsOfTheFile(e.Name)).Remove();
        if (!descriptions.Any(d => d.HasElements || d.Attributes().Any(a => !a.IsNamespaceDeclaration && a.Name != XName.Get("about", rdf)))) return null;
        return Encoding.UTF8.GetBytes($"<?xpacket begin=\"\uFEFF\" id=\"W5M0MpCehiHzreSzNTczkc9d\"?>{root.ToString(SaveOptions.DisableFormatting)}<?xpacket end=\"w\"?>");
    }

    private static byte[] AddMetadata(ReadOnlySpan<byte> jpeg, byte[]? exif, byte[]? xmp, byte[]? profile)
    {
        const int maxSegment = 65533;
        var header = "Exif\0\0"u8;
        var xmpHeader = "http://ns.adobe.com/xap/1.0/\0"u8;
        if (exif?.Length + header.Length > maxSegment || xmp?.Length + xmpHeader.Length > maxSegment) throw new NotSupportedException("Metadata is too large for a JPEG.");
        using var output = new MemoryStream(jpeg.Length + (exif?.Length ?? 0) + (xmp?.Length ?? 0) + (profile?.Length ?? 0) + 256);
        void Segment(byte marker, ReadOnlySpan<byte> title, ReadOnlySpan<byte> content)
        {
            var length = title.Length + content.Length + 2;
            output.Write([0xFF, marker, (byte)(length >> 8), (byte)length]);
            output.Write(title);
            output.Write(content);
        }
        output.Write(jpeg[..2]);
        if (exif is not null) Segment(0xE1, header, exif);
        if (xmp is not null) Segment(0xE1, xmpHeader, xmp);
        if (profile is not null)
        {
            const int part = 65000;
            var parts = (profile.Length + part - 1) / part;
            if (parts > 255) throw new NotSupportedException("Colour profile is too large for a JPEG.");
            for (var i = 0; i < parts; i++)
                Segment(0xE2, [.. "ICC_PROFILE\0"u8, (byte)(i + 1), (byte)parts], profile.AsSpan(i * part, Math.Min(part, profile.Length - i * part)));
        }
        output.Write(jpeg[2..]);
        return output.ToArray();
    }

    private static void Verify(byte[] jpeg, SKBitmap photo)
    {
        using var again = new SKBitmap(photo.Info);
        using var data = SKData.CreateCopy(jpeg);
        using var codec = SKCodec.Create(data) ?? throw new InvalidDataException("The new JPEG cannot be read.");
        if (codec.Info.Width != photo.Width || codec.Info.Height != photo.Height || codec.GetPixels(photo.Info, again.GetPixels()) != SKCodecResult.Success)
            throw new InvalidDataException("The new JPEG cannot be read.");
        var a = photo.GetPixelSpan();
        var b = again.GetPixelSpan();
        long difference = 0, count = 0;
        // A prime step reaches all colours and columns.
        for (var i = 0; i < a.Length; i += 37, count++) difference += Math.Abs(a[i] - b[i]);
        if (difference > MaxDifference * count) throw new InvalidDataException("The new JPEG differs from the photo.");
    }
}
