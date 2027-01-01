// Parses XNA 4 (0xBCF00BCF wrapper) and D3DX9 fx_2_0 (0xFEFF0901) compiled
// Effect containers: parameters (types, defaults, annotations, sampler states),
// techniques, passes (names and order), pass states and their shader/preshader
// bindings.
//
// Binary layout cross-checked against MojoShader's mojoshader_effects.c (zlib,
// Copyright Ryan C. Gordon) and Wine's d3dx9_36/effect.c (LGPL 2.1). Only the
// file-format offsets and constants are derived from those references; the
// parser implementation here is original.

using System.Globalization;
using System.Text;

namespace TerrariaDecompileTool.Core;

public enum Fx9ParameterType
{
    Void = 0,
    Bool = 1,
    Int = 2,
    Float = 3,
    String = 4,
    Texture = 5,
    Texture1D = 6,
    Texture2D = 7,
    Texture3D = 8,
    TextureCube = 9,
    Sampler = 10,
    Sampler1D = 11,
    Sampler2D = 12,
    Sampler3D = 13,
    SamplerCube = 14,
    PixelShader = 15,
    VertexShader = 16,
    PixelFragment = 17,
    VertexFragment = 18,
    Unsupported = 19,
}

public enum Fx9ParameterClass
{
    Scalar = 0,
    Vector = 1,
    MatrixRows = 2,
    MatrixColumns = 3,
    Object = 4,
    Struct = 5,
}

public enum Fx9StateKind
{
    Constant,
    Shader,
    Expression,
    Parameter,
    ArraySelector,
}

public sealed record Fx9EffectValue(
    string? Name,
    string? Semantic,
    Fx9ParameterType Type,
    Fx9ParameterClass Class,
    int Elements,
    int Rows,
    int Columns,
    uint Flags,
    IReadOnlyList<Fx9EffectValue> Annotations,
    IReadOnlyList<Fx9EffectValue> Members,
    byte[]? Data,
    IReadOnlyList<int> ObjectIds,
    IReadOnlyList<IReadOnlyList<Fx9EffectState>> SamplerStates)
{
    public bool IsSampler => Type is >= Fx9ParameterType.Sampler and <= Fx9ParameterType.SamplerCube;
    public bool IsShader => Type is Fx9ParameterType.PixelShader or Fx9ParameterType.VertexShader;
    public bool IsTexture => Type is >= Fx9ParameterType.Texture and <= Fx9ParameterType.TextureCube;

    public string HlslTypeName
    {
        get
        {
            if (Class == Fx9ParameterClass.Struct)
                return (Name ?? "struct") + "_type";
            string scalar = Type switch
            {
                Fx9ParameterType.Bool => "bool",
                Fx9ParameterType.Int => "int",
                Fx9ParameterType.Float => "float",
                Fx9ParameterType.String => "string",
                Fx9ParameterType.Texture => "texture",
                Fx9ParameterType.Texture1D => "texture1D",
                Fx9ParameterType.Texture2D => "texture2D",
                Fx9ParameterType.Texture3D => "texture3D",
                Fx9ParameterType.TextureCube => "textureCube",
                Fx9ParameterType.Sampler => "sampler",
                Fx9ParameterType.Sampler1D => "sampler1D",
                Fx9ParameterType.Sampler2D => "sampler2D",
                Fx9ParameterType.Sampler3D => "sampler3D",
                Fx9ParameterType.SamplerCube => "samplerCUBE",
                Fx9ParameterType.PixelShader => "pixelshader",
                Fx9ParameterType.VertexShader => "vertexshader",
                _ => "void",
            };
            if (Class == Fx9ParameterClass.Scalar || Class == Fx9ParameterClass.Object)
                return scalar;
            if (Class == Fx9ParameterClass.Vector)
                return scalar + Math.Max(Columns, 1).ToString(CultureInfo.InvariantCulture);
            return $"{scalar}{Math.Max(Rows, 1)}x{Math.Max(Columns, 1)}";
        }
    }

    /// <summary>Formats the constant default value as HLSL, or null if all-zero / not scalar data.</summary>
    public string? FormatDefaultValue()
    {
        if (Data == null || Data.Length == 0)
            return null;
        if (Class is not (Fx9ParameterClass.Scalar or Fx9ParameterClass.Vector
            or Fx9ParameterClass.MatrixRows or Fx9ParameterClass.MatrixColumns))
            return null;

        int cols = Math.Max(Columns, 1);
        int rows = Math.Max(Rows, 1);
        var elements = new List<string>();
        int cursor = 0;
        int elementCount = Math.Max(Elements, 1);
        for (int e = 0; e < elementCount && cursor + rows * cols * 4 <= Data.Length; e++)
        {
            var comps = new List<string>();
            for (int r = 0; r < rows; r++)
            {
                for (int c = 0; c < cols; c++)
                {
                    comps.Add(FormatScalar(Data, cursor, Type));
                    cursor += 4;
                }
            }
            elements.Add(comps.Count == 1 ? comps[0] : $"{HlslTypeName}({string.Join(", ", comps)})");
        }

        if (elements.Count == 0 || Data.All(b => b == 0))
            return null;
        return elements.Count == 1 ? elements[0] : $"{{{string.Join(", ", elements)}}}";
    }

    private static string FormatScalar(byte[] data, int offset, Fx9ParameterType type)
    {
        uint bits = BitConverter.ToUInt32(data, offset);
        return type switch
        {
            Fx9ParameterType.Bool => bits != 0 ? "true" : "false",
            Fx9ParameterType.Int => ((int)bits).ToString(CultureInfo.InvariantCulture),
            _ => BitConverter.UInt32BitsToSingle(bits).ToString("R", CultureInfo.InvariantCulture),
        };
    }
}

