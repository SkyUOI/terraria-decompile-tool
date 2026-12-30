using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Emit;
using TerrariaDecompileTool.Core;
using Xunit;

namespace TerrariaDecompileTool.Tests;

public sealed class DecompileSyntheticTests : IDisposable
{
    private readonly string tempDir;

    public DecompileSyntheticTests()
    {
        tempDir = Path.Combine(Path.GetTempPath(), "tdt-synth-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(tempDir))
            Directory.Delete(tempDir, recursive: true);
    }

    [Fact]
    public async Task DecompilesSyntheticAssemblyAndExtractsLocalizationResource()
    {
        string dllPath = BuildSyntheticAssembly();
        string outputDir = Path.Combine(tempDir, "out");

        var decompiler = new TerrariaDecompiler();
        DecompileResult result = await decompiler.DecompileAsync(new DecompileOptions
        {
            ClientExePath = dllPath,
            OutputDirectory = outputDir,
            ClientOnly = true,
            WriteGdIgnore = true,
            NoDownload = true,
            FormatOutput = true,
            GenerateProjectFiles = true,
            DecompileEmbeddedLibraries = false,
            ExtractResources = true,
        });

        Assert.Equal(1, result.SourceFileCount);
        Assert.Equal(1, result.ResourceFileCount);
        Assert.True(File.Exists(Path.Combine(outputDir, ".gdignore")));
        Assert.True(File.Exists(Path.Combine(outputDir, "Configuration.targets")));
        Assert.True(File.Exists(Path.Combine(outputDir, "TestAsm", "TestAsm.csproj")));

        string csPath = Path.Combine(outputDir, "TestAsm", "SampleItem.cs");
        Assert.True(File.Exists(csPath));
        string csContent = await File.ReadAllTextAsync(csPath);
        Assert.Contains("namespace TestAsm;", csContent);
        Assert.Contains("\tpublic int Compute(int x)", csContent);
        Assert.Contains("if (x > 0)", csContent);

        string locPath = Path.Combine(outputDir, "TestAsm", "Localization", "Content", "en-US", "Main.json");
        Assert.True(File.Exists(locPath));
        string jsonContent = await File.ReadAllTextAsync(locPath);
        Assert.Contains("\"Hello\"", jsonContent);
    }

    [Fact]
    public async Task RefusesToOverwriteNonEmptyUnmarkedDirectoryWithoutForce()
    {
        string dllPath = BuildSyntheticAssembly();
        string outputDir = Path.Combine(tempDir, "nonempty");
        Directory.CreateDirectory(outputDir);
        string sentinel = Path.Combine(outputDir, "keep.txt");
        await File.WriteAllTextAsync(sentinel, "do not delete");

        var decompiler = new TerrariaDecompiler();
        await Assert.ThrowsAsync<InvalidOperationException>(() => decompiler.DecompileAsync(new DecompileOptions
        {
            ClientExePath = dllPath,
            OutputDirectory = outputDir,
            ClientOnly = true,
            ForceClean = false,
            NoDownload = true,
        }));

        Assert.True(File.Exists(sentinel));
        Assert.Equal("do not delete", await File.ReadAllTextAsync(sentinel));
    }

    private string BuildSyntheticAssembly()
    {
        const string code = """
namespace TestAsm
{
    public class SampleItem
    {
        public int Compute(int x)
        {
            if (x > 0)
            {
                return x + 1;
            }
            return 0;
        }
    }
}
""";
        SyntaxTree tree = CSharpSyntaxTree.ParseText(code);
        var refs = new MetadataReference[]
        {
            MetadataReference.CreateFromFile(typeof(object).Assembly.Location),
        };

        var compilation = CSharpCompilation.Create(
            assemblyName: "TestAsm",
            syntaxTrees: [tree],
            references: refs,
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        byte[] jsonBytes = Encoding.UTF8.GetBytes("{\"Hello\":\"World\"}");
        var resources = new[]
        {
            new ResourceDescription(
                "TestAsm.Localization.Content.en-US.json",
                () => new MemoryStream(jsonBytes),
                isPublic: true),
        };

        string dllPath = Path.Combine(tempDir, "TestAsm.dll");
        EmitResult emit = compilation.Emit(dllPath, manifestResources: resources);
        Assert.True(emit.Success, string.Join(Environment.NewLine, emit.Diagnostics));
        return dllPath;
    }
}
