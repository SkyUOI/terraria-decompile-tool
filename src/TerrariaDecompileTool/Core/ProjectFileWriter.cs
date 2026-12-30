// Adapted from tModLoader setup/Core/DecompileTask.cs (MIT License, Copyright 2019 tModLoader Team).

using System.Reflection;
using System.Reflection.Metadata;
using System.Xml;
using ICSharpCode.Decompiler.Metadata;
using AssemblyReference = ICSharpCode.Decompiler.Metadata.AssemblyReference;

namespace TerrariaDecompileTool.Core;

public static class ProjectFileWriter
{
    private static readonly string[] KnownAttributes =
    [
        nameof(AssemblyCompanyAttribute),
        nameof(AssemblyCopyrightAttribute),
        nameof(AssemblyTitleAttribute),
    ];

    public static string GetAssemblyTitle(PEFile module)
    {
        IDictionary<string, string> attrs = ReadKnownAttributes(module);
        return attrs.TryGetValue(nameof(AssemblyTitleAttribute), out string? title) && !string.IsNullOrWhiteSpace(title)
            ? title
            : module.Name;
    }

    public static void WriteCommonConfigurationFile(string outputDir)
    {
        string path = Path.Combine(outputDir, "Configuration.targets");
        Directory.CreateDirectory(outputDir);

        using var sw = new StreamWriter(path);
        using var w = CreateXmlWriter(sw);
        w.WriteStartElement("Project");

        w.WriteStartElement("PropertyGroup");
        w.WriteElementString("TargetFramework", "net40");
        w.WriteElementString("Configurations", "Debug;Release;ServerDebug;ServerRelease");
        w.WriteElementString("AssemblySearchPaths", "$(AssemblySearchPaths);{GAC}");
        w.WriteElementString("PlatformTarget", "x86");
        w.WriteElementString("AllowUnsafeBlocks", "true");
        w.WriteElementString("Optimize", "true");
        w.WriteEndElement();

        w.WriteStartElement("PropertyGroup");
        w.WriteAttributeString("Condition", "$(Configuration.Contains('Server'))");
        w.WriteElementString("DefineConstants", "$(DefineConstants);SERVER");
        w.WriteEndElement();

        w.WriteStartElement("PropertyGroup");
        w.WriteAttributeString("Condition", "!$(Configuration.Contains('Server'))");
        w.WriteElementString("DefineConstants", "$(DefineConstants);CLIENT");
        w.WriteEndElement();

        w.WriteStartElement("PropertyGroup");
        w.WriteAttributeString("Condition", "$(Configuration.Contains('Debug'))");
        w.WriteElementString("Optimize", "false");
        w.WriteElementString("DefineConstants", "$(DefineConstants);DEBUG");
        w.WriteEndElement();

        w.WriteEndElement();
        w.Flush();
        sw.Write(Environment.NewLine);
    }

    public static void WriteMainProjectFile(
        string outputDir,
        PEFile module,
        IEnumerable<string> sources,
        IEnumerable<string> resources,
        ICollection<string> decompiledLibraries)
    {
        WriteProjectFile(outputDir, module, "WinExe", sources, resources, w =>
        {
            w.WriteStartElement("PropertyGroup");
            w.WriteAttributeString("Condition", "$(Configuration.Contains('Server'))");
            w.WriteElementString("OutputType", "Exe");
            w.WriteElementString("OutputName", "$(OutputName)Server");
            w.WriteEndElement();

            w.WriteStartElement("ItemGroup");
            AssemblyReference[] references = module.AssemblyReferences
                .Where(r => r.Name != "mscorlib")
                .OrderBy(r => r.Name, StringComparer.Ordinal)
                .ToArray();

            AssemblyReference[] projectReferences = references
                .Where(r => decompiledLibraries.Contains(r.Name))
                .ToArray();
            AssemblyReference[] normalReferences = references
                .Except(projectReferences)
                .ToArray();

            foreach (AssemblyReference r in projectReferences)
            {
                w.WriteStartElement("ProjectReference");
                w.WriteAttributeString("Include", $"../{r.Name}/{r.Name}.csproj");
                w.WriteEndElement();
            }

            foreach (AssemblyReference r in projectReferences)
            {
                w.WriteStartElement("EmbeddedResource");
                w.WriteAttributeString("Include", $"../{r.Name}/bin/$(Configuration)/$(TargetFramework)/{r.Name}.dll");
                w.WriteElementString("LogicalName", $"Terraria.Libraries.{r.Name}.{r.Name}.dll");
                w.WriteEndElement();
            }

            foreach (AssemblyReference r in normalReferences)
            {
                w.WriteStartElement("Reference");
                w.WriteAttributeString("Include", r.Name);
                w.WriteEndElement();
            }

            w.WriteEndElement();
        });
    }

    public static void WriteLibraryProjectFile(
        string outputDir,
        PEFile module,
        IEnumerable<string> sources,
        IEnumerable<string> resources)
    {
        WriteProjectFile(outputDir, module, "Library", sources, resources, w =>
        {
            w.WriteStartElement("ItemGroup");
            foreach (AssemblyReference r in module.AssemblyReferences.OrderBy(r => r.Name, StringComparer.Ordinal))
            {
                if (r.Name == "mscorlib")
                    continue;

                w.WriteStartElement("Reference");
                w.WriteAttributeString("Include", r.Name);
                w.WriteEndElement();
            }
            w.WriteEndElement();
        });
    }

