// Adapted from tModLoader setup/Core/Utilities/PathUtils.cs & WslPaths.cs (MIT License, Copyright 2019 tModLoader Team).

using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;

namespace TerrariaDecompileTool.Core;

public static class PathUtils
{
    private static readonly Lazy<bool> WslAvailable =
        new(() => RuntimeInformation.IsOSPlatform(OSPlatform.Linux) && RunWslPath("-w", "/") != null);

    private static readonly ConcurrentDictionary<string, string?> WslCache = new(StringComparer.Ordinal);

    [return: NotNullIfNotNull(nameof(path))]
    public static string? GetCrossPlatformFullPath(string? path)
    {
        if (string.IsNullOrEmpty(path))
            return path;

        if (path is "~" or "~/" or "~\\")
            return Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        string result = path;
        if (path.StartsWith("~/", StringComparison.Ordinal) || path.StartsWith("~\\", StringComparison.Ordinal))
            result = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), path[2..]);

        if (TryTranslateWslPathToUnix(result, out string? unixPath))
            result = unixPath;

        return Path.GetFullPath(result);
    }

    public static string WithUnixSeparators(string path) => path.Replace('\\', '/');

    public static bool IsWsl() => WslAvailable.Value;

    public static bool TryTranslateWslPathToUnix(string path, [NotNullWhen(true)] out string? unixPath)
    {
        unixPath = null;

        // Only translate rooted Windows drive paths (e.g. C:\... or C:/...).
        if (path.Length < 3 || !char.IsAsciiLetter(path[0]) || path[1] != ':' || path[2] is not ('\\' or '/'))
            return false;

        return TryTranslate("-u", path, out unixPath);
    }

    public static string GetCacheDirectory()
    {
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            string baseDir = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return Path.Combine(baseDir, "terraria-decompile-tool");
        }

        if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return Path.Combine(home, "Library", "Caches", "terraria-decompile-tool");
        }

        string? xdgCache = Environment.GetEnvironmentVariable("XDG_CACHE_HOME");
        if (!string.IsNullOrWhiteSpace(xdgCache))
            return Path.Combine(xdgCache, "terraria-decompile-tool");

        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cache", "terraria-decompile-tool");
    }

    private static bool TryTranslate(string mode, string path, [NotNullWhen(true)] out string? translated)
    {
        translated = null;
        if (!WslAvailable.Value)
            return false;

        translated = WslCache.GetOrAdd($"{mode}\0{path}", _ => RunWslPath(mode, path));
        return translated != null;
    }

    private static string? RunWslPath(string mode, string path)
    {
        try
        {
            var startInfo = new ProcessStartInfo("wslpath")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            startInfo.ArgumentList.Add(mode);
            startInfo.ArgumentList.Add(WithUnixSeparators(path));

            using var process = Process.Start(startInfo);
            if (process == null)
                return null;

            string output = process.StandardOutput.ReadToEnd().Trim();
            process.StandardError.ReadToEnd();
            process.WaitForExit();
            return process.ExitCode == 0 && !string.IsNullOrEmpty(output) ? output : null;
        }
        catch (Win32Exception)
        {
            return null;
        }
    }
}
