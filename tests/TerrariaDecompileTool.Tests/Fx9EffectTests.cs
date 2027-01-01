using System.Buffers.Binary;
using System.Text;
using TerrariaDecompileTool.Core;
using Xunit;

namespace TerrariaDecompileTool.Tests;

public class Fx9EffectTests
{
    private static void WriteString(List<byte> data, string s)
    {
        byte[] b = Encoding.ASCII.GetBytes(s + "\0");
        data.AddRange(BitConverter.GetBytes(b.Length));
        data.AddRange(b);
        while (data.Count % 4 != 0)
            data.Add(0);
    }

    /// <summary>
    /// Builds a complete XNA4 (0xBCF00BCF) + fx_2_0 (0xFEFF0901) effect with:
    ///   Pass 0: "Alpha" (pixel shader WITHOUT preshader)
    ///   Pass 1: "Beta"  (pixel shader WITH embedded preshader computing c2.xy = uScale.x * 0.5)
    ///   Pass 2: "Gamma" (vertex shader + pixel shader sharing pass)
    /// Large objects are written in REVERSE order (as D3DX9 does).
    /// </summary>
    internal static byte[] BuildSyntheticEffect() =>
        CleanFx9Builder.Build(
        [
            ("Alpha", BuildPs(hasColor: false), null),
            ("Beta", BuildPs(hasColor: true, preshader: BuildPresForBeta()), null),
            ("Gamma", BuildPs(hasColor: false), BuildVs()),
        ]);

    private static byte[] BuildPs(bool hasColor, byte[]? preshader = null)
    {
        var bytes = new List<byte>();
        bytes.AddRange(BitConverter.GetBytes(0xFFFF0200u));
        if (preshader != null)
            bytes.AddRange(preshader);
        // mul r0, c2.xy, c3  (or simple mov oC0, c0)
        bytes.AddRange(BitConverter.GetBytes(0x02000001u)); // mov
        bytes.AddRange(BitConverter.GetBytes(0x800F0800u)); // oC0
        bytes.AddRange(BitConverter.GetBytes(hasColor ? 0xA0E40002u : 0xA0E40000u)); // c2 or c0
        bytes.AddRange(BitConverter.GetBytes(0x0000FFFFu));
        return bytes.ToArray();
    }

    private static byte[] BuildVs()
    {
        var bytes = new List<byte>();
        bytes.AddRange(BitConverter.GetBytes(0xFFFE0200u));
        // dcl_position v0
        bytes.AddRange(BitConverter.GetBytes(0x0200001Fu));
        bytes.AddRange(BitConverter.GetBytes(0x80000000u));
        bytes.AddRange(BitConverter.GetBytes(0x900F0000u));
        bytes.AddRange(BitConverter.GetBytes(0x02000001u));
        bytes.AddRange(BitConverter.GetBytes(0xD00F0000u)); // oD0
        bytes.AddRange(BitConverter.GetBytes(0x90E40000u)); // v0
        bytes.AddRange(BitConverter.GetBytes(0x0000FFFFu));
        return bytes.ToArray();
    }

    private static byte[] BuildPresForBeta()
    {
        // Simple PRES: 1 instruction mul_s1 out[4] (c1.x? use out[8] -> c2.x) = lit[0](2.0) * 0.5
        // Use c2.x so PS `mov oC0, c2` reads it.
        byte[] ctab = PreshaderDisassemblerTests.BuildCtabBytes(0x46580201, []);
        var clitList = new List<byte>(BitConverter.GetBytes(4u));
        clitList.AddRange(BitConverter.GetBytes(2.0));
        clitList.AddRange(BitConverter.GetBytes(0.0));
        clitList.AddRange(BitConverter.GetBytes(0.0));
        clitList.AddRange(BitConverter.GetBytes(0.5)); // lit[0]=2.0 at index 0, lit[3]=0.5 at index 3
        byte[] clit = clitList.ToArray();

        // mov1 c2.x (OUTPUT table 4, index 8) = lit[0] (2.0)
        uint[] fxlcWords = [1, (0x1000u << 16) | 1u, 1, 0, 1, 0, 0, 4, 8, 0xF0F0F0F0, 0x0F0F0F0F];
        byte[] fxlc = fxlcWords.SelectMany(v => BitConverter.GetBytes(v)).ToArray();
        byte[] prsi = new uint[] { 0, 0, 0, 1, 0, 0, 1, 2, 1 }.SelectMany(v => BitConverter.GetBytes(v)).ToArray();

        return PreshaderDisassemblerTests.BuildPresCommentBlock(ctab, prsi, clit, fxlc);
    }

