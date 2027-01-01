// Adapted from tModLoader setup/Core/DecompileTask.cs (MIT License, Copyright 2019 tModLoader Team).

using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using ICSharpCode.Decompiler;
using ICSharpCode.Decompiler.CSharp;
using ICSharpCode.Decompiler.CSharp.OutputVisitor;
using ICSharpCode.Decompiler.CSharp.ProjectDecompiler;
using ICSharpCode.Decompiler.CSharp.Transforms;
using ICSharpCode.Decompiler.Metadata;
using ICSharpCode.Decompiler.TypeSystem;
using TerrariaDecompileTool.Formatting;

namespace TerrariaDecompileTool.Core;

public sealed class TerrariaDecompiler
{
    private static readonly string[] DefaultEmbeddedLibraries = ["ReLogic"];

    private sealed class ExtendedProjectDecompiler : WholeProjectDecompiler
    {
        public ExtendedProjectDecompiler(DecompilerSettings settings, IAssemblyResolver assemblyResolver)
            : base(settings, assemblyResolver, assemblyReferenceClassifier: null, debugInfoProvider: null)
        {
        }

        public new bool IncludeTypeWhenDecompilingProject(PEFile module, TypeDefinitionHandle type)
            => base.IncludeTypeWhenDecompilingProject(module, type);
    }

    private sealed record WorkItem(string Status, Func<CancellationToken, ValueTask> Action);

    private readonly DecompilerSettings decompilerSettings;

    public TerrariaDecompiler()
    {
        CSharpFormattingOptions formatting = FormattingOptionsFactory.CreateKRStyle();
        formatting.ArrayInitializerWrapping = Wrapping.WrapAlways;
        formatting.ArrayInitializerBraceStyle = BraceStyle.EndOfLine;

        decompilerSettings = new DecompilerSettings(LanguageVersion.Latest)
        {
            RemoveDeadCode = true,
            CSharpFormattingOptions = formatting,
            SwitchExpressions = false,
        };
    }