public sealed record Fx9EffectState(
    int Operation,
    int Index,
    Fx9EffectValue Value)
{
    public Fx9StateKind Kind { get; internal set; } = Fx9StateKind.Constant;
    public byte[]? ShaderBytecode { get; internal set; }

    /// <summary>Byte offset of the shader version token in the .effect file, if known.</summary>
    public int ShaderFileOffset { get; internal set; } = -1;
    public byte[]? ExpressionBytecode { get; internal set; }
    public string? ParameterName { get; internal set; }

    public string StateName
    {
        get
        {
            string baseName = KnownStateNames.TryGetValue(Operation, out string? n) ? n : $"State{Operation}";
            return Operation is 146 or 147 ? baseName : $"{baseName}[{Index}]";
        }
    }

    /// <summary>Formats a non-shader pass state assignment for comments.</summary>
    public string FormatAssignment()
    {
        string lhs = KnownStateNames.TryGetValue(Operation, out string? n)
            ? (IsIndexedState(Operation) ? $"{n}[{Index}]" : n)
            : $"State({Operation})[{Index}]";

        string rhs = Kind switch
        {
            Fx9StateKind.Parameter => Value.IsTexture ? $"<{ParameterName}>" : $"({ParameterName})",
            Fx9StateKind.Expression => "<preshader expression>",
            Fx9StateKind.ArraySelector => $"({ParameterName}[<preshader expression>])",
            Fx9StateKind.Shader => "<shader>",
            _ => FormatConstantStateValue(),
        };
        return $"{lhs} = {rhs};";
    }

    private string FormatConstantStateValue()
    {
        if (Value.Class == Fx9ParameterClass.Object || Operation is 146 or 147)
            return "NULL";
        if (Value.Data == null || Value.Data.Length < 4)
            return "0";

        uint bits = BitConverter.ToUInt32(Value.Data, 0);
        if (Value.Type == Fx9ParameterType.Float)
            return BitConverter.UInt32BitsToSingle(bits).ToString("0.#########", CultureInfo.InvariantCulture);
        if (Value.Type == Fx9ParameterType.Bool)
            return bits != 0 ? "TRUE" : "FALSE";
        return KnownStateValueNames.TryGetValue(Operation, out var names) && names.TryGetValue(bits, out string? named)
            ? named
            : ((int)bits).ToString(CultureInfo.InvariantCulture);
    }

    private static bool IsIndexedState(int op) => op switch
    {
        7 or 8 or 10 or 11 or 17 or 20 or 22 or 24 or 25 or 26 or 27 or 28 or 29 or 30 => false,
        32 or 33 or 34 or 35 or 36 or 37 or 38 or 39 => false,
        >= 1 and <= 145 => true,
        _ => false,
    };

    private static readonly Dictionary<int, string> KnownStateNames = new()
    {
        [1] = "ZEnable", [2] = "FillMode", [3] = "ShadeMode", [4] = "ZWriteEnable",
        [5] = "AlphaTestEnable", [6] = "LastPixel", [7] = "SrcBlend", [8] = "DestBlend",
        [9] = "CullMode", [10] = "ZFunc", [11] = "AlphaRef", [12] = "AlphaFunc",
        [13] = "DitherEnable", [14] = "AlphaBlendEnable", [15] = "FogEnable",
        [16] = "SpecularEnable", [17] = "FogColor", [18] = "FogTableMode",
        [19] = "FogStart", [20] = "FogEnd", [21] = "FogDensity", [22] = "RangeFogEnable",
        [23] = "StencilEnable", [24] = "StencilFail", [25] = "StencilZFail",
        [26] = "StencilPass", [27] = "StencilFunc", [28] = "StencilRef",
        [29] = "StencilMask", [30] = "StencilWriteMask", [31] = "TextureFactor",
        [32] = "Wrap0", [33] = "Wrap1", [34] = "Wrap2", [35] = "Wrap3", [36] = "Wrap4",
        [37] = "Wrap5", [38] = "Wrap6", [39] = "Wrap7", [40] = "Clipping",
        [41] = "Lighting", [42] = "Ambient", [43] = "FogVertexMode", [44] = "ColorVertex",
        [45] = "LocalViewer", [46] = "NormalizeNormals", [47] = "DiffuseMaterialSource",
        [48] = "SpecularMaterialSource", [49] = "AmbientMaterialSource",
        [50] = "EmissiveMaterialSource", [51] = "VertexBlend", [52] = "ClipPlaneEnable",
        [53] = "PointSize", [54] = "PointSize_Min", [55] = "PointSpriteEnable",
        [56] = "PointScaleEnable", [57] = "PointScale_A", [58] = "PointScale_B",
        [59] = "PointScale_C", [60] = "MultiSampleAntiAlias", [61] = "MultiSampleMask",
        [62] = "PatchEdgeStyle", [63] = "DebugMonitorToken", [64] = "PointSize_Max",
        [65] = "IndexedVertexBlendEnable", [66] = "ColorWriteEnable",
        [67] = "TweenFactor", [68] = "BlendOp",
        // D3DRS_VERTEXSHADER / PIXELSHADER and sampler states used in .fx files.
        [146] = "VertexShader", [147] = "PixelShader",
        [163] = "Texture", [164] = "AddressU", [165] = "AddressV", [166] = "AddressW",
        [167] = "BorderColor", [168] = "MagFilter", [169] = "MinFilter", [170] = "MipFilter",
        [171] = "MipMapLodBias", [172] = "MaxMipLevel", [173] = "MaxAnisotropy",
        [174] = "SRGBTexture", [175] = "ElementIndex", [176] = "DMapOffset",
    };

    private static readonly Dictionary<int, IReadOnlyDictionary<uint, string>> KnownStateValueNames =
        new()
        {
            [7] = new Dictionary<uint, string> { [0] = "Zero", [1] = "One", [2] = "SrcColor", [3] = "InvSrcColor", [4] = "SrcAlpha", [5] = "InvSrcAlpha", [6] = "DestAlpha", [7] = "InvDestAlpha", [8] = "DestColor", [9] = "InvDestColor", [10] = "SrcAlphaSat" },
            [8] = new Dictionary<uint, string> { [0] = "Zero", [1] = "One", [2] = "SrcColor", [3] = "InvSrcColor", [4] = "SrcAlpha", [5] = "InvSrcAlpha", [6] = "DestAlpha", [7] = "InvDestAlpha", [8] = "DestColor", [9] = "InvDestColor", [10] = "SrcAlphaSat" },
            [9] = new Dictionary<uint, string> { [1] = "None", [2] = "CW", [3] = "CCW" },
            [10] = new Dictionary<uint, string> { [1] = "Never", [2] = "Less", [3] = "Equal", [4] = "LessEqual", [5] = "Greater", [6] = "NotEqual", [7] = "GreaterEqual", [8] = "Always" },
            [12] = new Dictionary<uint, string> { [1] = "Never", [2] = "Less", [3] = "Equal", [4] = "LessEqual", [5] = "Greater", [6] = "NotEqual", [7] = "GreaterEqual", [8] = "Always" },
        };
}

