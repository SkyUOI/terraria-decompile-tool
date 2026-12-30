using TerrariaDecompileTool.Formatting;
using Xunit;

namespace TerrariaDecompileTool.Tests;

public sealed class CSharpSourceFormatterTests
{
    [Fact]
    public void FormatsNamespaceTabsAndBracelessIf()
    {
        const string input = """
namespace Terraria
{
    public class Sample
    {
        public void SetDefaults1(int type)
        {
            if (type == 1)
            {
                type = 2;
            }
            switch (type)
            {
                case 2:
                {
                    type = 3;
                    break;
                }
            }
        }
    }
}
""";

        string formatted = CSharpSourceFormatter.Format(input, aggressive: true);

        Assert.Contains("namespace Terraria;", formatted);
        Assert.Contains("\tpublic void SetDefaults1(int type)", formatted);
        Assert.Contains("if (type == 1)", formatted);
        Assert.DoesNotContain("if (type == 1) {", formatted);
        Assert.Contains("\tcase 2:", formatted);
    }

    [Fact]
    public void PreservesBlockNamespacesWhenMultipleNamespacesExist()
    {
        const string input = """
namespace First
{
    public class A {}
}

namespace Second
{
    public class B {}
}
""";

        string formatted = CSharpSourceFormatter.Format(input, aggressive: true);

        Assert.Contains("namespace First", formatted);
        Assert.Contains("namespace Second", formatted);
        Assert.DoesNotContain("namespace First;", formatted);
        Assert.DoesNotContain("namespace Second;", formatted);
    }
}
