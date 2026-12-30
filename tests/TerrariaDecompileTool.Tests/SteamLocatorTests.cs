using TerrariaDecompileTool.Core;
using Xunit;

namespace TerrariaDecompileTool.Tests;

public sealed class SteamLocatorTests : IDisposable
{
    private readonly string tempDir;

    public SteamLocatorTests()
    {
        tempDir = Path.Combine(Path.GetTempPath(), "tdt-steam-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(tempDir))
            Directory.Delete(tempDir, recursive: true);
    }

    [Fact]
    public void FindsTerrariaInSecondarySteamLibrary()
    {
        string primarySteamApps = Path.Combine(tempDir, "steam", "steamapps");
        string secondaryLib = Path.Combine(tempDir, "library2");
        string secondarySteamApps = Path.Combine(secondaryLib, "steamapps");
        string terrariaDir = Path.Combine(secondarySteamApps, "common", "Terraria");

        Directory.CreateDirectory(primarySteamApps);
        Directory.CreateDirectory(terrariaDir);
        File.WriteAllBytes(Path.Combine(terrariaDir, "Terraria.exe"), []);

        string escapedSecondary = secondaryLib.Replace(@"\", @"\\");
        File.WriteAllText(
            Path.Combine(primarySteamApps, "libraryfolders.vdf"),
            $$"""
            "libraryfolders"
            {
                "0"
                {
                    "path"		"{{escapedSecondary}}"
                }
            }
            """);

        File.WriteAllText(
            Path.Combine(secondarySteamApps, "appmanifest_105600.acf"),
            """
            "AppState"
            {
                "appid"		"105600"
                "installdir"		"Terraria"
            }
            """);

        bool found = SteamLocator.TryFindTerrariaDirectoryFromSteamRoot(Path.Combine(tempDir, "steam"), out string? actual);
        Assert.True(found);
        Assert.NotNull(actual);
        Assert.Equal(Path.GetFullPath(terrariaDir), Path.GetFullPath(actual!));
    }

    [Fact]
    public void ResolvesSingleExeFileDirectly()
    {
        string exePath = Path.Combine(tempDir, "Terraria_v1.4.5.8_win.exe");
        File.WriteAllBytes(exePath, []);

        ResolvedExecutables resolved = SteamLocator.ResolveInputExecutables(
            exePath,
            serverExeOverride: null,
            clientOnly: false,
            serverOnly: false);

        Assert.Equal(Path.GetFullPath(exePath), resolved.ClientExePath);
        Assert.Null(resolved.ServerExePath);
    }

    [Fact]
    public void ResolvesDirectoryWithClientAndServer()
    {
        string gameDir = Path.Combine(tempDir, "Terraria");
        Directory.CreateDirectory(gameDir);
        string clientExe = Path.Combine(gameDir, "Terraria.exe");
        string serverExe = Path.Combine(gameDir, "TerrariaServer.exe");
        File.WriteAllBytes(clientExe, []);
        File.WriteAllBytes(serverExe, []);

        ResolvedExecutables resolved = SteamLocator.ResolveInputExecutables(
            gameDir,
            serverExeOverride: null,
            clientOnly: false,
            serverOnly: false);

        Assert.Equal(Path.GetFullPath(clientExe), resolved.ClientExePath);
        Assert.Equal(Path.GetFullPath(serverExe), resolved.ServerExePath);
    }
}