public sealed record Fx9EffectPass(
    string Name,
    int Index,
    IReadOnlyList<Fx9EffectValue> Annotations,
    IReadOnlyList<Fx9EffectState> States)
{
    public IEnumerable<Fx9EffectState> VertexShaderStates =>
        States.Where(s => s.Kind == Fx9StateKind.Shader && s.Value.Type == Fx9ParameterType.VertexShader);

    public IEnumerable<Fx9EffectState> PixelShaderStates =>
        States.Where(s => s.Kind == Fx9StateKind.Shader && s.Value.Type == Fx9ParameterType.PixelShader);

    public IEnumerable<Fx9EffectState> StandaloneShaderExpressions =>
        States.Where(s => s.Kind is Fx9StateKind.Expression or Fx9StateKind.ArraySelector
            && s.Value.Type is Fx9ParameterType.PixelShader or Fx9ParameterType.VertexShader);
}

public sealed record Fx9EffectTechnique(
    string Name,
    IReadOnlyList<Fx9EffectValue> Annotations,
    IReadOnlyList<Fx9EffectPass> Passes);

public sealed class Fx9Effect
{
    public const uint XnaMagic = 0xBCF00BCF;
    public const uint Fx20Magic = 0xFEFF0901;

    public required IReadOnlyList<Fx9EffectValue> Parameters { get; init; }
    public required IReadOnlyList<Fx9EffectTechnique> Techniques { get; init; }

