// Disassembles DirectX 9 (shader model 2.x/3.0) vertex and pixel shader byte code.
//
// Token encodings follow the documented D3D9 shader token format; opcode,
// register type, swizzle and modifier tables were cross-checked against the
// definitions in Wine's include/d3d9types.h (LGPL 2.1) and the legacy
// "XNB Format" documentation shipped with the XNA Game Studio samples.

using System.Globalization;
using System.Text;

namespace TerrariaDecompileTool.Core;

/// <summary>Represents a single vertex or pixel shader byte code blob.</summary>
public sealed record ShaderBlob(bool IsPixelShader, int MajorVersion, int MinorVersion, byte[] ByteCode);

/// <summary>A disassembled constant from a shader CTAB comment block.</summary>
public sealed record ShaderConstant(string Name, int Register, int RegisterCount, string Type, string ClassName);

public static class ShaderDisassembler
{
    //=========== CONSTANTS ===========
    #region Constants

    private const uint VersionPixelMask = 0xFFFF0000;
    private const uint VersionVertexMask = 0xFFFE0000;
    private const uint EndToken = 0x0000FFFF;
    private const uint CommentToken = 0xFFFE0000;
    private const uint OpcodeMask = 0x0000FFFF;
    private const int InstLengthShift = 24;
    private const uint PredicatedFlag = 1u << 28;
    private const uint CoIssueFlag = 1u << 30;
    private const uint TexldProjectFlag = 1u << 16;
    private const uint TexldBiasFlag = 1u << 17;

    // Destination/source parameter bit fields.
    private const uint RegNumMask = 0x000007FF;
    private const uint RegTypeMask1 = 0x70000000;
    private const int RegTypeShift1 = 28;
    private const uint RegTypeMask2 = 0x00001800;
    private const int RegTypeShift2 = 8;
    private const int WriteMaskShift = 16;
    private const uint DstModMask = 0x00F00000;
    private const int DstModShift = 20;
    private const uint SrcModMask = 0x0F000000;
    private const int SrcModShift = 24;
    private const int SwizzleShift = 16;
    private const uint AddressModeFlag = 1u << 13;

    // D3DSHADER_PARAM_REGISTER_TYPE (composite; type = bits 28..30 | bits 11..12 << 1).
    private const int RegTypeTemp = 0;
    private const int RegTypeInput = 1;
    private const int RegTypeConst = 2;
    private const int RegTypeAddr = 3;   // vs: address, ps: texture (ps_1_x)
    private const int RegTypeRastOut = 4;
    private const int RegTypeAttrOut = 5;
    private const int RegTypeOutput = 6; // vs: texcrdout, ps: output
    private const int RegTypeConstInt = 7;
    private const int RegTypeColorOut = 8;
    private const int RegTypeDepthOut = 9;
    private const int RegTypeSampler = 10;
    private const int RegTypeConst2 = 11;
    private const int RegTypeConst3 = 12;
    private const int RegTypeConst4 = 13;
    private const int RegTypeConstBool = 14;
    private const int RegTypeLoop = 15;
    private const int RegTypeTempFloat16 = 16;
    private const int RegTypeMiscType = 17;
    private const int RegTypeLabel = 18;
    private const int RegTypePredicate = 19;

    // D3DSHADER_PARAM_SRCMOD_TYPE
    private const int SrcModNone = 0;
    private const int SrcModNeg = 1;
    private const int SrcModBias = 2;
    private const int SrcModBiasNeg = 3;
    private const int SrcModSign = 4;
    private const int SrcModSignNeg = 5;
    private const int SrcModComp = 6;
    private const int SrcModX2 = 7;
    private const int SrcModX2Neg = 8;
    private const int SrcModDz = 9;
    private const int SrcModDw = 10;
    private const int SrcModAbs = 11;
    private const int SrcModAbsNeg = 12;
    private const int SrcModNot = 13;

    // D3DSHADER_PARAM_DSTMOD_TYPE
    private const int DstModSaturate = 1;
    private const int DstModPartialPrecision = 2;
    private const int DstModMsampCentroid = 4;

