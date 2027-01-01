// Disassembles and symbolically folds the preshaders embedded in XNA 4 / D3DX9
// compiled Effect binaries ("PRES" comment blocks inside a shader's token stream).
//
// A preshader is a small branch-free register-machine program run on the CPU to
// precompute constant registers (cN) from uniform parameters before the GPU
// shader executes. Its bytecode lives in FXLC, literals in CLIT (IEEE doubles),
// input names/registers in CTAB, and output-register metadata in PRSI.
//
// Semantics verified against MojoShader (mojoshader.c parse_preshader,
// mojoshader_effects.c run_preshader) and Wine's d3dx9_36/preshader.c:
//   * FXLC instruction token: bits 16..31 = opcode word (bit 15 of that word,
//     0x8000 -> token bit 31, is the scalar-broadcast flag), bits 0..7 = element count.
//   * Each instruction stores its operands with the DESTINATION LAST; all
//     preceding operands are sources.
//   * A scalar opcode (opcode word >= 0xA000) broadcasts its FIRST source only.
//   * INPUT and OUTPUT offsets are flat component indices: component i of a vec4
//     register r lives at r*4 + i, so OUTPUT index k writes GPU constant c(k/4) component (k%4).

using System.Globalization;
using System.Text;

namespace TerrariaDecompileTool.Core;

/// <summary>A parsed preshader program.</summary>
public sealed record PreshaderProgram(
    IReadOnlyList<PreshaderInstruction> Instructions,
    IReadOnlyList<double> Literals,
    IReadOnlyList<ShaderConstant> Symbols,
    IReadOnlyList<(int Register, int Count)> OutputMap);

/// <summary>
/// A single preshader instruction. Operands are stored in file order:
/// sources first, destination in the LAST position.
/// </summary>
public sealed record PreshaderInstruction(int Opcode, int ElementCount, IReadOnlyList<PreshaderOperand> Operands)
{
    public bool IsScalarOpcode => (Opcode & 0x8000) != 0;

    public PreshaderOperand Destination => Operands[^1];

    public IEnumerable<PreshaderOperand> Sources => Operands.Take(Operands.Count - 1);

    /// <summary>Opcode without the scalar-broadcast flag (e.g. 0x2040 for both add and add_s).</summary>
    public int BaseOpcode => Opcode & 0x7FFF;
}

/// <summary>
/// A preshader operand. <paramref name="Index"/> is a flat component index into
/// its table (CLIT, float input registers, output constant registers, or temps).
/// Optional <paramref name="ArrayTable"/>/<paramref name="ArrayOffset"/> describe
/// indirect (array-element) addressing when present.
/// </summary>
public sealed record PreshaderOperand(
    int Type,
    int Index,
    int? ArrayTable = null,
    int? ArrayOffset = null)
{
    public bool IsIndexed => ArrayTable.HasValue;
}

public static class PreshaderDisassembler
{
    private const uint PresFourCc = 0x53455250; // 'PRES'
    private const uint CommentMarker = 0x0000FFFE;
    private const uint EndToken = 0x0000FFFF;

    // Operand types (D3DX preshader register tables).
    internal const int OperandLiteral = 1;
    internal const int OperandInput = 2;
    internal const int OperandOutput = 4;
    internal const int OperandOutputBool = 5;
    internal const int OperandOutputInt = 6;
    internal const int OperandTemp = 7;

    // Opcodes (opcode word in bits 16..31 of the FXLC instruction token).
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

    //=========== PUBLIC PARSING API ==========

    /// <summary>
    /// Scans an XNA effect payload for all PRES comment blocks and parses each
    /// into a <see cref="PreshaderProgram"/>. Prefer obtaining preshaders from
    /// <see cref="ShaderBlob.Preshader"/> (parsed in place per shader) whenever
    /// possible so each preshader stays paired with its owning shader.
    /// </summary>
    public static IReadOnlyList<PreshaderProgram> ExtractPreshaders(byte[] effectData)
    {
        var programs = new List<PreshaderProgram>();
        int offset = 0;
        while (offset + 8 <= effectData.Length)
        {
            uint token = ReadUInt32(effectData, offset);
            if ((token & 0xFFFF) != CommentMarker || (token & 0x80000000) != 0)
            {
                offset += 4;
                continue;
            }

            int sizeWords = (int)((token >> 16) & 0x7FFF);
            int blockEnd = offset + 4 + sizeWords * 4;
            if (sizeWords < 2 || blockEnd > effectData.Length)
            {
                offset += 4;
                continue;
            }

            if (ReadUInt32(effectData, offset + 4) == PresFourCc)
            {
                PreshaderProgram? program = ParseCommentBody(effectData, offset + 4, blockEnd);
                if (program != null)
                    programs.Add(program);
            }

            offset = blockEnd;
        }
        return programs;
    }