    /// <summary>
    /// Finds the start of the 0xFEFF0901 fx_2_0 tag, skipping the XNA 4
    /// 0xBCF00BCF wrapper if present. Returns -1 if this is not an fx_2_0 effect.
    /// </summary>
    public static int FindFx20Offset(ReadOnlySpan<byte> data)
    {
        if (data.Length < 8)
            return -1;
        uint tag = BitConverter.ToUInt32(data);
        if (tag == Fx20Magic)
            return 0;
        if (tag == XnaMagic)
        {
            uint offset = BitConverter.ToUInt32(data[4..]);
            if (offset >= 8 && (ulong)offset + 4 <= (ulong)data.Length
                && BitConverter.ToUInt32(data[(int)offset..]) == Fx20Magic)
                return (int)offset;
        }
        return -1;
    }

    public static Fx9Effect? TryParse(byte[] data, List<string>? warnings = null)
    {
        int fxOffset = FindFx20Offset(data);
        if (fxOffset < 0)
            return null;

        try
        {
            return new Parser(data, fxOffset).Parse();
        }
        catch (Exception ex) when (ex is ArgumentException or IndexOutOfRangeException or OverflowException or InvalidOperationException)
        {
            warnings?.Add($"Failed to parse FX9 effect structure: {ex.Message}");
            return null;
        }
    }

    private sealed class Parser
    {
        private readonly byte[] _file;
        private readonly int _base; // start of fx_2_0 body (right after tag + offset word)
        private int _cursor;

        public Parser(byte[] file, int fxOffset)
        {
            _file = file;
            _base = fxOffset + 8;
        }