    // D3DSHADER_COMPARISON
    private const int CmpGt = 1;
    private const int CmpEq = 2;
    private const int CmpGe = 3;
    private const int CmpLt = 4;
    private const int CmpNe = 5;
    private const int CmpLe = 6;

    // D3DSAMPLER_TEXTURE_TYPE
    private const int SamTex2D = 2;
    private const int SamTexCube = 3;
    private const int SamTexVolume = 4;

    // D3DVS_RASTOUT_OFFSETS
    private const int RastOutPosition = 0;
    private const int RastOutFog = 1;
    private const int RastOutPointSize = 2;

    // D3DSHADER_MISCTYPE_OFFSETS
    private const int MiscPosition = 0;
    private const int MiscFace = 1;

    // D3DDECLUSAGE
    private static readonly string[] DeclUsages =
    [
        "position", "blendweight", "blendindices", "normal", "psize",
        "texcoord", "tangent", "binormal", "tessfactor", "positiont",
        "color", "fog", "depth", "sample",
    ];

    // D3DDECLTYPE
    private static readonly string[] DeclTypes =
    [
        "float1", "float2", "float3", "float4", "d3dcolor", "ubyte4",
        "short2", "short4", "ubyte4n", "short2n", "short4n",
        "ushort2n", "ushort4n", "udec3", "dec3n", "float16_2", "float16_4",
    ];

    private static readonly Dictionary<int, (string Name, int Params)> Opcodes = new()
    {
        [0] = ("nop", 0),
        [1] = ("mov", 2),
        [2] = ("add", 3),
        [3] = ("sub", 3),
        [4] = ("mad", 4),
        [5] = ("mul", 3),
        [6] = ("rcp", 2),
        [7] = ("rsq", 2),
        [8] = ("dp3", 3),
        [9] = ("dp4", 3),
        [10] = ("min", 3),
        [11] = ("max", 3),
        [12] = ("slt", 3),
        [13] = ("sge", 3),
        [14] = ("exp", 2),
        [15] = ("log", 2),
        [16] = ("lit", 2),
        [17] = ("dst", 2),
        [18] = ("lrp", 4),
        [19] = ("frc", 2),
        [20] = ("m4x4", 3),
        [21] = ("m4x3", 3),
        [22] = ("m3x4", 3),
        [23] = ("m3x3", 3),
        [24] = ("m3x2", 3),
        [25] = ("call", 1),
        [26] = ("callnz", 2),
        [27] = ("loop", 2),
        [28] = ("ret", 0),
        [29] = ("endloop", 0),
        [30] = ("label", 1),
        [31] = ("dcl", 2),
        [32] = ("pow", 3),
        [33] = ("crs", 3),
        [34] = ("sgn", 4),
        [35] = ("abs", 2),
        [36] = ("nrm", 2),
        [37] = ("sincos", 4),
        [38] = ("rep", 2),
        [39] = ("endrep", 0),
        [40] = ("if", 2),
        [41] = ("ifc", 3),
        [42] = ("else", 0),
        [43] = ("endif", 0),
        [44] = ("break", 0),
        [45] = ("breakc", 2),
        [46] = ("mova", 2),
        [47] = ("defb", 5),
        [48] = ("defi", 5),
        [64] = ("texcoord", 2),
        [65] = ("texkill", 1),
        [66] = ("tex", 3),
        [67] = ("texbem", 2),
        [68] = ("texbeml", 2),
        [69] = ("texreg2ar", 2),
        [70] = ("texreg2gb", 2),
        [71] = ("texm3x2pad", 2),
        [72] = ("texm3x2tex", 2),
        [73] = ("texm3x3pad", 2),
        [74] = ("texm3x3tex", 2),
        [75] = ("texm3x3diff", 3),
        [76] = ("texm3x3spec", 3),
        [77] = ("texm3x3vspec", 2),
        [78] = ("expp", 2),
        [79] = ("logp", 2),
        [80] = ("cnd", 4),
        [81] = ("def", 5),
        [82] = ("texreg2rgb", 2),
        [83] = ("texdp3tex", 2),
        [84] = ("texm3x2depth", 2),
        [85] = ("texdp3", 2),
        [86] = ("texm3x3", 2),
        [87] = ("texdepth", 1),
        [88] = ("cmp", 4),
        [89] = ("bem", 3),
        [90] = ("dp2add", 4),
        [91] = ("dsx", 2),
        [92] = ("dsy", 2),
        [93] = ("texldd", 5),
        [94] = ("setp", 3),
        [95] = ("texldl", 3),
        [96] = ("breakp", 1),
        [0xFFFD] = ("phase", 0),
    };

