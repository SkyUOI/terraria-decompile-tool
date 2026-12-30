// Adapted from tModLoader setup/Core/TerrariaDecompileExecutableProvider.cs (MIT License, Copyright 2019 tModLoader Team).

using System.IO.Compression;

namespace TerrariaDecompileTool.Core;

public static class FrameworkRefsProvider
{
    private const string Net481NuGetUrl =
        "https://www.nuget.org/api/v2/package/Microsoft.NETFramework.ReferenceAssemblies.net481/1.0.3";

    private const string ArchiveSubfolder = "build/.NETFramework/v4.8.1/";

    public static async Task<string?> EnsureNet481RefsAsync(
        IProgressReporter progress,
        CancellationToken cancellationToken = default)
    {
        string cacheDir = Path.Combine(PathUtils.GetCacheDirectory(), "net481");
        if (Directory.Exists(cacheDir) && File.Exists(Path.Combine(cacheDir, "mscorlib.dll")))
            return cacheDir;

        try
        {
            progress.ReportStatus("Downloading .NET Framework 4.8.1 reference assemblies...");
            using var httpClient = new HttpClient { Timeout = TimeSpan.FromMinutes(2) };
            using HttpResponseMessage response = await httpClient.GetAsync(
                Net481NuGetUrl,
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken);
            response.EnsureSuccessStatusCode();

            await using Stream networkStream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var memory = new MemoryStream();
            await networkStream.CopyToAsync(memory, cancellationToken);
            memory.Position = 0;

            using var zip = new ZipArchive(memory, ZipArchiveMode.Read);
            Directory.CreateDirectory(cacheDir);
            foreach (ZipArchiveEntry entry in zip.Entries)
            {
                if (!entry.FullName.StartsWith(ArchiveSubfolder, StringComparison.OrdinalIgnoreCase) ||
                    !entry.FullName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string relative = entry.FullName[ArchiveSubfolder.Length..];
                string targetPath = Path.Combine(cacheDir, relative);
                string? parent = Path.GetDirectoryName(targetPath);
                if (!string.IsNullOrEmpty(parent))
                    Directory.CreateDirectory(parent);

                entry.ExtractToFile(targetPath, overwrite: true);
            }

            return File.Exists(Path.Combine(cacheDir, "mscorlib.dll")) ? cacheDir : null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            progress.Warn($"Could not download .NET Framework 4.8.1 reference assemblies ({ex.Message}). Continuing without them.");
            return null;
        }
    }
}
