namespace TerrariaDecompileTool.Core;

public sealed record AssemblyInspection(
    string FilePath,
    string AssemblyName,
    string AssemblyTitle,
    Version? Version,
    string? TargetFramework,
    string Flavor,
    IReadOnlyList<string> EmbeddedLibraries,
    int LocalizationJsonCount);

public sealed record DecompileResult(
    string OutputDirectory,
    string ProjectTitle,
    Version? Version,
    string Flavor,
    int SourceFileCount,
    int ResourceFileCount,
    int ShaderFileCount,
    IReadOnlyList<string> DecompiledLibraries,
    IReadOnlyCollection<string> UnresolvedAssemblies,
    IReadOnlyList<string> Warnings,
    TimeSpan Elapsed);
