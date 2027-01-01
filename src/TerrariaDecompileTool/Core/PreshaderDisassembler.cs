// Disassembles the preshaders embedded in XNA 4 / D3DX9 compiled Effect
// binaries (the "PRES" comment blocks alongside the regular ps_/vs_ byte
// code). A preshader is a small register-machine program the effects
// framework runs on the CPU once per frame to precompute constant
// registers (e.g. half-pixel offsets from uImageSize, animation phases
// from uTime) before the GPU shader executes.
//
// Layout reference: the block structure (PRES/CTAB/PRSI/FXLC/CLIT) and the
// instruction encoding follow the format understood by MojoShader's
// parse_preshader (MIT, Copyright Ryan C. Gordon) and Wine's d3dx9
// implementation; the opcode table mirrors
// MOJOSHADER_PRESHADEROP_* from mojoshader_effects.h.

using System.Globalization;
using System.Text;

namespace TerrariaDecompileTool.Core;

/// <summary>A disassembled preshader program.</summary>
public sealed record PreshaderProgram(
    IReadOnlyList<PreshaderInstruction> Instructions,
    IReadOnlyList<double> Literals,
    IReadOnlyList<ShaderConstant> Symbols,
    IReadOnlyList<(int Register, int Count)> OutputMap);

/// <summary>A single preshader instruction: destination and source operands.</summary>
public sealed record PreshaderInstruction(int Opcode, int ElementCount, IReadOnlyList<PreshaderOperand> Operands);

/// <summary>An operand of a preshader instruction.</summary>
public sealed record PreshaderOperand(int Type, int Index);

public static class PreshaderDisassembler
{
    //=========== CONSTANTS ===========
    #region Constants

    private const uint PresFourCc = 0x53455250; // 'PRES'
    private const uint CommentMarker = 0x0000FFFE;
    private const uint EndMarker0 = 0xF0F0F0F0;
    private const uint EndMarker1 = 0x0F0F0F0F;

    // Operand types (MOJOSHADER_PRESHADEROPERAND_*).
    private const int OperandLiteral = 1;
    private const int OperandInput = 2;
    private const int OperandOutput = 4;
    private const int OperandTemp = 7;

    // Opcodes: (name, source operand count). Scalar variants treat their first
    // source as a single element broadcast across the destination elements.
    private static readonly Dictionary<int, (string Name, int Sources)> Opcodes = new()
    {
        [0x1000] = ("mov", 1),
        [0x1010] = ("neg", 1),
        [0x1030] = ("rcp", 1),
        [0x1040] = ("frc", 1),
        [0x1050] = ("exp", 1),
        [0x1060] = ("log", 1),
        [0x1070] = ("rsq", 1),
        [0x1080] = ("sin", 1),
        [0x1090] = ("cos", 1),
        [0x10A0] = ("asin", 1),
        [0x10B0] = ("acos", 1),
        [0x10C0] = ("atan", 1),
        [0x2000] = ("min", 2),
        [0x2010] = ("max", 2),
        [0x2020] = ("lt", 2),
        [0x2030] = ("ge", 2),
        [0x2040] = ("add", 2),
        [0x2050] = ("mul", 2),
        [0x2060] = ("atan2", 2),
        [0x2080] = ("div", 2),
        [0x3000] = ("cmp", 3),
        [0x3010] = ("movc", 3),
        [0x5000] = ("dot", 2),
        [0x5020] = ("noise", 2),
        [0xA000] = ("min_s", 2),
        [0xA010] = ("max_s", 2),
        [0xA020] = ("lt_s", 2),
        [0xA030] = ("ge_s", 2),
        [0xA040] = ("add_s", 2),
        [0xA050] = ("mul_s", 2),
        [0xA060] = ("atan2_s", 2),
        [0xA080] = ("div_s", 2),
        [0xD000] = ("dot_s", 2),
        [0xD020] = ("noise_s", 2),
    };

    private const int ScalarOpcodeBase = 0xA000;

    #endregion
    //=========== PARSING ==========
    #region Parsing