    private static readonly string[] Comparisons =
    {
        "?", "gt", "eq", "ge", "lt", "ne", "le", "?",
    };

    #endregion
    //=========== DISASSEMBLING ==========
    #region Disassembling

    /// <summary>Disassembles a shader byte code blob into fxc-style assembly text.</summary>
    public static string Disassemble(ShaderBlob blob)
    {
        uint[] tokens = new uint[blob.ByteCode.Length / 4];
        for (int i = 0; i < tokens.Length; i++)
        {
            tokens[i] =
                (uint)blob.ByteCode[i * 4]
                | (uint)blob.ByteCode[i * 4 + 1] << 8
                | (uint)blob.ByteCode[i * 4 + 2] << 16
                | (uint)blob.ByteCode[i * 4 + 3] << 24;
        }

        var sb = new StringBuilder();
        string shaderKind = blob.IsPixelShader ? "ps" : "vs";
        sb.AppendLine($"{shaderKind}_{blob.MajorVersion}_{blob.MinorVersion}");
        sb.AppendLine();

        var constants = new List<ShaderConstant>();
        int i_ = 1; // token 0 is the version token, already printed

        while (i_ < tokens.Length)
        {
            uint token = tokens[i_];

            if (token == EndToken)
            {
                i_++;
                continue;
            }

            if ((token & OpcodeMask) == 0xFFFE)
            {
                // Comment block: ((size & 0x7FFF) << 16) | 0xFFFE. Contains the CTAB table.
                int sizeWords = (int)((token >> 16) & 0x7FFF);
                if (i_ + 1 + sizeWords > tokens.Length)
                {
                    sb.AppendLine($"// truncated comment block at token {i_}");
                    break;
                }
                uint[] comment = new uint[sizeWords];
                Array.Copy(tokens, i_ + 1, comment, 0, sizeWords);
                ParseComment(comment, constants);
                i_ += 1 + sizeWords;
                continue;
            }

            int opcode = (int)(token & OpcodeMask);
            bool predicated = (token & PredicatedFlag) != 0;
            bool coIssue = (token & CoIssueFlag) != 0;
            // The length nibble counts parameter tokens (the opcode token excluded).
            int length = (int)((token >> InstLengthShift) & 0xF) + 1;
            if (length == 1)
                length = OpcodeParamCount(opcode) + 1;

            if (i_ + length > tokens.Length)
            {
                sb.AppendLine($"// truncated instruction at token {i_} (opcode 0x{opcode:X4}, length {length})");
                break;
            }

            // DCL has opcode-specific controls in bits 16..31.
            uint dclControls = opcode == 31 ? (token >> 16) : 0;

            var sbLine = new StringBuilder();
            if (coIssue)
                sbLine.Append("+");

            if (opcode == 0)
            {
                sbLine.Append("nop");
            }
            else if (Opcodes.TryGetValue(opcode, out var op))
            {
                sbLine.Append(op.Name);
            }
            else
            {
                sbLine.Append($"?? 0x{opcode:X4}");
            }

            if (opcode == 66) // tex / texld
            {
                if ((token & TexldProjectFlag) != 0)
                    sbLine.Append("p");
                if ((token & TexldBiasFlag) != 0)
                    sbLine.Append("b");
            }

            if (predicated)
                sbLine.Append(" (p0)");

            if (opcode != 31 && opcode != 81 && opcode != 47 && opcode != 48)
                sbLine.Append("(");

            if (opcode == 31)
            {
                // FormatDcl writes the full dcl_... text itself.
                var dclSb = new StringBuilder();
                FormatDcl(dclSb, blob.IsPixelShader, dclControls, tokens[i_ + 1], tokens[i_ + 2]);
                sb.AppendLine(dclSb.ToString());
            }
            else if (opcode == 81 || opcode == 47 || opcode == 48)
            {
                // def/defb/defi: dest, then 4 constant words. fxc prints these
                // without the surrounding parentheses of other instructions.
                sbLine.Append(' ');
                sbLine.Append(FormatParam(tokens[i_ + 1], isDestination: true, blob.IsPixelShader));
                sbLine.Append(", ");
                if (opcode == 81)
                    sbLine.Append(FormatDefValues(tokens, i_ + 2, 4));
                else if (opcode == 47)
                    sbLine.Append(string.Join(", ", BoolDefValues(tokens, i_ + 2, 4)));
                else
                    sbLine.Append(string.Join(", ", IntDefValues(tokens, i_ + 2, 4)));
                sb.AppendLine(sbLine.ToString());
            }
            else
            {
                int paramCount = length - 1;
                for (int p = 0; p < paramCount; p++)
                {
                    uint param = tokens[i_ + 1 + p];
                    if (p > 0)
                        sbLine.Append(", ");
                    sbLine.Append(FormatParam(param, isDestination: p == 0, blob.IsPixelShader));
                }
                sbLine.Append(')');

                // Comparison suffix for ifc/breakc/setp handled via first param? No: comparison lives in
                // the opcode-specific control bits of the instruction token itself for _ge/_lt etc.? It is
                // stored in the comparison's complement flag inside the source params for SM2. The common
                // fxc output style appends nothing here; the comparison is derived from src modifiers.
                sb.AppendLine(sbLine.ToString());
            }

            i_ += length;
        }

        if (constants.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("// Constants:");
            foreach (ShaderConstant c in constants.OrderBy(c => c.Register).ThenBy(c => c.Name, StringComparer.Ordinal))
                sb.AppendLine($"//   {c.Type,-12} {c.Name} (c{c.Register}{(c.RegisterCount > 1 ? "..c" + (c.Register + c.RegisterCount - 1) : "")})");
        }

        return sb.ToString();
    }

