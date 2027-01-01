using System.Globalization;
using Spectre.Console.Cli;
using TerrariaDecompileTool.Cli;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;

var app = new CommandApp<DecompileCommand>();
app.Configure(config =>
{
    config.SetApplicationName("terraria-decompile");

    config.AddCommand<DecompileCommand>("decompile")
        .WithDescription("Decompile Terraria executables into C# source files and extracted embedded resources.");

    config.AddCommand<LocateCommand>("locate")
        .WithDescription("Auto-detect and print the local Steam/GOG Terraria installation directory.");

    config.AddCommand<InspectCommand>("inspect")
        .WithDescription("Inspect a Terraria directory or executable without decompiling it.");

    config.AddCommand<ShadersCommand>("shaders")
        .WithDescription("Extract and decompile only the D3D9 shaders (.xnb/.effect/.cso) into HLSL, assembly and per-pass files.");
});

return await app.RunAsync(args);