    /// <summary>
    /// Scans an XNA effect payload for all PRES comment blocks and parses each
    /// into a <see cref="PreshaderProgram"/>. Returns programs in file order;
    /// each corresponds to the technique pass whose byte code precedes it.
    /// </summary>
    public static IReadOnlyList<PreshaderProgram> ExtractPreshaders(byte[] effectData)
    {
        var programs = new List<PreshaderProgram>();

        int offset = 0;
        int length = effectData.Length;

        while (offset + 12 <= length)
        {
            uint token = ReadUInt32(effectData, offset);
            if ((token & 0xFFFF) != CommentMarker)
            {
                offset += 4;
                continue;
            }

            int sizeWords = (int)((token >> 16) & 0xFFFF);
            int bodyStart = offset + 8; // skip comment token + fourcc/version word
            int bodyEnd = offset + 4 + sizeWords * 4;
            if (sizeWords < 2 || bodyEnd > length)
            {
                offset += 4;
                continue;
            }

            uint fourCc = ReadUInt32(effectData, offset + 4);
            if (fourCc == PresFourCc)
            {
                try
                {
                    programs.Add(ParsePreshader(effectData, bodyStart, bodyEnd));
                }
                catch (ArgumentException)
                {
                    // Malformed block: skip rather than abort the whole scan.
                }
            }

            offset = bodyEnd;
        }

        return programs;
    }

