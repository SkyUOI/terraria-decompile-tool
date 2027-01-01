// Disassembles DirectX 9 (shader model 2.x/3.0) vertex and pixel shader byte code
// and extracts shader blobs with their in-place embedded metadata (CTAB, PRES).
//
// Instruction assembly uses HlslDecompiler's AsmWriter (fxc-style syntax), with
// CTAB and PRES comment blocks parsed directly from each blob's own comment
// tokens so every preshader stays bound 1:1 to the shader that embeds it.

using System.Globalization;
using System.Text;
using HlslDecompiler;
using HlslDecompiler.DirectXShaderModel;

namespace TerrariaDecompileTool.Core;

/// <summary>Represents a single vertex or pixel shader byte code blob.</summary>
public sealed record ShaderBlob(bool IsPixelShader, int MajorVersion, int MinorVersion, byte[] ByteCode)
{
    /// <summary>Preshader embedded in this shader's own comment tokens, if any.</summary>
    public PreshaderProgram? Preshader { get; init; }

    /// <summary>Parsed CTAB constants from this shader's own CTAB block.</summary>
    public IReadOnlyList<ShaderConstant> Constants { get; init; } = [];

    /// <summary>Byte offset of the version token inside the container file, when known.</summary>
    public int OffsetInContainer { get; init; } = -1;

    /// <summary>Technique/pass label from the FX9 container, when known.</summary>
    public string? Label { get; init; }
}

/// <summary>A disassembled constant from a shader or preshader CTAB comment block.</summary>
public sealed record ShaderConstant(string Name, int Register, int RegisterCount, string Type, string ClassName)
{
    public int RegisterSet { get; init; } = 2; // 0=BOOL, 1=INT4, 2=FLOAT4, 3=SAMPLER
    public int Rows { get; init; } = 1;
    public int Columns { get; init; } = 1;
    public int Elements { get; init; }
    public byte[]? DefaultValue { get; init; }

    /// <summary>Register label such as c3, s0, b2, i1 (without range suffix).</summary>
    public string RegisterLabel
    {
        get
        {
            char prefix = RegisterSet switch
            {
                0 => 'b',
                1 => 'i',
                3 => 's',
                _ => 'c',
            };
            return RegisterCount > 1
                ? $"{prefix}{Register}..{prefix}{Register + RegisterCount - 1}"
                : $"{prefix}{Register}";
        }
    }

    public string FormatDefaultValue()
    {
        if (DefaultValue == null || DefaultValue.Length < 4)
            return string.Empty;

        if (RegisterSet == 3 || ClassName.StartsWith("object", StringComparison.Ordinal))
            return string.Empty;

        int totalFloats = DefaultValue.Length / 4;
        if (DefaultValue.All(b => b == 0))
        {
            // Still show non-null defaults for booleans when explicitly present? D3DX omits all-zero.
            return string.Empty;
        }

        string FormatScalar(int byteOffset)
        {
            uint bits = BitConverter.ToUInt32(DefaultValue, byteOffset);
            return Type switch
            {
                "bool" => bits != 0 ? "true" : "false",
                "int" => ((int)bits).ToString(CultureInfo.InvariantCulture),
                _ => FormatFloat(BitConverter.UInt32BitsToSingle(bits)),
            };
        }

        if (ClassName == "scalar")
            return FormatScalar(0);
        if (ClassName == "vector")
        {
            int cols = Math.Max(Columns, 1);
            if (cols > 4) return string.Empty;
            return $"({string.Join(", ", Enumerable.Range(0, cols).Select(c => FormatScalar(c * 4)))})";
        }

        // Matrix: each row/column occupies its own 4-float register in D3DX defaults.
        int rows = Math.Max(Rows, 1);
        int columns = Math.Max(Columns, 1);
        var lines = new List<string>();
        if (ClassName == "matrix-rows")
        {
            for (int r = 0; r < rows; r++)
            {
                int at = r * 16;
                if (at + columns * 4 > DefaultValue.Length) break;
                lines.Add($"({string.Join(", ", Enumerable.Range(0, columns).Select(c => FormatScalar(at + c * 4)))})");
            }
        }
        else if (ClassName == "matrix-columns")
        {
            for (int c = 0; c < columns; c++)
            {
                int at = c * 16;
                if (at + rows * 4 > DefaultValue.Length) break;
                lines.Add($"({string.Join(", ", Enumerable.Range(0, rows).Select(r => FormatScalar(at + r * 4)))})");
            }
        }
        _ = totalFloats;
        return lines.Count > 0 ? string.Join(", ", lines) : string.Empty;
    }

