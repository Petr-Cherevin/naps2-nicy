using System.IO.Compression;

namespace NAPS2.Images;

internal static class JpegQuality
{
    // DQT values in JPEG zigzag order for standard IJG and NAPS2.Jpeg.Binaries 1.0.0.
    // 100 entries per encoder, ordered by quality 1..100, two or three 64-byte tables.
    private static readonly Lazy<byte[]> Tables = new(() =>
    {
        using var resource = typeof(JpegQuality).Assembly.GetManifestResourceStream("NAPS2.JpegTables.gz")!;
        using var gzip = new GZipStream(resource, CompressionMode.Decompress);
        using var buffer = new MemoryStream();
        gzip.CopyTo(buffer);
        return buffer.ToArray();
    });

    internal static int Estimate(Stream stream, Action<string> report)
    {
        var tables = ReadTables(stream);
        if (tables == null) return -1;
        var references = Tables.Value;
        int offset = tables.Length == 192 ? 12800 : 0;
        int stride = tables.Length == 192 ? 192 : 128;
        int best = -1, min = int.MaxValue;
        for (int q = 1; q <= 100; q++, offset += stride)
        {
            int distance = 0;
            for (int i = 0; i < tables.Length; i++)
                distance += Math.Abs(tables[i] - references[offset + i]);
            if (distance < min)
            {
                best = q;
                min = distance;
            }
        }
        // Reject unrelated custom tables instead of guessing at their compression.
        if (min > tables.Sum(v => (int)v) * 0.3) return -1;
        report($"JPEG: качество {best}, " + (min == 0 ? "совпадение таблиц" : "приблизительная оценка"));
        return best;
    }

    private static byte[]? ReadTables(Stream stream)
    {
        if (stream.ReadByte() != 255 || stream.ReadByte() != 216) return null;
        var tables = new SortedDictionary<int, byte[]>();
        using var reader = new BinaryReader(stream, System.Text.Encoding.ASCII, true);
        while (stream.ReadByte() == 255)
        {
            int marker = stream.ReadByte();
            while (marker == 255) marker = stream.ReadByte();
            if (marker == 218 || marker == 217) break;
            int length = stream.ReadByte() * 256 + stream.ReadByte() - 2;
            if (length < 0 || length > stream.Length - stream.Position) return null;
            if (marker != 219)
            {
                stream.Seek(length, SeekOrigin.Current);
                continue;
            }
            if (length % 65 != 0) return null;
            for (int pos = 0; pos < length; pos += 65)
            {
                int id = stream.ReadByte();
                if (id is < 0 or > 2) return null;
                tables[id] = reader.ReadBytes(64);
            }
        }
        return tables.Count == 0 ? null : tables.Values.SelectMany(x => x).ToArray();
    }
}
