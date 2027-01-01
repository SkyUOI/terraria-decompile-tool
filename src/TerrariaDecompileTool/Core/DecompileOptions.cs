namespace TerrariaDecompileTool.Core;

public sealed record DecompileOptions
{
    public string? ClientExePath { get; init; }
    public string? ServerExePath { get; init; }
    public required string OutputDirectory { get; init; }
    public bool ClientOnly { get; init; }
    public bool ServerOnly { get; init; }
    public bool FormatOutput { get; init; } = true;
    public bool GenerateProjectFiles { get; init; } = true;
    public bool DecompileEmbeddedLibraries { get; init; } = true;
    public bool ExtractResources { get; init; } = true;
    public bool DisassembleShaders { get; init; } = true;
    public bool WriteGdIgnore { get; init; }
    public bool NoDownload { get; init; }
    public bool ForceClean { get; init; }
    public IReadOnlyList<string> ExtraReferenceDirectories { get; init; } = [];
    public int? MaxDegreeOfParallelism { get; init; }
}