    /// <summary>
    /// Parses a PRES comment body that starts at <paramref name="bodyStart"/> with the
    /// 'PRES' fourcc, ending (exclusive) at <paramref name="blockEnd"/> (right after the
    /// padded comment block). Also tolerates trailing non-comment padding/0xFFFF tokens.
    /// </summary>
    public static PreshaderProgram? ParseCommentBody(byte[] data, int bodyStart, int blockEnd)
    {
        try
        {
            if (bodyStart + 8 > blockEnd || blockEnd > data.Length)
                return null;
            if (ReadUInt32(data, bodyStart) != PresFourCc)
                return null;
            uint version = ReadUInt32(data, bodyStart + 4);
            if (version is not (0x46580201 or 0x46580200))
                return null;

            byte[]? ctab = null;
            byte[]? prsi = null;
            byte[]? fxlc = null;
            byte[]? clit = null;

            int cursor = bodyStart + 8;
            while (cursor + 4 <= blockEnd)
            {
                uint subToken = ReadUInt32(data, cursor);
                if (subToken == EndToken)
                    break; // standalone preshaders can carry an EOS token inside the block
                if ((subToken & 0xFFFF) != CommentMarker || (subToken & 0x80000000) != 0)
                    break; // zero padding or end of sub-blocks

                int subWords = (int)((subToken >> 16) & 0x7FFF);
                int subEnd = cursor + 4 + subWords * 4;
                if (subWords < 1 || subEnd > blockEnd)
                    throw new ArgumentException("Truncated preshader sub-block.");

                if (subWords > 1)
                {
                    uint id = ReadUInt32(data, cursor + 4);
                    // Store the sub-block contents AFTER its fourcc word.
                    byte[] body = data[(cursor + 8)..subEnd];
                    switch (id)
                    {
                        case 0x42415443: ctab = body; break; // 'CTAB'
                        case 0x49535250: prsi = body; break; // 'PRSI'
                        case 0x434C5846: fxlc = body; break; // 'FXLC'
                        case 0x54494C43: clit = body; break; // 'CLIT'
                    }
                }

                cursor = subEnd;
            }

            if (fxlc == null || clit == null || ctab == null)
                return null;

            return ParseBlocks(ctab, prsi, fxlc, clit);
        }
        catch (Exception ex) when (ex is ArgumentException or IndexOutOfRangeException or OverflowException)
        {
            return null;
        }
    }

    private static PreshaderProgram ParseBlocks(byte[] ctab, byte[]? prsi, byte[] fxlc, byte[] clit)
    {
        // CLIT body (after fourcc): [literalCount][count doubles]
        var literals = new List<double>();
        {
            int count = ReadInt32(clit, 0);
            if (count < 0 || count > (clit.Length - 4) / 8)
                throw new ArgumentException("Bogus CLIT block.");
            for (int i = 0; i < count; i++)
                literals.Add(BitConverter.Int64BitsToDouble(ReadInt64(clit, 4 + i * 8)));
        }

        // PRSI body (after fourcc): tokens[0..6] here correspond to MojoShader's
        // prsi.tokens[1..7] (since MojoShader keeps the fourcc at tokens[0]).
        // MojoShader reads output_map_count = prsi.tokens[7] and pairs starting at tokens[8].
        // tokens[7] (including fourcc) is byte offset 7*4 = 28 INCLUDING fourcc, i.e.
        // byte offset 6*4 = 24 AFTER fourcc.
        var outputMap = new List<(int Register, int Count)>();
        if (prsi != null && prsi.Length >= 28)
        {
            int mapCount = ReadInt32(prsi, 24);
            if (mapCount >= 0 && mapCount <= (prsi.Length - 28) / 8)
            {
                for (int i = 0; i < mapCount; i++)
                    outputMap.Add((ReadInt32(prsi, 28 + i * 8), ReadInt32(prsi, 32 + i * 8)));
            }
        }

        var symbols = ShaderDisassembler.ParseCtabSymbols(ctab, 0x46580201);

        // FXLC body (after fourcc): [instructionCount], then instructions.
        int instructionCount = ReadInt32(fxlc, 0);
        if (instructionCount < 0 || instructionCount > (fxlc.Length - 4) / 8)
            throw new ArgumentException("Bogus FXLC instruction count.");

        var words = new uint[fxlc.Length / 4];
        for (int i = 0; i < words.Length; i++)
            words[i] = ReadUInt32(fxlc, i * 4);

        var instructions = new List<PreshaderInstruction>(instructionCount);
        int pos = 1;
        for (int inst = 0; inst < instructionCount; inst++)
        {
            if (pos + 2 > words.Length)
                throw new ArgumentException("Truncated FXLC instruction header.");

            uint opcodeToken = words[pos];
            int opcodeWord = (int)((opcodeToken >> 16) & 0xFFFF); // keep scalar flag bit 15 (0x8000)
            int elementCount = (int)(opcodeToken & 0xFF);
            int sourceCount = (int)words[pos + 1];
            int operandCount = sourceCount + 1; // +1 for destination (last)
            if (operandCount < 1 || operandCount > 8)
                throw new ArgumentException("Bogus FXLC operand count.");
            pos += 2;

            var operands = new List<PreshaderOperand>(operandCount);
            for (int o = 0; o < operandCount; o++)
            {
                if (pos + 3 > words.Length)
                    throw new ArgumentException("Truncated FXLC operand.");

                uint numArrays = words[pos];
                int type = (int)words[pos + 1];
                int index = (int)words[pos + 2];
                if (numArrays == 0)
                {
                    pos += 3;
                    operands.Add(new PreshaderOperand(type, index));
                }
                else if (numArrays == 1)
                {
                    // [1][indexTable][indexOffset][type][index]
                    if (pos + 5 > words.Length)
                        throw new ArgumentException("Truncated FXLC indexed operand.");
                    int indexTable = (int)words[pos + 1];
                    int indexOffset = (int)words[pos + 2];
                    int baseType = (int)words[pos + 3];
                    int baseIndex = (int)words[pos + 4];
                    pos += 5;
                    operands.Add(new PreshaderOperand(baseType, baseIndex, indexTable, indexOffset));
                }
                else
                {
                    throw new ArgumentException($"Unsupported FXLC array-index count {numArrays}.");
                }
            }

            instructions.Add(new PreshaderInstruction(opcodeWord, elementCount, operands));
        }

        return new PreshaderProgram(instructions, literals, symbols, outputMap);
    }

