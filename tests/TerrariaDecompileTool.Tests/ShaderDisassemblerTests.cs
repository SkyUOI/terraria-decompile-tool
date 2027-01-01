using System.Buffers.Binary;
using System.Text;
using TerrariaDecompileTool.Core;
using Xunit;

namespace TerrariaDecompileTool.Tests;

public class ShaderDisassemblerTests
{
    private static byte[] U32(params uint[] values) => values.SelectMany(BitConverter.GetBytes).ToArray();

    // D3D9 parameter token encoding:
    //   bit 31 = 1 (required), regNum bits 0..10, regType bits 28..30 + bits 11..12.
    //   Destination: writeMask bits 16..19, dstMod bits 20..23.
    //   Source: swizzle bits 16..23, srcMod bits 24..27.
    private static uint DstToken(int regType, int regNum, int writeMask = 0xF, int dstMod = 0) =>
        0x80000000u | ((uint)(regType & 7) << 28) | ((uint)((regType >> 3) & 3) << 11)
        | (uint)regNum | ((uint)writeMask << 16) | ((uint)dstMod << 20);

    private static uint SrcToken(int regType, int regNum, int swizzle = 0xE4, int srcMod = 0) =>
        0x80000000u | ((uint)(regType & 7) << 28) | ((uint)((regType >> 3) & 3) << 11)
        | (uint)regNum | ((uint)swizzle << 16) | ((uint)srcMod << 24);

    private static byte[] SamplePixelShader()
    {
        var bytes = new List<byte>(U32(0xFFFF0200));
        bytes.AddRange(U32(0x05000051, DstToken(2, 0), 0x3F800000, 0x40000000, 0x40400000, 0x40800000)); // def c0, 1,2,3,4
        bytes.AddRange(U32(0x0200001F, 0x80000000, DstToken(3, 0, 3)));  // dcl t0.xy
        bytes.AddRange(U32(0x0200001F, 0x90000000, DstToken(10, 0)));    // dcl_2d s0
        bytes.AddRange(U32(0x03000042, DstToken(0, 0), SrcToken(3, 0), SrcToken(10, 0))); // texld r0, t0, s0
        bytes.AddRange(U32(0x03000005, DstToken(0, 0, 7), SrcToken(0, 0, 0xFF), SrcToken(2, 0))); // mul r0.xyz, r0.w, c0
        bytes.AddRange(U32(0x03000005, DstToken(0, 1, 5, 1), SrcToken(0, 0), SrcToken(2, 1)));    // mul_sat r1.xz, r0, c1
        bytes.AddRange(U32(0x0000FFFF));
        return bytes.ToArray();
    }

    [Fact]
    public void Disassemble_PrintsVersionAndInstructionsInFxcStyle()
    {
        var blob = ShaderDisassembler.ParseShaderBytecode(SamplePixelShader())!;
        string text = ShaderDisassembler.Disassemble(blob);
        Assert.StartsWith("ps_2_0", text);
        Assert.Contains("def c0, 1, 2, 3, 4", text, StringComparison.Ordinal);
        Assert.Contains("dcl t0.xy", text, StringComparison.Ordinal);
        Assert.Contains("dcl_2d s0", text, StringComparison.Ordinal);
        Assert.Contains("texld r0, t0", text, StringComparison.Ordinal);
        Assert.Contains("mul r0.xyz, r0", text, StringComparison.Ordinal);
        Assert.Contains("mul_sat r1.xz", text, StringComparison.Ordinal);
        Assert.DoesNotContain("_satr", text, StringComparison.Ordinal);
    }

    [Fact]
    public void VertexShader_DistinguishesAttrOutODFromTexCrdOutOT()
    {
        var bytes = new List<byte>(U32(0xFFFE0200));
        bytes.AddRange(U32(0x02000001, DstToken(5, 0), SrcToken(1, 1)));          // mov oD0, v1 (AttrOut=5)
        bytes.AddRange(U32(0x02000001, DstToken(6, 0, 7), SrcToken(1, 2)));       // mov oT0.xyz, v2 (Output=6)
        bytes.AddRange(U32(0x0000FFFF));

        var blob = ShaderDisassembler.ParseShaderBytecode(bytes.ToArray())!;
        string text = ShaderDisassembler.Disassemble(blob);
        Assert.Contains("mov oD0, v1", text, StringComparison.Ordinal);
        Assert.Contains("mov oT0.xyz, v2", text, StringComparison.Ordinal);
    }