        public Fx9Effect Parse()
        {
            int structuredOffset = ReadI32(_base - 4);
            _cursor = _base + structuredOffset;

            int numParams = CheckedCount(ReadI32(_cursor), "parameters"); _cursor += 4;
            int numTechniques = CheckedCount(ReadI32(_cursor), "techniques"); _cursor += 4;
            _cursor += 4; // shader class slots (unused, per MojoShader)
            int numObjects = CheckedCount(ReadI32(_cursor), "objects"); _cursor += 4;

            if (numObjects < 0)
                throw new ArgumentException("Negative object count.");

            var parameters = new List<Fx9EffectValue>(numParams);
            for (int i = 0; i < numParams; i++)
            {
                int typeOffset = ReadI32(_cursor);
                int valueOffset = ReadI32(_cursor + 4);
                uint flags = (uint)ReadI32(_cursor + 8);
                int annoCount = ReadI32(_cursor + 12);
                _cursor += 16;
                IReadOnlyList<Fx9EffectValue> annotations = ReadAnnotations(annoCount);
                parameters.Add(ReadValue(typeOffset, valueOffset, flags, annotations));
            }

            var techniques = new List<Fx9EffectTechnique>(numTechniques);
            for (int t = 0; t < numTechniques; t++)
            {
                string name = ReadString(ReadI32(_cursor)) ?? string.Empty;
                int annoCount = ReadI32(_cursor + 4);
                int passCount = ReadI32(_cursor + 8);
                _cursor += 12;
                IReadOnlyList<Fx9EffectValue> techAnnotations = ReadAnnotations(annoCount);
                var passes = new List<Fx9EffectPass>(passCount);
                for (int p = 0; p < passCount; p++)
                {
                    string passName = ReadString(ReadI32(_cursor)) ?? string.Empty;
                    int pAnnoCount = ReadI32(_cursor + 4);
                    int stateCount = ReadI32(_cursor + 8);
                    _cursor += 12;
                    IReadOnlyList<Fx9EffectValue> pAnnotations = ReadAnnotations(pAnnoCount);
                    var states = new List<Fx9EffectState>(stateCount);
                    for (int s = 0; s < stateCount; s++)
                    {
                        int op = ReadI32(_cursor);
                        int index = ReadI32(_cursor + 4);
                        int stTypeOffset = ReadI32(_cursor + 8);
                        int stValueOffset = ReadI32(_cursor + 12);
                        _cursor += 16;
                        states.Add(new Fx9EffectState(op, index, ReadValue(stTypeOffset, stValueOffset, 0, [])));
                    }
                    passes.Add(new Fx9EffectPass(passName, p, pAnnotations, states));
                }
                techniques.Add(new Fx9EffectTechnique(name, techAnnotations, passes));
            }

            int smallCount = CheckedCount(ReadI32(_cursor), "small objects"); _cursor += 4;
            int largeCount = CheckedCount(ReadI32(_cursor), "large objects"); _cursor += 4;

            for (int i = 0; i < smallCount; i++)
            {
                // Small objects hold strings/embedded shader constants (unused by shader bytecode extraction),
                // but must be stepped over with 4-byte padding so large objects start at the right offset.
                int length = CheckedLength(ReadI32(_cursor + 4));
                _cursor += 8;
                _ = Slice(_cursor, length);
                _cursor += (length + 3) & ~3;
            }

            for (int i = 0; i < largeCount; i++)
            {
                uint techniqueIndex = (uint)ReadI32(_cursor);
                int index = ReadI32(_cursor + 4);
                uint elementIndex = (uint)ReadI32(_cursor + 8);
                int stateIndex = ReadI32(_cursor + 12);
                uint usage = (uint)ReadI32(_cursor + 16);
                int length = CheckedLength(ReadI32(_cursor + 20));
                _cursor += 24;
                int payloadFileOffset = _cursor;
                byte[] payload = Slice(payloadFileOffset, length);
                _cursor += (length + 3) & ~3;

                Fx9EffectState? state = ResolveState(techniques, parameters, techniqueIndex, index, elementIndex, stateIndex);
                if (state == null)
                    continue;

                switch (usage)
                {
                    case 0:
                        if (state.Value.IsShader)
                        {
                            state.Kind = Fx9StateKind.Shader;
                            state.ShaderBytecode = payload.Length == 0 ? null : payload;
                            state.ShaderFileOffset = payload.Length == 0 ? -1 : payloadFileOffset;
                        }
                        else
                        {
                            state.Kind = Fx9StateKind.Expression;
                            state.ExpressionBytecode = payload;
                        }
                        break;
                    case 1:
                        state.Kind = Fx9StateKind.Parameter;
                        state.ParameterName = DecodeNullTerminated(payload, 0, payload.Length);
                        break;
                    case 2:
                    {
                        if (payload.Length >= 4)
                        {
                            int nameSize = Math.Min((int)BitConverter.ToUInt32(payload, 0), payload.Length - 4);
                            state.Kind = Fx9StateKind.ArraySelector;
                            state.ParameterName = DecodeNullTerminated(payload, 4, nameSize);
                            state.ExpressionBytecode = payload[(4 + Math.Max(nameSize, 0))..];
                        }
                        break;
                    }
                }
            }

            return new Fx9Effect
            {
                Parameters = parameters,
                Techniques = techniques,
            };
        }

