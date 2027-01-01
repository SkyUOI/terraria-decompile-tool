// Exports an XNA4/FX9 effect into:
//   * <Name>.fx        — full decompiled fx_2_0 effect source (HLSL via HlslDecompiler,
//                        with preshader expressions inlined, plus render states)
//   * <Name>.disasm    — exact per-pass fxc assembly + CTAB + embedded preshader folding
//   * <Name>/INDEX.md  — pass order, VS/PS bindings, parameter defaults, call-site notes
//   * <Name>/<Technique>.<Pass>[...].hlsl — per-pass high-level HLSL + exact assembly + preshader notes

using System.Globalization;
using System.Text;
using HlslDecompiler;
using HlslDecompiler.DirectXShaderModel;
using HlslDecompiler.Hlsl;

namespace TerrariaDecompileTool.Core;

public static class ShaderPassExporter
{
    /// <summary>
    /// Writes all shader reference outputs for a single extracted effect/cso into
    /// <paramref name="contentOutputDir"/>. <paramref name="baseName"/> is the file
    /// stem (e.g. "PixelShader"). Returns the number of passes/blobs exported.
    /// </summary>
    public static int Export(
        byte[] effectData,
        string baseName,
        string relativeSourcePath,
        string contentOutputDir,
        List<string> warnings)
    {
        Directory.CreateDirectory(contentOutputDir);
        Fx9Effect? fx = Fx9Effect.TryParse(effectData, warnings);

        if (fx != null)
        {
            string? fullHlsl = TryWriteFullEffectHlsl(effectData, warnings);
            if (fullHlsl != null)
            {
                File.WriteAllText(Path.Combine(contentOutputDir, baseName + ".fx"), fullHlsl, new UTF8Encoding(false));
            }

            return WriteStructuredEffectOutputs(fx, baseName, relativeSourcePath, contentOutputDir, warnings, fullHlsl != null);
        }

        IReadOnlyList<ShaderBlob> rawBlobs = ShaderDisassembler.ExtractEffectShaders(effectData);
        var sb = new StringBuilder();
        sb.AppendLine($"// Disassembled from {relativeSourcePath}");
        sb.AppendLine($"// Raw shader token stream ({rawBlobs.Count} shader blob(s)); no FX9 technique/pass structure found.");
        for (int i = 0; i < rawBlobs.Count; i++)
        {
            ShaderBlob b = rawBlobs[i];
            sb.AppendLine();
            sb.AppendLine($"// ===== blob {i + 1}: {(b.IsPixelShader ? "pixel" : "vertex")} {b.MajorVersion}.{b.MinorVersion} =====");
            sb.AppendLine(ShaderDisassembler.Disassemble(b));
            if (b.Preshader != null)
            {
                sb.AppendLine($"// Embedded preshader for blob {i + 1}:");
                sb.AppendLine(PreshaderDisassembler.Disassemble(b.Preshader, 0).TrimEnd());
            }
        }

        File.WriteAllText(Path.Combine(contentOutputDir, baseName + ".disasm"), sb.ToString(), new UTF8Encoding(false));

        string passDir = Path.Combine(contentOutputDir, baseName);
        Directory.CreateDirectory(passDir);
        for (int i = 0; i < rawBlobs.Count; i++)
        {
            ShaderBlob b = rawBlobs[i];
            string fn = SanitizeHlslIdentifier($"blob{i + 1}");
            string? hlsl = TryDecompileStandaloneBytecode(b.ByteCode, warnings);
            var passText = new StringBuilder();
            passText.AppendLine($"// {(b.IsPixelShader ? "ps" : "vs")}_{b.MajorVersion}_{b.MinorVersion} from {relativeSourcePath}");
            passText.AppendLine();
            passText.AppendLine(hlsl ?? "// (HLSL decompilation unavailable; see assembly below.)");
            passText.AppendLine();
            passText.AppendLine("// ===== Assembly =====");
            AppendPrefixedLines(passText, ShaderDisassembler.Disassemble(b), "// ");
            File.WriteAllText(Path.Combine(passDir, $"blob{i + 1}.hlsl"), passText.ToString(), new UTF8Encoding(false));
        }
        return rawBlobs.Count;
    }

    private static string? TryWriteFullEffectHlsl(byte[] effectData, List<string> warnings)
    {
        try
        {
            using var ms = new MemoryStream(effectData, writable: false);
            var reader = new EffectReader(ms, leaveOpen: true);
            D3D9Effect effect = reader.ReadD3D9Effect();
            var writer = new D3D9EffectWriter(effect, doAstAnalysis: true);
            var sw = new StringWriter();
            writer.Write(sw);
            return sw.ToString().Replace("\r\n", "\n");
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or InvalidDataException or NotImplementedException or NotSupportedException or EndOfStreamException or IOException)
        {
            warnings.Add($"Full-effect HLSL decompilation failed: {ex.Message}");
            return null;
        }
    }

    private static string? TryDecompileStandaloneBytecode(byte[] bytecode, List<string> warnings)
    {
        try
        {
            var model = new ShaderReader(new MemoryStream(bytecode, writable: false)).ReadShader();
            var writer = new HlslAstWriter(model);
            using var sw = new StringWriter();
            writer.Write(sw);
            return sw.ToString().Replace("\r\n", "\n");
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or InvalidDataException or NotImplementedException or NotSupportedException or EndOfStreamException or IOException)
        {
            warnings.Add($"Standalone HLSL decompilation failed: {ex.Message}");
            return null;
        }
    }