    private static string FormatFloat(float value)
    {
        if (value == 0f) return "0";
        string s = value.ToString("R", CultureInfo.InvariantCulture);
        return s;
    }
}

public static class ShaderDisassembler
{
    private const uint EndToken = 0x0000FFFF;
    private const uint CommentTokenLow = 0xFFFE;

    /// <summary>Disassembles a shader byte code blob into fxc-style assembly text (including CTAB and its own preshader).</summary>
    public static string Disassemble(ShaderBlob blob)
    {
        var sb = new StringBuilder();
        string body = DisassembleInstructions(blob);
        sb.Append(body.TrimEnd('\r', '\n'));
        sb.AppendLine();

        if (blob.Constants.Count > 0)
        {
            sb.AppendLine("// Constants (CTAB):");
            foreach (ShaderConstant c in blob.Constants
                .OrderBy(c => c.RegisterSet)
                .ThenBy(c => c.Register)
                .ThenBy(c => c.Name, StringComparer.Ordinal))
            {
                string def = c.FormatDefaultValue();
                string defText = string.IsNullOrEmpty(def) ? string.Empty : $" = {def}";
                string semanticNote = c.Elements > 1 ? $" // array[{c.Elements}]" : string.Empty;
                sb.AppendLine($"//   {c.Type,-12} {c.Name,-24} ({c.RegisterLabel}){defText}{semanticNote}");
            }
        }

        return sb.ToString();
    }

    /// <summary>Disassembles only the shader instruction stream (no CTAB footer).</summary>
    public static string DisassembleInstructions(ShaderBlob blob)
    {
        try
        {
            var model = new ShaderReader(new MemoryStream(blob.ByteCode, writable: false)).ReadShader();
            // Remap constant register numbers in the listing using CTAB names? No: fxc assembly uses
            // cN in instructions and lists CTAB names below, matching HlslDecompiler/AsmWriter.
            using var output = new MemoryStream();
            new AsmWriter(model).Write(output);
            byte[] bytes = output.ToArray();
            string text = Encoding.UTF8.GetString(bytes);
            // AsmWriter writes a BOM into its StreamWriter stream; strip it.
            if (text.Length > 0 && text[0] == '\uFEFF')
                text = text[1..];
            return text.Replace("\r\n", "\n");
        }
        catch (Exception ex) when (ex is ArgumentException or IndexOutOfRangeException or InvalidOperationException or NotImplementedException or NotSupportedException or EndOfStreamException or IOException)
        {
            return DisassembleFallback(blob);
        }
    }

    /// <summary>
    /// Extracts shader byte code blobs. For XNA4/FX9 containers it walks Techniques
    /// and Passes in container order (NOT reversed large-object order), attaching each
    /// blob's own embedded PRES. For bare .cso streams (or unrecognized wrappers) it
    /// falls back to token-stream scanning that safely handles offset == 0.
    /// </summary>
    public static IReadOnlyList<ShaderBlob> ExtractEffectShaders(byte[] effectData)
    {
        if (effectData.Length < 4)
            return [];

        if (Fx9Effect.FindFx20Offset(effectData) >= 0)
        {
            Fx9Effect? fx = Fx9Effect.TryParse(effectData);
            if (fx != null)
            {
                var ordered = new List<ShaderBlob>();
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (Fx9EffectTechnique tech in fx.Techniques)
                {
                    foreach (Fx9EffectPass pass in tech.Passes)
                    {
                        foreach (Fx9EffectState state in pass.States)
                        {
                            byte[]? bc = state.ShaderBytecode;
                            if (state.Kind == Fx9StateKind.Shader && bc != null && bc.Length >= 8)
                            {
                                ShaderBlob? parsed = ParseShaderBytecode(bc);
                                if (parsed != null)
                                {
                                    ordered.Add(parsed with
                                    {
                                        OffsetInContainer = state.ShaderFileOffset,
                                        Label = $"{tech.Name}.{pass.Name} ({(parsed.IsPixelShader ? "ps" : "vs")})",
                                    });
                                    seen.Add(Convert.ToBase64String(bc));
                                }
                            }
                        }
                    }
                }

                if (ordered.Count > 0)
                    return ordered;
            }
        }

        // Bare .cso / raw token stream or unknown container: scan aligned tokens.
        return ScanRawShaderBlobs(effectData, offsetBias: 0);
    }

