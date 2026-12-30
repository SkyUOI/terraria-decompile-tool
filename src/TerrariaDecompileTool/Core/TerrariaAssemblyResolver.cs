// Adapted from tModLoader setup/Core/DecompileTask.cs (MIT License, Copyright 2019 tModLoader Team).

using System.Collections.Concurrent;
using System.Reflection.PortableExecutable;
using ICSharpCode.Decompiler.Metadata;

namespace TerrariaDecompileTool.Core;

public sealed class TerrariaAssemblyResolver : IAssemblyResolver
{
    private readonly PEFile baseModule;
    private readonly UniversalAssemblyResolver resolver;
    private readonly Dictionary<string, PEFile?> cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, byte> unresolved = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyCollection<string> UnresolvedAssemblies =>
        unresolved.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ToArray();

    public TerrariaAssemblyResolver(
        PEFile baseModule,
        string? targetFramework,
        IEnumerable<string> extraSearchDirs)
    {
        this.baseModule = baseModule;
        resolver = new UniversalAssemblyResolver(
            mainAssemblyFileName: null,
            throwOnError: false,
            targetFramework: targetFramework,
            streamOptions: PEStreamOptions.PrefetchMetadata);

        foreach (string dir in extraSearchDirs)
        {
            if (Directory.Exists(dir))
                resolver.AddSearchDirectory(dir);
        }

        string? baseDir = Path.GetDirectoryName(baseModule.FileName);
        if (!string.IsNullOrEmpty(baseDir) && Directory.Exists(baseDir))
            resolver.AddSearchDirectory(baseDir);
    }

    public PEFile? Resolve(IAssemblyReference name)
    {
        lock (cache)
        {
            if (cache.TryGetValue(name.FullName, out PEFile? cached))
                return cached;

            PEFile? module = ResolveEmbedded(name);
            if (module == null)
            {
                try
                {
                    module = resolver.Resolve(name);
                }
                catch
                {
                    module = null;
                }
            }

            if (module == null)
                unresolved.TryAdd(name.Name, 0);

            cache[name.FullName] = module;
            return module;
        }
    }

    public PEFile? ResolveModule(PEFile mainModule, string moduleName)
    {
        try
        {
            return resolver.ResolveModule(mainModule, moduleName);
        }
        catch
        {
            return null;
        }
    }

    public Task<PEFile?> ResolveAsync(IAssemblyReference reference) =>
        Task.Run(() => Resolve(reference));

    public Task<PEFile?> ResolveModuleAsync(PEFile mainModule, string moduleName) =>
        Task.Run(() => ResolveModule(mainModule, moduleName));

    private PEFile? ResolveEmbedded(IAssemblyReference name)
    {
        string exactDll = name.Name + ".dll";
        string suffixDll = "." + exactDll;

        Resource? res = baseModule.Resources
            .Where(r => r.ResourceType == ResourceType.Embedded)
            .FirstOrDefault(r =>
                r.Name.Equals(exactDll, StringComparison.OrdinalIgnoreCase) ||
                r.Name.EndsWith(suffixDll, StringComparison.OrdinalIgnoreCase));

        if (res == null)
            return null;

        using Stream? rawStream = res.TryOpenStream();
        if (rawStream == null)
            return null;

        rawStream.Position = 0;
        var memory = new MemoryStream();
        rawStream.CopyTo(memory);
        memory.Position = 0;
        return new PEFile(res.Name, memory, PEStreamOptions.PrefetchEntireImage);
    }
}
