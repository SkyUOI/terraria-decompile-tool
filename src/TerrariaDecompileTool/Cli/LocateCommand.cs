using Spectre.Console;
using Spectre.Console.Cli;
using TerrariaDecompileTool.Core;

namespace TerrariaDecompileTool.Cli;

internal sealed class LocateCommand : Command
{
    public override int Execute(CommandContext context)
    {
        if (SteamLocator.TryFindTerrariaDirectory(out string? path))
        {
            Console.WriteLine(path);
            return 0;
        }

        AnsiConsole.MarkupLine("[red]Error:[/] Could not automatically locate a Terraria installation.");
        AnsiConsole.MarkupLine("Pass [cyan]--input <path-to-Terraria-dir-or-exe>[/] explicitly.");
        return 1;
    }
}