    public static AssemblyInspection InspectAssembly(string exePath)
    {
        string fullPath = PathUtils.GetCrossPlatformFullPath(exePath);
        if (!File.Exists(fullPath))
            throw new FileNotFoundException($"Assembly not found: {fullPath}", fullPath);

        using var fileStream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var module = new PEFile(fullPath, fileStream, PEStreamOptions.PrefetchEntireImage);

        Version? version = null;
        try
        {
            version = new AssemblyName(module.FullName).Version;
        }
        catch
        {
            // Ignore malformed version metadata.
        }

        string title = ProjectFileWriter.GetAssemblyTitle(module);
        string? targetFramework = module.DetectTargetFrameworkId();
        string flavor = DetectFlavor(module);

        string[] embeddedLibs = module.Resources
            .Where(r => r.ResourceType == ResourceType.Embedded && r.Name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
            .Select(r => r.Name)
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        int locCount = module.Resources.Count(r =>
            r.ResourceType == ResourceType.Embedded &&
            r.Name.Contains("Localization", StringComparison.OrdinalIgnoreCase) &&
            r.Name.EndsWith(".json", StringComparison.OrdinalIgnoreCase));

        return new AssemblyInspection(
            FilePath: fullPath,
            AssemblyName: module.Name,
            AssemblyTitle: title,
            Version: version,
            TargetFramework: targetFramework,
            Flavor: flavor,
            EmbeddedLibraries: embeddedLibs,
            LocalizationJsonCount: locCount);
    }

    public async Task<DecompileResult> DecompileAsync(
        DecompileOptions options,
        IProgressReporter? progress = null,
        CancellationToken cancellationToken = default)
    {
        progress ??= NullProgressReporter.Instance;
        var warnings = new List<string>();
        var stopwatch = Stopwatch.StartNew();

        if (options.ClientOnly && options.ServerOnly)
            throw new ArgumentException("Cannot specify both ClientOnly and ServerOnly.");

        if (options.ServerOnly && string.IsNullOrWhiteSpace(options.ServerExePath))
            throw new ArgumentException("ServerExePath is required when ServerOnly is true.");

        if (!options.ServerOnly && string.IsNullOrWhiteSpace(options.ClientExePath))
            throw new ArgumentException("ClientExePath is required unless ServerOnly is true.");

        string outputDir = PathUtils.GetCrossPlatformFullPath(options.OutputDirectory);
        EnsureSafeOutputDirectory(outputDir, options.ForceClean);

        progress.ReportStatus("Loading assemblies...");
        PEFile? clientModule = null;
        if (!options.ServerOnly)
            clientModule = ReadModule(PathUtils.GetCrossPlatformFullPath(options.ClientExePath!));

        string? serverExePath = string.IsNullOrWhiteSpace(options.ServerExePath)
            ? null
            : PathUtils.GetCrossPlatformFullPath(options.ServerExePath);

        if (!options.ClientOnly && serverExePath == null && clientModule != null && !options.NoDownload)
        {
            Version? clientVersion = TryGetAssemblyVersion(clientModule);
            if (clientVersion != null && ProjectFileWriter.GetAssemblyTitle(clientModule).Equals("Terraria", StringComparison.OrdinalIgnoreCase))
            {
                string? downloaded = await ServerDownloader.DownloadServerExeAsync(clientVersion, progress, cancellationToken);
                if (downloaded != null)
                {
                    serverExePath = downloaded;
                }
                else
                {
                    warnings.Add($"TerrariaServer.exe {clientVersion} could not be downloaded; decompiled client only.");
                }
            }
        }

        PEFile? serverModule = null;
        if (!options.ClientOnly && serverExePath != null)
            serverModule = ReadModule(serverExePath);

        PEFile mainModule = (options.ServerOnly ? serverModule : clientModule)!;
        string mainTitle = ProjectFileWriter.GetAssemblyTitle(mainModule);
        Version? mainVersion = TryGetAssemblyVersion(mainModule);
        string flavor = DetectFlavor(mainModule);
        string baseDirectory = Path.GetDirectoryName(mainModule.FileName) ?? string.Empty;

        var extraRefDirs = new List<string>();
        foreach (string dir in options.ExtraReferenceDirectories)
        {
            string full = PathUtils.GetCrossPlatformFullPath(dir);
            if (Directory.Exists(full))
                extraRefDirs.Add(full);
            else
                warnings.Add($"Reference directory does not exist and was skipped: {full}");
        }

        string? exeDir = Path.GetDirectoryName(mainModule.FileName);
        bool hasLocalMscorlib = !string.IsNullOrEmpty(exeDir) && File.Exists(Path.Combine(exeDir, "mscorlib.dll"));
        if (!hasLocalMscorlib && !RuntimeInformation.IsOSPlatform(OSPlatform.Windows) && !options.NoDownload)
        {
            string? net481Dir = await FrameworkRefsProvider.EnsureNet481RefsAsync(progress, cancellationToken);
            if (net481Dir != null)
                extraRefDirs.Add(net481Dir);
        }

        var assemblyResolver = new TerrariaAssemblyResolver(mainModule, mainModule.DetectTargetFrameworkId(), extraRefDirs);
        var projectDecompiler = new ExtendedProjectDecompiler(decompilerSettings, assemblyResolver);

        var workItems = new List<WorkItem>();
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var resources = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var exclude = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var decompiledLibraries = new List<string>();
        var embeddedModules = new List<PEFile>();

        int sourceCount = 0;
        int resourceCount = 0;
        int shaderCount = 0;

        try
        {
            if (options.DecompileEmbeddedLibraries)
            {
                foreach (string lib in DefaultEmbeddedLibraries)
                {
                    Resource? libRes = mainModule.Resources
                        .Where(r => r.ResourceType == ResourceType.Embedded)
                        .SingleOrDefault(r =>
                            r.Name.Equals(lib + ".dll", StringComparison.OrdinalIgnoreCase) ||
                            r.Name.EndsWith("." + lib + ".dll", StringComparison.OrdinalIgnoreCase));

                    if (libRes == null)
                        continue;

                    PEFile? embeddedModule = AddEmbeddedLibrary(
                        outputDir,
                        libRes,
                        projectDecompiler,
                        assemblyResolver,
                        options,
                        workItems,
                        ref sourceCount,
                        ref resourceCount);

                    if (embeddedModule != null)
                        embeddedModules.Add(embeddedModule);

                    exclude.Add(GetOutputPath(libRes.Name, mainModule));
                    decompiledLibraries.Add(lib);
                }
            }

            if (clientModule != null)
            {
                AddModule(
                    outputDir,
                    clientModule,
                    projectDecompiler,
                    assemblyResolver,
                    options,
                    workItems,
                    files,
                    resources,
                    exclude,
                    conditional: null,
                    warnings,
                    ref sourceCount,
                    ref resourceCount);
            }

            if (serverModule != null)
            {
                AddModule(
                    outputDir,
                    serverModule,
                    projectDecompiler,
                    assemblyResolver,
                    options,
                    workItems,
                    files,
                    resources,
                    exclude,
                    conditional: options.ServerOnly ? null : "SERVER",
                    warnings,
                    ref sourceCount,
                    ref resourceCount);
            }

            if (options.GenerateProjectFiles)
            {
                workItems.Add(new WorkItem($"Writing {mainTitle}.csproj", _ =>
                {
                    ProjectFileWriter.WriteMainProjectFile(outputDir, mainModule, files, resources, decompiledLibraries);
                    return ValueTask.CompletedTask;
                }));
                workItems.Add(new WorkItem("Writing Configuration.targets", _ =>
                {
                    ProjectFileWriter.WriteCommonConfigurationFile(outputDir);
                    return ValueTask.CompletedTask;
                }));
            }

            if (options.WriteGdIgnore)
            {
                workItems.Add(new WorkItem("Writing .gdignore", async ct =>
                {
                    Directory.CreateDirectory(outputDir);
                    await File.WriteAllTextAsync(Path.Combine(outputDir, ".gdignore"), string.Empty, ct);
                }));
            }

            if (options.DisassembleShaders)
            {
                AddShaderWorkItems(baseDirectory, outputDir, workItems, warnings, out shaderCount);
            }

            progress.SetTotal(workItems.Count);
            progress.ReportStatus($"Decompiling {mainTitle} ({sourceCount} sources, {resourceCount} resources, {shaderCount} shaders)...");
            int maxParallelism = options.MaxDegreeOfParallelism is > 0
                ? options.MaxDegreeOfParallelism.Value
                : Environment.ProcessorCount;

            await Parallel.ForEachAsync(
                workItems,
                new ParallelOptions
                {
                    MaxDegreeOfParallelism = maxParallelism,
                    CancellationToken = cancellationToken,
                },
                async (item, ct) =>
                {
                    await item.Action(ct);
                    progress.Increment(item.Status);
                });
        }
        finally
        {
            foreach (PEFile embedded in embeddedModules)
                embedded.Dispose();

            clientModule?.Dispose();
            serverModule?.Dispose();
        }

        stopwatch.Stop();
        return new DecompileResult(
            OutputDirectory: outputDir,
            ProjectTitle: mainTitle,
            Version: mainVersion,
            Flavor: flavor,
            SourceFileCount: sourceCount,
            ResourceFileCount: resourceCount,
            ShaderFileCount: shaderCount,
            DecompiledLibraries: decompiledLibraries,
            UnresolvedAssemblies: assemblyResolver.UnresolvedAssemblies,
            Warnings: warnings,
            Elapsed: stopwatch.Elapsed);
    }

    /// <summary>
    /// Adds work items that extract and disassemble the D3D9 shaders from the
    /// installation's Content directory. Windows ships raw .cso files; Linux and
    /// macOS ship LZX-compressed XNB Effect assets.
    /// </summary>
    private static void AddShaderWorkItems(
        string baseDirectory,
        string outputDir,
        List<WorkItem> workItems,
        List<string> warnings,
        out int shaderCount)
    {
        string contentDir = Path.Combine(baseDirectory, "Content");
        if (!Directory.Exists(contentDir))
        {
            warnings.Add($"Content directory not found, skipping shaders: {contentDir}");
            shaderCount = 0;
            return;
        }

        var shaderInputs = Directory
            .EnumerateFiles(contentDir, "*.cso", SearchOption.AllDirectories)
            .Concat(Directory.EnumerateFiles(contentDir, "*.xnb", SearchOption.AllDirectories)
                .Where(IsLikelyShaderXnb))
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .ToList();

        foreach (string inputFile in shaderInputs)
        {
            string relative = Path.GetRelativePath(contentDir, inputFile);
            string outDir = Path.Combine(outputDir, "Terraria", "Content", Path.GetDirectoryName(relative) ?? string.Empty);
            string fileName = Path.GetFileNameWithoutExtension(inputFile);
            bool isXnb = Path.GetExtension(inputFile).Equals(".xnb", StringComparison.OrdinalIgnoreCase);

            workItems.Add(new WorkItem("Disassembling shader: " + relative, async ct =>
            {
                Directory.CreateDirectory(outDir);
                string binaryOutput = Path.Combine(outDir, fileName + (isXnb ? ".effect" : ".cso"));

                byte[] effectData;
                if (isXnb)
                {
                    byte[]? extracted = XnbShaderExtractor.TryExtractEffect(inputFile, out string? extractError);
                    if (extracted == null)
                    {
                        lock (warnings)
                            warnings.Add($"Failed to extract shader from {relative}: {extractError}");
                        return;
                    }
                    effectData = extracted;
                    await File.WriteAllBytesAsync(binaryOutput, effectData, ct);
                }
                else
                {
                    effectData = await File.ReadAllBytesAsync(inputFile, ct);
                    File.Copy(inputFile, binaryOutput, overwrite: true);
                }

                // ShaderPassExporter writes: <Name>.fx, <Name>.disasm, <Name>/INDEX.md, and <Name>/<Pass>.hlsl.
                // It uses the FX9 container for pass names/order and binds each embedded PRES 1:1 to its shader.
                var shaderWarnings = new List<string>();
                try
                {
                    ShaderPassExporter.Export(effectData, fileName, relative, outDir, shaderWarnings);
                }
                catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or InvalidDataException or IOException or NotImplementedException or NotSupportedException)
                {
                    shaderWarnings.Add($"Shader decompilation error in {relative}: {ex.Message}");
                    // Still write a precise assembly listing so .disasm is never missing.
                    IReadOnlyList<ShaderBlob> fallbackBlobs = ShaderDisassembler.ExtractEffectShaders(effectData);
                    var fallbackSb = new System.Text.StringBuilder();
                    fallbackSb.AppendLine($"// Disassembled from {relative} ({fallbackBlobs.Count} shader blob(s))");
                    for (int i = 0; i < fallbackBlobs.Count; i++)
                    {
                        fallbackSb.AppendLine();
                        fallbackSb.AppendLine($"// ===== blob {i + 1}: {(fallbackBlobs[i].IsPixelShader ? "pixel" : "vertex")} {fallbackBlobs[i].MajorVersion}.{fallbackBlobs[i].MinorVersion} =====");
                        fallbackSb.AppendLine(ShaderDisassembler.Disassemble(fallbackBlobs[i]));
                    }
                    await File.WriteAllTextAsync(Path.Combine(outDir, fileName + ".disasm"), fallbackSb.ToString(), ct);
                }

                if (shaderWarnings.Count > 0)
                {
                    lock (warnings)
                        warnings.AddRange(shaderWarnings.Select(w => $"{relative}: {w}"));
                }
            }));
        }

        // The work items run after this method returns, so count the queued
        // shader files here rather than relying on runtime increments.
        shaderCount = shaderInputs.Count;
    }