    private static class CleanFx9Builder
    {
        public static byte[] Build((string Name, byte[]? Ps, byte[]? Vs)[] passes)
        {
            // base = byte immediately after [0xFEFF0901][offsetToStructured]
            // All offsets inside FX9 (names, types, structuredOffset) are relative to base.
            var baseBytes = new List<byte>();
            baseBytes.AddRange(BitConverter.GetBytes(0xFEFF0901u));
            baseBytes.AddRange(BitConverter.GetBytes(0u)); // [0..4] tag, [4..8] offset to structured
            // Offsets relative to base (base[0] = tag!):
            // MojoShader: read_version_token reads tag at pos 0 (4 bytes), then reads `offset` at pos 4..8,
            // then sets `base = ptr` (pos 8), `ptr = base + offset`.
            // IMPORTANT: `readstring(base, nameOffset, ...)` uses that same `base` (pos 8)!
            // So offsets for strings/types/values are relative to pos 8, and `offset` is also relative to pos 8.
            // Therefore we slice body AFTER the 8-byte tag+offset and treat offsets relative to after those 8 bytes.

            var pool = new List<byte>(); // starts at _base (pos 8)
            int AddString(string s)
            {
                int at = pool.Count;
                byte[] b = Encoding.ASCII.GetBytes(s + "\0");
                pool.AddRange(BitConverter.GetBytes(b.Length));
                pool.AddRange(b);
                while (pool.Count % 4 != 0) pool.Add(0);
                return at;
            }

            var poolParams = new List<(int toff, int voff)>();
            // Param 0: uScale float2 default (4, 8); Param 1: Epsilon float default 1e-10
            foreach (var (name, vals, cols) in new[] { ("uScale", new[] { 4f, 8f }, 2), ("Epsilon", new[] { 1e-10f }, 1) })
            {
                int nameOff = AddString(name);
                int typeOff = pool.Count;
                pool.AddRange(BitConverter.GetBytes(3u)); // Float
                pool.AddRange(BitConverter.GetBytes(cols == 1 ? 0u : 1u));
                pool.AddRange(BitConverter.GetBytes((uint)nameOff));
                pool.AddRange(BitConverter.GetBytes(0u));
                pool.AddRange(BitConverter.GetBytes(0u)); // elements
                pool.AddRange(BitConverter.GetBytes((uint)cols));
                pool.AddRange(BitConverter.GetBytes(1u)); // rows
                int valOff = pool.Count;
                for (int r = 0; r < vals.Length; r += cols)
                {
                    for (int c = 0; c < 4; c++)
                        pool.AddRange(BitConverter.GetBytes(c < cols ? vals[r + c] : 0f));
                }
                poolParams.Add((typeOff, valOff));
            }

            int techNameOff = AddString("Tech");

            // Pre-emit shader state type blocks for each pass so state records only reference offsets.
            var passStateTypes = new List<List<(uint op, int toff, int voff)>>();
            for (int p = 0; p < passes.Length; p++)
            {
                var list = new List<(uint op, int toff, int voff)>();
                if (passes[p].Ps != null)
                {
                    var st = EmitShaderState(pool, true);
                    list.Add((147, st.toff, st.voff));
                }
                if (passes[p].Vs != null)
                {
                    var st = EmitShaderState(pool, false);
                    list.Add((146, st.toff, st.voff));
                }
                var bt = EmitBoolState(pool);
                list.Add((14, bt.toff, bt.voff)); // AlphaBlendEnable = TRUE
                passStateTypes.Add(list);
            }

            // Build parameter + technique/pass headers (which reference pool string offsets, known already):
            var paramRecords = new List<byte[]>();
            foreach (var (toff, voff) in poolParams)
                paramRecords.Add([.. BitConverter.GetBytes(toff), .. BitConverter.GetBytes(voff), .. BitConverter.GetBytes(0u), .. BitConverter.GetBytes(0u)]);

            var techRecords = new List<byte>();
            void W32(uint v) => techRecords.AddRange(BitConverter.GetBytes(v));
            W32((uint)techNameOff); W32(0); W32((uint)passes.Length);
            for (int p = 0; p < passes.Length; p++)
            {
                int pnameOff = AddString(passes[p].Name);
                W32((uint)pnameOff); W32(0); W32((uint)passStateTypes[p].Count);
                foreach (var (op, toff, voff) in passStateTypes[p])
                {
                    W32(op); W32(0); W32((uint)toff); W32((uint)voff);
                }
            }

            // Find passIndices for state indices to build large objects in reverse order:
            // Large object header: [techniqueIndex, passIndex, elementIndex, stateIndex, usage, length] (24 bytes), then payload (padded).
            var largeObjs = new List<(uint passIdx, uint stateIdx, byte[] payload)>();
            for (int p = 0; p < passes.Length; p++)
            {
                int si = 0;
                if (passes[p].Ps != null) { largeObjs.Add(((uint)p, (uint)si, passes[p].Ps!)); si++; }
                if (passes[p].Vs != null) { largeObjs.Add(((uint)p, (uint)si, passes[p].Vs!)); si++; }
            }
            largeObjs.Reverse(); // D3DX9 writes large objects in reverse!

            int structuredOffset = pool.Count;
            pool.AddRange(BitConverter.GetBytes((uint)poolParams.Count));
            pool.AddRange(BitConverter.GetBytes(1u)); // 1 technique
            pool.AddRange(BitConverter.GetBytes(0u)); // class slots
            pool.AddRange(BitConverter.GetBytes(4u)); // numObjects >= unique states (we have at most 4 shader states)
            foreach (var pr in paramRecords) pool.AddRange(pr);
            pool.AddRange(techRecords);
            pool.AddRange(BitConverter.GetBytes(0u)); // numSmallObjects
            pool.AddRange(BitConverter.GetBytes((uint)largeObjs.Count)); // numLargeObjects
            foreach (var (passIdx, stateIdx, payload) in largeObjs)
            {
                pool.AddRange(BitConverter.GetBytes(0u)); // techniqueIndex 0
                pool.AddRange(BitConverter.GetBytes(passIdx));
                pool.AddRange(BitConverter.GetBytes(0xFFFFFFFFu)); // elementIndex
                pool.AddRange(BitConverter.GetBytes(stateIdx));
                pool.AddRange(BitConverter.GetBytes(0u)); // usage 0 (compiled shader)
                pool.AddRange(BitConverter.GetBytes((uint)payload.Length));
                pool.AddRange(payload);
                while (pool.Count % 4 != 0) pool.Add(0);
            }

            BitConverter.GetBytes((uint)structuredOffset).CopyTo(baseBytes.ToArray(), 4);
            byte[] result = [.. baseBytes, .. pool];
            // Patch structuredOffset at result[4]:
            BitConverter.GetBytes((uint)structuredOffset).CopyTo(result, 4);

            // Wrap in XNA4 0xBCF00BCF header: [0xBCF00BCF][skipToOffset][... padding ...][0xFEFF0901...]
            const int xnaSkipTo = 16; // put fx start at byte 16 in XNA wrapper
            var wrapped = new List<byte>();
            wrapped.AddRange(BitConverter.GetBytes(0xBCF00BCFu));
            wrapped.AddRange(BitConverter.GetBytes((uint)xnaSkipTo));
            wrapped.AddRange(BitConverter.GetBytes(0u));
            wrapped.AddRange(BitConverter.GetBytes(0u));
            wrapped.AddRange(result);
            return wrapped.ToArray();
        }

