using System.Buffers.Binary;
using System.IO.Compression;
using System.Runtime.InteropServices;

namespace MagOps.Infrastructure.Services;

/// <summary>
/// Geosoft V2 Float32 grids from RANGRID, GRIDFILT and MAGMAP. Values are stored
/// south to north, west to east. The in-memory missing value is NaN.
/// </summary>
public static class OasisGridValues
{
    private const float Dummy = -1e32f;
    private const int HeaderSize = 512, CompressedFloat = 0x404, MaxNodes = 12_000_000;

    public static OasisMapGrid Read(string grd, CancellationToken token = default)
        => Read(grd, token, out _);

    private static OasisMapGrid Read(string path, CancellationToken token, out byte[] header)
    {
        token.ThrowIfCancellationRequested();
        if (!BitConverter.IsLittleEndian) throw new PlatformNotSupportedException("GRD 读写需要小端环境。");
        using var file = File.OpenRead(path);
        byte[] bytes = new byte[HeaderSize];
        file.ReadExactly(bytes);
        header = bytes;
        int Integer(int offset) => BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(offset));
        double Number(int offset) => BinaryPrimitives.ReadDoubleLittleEndian(bytes.AsSpan(offset));
        int element = Integer(0), width = Integer(8), height = Integer(12);
        double cell = Number(20), x = Number(36), y = Number(44);
        if (element is not (4 or CompressedFloat) || Integer(4) != 2 || Integer(16) != 1 ||
            width < 2 || height < 2 || (long)width * height > MaxNodes ||
            !double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(cell) ||
            cell <= 0 || Number(28) != cell || Number(52) != 0 || Number(60) != 0 || Number(68) != 1)
            throw new InvalidDataException("仅支持未旋转、等距、未缩放的 Oasis 单精度格网，最多 1200 万格点。");