    private static int WriteStructuredEffectOutputs(
        Fx9Effect fx,
        string baseName,
        string relativeSourcePath,
        string contentOutputDir,
        List<string> warnings,
        bool fullEffectWritten)
    {
        var disasm = new StringBuilder();
        disasm.AppendLine($"// Disassembled from {relativeSourcePath}");
        disasm.AppendLine("// Ordered by technique and pass in the FX9 container (NOT reversed file-object order).");
        disasm.AppendLine("// Each pass's embedded PRES preshader is parsed from that shader's own comment tokens and bound 1:1.");
        if (fullEffectWritten)
            disasm.AppendLine($"// High-level HLSL decompilation of the whole effect: {baseName}.fx (and per pass in {baseName}/)");

        var index = new StringBuilder();
        index.AppendLine($"# {baseName} — Shader Pass Index");
        index.AppendLine();
        index.AppendLine($"Source asset: `{relativeSourcePath}`  ");
        index.AppendLine($"Parameters: {fx.Parameters.Count} · Techniques: {fx.Techniques.Count} · Passes: {fx.Techniques.Sum(t => t.Passes.Count)}  ");
        if (fullEffectWritten)
            index.AppendLine($"Full decompiled effect (all techniques/passes, uniforms, states): [{baseName}.fx](../{baseName}.fx)  ");
        index.AppendLine("Exact assembly + per-shader preshader folding: `" + baseName + ".disasm`");
        index.AppendLine();
        index.AppendLine("Notes:");
        index.AppendLine("- Passes are listed in **container order** (`Passes[0]`, `Passes[1]`, ...), matching `Effect.CurrentTechnique.Passes[i]`.");
        index.AppendLine("- Offsets like `@ 0x3C48` point to the shader's version token inside the extracted `.effect` file, so you can jump straight to it if needed.");
        index.AppendLine("- Preshaders embedded inside a shader's `PRES` comment are already symbolically folded and inlined into the `.hlsl` HLSL.");
        index.AppendLine();

        WriteParameterSummary(index, fx);

        string passDir = Path.Combine(contentOutputDir, baseName);
        Directory.CreateDirectory(passDir);

        int sectionCounter = 0;
        var usedFileNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (Fx9EffectTechnique tech in fx.Techniques)
        {
            index.AppendLine($"## Technique `{tech.Name}` ({tech.Passes.Count} passes)");
            index.AppendLine();
            index.AppendLine("| # | Pass | PS | VS | Files | Call-site / notes |");
            index.AppendLine("|---|------|----|----|-------|-------------------|");

            for (int pIndex = 0; pIndex < tech.Passes.Count; pIndex++)
            {
                Fx9EffectPass pass = tech.Passes[pIndex];
                sectionCounter++;

                List<ShaderBlob> psBlobs = CollectPassBlobs(pass, isPixel: true);
                List<ShaderBlob> vsBlobs = CollectPassBlobs(pass, isPixel: false);

                string psSummary = FormatBlobSummary(psBlobs);
                string vsSummary = FormatBlobSummary(vsBlobs);

                List<string> notes = GetPassNotes(baseName, pass.Name, pIndex, tech.Passes);
                if (vsBlobs.Count > 0)
                    notes.Add("Uses both a vertex shader and a pixel shader (see VS section below).");

                string baseFileName = MakeSafeFileName($"{tech.Name}.{pass.Name}");
                if (tech.Passes.Count(p => p.Name == pass.Name) > 1)
                    baseFileName += $"_{pIndex}";
                string candidate = baseFileName + ".hlsl";
                int suffix = 2;
                while (!usedFileNames.Add(candidate))
                {
                    candidate = $"{baseFileName}_{suffix++}.hlsl";
                }
                string primaryFile = candidate;

                var passText = new StringBuilder();
                passText.AppendLine($"// {baseName} — Technique `{tech.Name}`, Pass {pIndex} `{pass.Name}`");
                passText.AppendLine($"// Source: {relativeSourcePath}");
                foreach (string n in notes)
                    passText.AppendLine($"// Notes: {n}");
                foreach (string st in NonShaderStateComments(pass))
                    passText.AppendLine($"// State: {st}");
                passText.AppendLine($"// Full-effect file: ../{baseName}.fx   |   Exact assembly: ../{baseName}.disasm (section [{sectionCounter}])");
                passText.AppendLine("//");
                passText.AppendLine("// Godot .gdshader porting reminders:");
                passText.AppendLine("//   lerp(a,b,t) -> mix(a,b,t); frac(x) -> fract(x); saturate(x) -> clamp(x, 0.0, 1.0);");
                passText.AppendLine("//   tex2D(s, uv) -> texture(s, uv); floatN(...) -> vecN(...);");
                passText.AppendLine("//   fmod(x, 1.0) is SIGNED (x - trunc(x)), unlike fract(x) = x - floor(x).");
                passText.AppendLine("//   Preshader outputs are ALREADY inlined into the expressions below.");

                // Render a self-contained HLSL file with uniforms declared once at the top and each stage's
                // structs/functions prefixed so the file compiles standalone without duplicate declarations.
                AppendPassHlslSections(passText, psBlobs, vsBlobs, $"{baseName}_{pIndex}_{pass.Name}", warnings);

                AppendUniformReferenceList(passText, fx, psBlobs, vsBlobs);

                foreach (ShaderBlob b in vsBlobs.Concat(psBlobs))
                {
                    if (b.Preshader != null)
                    {
                        var folded = PreshaderDisassembler.FoldConstants(b.Preshader);
                        if (folded.Count > 0)
                        {
                            passText.AppendLine($"// Embedded preshader folded constants ({(b.IsPixelShader ? "ps" : "vs")} — CPU-computed cN referenced in assembly):");
                            foreach ((string reg, string expr) in folded)
                                passText.AppendLine($"//   {reg,-8} = {expr}");
                            passText.AppendLine();
                        }
                    }

                    passText.AppendLine($"// ===== {(b.IsPixelShader ? "Pixel" : "Vertex")} Shader Exact Assembly: {b.MajorVersion}.{b.MinorVersion} @ 0x{b.OffsetInContainer:X} =====");
                    AppendPrefixedLines(passText, ShaderDisassembler.Disassemble(b), "// ");
                    passText.AppendLine();
                }

                File.WriteAllText(Path.Combine(passDir, primaryFile), passText.ToString(), new UTF8Encoding(false));

                // Aggregate .disasm
                disasm.AppendLine();
                disasm.AppendLine("// =======================================================================");
                disasm.AppendLine($"// [{sectionCounter}] Technique `{tech.Name}` Pass {pIndex}: `{pass.Name}`");
                foreach (string n in notes)
                    disasm.AppendLine("// " + n);
                foreach (string st in NonShaderStateComments(pass))
                    disasm.AppendLine("// state: " + st);
                disasm.AppendLine("// =======================================================================");

                foreach (ShaderBlob b in vsBlobs.Concat(psBlobs))
                {
                    disasm.AppendLine();
                    disasm.AppendLine($"// ----- {(b.IsPixelShader ? "pixel" : "vertex")} shader {b.MajorVersion}.{b.MinorVersion} @ 0x{b.OffsetInContainer:X} ({b.Label ?? pass.Name}) -----");
                    disasm.AppendLine(ShaderDisassembler.Disassemble(b).TrimEnd());
                    if (b.Preshader != null)
                    {
                        disasm.AppendLine();
                        disasm.AppendLine($"// Embedded preshader for `{pass.Name}` ({(b.IsPixelShader ? "ps" : "vs")}) — runs on CPU before this shader:");
                        disasm.AppendLine(PreshaderDisassembler.Disassemble(b.Preshader, 0).TrimEnd());
                    }
                }

                if (vsBlobs.Count == 0 && psBlobs.Count == 0)
                    disasm.AppendLine("// (No direct shader state bound to this pass.)");

                string noteSummary = string.Join("; ", notes);
                if (noteSummary.Length > 160)
                    noteSummary = noteSummary[..157] + "...";
                string links = $"[{primaryFile}]({primaryFile})";
                index.AppendLine($"| {pIndex} | `{EscapePipe(pass.Name)}` | {psSummary} | {vsSummary} | {links} | {EscapePipe(noteSummary)} |");
            }

            index.AppendLine();
        }

        if (baseName.Equals("TileShader", StringComparison.OrdinalIgnoreCase))
            AppendTilePaintMapping(index);

        AppendMigrationGuide(index);

        File.WriteAllText(Path.Combine(contentOutputDir, baseName + ".disasm"), disasm.ToString(), new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(passDir, "INDEX.md"), index.ToString(), new UTF8Encoding(false));

        return fx.Techniques.Sum(t => t.Passes.Count);
    }