        private static (int toff, int voff) EmitShaderState(List<byte> pool, bool isPs)
        {
            byte[] nameBytes = Encoding.ASCII.GetBytes((isPs ? "PixelShader" : "VertexShader") + "\0");
            int nameOff = pool.Count;
            pool.AddRange(BitConverter.GetBytes(nameBytes.Length));
            pool.AddRange(nameBytes);
            while (pool.Count % 4 != 0) pool.Add(0);
            int typeOff = pool.Count;
            pool.AddRange(BitConverter.GetBytes(isPs ? 15u : 16u));
            pool.AddRange(BitConverter.GetBytes(4u)); // Object
            pool.AddRange(BitConverter.GetBytes((uint)nameOff));
            pool.AddRange(BitConverter.GetBytes(0u));
            pool.AddRange(BitConverter.GetBytes(0u)); // elements
            int valOff = pool.Count;
            pool.AddRange(BitConverter.GetBytes(0u)); // object id placeholder (overwritten via large object state ref)
            while (pool.Count % 4 != 0) pool.Add(0);
            return (typeOff, valOff);
        }

        private static (int toff, int voff) EmitBoolState(List<byte> pool)
        {
            byte[] nameBytes = Encoding.ASCII.GetBytes("AlphaBlendEnable\0");
            int nameOff = pool.Count;
            pool.AddRange(BitConverter.GetBytes(nameBytes.Length));
            pool.AddRange(nameBytes);
            while (pool.Count % 4 != 0) pool.Add(0);
            int typeOff = pool.Count;
            pool.AddRange(BitConverter.GetBytes(1u)); // Bool
            pool.AddRange(BitConverter.GetBytes(0u)); // Scalar
            pool.AddRange(BitConverter.GetBytes((uint)nameOff));
            pool.AddRange(BitConverter.GetBytes(0u));
            pool.AddRange(BitConverter.GetBytes(0u)); // elements
            pool.AddRange(BitConverter.GetBytes(1u)); // rows
            pool.AddRange(BitConverter.GetBytes(1u)); // cols
            int valOff = pool.Count;
            pool.AddRange(BitConverter.GetBytes(1u));
            return (typeOff, valOff);
        }
    }