    //=========== DISASSEMBLING ==========

    /// <summary>Formats a parsed preshader as readable pseudo-assembly (dst = src...).</summary>
    public static string Disassemble(PreshaderProgram program, int index)
    {
        var sb = new StringBuilder();

        if (program.Symbols.Count > 0)
        {
            sb.Append("// Inputs: ");
            sb.AppendLine(string.Join(", ", program.Symbols.Select(s =>
                $"{s.Type} {s.Name} ({s.RegisterLabel})")));
        }

        if (program.OutputMap.Count > 0)
        {
            sb.Append("// Output constant registers (PRSI): ");
            sb.AppendLine(string.Join(", ", program.OutputMap.Select(o =>
                o.Count == 1 ? $"c{o.Register}" : $"c{o.Register}..c{o.Register + o.Count - 1}")));
        }

        for (int i = 0; i < program.Instructions.Count; i++)
        {
            PreshaderInstruction inst = program.Instructions[i];
            (string name, int sources) = Opcodes.TryGetValue(inst.Opcode, out var op)
                ? op
                : Opcodes.TryGetValue(inst.BaseOpcode, out var baseOp)
                    ? (baseOp.Name + (inst.IsScalarOpcode ? "_s" : string.Empty), baseOp.Sources)
                    : ($"op_0x{inst.Opcode:X4}", Math.Max(0, inst.Operands.Count - 1));

            bool known = Opcodes.ContainsKey(inst.Opcode) || Opcodes.ContainsKey(inst.BaseOpcode);
            if (!known)
                name = $"op_0x{inst.Opcode:X4}";

            // Print vector width for non-scalar mnemonics as a channel suffix for clarity,
            // and prefix scalar ops with the exact mnemonic (mul_s etc.).
            string label = name;
            if (known && name.Length > 0 && !name.EndsWith("_s", StringComparison.Ordinal) && inst.ElementCount != 4)
                label = $"{name}{inst.ElementCount}";

            sb.Append($"  {i,3}: {label} ");

            // FXLC stores sources first and destination LAST.
            PreshaderOperand dst = inst.Destination;
            sb.Append(FormatDestination(dst, inst.ElementCount, program));
            if (inst.Sources.Any())
            {
                sb.Append(" = ");
                int srcIdx = 0;
                foreach (PreshaderOperand src in inst.Sources)
                {
                    if (srcIdx > 0)
                        sb.Append(", ");
                    bool broadcast = inst.IsScalarOpcode && srcIdx == 0;
                    sb.Append(FormatSource(src, inst.ElementCount, broadcast, program));
                    srcIdx++;
                }
            }

            if (!known)
                sb.Append("   ; unknown opcode");
            sb.AppendLine();
        }

        // Symbolic evaluation: show the net value written into each output constant register.
        IReadOnlyDictionary<string, string> folded = FoldConstants(program);
        if (folded.Count > 0)
        {
            sb.AppendLine("  // Folded GPU constants (cN = expression):");
            foreach ((string reg, string expr) in folded)
                sb.AppendLine($"  //   {reg,-8} = {expr}");
        }

        _ = index;
        return sb.ToString();
    }