    private static string FormatBlobSummary(List<ShaderBlob> blobs) =>
        blobs.Count == 0
            ? "—"
            : string.Join("<br>", blobs.Select(b => $"`{b.MajorVersion}.{b.MinorVersion}` `0x{b.OffsetInContainer:X}`" + (b.Preshader != null ? " (PRES)" : "")));

    private static void WriteParameterSummary(StringBuilder index, Fx9Effect fx)
    {
        index.AppendLine("## Global Parameters & Defaults");
        index.AppendLine();
        index.AppendLine("| Parameter | HLSL type | Default | Meaning / C# source |");
        index.AppendLine("|-----------|-----------|---------|---------------------|");
        foreach (Fx9EffectValue p in fx.Parameters)
        {
            string def = p.FormatDefaultValue() ?? (p.IsSampler ? $"sampler_state ({p.Name})" : "—");
            index.AppendLine($"| `{EscapePipe(p.Name ?? "")}` | `{p.HlslTypeName}` | `{EscapePipe(def)}` | {EscapePipe(ParameterMeaning(p.Name))} |");
        }
        index.AppendLine();
    }

    private static string ParameterMeaning(string? name) => name switch
    {
        "uImage0" or "uImage1" or "uImage2" or "uImage3" => $"Texture sampler `{name}` (`ShaderData.UseImage`, default screen/texture target)",
        "s0" => "Tile/paint source texture sampler (SpriteBatch texture)",
        "uColor" => "Primary color (`ShaderData.UseColor(r,g,b)` -> Vector3)",
        "uSecondaryColor" => "Secondary color (`ShaderData.UseSecondaryColor`)",
        "uOpacity" => "Effect blend opacity (`ShaderData.UseOpacity`, 0..1)",
        "uSaturation" => "Saturation factor (`ShaderData.UseSaturation`)",
        "uIntensity" => "Effect intensity (`ShaderData.UseIntensity`)",
        "uProgress" => "Animation/blend progress",
        "uTime" => "Animation time uniform",
        "uScreenResolution" => "Viewport resolution in pixels",
        "uScreenPosition" => "Screen-space offset in pixels (check `ScreenShaderData.Apply` for `offScreenRange` adjustments)",
        "uTargetPosition" => "Filter target position (set per-filter in C# `Apply`)",
        "uImageSize0" or "uImageSize1" or "uImageSize2" or "uImageSize3" => $"Pixel size (width, height) of texture `{name.Replace("Size", "")}`",
        "uImageOffset" => "UV offset of source region within texture",
        "uSceneSize" => "Full scene render-target pixel size",
        "uSceneOffset" => "Scene render-target UV offset",
        "uSourceRect" => "Source rectangle (x, y, width, height) in pixels",
        "uZoom" => "Zoom/scale factor",
        "uDirection" => "Direction value / vector (see C# caller)",
        "uRotation" => "Rotation angle",
        "uDrawPosition" => "Draw position offset in UV space",
        "uLightSource" => "Light source data",
        "uLegacyArmorSourceRect" => "Legacy armor sprite source rect (x, y, w, h)",
        "uLegacyArmorSheetSize" => "Legacy armor sprite sheet size in pixels",
        "uShaderSpecificData" => "Custom per-effect vec4 payload (`ShaderData` subclass / `UseShaderSpecificData`)",
        "MatrixTransform" => "Projection transform matrix (`MiscShaderData.UseProjectionMatrix`)",
        "uMultiChunkScene" => "Boolean: scene is drawn in multiple chunks (switches UV mapping)",
        "Epsilon" => "Small positive epsilon used in float comparisons",
        "leafMinHue" or "leafMaxHue" or "leafMinSat" or "leafMaxSat" or "leafHueTestOffset" or "invertSpecialGroupResult" =>
            "Tree foliage special-group hue filter (`TreePaintingSettings` via `TilePaintSystemV2`)",
        _ => string.Empty,
    };