    [Fact]
    public void Fx9Effect_TryParse_ReadsPassNamesInOrder_AndParameterDefaults()
    {
        byte[] effect = BuildSyntheticEffect();
        Fx9Effect fx = Fx9Effect.TryParse(effect)!;
        Assert.NotNull(fx);
        Assert.Single(fx.Techniques);
        Assert.Equal("Tech", fx.Techniques[0].Name);
        Assert.Equal(["Alpha", "Beta", "Gamma"], fx.Techniques[0].Passes.Select(p => p.Name).ToArray());

        var uScale = fx.Parameters.Single(p => p.Name == "uScale");
        Assert.Contains("4", uScale.FormatDefaultValue());
        Assert.Contains("8", uScale.FormatDefaultValue());
        var eps = fx.Parameters.Single(p => p.Name == "Epsilon");
        Assert.NotNull(eps.FormatDefaultValue());
        Assert.Contains("E-10", eps.FormatDefaultValue(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Fx9Effect_ExtractEffectShaders_OrdersByPassAndBindsPreshaderInPlace()
    {
        byte[] effect = BuildSyntheticEffect();
        IReadOnlyList<ShaderBlob> blobs = ShaderDisassembler.ExtractEffectShaders(effect);

        // Expected container-order blobs: Alpha PS, Beta PS (with PRES), Gamma PS, Gamma VS
        Assert.Equal(4, blobs.Count);
        Assert.StartsWith("Tech.Alpha", blobs[0].Label);
        Assert.StartsWith("Tech.Beta", blobs[1].Label);
        Assert.NotNull(blobs[1].Preshader);   // Preshader bound ONLY to Beta, not Alpha!
        Assert.Null(blobs[0].Preshader);
        Assert.Null(blobs[2].Preshader);
        Assert.Null(blobs[3].Preshader);
        Assert.False(blobs[3].IsPixelShader); // Gamma VS

        // Check PRES folded value: c2.x = 2 (literal 2.0)
        var folded = PreshaderDisassembler.FoldConstants(blobs[1].Preshader!);
        Assert.Contains("c2.x", folded.Keys);
    }

    [Fact]
    public void ShaderPassExporter_WritesNamedPassFilesAndIndex()
    {
        byte[] effect = BuildSyntheticEffect();
        string outDir = Path.Combine(Path.GetTempPath(), "terraria-shader-tests", Guid.NewGuid().ToString("N"));
        try
        {
            var warnings = new List<string>();
            int passCount = ShaderPassExporter.Export(effect, "Synthetic", "Synthetic.xnb", outDir, warnings);
            Assert.Equal(3, passCount);
            Assert.True(File.Exists(Path.Combine(outDir, "Synthetic.fx")), "Warnings: " + string.Join(" | ", warnings));
            Assert.True(File.Exists(Path.Combine(outDir, "Synthetic.disasm")));
            Assert.True(File.Exists(Path.Combine(outDir, "Synthetic", "INDEX.md")));
            Assert.True(File.Exists(Path.Combine(outDir, "Synthetic", "Tech.Beta.hlsl")));

            string index = File.ReadAllText(Path.Combine(outDir, "Synthetic", "INDEX.md"));
            Assert.Contains("| 0 | `Alpha`", index);
            Assert.Contains("| 1 | `Beta`", index);
            Assert.Contains("| 2 | `Gamma`", index);
            string disasm = File.ReadAllText(Path.Combine(outDir, "Synthetic.disasm"));
            Assert.Contains("AlphaBlendEnable", disasm); // non-shader pass state preserved

            string betaHlsl = File.ReadAllText(Path.Combine(outDir, "Synthetic", "Tech.Beta.hlsl"));
            Assert.Contains("ps_2_0", betaHlsl);
        }
        finally
        {
            if (Directory.Exists(outDir))
                Directory.Delete(outDir, recursive: true);
        }
    }
}
