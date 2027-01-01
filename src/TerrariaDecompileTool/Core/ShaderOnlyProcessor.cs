// Standalone shader extraction/decompilation pipeline used by the `shaders`
// CLI subcommand. Extracts EffectReader XNBs, raw .effect payloads, or bare .cso
// files and writes HLSL + assembly + per-pass index files without running the
// full C# decompiler.

namespace TerrariaDecompileTool.Core;

public static class ShaderOnlyProcessor
{
    public sealed record ShaderFileReport(string InputPath, string BaseName, int PassCount, bool Success, string? Error);

    public static IReadOnlyList<ShaderFileReport> Process(string input, string outputDirectory, bool gdIgnore = false)
    {
        string fullInput = PathUtils.GetCrossPlatformFullPath(input) ?? input;
        string outDir = PathUtils.GetCrossPlatformFullPath(outputDirectory) ?? outputDirectory;
        Directory.CreateDirectory(outDir);

        if (gdIgnore)
            File.WriteAllText(Path.Combine(outDir, ".gdignore"), string.Empty);

        var reports = new List<ShaderFileReport>();

        string targetContentDir = Path.Combine(outDir, "Terraria", "Content");
        Directory.CreateDirectory(targetContentDir);

        if (File.Exists(fullInput))
        {
            ProcessSingleFile(fullInput, targetContentDir, reports, alsoWriteExtractedBinary: Path.GetExtension(fullInput).Equals(".xnb", StringComparison.OrdinalIgnoreCase));
            return reports;
        }

        if (!Directory.Exists(fullInput))
            throw new DirectoryNotFoundException($"Input path not found: {fullInput}");

        // Look for Content directory (Terraria install dir or directly a Content dir).
        string contentDir = Path.Combine(fullInput, "Content");
        if (!Directory.Exists(contentDir))
            contentDir = fullInput;


        var candidates = Directory.EnumerateFiles(contentDir, "*.xnb", SearchOption.AllDirectories)
            .Where(p => Path.GetFileNameWithoutExtension(p).Contains("Shader", StringComparison.OrdinalIgnoreCase)
                     || Path.GetFileNameWithoutExtension(p).Contains("Effect", StringComparison.OrdinalIgnoreCase))
            .Concat(Directory.EnumerateFiles(contentDir, "*.effect", SearchOption.AllDirectories))
            .Concat(Directory.EnumerateFiles(contentDir, "*.cso", SearchOption.AllDirectories))
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .ToList();

        foreach (string file in candidates)
        {
            string rel = Path.GetRelativePath(contentDir, file);
            string subDir = Path.GetDirectoryName(rel) is { Length: > 0 } d
                ? Path.Combine(targetContentDir, d)
                : targetContentDir;
            ProcessSingleFile(file, subDir, reports, alsoWriteExtractedBinary: true, relativeNameForComments: rel);
        }

        return reports;
    }

    private static void ProcessSingleFile(
        string filePath,
        string outputDir,
        List<ShaderFileReport> reports,
        bool alsoWriteExtractedBinary = false,
        string relativeNameForComments = "")
    {
        string ext = Path.GetExtension(filePath).ToLowerInvariant();
        string baseName = Path.GetFileNameWithoutExtension(filePath);
        string rel = string.IsNullOrEmpty(relativeNameForComments) ? Path.GetFileName(filePath) : relativeNameForComments;
        Directory.CreateDirectory(outputDir);

        byte[]? effectData;
        string savedExt = ext switch { ".xnb" => ".effect", ".cso" => ".cso", _ => ".effect" };
        string? extractError = null;

        switch (ext)
        {
            case ".xnb":
                effectData = XnbShaderExtractor.TryExtractEffect(filePath, out extractError);
                break;
            case ".effect":
            case ".cso":
                effectData = File.ReadAllBytes(filePath);
                break;
            default:
                reports.Add(new ShaderFileReport(filePath, baseName, 0, false, $"Unsupported extension '{ext}' (expected .xnb, .effect or .cso)."));
                return;
        }

        if (effectData == null)
        {
            reports.Add(new ShaderFileReport(filePath, baseName, 0, false, extractError ?? "Could not read effect payload."));
            return;
        }

        if (alsoWriteExtractedBinary || ext != ".xnb")
        {
            string binaryOut = Path.Combine(outputDir, baseName + savedExt);
            // Avoid overwriting input if user points -o at the input folder with identical path? It's the same content anyway.
            if (!string.Equals(Path.GetFullPath(binaryOut), Path.GetFullPath(filePath), StringComparison.Ordinal))
                File.WriteAllBytes(binaryOut, effectData);
        }

        var warnings = new List<string>();
        try
        {
            int count = ShaderPassExporter.Export(effectData, baseName, rel, outputDir, warnings);
            string? err = warnings.Count > 0 ? string.Join(" | ", warnings) : null;
            reports.Add(new ShaderFileReport(filePath, baseName, count, true, err));
        }
        catch (Exception ex)
        {
            reports.Add(new ShaderFileReport(filePath, baseName, 0, false, ex.Message));
        }
    }
}