    private static List<ShaderBlob> CollectPassBlobs(Fx9EffectPass pass, bool isPixel)
    {
        var list = new List<ShaderBlob>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (Fx9EffectState state in pass.States)
        {
            bool matches = state.Kind == Fx9StateKind.Shader && state.ShaderBytecode != null
                && state.Value.Type == (isPixel ? Fx9ParameterType.PixelShader : Fx9ParameterType.VertexShader);
            if (!matches)
                continue;
            byte[] bc = state.ShaderBytecode!;
            if (!seen.Add(Convert.ToBase64String(bc)))
                continue;
            ShaderBlob? blob = ShaderDisassembler.ParseShaderBytecode(bc);
            if (blob != null)
            {
                list.Add(blob with
                {
                    OffsetInContainer = state.ShaderFileOffset,
                    Label = pass.Name,
                });
            }
        }
        return list;
    }

    private static void AppendPassHlslSections(StringBuilder sb, List<ShaderBlob> psBlobs, List<ShaderBlob> vsBlobs, string functionBase, List<string> warnings)
    {
        var types = new Dictionary<string, ShaderTypeInfo>(StringComparer.Ordinal);
        var psFunctions = CollectStageFunctions(psBlobs, SanitizeHlslIdentifier(functionBase + "_PS"), types, warnings);
        var vsFunctions = CollectStageFunctions(vsBlobs, SanitizeHlslIdentifier(functionBase + "_VS"), types, warnings);

        if (psFunctions.Count == 0 && vsFunctions.Count == 0)
            return;

        sb.AppendLine();
        sb.AppendLine("// ===== Shared uniform declarations (includes preshader-only inputs) =====");
        sb.Append(FormatUniformDeclarations(types));

        if (psFunctions.Count > 0)
        {
            sb.AppendLine("// ===== Pixel Shader: High-level HLSL (preshaders inlined) =====");
            foreach (string fn in psFunctions)
            {
                sb.AppendLine(fn);
                sb.AppendLine();
            }
        }
        else if (psBlobs.Count > 0)
        {
            sb.AppendLine("// (High-level HLSL unavailable for PS; see assembly below.)");
        }

        if (vsFunctions.Count > 0)
        {
            sb.AppendLine("// ===== Vertex Shader: High-level HLSL =====");
            foreach (string fn in vsFunctions)
            {
                sb.AppendLine(fn);
                sb.AppendLine();
            }
        }
        else if (vsBlobs.Count > 0)
        {
            sb.AppendLine("// (High-level HLSL unavailable for VS; see assembly below.)");
        }
    }

    private static List<string> CollectStageFunctions(
        List<ShaderBlob> blobs,
        string functionBase,
        Dictionary<string, ShaderTypeInfo> types,
        List<string> warnings)
    {
        var functions = new List<string>();
        int i = 0;
        foreach (ShaderBlob b in blobs)
        {
            try
            {
                var model = new ShaderReader(new MemoryStream(b.ByteCode, writable: false)).ReadShader();
                string fnName = blobs.Count > 1 ? $"{functionBase}_{i}" : functionBase;
                var writer = new HlslAstWriter(model) { FunctionName = fnName };
                using var sw = new StringWriter();
                writer.Write(sw);
                foreach (var kv in writer.ConstantTypes)
                    types.TryAdd(kv.Key, kv.Value);
                functions.Add(sw.ToString().Replace("\r\n", "\n").Trim());
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or InvalidDataException or NotImplementedException or NotSupportedException or EndOfStreamException or IOException)
            {
                warnings.Add($"Pass HLSL decompilation failed ({functionBase}): {ex.Message}");
            }
            i++;
        }
        return functions;
    }

    private static string FormatUniformDeclarations(IReadOnlyDictionary<string, ShaderTypeInfo> types)
    {
        var sb = new StringBuilder();
        foreach ((string name, ShaderTypeInfo ti) in types
            .OrderBy(kv => kv.Value.ParameterType is ParameterType.Sampler or ParameterType.Sampler1D or ParameterType.Sampler2D or ParameterType.Sampler3D or ParameterType.SamplerCube ? 0 : 1)
            .ThenBy(kv => kv.Key, StringComparer.Ordinal))
        {
            sb.AppendLine($"{CtabTypeName(ti)} {name};");
        }
        if (sb.Length > 0)
            sb.AppendLine();
        return sb.ToString();
    }

    private static string CtabTypeName(ShaderTypeInfo ti)
    {
        string scalar = ti.ParameterType switch
        {
            ParameterType.Bool => "bool",
            ParameterType.Int => "int",
            ParameterType.Float => "float",
            ParameterType.Sampler => "sampler",
            ParameterType.Sampler1D => "sampler1D",
            ParameterType.Sampler2D => "sampler2D",
            ParameterType.Sampler3D => "sampler3D",
            ParameterType.SamplerCube => "samplerCUBE",
            ParameterType.Texture2D => "texture2D",
            _ => "float",
        };

        if (ti.ParameterClass == ParameterClass.Scalar || ti.ParameterClass == ParameterClass.Object)
            return scalar;
        if (ti.ParameterClass == ParameterClass.Vector)
            return scalar + Math.Max(ti.Columns, 1);
        return $"{scalar}{Math.Max(ti.Rows, 1)}x{Math.Max(ti.Columns, 1)}";
    }

    private static void AppendUniformReferenceList(StringBuilder sb, Fx9Effect fx, List<ShaderBlob> psBlobs, List<ShaderBlob> vsBlobs)
    {
        var usedNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (ShaderBlob b in vsBlobs.Concat(psBlobs))
        {
            foreach (ShaderConstant c in b.Constants)
                usedNames.Add(c.Name);
            if (b.Preshader != null)
                foreach (ShaderConstant c in b.Preshader.Symbols)
                    usedNames.Add(c.Name);
        }

        var lines = new List<string>();
        foreach (Fx9EffectValue p in fx.Parameters)
        {
            if (p.Name != null && usedNames.Contains(p.Name))
            {
                string? def = p.FormatDefaultValue();
                string meaning = ParameterMeaning(p.Name);
                lines.Add($"//   {p.HlslTypeName,-10} {p.Name,-24}{(def != null ? $" [default {def}]" : "")}{(meaning.Length > 0 ? $" — {meaning}" : "")}");
            }
        }

        if (lines.Count > 0)
        {
            sb.AppendLine("// Referenced global uniforms:");
            foreach (string l in lines)
                sb.AppendLine(l);
            sb.AppendLine();
        }
    }

