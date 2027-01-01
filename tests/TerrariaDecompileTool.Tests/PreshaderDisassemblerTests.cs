using System.Buffers.Binary;
using System.Text;
using TerrariaDecompileTool.Core;
using Xunit;

namespace TerrariaDecompileTool.Tests;

public class PreshaderDisassemblerTests
{
    internal static byte[] BuildCtabBytes(uint version, (string Name, ushort Set, ushort Reg, ushort Count, ushort Cols)[] symbols)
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

        byte[] targetBytes = Encoding.ASCII.GetBytes("fx_2_0\0");
        int targetOff = strCursor;
        int creatorOff = targetOff + targetBytes.Length;
        byte[] creatorBytes = Encoding.ASCII.GetBytes("t\0");
        int totalLen = creatorOff + creatorBytes.Length;

        byte[] buf = new byte[totalLen];
        void W32(int at, uint v) => BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(at), v);
        void W16(int at, ushort v) => BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(at), v);
        void PutBytes(int at, byte[] b) => b.CopyTo(buf, at);

        W32(0, 28); W32(4, (uint)creatorOff); W32(8, version); W32(12, (uint)symbols.Length);
        W32(16, (uint)infoOff); W32(20, 0); W32(24, (uint)targetOff);

        for (int i = 0; i < symbols.Length; i++)
        {
            var s = symbols[i];
            int at = infoOff + i * 20;
            W32(at, (uint)nameOffsets[i]);
            W16(at + 4, s.Set);
            W16(at + 6, s.Reg);
            W16(at + 8, s.Count);
            W16(at + 10, 0);
            W32(at + 12, (uint)(typeOff + i * 16));
            W32(at + 16, 0);

            int t = typeOff + i * 16;
            W16(t + 0, (ushort)(s.Cols == 1 ? 0 : 1)); // scalar or vector
            W16(t + 2, 3); // float
            W16(t + 4, 1); // rows
            W16(t + 6, s.Cols);
            W16(t + 8, 1); // elements
            W16(t + 10, 0); // member count
            W32(t + 12, 0); // member info offset
            PutBytes(nameOffsets[i], Encoding.ASCII.GetBytes(s.Name + "\0"));
        }

        PutBytes(targetOff, targetBytes);
        PutBytes(creatorOff, creatorBytes);
        return buf;
    }

    private static byte[] CommentBlock(uint fourCc, byte[] body)
    {
        int paddedData = (4 + body.Length + 3) & ~3; // fourcc + body, padded to 4 bytes
        uint sizeWords = (uint)(paddedData / 4);
        var bytes = new List<byte>(BitConverter.GetBytes((sizeWords << 16) | 0xFFFEu));
        bytes.AddRange(BitConverter.GetBytes(fourCc));
        bytes.AddRange(body);
        while (bytes.Count < 4 + paddedData)
            bytes.Add(0);
        return bytes.ToArray();
    }

    internal static byte[] BuildPresCommentBlock(byte[] ctabBody, byte[]? prsiBody, byte[] clitBody, byte[] fxlcBody)
    {
        var presBody = new List<byte>();
        presBody.AddRange(BitConverter.GetBytes(0x53455250u)); // 'PRES'
        presBody.AddRange(BitConverter.GetBytes(0x46580201u)); // fx_2_1
        presBody.AddRange(CommentBlock(0x42415443, ctabBody)); // CTAB
        if (prsiBody != null)
            presBody.AddRange(CommentBlock(0x49535250, prsiBody)); // PRSI
        presBody.AddRange(CommentBlock(0x54494C43, clitBody)); // CLIT
        presBody.AddRange(CommentBlock(0x434C5846, fxlcBody)); // FXLC

        int outerPadded = (presBody.Count + 3) & ~3;
        uint outerWords = (uint)(outerPadded / 4);
        var outer = new List<byte>(BitConverter.GetBytes((outerWords << 16) | 0xFFFEu));
        outer.AddRange(presBody);
        while (outer.Count < 4 + outerPadded)
            outer.Add(0);
        return outer.ToArray();
    }

    internal static byte[] BuildSamplePresBlock()
    {
        byte[] ctab = BuildCtabBytes(0x46580201, [("uTime", 2, 0, 1, 3)]);
        var clitBytes = new List<byte>(BitConverter.GetBytes(8u));
        for (int i = 0; i < 8; i++)
            clitBytes.AddRange(BitConverter.GetBytes(i == 4 ? 0.5 : 0.0));
        byte[] clit = clitBytes.ToArray();

        static uint[] Op(uint table, uint index) => [0, table, index];
        uint[] fxlcWords =
        [
            2,
            (0xA050u << 16) | 3u, 2, .. Op(1, 4), .. Op(2, 0), .. Op(7, 0), // mul_s3 temp[0..2] = lit[4](0.5, broadcast), uTime.x
            (0x1000u << 16) | 3u, 1, .. Op(7, 0), .. Op(4, 0),              // mov3 c0.xyz = temp[0..2]
            0xF0F0F0F0, 0x0F0F0F0F,
        ];
        byte[] fxlc = fxlcWords.SelectMany(v => BitConverter.GetBytes(v)).ToArray();

        // PRSI after fourcc: words 0..5 header, word 6 = mapCount (byte offset 24), words 7..8 = (reg, count)
        byte[] prsi = new uint[] { 0, 0, 0, 0, 0, 0, 1, 0, 1 }.SelectMany(v => BitConverter.GetBytes(v)).ToArray();

        return BuildPresCommentBlock(ctab, prsi, clit, fxlc);
    }

    internal static byte[] WrapInPixelShader(params byte[][] commentBlocks)
    {
        var bytes = new List<byte>(BitConverter.GetBytes(0xFFFF0200u));
        foreach (byte[] cb in commentBlocks)
            bytes.AddRange(cb);
        // mov oC0, c0
        bytes.AddRange(BitConverter.GetBytes(0x02000001u));
        bytes.AddRange(BitConverter.GetBytes(0x800F0800u));
        bytes.AddRange(BitConverter.GetBytes(0xA0E40000u));
        bytes.AddRange(BitConverter.GetBytes(0x0000FFFFu));
        return bytes.ToArray();
    }

    [Fact]
    public void ExtractPreshaders_FindsBlock_AndParsesPrsiMapCountAtWord6()
    {
        byte[] effect = BuildSamplePresBlock();
        PreshaderProgram program = Assert.Single(PreshaderDisassembler.ExtractPreshaders(effect));
        Assert.Equal(2, program.Instructions.Count);
        Assert.Equal(8, program.Literals.Count);
        Assert.Equal(0.5, program.Literals[4]);
        ShaderConstant sym = Assert.Single(program.Symbols);
        Assert.Equal("uTime", sym.Name);
        Assert.Equal((0, 1), Assert.Single(program.OutputMap));
    }

    [Fact]
    public void ExtractPreshaders_EmptyInput()
    {
        Assert.Empty(PreshaderDisassembler.ExtractPreshaders([]));
        Assert.Empty(PreshaderDisassembler.ExtractPreshaders([1, 2, 3]));
    }

    [Fact]
    public void Preshader_PreservesScalarOpcodeFlagAndLastOperandIsDestination()
    {
        PreshaderProgram program = PreshaderDisassembler.ExtractPreshaders(BuildSamplePresBlock()).Single();

        PreshaderInstruction mul = program.Instructions[0];
        Assert.Equal(0xA050, mul.Opcode);
        Assert.True(mul.IsScalarOpcode);
        Assert.Equal(3, mul.ElementCount);

        Assert.Equal(7, mul.Destination.Type); // TEMP, NOT Sources[0]
        Assert.Equal(0, mul.Destination.Index);
        Assert.Collection(
            mul.Sources,
            src0 => { Assert.Equal(1, src0.Type); Assert.Equal(4, src0.Index); },
            src1 => { Assert.Equal(2, src1.Type); Assert.Equal(0, src1.Index); });

        string text = PreshaderDisassembler.Disassemble(program, 0);
        Assert.Contains("mul_s", text, StringComparison.Ordinal);
        Assert.Contains("0.5", text, StringComparison.Ordinal);
        Assert.Contains("uTime", text, StringComparison.Ordinal);
        Assert.DoesNotContain("lit[", text, StringComparison.Ordinal); // literal index 4 is in range
    }

    [Fact]
    public void Preshader_FoldsConstantsToCRegisters()
    {
        PreshaderProgram program = PreshaderDisassembler.ExtractPreshaders(BuildSamplePresBlock()).Single();
        var folded = PreshaderDisassembler.FoldConstants(program);
        Assert.Equal("0.5 * uTime.xyz", folded["c0.xyz"]);
    }

    [Fact]
    public void ShaderBlob_ParsesItsOwnEmbeddedPreshader_WithoutIndexShift()
    {
        byte[] noPresShader = WrapInPixelShader();
        byte[] withPresShader = WrapInPixelShader(BuildSamplePresBlock());

        ShaderBlob first = ShaderDisassembler.ParseShaderBytecode(noPresShader)!;
        ShaderBlob second = ShaderDisassembler.ParseShaderBytecode(withPresShader)!;
        Assert.NotNull(second);
        Assert.Null(first.Preshader);
        Assert.NotNull(second.Preshader);
        Assert.Single(second.Preshader!.Instructions, i => i.ElementCount == 3 && i.BaseOpcode == 0x1000);
    }

    [Fact]
    public void Disassemble_AnnotatesUnknownOpcodes()
    {
        byte[] effect = BuildSamplePresBlock();
        for (int i = 0; i + 4 <= effect.Length; i += 4)
        {
            uint token = BitConverter.ToUInt32(effect, i);
            if ((token >> 16) == 0xA050 && (token & 0xFF) == 3)
            {
                BitConverter.GetBytes((token & 0xFFFFu) | (0x9900u << 16)).CopyTo(effect, i);
                break;
            }
        }

        PreshaderProgram program = PreshaderDisassembler.ExtractPreshaders(effect).Single();
        string text = PreshaderDisassembler.Disassemble(program, 0);
        Assert.Contains("op_0x9900", text, StringComparison.Ordinal);
    }

    [Fact]
    public void FoldConstants_ComputesReciprocalRatiosLikeFilterCrt()
    {
        byte[] ctab = BuildCtabBytes(0x46580201, [("uImageSize0", 2, 0, 1, 2), ("uSceneSize", 2, 1, 1, 2)]);
        static uint[] Op(uint table, uint index) => [0, table, index];
        uint[] words =
        [
            6,
            (0x1030u << 16) | 1u, 1, .. Op(2, 4), .. Op(7, 0),               // rcp1 temp0 = uSceneSize.x
            (0x1030u << 16) | 1u, 1, .. Op(2, 5), .. Op(7, 1),               // rcp1 temp1 = uSceneSize.y
            (0x2050u << 16) | 2u, 2, .. Op(7, 0), .. Op(2, 0), .. Op(7, 4),  // mul2 temp4 = temp0, uImageSize0.xy
            (0x1030u << 16) | 1u, 1, .. Op(7, 4), .. Op(4, 4),               // rcp1 out[4] = temp4 -> c1.x
            (0x1030u << 16) | 1u, 1, .. Op(7, 5), .. Op(4, 5),               // rcp1 out[5] = temp5 -> c1.y
            (0x1000u << 16) | 2u, 1, .. Op(7, 4), .. Op(4, 0),               // mov2 out[0..1] = temp4..5 -> c0.xy
            0xF0F0F0F0, 0x0F0F0F0F,
        ];
        byte[] fxlc = words.SelectMany(v => BitConverter.GetBytes(v)).ToArray();
        byte[] clit = BitConverter.GetBytes(0u);
        byte[] prsi = new uint[] { 0, 0, 0, 2, 0, 0, 1, 0, 2 }.SelectMany(v => BitConverter.GetBytes(v)).ToArray();
        byte[] pres = BuildPresCommentBlock(ctab, prsi, clit, fxlc);

        PreshaderProgram program = Assert.Single(PreshaderDisassembler.ExtractPreshaders(pres));
        var folded = PreshaderDisassembler.FoldConstants(program);
        Assert.Equal("uImageSize0.xy / uSceneSize.xy", folded["c0.xy"]);
        Assert.Equal("uSceneSize.xy / uImageSize0.xy", folded["c1.xy"]);
    }
}
