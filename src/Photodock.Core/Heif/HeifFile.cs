using System.Buffers.Binary;
using System.Text;

namespace Photodock.Core.Heif;

/// <summary>
/// The container of a HEIC photo (ISO/IEC 23008-12): finds the main picture, its tiles, its rotation, colours and Exif data.
/// Throws <see cref="NotSupportedException"/> when the file holds more than one plain photo, because a copy would lose the rest.
/// </summary>
internal sealed class HeifFile
{
    private sealed class Item
    {
        public string Type = "";
        public string ContentType = "";
        public bool InDataBox;
        public readonly List<(long Offset, long Length)> Extents = [];
        public readonly List<(string Type, int Start, int End)> Properties = [];
    }

    /// <summary>A property that a reader must know to show the picture correctly.</summary>
    private const string Unknown = "?";
    private const int MaxPixels = 210_000_000;
    private const int MaxExtents = 200_000;
    private const int MaxParameterSets = 64;

    private readonly byte[] _file;
    private readonly Dictionary<uint, Item> _items = [];
    private readonly List<(string Type, uint From, uint To)> _references = [];
    private (int Start, int End) _dataBox;
    private uint _primary;
    private int _extents;
    private long _read;

    /// <summary>The tiles of the picture in rows, each as the units of one HEVC picture.</summary>
    public IReadOnlyList<IReadOnlyList<ReadOnlyMemory<byte>>> Tiles { get; }
    public int Columns { get; } = 1;
    public int Rows { get; } = 1;

    /// <summary>Size before the rotation.</summary>
    public int Width { get; }
    public int Height { get; }

    /// <summary>Quarter turns to the left that make the picture upright.</summary>
    public int Turns { get; }

    public byte[]? ColourProfile { get; }
    public (int Primaries, int Transfer, int Matrix, bool FullRange)? Colours { get; }

    /// <summary>Exif data from the byte order mark on.</summary>
    public byte[]? Exif { get; }

    /// <summary>XMP metadata: title, rating, keywords and more.</summary>
    public byte[]? Xmp { get; }

    public HeifFile(byte[] file)
    {
        _file = file;
        // Samsung phones append data that is no box.
        var top = Boxes(0, file.Length, lenient: true).ToList();
        if (top.Count == 0 || top[0].Type != "ftyp") throw new InvalidDataException("Not a HEIC file.");
        if (top.Any(b => b.Type == "moov")) throw new NotSupportedException("Picture sequence.");
        var meta = top.FirstOrDefault(b => b.Type == "meta");
        if (meta.Type is null) throw new InvalidDataException("No picture.");
        ReadMeta(meta.Start + 4, meta.End);

        if (!_items.TryGetValue(_primary, out var primary)) throw new InvalidDataException("No picture.");
        RefuseOtherPictures();
        var parts = _references.Where(r => r.Type == "dimg" && r.From == _primary).Select(r => r.To).ToList();
        foreach (var (type, start, end) in primary.Properties.Concat(ColoursOfTiles(primary, parts)))
            switch (type)
            {
                case "ispe":
                    (Width, Height) = (checked((int)U32(start + 4)), checked((int)U32(start + 8)));
                    break;
                case "irot":
                    Turns = file[start] & 3;
                    break;
                case "colr" when Text(start) is "prof" or "rICC":
                    ColourProfile = file[(start + 4)..end];
                    break;
                case "colr" when Text(start) == "nclx":
                    Colours = (U16(start + 4), U16(start + 6), U16(start + 8), (file[start + 10] & 0x80) != 0);
                    break;
                case "imir" or "clap" or Unknown:
                    throw new NotSupportedException("Mirrored, cut or otherwise changed picture.");
            }

        if (primary.Type == "grid")
        {
            var grid = Content(primary);
            if (grid.Length < 8) throw new InvalidDataException("Tiles.");
            Rows = grid[2] + 1;
            Columns = grid[3] + 1;
            (Width, Height) = (grid[1] & 1) == 0
                ? (BinaryPrimitives.ReadUInt16BigEndian(grid.AsSpan(4)), BinaryPrimitives.ReadUInt16BigEndian(grid.AsSpan(6)))
                : (checked((int)BinaryPrimitives.ReadUInt32BigEndian(grid.AsSpan(4))), checked((int)BinaryPrimitives.ReadUInt32BigEndian(grid.AsSpan(8))));
            var tiles = parts.Select(p => _items.GetValueOrDefault(p)).ToList();
            // A small file could use one tile thousands of times to fill the memory.
            if (tiles.Count != Rows * Columns || parts.Distinct().Count() != parts.Count || tiles.Any(p => p?.Type != "hvc1")) throw new InvalidDataException("Tiles.");
            if (tiles.Any(p => p!.Properties.Any(q => q.Type is "irot" or "imir" or "clap" or Unknown))) throw new NotSupportedException("Turned tiles.");
            Tiles = tiles.Select(p => Units(p!)).ToList();
        }
        else if (primary.Type == "hvc1") Tiles = [Units(primary)];
        else throw new NotSupportedException($"Picture type {primary.Type}.");
        if (Width <= 0 || Height <= 0 || (long)Width * Height > MaxPixels) throw new NotSupportedException("Picture size.");

        if (Metadata("Exif") is { } exif) Exif = ReadExif(Content(exif)) ?? throw new NotSupportedException("Exif data.");
        if (Metadata("mime") is { } xmp) Xmp = xmp.ContentType == "application/rdf+xml" ? Content(xmp) : throw new NotSupportedException("Metadata.");
    }