    private static IReadOnlyList<ShaderBlob> ScanRawShaderBlobs(byte[] data, int offsetBias)
    {
        var blobs = new List<ShaderBlob>();
        int offset = 0;
        while (offset + 4 <= data.Length)
        {
            uint version = BitConverter.ToUInt32(data, offset);
            uint kind = version & 0xFFFF0000;
            int major = (int)((version >> 8) & 0xFF);
            bool isVersion = kind is 0xFFFF0000 or 0xFFFE0000 && major is >= 1 and <= 3;

            if (!isVersion)
            {
                offset += 4;
                continue;
            }

            // A bare .cso may or may not have a 4-byte size prefix before the version token.
            int endOffset = FindEndTokenOffset(data, offset);
            if (endOffset < 0)
            {
                offset += 4;
                continue;
            }

            int size = endOffset - offset + 4;
            byte[] bc = data[offset..(offset + size)];
            ShaderBlob? parsed = ParseShaderBytecode(bc);
            if (parsed != null)
            {
                blobs.Add(parsed with { OffsetInContainer = offsetBias + offset });
                offset += size;
            }
            else
            {
                offset += 4;
            }
        }
        return blobs;
    }

    private static int FindEndTokenOffset(byte[] data, int versionOffset)
    {
        int c = versionOffset + 4;
        while (c + 4 <= data.Length)
        {
            uint tok = BitConverter.ToUInt32(data, c);
            if (tok == EndToken)
                return c;
            if ((tok & 0xFFFF) == CommentTokenLow && (tok & 0x80000000) == 0)
            {
                int words = (int)((tok >> 16) & 0x7FFF);
                if (words > data.Length / 4)
                    return -1;
                c += 4 + words * 4;
            }
            else
            {
                int words = (int)((tok >> 24) & 0xF);
                c += 4 * (words + 1);
            }
        }
        return -1;
    }

    /// <summary>
    /// Parses a single shader byte code blob starting at its version token
    /// (0xFFFF0200 for ps_2_0, 0xFFFE0200 for vs_2_0), stopping at its END token.
    /// CTAB and PRES are read from comment tokens inside THIS blob only.
    /// </summary>
    public static ShaderBlob? ParseShaderBytecode(byte[] bytecode)
    {
        if (bytecode.Length < 8 || bytecode.Length % 4 != 0)
            return null;

        uint version = BitConverter.ToUInt32(bytecode, 0);
        uint kind = version & 0xFFFF0000;
        if (kind != 0xFFFF0000 && kind != 0xFFFE0000)
            return null;

        bool isPixel = kind == 0xFFFF0000;
        int major = (int)((version >> 8) & 0xFF);
        int minor = (int)(version & 0xFF);

        var constants = new List<ShaderConstant>();
        PreshaderProgram? preshader = null;

        int pos = 4;
        while (pos + 4 <= bytecode.Length)
        {
            uint tok = BitConverter.ToUInt32(bytecode, pos);
            if (tok == EndToken)
            {
                byte[] exact = bytecode[..(pos + 4)];
                return new ShaderBlob(isPixel, major, minor, exact)
                {
                    Preshader = preshader,
                    Constants = constants,
                };
            }

            if ((tok & 0xFFFF) == CommentTokenLow && (tok & 0x80000000) == 0)
            {
                int words = (int)((tok >> 16) & 0x7FFF);
                int blockEnd = pos + 4 + words * 4;
                if (words < 1 || blockEnd > bytecode.Length)
                    return null;

                uint fourCc = BitConverter.ToUInt32(bytecode, pos + 4);
                if (fourCc == 0x42415443) // 'CTAB'
                {
                    byte[] ctabBody = bytecode[(pos + 8)..blockEnd];
                    foreach (ShaderConstant c in ParseCtabSymbols(ctabBody, version))
                        constants.Add(c);
                }
                else if (fourCc == 0x53455250) // 'PRES'
                {
                    preshader ??= PreshaderDisassembler.ParseCommentBody(bytecode, pos + 4, blockEnd);
                }

                pos = blockEnd;
                continue;
            }

            int instWords = (int)((tok >> 24) & 0xF) + 1;
            if (instWords < 1 || instWords > 64)
                return null;
            pos += instWords * 4;
        }

        return null;
    }