    private static IEnumerable<string> NonShaderStateComments(Fx9EffectPass pass)
    {
        foreach (Fx9EffectState s in pass.States)
        {
            if (s.Kind != Fx9StateKind.Constant)
                continue;
            if (s.Value.Class == Fx9ParameterClass.Object && s.Value.Type == Fx9ParameterType.Void)
                continue;
            string formatted = s.FormatAssignment();
            if (!formatted.EndsWith("= NULL;", StringComparison.Ordinal) && !formatted.EndsWith("= 0;", StringComparison.Ordinal))
                yield return formatted;
        }
    }

    private static List<string> GetPassNotes(string baseName, string passName, int passIndex, IReadOnlyList<Fx9EffectPass> allPasses)
    {
        var notes = new List<string>();
        if (KnownPassUsages.TryGetValue(baseName, out var perEffect) && perEffect.TryGetValue(passName, out var usages))
            notes.AddRange(usages);

        int dupCount = allPasses.Count(p => p.Name == passName);
        if (dupCount > 1)
        {
            var indices = Enumerable.Range(0, allPasses.Count).Where(i => allPasses[i].Name == passName).ToArray();
            byte[][]? currentBytes = GetStageFingerprints(allPasses[passIndex]);
            bool allIdentical = indices.All(idx => currentBytes != null && AreBytecodesEqual(GetStageFingerprints(allPasses[idx]), currentBytes));

            if (allIdentical)
            {
                notes.Add($"Pass name `{passName}` appears at indices {string.Join(", ", indices)}, and these duplicate passes have identical shader bytecode (pass index {passIndex} here); C# lookup by pass name (`ShaderData` ctor) resolves to the first one ({indices[0]}).");
            }
            else
            {
                notes.Add($"Name `{passName}` appears {dupCount} times with DIFFERENT bytecode (pass indices {string.Join(", ", indices)}); this file is pass index {passIndex}.");
            }
        }

        if (baseName.Equals("TileShader", StringComparison.OrdinalIgnoreCase))
        {
            var inputs = new List<string>();
            for (int p = 0; p <= 31; p++)
            {
                if (ConvertPaintId(p, false, false) == passIndex)
                    inputs.Add($"PaintID {p}");
                else if (ConvertPaintId(p, true, false) == passIndex)
                    inputs.Add($"PaintID {p} on grass/foliage (`isUsedForPaintingGrass=true`)");
                else if (ConvertPaintId(p, false, true) == passIndex)
                    inputs.Add($"PaintID {p} on walls (`useWallShaderHacks=true`)");
            }
            if (inputs.Count > 0)
                notes.Add("Reached via `Main.ConvertPaintIdToTileShaderIndex` from: " + string.Join(", ", inputs));
        }
        return notes;
    }

    private static byte[][] GetStageFingerprints(Fx9EffectPass pass)
    {
        return pass.States
            .Where(s => s.Kind == Fx9StateKind.Shader && s.ShaderBytecode != null)
            .OrderBy(s => s.Value.Type == Fx9ParameterType.VertexShader ? 0 : 1)
            .Select(s => s.ShaderBytecode!)
            .ToArray();
    }

    private static bool AreBytecodesEqual(byte[][]? a, byte[][]? b)
    {
        if (a == null || b == null || a.Length != b.Length || a.Length == 0)
            return false;
        for (int i = 0; i < a.Length; i++)
            if (!a[i].AsSpan().SequenceEqual(b[i]))
                return false;
        return true;
    }

    private static void AppendTilePaintMapping(StringBuilder sb)
    {
        sb.AppendLine("## `TileShader` Paint ID → Pass Index Mapping");
        sb.AppendLine();
        sb.AppendLine("Computed from `Main.ConvertPaintIdToTileShaderIndex(paintIndexOnTile, isUsedForPaintingGrass, useWallShaderHacks)`:");
        sb.AppendLine();
        sb.AppendLine("```csharp");
        sb.AppendLine("if (paintIndexOnTile == 31) return 0;");
        sb.AppendLine("if (paintIndexOnTile == 30 && useWallShaderHacks) return 43;");
        sb.AppendLine("if (paintIndexOnTile >= 28) return paintIndexOnTile + 12;");
        sb.AppendLine("if (isUsedForPaintingGrass && paintIndexOnTile >= 1 && paintIndexOnTile <= 12) return paintIndexOnTile + 27;");
        sb.AppendLine("return paintIndexOnTile;");
        sb.AppendLine("```");
        sb.AppendLine();
        sb.AppendLine("`TilePaintSystemV2.ARenderTargetHolder.PrepareShader` sets `leafHueTestOffset`, `leafMinHue`, `leafMaxHue`, `leafMinSat`, `leafMaxSat`, `invertSpecialGroupResult`, then applies `CurrentTechnique.Passes[index]`.");
        sb.AppendLine();
        sb.AppendLine("| Pass index | Pass name | Reached by Paint ID(s) (`paintIndexOnTile`) |");
        sb.AppendLine("|------------|-----------|---------------------------------------------|");

        string[] paintNames =
        [
            "None", "RedPaint", "OrangePaint", "YellowPaint", "LimePaint", "GreenPaint",
            "TealPaint", "CyanPaint", "SkyBluePaint", "BluePaint", "PurplePaint", "VioletPaint",
            "PinkPaint", "DeepRedPaint", "DeepOrangePaint", "DeepYellowPaint", "DeepLimePaint",
            "DeepGreenPaint", "DeepTealPaint", "DeepCyanPaint", "DeepSkyBluePaint", "DeepBluePaint",
            "DeepPurplePaint", "DeepVioletPaint", "DeepPinkPaint", "BlackPaint", "WhitePaint",
            "GrayPaint", "BrownPaint", "ShadowPaint", "NegativePaint", "IlluminantPaint",
        ];

        string PaintName(int id) => id >= 0 && id < paintNames.Length ? $" `{paintNames[id]}`" : string.Empty;

        for (int target = 0; target < 45; target++)
        {
            var baseIds = new List<int>();
            var grassIds = new List<int>();
            var wallIds = new List<int>();
            for (int p = 0; p <= 32; p++)
            {
                int plain = ConvertPaintId(p, false, false);
                if (plain == target) baseIds.Add(p);
                if (ConvertPaintId(p, true, false) == target && plain != target) grassIds.Add(p);
                if (ConvertPaintId(p, false, true) == target && plain != target) wallIds.Add(p);
            }

            static string JoinIds(List<int> ids, Func<int, string> fmt) =>
                ids.Count == 0 ? string.Empty : string.Join(", ", ids.Select(id => $"{id}{fmt(id)}"));

            string baseText = JoinIds(baseIds, PaintName);
            var extra = new List<string>();
            if (grassIds.Count > 0) extra.Add($"grass/foliage (`isUsedForPaintingGrass=true`): {JoinIds(grassIds, PaintName)}");
            if (wallIds.Count > 0) extra.Add($"wall shader hack (`useWallShaderHacks=true`): {JoinIds(wallIds, PaintName)}");
            string suffix = extra.Count > 0 ? " · " + string.Join(" · ", extra) : string.Empty;
            sb.AppendLine($"| {target} | `Pass{target + 1}` | {(baseText.Length > 0 ? baseText : "—")}{EscapePipe(suffix)} |");
        }

        sb.AppendLine();
    }

