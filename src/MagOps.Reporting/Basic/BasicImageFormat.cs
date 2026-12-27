using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;

namespace MagOps.Reporting;

// Keep the original file digest for source tracking. Some JPEGs extracted from Word have
// a short application trailer after EOI. Only the encoded image belongs in the new DOCX.
internal sealed record BasicImage(string Id, string Hash, byte[] Bytes, int Width, int Height, bool Png)
{
    internal const int MaxFileBytes = 100_000_000;
    private static readonly uint[] Crc = CreateCrcTable();

    internal static BasicImage Read(byte[] bytes)
    {
        int width, height;
        bool png = bytes.AsSpan().StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });
        if (png) (width, height) = ReadPng(bytes);
        else
        {
            (int w, int h, int end) = ReadJpeg(bytes);
            width = w;
            height = h;
            if (end != bytes.Length) bytes = bytes[..end];
        }
        var hash = Convert.ToHexString(SHA256.HashData(bytes));
        return new("pic" + hash[..32], hash, bytes, width, height, png);
    }

    private static InvalidDataException Bad() => new("请检查图件是否为完整的 PNG 或 JPEG 图片。");
    private static void CheckSize(int w, int h)
    {
        if (w < 1 || h < 1 || (long)w * h > 200_000_000)
            throw new InvalidDataException("图件尺寸无效或总像素超过 2 亿，请调整分辨率。");
    }

    private static (int Width, int Height, int End) ReadJpeg(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 10 || bytes[0] != 255 || bytes[1] != 216) throw Bad();
        int w = 0, h = 0;
        bool scan = false, pixels = false;
        for (int pos = 2; pos < bytes.Length;)
        {
            if (scan)
            {
                int toMarker = bytes[pos..].IndexOf((byte)255);
                if (toMarker < 0) throw Bad();
                if (toMarker > 0) pixels = true;
                pos += toMarker;
            }
            if (bytes[pos] != 255) throw Bad();
            while (pos < bytes.Length && bytes[pos] == 255) pos++;
            if (pos >= bytes.Length) throw Bad();
            int marker = bytes[pos++];
            if (scan && marker is 0 or >= 208 and <= 215) continue;
            if (marker == 217 && pixels && w > 0) return (w, h, pos);
            if (marker is 0 or 216 or 217 || pos + 2 > bytes.Length) throw Bad();
            int size = BinaryPrimitives.ReadUInt16BigEndian(bytes[pos..]);
            if (size < 2 || pos + size > bytes.Length) throw Bad();
            if (marker is 192 or 193 or 194)
            {
                if (size < 11 || w != 0) throw Bad();
                h = BinaryPrimitives.ReadUInt16BigEndian(bytes[(pos + 3)..]);
                w = BinaryPrimitives.ReadUInt16BigEndian(bytes[(pos + 5)..]);
                CheckSize(w, h);
            }
            scan = marker == 218;
            if (scan && (w == 0 || size < 8)) throw Bad();
            pos += size;
        }
        throw Bad();
    }

    private static uint[] CreateCrcTable()
    {
        var table = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            uint value = i;
            for (int j = 0; j < 8; j++) value = (value & 1) == 0 ? value >> 1 : value >> 1 ^ 0xedb88320;
            table[i] = value;
        }
        return table;
    }

    private static (int Width, int Height) ReadPng(ReadOnlySpan<byte> bytes)
    {
        int w = 0, h = 0, depth = 0, channels = 0;
        bool palette = false, indexed = false, interlaced = false;
        using var compressed = new MemoryStream();
        for (int p = 8; p <= bytes.Length - 12;)
        {
            int size = BinaryPrimitives.ReadInt32BigEndian(bytes[p..]);
            if (size < 0 || size > bytes.Length - p - 12) throw Bad();
            var kind = bytes.Slice(p + 4, 4);
            var payload = bytes.Slice(p + 8, size);
            uint crc = uint.MaxValue;
            foreach (byte b in bytes.Slice(p + 4, size + 4)) crc = (crc >> 8) ^ Crc[(crc ^ b) & 255];
            if (~crc != BinaryPrimitives.ReadUInt32BigEndian(bytes[(p + size + 8)..])) throw Bad();
            if (kind.SequenceEqual("IHDR"u8))
            {
                if (p != 8 || size != 13) throw Bad();
                w = BinaryPrimitives.ReadInt32BigEndian(payload);
                h = BinaryPrimitives.ReadInt32BigEndian(payload[4..]);
                CheckSize(w, h);
                depth = payload[8];
                indexed = payload[9] == 3;
                channels = payload[9] switch { 0 or 3 => 1, 2 => 3, 4 => 2, 6 => 4, _ => throw Bad() };
                if (depth is not (1 or 2 or 4 or 8 or 16) || indexed && depth == 16 || channels > 1 && depth < 8 ||
                    payload[10] != 0 || payload[11] != 0 || payload[12] > 1) throw Bad();
                interlaced = payload[12] == 1;
            }
            else if (w == 0) throw Bad();
            else if (kind.SequenceEqual("PLTE"u8)) palette = size is > 0 and <= 768 && size % 3 == 0;
            else if (kind.SequenceEqual("IDAT"u8)) compressed.Write(payload);
            else if (kind.SequenceEqual("IEND"u8))
            {
                if (size != 0 || compressed.Length < 6 || indexed && !palette || p + 12 != bytes.Length) throw Bad();
                compressed.Position = 0;
                using var pixels = new ZLibStream(compressed, CompressionMode.Decompress);
                byte[] buffer = new byte[8192];
                // A scanline contains one filter byte followed by a packed pixel row.
                void Pass(int left, int top, int dx, int dy)
                {
                    if (w <= left || h <= top) return;
                    long count = (w - left + dx - 1) / dx;
                    long length = (count * depth * channels + 7) / 8;
                    for (int row = top; row < h; row += dy)
                    {
                        if (pixels.ReadByte() is < 0 or > 4) throw Bad();
                        for (long done = 0; done < length; done += buffer.Length)
                            pixels.ReadExactly(buffer.AsSpan(0, (int)Math.Min(buffer.Length, length - done)));
                    }
                }
                if (!interlaced) Pass(0, 0, 1, 1);
                else
                {
                    Pass(0, 0, 8, 8); Pass(4, 0, 8, 8); Pass(0, 4, 4, 8); Pass(2, 0, 4, 4);
                    Pass(0, 2, 2, 4); Pass(1, 0, 2, 2); Pass(0, 1, 1, 2);
                }
                if (pixels.ReadByte() != -1) throw Bad();
                return (w, h);
            }
            p += size + 12;
        }
        throw Bad();
    }
}
