using System.IO.Compression;

namespace Aetheris.CLI;

internal static class BgraPng
{
    public static void Write(Stream file, int width, int height, byte[] bgra, int stride)
    {
        file.Write([137, 80, 78, 71, 13, 10, 26, 10]);
        WriteChunk(file, "IHDR", BuildHeader(width, height));
        var scanlines = new byte[height * ((width * 4) + 1)];
        for (var y = 0; y < height; y++)
        {
            var target = y * ((width * 4) + 1) + 1;
            for (var x = 0; x < width; x++)
            {
                var source = y * stride + x * 4;
                scanlines[target + x * 4] = bgra[source + 2];
                scanlines[target + x * 4 + 1] = bgra[source + 1];
                scanlines[target + x * 4 + 2] = bgra[source];
                scanlines[target + x * 4 + 3] = bgra[source + 3];
            }
        }
        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionLevel.SmallestSize, leaveOpen: true)) zlib.Write(scanlines);
        WriteChunk(file, "IDAT", compressed.ToArray());
        WriteChunk(file, "IEND", []);
    }

    private static byte[] BuildHeader(int width, int height)
    {
        var data = new byte[13];
        WriteBigEndian(data, 0, width); WriteBigEndian(data, 4, height);
        data[8] = 8; data[9] = 6;
        return data;
    }

    private static void WriteChunk(Stream stream, string name, byte[] data)
    {
        var type = System.Text.Encoding.ASCII.GetBytes(name);
        var length = new byte[4]; WriteBigEndian(length, 0, data.Length); stream.Write(length); stream.Write(type); stream.Write(data);
        var checksumInput = type.Concat(data).ToArray();
        var crc = new byte[4]; WriteBigEndian(crc, 0, unchecked((int)Crc32(checksumInput))); stream.Write(crc);
    }

    private static void WriteBigEndian(byte[] target, int offset, int value)
    {
        target[offset] = (byte)(value >> 24); target[offset + 1] = (byte)(value >> 16); target[offset + 2] = (byte)(value >> 8); target[offset + 3] = (byte)value;
    }

    private static uint Crc32(byte[] bytes)
    {
        var crc = 0xffffffffu;
        foreach (var b in bytes) { crc ^= b; for (var bit = 0; bit < 8; bit++) crc = (crc >> 1) ^ ((crc & 1) == 0 ? 0u : 0xedb88320u); }
        return ~crc;
    }
}
