// Adapted from tModLoader setup/Core/TerrariaDecompileExecutableProvider.cs (MIT License, Copyright 2019 tModLoader Team).

using System.IO.Compression;

namespace TerrariaDecompileTool.Core;

public static class ServerDownloader
{
    public static async Task<string?> DownloadServerExeAsync(
        Version version,
        IProgressReporter progress,
        CancellationToken cancellationToken = default)
    {
        string verNoDots = $"{version.Major}{version.Minor}{version.Build}{version.Revision}";
        if (version.Revision < 0)
            verNoDots = $"{version.Major}{version.Minor}{version.Build}";

        string cacheDir = Path.Combine(PathUtils.GetCacheDirectory(), "server", version.ToString());
        string cachedExe = Path.Combine(cacheDir, "TerrariaServer.exe");
        if (File.Exists(cachedExe))
            return cachedExe;

        string url = $"https://terraria.org/api/download/pc-dedicated-server/terraria-server-{verNoDots}.zip";
        try
        {
            progress.ReportStatus($"Downloading TerrariaServer {version}...");
            using var httpClient = new HttpClient { Timeout = TimeSpan.FromMinutes(3) };
            using HttpResponseMessage response = await httpClient.GetAsync(
                url,
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken);
            response.EnsureSuccessStatusCode();

            await using Stream networkStream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var memory = new MemoryStream();
            await networkStream.CopyToAsync(memory, cancellationToken);
            memory.Position = 0;

            using var zip = new ZipArchive(memory, ZipArchiveMode.Read);
            string expectedSuffix = "/Windows/TerrariaServer.exe";
            ZipArchiveEntry? entry = zip.Entries.FirstOrDefault(e =>
                e.FullName.Equals($"{verNoDots}/Windows/TerrariaServer.exe", StringComparison.OrdinalIgnoreCase) ||
                e.FullName.EndsWith(expectedSuffix, StringComparison.OrdinalIgnoreCase));

            if (entry == null)
            {
                progress.Warn($"Dedicated server archive for {version} did not contain Windows/TerrariaServer.exe.");
                return null;
            }

            Directory.CreateDirectory(cacheDir);
            entry.ExtractToFile(cachedExe, overwrite: true);
            return cachedExe;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            progress.Warn($"Could not download TerrariaServer {version} ({ex.Message}). Continuing client-only.");
            return null;
        }
    }
}