    private static PreshaderProgram ParsePreshader(byte[] data, int start, int end)
    {
        // Header: 'PRES' + version word (0x46580201 / 0x46580200 = fx_2_1).
        uint version = ReadUInt32(data, start);
        if (version is not (0x46580201 or 0x46580200))
            throw new ArgumentException($"Unsupported preshader version 0x{version:X}.");

        byte[]? ctab = null;
        byte[]? prsi = null;
        byte[]? fxlc = null;
        byte[]? clit = null;

        int cursor = start + 4;
        while (cursor + 8 <= end)
        {
            uint subToken = ReadUInt32(data, cursor);
            if ((subToken & 0xFFFF) != CommentMarker)
                throw new ArgumentException("Bogus preshader sub-block.");

            int subWords = (int)((subToken >> 16) & 0xFFFF);
            int subEnd = cursor + 4 + subWords * 4;
            if (subEnd > end)
                throw new ArgumentException("Truncated preshader sub-block.");

            uint id = ReadUInt32(data, cursor + 4);
            switch (id)
            {
                case 0x42415443: ctab = data[(cursor + 8)..subEnd]; break; // CTAB
                case 0x49535250: prsi = data[(cursor + 8)..subEnd]; break; // PRSI
                case 0x434C5846: fxlc = data[(cursor + 8)..subEnd]; break; // FXLC
                case 0x54494C43: clit = data[(cursor + 8)..subEnd]; break; // CLIT
            }

            cursor = subEnd;
        }

        if (fxlc == null || clit == null)
            throw new ArgumentException("Preshader missing FXLC or CLIT block.");

        // CLIT: literal count followed by count IEEE doubles.
        var literals = new List<double>();
        {
            int count = ReadInt32(clit, 0);
            if (count < 0 || 4 + count * 8 > clit.Length)
                throw new ArgumentException("Bogus CLIT block.");
            for (int i = 0; i < count; i++)
                literals.Add(BitConverter.Int64BitsToDouble(ReadInt64(clit, 4 + i * 8)));
        }

        // PRSI: several header words, then an output register map of
        // (register, count) pairs; word 7 holds the pair count.
        var outputMap = new List<(int Register, int Count)>();
        if (prsi != null && prsi.Length >= 32)
        {
            int mapCount = ReadInt32(prsi, 24);
            if (mapCount >= 0 && 28 + mapCount * 8 <= prsi.Length)
            {
                for (int i = 0; i < mapCount; i++)
                    outputMap.Add((ReadInt32(prsi, 28 + i * 8), ReadInt32(prsi, 32 + i * 8)));
            }
        }

        // CTAB symbols use the same layout as shader CTABs: header of 7 words
        // (relative to the byte after the fourcc), then 20-byte entries.
        var symbols = new List<ShaderConstant>();
        if (ctab != null && ctab.Length >= 32 && ReadInt32(ctab, 0) >= 28)
        {
            int count = ReadInt32(ctab, 12);
            int infoOffset = ReadInt32(ctab, 16);
            for (int i = 0; i < count; i++)
            {
                int at = infoOffset + i * 20;
                if (at + 20 > ctab.Length)
                    break;

                int nameOffset = ReadInt32(ctab, at);
                int registerIndex = ReadInt16(ctab, at + 6);
                int registerCount = ReadInt16(ctab, at + 8);
                int typeOffset = ReadInt32(ctab, at + 12);

                string name = ReadCString(ctab, nameOffset);
                string className = "unknown";
                string typeName = "unknown";
                if (typeOffset > 0 && typeOffset + 16 <= ctab.Length)
                {
                    int classInfo = ReadInt16(ctab, typeOffset);
                    int typeInfo = ReadInt16(ctab, typeOffset + 2);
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

                symbols.Add(new ShaderConstant(name, registerIndex, registerCount, typeName, className));
            }
        }

        // FXLC: instruction count, then instructions:
        //   [0] opcode token: bits 16..26 opcode family, bits 0..7 element count
        //   [1] source operand count - 1 (destination excluded)
        //   then per operand: [subOperand word][2*subOperand words][type][index]
        int instructionCount = ReadInt32(fxlc, 0);
        if (instructionCount < 0)
            throw new ArgumentException("Bogus FXLC instruction count.");

        var words = new uint[fxlc.Length / 4];
        for (int i = 0; i < words.Length; i++)
            words[i] = ReadUInt32(fxlc, i * 4);

        var instructions = new List<PreshaderInstruction>();
        int pos = 1;
        for (int inst = 0; inst < instructionCount && pos + 1 < words.Length; inst++)
        {
            uint opcodeToken = words[pos];
            int opcodeFamily = (int)((opcodeToken >> 16) & 0x7FF0);
            int elementCount = (int)(opcodeToken & 0xFF);
            int operandCount = (int)words[pos + 1] + 1;
            pos += 2;

            var operands = new List<PreshaderOperand>();
            for (int o = 0; o < operandCount && pos < words.Length; o++)
            {
                int subOperands = (int)Math.Min(words[pos], (uint)words.Length);
                pos += 1 + subOperands * 2;
                if (pos + 1 >= words.Length)
                    throw new ArgumentException("Truncated FXLC operand.");

                int type = (int)words[pos];
                int index = (int)words[pos + 1];
                pos += 2;
                operands.Add(new PreshaderOperand(type, index));
            }

            instructions.Add(new PreshaderInstruction(opcodeFamily, elementCount, operands));
        }

        return new PreshaderProgram(instructions, literals, symbols, outputMap);
    }

    #endregion
    //=========== DISASSEMBLING ==========
    #region Disassembling

    /// <summary>Formats a parsed preshader as readable pseudo-assembly.</summary>
    public static string Disassemble(PreshaderProgram program, int index)
    {
        var sb = new StringBuilder();

        if (program.Symbols.Count > 0)
        {
            sb.Append("// Inputs: ");
            sb.AppendLine(string.Join(", ", program.Symbols.Select(s =>
                $"{s.Name} (c{s.Register}{(s.RegisterCount > 1 ? "..c" + (s.Register + s.RegisterCount - 1) : "")})")));
        }

        if (program.OutputMap.Count > 0)
        {
            sb.Append("// Outputs: ");
            sb.AppendLine(string.Join(", ", program.OutputMap.Select(o =>
                $"out[{o.Register * 4}..{o.Register * 4 + o.Count * 4 - 1}]")));
        }

        for (int i = 0; i < program.Instructions.Count; i++)
        {
            PreshaderInstruction inst = program.Instructions[i];
            (string name, int sources) = Opcodes.TryGetValue(inst.Opcode, out var op)
                ? op
                : ($"op_0x{inst.Opcode:X}", Math.Max(0, inst.Operands.Count - 1));

            sb.Append($"  {i,3}: {name}{inst.ElementCount} ");
            sb.Append(FormatOperand(inst.Operands[0], program, isDestination: true, scalarOpcode: false));
            sb.Append(" = ");
            bool scalar = inst.Opcode >= ScalarOpcodeBase;
            for (int s = 1; s < inst.Operands.Count; s++)
            {
                if (s > 1)
                    sb.Append(", ");
                sb.Append(FormatOperand(inst.Operands[s], program, isDestination: false, scalarOpcode: scalar && s == 1));
            }

            if (!Opcodes.ContainsKey(inst.Opcode))
                sb.Append("   ; unknown opcode");
            sb.AppendLine();
        }

        if (program.Literals.Count > 0)
        {
            sb.Append($"  // literals[{program.Literals.Count}]: ");
            sb.AppendLine(string.Join(", ", program.Literals.Select(l => l.ToString("R", CultureInfo.InvariantCulture))));
        }

        _ = index;
        return sb.ToString();
    }

    private static string FormatOperand(PreshaderOperand operand, PreshaderProgram program, bool isDestination, bool scalarOpcode)
    {
        // Destination writes to the literal pool are allowed: the preshader
        // mutates CLIT entries in place and the result is uploaded as a
        // constant. Show the slot rather than the (stale) initial value.
        if (isDestination && operand.Type == OperandLiteral)
            return $"lit[{operand.Index}]";

        string reference = operand.Type switch
        {
            OperandLiteral => FormatLiteral(program, operand.Index),
            OperandInput => FormatSymbolReference(program, operand.Index, "in"),
            OperandOutput => FormatOutputReference(program, operand.Index),
            OperandTemp => $"temp{operand.Index}",
            _ => $"?{operand.Type}[{operand.Index}]",
        };

        if (scalarOpcode)
        {
            // A scalar source feeds every destination element.
            return reference;
        }

        _ = isDestination;
        return reference;
    }

    private static string FormatLiteral(PreshaderProgram program, int index)
    {
        if (index < program.Literals.Count)
            return program.Literals[index].ToString("R", CultureInfo.InvariantCulture);
        return $"lit[{index}]";
    }

    private static string FormatSymbolReference(PreshaderProgram program, int index, string fallback)
    {
        foreach (ShaderConstant symbol in program.Symbols)
        {
            int baseIndex = symbol.Register * 4;
            int count = symbol.RegisterCount * 4;
            if (index >= baseIndex && index < baseIndex + count)
            {
                int component = index - baseIndex;
                string componentSuffix = count > 1 ? $".{GetSwizzleComponent(component % 4)}" : string.Empty;
                return $"{symbol.Name}{componentSuffix}";
            }
        }

        return $"{fallback}[{index}]";
    }

    private static string FormatOutputReference(PreshaderProgram program, int index)
    {
        foreach ((int register, int count) in program.OutputMap)
        {
            int baseIndex = register * 4;
            int total = count * 4;
            if (index >= baseIndex && index < baseIndex + total)
            {
                return $"out[{index}]";
            }
        }

        return $"out[{index}]";
    }

    private static string GetSwizzleComponent(int component)
    {
        return component switch
        {
            0 => "x",
            1 => "y",
            2 => "z",
            3 => "w",
            _ => "?",
        };
    }

    #endregion
    //=========== UTILITIES ==========
    #region Utilities

    private static uint ReadUInt32(byte[] data, int offset)
        => data[offset]
         | (uint)data[offset + 1] << 8
         | (uint)data[offset + 2] << 16
         | (uint)data[offset + 3] << 24;

    private static int ReadInt32(byte[] data, int offset)
        => (int)ReadUInt32(data, offset);

    private static long ReadInt64(byte[] data, int offset)
        => ReadUInt32(data, offset)
         | (long)ReadUInt32(data, offset + 4) << 32;

    private static int ReadInt16(byte[] data, int offset)
        => (short)(data[offset] | data[offset + 1] << 8);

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
}