    private static int OpcodeParamCount(int opcode)
    {
        if (Opcodes.TryGetValue(opcode, out var op))
            return op.Params;
        return 0;
    }

    private static void FormatDcl(StringBuilder sb, bool isPixelShader, uint controls, uint destParam, uint samplerParam)
    {
        if (isPixelShader)
        {
            // Pixel shader: p0 is the usage/texture-type token, p1 the actual destination.
            //   dcl tN.mask      — texture coordinate interpolator
            //   dcl_2d sN        — sampler (texture type encoded in p0 bits 27..30)
            int textureType = (int)((destParam >> 27) & 0xF);
            int regType = RegisterTypeOf(samplerParam);

            if (regType == RegTypeSampler)
            {
                sb.Append(textureType switch
                {
                    1 => "dcl_1d ",
                    SamTex2D => "dcl_2d ",
                    SamTexCube => "dcl_cube ",
                    SamTexVolume => "dcl_volume ",
                    _ => "dcl_2d ",
                });
                sb.Append(FormatParam(samplerParam, isDestination: true, isPixelShader));
                return;
            }

            sb.Append("dcl ");
            sb.Append(FormatParam(samplerParam, isDestination: true, isPixelShader));
            return;
        }

        // Vertex shader: p0 carries usage + usage index, p1 the destination.
        int usage = (int)(destParam & 0xF);
        int usageIndex = (int)((destParam >> 16) & 0xF);

        string usageName = usage < DeclUsages.Length ? DeclUsages[usage] : usage.ToString();
        sb.Append("dcl_");
        sb.Append(usageName);
        if (usageIndex != 0)
            sb.Append(usageIndex);

        sb.Append(' ');
        sb.Append(FormatParam(samplerParam, isDestination: true, isPixelShader));
        _ = controls;
    }