    /// <summary>Some files describe the colours only at the tiles.</summary>
    private IEnumerable<(string Type, int Start, int End)> ColoursOfTiles(Item primary, List<uint> tiles)
    {
        List<(string Type, int Start, int End)> Colours(Item? item) => item?.Properties.Where(p => p.Type == "colr").ToList() ?? [];
        if (tiles.Count == 0 || Colours(primary).Count > 0) return [];
        var first = Colours(_items.GetValueOrDefault(tiles[0]));
        return tiles.All(t => Colours(_items.GetValueOrDefault(t)).SequenceEqual(first)) ? first : throw new NotSupportedException("Tiles with different colours.");
    }

    /// <summary>The metadata of the photo. What describes only a preview or a helper picture does not count.</summary>
    private Item? Metadata(string type)
    {
        var helpers = _references.Where(r => r.Type is "thmb" or "auxl").Select(r => r.From)
            .Concat(_references.Where(r => r.Type == "dimg" && _items.GetValueOrDefault(r.From)?.Type == "tmap").Select(r => r.To)).Where(i => i != _primary).ToHashSet();
        var targets = _references.Where(r => r.Type == "cdsc").ToLookup(r => r.From, r => r.To);
        var found = _items.Where(i => i.Value.Type == type && (!targets.Contains(i.Key) || !targets[i.Key].All(helpers.Contains))).Select(i => i.Value).ToList();
        return found.Count > 1 ? throw new NotSupportedException("Several metadata items.") : found.FirstOrDefault();
    }

    /// <summary>Another picture that is not a tile, a small preview, a brightness map or depth data: a second photo or transparency.</summary>
    private void RefuseOtherPictures()
    {
        var helpers = _references.Where(r => r.Type == "dimg").Select(r => r.To)
            .Concat(_references.Where(r => r.Type is "thmb" or "auxl").Select(r => r.From)).ToHashSet();
        if (HasSamsungPhoto(1, "DualShot_"u8) || HasSamsungPhoto(1, "SingleShot"u8) || HasSamsungPhoto(0x0A20, "FlipPhoto_"u8)) throw new NotSupportedException("Several pictures.");
        if (_items.Any(i => i.Key != _primary && i.Value.Type is not ("Exif" or "mime" or "tmap") && !helpers.Contains(i.Key)))
            throw new NotSupportedException("Several pictures.");
        if (_references.Any(r => r.Type == "auxl" && r.To == _primary && _items.GetValueOrDefault(r.From)?.Properties.Any(IsExtra) != true))
            throw new NotSupportedException("Transparent picture.");
    }

    /// <summary>Samsung phones append the photo without blur to a portrait photo: the kind of the entry, the length of its name and the name.</summary>
    private bool HasSamsungPhoto(ushort kind, ReadOnlySpan<byte> name)
    {
        for (int at = 0, next; (next = _file.AsSpan(at).IndexOf(name)) >= 0; at += next + 1)
            if (at + next >= 8 && _file.AsSpan(at + next - 8, 4).SequenceEqual((byte[])[0, 0, (byte)kind, (byte)(kind >> 8)])) return true;
        return false;
    }