        private Fx9EffectState? ResolveState(
            List<Fx9EffectTechnique> techniques,
            List<Fx9EffectValue> parameters,
            uint techniqueIndex, int index, uint elementIndex, int stateIndex)
        {
            try
            {
                if (techniqueIndex == 0xFFFFFFFF)
                {
                    if (index < 0 || index >= parameters.Count)
                        return null;
                    var sampler = parameters[index];
                    int elem = elementIndex is 0 or 0xFFFFFFFF ? 0 : (int)elementIndex;
                    if (elem < 0 || elem >= sampler.SamplerStates.Count)
                        return null;
                    var states = sampler.SamplerStates[elem];
                    return stateIndex >= 0 && stateIndex < states.Count ? states[stateIndex] : null;
                }
                if (techniqueIndex >= (uint)techniques.Count)
                    return null;
                var passes = techniques[(int)techniqueIndex].Passes;
                if (index < 0 || index >= passes.Count)
                    return null;
                var passStates = passes[index].States;
                return stateIndex >= 0 && stateIndex < passStates.Count ? passStates[stateIndex] : null;
            }
            catch (ArgumentOutOfRangeException)
            {
                return null;
            }
        }

        private IReadOnlyList<Fx9EffectValue> ReadAnnotations(int count)
        {
            count = CheckedCount(count, "annotations");
            var list = new List<Fx9EffectValue>(count);
            for (int i = 0; i < count; i++)
            {
                int toff = ReadI32(_cursor);
                int voff = ReadI32(_cursor + 4);
                _cursor += 8;
                list.Add(ReadValue(toff, voff, 0, []));
            }
            return list;
        }

        private Fx9EffectValue ReadValue(int typeOffset, int valueOffset, uint flags, IReadOnlyList<Fx9EffectValue> annotations)
        {
            int typePos = _base + typeOffset;
            ReadType(ref typePos, out Fx9ParameterType type, out Fx9ParameterClass cls, out string? name,
                out string? semantic, out int elements, out int rows, out int columns, out List<Fx9EffectValue> members);

            byte[]? data = null;
            var objectIds = new List<int>();
            var samplerStates = new List<IReadOnlyList<Fx9EffectState>>();

            if (cls != Fx9ParameterClass.Object)
            {
                int elementSize = cls == Fx9ParameterClass.Struct
                    ? members.Sum(SumElementSize)
                    : 4 * Math.Max(rows, 1) * Math.Max(columns, 1);
                int total = elementSize * Math.Max(elements, 1);
                if (total > 0 && total <= _file.Length - (_base + valueOffset) && _base + valueOffset >= 0)
                    data = Slice(_base + valueOffset, total);
            }
            else if (type is >= Fx9ParameterType.Sampler and <= Fx9ParameterType.SamplerCube)
            {
                int saved = _cursor;
                _cursor = _base + valueOffset;
                int elemCount = Math.Max(elements, 1);
                for (int e = 0; e < elemCount; e++)
                {
                    int stateCount = ReadI32(_cursor);
                    _cursor += 4;
                    var states = new List<Fx9EffectState>();
                    for (int s = 0; s < stateCount; s++)
                    {
                        int op = ReadI32(_cursor);
                        int idx = ReadI32(_cursor + 4);
                        int toff = ReadI32(_cursor + 8);
                        int voff = ReadI32(_cursor + 12);
                        _cursor += 16;
                        states.Add(new Fx9EffectState(op, idx, ReadValue(toff, voff, 0, [])));
                    }
                    samplerStates.Add(states);
                }
                _cursor = saved;
            }
            else
            {
                int count = Math.Max(elements, 1);
                int addr = _base + valueOffset;
                for (int e = 0; e < count && addr + 4 <= _file.Length; e++, addr += 4)
                    objectIds.Add(ReadI32(addr));
            }

            return new Fx9EffectValue(
                name, semantic, type, cls, elements, rows, columns, flags,
                annotations, members, data, objectIds, samplerStates);
        }