    private static string FormatDestination(PreshaderOperand operand, int elementCount, PreshaderProgram program)
    {
        string reference = operand.Type switch
        {
            OperandOutput => FormatOutputComponents(operand.Index, elementCount),
            OperandOutputBool => $"b{operand.Index}",
            OperandOutputInt => $"i{operand.Index}",
            OperandTemp => elementCount > 1 ? $"temp[{operand.Index}..{operand.Index + elementCount - 1}]" : $"temp[{operand.Index}]",
            _ => $"type{operand.Type}[{operand.Index}]",
        };

        if (operand.IsIndexed)
            reference += $"[idx:{operand.ArrayTable}[{operand.ArrayOffset}]]";
        return reference;
    }

    private static string FormatSource(PreshaderOperand operand, int elementCount, bool broadcast, PreshaderProgram program)
    {
        int count = broadcast ? 1 : Math.Max(elementCount, 1);
        if (count == 1)
        {
            string single = FormatSingleComponent(operand, operand.Index, program);
            return broadcast && elementCount > 1 ? $"{single} (broadcast)" : single;
        }

        // Try to render a compact swizzle for a contiguous slice of one symbol/register.
        if (operand.Type == OperandInput)
        {
            string? compact = TryFormatSymbolSlice(program, operand.Index, count);
            if (compact != null)
                return compact;
        }
        if (operand.Type == OperandOutput)
            return FormatOutputComponents(operand.Index, count);
        if (operand.Type == OperandTemp)
            return $"temp[{operand.Index}..{operand.Index + count - 1}]";
        if (operand.Type == OperandLiteral && operand.Index + count <= program.Literals.Count)
        {
            return "(" + string.Join(", ", Enumerable.Range(0, count).Select(i => FormatLiteral(program, operand.Index + i))) + ")";
        }

        var parts = Enumerable.Range(0, count).Select(i => FormatSingleComponent(operand, operand.Index + i, program)).ToArray();
        return "(" + string.Join(", ", parts) + ")";
    }

    private static string FormatSingleComponent(PreshaderOperand operand, int flatIndex, PreshaderProgram program)
    {
        return operand.Type switch
        {
            OperandLiteral => FormatLiteral(program, flatIndex),
            OperandInput => FormatSymbolReference(program, flatIndex),
            OperandOutput => FormatOutputComponentName(flatIndex),
            OperandTemp => $"temp[{flatIndex}]",
            _ => $"type{operand.Type}[{flatIndex}]",
        };
    }

    private static string FormatLiteral(PreshaderProgram program, int index)
    {
        if (index >= 0 && index < program.Literals.Count)
            return FormatNumber(program.Literals[index]);
        return $"lit[{index}]";
    }

    internal static string FormatNumber(double value)
    {
        if (value == 0.0)
            return "0";
        if (value == 1.0)
            return "1";
        if (value == -1.0)
            return "-1";
        string s = ((float)value).ToString("0.#######", CultureInfo.InvariantCulture);
        return s == "0" || s == "-0"
            ? value.ToString("R", CultureInfo.InvariantCulture)
            : s;
    }

    private static string FormatSymbolReference(PreshaderProgram program, int flatIndex)
    {
        foreach (ShaderConstant symbol in program.Symbols)
        {
            int baseIndex = symbol.Register * 4;
            int count = Math.Max(symbol.RegisterCount, 1) * 4;
            if (flatIndex >= baseIndex && flatIndex < baseIndex + count)
            {
                int component = flatIndex - baseIndex;
                int cols = Math.Max(symbol.Columns, 1);
                if (symbol.RegisterCount > 1)
                    return $"{symbol.Name}[{component / 4}].{GetSwizzleComponent(component % 4)}";
                if (cols == 1 && component == 0)
                    return symbol.Name;
                return $"{symbol.Name}.{GetSwizzleComponent(component % 4)}";
            }
        }

        return $"c{flatIndex / 4}.{GetSwizzleComponent(flatIndex % 4)}";
    }