    /// <summary>A helper picture that the visible photo does not need: brightness map, depth map or the cut-out shapes of an iPhone portrait.</summary>
    private bool IsExtra((string Type, int Start, int End) property)
    {
        if (property.Type != "auxC") return false;
        var kind = Encoding.ASCII.GetString(_file, property.Start, property.End - property.Start)[4..].Split('\0')[0];
        return kind.Contains("hdrgainmap", StringComparison.OrdinalIgnoreCase) || kind is "urn:mpeg:hevc:2015:auxid:2" or "urn:mpeg:mpegB:cicp:systems:auxiliary:depth"
            || (kind.StartsWith("urn:com:apple:photo:", StringComparison.Ordinal) && kind.EndsWith("matte", StringComparison.Ordinal));
    }

    private static byte[]? ReadExif(byte[] content)
    {
        if (content.Length < 12) return null;
        var start = 4L + BinaryPrimitives.ReadUInt32BigEndian(content);
        if (start > content.Length - 8) return null;
        var exif = content[(int)start..];
        if (exif.AsSpan().StartsWith("Exif\0\0"u8)) exif = exif[6..];
        return exif.AsSpan().StartsWith("II*\0"u8) || exif.AsSpan().StartsWith("MM\0*"u8) ? exif : null;
    }

    private List<ReadOnlyMemory<byte>> Units(Item item)
    {
        var config = item.Properties.FirstOrDefault(p => p.Type == "hvcC");
        if (config.Type is null) throw new InvalidDataException("Decoder settings are missing.");
        var units = new List<ReadOnlyMemory<byte>>();
        var at = config.Start + 23;
        if (at > config.End) throw new InvalidDataException("Decoder settings.");
        for (var arrays = _file[config.Start + 22]; arrays > 0; arrays--)
        {
            var count = U16(at + 1);
            at += 3;
            for (; count > 0; count--)
            {
                if (units.Count == MaxParameterSets) throw new InvalidDataException("Decoder settings.");
                var length = U16(at);
                at += 2;
                if (at + length > config.End) throw new InvalidDataException("Decoder settings.");
                units.Add(_file.AsMemory(at, length));
                at += length;
            }
        }
        var lengthSize = (_file[config.Start + 21] & 3) + 1;
        var data = Content(item);
        for (long next = 0; next < data.Length;)
        {
            if (next + lengthSize > data.Length) throw new InvalidDataException("Picture data.");
            long length = 0;
            for (var i = 0; i < lengthSize; i++) length = (length << 8) | data[next++];
            if (length > data.Length - next) throw new InvalidDataException("Picture data.");
            units.Add(data.AsMemory((int)next, (int)length));
            next += length;
        }
        return units;
    }

    private byte[] Content(Item item)
    {
        var (start, end) = item.InDataBox ? _dataBox : (0, _file.Length);
        using var content = new MemoryStream();
        foreach (var (offset, stored) in item.Extents)
        {
            var length = stored == 0 && item.Extents.Count == 1 ? end - start - offset : stored;
            if (offset < 0 || length < 0 || offset > end - start - length) throw new InvalidDataException("Data lies outside the file.");
            // Each byte of the file belongs to one item at most.
            if ((_read += length) > _file.Length) throw new InvalidDataException("Data is used several times.");
            content.Write(_file, (int)(start + offset), (int)length);
        }
        return content.ToArray();
    }

    private IEnumerable<(string Type, int Start, int End)> Boxes(int start, int end, bool lenient = false)
    {
        while (start + 8 <= end)
        {
            long size = U32(start);
            var header = 8;
            if (size == 1)
            {
                size = (long)U64(start + 8);
                header = 16;
            }
            else if (size == 0) size = end - start;
            if (size < header || size > end - start)
            {
                if (lenient) yield break;
                throw new InvalidDataException("Box size.");
            }
            yield return (Text(start + 4), start + header, start + (int)size);
            start += (int)size;
        }
    }

