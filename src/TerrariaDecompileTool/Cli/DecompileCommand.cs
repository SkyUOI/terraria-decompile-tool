using System.ComponentModel;
using Spectre.Console;
using Spectre.Console.Cli;
using TerrariaDecompileTool.Core;

namespace TerrariaDecompileTool.Cli;

internal sealed class DecompileCommandSettings : CommandSettings
{
    [CommandOption("-i|--input <PATH>")]
    [Description("Path to a Terraria installation directory or a Terraria executable (.exe). Auto-detected if omitted.")]
    public string? Input { get; init; }

    [CommandOption("-o|--output <DIR>")]
    [Description("Output directory for decompiled sources and extracted resources. Defaults to ./decompiled.")]
    [DefaultValue("./decompiled")]
    public string Output { get; init; } = "./decompiled";

    [CommandOption("--server-exe <PATH>")]
    [Description("Explicit path to TerrariaServer.exe.")]
    public string? ServerExe { get; init; }

    [CommandOption("--client-only")]
    [Description("Decompile only the client executable (do not include or download TerrariaServer.exe).")]
    public bool ClientOnly { get; init; }

    [CommandOption("--server-only")]
    [Description("Decompile only the server executable.")]
    public bool ServerOnly { get; init; }

    [CommandOption("--no-format")]
    [Description("Skip post-decompile Roslyn formatting (file-scoped namespaces, tab indentation, braceless single-line ifs).")]
    public bool NoFormat { get; init; }

    [CommandOption("--no-project-files")]
    [Description("Do not emit Configuration.targets or .csproj files.")]
    public bool NoProjectFiles { get; init; }

    [CommandOption("--no-relogic")]
    [Description("Do not decompile embedded ReLogic.dll.")]
    public bool NoReLogic { get; init; }

    [CommandOption("--no-resources")]
    [Description("Do not extract embedded resources (including localization JSON files).")]
    public bool NoResources { get; init; }

    [CommandOption("--no-shaders")]
    [Description("Do not extract and disassemble the D3D9 shaders from the Content directory.")]
    public bool NoShaders { get; init; }

    [CommandOption("--gdignore")]
    [Description("Write an empty .gdignore file into the output directory so Godot ignores it.")]
    public bool GdIgnore { get; init; }

    [CommandOption("--ref-dir <DIR>")]
    [Description("Additional directory to search for referenced assemblies (repeatable).")]
    public string[] RefDirs { get; init; } = [];

    [CommandOption("--no-download")]
    [Description("Disable downloading missing .NET Framework 4.8.1 reference assemblies or TerrariaServer.exe.")]
    public bool NoDownload { get; init; }

    [CommandOption("-f|--force")]
    [Description("Allow cleaning and overwriting a non-empty output directory without a previous decompile marker.")]
    public bool Force { get; init; }

    [CommandOption("-j|--jobs <N>")]
    [Description("Maximum degree of parallelism. Defaults to processor count.")]
    public int? Jobs { get; init; }

    [CommandOption("--plain")]
    [Description("Use plain text progress output instead of interactive ANSI progress bars.")]
    public bool Plain { get; init; }
}

internal sealed class DecompileCommand : AsyncCommand<DecompileCommandSettings>
{
    public override async Task<int> ExecuteAsync(CommandContext context, DecompileCommandSettings settings)
    {
        try
        {
            ResolvedExecutables resolved = SteamLocator.ResolveInputExecutables(
                settings.Input,
                settings.ServerExe,
                settings.ClientOnly,
                settings.ServerOnly);

            var options = new DecompileOptions
            {
                ClientExePath = resolved.ClientExePath,
                ServerExePath = resolved.ServerExePath,
                OutputDirectory = settings.Output,
                ClientOnly = settings.ClientOnly,
                ServerOnly = settings.ServerOnly,
                FormatOutput = !settings.NoFormat,
                GenerateProjectFiles = !settings.NoProjectFiles,
                DecompileEmbeddedLibraries = !settings.NoReLogic,
                ExtractResources = !settings.NoResources,
                DisassembleShaders = !settings.NoShaders,
                WriteGdIgnore = settings.GdIgnore,
                NoDownload = settings.NoDownload,
                ForceClean = settings.Force,
                ExtraReferenceDirectories = settings.RefDirs,
                MaxDegreeOfParallelism = settings.Jobs,
            };

            var decompiler = new TerrariaDecompiler();
            DecompileResult result;
            IReadOnlyList<string> liveWarnings = [];

            if (settings.Plain || !AnsiConsole.Profile.Capabilities.Interactive)
            {
                var reporter = new PlainConsoleProgressReporter();
                result = await decompiler.DecompileAsync(options, reporter);
            }
            else
            {
                result = await AnsiConsole.Progress()
                    .AutoClear(false)
                    .Columns(
                        new TaskDescriptionColumn(),
                        new ProgressBarColumn(),
                        new PercentageColumn(),
                        new ElapsedTimeColumn())
                    .StartAsync(async ctx =>
                    {
                        ProgressTask task = ctx.AddTask("Preparing...");
                        var reporter = new SpectreProgressReporter(task);
                        DecompileResult res = await decompiler.DecompileAsync(options, reporter);
                        liveWarnings = reporter.Warnings;
                        task.Description = "Done";
                        task.Value = task.MaxValue;
                        return res;
                    });
            }

            PrintSummary(result, liveWarnings);
            return 0;
        }
        catch (Exception ex)
        {
            AnsiConsole.MarkupLine($"[red]Error:[/] {Markup.Escape(ex.Message)}");
            return 1;
        }
    }

    private static void PrintSummary(DecompileResult result, IReadOnlyList<string> liveWarnings)
    {
        var table = new Table().Border(TableBorder.Rounded);
        table.AddColumn("Property");
        table.AddColumn("Value");

        table.AddRow("Project", Markup.Escape(result.ProjectTitle));
        table.AddRow("Version", Markup.Escape(result.Version?.ToString() ?? "Unknown"));
        table.AddRow("Build Flavor", Markup.Escape(result.Flavor));
        table.AddRow("C# Source Files", result.SourceFileCount.ToString());
        table.AddRow("Embedded Resources", result.ResourceFileCount.ToString());
        table.AddRow("Shader Files", result.ShaderFileCount.ToString());
        table.AddRow("Embedded Libraries", result.DecompiledLibraries.Count > 0 ? Markup.Escape(string.Join(", ", result.DecompiledLibraries)) : "None");
        table.AddRow("Elapsed", $"{result.Elapsed.TotalSeconds:F2}s");
        table.AddRow("Output Directory", Markup.Escape(result.OutputDirectory));

        AnsiConsole.Write(table);

        var allWarnings = liveWarnings.Concat(result.Warnings).Distinct(StringComparer.Ordinal).ToList();
        if (allWarnings.Count > 0)
        {
            AnsiConsole.MarkupLine("[yellow]Warnings:[/]");
            foreach (string warning in allWarnings)
                AnsiConsole.MarkupLine($"  - {Markup.Escape(warning)}");
        }

        if (result.UnresolvedAssemblies.Count > 0)
        {
            AnsiConsole.MarkupLine($"[yellow]Unresolved optional assemblies ({result.UnresolvedAssemblies.Count}):[/]");
            foreach (string asm in result.UnresolvedAssemblies)
                AnsiConsole.MarkupLine($"  - {Markup.Escape(asm)}");
        }
    }
}