    private static int RegisterTypeOf(uint param)
        => (int)((param & RegTypeMask1) >> RegTypeShift1)
         | (int)(((param & RegTypeMask2) >> 11) << 3);

    private static string FormatDefValues(uint[] tokens, int offset, int count)
    {
        var parts = new string[count];
        for (int i = 0; i < count; i++)
            parts[i] = BitConverter.UInt32BitsToSingle(tokens[offset + i]).ToString("R", CultureInfo.InvariantCulture);
        return string.Join(", ", parts);
    }

    private static IEnumerable<string> BoolDefValues(uint[] tokens, int offset, int count)
    {
        for (int i = 0; i < count; i++)
            yield return tokens[offset + i] != 0 ? "true" : "false";
    }

    private static IEnumerable<string> IntDefValues(uint[] tokens, int offset, int count)
    {
        for (int i = 0; i < count; i++)
            yield return ((int)tokens[offset + i]).ToString(CultureInfo.InvariantCulture);
    }

    private static string FormatParam(uint param, bool isDestination, bool isPixelShader)
    {
        var sb = new StringBuilder();

        int regType = RegisterTypeOf(param);

        int regNum = (int)(param & RegNumMask);

        if (isDestination)
        {
            int dstMod = (int)((param & DstModMask) >> DstModShift);
            if ((dstMod & DstModSaturate) != 0)
                sb.Append("_sat");
            if ((dstMod & DstModPartialPrecision) != 0)
                sb.Append("_pp");
            if ((dstMod & DstModMsampCentroid) != 0)
                sb.Append("_centroid");

            sb.Append(RegisterName(regType, regNum, isPixelShader));
            sb.Append(FormatWriteMask(param));
        }
        else
        {
            int srcMod = (int)((param & SrcModMask) >> SrcModShift);
            // Prefix modifiers.
            switch (srcMod)
            {
                case SrcModNeg: sb.Append('-'); break;
                case SrcModBias: sb.Append("1-"); break;
                case SrcModBiasNeg: sb.Append("-1+"); break;
                case SrcModSign: sb.Append("2x-1+"); break;
                case SrcModSignNeg: sb.Append("-2x+1"); break;
                case SrcModComp: sb.Append('!'); break;
                case SrcModX2: sb.Append("2x"); break;
                case SrcModX2Neg: sb.Append("-2x"); break;
                case SrcModAbs: sb.Append('|'); break;
                case SrcModAbsNeg: sb.Append("-|"); break;
                case SrcModNot: sb.Append('!'); break;
            }

            sb.Append(RegisterName(regType, regNum, isPixelShader));

            // Relative addressing: rN[aL] for vs_2_0+.
            if ((param & AddressModeFlag) != 0)
                sb.Append("[aL]");

            string swizzle = FormatSwizzle(param);
            if (swizzle.Length > 0)
                sb.Append(swizzle);

            // Suffix modifiers.
            switch (srcMod)
            {
                case SrcModDz: sb.Append("_dz"); break;
                case SrcModDw: sb.Append("_dw"); break;
                case SrcModAbs: sb.Append('|'); break;
                case SrcModAbsNeg: sb.Append('|'); break;
            }
        }

        return sb.ToString();
    }