    /// <summary>
    /// Heuristic: only consider XNB files that look like Effect assets, so we
    /// do not decompress every texture and sound in the Content directory.
    /// </summary>
    private static bool IsLikelyShaderXnb(string xnbPath)
    {
        string name = Path.GetFileName(xnbPath);
        return name.Contains("Shader", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Effect", StringComparison.OrdinalIgnoreCase);
    }

    internal static void EnsureSafeOutputDirectory(string outputDir, bool forceClean)
    {
        if (!Directory.Exists(outputDir))
        {
            Directory.CreateDirectory(outputDir);
            return;
        }

        if (!Directory.EnumerateFileSystemEntries(outputDir).Any())
            return;

        bool hasDecompileMarker =
            File.Exists(Path.Combine(outputDir, "Configuration.targets")) ||
            File.Exists(Path.Combine(outputDir, "Terraria", "Main.cs")) ||
            File.Exists(Path.Combine(outputDir, "Terraria", "Terraria.csproj"));

        if (!forceClean && !hasDecompileMarker)
        {
            throw new InvalidOperationException(
                $"Output directory '{outputDir}' is not empty and does not look like a previous decompile output. " +
                "Choose an empty directory or pass --force to overwrite its contents.");
        }

        Directory.Delete(outputDir, recursive: true);
        Directory.CreateDirectory(outputDir);
    }

    private PEFile? AddEmbeddedLibrary(
        string outputDir,
        Resource resource,
        ExtendedProjectDecompiler projectDecompiler,
        IAssemblyResolver resolver,
        DecompileOptions options,
        List<WorkItem> workItems,
        ref int sourceCount,
        ref int resourceCount)
    {
        using Stream? rawStream = resource.TryOpenStream();
        if (rawStream == null)
            return null;

        rawStream.Position = 0;
        var memory = new MemoryStream();
        rawStream.CopyTo(memory);
        memory.Position = 0;

        var module = new PEFile(resource.Name, memory, PEStreamOptions.PrefetchEntireImage);
        var libFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var libResources = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var libWarnings = new List<string>();

        AddModule(
            outputDir,
            module,
            projectDecompiler,
            resolver,
            options,
            workItems,
            libFiles,
            libResources,
            exclude: null,
            conditional: null,
            libWarnings,
            ref sourceCount,
            ref resourceCount);

        if (options.GenerateProjectFiles)
        {
            string libTitle = ProjectFileWriter.GetAssemblyTitle(module);
            workItems.Add(new WorkItem($"Writing {libTitle}.csproj", _ =>
            {
                ProjectFileWriter.WriteLibraryProjectFile(outputDir, module, libFiles, libResources);
                return ValueTask.CompletedTask;
            }));
        }

        return module;
    }

    private void AddModule(
        string outputDir,
        PEFile module,
        ExtendedProjectDecompiler projectDecompiler,
        IAssemblyResolver resolver,
        DecompileOptions options,
        List<WorkItem> workItems,
        ISet<string> sourceSet,
        ISet<string> resourceSet,
        ISet<string>? exclude,
        string? conditional,
        List<string> warnings,
        ref int sourceCount,
        ref int resourceCount)
    {
        string projectDir = ProjectFileWriter.GetAssemblyTitle(module);
        List<IGrouping<string, TypeDefinitionHandle>> sources = GetCodeFiles(module, projectDecompiler).ToList();
        List<(string path, Resource resource)> resources = GetResourceFiles(module).ToList();

        if (exclude != null)
        {
            sources.RemoveAll(src => exclude.Contains(src.Key));
            resources.RemoveAll(res => exclude.Contains(res.path));
        }

        var typeSystem = new DecompilerTypeSystem(module, resolver, decompilerSettings);

        foreach (IGrouping<string, TypeDefinitionHandle> src in sources)
        {
            if (!sourceSet.Add(src.Key))
                continue;

            sourceCount++;
            workItems.Add(CreateSourceWorkItem(outputDir, typeSystem, projectDecompiler, src, projectDir, conditional, options.FormatOutput));
        }

        if (!options.ExtractResources)
            return;

        foreach ((string relPath, Resource res) in resources)
        {
            if (conditional != null)
            {
                if (resourceSet.Contains(relPath))
                    continue;

                if (relPath.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                {
                    warnings.Add($"Skipped server-only embedded DLL resource: {relPath}");
                    continue;
                }

                warnings.Add($"Extracted server-only embedded resource: {relPath}");
            }

            if (!resourceSet.Add(relPath))
                continue;

            resourceCount++;
            workItems.Add(CreateResourceWorkItem(outputDir, relPath, res, projectDir));
        }
    }

    private WorkItem CreateSourceWorkItem(
        string outputDir,
        DecompilerTypeSystem typeSystem,
        ExtendedProjectDecompiler projectDecompiler,
        IGrouping<string, TypeDefinitionHandle> src,
        string projectDir,
        string? conditional,
        bool formatOutput)
    {
        return new WorkItem("Decompiling: " + src.Key, async ct =>
        {
            string fullPath = Path.Combine(outputDir, projectDir, src.Key);
            string? parent = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(parent))
                Directory.CreateDirectory(parent);

            var decompiler = new CSharpDecompiler(typeSystem, projectDecompiler.Settings)
            {
                CancellationToken = ct,
            };
            decompiler.AstTransforms.Add(new EscapeInvalidIdentifiers());
            decompiler.AstTransforms.Add(new RemoveCLSCompliantAttribute());

            using var writer = new StringWriter();
            if (conditional != null)
                writer.WriteLine("#if " + conditional);

            decompiler
                .DecompileTypes(src.ToArray())
                .AcceptVisitor(new CSharpOutputVisitor(writer, projectDecompiler.Settings.CSharpFormattingOptions));

            if (conditional != null)
                writer.WriteLine("#endif");

            string source = writer.ToString();
            if (formatOutput)
                source = CSharpSourceFormatter.Format(source, aggressive: true, ct);

            await File.WriteAllTextAsync(fullPath, source, ct);
        });
    }

    private static WorkItem CreateResourceWorkItem(string outputDir, string relPath, Resource res, string projectDir)
    {
        return new WorkItem("Extracting: " + relPath, async ct =>
        {
            string fullPath = Path.Combine(outputDir, projectDir, relPath);
            string? parent = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(parent))
                Directory.CreateDirectory(parent);

            using Stream? stream = res.TryOpenStream();
            if (stream == null)
                return;

            stream.Position = 0;
            using var fileStream = new FileStream(fullPath, FileMode.Create, FileAccess.Write, FileShare.None);
            await stream.CopyToAsync(fileStream, ct);
        });
    }