    /// <summary>
    /// Parses D3DXSHADER_CONSTANTINFO entries from a CTAB body that starts right
    /// after the 'CTAB' fourcc. Offsets inside D3DXSHADER_CONSTANTTABLE are relative
    /// to the start of that struct (the byte after 'CTAB').
    /// </summary>
    internal static List<ShaderConstant> ParseCtabSymbols(byte[] data, uint expectedVersion)
    {
        var result = new List<ShaderConstant>();
        // Header: size(0), creator(4), version(8), constants(12), constantInfo(16), flags(20), target(24)
        if (data.Length < 28)
            return result;

        int structSize = BitConverter.ToInt32(data, 0);
        if (structSize != 28)
            return result;

        uint ctabVersion = BitConverter.ToUInt32(data, 8);
        if (expectedVersion != 0 && ctabVersion != 0 && ctabVersion != expectedVersion)
        {
            // Preshader CTABs use 0x46580201 while shader CTABs use 0xFFFF0200; caller passes matching version.
        }

        int count = BitConverter.ToInt32(data, 12);
        int infoOffset = BitConverter.ToInt32(data, 16);
        if (count < 0 || count > 100_000 || infoOffset < 0 || infoOffset + (long)count * 20 > data.Length)
            return result;

        for (int i = 0; i < count; i++)
        {
            int at = infoOffset + i * 20;
            int nameOffset = BitConverter.ToInt32(data, at);
            int registerSet = BitConverter.ToUInt16(data, at + 4);
            int registerIndex = BitConverter.ToUInt16(data, at + 6);
            int registerCount = BitConverter.ToUInt16(data, at + 8);
            int typeOffset = BitConverter.ToInt32(data, at + 12);
            int defaultOffset = BitConverter.ToInt32(data, at + 16);

            string name = ReadCString(data, nameOffset);
            int classInfo = 0;
            int typeInfo = 3;
            int rows = 1, columns = 1, elements = 0, memberCount = 0;

            if (typeOffset >= 0 && typeOffset + 16 <= data.Length)
            {
                classInfo = BitConverter.ToUInt16(data, typeOffset);
                typeInfo = BitConverter.ToUInt16(data, typeOffset + 2);
                rows = BitConverter.ToUInt16(data, typeOffset + 4);
                columns = BitConverter.ToUInt16(data, typeOffset + 6);
                elements = BitConverter.ToUInt16(data, typeOffset + 8);
                memberCount = BitConverter.ToUInt16(data, typeOffset + 10);
            }

            string className = classInfo switch
            {
                0 => "scalar",
                1 => "vector",
                2 => "matrix-rows",
                3 => "matrix-columns",
                4 => "object",
                5 => "struct",
                _ => classInfo.ToString(CultureInfo.InvariantCulture),
            };

            string typeName = FormatCtabType(typeInfo, classInfo, rows, columns);

            byte[]? defaultValue = null;
            int defaultRegisters = DefaultRegisterCount(classInfo, rows, columns, elements, memberCount, data, typeOffset);
            if (defaultOffset > 0 && defaultRegisters > 0
                && defaultOffset + defaultRegisters * 16 <= data.Length)
            {
                defaultValue = new byte[defaultRegisters * 16];
                Array.Copy(data, defaultOffset, defaultValue, 0, defaultValue.Length);
            }

            result.Add(new ShaderConstant(name, registerIndex, registerCount, typeName, className)
            {
                RegisterSet = registerSet,
                Rows = Math.Max(rows, 1),
                Columns = Math.Max(columns, 1),
                Elements = elements,
                DefaultValue = defaultValue,
            });
        }

        return result;
    }

