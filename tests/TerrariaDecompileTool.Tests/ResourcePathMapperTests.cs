using TerrariaDecompileTool.Core;
using Xunit;

namespace TerrariaDecompileTool.Tests;

public sealed class ResourcePathMapperTests
{
    private static readonly string[] SampleRefs =
    [
        "ReLogic",
        "Newtonsoft.Json",
        "Microsoft.Xna.Framework",
        "Ionic.Zip.CF",
    ];

    [Theory]
    [InlineData("Terraria/Item.cs", "Terraria", "Item.cs")]
    [InlineData("Terraria/ID/ItemID.cs", "Terraria", "ID/ItemID.cs")]
    [InlineData("Terraria/GameContent/UI/Elements/UIText.cs", "Terraria", "GameContent/UI/Elements/UIText.cs")]
    [InlineData("Terraria.Localization.Content.en-US.json", "Terraria", "Localization/Content/en-US/Main.json")]
    [InlineData("Terraria.Localization.Content.zh-Hans.json", "Terraria", "Localization/Content/zh-Hans/Main.json")]
    [InlineData("Terraria.Localization.Content.en-US.Items.json", "Terraria", "Localization/Content/en-US/Items.json")]
    [InlineData("Terraria.Localization.Content.zh-Hans.NPCs.json", "Terraria", "Localization/Content/zh-Hans/NPCs.json")]
    [InlineData("Terraria.Libraries.ReLogic.ReLogic.dll", "Terraria", "Libraries/ReLogic/ReLogic.dll")]
    [InlineData("Terraria.Libraries.Common.Newtonsoft.Json.dll", "Terraria", "Libraries/Common/Newtonsoft.Json.dll")]
    [InlineData("Terraria.Libraries.DotNetZip.Ionic.Zip.CF.dll", "Terraria", "Libraries/DotNetZip/Ionic.Zip.CF.dll")]
    [InlineData("TerrariaHelper.cs", "Terraria", "TerrariaHelper.cs")]
    [InlineData(@"Terraria\ID\NPCID.cs", "Terraria", "ID/NPCID.cs")]
    public void MapsExpectedPaths(string input, string rootNamespace, string expected)
    {
        string actual = ResourcePathMapper.GetOutputPath(input, rootNamespace, SampleRefs);
        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData("Localization/Content/en-US.json", true)]
    [InlineData("Localization/Content/zh-Hans.json", true)]
    [InlineData("Localization/Content/en-US.Items.json", false)]
    [InlineData("Localization/Content/not-a-locale.json", false)]
    [InlineData("Item.cs", false)]
    public void DetectsCultureFiles(string path, bool expected)
    {
        Assert.Equal(expected, ResourcePathMapper.IsCultureFile(path));
    }
}
