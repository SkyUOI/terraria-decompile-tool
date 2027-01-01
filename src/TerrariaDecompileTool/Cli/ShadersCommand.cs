using System.ComponentModel;
using Spectre.Console;
using Spectre.Console.Cli;
using TerrariaDecompileTool.Core;

namespace TerrariaDecompileTool.Cli;

internal sealed class ShadersCommandSettings : CommandSettings
{
    [CommandOption("-i|--input <PATH>")]
    [Description("Terraria install directory, Content directory, or a specific .xnb / .effect / .cso file. Auto-detects local install if omitted.")]
    public string? Input { get; init; }

    [CommandOption("-o|--output <DIR>")]
    [Description("Output directory for shader sources. Writes <DIR>/Terraria/Content/<Name>.fx, .disasm and <Name>/<Pass>.hlsl. Defaults to ./decompiled.")]
    [DefaultValue("./decompiled")]
    public string Output { get; init; } = "./decompiled";

    [CommandOption("--gdignore")]
    [Description("Write an empty .gdignore into the output directory so Godot ignores it.")]
    public bool GdIgnore { get; init; }
}

internal sealed class ShadersCommand : Command<ShadersCommandSettings>
{
    public override int Execute(CommandContext context, ShadersCommandSettings settings)
    {
        try
        {
            string input = settings.Input ?? string.Empty;
            if (string.IsNullOrWhiteSpace(input))
            {
                ResolvedExecutables resolved = SteamLocator.ResolveInputExecutables(null, null, false, false);
                string? exeDir = resolved.ClientExePath != null ? System.IO.Path.GetDirectoryName(resolved.ClientExePath) : null;
                if (exeDir == null)
                {
                    AnsiConsole.MarkupLine("[red]Error:[/] Could not auto-detect a local Terraria installation; pass -i <PATH>.");
                    return 1;
                }
                input = exeDir;
            }

            AnsiConsole.MarkupLine($"Extracting and decompiling shaders from [cyan]{Markup.Escape(input)}[/]...");
            var reports = ShaderOnlyProcessor.Process(input, settings.Output, settings.GdIgnore);

            var table = new Table().Border(TableBorder.Rounded);
            table.AddColumn("Shader");
            table.AddColumn("Passes");
            table.AddColumn("Status");

            bool anyFailed = false;
            foreach (var r in reports)
            {
                if (!r.Success)
                    anyFailed = true;
                table.AddRow(
                    Markup.Escape(r.BaseName),
                    r.PassCount.ToString(),
                    r.Success
                        ? r.Error != null ? $"[yellow]OK (warnings)[/]" : "[green]OK[/]"
                        : $"[red]Failed: {Markup.Escape(r.Error ?? "unknown")}[/]");
                if (r.Error != null && r.Success)
                    AnsiConsole.MarkupLine($"  [yellow]Warning ({Markup.Escape(r.BaseName)}):[/] {Markup.Escape(r.Error)}");
            }

            AnsiConsole.Write(table);
            if (reports.Count == 0)
            {
                AnsiConsole.MarkupLine("[yellow]No shader files (.xnb / .effect / .cso) found.[/]");
                return 1;
            }

            AnsiConsole.MarkupLine($"Output written to: [cyan]{Markup.Escape(System.IO.Path.GetFullPath(settings.Output))}[/]");
            return anyFailed ? 1 : 0;
        }
        catch (Exception ex)
        {
            AnsiConsole.MarkupLine($"[red]Error:[/] {Markup.Escape(ex.Message)}");
            return 1;
        }
    }
}