    private static int DefaultRegisterCount(int classInfo, int rows, int columns, int elements, int memberCount, byte[] data, int typeOffset)
    {
        int regs = classInfo switch
        {
            0 or 1 => 1,
            2 => Math.Max(rows, 1) * ((Math.Max(columns, 1) + 3) / 4),
            3 => Math.Max(columns, 1) * ((Math.Max(rows, 1) + 3) / 4),
            5 => SumMemberDefaultRegisters(data, typeOffset),
            _ => 0,
        };
        return regs * Math.Max(elements, 1);
    }

    private static int SumMemberDefaultRegisters(byte[] data, int typeOffset)
    {
        if (typeOffset < 0 || typeOffset + 16 > data.Length)
            return 0;
        int members = BitConverter.ToUInt16(data, typeOffset + 10);
        int infoOff = BitConverter.ToInt32(data, typeOffset + 12);
        int total = 0;
        for (int i = 0; i < members && infoOff + i * 8 + 8 <= data.Length; i++)
        {
            int mTypeOff = BitConverter.ToInt32(data, infoOff + i * 8 + 4);
            if (mTypeOff >= 0 && mTypeOff + 16 <= data.Length)
            {
                int c = BitConverter.ToUInt16(data, mTypeOff);
                int r = BitConverter.ToUInt16(data, mTypeOff + 4);
                int col = BitConverter.ToUInt16(data, mTypeOff + 6);
                int el = BitConverter.ToUInt16(data, mTypeOff + 8);
                total += DefaultRegisterCount(c, r, col, el, 0, data, mTypeOff);
            }
        }
        return total;
    }

    private static string FormatCtabType(int typeInfo, int classInfo, int rows, int columns)
    {
        string scalar = typeInfo switch
        {
            1 => "bool",
            2 => "int",
            3 => "float",
            4 => "string",
            5 => "texture",
            6 => "texture1d",
            7 => "texture2d",
            8 => "texture3d",
            9 => "texturecube",
            10 => "sampler",
            11 => "sampler1d",
            12 => "sampler2d",
            13 => "sampler3d",
            14 => "samplercube",
            15 => "pixelshader",
            16 => "vertexshader",
            _ => $"type_{typeInfo}",
        };

        return classInfo switch
        {
            1 when scalar is "float" or "int" or "bool" => $"{scalar}{Math.Max(columns, 1)}",
            2 or 3 when scalar is "float" or "int" => $"{scalar}{Math.Max(rows, 1)}x{Math.Max(columns, 1)}",
            _ => scalar,
        };
    }

    private static string ReadCString(byte[] data, int offset)
    {
        if (offset < 0 || offset >= data.Length)
            return string.Empty;
        int end = offset;
        while (end < data.Length && data[end] != 0)
            end++;
        return Encoding.ASCII.GetString(data, offset, end - offset);
    }

    // Minimal fallback if AsmWriter rejects an unusual token: keep it non-throwing.
    private static string DisassembleFallback(ShaderBlob blob)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"{(blob.IsPixelShader ? "ps" : "vs")}_{blob.MajorVersion}_{blob.MinorVersion}");
        sb.AppendLine("// (structured listing unavailable for malformed/unsupported tokens; raw instruction words follow)");

        uint[] tokens = new uint[blob.ByteCode.Length / 4];
        for (int i = 0; i < tokens.Length; i++)
            tokens[i] = BitConverter.ToUInt32(blob.ByteCode, i * 4);

        int i_ = 1;
        while (i_ < tokens.Length)
        {
            uint t = tokens[i_];
            if (t == EndToken)
            {
                sb.AppendLine("end");
                break;
            }
            if ((t & 0xFFFF) == CommentTokenLow)
            {
                int words = (int)((t >> 16) & 0x7FFF);
                i_ += words + 1;
                continue;
            }
            int len = (int)((t >> 24) & 0xF);
            int step = Math.Max(1, len + 1);
            var parts = new List<string>();
            for (int k = 0; k < step && i_ + k < tokens.Length; k++)
                parts.Add($"0x{tokens[i_ + k]:X8}");
            sb.AppendLine("// " + string.Join(" ", parts));
            i_ += step;
        }
        return sb.ToString();
    }
}