    internal static int ConvertPaintId(int paintIndexOnTile, bool isUsedForPaintingGrass, bool useWallShaderHacks)
    {
        if (paintIndexOnTile == 31) return 0;
        if (paintIndexOnTile == 30 && useWallShaderHacks) return 43;
        if (paintIndexOnTile >= 28) return paintIndexOnTile + 12;
        if (isUsedForPaintingGrass && paintIndexOnTile >= 1 && paintIndexOnTile <= 12) return paintIndexOnTile + 27;
        return paintIndexOnTile;
    }

    private static void AppendMigrationGuide(StringBuilder sb)
    {
        sb.AppendLine("## Porting to Terraria3D (Godot 4 / `.gdshader`)");
        sb.AppendLine();
        sb.AppendLine("1. **Preshaders are already inlined** — `cN` values computed on the CPU (such as `c0.xy = uImageSize0.xy / uSceneSize.xy` in `FilterCRT` or `c2.xyz = 1 - uColor.xyz` in `FilterColor`) appear directly as HLSL expressions. Pass the **named uniform parameters** (`uImageSize0`, `uColor`, `uTime`, ...) from C#; you do not need separate `cN` uniforms.");
        sb.AppendLine("2. **Pass lookup** — C# mostly selects passes by name (`new ScreenShaderData(\"FilterCRT\")`, `new ArmorShaderData(shader, \"ArmorColored\")`), except `TileShader` which uses `Passes[Main.ConvertPaintIdToTileShaderIndex(...)]` (table above). The duplicate `ArmorPlaid` passes (indices 19 and 21) have identical bytecode, so looking up by pass name and by either index yields the same shader.");
        sb.AppendLine("3. **Pair static HLSL with C# callers** — `ScreenShaderData.cs`, `ArmorShaderData.cs`, `MiscShaderData.cs`, `WaterShaderData.cs`, `DyeInitializer.cs`, `ScreenEffectInitializer.cs`, `TilePaintSystemV2.cs` show how `uShaderSpecificData`, `uProgress`, `uScreenPosition` (e.g. `offScreenRange = 192`), and multi-render-target passes are driven.");
        sb.AppendLine("4. **HLSL → Godot `.gdshader` equivalents**:");
        sb.AppendLine("   - Types: `float2/float3/float4` → `vec2/vec3/vec4`, `float4x4` → `mat4`, `sampler2D` → `sampler2D` (`uniform sampler2D uImage0 : filter_linear, repeat_disable;` matching C# `SamplerState`).");
        sb.AppendLine("   - Functions: `lerp(a,b,t)` → `mix(a,b,t)`, `frac(x)` → `fract(x)` (both HLSL `frac` and GLSL/Godot `fract` compute `x - floor(x)`), `saturate(x)` → `clamp(x, 0.0, 1.0)`, `rsq(x)` → `inversesqrt(x)`, `rcp(x)` → `1.0 / x`, `tex2D(s, uv)` → `texture(s, uv)`.");
        sb.AppendLine("   - **`fmod` warning**: HLSL `fmod(x, y)` = `x - trunc(x / y) * y` (sign follows dividend `x`); Godot's `fract()` is `x - floor(x)` (always in `[0, 1)`). Write `x - trunc(x / y) * y` in `.gdshader` when translating `fmod`.");
        sb.AppendLine("   - Render-target Y orientation: FNA on OpenGL vs Godot Vulkan may differ for FBO UVs (`uv.y` flip). Verify against a RenderDoc capture on Linux Terraria rather than guessing.");
        sb.AppendLine("5. **Dynamic ground truth**: Re-Logic never published `.fx` sources — these files are decompiled from the official `.xnb` `EffectReader` payload. For live uniform values, blend modes, intermediate targets (`WaterShaderData` `distortionTarget`/`waterTarget`), and runtime GLSL, capture a frame with RenderDoc on Linux Terraria.");
        sb.AppendLine();
    }

    private static void AppendPrefixedLines(StringBuilder sb, string text, string prefix)
    {
        foreach (string line in text.TrimEnd('\r', '\n').Split('\n'))
            sb.AppendLine(prefix + line.TrimEnd('\r'));
    }

    private static string MakeSafeFileName(string name)
    {
        var sb = new StringBuilder(name.Length);
        foreach (char c in name)
            sb.Append(char.IsLetterOrDigit(c) || c is '_' or '-' or '.' ? c : '_');
        string s = sb.ToString().Trim('.');
        return string.IsNullOrEmpty(s) ? "Pass" : s;
    }

    private static string SanitizeHlslIdentifier(string name)
    {
        string safe = MakeSafeFileName(name).Replace('-', '_').Replace('.', '_');
        if (safe.Length > 0 && char.IsDigit(safe[0]))
            safe = "_" + safe;
        return safe;
    }

    private static string EscapePipe(string text) => text.Replace("|", "\\|");

    private static readonly Dictionary<string, Dictionary<string, IReadOnlyList<string>>> KnownPassUsages =
        BuildKnownPassUsages();