        var values = new float[width * height];
        if (element == CompressedFloat) ReadBlocks(file, width, height, values, token);
        else
        {
            for (int i = 0; i < values.Length; i += 16384)
            {
                token.ThrowIfCancellationRequested();
                file.ReadExactly(MemoryMarshal.AsBytes(values.AsSpan(i, Math.Min(16384, values.Length - i))));
            }
        }
        int count = 0;
        for (int i = 0; i < values.Length; i++)
        {
            if ((i & 16383) == 0) token.ThrowIfCancellationRequested();
            if (values[i] == Dummy) values[i] = float.NaN;
            else if (!float.IsFinite(values[i]) || values[i] < -1e30f)
                throw new InvalidDataException("格网包含无法识别的无效值。");
            else count++;
        }
        if (count < 2 || Integer(156) >= 0 && Integer(156) != count)
            throw new InvalidDataException("有效格点不足或与 GRD 头记录不符。");
        return new(width, height, x, y, cell, values);
    }

    // The installed engine uses a 64-bit offset table, then 32-bit frame lengths.
    // Accept only its observed wrapped zlib format; other compression types fail closed.
    private static void ReadBlocks(Stream file, int width, int height, float[] values, CancellationToken token)
    {
        using var reader = new BinaryReader(file, System.Text.Encoding.ASCII, leaveOpen: true);
        if (reader.ReadUInt32() != 0xF8E7D8C7 || reader.ReadInt32() != 2)
            throw new InvalidDataException("GRD 压缩类型不受支持。");
        int blocks = reader.ReadInt32(), rows = reader.ReadInt32();
        if (rows < 1 || rows > Math.Max(1, 16384 / width) || blocks != (height - 1) / rows + 1 ||
            blocks > 4096 || file.Length < 528 + 12 * blocks)
            throw new InvalidDataException("GRD 压缩块数量或尺寸无效。");
        long[] offsets = new long[blocks];
        int[] sizes = new int[blocks];
        for (int i = 0; i < blocks; i++) offsets[i] = reader.ReadInt64();
        for (int i = 0; i < blocks; i++) sizes[i] = reader.ReadInt32();

        int blockCells = width * rows;
        int largest = sizes.Max();
        if (largest <= 0 || largest > blockCells * 4 + 65536)
            throw new InvalidDataException("GRD 压缩块过大或为空。");
        byte[] buffer = new byte[largest];
        ReadOnlySpan<byte> prefix = [15, 14, 255, 254, 18, 52, 86, 120, 2, 0, 0, 0, 1, 0, 0, 0];
        for (int block = 0; block < blocks; block++)
        {
            token.ThrowIfCancellationRequested();
            int size = sizes[block];
            if (offsets[block] < 528 + 12 * blocks || size <= prefix.Length || size > buffer.Length ||
                offsets[block] > file.Length - size)
                throw new InvalidDataException("GRD 压缩块偏移或长度无效。");
            file.Position = offsets[block];
            file.ReadExactly(buffer.AsSpan(0, size));
            if (!buffer.AsSpan(0, prefix.Length).SequenceEqual(prefix))
                throw new InvalidDataException("GRD 压缩块类型不受支持。");
            int start = block * blockCells;
            using var input = new MemoryStream(buffer, prefix.Length, size - prefix.Length, writable: false);
            using var zlib = new ZLibStream(input, CompressionMode.Decompress);
            zlib.ReadExactly(MemoryMarshal.AsBytes(values.AsSpan(start, Math.Min(blockCells, values.Length - start))));
            if (zlib.ReadByte() != -1) throw new InvalidDataException("GRD 解压后的格点数不符。");
        }
    }

    /// <summary>Write a new uncompressed Float32 GRD. Existing blanks cannot be filled.</summary>
    public static void Write(string referenceGrd, string targetGrd, OasisMapGrid grid, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        string target = Path.GetFullPath(targetGrd);
        if (Path.Exists(target)) throw new IOException("派生格网需要新文件，不能覆盖已有格网。");
        var source = Read(referenceGrd, token, out var header);
        if (source.Width != grid.Width || source.Height != grid.Height || source.X != grid.X ||
            source.Y != grid.Y || source.Cell != grid.Cell || source.Values.Length != grid.Values.Length)
            throw new InvalidDataException("派生格网尺寸、原点与格距须与模板一致。");

        int count = 0;
        double mean = 0, m2 = 0;
        float min = float.PositiveInfinity, max = float.NegativeInfinity;
        // Reuse the private reference buffer. Never change the caller's grid.
        for (int i = 0; i < grid.Values.Length; i++)
        {
            if ((i & 16383) == 0) token.ThrowIfCancellationRequested();
            float value = grid.Values[i];
            if (float.IsNaN(value)) { source.Values[i] = Dummy; continue; }
            if (!float.IsFinite(value) || value < -1e30f || float.IsNaN(source.Values[i]))
                throw new InvalidDataException("派生格网含非法数值或填补了原始空白。");
            source.Values[i] = value;
            min = Math.Min(min, value);
            max = Math.Max(max, value);
            double delta = value - mean;
            mean += delta / ++count;
            m2 += delta * (value - mean);
        }
        if (count < 2) throw new InvalidDataException("派生格网有效格点不足。");
        BinaryPrimitives.WriteInt32LittleEndian(header, 4);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(156), count);
        BinaryPrimitives.WriteSingleLittleEndian(header.AsSpan(160), min);
        BinaryPrimitives.WriteSingleLittleEndian(header.AsSpan(164), max);
        BinaryPrimitives.WriteSingleLittleEndian(header.AsSpan(168), Dummy); // median not computed
        BinaryPrimitives.WriteSingleLittleEndian(header.AsSpan(172), (float)mean);
        BinaryPrimitives.WriteDoubleLittleEndian(header.AsSpan(176), m2 / (count - 1));

        string staging = target + "." + Guid.NewGuid().ToString("N") + ".part";
        try
        {
            using (var file = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                file.Write(header);
                for (int i = 0; i < source.Values.Length; i += 16384)
                {
                    token.ThrowIfCancellationRequested();
                    file.Write(MemoryMarshal.AsBytes(source.Values.AsSpan(i, Math.Min(16384, source.Values.Length - i))));
                }
            }
            token.ThrowIfCancellationRequested();
            File.Move(staging, target);
        }
        finally
        {
            if (File.Exists(staging)) File.Delete(staging);
        }
    }
}