    private static string? TryFormatSymbolSlice(PreshaderProgram program, int flatIndex, int count)
    {
        foreach (ShaderConstant symbol in program.Symbols)
        {
            int baseIndex = symbol.Register * 4;
            int total = Math.Max(symbol.RegisterCount, 1) * 4;
            if (symbol.RegisterCount == 1
                && flatIndex >= baseIndex && flatIndex + count <= baseIndex + total)
            {
                int start = flatIndex - baseIndex;
                string suffix = string.Concat(Enumerable.Range(0, count).Select(i => GetSwizzleComponent(start + i)));
                if (count == 1)
                    return suffix == "x" && symbol.Columns == 1 ? symbol.Name : $"{symbol.Name}.{suffix}";
                return $"{symbol.Name}.{suffix}";
            }
        }
        return null;
    }

    private static string FormatOutputComponentName(int flatIndex) =>
        $"c{flatIndex / 4}.{GetSwizzleComponent(flatIndex % 4)}";

    private static string FormatOutputComponents(int flatIndex, int count)
    {
        if (count == 1)
            return FormatOutputComponentName(flatIndex);
        // Contiguous components inside one c register: c2.xyz
        int reg = flatIndex / 4;
        int startComp = flatIndex % 4;
        if (startComp + count <= 4)
        {
            string swiz = string.Concat(Enumerable.Range(0, count).Select(i => GetSwizzleComponent(startComp + i)));
            return $"c{reg}.{swiz}";
        }
        return $"out[{flatIndex}..{flatIndex + count - 1}]";
    }

    private static string GetSwizzleComponent(int component) => component switch
    {
        0 => "x", 1 => "y", 2 => "z", 3 => "w", _ => "?",
    };

    //=========== SYMBOLIC FOLDING ==========

