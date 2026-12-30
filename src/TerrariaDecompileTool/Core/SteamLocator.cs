// Adapted from tModLoader setup/Core/Utilities/SteamUtils.cs (MIT License, Copyright 2019 tModLoader Team).

using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace TerrariaDecompileTool.Core;

public sealed record ResolvedExecutables(
    string? ClientExePath,
    string? ServerExePath,
    string BaseDirectory);

public static partial class SteamLocator
{
    public const int TerrariaAppId = 105600;
    public const string TerrariaManifestFile = "appmanifest_105600.acf";

    [GeneratedRegex(@"""(\d+|path)""[^\S\r\n]+""(.+)""")]
    private static partial Regex SteamLibraryFoldersRegex();

    [GeneratedRegex(@"""installdir""[^\S\r\n]+""([^\r\n]+)""")]
    private static partial Regex SteamManifestInstallDirRegex();

    public static bool TryFindTerrariaDirectory([NotNullWhen(true)] out string? path)
    {
        foreach (string candidate in GetCandidateSteamDirectories())
        {
            if (Directory.Exists(candidate) && TryFindTerrariaDirectoryFromSteamRoot(candidate, out path))
                return true;
        }

        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            const string gogPath = @"C:\GOG Games\Terraria";
            if (Directory.Exists(gogPath) && File.Exists(Path.Combine(gogPath, "Terraria.exe")))
            {
                path = gogPath;
                return true;
            }
        }

