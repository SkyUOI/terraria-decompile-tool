// Adapted from tModLoader setup/Core/DecompileTask.cs (MIT License, Copyright 2019 tModLoader Team).

using System.Globalization;
using System.Text;

namespace TerrariaDecompileTool.Core;

public static class ResourcePathMapper
{
    public static bool IsCultureFile(string path)
    {
        string fileNameWithoutExt = Path.GetFileNameWithoutExtension(path);
        if (!fileNameWithoutExt.Contains('-'))
            return false;

        try
        {
            var ci = CultureInfo.GetCultureInfo(fileNameWithoutExt);
            return ci.ThreeLetterWindowsLanguageName != "ZZZ";
        }
        catch (CultureNotFoundException)
        {
            return false;
        }
    }

    public static string GetOutputPath(
        string path,
        string rootNamespace,
        IReadOnlyList<string> assemblyReferenceNames)
    {
        if (path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
        {
            string? asmRef = assemblyReferenceNames
                .Where(r =>
                    path.Equals(r + ".dll", StringComparison.OrdinalIgnoreCase) ||
                    path.EndsWith("." + r + ".dll", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(r => r.Length)
                .FirstOrDefault();

            if (asmRef != null)
            {
                int suffixLength = asmRef.Length + 5; // "." + asmRef + ".dll"
                if (path.Length > suffixLength)
                {
                    string prefix = path[..(path.Length - suffixLength)];
                    path = $"{prefix}/{asmRef}.dll";
                }
                else
                {
                    path = $"{asmRef}.dll";
                }
            }
        }

        if (!string.IsNullOrEmpty(rootNamespace))
        {
            if (path.StartsWith(rootNamespace + ".", StringComparison.Ordinal) ||
                path.StartsWith(rootNamespace + "/", StringComparison.Ordinal) ||
                path.StartsWith(rootNamespace + "\\", StringComparison.Ordinal))
            {
                path = path[(rootNamespace.Length + 1)..];
            }
        }

        path = path.Replace("Libraries.", "Libraries/", StringComparison.Ordinal);
        path = path.Replace('\\', '/');

        int stopFolderizingAt = path.IndexOf('/');
        if (stopFolderizingAt < 0)
            stopFolderizingAt = path.LastIndexOf('.');

        if (stopFolderizingAt > 0)
            path = new StringBuilder(path).Replace('.', '/', 0, stopFolderizingAt).ToString();

        if (IsCultureFile(path))
        {
            int dotIndex = path.LastIndexOf('.');
            if (dotIndex >= 0)
                path = path.Insert(dotIndex, "/Main");
        }

        return path;
    }
}