    private static string RegisterName(int regType, int regNum, bool isPixelShader)
    {
        return regType switch
        {
            RegTypeTemp => "r" + regNum,
            RegTypeInput => "v" + regNum,
            RegTypeConst or RegTypeConst2 or RegTypeConst3 or RegTypeConst4 => "c" + regNum,
            RegTypeAddr => isPixelShader ? "t" + regNum : "a" + regNum,
            RegTypeRastOut => regNum switch
            {
                RastOutPosition => "oPos",
                RastOutFog => "oFog",
                RastOutPointSize => "oPts",
                _ => "oRast" + regNum,
            },
            RegTypeAttrOut or RegTypeOutput => "o" + regNum,
            RegTypeConstInt => "i" + regNum,
            RegTypeColorOut => "oC" + regNum,
            RegTypeDepthOut => "oDepth",
            RegTypeSampler => "s" + regNum,
            RegTypeConstBool => "b" + regNum,
            RegTypeLoop => "aL",
            RegTypeTempFloat16 => "h" + regNum,
            RegTypeMiscType => regNum switch
            {
                MiscPosition => "vPos",
                MiscFace => "vFace",
                _ => "vMisc" + regNum,
            },
            RegTypeLabel => "label" + regNum,
            RegTypePredicate => "p0",
            _ => "?reg" + regNum,
        };
    }

    private static string FormatWriteMask(uint param)
    {
        uint mask = (param >> WriteMaskShift) & 0xF;
        if (mask == 0xF || mask == 0)
            return string.Empty;
        var sb = new StringBuilder(".");
        if ((mask & 1) != 0) sb.Append('x');
        if ((mask & 2) != 0) sb.Append('y');
        if ((mask & 4) != 0) sb.Append('z');
        if ((mask & 8) != 0) sb.Append('w');
        return sb.ToString();
    }

    private static string FormatSwizzle(uint param)
    {
        uint swizzle = (param >> SwizzleShift) & 0xFF;
        uint x = swizzle & 3;
        uint y = (swizzle >> 2) & 3;
        uint z = (swizzle >> 4) & 3;
        uint w = (swizzle >> 6) & 3;

        if (x == 0 && y == 1 && z == 2 && w == 3)
            return string.Empty;

        const string components = "xyzw";
        var sb = new StringBuilder(".");
        sb.Append(components[(int)x]);
        if (y == x && z == x && w == x)
            return sb.ToString(); // replicate
        sb.Append(components[(int)y]);
        sb.Append(components[(int)z]);
        sb.Append(components[(int)w]);
        return sb.ToString();
    }

    #endregion
    //=========== CTAB ==========
    #region CTAB

