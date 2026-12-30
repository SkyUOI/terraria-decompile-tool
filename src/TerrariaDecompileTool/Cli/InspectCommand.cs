using System.ComponentModel;
using Spectre.Console;
using Spectre.Console.Cli;
using TerrariaDecompileTool.Core;

namespace TerrariaDecompileTool.Cli;

internal sealed class InspectCommandSettings : CommandSettings
{
    [CommandArgument(0, "[PATH]")]
    [Description("Path to a Terraria installation directory or executable (.exe). Auto-detected if omitted.")]
    public string? Path { get; init; }
}

internal sealed class InspectCommand : Command<InspectCommandSettings>
{
    public override int Execute(CommandContext context, InspectCommandSettings settings)
    {
        try
        {
            ResolvedExecutables resolved = SteamLocator.ResolveInputExecutables(
                settings.Path,
                serverExeOverride: null,
                clientOnly: false,
                serverOnly: false);

            var table = new Table().Border(TableBorder.Rounded);
            table.AddColumn("Property");
            table.AddColumn("Value");

            void AddInspection(string label, string exePath)
            {
                AssemblyInspection info = TerrariaDecompiler.InspectAssembly(exePath);
                table.AddRow($"{label} Path", Markup.Escape(info.FilePath));
                table.AddRow($"{label} Assembly", Markup.Escape($"{info.AssemblyName} (title: {info.AssemblyTitle})"));
                table.AddRow($"{label} Version", Markup.Escape(info.Version?.ToString() ?? "Unknown"));
                table.AddRow($"{label} Target Framework", Markup.Escape(info.TargetFramework ?? "Unknown"));
                table.AddRow($"{label} Flavor", Markup.Escape(info.Flavor));
                table.AddRow($"{label} Localization JSONs", info.LocalizationJsonCount.ToString());
                table.AddRow(
                    $"{label} Embedded DLLs",
                    info.EmbeddedLibraries.Count > 0 ? Markup.Escape(string.Join(", ", info.EmbeddedLibraries)) : "None");
            }

            if (resolved.ClientExePath != null)
                AddInspection("Client", resolved.ClientExePath);

            if (resolved.ServerExePath != null)
                AddInspection("Server", resolved.ServerExePath);

            AnsiConsole.Write(table);
            return 0;
        }
        catch (Exception ex)
        {
            AnsiConsole.MarkupLine($"[red]Error:[/] {Markup.Escape(ex.Message)}");
            return 1;
        }
    }
}