    /// <summary>
    /// Symbolically executes the straight-line preshader over its uniform names and
    /// literals, returning compact HLSL expressions for the constant-register
    /// groups it writes (keys like "c0.xy", "c2.xyz"). Non-output temporaries are inlined.
    /// </summary>
    public static IReadOnlyDictionary<string, string> FoldConstants(PreshaderProgram program)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach ((string key, FoldNode node) in FoldNodes(program))
            result[key] = node.ToString();
        return result;
    }

    /// <summary>
    /// Returns per-flat-component folded values indexed by constant-register component
    /// index (cN component m -> key N*4 + m).
    /// </summary>
    public static IReadOnlyDictionary<int, string> FoldOutputComponents(PreshaderProgram program)
    {
        var (outputs, _) = EvaluateNodes(program);
        return outputs.ToDictionary(kv => kv.Key, kv => kv.Value.ToString());
    }

    private static IReadOnlyDictionary<string, FoldNode> FoldNodes(PreshaderProgram program)
    {
        var (outputs, _) = EvaluateNodes(program);
        var result = new SortedDictionary<string, FoldNode>(StringComparer.Ordinal);

        foreach (IGrouping<int, int> group in outputs.Keys.GroupBy(idx => idx / 4).OrderBy(g => g.Key))
        {
            var lanes = group.OrderBy(x => x).ToList();
            int pos = 0;
            while (pos < lanes.Count)
            {
                int chosenCount = 1;
                FoldNode? chosen = null;
                for (int count = Math.Min(4 - (lanes[pos] % 4), lanes.Count - pos); count >= 2; count--)
                {
                    if (lanes[pos + count - 1] != lanes[pos] + count - 1)
                        continue;
                    var slice = lanes.GetRange(pos, count).Select(k => outputs[k]).ToList();
                    if (TryMergeLanes(slice, out FoldNode? merged))
                    {
                        chosenCount = count;
                        chosen = merged;
                        break;
                    }
                }

                if (chosen != null)
                {
                    string label = chosenCount > 1
                        ? $"c{lanes[pos] / 4}.{string.Concat(Enumerable.Range(lanes[pos] % 4, chosenCount).Select(GetSwizzleComponent))}"
                        : FormatOutputComponentName(lanes[pos]);
                    result[label] = chosen;
                }
                else
                {
                    result[FormatOutputComponentName(lanes[pos])] = outputs[lanes[pos]];
                }
                pos += chosenCount;
            }
        }

        return result;
    }

    private static bool TryMergeLanes(List<FoldNode> lanes, out FoldNode? merged)
    {
        // 1. All lanes equal (broadcast): scalar value works for vector assignment in HLSL.
        string first = lanes[0].ToString();
        if (lanes.All(l => l.ToString() == first))
        {
            merged = lanes[0];
            return true;
        }

        // 2. Structurally identical trees differing only in leaf component index:
        //    recursively convert each lane's component into a swizzle.
        if (lanes[0] is FoldVar v0)
        {
            int startComp = v0.Component;
            bool sameShape = lanes.Select((l, i) => l is FoldVar v && v.NameWithoutComponent == v0.NameWithoutComponent && v.Component == startComp + i).All(x => x);
            if (sameShape && lanes.Count <= 4 && startComp + lanes.Count <= 4)
            {
                string swiz = string.Concat(Enumerable.Range(startComp, lanes.Count).Select(GetSwizzleComponent));
                string baseName = v0.NameWithoutComponent;
                string text = startComp == 0 && swiz == "x" && baseName.StartsWith("u", StringComparison.Ordinal) ? baseName : $"{baseName}.{swiz}";
                // Keep simple scalar name without suffix only when it is a bare uniform with x.
                if (v0.IsScalarUniform && startComp == 0 && swiz == "x")
                    text = v0.NameWithoutComponent;
                merged = new FoldRawNode(text);
                return true;
            }
        }

        if (lanes[0] is FoldBinary b0)
        {
            var lefts = new List<FoldNode>();
            var rights = new List<FoldNode>();
            foreach (FoldNode l in lanes)
            {
                if (l is not FoldBinary b || b.Op != b0.Op)
                {
                    lefts.Clear();
                    break;
                }
                lefts.Add(b.Left);
                rights.Add(b.Right);
            }
            if (lefts.Count == lanes.Count
                && TryMergeLanes(lefts, out FoldNode? ml)
                && TryMergeLanes(rights, out FoldNode? mr))
            {
                var mergedNode = new FoldBinary(b0.Op, ml!, mr!, b0.Priority);
                merged = mergedNode;
                return true;
            }
        }

        if (lanes[0] is FoldUnary u0 && u0.Prefix != null)
        {
            var operands = new List<FoldNode>();
            foreach (FoldNode l in lanes)
            {
                if (l is not FoldUnary u || u.Prefix != u0.Prefix)
                {
                    operands.Clear();
                    break;
                }
                operands.Add(u.Operand);
            }
            if (operands.Count == lanes.Count && TryMergeLanes(operands, out FoldNode? mArg))
            {
                merged = new FoldUnary(u0.Prefix, mArg!);
                return true;
            }
        }

        // 3. All numeric constants: emit floatN(...) or scalar if all equal (handled above).
        if (lanes.All(l => l is FoldConst))
        {
            merged = new FoldRawNode($"{(lanes.Count == 2 ? "float2" : lanes.Count == 3 ? "float3" : "float4")}({string.Join(", ", lanes.Select(l => l.ToString()))})");
            return true;
        }

        merged = null;
        return false;
    }

    private static (Dictionary<int, FoldNode> Outputs, Dictionary<int, FoldNode> Temps) EvaluateNodes(PreshaderProgram program)
    {
        var temps = new Dictionary<int, FoldNode>();
        var outputs = new Dictionary<int, FoldNode>();

        FoldNode ReadComponent(PreshaderOperand operand, int component, bool broadcast)
        {
            int idx = operand.Index + (broadcast ? 0 : component);
            return operand.Type switch
            {
                OperandLiteral => idx >= 0 && idx < program.Literals.Count
                    ? new FoldConst(program.Literals[idx])
                    : new FoldRawNode($"lit[{idx}]"),
                OperandInput => MakeSymbolNode(program, idx),
                OperandOutput => outputs.TryGetValue(idx, out FoldNode? prev) ? prev : new FoldRawNode(FormatOutputComponentName(idx)),
                OperandTemp => temps.TryGetValue(idx, out FoldNode? t) ? t : new FoldConst(0),
                _ => new FoldRawNode($"r{operand.Type}[{idx}]"),
            };
        }

        foreach (PreshaderInstruction inst in program.Instructions)
        {
            int elements = Math.Clamp(inst.ElementCount, 1, 4);
            bool scalar = inst.IsScalarOpcode;
            PreshaderOperand dst = inst.Destination;
            var srcs = inst.Sources.ToArray();

            if (inst.BaseOpcode == 0x5000 && srcs.Length >= 2)
            {
                FoldNode sum = new FoldConst(0);
                for (int e = 0; e < elements; e++)
                    sum = FoldAdd(sum, FoldMul(ReadComponent(srcs[0], e, false), ReadComponent(srcs[1], e, false)));
                if (dst.Type == OperandTemp)
                    temps[dst.Index] = sum;
                else if (dst.Type == OperandOutput)
                    outputs[dst.Index] = sum;
                continue;
            }

            for (int c = 0; c < elements; c++)
            {
                FoldNode[] a = srcs.Select((s, i) => ReadComponent(s, c, scalar && i == 0)).ToArray();
                FoldNode? expr = BuildNode(inst.BaseOpcode, a);
                if (expr == null)
                    continue;
                if (dst.Type == OperandTemp)
                    temps[dst.Index + c] = expr;
                else if (dst.Type == OperandOutput)
                    outputs[dst.Index + c] = expr;
            }
        }

        return (outputs, temps);
    }

    private static FoldNode MakeSymbolNode(PreshaderProgram program, int flatIndex)
    {
        foreach (ShaderConstant symbol in program.Symbols)
        {
            int baseIndex = symbol.Register * 4;
            int total = Math.Max(symbol.RegisterCount, 1) * 4;
            if (flatIndex >= baseIndex && flatIndex < baseIndex + total)
            {
                int local = flatIndex - baseIndex;
                if (symbol.RegisterCount > 1)
                    return new FoldRawNode($"{symbol.Name}[{local / 4}].{GetSwizzleComponent(local % 4)}");
                bool scalarUniform = symbol.Columns == 1;
                int comp = scalarUniform ? 0 : local % 4;
                string text = scalarUniform ? symbol.Name : $"{symbol.Name}.{GetSwizzleComponent(comp)}";
                return new FoldVar(symbol.Name, comp, text, scalarUniform);
            }
        }
        return new FoldVar($"c{flatIndex / 4}", flatIndex % 4, FormatOutputComponentName(flatIndex), false);
    }

    private abstract record FoldNode
    {
        public abstract int Priority { get; }
        public abstract override string ToString();
    }

    private sealed record FoldConst(double Value) : FoldNode
    {
        public override int Priority => 100;
        public override string ToString() => FormatNumber(Value);
    }

    private sealed record FoldVar(string NameWithoutComponent, int Component, string Text, bool IsScalarUniform) : FoldNode
    {
        public string Name => Text;
        public override int Priority => 100;
        public override string ToString() => Text;
    }

    private sealed record FoldRawNode(string Text) : FoldNode
    {
        public override int Priority => 100;
        public override string ToString() => Text;
    }

    private sealed record FoldUnary(string Prefix, FoldNode Operand) : FoldNode
    {
        public override int Priority => 80;
        public override string ToString() => $"{Prefix}{Wrap(this, Operand, 80, rightOperand: true)}";
    }

    private sealed record FoldBinary(string Op, FoldNode Left, FoldNode Right, int PriorityLevel) : FoldNode
    {
        public override int Priority => PriorityLevel;
        public override string ToString() =>
            $"{Wrap(Left, PriorityLevel, rightOperand: false)} {Op} {Wrap(Right, PriorityLevel, rightOperand: true)}";

        private static string Wrap(FoldNode child, int parentPriority, bool rightOperand)
        {
            string s = child.ToString();
            bool needParens = child.Priority < parentPriority
                || (rightOperand && child.Priority == parentPriority);
            return needParens ? $"({s})" : s;
        }
    }

    private static string Wrap(FoldUnary self, FoldNode child, int parentPriority, bool rightOperand)
    {
        _ = self;
        _ = rightOperand;
        string s = child.ToString();
        return child.Priority < parentPriority ? $"({s})" : s;
    }

    private static bool IsConst(FoldNode n, double v) => n is FoldConst c && c.Value == v;

    private static FoldNode FoldNeg(FoldNode a) => a switch
    {
        FoldConst c => new FoldConst(-c.Value),
        FoldUnary { Prefix: "-" } u => u.Operand,
        _ => new FoldUnary("-", a),
    };

    private static FoldNode FoldAdd(FoldNode a, FoldNode b)
    {
        if (IsConst(b, 0)) return a;
        if (IsConst(a, 0)) return b;
        if (a is FoldConst ca && b is FoldConst cb) return new FoldConst(ca.Value + cb.Value);
        if (string.Equals(a.ToString(), b.ToString(), StringComparison.Ordinal)) return FoldMul(new FoldConst(2), a);
        if (b is FoldConst negB && negB.Value < 0) return FoldSub(a, new FoldConst(-negB.Value));
        if (b is FoldUnary { Prefix: "-" } unB) return FoldSub(a, unB.Operand);
        return new FoldBinary("+", a, b, 60);
    }

    private static FoldNode FoldSub(FoldNode a, FoldNode b)
    {
        if (IsConst(b, 0)) return a;
        if (IsConst(a, 0)) return FoldNeg(b);
        if (a is FoldConst ca && b is FoldConst cb) return new FoldConst(ca.Value - cb.Value);
        if (b is FoldConst negB && negB.Value < 0) return FoldAdd(a, new FoldConst(-negB.Value));
        return new FoldBinary("-", a, b, 60);
    }

    private static FoldNode FoldMul(FoldNode a, FoldNode b)
    {
        // x * (1 / y) or (1 / y) * x -> x / y
        if (b is FoldBinary { Op: "/", Left: FoldConst { Value: 1.0 } } divB)
            return FoldDivNode(a, divB.Right);
        if (a is FoldBinary { Op: "/", Left: FoldConst { Value: 1.0 } } divA)
            return FoldDivNode(b, divA.Right);

        if (IsConst(a, 1)) return b;
        if (IsConst(b, 1)) return a;
        if (IsConst(a, 0) || IsConst(b, 0)) return new FoldConst(0);
        if (IsConst(a, -1)) return FoldNeg(b);
        if (IsConst(b, -1)) return FoldNeg(a);
        if (a is FoldConst ca && b is FoldConst cb) return new FoldConst(ca.Value * cb.Value);
        if (b is FoldConst bc && bc.Value < 0) return FoldNeg(FoldMul(a, new FoldConst(-bc.Value)));
        if (a is FoldConst ac && ac.Value < 0) return FoldNeg(FoldMul(b, new FoldConst(-ac.Value)));
        if (b is FoldConst posB) return new FoldBinary("*", b, a, 70); // put numeric literal first: 0.04 * uTime
        return new FoldBinary("*", a, b, 70);
    }

    private static FoldNode FoldDivNode(FoldNode numerator, FoldNode denominator)
    {
        if (IsConst(denominator, 1)) return numerator;
        if (IsConst(numerator, 0)) return new FoldConst(0);
        if (numerator is FoldBinary { Op: "/" } nDiv) // (x / y) / z -> x / (y * z)
            return FoldDivNode(nDiv.Left, FoldMul(nDiv.Right, denominator));
        return new FoldBinary("/", numerator, denominator, 70);
    }

    private static FoldNode FoldRcp(FoldNode a) => a switch
    {
        FoldConst c when c.Value != 0 => new FoldConst(1.0 / c.Value),
        FoldBinary { Op: "/" } div => FoldDivNode(div.Right, div.Left), // rcp(x/y) = y/x
        _ => FoldDivNode(new FoldConst(1), a),
    };

    private static FoldNode? BuildNode(int baseOpcode, FoldNode[] a) => baseOpcode switch
    {
        0x1000 => a[0],
        0x1010 => FoldNeg(a[0]),
        0x1030 => FoldRcp(a[0]),
        0x1040 => IsConst(a[0], 0) ? new FoldConst(0) : new FoldRawNode($"frac({a[0]})"),
        0x1050 => new FoldRawNode($"exp2({a[0]})"),  // preshader exp/log are base 2
        0x1060 => new FoldRawNode($"log2({a[0]})"),
        0x1070 => new FoldRawNode($"rsqrt({a[0]})"),
        0x1080 => new FoldRawNode($"sin({a[0]})"),
        0x1090 => new FoldRawNode($"cos({a[0]})"),
        0x10A0 => new FoldRawNode($"asin({a[0]})"),
        0x10B0 => new FoldRawNode($"acos({a[0]})"),
        0x10C0 => new FoldRawNode($"atan({a[0]})"),
        0x2000 => new FoldRawNode($"min({a[0]}, {a[1]})"),
        0x2010 => new FoldRawNode($"max({a[0]}, {a[1]})"),
        0x2020 => new FoldRawNode($"({a[0]} < {a[1]} ? 1 : 0)"),
        0x2030 => new FoldRawNode($"({a[0]} >= {a[1]} ? 1 : 0)"),
        0x2040 => FoldAdd(a[0], a[1]),
        0x2050 => FoldMul(a[0], a[1]),
        0x2060 => new FoldRawNode($"atan2({a[0]}, {a[1]})"),
        0x2080 => IsConst(a[1], 0) ? new FoldRawNode("0") : FoldDivNode(a[0], a[1]),
        0x3000 => new FoldRawNode($"({a[0]} >= 0 ? {a[1]} : {a[2]})"),
        0x3010 => new FoldRawNode($"({a[0]} != 0 ? {a[1]} : {a[2]})"),
        _ => null,
    };

    private static uint ReadUInt32(byte[] data, int offset)
        => data[offset]
         | (uint)data[offset + 1] << 8
         | (uint)data[offset + 2] << 16
         | (uint)data[offset + 3] << 24;

    private static int ReadInt32(byte[] data, int offset) => (int)ReadUInt32(data, offset);

    private static long ReadInt64(byte[] data, int offset)
        => ReadUInt32(data, offset) | ((long)ReadUInt32(data, offset + 4) << 32);
}
