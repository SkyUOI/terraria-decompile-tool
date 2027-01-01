// Extracts XNA Effect payloads (compiled D3D9 fx_2_0 effects) from Terraria's
// Content directory. All desktop platforms ship PixelShader, TileShader and
// ScreenShader as XNB EffectReader assets (LZX-compressed on Linux/macOS FNA);
// this module unpacks them using the managed LZX decoder ported from MonoGame
// (via TConvert, itself derived from libmspack). Bare .cso byte code is also
// accepted by the downstream shader disassembler for completeness.

using System.Buffers.Binary;
using System.Text;

namespace TerrariaDecompileTool.Core;

public static class XnbShaderExtractor
{
    private const int HeaderSize = 14;

    /// <summary>
    /// Extracts the Effect payload from an XNB file. Returns the raw effect
    /// binary (signature 0xBCF00BCF followed by FX9 shader passes) or null when
    /// the XNB does not contain an Effect asset.
    /// </summary>
    public static byte[]? TryExtractEffect(string xnbPath, List<string>? warnings = null)
    {
        byte[]? result = TryExtractEffect(xnbPath, out string? error);
        if (result == null && warnings != null && error != null)
            warnings.Add(error);
        return result;
    }

    /// <summary>Extracts the Effect payload and reports a single thread-safe error string on failure.</summary>
    public static byte[]? TryExtractEffect(string xnbPath, out string? error)
    {
        error = null;
        var warnings = new List<string>();
        byte[]? result = TryExtractEffectCore(xnbPath, warnings);
        if (result == null)
            error = warnings.Count > 0 ? warnings[0] : $"Not an Effect asset: {Path.GetFileName(xnbPath)}.";
        return result;
    }

    private static byte[]? TryExtractEffectCore(string xnbPath, List<string>? warnings)
    {
        try
        {
            byte[] file = File.ReadAllBytes(xnbPath);
            if (file.Length < HeaderSize
                || file[0] != 'X' || file[1] != 'N' || file[2] != 'B')
            {
                return null;
            }

            byte version = file[4];
            if (version != 5)
                return null;

            byte flags = file[5];
            int compressedSize = BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(6));
            int decompressedSize = (flags & 0x80) != 0
                ? BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(10))
                : compressedSize;

            byte[] data;
            if ((flags & 0x80) != 0)
            {
                using var compressed = new MemoryStream(file, HeaderSize, compressedSize - HeaderSize);
                using var compressedReader = new BinaryReader(compressed);
                using var decompressed = new MemoryStream(decompressedSize);
                var decoder = new LzxDecoder();
                decoder.Decompress(compressedReader, compressedSize - HeaderSize, decompressed, decompressedSize);
                data = decompressed.ToArray();
            }
            else
            {
                data = file[HeaderSize..];
            }

            if (!ReadXnbTypeReader(data, out string typeReaderName))
                return null;

            if (!typeReaderName.StartsWith("Microsoft.Xna.Framework.Content.EffectReader", StringComparison.Ordinal))
            {
                warnings?.Add($"Not an Effect asset: {Path.GetFileName(xnbPath)} ({typeReaderName}).");
                return null;
            }

            // Object count (1), then int32 effect data size, then the payload.
            int offset = FindPayloadOffset(data);
            if (offset < 0 || offset + 4 > data.Length)
                return null;

            int effectSize = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(offset));
            offset += 4;
            if (effectSize < 0 || offset + effectSize > data.Length)
            {
                warnings?.Add($"Corrupted effect payload in {Path.GetFileName(xnbPath)}.");
                return null;
            }

            byte[] effect = new byte[effectSize];
            Array.Copy(data, offset, effect, 0, effectSize);
            return effect;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or XnbFormatException)
        {
            warnings?.Add($"Failed to read {Path.GetFileName(xnbPath)}: {ex.Message}");
            return null;
        }
    }

    private sealed class XnbFormatException : Exception
    {
        public XnbFormatException(string message) : base(message) { }
    }

    private static bool ReadXnbTypeReader(byte[] data, out string typeReaderName)
    {
        typeReaderName = string.Empty;
        try
        {
            int offset = 0;
            int typeReaderCount = Read7BitEncodedInt(data, ref offset);
            if (typeReaderCount < 1)
                return false;

            typeReaderName = Read7BitEncodedString(data, ref offset);
            return true;
        }
        catch (Exception ex) when (ex is IndexOutOfRangeException or ArgumentOutOfRangeException or EndOfStreamException)
        {
            return false;
        }
    }

    private static int FindPayloadOffset(byte[] data)
    {
        // Layout after the header:
        //   7-bit encoded type reader count
        //   type reader name (+ version int32) per reader
        //   7-bit encoded shared resource count (0)
        //   7-bit encoded object count (1)
        //   int32 effect data size
        //   effect payload
        int offset = 0;
        int typeReaderCount = Read7BitEncodedInt(data, ref offset);
        for (int i = 0; i < typeReaderCount; i++)
        {
            _ = Read7BitEncodedString(data, ref offset); // reader name
            offset += 4;                                 // reader version
        }

        int sharedCount = Read7BitEncodedInt(data, ref offset);
        if (sharedCount != 0)
            return -1; // Terraria effects never share resources.

        _ = Read7BitEncodedInt(data, ref offset); // primary object count
        return offset;
    }

    private static int Read7BitEncodedInt(byte[] data, ref int offset)
    {
        int result = 0;
        int shift = 0;
        while (true)
        {
            byte b = data[offset++];
            result |= (b & 0x7F) << shift;
            if ((b & 0x80) == 0)
                return result;
            shift += 7;
            if (shift > 28)
                throw new XnbFormatException("Malformed 7-bit encoded integer in XNB header.");
        }
    }

    private static string Read7BitEncodedString(byte[] data, ref int offset)
    {
        int length = Read7BitEncodedInt(data, ref offset);
        string s = Encoding.UTF8.GetString(data, offset, length);
        offset += length;
        return s;
    }
}
