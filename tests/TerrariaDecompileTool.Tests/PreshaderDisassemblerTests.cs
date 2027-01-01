using TerrariaDecompileTool.Core;
using Xunit;

namespace TerrariaDecompileTool.Tests;

public class PreshaderDisassemblerTests
{
    /// <summary>
    /// Builds a minimal PRES comment block: header, CTAB with one symbol
    /// (uTime at c0), PRSI, CLIT with two literals, and an FXLC program
    /// computing temp0 = uTime.x * 0.5 stored into literal slot 1.
    /// </summary>
    private static byte[] BuildSampleEffect()
    {
        IEnumerable<byte> Comment(uint fourCc, byte[] body)
        {
            uint sizeWords = (uint)((4 + body.Length + 3) / 4);
            uint token = (sizeWords << 16) | 0xFFFE;
            var bytes = new List<byte>(BitConverter.GetBytes(token));
            bytes.AddRange(BitConverter.GetBytes(fourCc));
            bytes.AddRange(body);
            // Pad to sizeWords total (including the fourcc word).
            int current = 4 + body.Length;
            while (current < sizeWords * 4)
            {
                bytes.Add(0);
                current++;
            }

            return bytes;
        }

        static byte[] U32(uint v) => BitConverter.GetBytes(v);
        static byte[] F64(double v) => BitConverter.GetBytes(v);
        static byte[] Many(params uint[] values) => values.SelectMany(U32).ToArray();

        // CTAB (offsets relative to the byte after the fourcc):
        // size, creator, version, symbolCount, infoOffset, flags, target.
        byte[] ctab;
        {
            string name = "uTime";
            var nameBytes = new List<byte>(System.Text.Encoding.ASCII.GetBytes(name)) { 0 };
            // 7 header words + one 20-byte entry + name string.
            var body = new List<byte>();
            body.AddRange(Many(28, 0x50, 0x46580201, 1, 28, 0, 0));
            body.AddRange(Many((uint)(7 * 4 + 20))); // name offset (relative to after-fourcc)
            body.AddRange(BitConverter.GetBytes((ushort)2)); // register set: float
            body.AddRange(BitConverter.GetBytes((ushort)0)); // register index c0
            body.AddRange(BitConverter.GetBytes((ushort)1)); // register count
            body.AddRange(BitConverter.GetBytes((ushort)0)); // reserved
            body.AddRange(Many(0));                          // type info offset (none)
            body.AddRange(Many(0));                          // default value offset
            body.AddRange(nameBytes);
            // Creator string at offset 4 (points back into header, unused by parser).
            ctab = body.ToArray();
        }

        // CLIT: 2 literals: 0.5 (written by the program) and 1.0.
        byte[] clit = Many(2).Concat(F64(0.5)).Concat(F64(1.0)).ToArray();

        // FXLC: 1 instruction: mul1 lit[1] = uTime.x, 0.5
        //   opcode token: 0xA050 scalar mul, element count 1
        //   operand count-1 = 2 (dst + 2 sources)
        //   dst:  subops=0, type=LITERAL(1), index=1
        //   src0: subops=0, type=INPUT(2), index=0   (uTime.x)
        //   src1: subops=0, type=LITERAL(1), index=0 (0.5)
        byte[] fxlc = Many(
            1,
            (0xA050u << 16) | 1u,
            2,
            0, 1, 1,
            0, 2, 0,
            0, 1, 0,
            0xF0F0F0F0, 0x0F0F0F0F);

        // PRSI: 8 header words + one (register=0, count=1) output map pair.
        byte[] prsi = Many(0, 0, 0, 0, 0, 0, 0, 1, 0, 1);

        // Assemble the PRES comment: 'PRES' + version + the four sub-blocks.
        var presBody = new List<byte>();
        presBody.AddRange(BitConverter.GetBytes(0x53455250u)); // PRES
        presBody.AddRange(BitConverter.GetBytes(0x46580201u)); // fx_2_1
        foreach (var (fourCc, body) in new[] { ((uint)0x42415443, ctab), ((uint)0x49535250, prsi), ((uint)0x434C5846, fxlc), ((uint)0x54494C43, clit) })
            presBody.AddRange(Comment(fourCc, body));

        // Wrap in the outer comment token the shader token stream carries.
        uint outerWords = (uint)((4 + presBody.Count + 3) / 4);
        var pres = new List<byte>(BitConverter.GetBytes((outerWords << 16) | 0xFFFE));
        pres.AddRange(presBody);
        // The word count covers the data after the token: total = 4 + words*4.
        while (pres.Count < 4 + outerWords * 4)
            pres.Add(0);

        return pres.ToArray();
    }

    [Fact]
    public void ExtractPreshaders_FindsBlock()
    {
        byte[] effect = BuildSampleEffect();
        IReadOnlyList<PreshaderProgram> programs = PreshaderDisassembler.ExtractPreshaders(effect);
        PreshaderProgram program = Assert.Single(programs);
        Assert.Single(program.Instructions);
        Assert.Equal(2, program.Literals.Count);
        Assert.Single(program.Symbols);
        Assert.Equal("uTime", program.Symbols[0].Name);
    }

    [Fact]
    public void ExtractPreshaders_EmptyInput()
    {
        Assert.Empty(PreshaderDisassembler.ExtractPreshaders([]));
        Assert.Empty(PreshaderDisassembler.ExtractPreshaders([1, 2, 3]));
    }

    [Fact]
    public void Disassemble_ShowsSymbolicNamesAndLiterals()
    {
        byte[] effect = BuildSampleEffect();
        PreshaderProgram program = PreshaderDisassembler.ExtractPreshaders(effect).Single();
        string text = PreshaderDisassembler.Disassemble(program, 0);

        Assert.Contains("mul1", text, StringComparison.Ordinal);
        Assert.Contains("uTime.x", text, StringComparison.Ordinal);
        Assert.Contains("lit[1]", text, StringComparison.Ordinal);
        Assert.Contains("0.5", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Disassemble_AnnotatesUnknownOpcodes()
    {
        byte[] effect = BuildSampleEffect();
        // Corrupt the opcode family to an unknown value (keep element count).
        // FXLC starts after PRES(4) + version(4) + CTAB comment + PRSI comment;
        // locate the 0xA050 opcode token and mask it.
        for (int i = 0; i + 4 <= effect.Length; i += 4)
        {
            uint token = BitConverter.ToUInt32(effect, i);
            if ((token >> 16) == 0xA050 && (token & 0xFF) == 1)
            {
                // Replace the opcode family (bits 16..31) with an undefined one.
                BitConverter.GetBytes(((token & 0xFFFFu) | (0x9900u << 16))).CopyTo(effect, i);
                break;
            }
        }

        PreshaderProgram program = PreshaderDisassembler.ExtractPreshaders(effect).Single();
        string text = PreshaderDisassembler.Disassemble(program, 0);
        Assert.Contains("unknown opcode", text, StringComparison.Ordinal);
    }
}