    private void ReadMeta(int start, int end)
    {
        foreach (var (type, from, to) in Boxes(start, end))
        {
            var version = from < to ? _file[from] : 0;
            switch (type)
            {
                case "pitm":
                    _primary = version == 0 ? (uint)U16(from + 4) : U32(from + 4);
                    break;
                case "idat":
                    _dataBox = (from, to);
                    break;
                case "iinf":
                    foreach (var (entry, at, stop) in Boxes(from + (version == 0 ? 6 : 8), to))
                    {
                        if (entry != "infe" || _file[at] < 2) continue;
                        var wide = _file[at] > 2;
                        var item = ItemOf(wide ? U32(at + 4) : (uint)U16(at + 4));
                        item.Type = Text(at + (wide ? 10 : 8));
                        // Name, content type and, only for compressed data, the kind of compression.
                        if (item.Type == "mime") item.ContentType = string.Join(' ', Encoding.UTF8.GetString(_file, at + (wide ? 14 : 12), stop - at - (wide ? 14 : 12)).Split('\0').Skip(1)).Trim();
                    }
                    break;
                case "iloc":
                    ReadLocations(from, to, version);
                    break;
                case "iref":
                    foreach (var (kind, at, stop) in Boxes(from + 4, to))
                    {
                        var width = version == 0 ? 2 : 4;
                        uint Id(int index) => version == 0 ? (uint)U16(index) : U32(index);
                        var count = U16(at + width);
                        if (at + width + 2 + count * width > stop) throw new InvalidDataException("References.");
                        for (var i = 0; i < count; i++) _references.Add((kind, Id(at), Id(at + width + 2 + i * width)));
                    }
                    break;
                case "iprp":
                    ReadProperties(from, to);
                    break;
            }
        }
    }

    private void ReadLocations(int at, int end, int version)
    {
        int offsetSize = _file[at + 4] >> 4, lengthSize = _file[at + 4] & 15, baseSize = _file[at + 5] >> 4, indexSize = version is 1 or 2 ? _file[at + 5] & 15 : 0;
        at += 6;
        long Number(int size)
        {
            long value = 0;
            for (; size > 0; size--) value = (value << 8) | _file[at++];
            return value;
        }
        for (var count = Number(version < 2 ? 2 : 4); count > 0; count--)
        {
            if (at >= end) throw new InvalidDataException("Table.");
            var item = ItemOf((uint)Number(version < 2 ? 2 : 4));
            if (version is 1 or 2)
            {
                var method = Number(2) & 15;
                if (method > 1) throw new NotSupportedException("Data of another item.");
                item.InDataBox = method == 1;
            }
            if (Number(2) != 0) throw new NotSupportedException("Data in another file.");
            var start = Number(baseSize);
            for (var extents = Number(2); extents > 0; extents--)
            {
                if (++_extents > MaxExtents) throw new InvalidDataException("Too many parts.");
                Number(indexSize);
                var offset = Number(offsetSize);
                item.Extents.Add((start + offset, Number(lengthSize)));
            }
        }
    }

    private void ReadProperties(int start, int end)
    {
        var boxes = Boxes(start, end).ToList();
        var properties = boxes.Where(b => b.Type == "ipco").SelectMany(b => Boxes(b.Start, b.End)).ToList();
        foreach (var (_, from, to) in boxes.Where(b => b.Type == "ipma"))
        {
            int version = _file[from], wide = _file[from + 3] & 1;
            var at = from + 8;
            for (var count = U32(from + 4); count > 0; count--)
            {
                if (at >= to) throw new InvalidDataException("Table.");
                var item = ItemOf(version < 1 ? (uint)U16(at) : U32(at));
                at += version < 1 ? 2 : 4;
                for (var links = _file[at++]; links > 0; links--)
                {
                    var index = wide != 0 ? U16(at) & 0x7FFF : _file[at] & 0x7F;
                    var essential = (_file[at] & 0x80) != 0;
                    at += wide != 0 ? 2 : 1;
                    if (index == 0) continue;
                    if (index > properties.Count) throw new InvalidDataException("Property.");
                    var property = properties[index - 1];
                    if (essential && property.Type is not ("hvcC" or "ispe" or "irot" or "imir" or "clap" or "colr" or "pixi" or "auxC" or "pasp"))
                        property = (Unknown, property.Start, property.End);
                    item.Properties.Add(property);
                }
            }
        }
    }

    private Item ItemOf(uint id)
    {
        if (!_items.TryGetValue(id, out var item)) _items[id] = item = new Item();
        return item;
    }

    private int U16(int at) => BinaryPrimitives.ReadUInt16BigEndian(_file.AsSpan(at));
    private uint U32(int at) => BinaryPrimitives.ReadUInt32BigEndian(_file.AsSpan(at));
    private ulong U64(int at) => BinaryPrimitives.ReadUInt64BigEndian(_file.AsSpan(at));
    private string Text(int at) => Encoding.ASCII.GetString(_file, at, 4);
}
