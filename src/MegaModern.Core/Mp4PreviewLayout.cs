using System.Buffers.Binary;
using System.Text;

namespace MegaModern.Core;

// A preview-only view: present indexed, non-fragmented media as one final mdat.
// Setting its size to zero means "to EOF" without moving any indexed sample.
// The source/cache and the real download are never changed.
internal sealed record Mp4PreviewLayout(long MediaSizeOffset)
{
    public void Apply(long start, byte[] bytes)
    {
        var first = Math.Max(start, MediaSizeOffset);
        var end = Math.Min(start + bytes.Length, MediaSizeOffset + 4);
        if (first < end) bytes.AsSpan((int)(first - start), (int)(end - first)).Clear();
    }

    public static async Task<Mp4PreviewLayout?> CreateAsync(MegaRangeReader reader, CancellationToken ct)
    {
        if (!new[] { ".mp4", ".mov", ".m4v" }.Contains(Path.GetExtension(reader.FileName), StringComparer.OrdinalIgnoreCase)) return null;
        long offset = 0; var indexed = false; var mediaBeforeIndex = false;
        for (var count = 0; count < 64 && offset <= reader.Length - 16; count++)
        {
            var header = await reader.ReadAsync(offset, 16, ct);
            var type = Encoding.ASCII.GetString(header, 4, 4); var headerSize = 8;
            ulong size = Read32(header, 0);
            if (size == 1) { size = Read64(header, 8); headerSize = 16; }
            else if (size == 0) size = (ulong)(reader.Length - offset);
            if (size < (ulong)headerSize || size > (ulong)(reader.Length - offset)) return null;
            if (count == 0 && type is not ("ftyp" or "moov" or "mdat" or "wide" or "free" or "skip")) return null;
            if (type == "mdat")
            {
                if (indexed && !mediaBeforeIndex) return new(offset);
                mediaBeforeIndex = true;
            }
            if (type == "moov")
            {
                if (size > 12 * 1024 * 1024) return null;
                var first = offset / MegaRangeReader.BlockSize * MegaRangeReader.BlockSize;
                var ranges = new List<long>();
                for (var start = first; start < offset + (long)size; start += MegaRangeReader.BlockSize) ranges.Add(start);
                await Task.WhenAll(ranges.Select(start => reader.ReadAsync(start, (int)Math.Min(MegaRangeReader.BlockSize, reader.Length - start), ct)));
                if (mediaBeforeIndex) return null; // A tail moov must remain visible at its original location.
                var movie = new byte[(int)size];
                for (var copied = 0; copied < movie.Length;)
                {
                    var bytes = await reader.ReadAsync(offset + copied, Math.Min(MegaRangeReader.BlockSize, movie.Length - copied), ct);
                    bytes.CopyTo(movie, copied); copied += bytes.Length;
                }
                indexed = HasCompleteIndex(movie, headerSize, reader.Length);
                if (!indexed) return null;
            }
            offset += (long)size;
        }
        return null;
    }

    internal static bool HasCompleteIndex(byte[] movie, int headerSize, long fileLength)
    {
        try
        {
            var boxes = Boxes(movie, headerSize, movie.Length).ToArray();
            if (boxes.Any(box => box.Type == "mvex")) return false;
            var video = false;
            foreach (var track in boxes.Where(box => box.Type == "trak"))
            {
                var media = Boxes(movie, track.Data, track.End).FirstOrDefault(box => box.Type == "mdia");
                if (media.Size == 0) continue;
                var children = Boxes(movie, media.Data, media.End).ToArray();
                var handler = children.FirstOrDefault(box => box.Type == "hdlr");
                if (handler.Size == 0 || handler.End - handler.Data < 12) return false;
                var type = Encoding.ASCII.GetString(movie, handler.Data + 8, 4);
                if (type is not ("vide" or "soun")) continue;
                video |= type == "vide";
                var info = children.FirstOrDefault(box => box.Type == "minf");
                var table = info.Size > 0 ? Boxes(movie, info.Data, info.End).FirstOrDefault(box => box.Type == "stbl") : default;
                if (table.Size == 0) return false;
                var entries = Boxes(movie, table.Data, table.End).ToArray();
                if (!ValidEntries(movie, entries, "stts", 8) || !ValidEntries(movie, entries, "stsc", 12)) return false;
                var offsets = entries.FirstOrDefault(box => box.Type is "stco" or "co64");
                var width = offsets.Type == "co64" ? 8 : 4;
                if (!ValidEntries(movie, entries, offsets.Type ?? "stco", width)) return false;
                var count = Read32(movie, offsets.Data + 4);
                for (var i = 0; i < count; i++)
                {
                    var value = width == 8 ? Read64(movie, offsets.Data + 8 + i * width) : Read32(movie, offsets.Data + 8 + i * width);
                    if (value == 0 || value >= (ulong)fileLength) return false;
                }
                var sizes = entries.FirstOrDefault(box => box.Type == "stsz");
                if (sizes.Size == 0 || sizes.End - sizes.Data < 12 || Read32(movie, sizes.Data + 8) == 0) return false;
                if (Read32(movie, sizes.Data + 4) == 0 && Read32(movie, sizes.Data + 8) > (sizes.End - sizes.Data - 12) / 4) return false;
            }
            return video;
        }
        catch (Exception error) when (error is InvalidDataException or ArgumentException or OverflowException) { return false; }
    }
    private static bool ValidEntries(byte[] data, Box[] boxes, string type, int width)
    {
        var box = boxes.FirstOrDefault(box => box.Type == type);
        return box.Size > 0 && box.End - box.Data >= 8 && Read32(data, box.Data + 4) > 0 && Read32(data, box.Data + 4) <= (box.End - box.Data - 8) / width;
    }
    private readonly record struct Box(int Start, int Size, int Header, string Type)
    { public int Data => Start + Header; public int End => Start + Size; }
    private static IEnumerable<Box> Boxes(byte[] data, int start, int end)
    {
        while (start < end)
        {
            if (end - start < 8) throw new InvalidDataException();
            ulong size = Read32(data, start); var header = 8;
            if (size == 1) { if (end - start < 16) throw new InvalidDataException(); size = Read64(data, start + 8); header = 16; }
            else if (size == 0) size = (ulong)(end - start);
            if (size < (ulong)header || size > (ulong)(end - start)) throw new InvalidDataException();
            yield return new(start, (int)size, header, Encoding.ASCII.GetString(data, start + 4, 4)); start += (int)size;
        }
    }
    private static uint Read32(byte[] data, int offset) => BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(offset, 4));
    private static ulong Read64(byte[] data, int offset) => BinaryPrimitives.ReadUInt64BigEndian(data.AsSpan(offset, 8));
}