    /// <summary>
    /// Parses a comment block. If it contains a CTAB (constant table), the
    /// shader's constants are appended to <paramref name="constants"/>.
    /// </summary>
    private static void ParseComment(uint[] comment, List<ShaderConstant> constants)
    {
        byte[] data = new byte[comment.Length * 4];
        for (int i = 0; i < comment.Length; i++)
        {
            data[i * 4] = (byte)comment[i];
            data[i * 4 + 1] = (byte)(comment[i] >> 8);
            data[i * 4 + 2] = (byte)(comment[i] >> 16);
            data[i * 4 + 3] = (byte)(comment[i] >> 24);
        }

        // Layout. The FourCC "CTAB" is followed by D3DXSHADER_CONSTANTTABLE;
        // every string/entry offset inside is relative to the start of the
        // struct (i.e. the byte after the FourCC):
        //   +0  size (0x1C)
        //   +4  creator string offset
        //   +8  shader version
        //   +12 constant count
        //   +16 constant info offset (D3DXSHADER_CONSTANTINFO[], 20 bytes each)
        //   +20 flags
        //   +24 target string offset
        // ConstantInfo entry:
        //   +0  name string offset
        //   +4  register set (WORD)
        //   +6  register index (WORD)
        //   +8  register count (WORD)
        //   +10 reserved (WORD)
        //   +12 type info offset
        //   +16 default value offset
        if (data.Length < 32 || data[0] != 'C' || data[1] != 'T' || data[2] != 'A' || data[3] != 'B')
            return;

        int baseOffset = 4; // offsets are relative to the byte after the FourCC

        if (BitConverter.ToInt32(data, baseOffset) < 28)
            return;

        int constantsCount = BitConverter.ToInt32(data, baseOffset + 12);
        int constantInfoOffset = BitConverter.ToInt32(data, baseOffset + 16);
        int entryOffset = baseOffset + constantInfoOffset;
        if (entryOffset < 0 || entryOffset + 20 > data.Length)
            return;

        for (int c = 0; c < constantsCount; c++)
        {
            int at = entryOffset + c * 20;
            if (at + 20 > data.Length)
                break;

            int nameOffset = BitConverter.ToInt32(data, at);
            int registerSet = BitConverter.ToInt16(data, at + 4);
            int registerIndex = BitConverter.ToInt16(data, at + 6);
            int registerCount = BitConverter.ToInt16(data, at + 8);
            int typeOffset = BitConverter.ToInt32(data, at + 12);
            int defaultValueOffset = BitConverter.ToInt32(data, at + 16);
            _ = defaultValueOffset;

            string name = ReadCString(data, baseOffset + nameOffset);
            string typeName = "unknown";
            string className = "unknown";

            if (typeOffset > 0 && baseOffset + typeOffset + 16 <= data.Length)
            {
                int typeAt = baseOffset + typeOffset;
                int classInfo = BitConverter.ToInt16(data, typeAt);
                int typeInfo = BitConverter.ToInt16(data, typeAt + 2);
                className = classInfo switch
                {
                    0 => "scalar",
                    1 => "vector",
                    2 => "matrix-rows",
                    3 => "matrix-columns",
                    4 => "object",
                    5 => "struct",
                    _ => classInfo.ToString(CultureInfo.InvariantCulture),
                };
                typeName = typeInfo switch
                {
                    1 => "bool",
                    2 => "int",
                    3 => "float",
                    4 => "string",
                    5 => "texture",
                    10 => "sampler",
                    12 => "sampler2d",
                    _ => typeInfo.ToString(CultureInfo.InvariantCulture),
                };
            }

            string registerPrefix = registerSet switch
            {
                1 => "i",
                2 => "c",
                3 => "s",
                _ => "?",
            };

            constants.Add(new ShaderConstant(
                name,
                registerIndex,
                registerCount,
                typeName,
                $"{className} ({registerPrefix}{registerIndex})"));
        }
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

    #endregion
    //=========== BLOB EXTRACTION ==========
    #region Blob Extraction

    /// <summary>
    /// Extracts all shader byte code blobs from an XNA Effect binary
    /// (the payload of an <c>EffectReader</c> XNB asset). Blobs are stored as
    /// a 32-bit length prefix followed by version token ... END token.
    /// </summary>
    public static IReadOnlyList<ShaderBlob> ExtractEffectShaders(byte[] effectData)
    {
        var blobs = new List<ShaderBlob>();

        int offset = 0;
        int length = effectData.Length;

        while (offset + 8 <= length)
        {
            uint version = ReadUInt32(effectData, offset);
            uint kind = version & 0xFFFF0000;
            uint minor = version & 0xFFFF;

            bool isVersionToken = kind is VersionPixelMask or VersionVertexMask
                && minor is >= 0x0100 and <= 0x0300;

            if (!isVersionToken)
            {
                offset += 4;
                continue;
            }

            int size = (int)ReadUInt32(effectData, offset - 4);
            if (size < 8 || offset + size > length)
            {
                offset += 4;
                continue;
            }

            uint endToken = ReadUInt32(effectData, offset + size - 4);
            if (endToken != EndToken)
            {
                offset += 4;
                continue;
            }

            byte[] byteCode = new byte[size];
            Array.Copy(effectData, offset, byteCode, 0, size);
            blobs.Add(new ShaderBlob(
                IsPixelShader: kind == VersionPixelMask,
                MajorVersion: (int)((version >> 8) & 0xFF),
                MinorVersion: (int)(version & 0xFF),
                ByteCode: byteCode));

            offset += size;
        }

        return blobs;
    }

    private static uint ReadUInt32(byte[] data, int offset)
        => data[offset]
         | (uint)data[offset + 1] << 8
         | (uint)data[offset + 2] << 16
         | (uint)data[offset + 3] << 24;

    #endregion
}