    private static void WriteProjectFile(
        string outputDir,
        PEFile module,
        string outputType,
        IEnumerable<string> sources,
        IEnumerable<string> resources,
        Action<XmlTextWriter> writeSpecificConfig)
    {
        IDictionary<string, string> attrs = ReadKnownAttributes(module);
        string name = attrs.TryGetValue(nameof(AssemblyTitleAttribute), out string? title) && !string.IsNullOrWhiteSpace(title)
            ? title
            : module.Name;

        string filename = name + ".csproj";
        string path = Path.Combine(outputDir, name, filename);
        string? parent = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(parent))
            Directory.CreateDirectory(parent);

        Version? version = null;
        try
        {
            version = new AssemblyName(module.FullName).Version;
        }
        catch
        {
            // Ignore malformed assembly version metadata.
        }

        string[] sourceList = sources.ToArray();

        using var sw = new StreamWriter(path);
        using var w = CreateXmlWriter(sw);
        w.WriteStartElement("Project");
        w.WriteAttributeString("Sdk", "Microsoft.NET.Sdk");

        w.WriteStartElement("Import");
        w.WriteAttributeString("Project", "../Configuration.targets");
        w.WriteEndElement();

        w.WriteStartElement("PropertyGroup");
        w.WriteElementString("OutputType", outputType);
        if (version != null)
            w.WriteElementString("Version", version.ToString());

        if (attrs.TryGetValue(nameof(AssemblyCompanyAttribute), out string? company))
            w.WriteElementString("Company", company);
        if (attrs.TryGetValue(nameof(AssemblyCopyrightAttribute), out string? copyright))
            w.WriteElementString("Copyright", copyright);

        w.WriteElementString("RootNamespace", module.Name);
        w.WriteEndElement();

        writeSpecificConfig(w);

        w.WriteStartElement("ItemGroup");
        foreach (string r in ApplyWildcards(resources, sourceList).OrderBy(r => r, StringComparer.Ordinal))
        {
            w.WriteStartElement("EmbeddedResource");
            w.WriteAttributeString("Include", r);
            w.WriteEndElement();
        }
        w.WriteEndElement();
        w.WriteEndElement();
        w.Flush();
        sw.Write(Environment.NewLine);
    }

    private static XmlTextWriter CreateXmlWriter(StreamWriter streamWriter)
    {
        return new XmlTextWriter(streamWriter)
        {
            Formatting = System.Xml.Formatting.Indented,
            IndentChar = '\t',
            Indentation = 1,
        };
    }

    private static IEnumerable<string> ApplyWildcards(IEnumerable<string> include, IReadOnlyList<string> exclude)
    {
        var wildpaths = new HashSet<string>(StringComparer.Ordinal);
        foreach (string path in include)
        {
            if (wildpaths.Any(wp => path.StartsWith(wp + "/", StringComparison.Ordinal)))
                continue;

            string wpath = path;
            string cards = "";
            while (wpath.Contains('/'))
            {
                string parent = wpath[..wpath.LastIndexOf('/')];
                if (exclude.Any(e => e.StartsWith(parent + "/", StringComparison.Ordinal)))
                    break;

                wpath = parent;
                if (cards.Length < 2)
                    cards += "*";
            }

            if (wpath != path)
            {
                wildpaths.Add(wpath);
                yield return $"{wpath}/{cards}";
            }
            else
            {
                yield return path;
            }
        }
    }

    private static IDictionary<string, string> ReadKnownAttributes(PEFile module)
    {
        var dict = new Dictionary<string, string>(StringComparer.Ordinal);
        MetadataReader reader = module.Reader.GetMetadataReader();
        foreach (CustomAttributeHandle handle in reader.GetAssemblyDefinition().GetCustomAttributes())
        {
            CustomAttribute attrib = reader.GetCustomAttribute(handle);
            if (attrib.Constructor.Kind != HandleKind.MemberReference)
                continue;

            MemberReference ctor = reader.GetMemberReference((MemberReferenceHandle)attrib.Constructor);
            if (ctor.Parent.Kind != HandleKind.TypeReference)
                continue;

            string attrTypeName = reader.GetString(reader.GetTypeReference((TypeReferenceHandle)ctor.Parent).Name);
            if (!KnownAttributes.Contains(attrTypeName))
                continue;

            try
            {
                CustomAttributeValue<object?> value = attrib.DecodeValue(new StringOnlyAttributeTypeProvider());
                if (value.FixedArguments.Length == 1 && value.FixedArguments[0].Value is string s)
                    dict[attrTypeName] = s;
            }
            catch
            {
                // Skip attributes that cannot be decoded with the minimal provider.
            }
        }

        return dict;
    }

    private sealed class StringOnlyAttributeTypeProvider : ICustomAttributeTypeProvider<object?>
    {
        public object? GetPrimitiveType(PrimitiveTypeCode typeCode) => null;
        public object? GetSystemType() => throw new NotSupportedException();
        public object? GetSZArrayType(object? elementType) => throw new NotSupportedException();
        public object? GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle handle, byte rawTypeKind) => throw new NotSupportedException();
        public object? GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte rawTypeKind) => throw new NotSupportedException();
        public object? GetTypeFromSerializedName(string name) => throw new NotSupportedException();
        public PrimitiveTypeCode GetUnderlyingEnumType(object? type) => throw new NotSupportedException();
        public bool IsSystemType(object? type) => throw new NotSupportedException();
    }
}