    private static Dictionary<string, Dictionary<string, IReadOnlyList<string>>> BuildKnownPassUsages()
    {
        // Extracted from vanilla Initializers (DyeInitializer.cs and ScreenEffectInitializer.cs).
        // Used only as hints; exact pass order and bindings come from the FX9 container.
        return new Dictionary<string, Dictionary<string, IReadOnlyList<string>>>(StringComparer.OrdinalIgnoreCase)
        {
            ["ScreenShader"] = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
            {
                ["FilterBlizzardForeground"] = new[] { "Filters.Scene[\"Blizzard\"]" },
                ["FilterBloodMoon"] = new[] { "Filters.Scene[\"BloodMoon\"]" },
                ["FilterCRT"] = new[] { "Filters.Scene[\"CRT\"]" },
                ["FilterCrystalDestructionColor"] = new[] { "Filters.Scene[\"CrystalDestructionColor\"]" },
                ["FilterCrystalDestructionVortex"] = new[] { "Filters.Scene[\"CrystalDestructionVortex\"]" },
                ["FilterCrystalWin"] = new[] { "Filters.Scene[\"CrystalWin\"]" },
                ["FilterGraveyard"] = new[] { "Filters.Scene[\"Graveyard\"]" },
                ["FilterHeatDistortion"] = new[] { "Filters.Scene[\"HeatDistortion\"]" },
                ["FilterInvert"] = new[] { "Filters.Scene[\"testInvert\"]" },
                ["FilterMiniTower"] = new[] { "Filters.Scene[\"MonolithNebula\"]", "Filters.Scene[\"MonolithSolar\"]", "Filters.Scene[\"MonolithStardust\"]", "Filters.Scene[\"MonolithVortex\"]" },
                ["FilterMoonLord"] = new[] { "Filters.Scene[\"MoonLord\"]", "Filters.Scene[\"MonolithMoonLord\"]" },
                ["FilterMoonLordShake"] = new[] { "Filters.Scene[\"MoonLordShake\"]" },
                ["FilterNoir"] = new[] { "Filters.Scene[\"Noir\"]" },
                ["FilterSandstormForeground"] = new[] { "Filters.Scene[\"Sandstorm\"]" },
                ["FilterSepia"] = new[] { "Filters.Scene[\"Sepia\"]" },
                ["FilterTest"] = new[] { "Filters.Scene[\"Test\"]" },
                ["FilterTest2"] = new[] { "Filters.Scene[\"Test2\"]" },
                ["FilterTest3"] = new[] { "Filters.Scene[\"Test3\"]" },
                ["FilterTower"] = new[] { "Filters.Scene[\"Nebula\"]", "Filters.Scene[\"Solar\"]", "Filters.Scene[\"Stardust\"]", "Filters.Scene[\"Vortex\"]" },
                ["FilterWaterDistortion"] = new[] { "Filters.Scene[\"WaterDistortion\"]" },
                ["WaterDebugDraw"] = new[] { "GameShaders.Misc[\"WaterDebugDraw\"]" },
            },
            ["PixelShader"] = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
            {
                ["ArmorColoredAndSilverTrim"] = new[] { "GameShaders.Armor (dye item 1051)", "GameShaders.Armor (dye item 1052)", "GameShaders.Armor (dye item 1053)", "GameShaders.Armor (dye item 1054)", "GameShaders.Armor (dye item 1055)", "GameShaders.Armor (dye item 1056)", "GameShaders.Armor (dye item 1057)", "GameShaders.Armor (dye item 1058)", "GameShaders.Armor (dye item 1059)", "GameShaders.Armor (dye item 1060)", "GameShaders.Armor (dye item 1061)", "GameShaders.Armor (dye item 1062)", "GameShaders.Armor (dye item 2877)" },
                ["Default"] = new[] { "SpriteBatch default pass (pass index 0)" },
                ["ArmorAcid"] = new[] { "GameShaders.Armor (dye item 3040)", "GameShaders.Armor (dye item 3560)", "GameShaders.Armor (dye item 3028)" },
                ["ArmorBrightnessColored"] = new[] { "GameShaders.Armor (dye item 1050)", "GameShaders.Armor (dye item 1037)", "GameShaders.Armor (dye item 3558)", "GameShaders.Armor (dye item 2871)" },
                ["ArmorBrightnessGradient"] = new[] { "GameShaders.Armor (dye item 1063)", "GameShaders.Armor (dye item 1065)", "GameShaders.Armor (dye item 1064)" },
                ["ArmorBrightnessRainbow"] = new[] { "GameShaders.Armor (dye item 1067)" },
                ["ArmorColored"] = new[] { "GameShaders.Armor (dye item 1969)", "GameShaders.Armor (dye item 1007)", "GameShaders.Armor (dye item 1038)", "GameShaders.Armor (dye item 1008)", "GameShaders.Armor (dye item 1039)", "GameShaders.Armor (dye item 1009)", "GameShaders.Armor (dye item 1040)", "GameShaders.Armor (dye item 1010)", "GameShaders.Armor (dye item 1041)", "GameShaders.Armor (dye item 1011)", "GameShaders.Armor (dye item 1042)", "GameShaders.Armor (dye item 1012)", "GameShaders.Armor (dye item 1043)", "GameShaders.Armor (dye item 1013)", "GameShaders.Armor (dye item 1044)", "GameShaders.Armor (dye item 1014)", "GameShaders.Armor (dye item 1045)", "GameShaders.Armor (dye item 1015)", "GameShaders.Armor (dye item 1046)" },
                ["ArmorColoredAndBlack"] = new[] { "GameShaders.Armor (dye item 3559)", "GameShaders.Armor (dye item 1019)", "GameShaders.Armor (dye item 1020)", "GameShaders.Armor (dye item 1021)", "GameShaders.Armor (dye item 1022)", "GameShaders.Armor (dye item 1023)", "GameShaders.Armor (dye item 1024)", "GameShaders.Armor (dye item 1025)", "GameShaders.Armor (dye item 1026)", "GameShaders.Armor (dye item 1027)", "GameShaders.Armor (dye item 1028)", "GameShaders.Armor (dye item 1029)", "GameShaders.Armor (dye item 1030)", "GameShaders.Armor (dye item 2875)" },
                ["ArmorColoredAndBlackGradient"] = new[] { "GameShaders.Armor (dye item 1032)", "GameShaders.Armor (dye item 1036)", "GameShaders.Armor (dye item 1034)" },
                ["ArmorColoredAndSilverTrimGradient"] = new[] { "GameShaders.Armor (dye item 3550)", "GameShaders.Armor (dye item 3552)", "GameShaders.Armor (dye item 3551)" },
                ["ArmorColoredGradient"] = new[] { "GameShaders.Armor (dye item 1031)", "GameShaders.Armor (dye item 1035)", "GameShaders.Armor (dye item 1033)", "GameShaders.Armor (dye item 1068)", "GameShaders.Armor (dye item 1069)", "GameShaders.Armor (dye item 1070)" },
                ["ArmorColoredRainbow"] = new[] { "GameShaders.Armor (dye item 1066)" },
                ["ArmorFlow"] = new[] { "GameShaders.Armor (dye item 3025)" },
                ["ArmorFog"] = new[] { "GameShaders.Armor (dye item 4662)" },
                ["ArmorGel"] = new[] { "GameShaders.Armor (dye item 3561)", "GameShaders.Armor (dye item 3562)", "GameShaders.Armor (dye item 3024)", "GameShaders.Armor (dye item 4663)" },
                ["ArmorHades"] = new[] { "GameShaders.Armor (dye item 3038)", "GameShaders.Armor (dye item 3600)", "GameShaders.Armor (dye item 3597)", "GameShaders.Armor (dye item 3598)" },
                ["ArmorHallowBoss"] = new[] { "GameShaders.Armor (dye item 4778)" },
                ["ArmorHighContrastGlow"] = new[] { "GameShaders.Armor (dye item 2883)" },
                ["ArmorInvert"] = new[] { "GameShaders.Armor (dye item 2872)" },
                ["ArmorLivingFlame"] = new[] { "GameShaders.Armor (dye item 2869)" },
                ["ArmorLivingOcean"] = new[] { "GameShaders.Armor (dye item 2873)" },
                ["ArmorLivingRainbow"] = new[] { "GameShaders.Armor (dye item 2870)" },
                ["ArmorLoki"] = new[] { "GameShaders.Armor (dye item 3599)" },
                ["ArmorMartian"] = new[] { "GameShaders.Armor (dye item 2864)" },
                ["ArmorMidnightRainbow"] = new[] { "GameShaders.Armor (dye item 3556)" },
                ["ArmorMirage"] = new[] { "GameShaders.Armor (dye item 3534)" },
                ["ArmorMushroom"] = new[] { "GameShaders.Armor (dye item 3041)" },
                ["ArmorNebula"] = new[] { "GameShaders.Armor (dye item 3527)" },
                ["ArmorPhase"] = new[] { "GameShaders.Armor (dye item 3042)" },
                ["ArmorPolarized"] = new[] { "GameShaders.Armor (dye item 3557)" },
                ["ArmorReflective"] = new[] { "GameShaders.Armor (dye item 3190)" },
                ["ArmorReflectiveColor"] = new[] { "GameShaders.Armor (dye item 3026)", "GameShaders.Armor (dye item 3027)", "GameShaders.Armor (dye item 3553)", "GameShaders.Armor (dye item 3554)", "GameShaders.Armor (dye item 3555)" },
                ["ArmorShiftingPearlsands"] = new[] { "GameShaders.Armor (dye item 3535)" },
                ["ArmorShiftingSands"] = new[] { "GameShaders.Armor (dye item 3533)" },
                ["ArmorSolar"] = new[] { "GameShaders.Armor (dye item 3526)" },
                ["ArmorStardust"] = new[] { "GameShaders.Armor (dye item 3529)" },
                ["ArmorTwilight"] = new[] { "GameShaders.Armor (dye item 3039)", "GameShaders.Hair (dye item 3259)" },
                ["ArmorVoid"] = new[] { "GameShaders.Armor (dye item 3530)" },
                ["ArmorVortex"] = new[] { "GameShaders.Armor (dye item 3528)" },
                ["ArmorWisp"] = new[] { "GameShaders.Armor (dye item 2878)", "GameShaders.Armor (dye item 2879)", "GameShaders.Armor (dye item 2885)", "GameShaders.Armor (dye item 2884)" },
                ["Aurora"] = new[] { "GameShaders.Misc[\"Aurora\"]" },
                ["ColorOnly"] = new[] { "GameShaders.Armor (dye item 3978)" },
                ["FinalFractalVertex"] = new[] { "GameShaders.Misc[\"FinalFractal\"]", "GameShaders.Misc[\"EmpressBlade\"]" },
                ["ForceField"] = new[] { "GameShaders.Misc[\"ForceField\"]" },
                ["HallowBoss"] = new[] { "GameShaders.Misc[\"HallowBoss\"]" },
                ["HorizonClouds"] = new[] { "GameShaders.Misc[\"HorizonClouds\"]" },
                ["LensFlare"] = new[] { "GameShaders.Misc[\"LensFlare\"]" },
                ["LitNature"] = new[] { "GameShaders.Misc[\"LitNature\"]" },
                ["MagicMissile"] = new[] { "GameShaders.Misc[\"MagicMissile\"]", "GameShaders.Misc[\"FlameLash\"]", "GameShaders.Misc[\"RainbowRod\"]", "GameShaders.Misc[\"LightDisc\"]" },
                ["MaskedFade"] = new[] { "GameShaders.Misc[\"MaskedFade\"]", "GameShaders.Misc[\"StardewValleyFade\"]" },
                ["MouseItem"] = new[] { "GameShaders.Misc[\"MouseItem\"]" },
                ["QueenSlime"] = new[] { "GameShaders.Misc[\"QueenSlime\"]" },
                ["RainbowTownSlime"] = new[] { "GameShaders.Misc[\"RainbowTownSlime\"]" },
                ["StormLightning"] = new[] { "GameShaders.Misc[\"StormLightning\"]" },
                ["WaterDistortionObject"] = new[] { "GameShaders.Misc[\"WaterDistortionObject\"]" },
                ["WaterProcessor"] = new[] { "GameShaders.Misc[\"WaterProcessor\"]" },
            },
        };
    }}