        path = null;
        return false;
    }

    public static bool TryFindTerrariaDirectoryFromSteamRoot(string steamDirectory, [NotNullWhen(true)] out string? path)
    {
        string steamApps = Path.Combine(steamDirectory, "steamapps");
        var libraries = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddLibrary(string dir)
        {
            string normalized;
            try
            {
                normalized = PathUtils.GetCrossPlatformFullPath(dir);
            }
            catch
            {
                normalized = dir;
            }

            if (Directory.Exists(normalized) && seen.Add(normalized))
                libraries.Add(normalized);
        }

        AddLibrary(steamApps);

        string libraryFoldersFile = Path.Combine(steamApps, "libraryfolders.vdf");
        if (File.Exists(libraryFoldersFile))
        {
            string contents = File.ReadAllText(libraryFoldersFile);
            foreach (Match match in SteamLibraryFoldersRegex().Matches(contents))
            {
                string rawLibrary = match.Groups[2].Value.Replace(@"\\", @"\");
                // Preserve Windows-style path translation on WSL before combining with steamapps.
                string combined = rawLibrary.Contains('\\') && !Path.IsPathRooted(rawLibrary)
                    ? rawLibrary.TrimEnd('\\') + @"\steamapps"
                    : Path.Combine(rawLibrary, "steamapps");
                AddLibrary(combined);
            }
        }

        foreach (string library in libraries)
        {
            string manifestPath = Path.Combine(library, TerrariaManifestFile);
            if (!File.Exists(manifestPath))
                continue;

            string contents = File.ReadAllText(manifestPath);
            Match match = SteamManifestInstallDirRegex().Match(contents);
            if (!match.Success)
                continue;

            string installDir = Path.Combine(library, "common", match.Groups[1].Value);
            if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
            {
                string resourcesPath = Path.Combine(installDir, "Terraria.app", "Contents", "Resources");
                if (Directory.Exists(resourcesPath))
                {
                    path = resourcesPath;
                    return true;
                }
            }

            if (Directory.Exists(installDir))
            {
                path = installDir;
                return true;
            }
        }

        path = null;
        return false;
    }

    public static ResolvedExecutables ResolveInputExecutables(
        string? inputPath,
        string? serverExeOverride,
        bool clientOnly,
        bool serverOnly)
    {
        if (clientOnly && serverOnly)
            throw new ArgumentException("Cannot specify both --client-only and --server-only.");

        string? normalizedInput = string.IsNullOrWhiteSpace(inputPath)
            ? null
            : PathUtils.GetCrossPlatformFullPath(inputPath);

        string? normalizedServerOverride = string.IsNullOrWhiteSpace(serverExeOverride)
            ? null
            : PathUtils.GetCrossPlatformFullPath(serverExeOverride);

        if (normalizedServerOverride != null && !File.Exists(normalizedServerOverride))
            throw new FileNotFoundException($"Server executable not found: {normalizedServerOverride}", normalizedServerOverride);

        if (normalizedInput != null && File.Exists(normalizedInput))
        {
            string fileDir = Path.GetDirectoryName(normalizedInput)!;
            if (serverOnly)
            {
                return new ResolvedExecutables(
                    ClientExePath: null,
                    ServerExePath: normalizedServerOverride ?? normalizedInput,
                    BaseDirectory: fileDir);
            }

            string? serverPath = normalizedServerOverride;
            if (!clientOnly && serverPath == null)
            {
                string fileName = Path.GetFileName(normalizedInput);
                if (fileName.Equals("Terraria.exe", StringComparison.OrdinalIgnoreCase))
                {
                    string sibling = Path.Combine(fileDir, "TerrariaServer.exe");
                    if (File.Exists(sibling))
                        serverPath = sibling;
                }
            }

            return new ResolvedExecutables(
                ClientExePath: normalizedInput,
                ServerExePath: clientOnly ? null : serverPath,
                BaseDirectory: fileDir);
        }

        string baseDir;
        if (normalizedInput != null)
        {
            if (!Directory.Exists(normalizedInput))
                throw new DirectoryNotFoundException($"Input path does not exist: {normalizedInput}");

            baseDir = normalizedInput;
        }
        else
        {
            if (!TryFindTerrariaDirectory(out string? detected))
            {
                throw new InvalidOperationException(
                    "Could not automatically locate a Terraria installation. Specify --input <path-to-Terraria-dir-or-exe>.");
            }

            baseDir = detected;
        }

        if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
        {
            string macResources = Path.Combine(baseDir, "Terraria.app", "Contents", "Resources");
            if (Directory.Exists(macResources))
                baseDir = macResources;
        }

        string? clientExe = null;
        if (!serverOnly)
        {
            string candidate = Path.Combine(baseDir, "Terraria.exe");
            if (!File.Exists(candidate))
                throw new FileNotFoundException($"Terraria.exe not found in directory: {baseDir}", candidate);

            clientExe = candidate;
        }

        string? serverExe = null;
        if (!clientOnly)
        {
            if (normalizedServerOverride != null)
            {
                serverExe = normalizedServerOverride;
            }
            else
            {
                string candidate = Path.Combine(baseDir, "TerrariaServer.exe");
                if (File.Exists(candidate))
                    serverExe = candidate;
                else if (serverOnly)
                    throw new FileNotFoundException($"TerrariaServer.exe not found in directory: {baseDir}", candidate);
            }
        }

        return new ResolvedExecutables(clientExe, serverExe, baseDir);
    }

    private static IEnumerable<string> GetCandidateSteamDirectories()
    {
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            string? regPath = GetSteamDirectoryFromRegistry();
            if (!string.IsNullOrWhiteSpace(regPath))
                yield return regPath;

            yield return @"C:\Program Files (x86)\Steam";
            yield return @"C:\Program Files\Steam";
            yield break;
        }

        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
        {
            yield return Path.Combine(home, "Library", "Application Support", "Steam");
            yield break;
        }

        yield return Path.Combine(home, ".steam", "steam");
        yield return Path.Combine(home, ".local", "share", "Steam");
        yield return Path.Combine(home, ".var", "app", "com.valvesoftware.Steam", ".local", "share", "Steam");

        if (PathUtils.IsWsl())
        {
            yield return "/mnt/c/Program Files (x86)/Steam";
            yield return "/mnt/c/Program Files/Steam";
        }
    }

    [SupportedOSPlatform("windows")]
    private static string? GetSteamDirectoryFromRegistry()
    {
        try
        {
            string keyPath = Environment.Is64BitOperatingSystem
                ? @"SOFTWARE\Wow6432Node\Valve\Steam"
                : @"SOFTWARE\Valve\Steam";

            using RegistryKey? key = Registry.LocalMachine.OpenSubKey(keyPath);
            return key?.GetValue("InstallPath") as string;
        }
        catch
        {
            return null;
        }
    }
}