    private static IEnumerable<IGrouping<string, TypeDefinitionHandle>> GetCodeFiles(
        PEFile module,
        ExtendedProjectDecompiler projectDecompiler)
    {
        MetadataReader metadata = module.Metadata;
        return metadata.GetTopLevelTypeDefinitions()
            .Where(td => projectDecompiler.IncludeTypeWhenDecompilingProject(module, td))
            .GroupBy(h =>
            {
                TypeDefinition type = metadata.GetTypeDefinition(h);
                string typeFile = WholeProjectDecompiler.CleanUpFileName(metadata.GetString(type.Name)) + ".cs";
                string ns = metadata.GetString(type.Namespace);
                if (!string.IsNullOrEmpty(ns))
                    typeFile = Path.Combine(WholeProjectDecompiler.CleanUpFileName(ns), typeFile);

                return GetOutputPath(typeFile, module);
            }, StringComparer.OrdinalIgnoreCase);
    }

    private static IEnumerable<(string path, Resource resource)> GetResourceFiles(PEFile module)
    {
        return module.Resources
            .Where(r => r.ResourceType == ResourceType.Embedded)
            .Select(r => (GetOutputPath(r.Name, module), r));
    }

    private static string GetOutputPath(string path, PEFile module)
    {
        string rootNamespace = ProjectFileWriter.GetAssemblyTitle(module);
        string[] refs = module.AssemblyReferences.Select(r => r.Name).ToArray();
        return ResourcePathMapper.GetOutputPath(path, rootNamespace, refs);
    }

    private static PEFile ReadModule(string path)
    {
        using var fileStream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return new PEFile(path, fileStream, PEStreamOptions.PrefetchEntireImage);
    }

    private static Version? TryGetAssemblyVersion(PEFile module)
    {
        try
        {
            return new AssemblyName(module.FullName).Version;
        }
        catch
        {
            return null;
        }
    }

    private static string DetectFlavor(PEFile module)
    {
        bool hasFna = module.AssemblyReferences.Any(r => r.Name.Equals("FNA", StringComparison.OrdinalIgnoreCase));
        bool hasXna = module.AssemblyReferences.Any(r => r.Name.StartsWith("Microsoft.Xna.Framework", StringComparison.OrdinalIgnoreCase));
        if (hasFna)
            return "FNA (Linux/macOS)";
        if (hasXna)
            return "XNA (Windows)";
        return "Generic .NET";
    }
}