        private void ReadType(ref int pos, out Fx9ParameterType type, out Fx9ParameterClass cls,
            out string? name, out string? semantic, out int elements, out int rows, out int columns,
            out List<Fx9EffectValue> members)
        {
            type = (Fx9ParameterType)ReadI32(pos); pos += 4;
            cls = (Fx9ParameterClass)ReadI32(pos); pos += 4;
            name = ReadString(ReadI32(pos)); pos += 4;
            semantic = ReadString(ReadI32(pos)); pos += 4;
            elements = ReadI32(pos); pos += 4;
            rows = 0;
            columns = 0;
            members = [];
            switch (cls)
            {
                case Fx9ParameterClass.Scalar:
                    columns = ReadI32(pos); rows = ReadI32(pos + 4); pos += 8;
                    break;
                case Fx9ParameterClass.Vector:
                    columns = ReadI32(pos); rows = ReadI32(pos + 4); pos += 8;
                    break;
                case Fx9ParameterClass.MatrixRows:
                case Fx9ParameterClass.MatrixColumns:
                    rows = ReadI32(pos); columns = ReadI32(pos + 4); pos += 8;
                    break;
                case Fx9ParameterClass.Struct:
                {
                    int memberCount = CheckedCount(ReadI32(pos), "struct members"); pos += 4;
                    for (int i = 0; i < memberCount; i++)
                    {
                        ReadType(ref pos, out var mt, out var mc, out var mn, out var ms, out int me, out int mr, out int mcol, out var mm);
                        members.Add(new Fx9EffectValue(mn, ms, mt, mc, me, mr, mcol, 0, [], mm, null, [], []));
                    }
                    break;
                }
            }
        }

        private static int SumElementSize(Fx9EffectValue v) =>
            (v.Class == Fx9ParameterClass.Struct
                ? v.Members.Sum(SumElementSize)
                : v.Class == Fx9ParameterClass.Object ? 0 : 4 * Math.Max(v.Rows, 1) * Math.Max(v.Columns, 1))
            * Math.Max(v.Elements, 1);

        private string? ReadString(int offset)
        {
            int addr = _base + offset;
            if (offset < 0 || addr < 0 || addr + 4 > _file.Length)
                return null;
            int length = ReadI32(addr);
            if (length == 0)
                return null;
            return DecodeNullTerminated(_file, addr + 4, Math.Min(length, _file.Length - addr - 4));
        }

        private static string DecodeNullTerminated(byte[] data, int start, int size)
        {
            if (start < 0 || size <= 0 || start >= data.Length)
                return string.Empty;
            int end = Array.IndexOf(data, (byte)0, start, Math.Min(size, data.Length - start));
            if (end < 0)
                end = Math.Min(start + size, data.Length);
            return Encoding.UTF8.GetString(data, start, end - start);
        }

        private byte[] Slice(int offset, int length)
        {
            if (offset < 0 || length < 0 || offset > _file.Length - length)
                throw new ArgumentException("Value slice outside file bounds.");
            byte[] result = new byte[length];
            Array.Copy(_file, offset, result, 0, length);
            return result;
        }

        private int ReadI32(int offset)
        {
            if (offset < 0 || offset + 4 > _file.Length)
                throw new ArgumentException($"Read past end of file at offset {offset}.");
            return (int)BitConverter.ToUInt32(_file, offset);
        }

        private static int CheckedCount(int value, string what)
        {
            if (value < 0 || value > 1_000_000)
                throw new ArgumentException($"Implausible {what} count: {value}.");
            return value;
        }

        private static int CheckedLength(int value)
        {
            if (value < 0 || value > 256 * 1024 * 1024)
                throw new ArgumentException($"Implausible data length: {value}.");
            return value;
        }
    }
}