    [Fact]
    public void ConditionalOpcodes_PrintComparisonSuffix_AndDefbSingleBool()
    {
        var bytes = new List<byte>(U32(0xFFFF0300));
        // defb b0, true (1 bool word per D3D9 spec — bN registers are scalar booleans)
        bytes.AddRange(U32(0x0200002F, DstToken(14, 0), 1));
        // if_gt c0, c1 (comparison GT=1 in bits 16..18)
        bytes.AddRange(U32(0x02010029, SrcToken(2, 0), SrcToken(2, 1))); // ifc = opcode 41
        // break_ge c0, c1 (GE=3 in bits 16..18)
        bytes.AddRange(U32(0x0203002D, SrcToken(2, 0), SrcToken(2, 1)));
        bytes.AddRange(U32(0x0000FFFF));

        var blob = ShaderDisassembler.ParseShaderBytecode(bytes.ToArray())!;
        string text = ShaderDisassembler.Disassemble(blob);
        Assert.Contains("defb b0, true", text, StringComparison.Ordinal);
        Assert.Contains("if_gt", text, StringComparison.Ordinal);
        Assert.Contains("break_ge", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Const2Register_AddsOffset2048()
    {
        var bytes = new List<byte>(U32(0xFFFF0200));
        bytes.AddRange(U32(0x02000001, DstToken(0, 0), SrcToken(11, 0))); // c2048
        bytes.AddRange(U32(0x0000FFFF));

        var blob = ShaderDisassembler.ParseShaderBytecode(bytes.ToArray())!;
        string text = ShaderDisassembler.Disassemble(blob);
        Assert.Contains("c2048", text, StringComparison.Ordinal);
    }

    [Fact]
    public void ExtractEffectShaders_BareCsoStartingAtOffsetZero_DoesNotThrow()
    {
        byte[] bareCso = SamplePixelShader();
        IReadOnlyList<ShaderBlob> blobs = ShaderDisassembler.ExtractEffectShaders(bareCso);
        ShaderBlob b = Assert.Single(blobs);
        Assert.True(b.IsPixelShader);
        Assert.Equal(0, b.OffsetInContainer);
        Assert.Equal(2, b.MajorVersion);
    }

    [Fact]
    public void ExtractEffectShaders_EmptyInput()
    {
        Assert.Empty(ShaderDisassembler.ExtractEffectShaders([]));
        Assert.Empty(ShaderDisassembler.ExtractEffectShaders([1, 2, 3]));
    }

    [Fact]
    public void Disassemble_TruncatedInstructionDoesNotThrow()
    {
        byte[] truncated = SamplePixelShader()[..^10];
        var blob = new ShaderBlob(IsPixelShader: true, 2, 0, truncated);
        string text = ShaderDisassembler.Disassemble(blob);
        Assert.StartsWith("ps_2_0", text);
    }

    [Fact]
    public void CtabParsing_UsesSamplerPrefixAndVectorWidth()
    {
        byte[] ctab = BuildShaderCtab(0xFFFF0200, [
            ("uImage0", 3, 0, 1, 4, 12), // sampler2d at s0
            ("uColor", 2, 0, 1, 3, 3),   // float3 at c0 (typeCode 3 = float)
            ("bFlag", 0, 2, 1, 1, 1),    // bool register set 0 -> b2 (typeCode 1 = bool)
        ]);
        byte[] ps = WrapPsWithCtab(ctab);
        ShaderBlob blob = ShaderDisassembler.ParseShaderBytecode(ps)!;

        Assert.Equal(3, blob.Constants.Count);
        Assert.Equal("sampler2d", blob.Constants.Single(c => c.Name == "uImage0").Type);
        Assert.Equal("s0", blob.Constants.Single(c => c.Name == "uImage0").RegisterLabel);
        Assert.Equal("float3", blob.Constants.Single(c => c.Name == "uColor").Type);
        Assert.Equal("b2", blob.Constants.Single(c => c.Name == "bFlag").RegisterLabel);

        string text = ShaderDisassembler.Disassemble(blob);
        Assert.Contains("(s0)", text, StringComparison.Ordinal);
        Assert.Contains("float3", text, StringComparison.Ordinal);
    }

    private static byte[] BuildShaderCtab(uint version, (string Name, ushort Set, ushort Reg, ushort Count, ushort Cols, ushort TypeCode)[] symbols)
    {
        int infoOff = 28;
        int typeOff = infoOff + symbols.Length * 20;
        int namesOff = typeOff + symbols.Length * 16;
        int strCursor = namesOff;
        var nameOffsets = new int[symbols.Length];
        for (int i = 0; i < symbols.Length; i++)
        {
            nameOffsets[i] = strCursor;
            strCursor += Encoding.ASCII.GetByteCount(symbols[i].Name) + 1;
        }
        byte[] target = Encoding.ASCII.GetBytes("ps_2_0\0");
        int targetOff = strCursor;
        int creatorOff = targetOff + target.Length;
        byte[] creator = Encoding.ASCII.GetBytes("t\0");
        int total = creatorOff + creator.Length;

        byte[] buf = new byte[total];
        void W32(int at, uint v) => BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(at), v);
        void W16(int at, ushort v) => BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(at), v);

        W32(0, 28); W32(4, (uint)creatorOff); W32(8, version); W32(12, (uint)symbols.Length);
        W32(16, (uint)infoOff); W32(24, (uint)targetOff);

        for (int i = 0; i < symbols.Length; i++)
        {
            var s = symbols[i];
            int at = infoOff + i * 20;
            W32(at, (uint)nameOffsets[i]);
            W16(at + 4, s.Set); W16(at + 6, s.Reg); W16(at + 8, s.Count);
            W32(at + 12, (uint)(typeOff + i * 16));

            int t = typeOff + i * 16;
            bool isObj = s.TypeCode >= 5;
            W16(t + 0, isObj ? (ushort)4 : (s.Cols == 1 ? (ushort)0 : (ushort)1));
            W16(t + 2, s.TypeCode);
            W16(t + 4, 1); W16(t + 6, s.Cols); W16(t + 8, 1);
            Encoding.ASCII.GetBytes(s.Name + "\0").CopyTo(buf, nameOffsets[i]);
        }
        target.CopyTo(buf, targetOff);
        creator.CopyTo(buf, creatorOff);
        return buf;
    }

    private static byte[] WrapPsWithCtab(byte[] ctabBody)
    {
        int totalData = (4 + ctabBody.Length + 3) & ~3;
        uint commentToken = (uint)(totalData / 4) << 16 | 0xFFFEu;
        var bytes = new List<byte>(U32(0xFFFF0200, commentToken, 0x42415443));
        bytes.AddRange(ctabBody);
        int dataBytesAfterToken = 4 + ctabBody.Length;
        while (dataBytesAfterToken < totalData)
        {
            bytes.Add(0);
            dataBytesAfterToken++;
        }
        bytes.AddRange(U32(0x0000FFFF));
        return bytes.ToArray();
    }
}
