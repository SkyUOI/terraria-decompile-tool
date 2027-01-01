using TerrariaDecompileTool.Core;
using Xunit;

namespace TerrariaDecompileTool.Tests;

public class ShaderDisassemblerTests
{
    /// <summary>A minimal ps_2_0 shader: def, dcl t0.xy, dcl_2d s0, texld, mul, END.</summary>
    private static readonly byte[] SamplePixelShader =
    [
        0x00, 0x02, 0xFF, 0xFF, // version token: ps_2_0
        // def c0, 1.0, 2.0, 3.0, 4.0
        0x51, 0x00, 0x00, 0x05, // def
        0x00, 0x00, 0x0F, 0xA0, // c0, write mask all
        0x00, 0x00, 0x80, 0x3F, // 1.0f
        0x00, 0x00, 0x00, 0x40, // 2.0f
        0x00, 0x00, 0x40, 0x40, // 3.0f
        0x00, 0x00, 0x80, 0x40, // 4.0f
        // dcl t0.xy
        0x1F, 0x00, 0x00, 0x02, // dcl
        0x00, 0x00, 0x00, 0x80, // texture type 0
        0x00, 0x00, 0x03, 0xB0, // t0, mask .xy
        // dcl_2d s0
        0x1F, 0x00, 0x00, 0x02, // dcl
        0x00, 0x00, 0x00, 0x90, // texture type 2 (2d)
        0x00, 0x08, 0x0F, 0xA0, // s0 (type sampler: 2 | 8)
        // texld r0, t0, s0
        0x42, 0x00, 0x00, 0x03,
        0x00, 0x00, 0x0F, 0x80, // r0
        0x00, 0x00, 0xE4, 0xB0, // t0
        0x00, 0x08, 0xE4, 0xA0, // s0
        // mul r0.xyz, r0.w, c0
        0x05, 0x00, 0x00, 0x03,
        0x00, 0x00, 0x07, 0x80, // r0.xyz
        0x00, 0x00, 0xFF, 0x80, // r0.w
        0x00, 0x00, 0xE4, 0xA0, // c0
        // END
        0xFF, 0xFF, 0x00, 0x00,
    ];

    [Fact]
    public void Disassemble_PrintsVersion()
    {
        var blob = new ShaderBlob(IsPixelShader: true, 2, 0, SamplePixelShader);
        string text = ShaderDisassembler.Disassemble(blob);
        Assert.StartsWith("ps_2_0", text);
    }

    [Fact]
    public void Disassemble_DefValues()
    {
        var blob = new ShaderBlob(IsPixelShader: true, 2, 0, SamplePixelShader);
        string text = ShaderDisassembler.Disassemble(blob);
        Assert.Contains("def c0, 1, 2, 3, 4", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Disassemble_PixelDcls()
    {
        var blob = new ShaderBlob(IsPixelShader: true, 2, 0, SamplePixelShader);
        string text = ShaderDisassembler.Disassemble(blob);
        Assert.Contains("dcl t0.xy", text, StringComparison.Ordinal);
        Assert.Contains("dcl_2d s0", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Disassemble_TexldAndMul()
    {
        var blob = new ShaderBlob(IsPixelShader: true, 2, 0, SamplePixelShader);
        string text = ShaderDisassembler.Disassemble(blob);
        Assert.Contains("tex(r0, t0, s0)", text, StringComparison.Ordinal);
        Assert.Contains("mul(r0.xyz, r0.w, c0)", text, StringComparison.Ordinal);
    }

    [Fact]
    public void ExtractEffectShaders_FindsBlob()
    {
        // effect payload: signature, size, blob, END marker
        var effect = new List<byte>();
        effect.AddRange(BitConverter.GetBytes(0xBCF00BCFu));
        effect.AddRange(BitConverter.GetBytes((uint)SamplePixelShader.Length));
        effect.AddRange(SamplePixelShader);

        IReadOnlyList<ShaderBlob> blobs = ShaderDisassembler.ExtractEffectShaders(effect.ToArray());
        Assert.Single(blobs);
        Assert.True(blobs[0].IsPixelShader);
        Assert.Equal(2, blobs[0].MajorVersion);
        Assert.Equal(SamplePixelShader.Length, blobs[0].ByteCode.Length);
    }

    [Fact]
    public void ExtractEffectShaders_EmptyInput()
    {
        Assert.Empty(ShaderDisassembler.ExtractEffectShaders([]));
        Assert.Empty(ShaderDisassembler.ExtractEffectShaders([1, 2, 3]));
    }

    [Fact]
    public void Disassemble_TruncatedInstructionDoesNotThrow()
    {
        // Cut off in the middle of the mul instruction.
        byte[] truncated = SamplePixelShader[..^10];
        var blob = new ShaderBlob(IsPixelShader: true, 2, 0, truncated);
        string text = ShaderDisassembler.Disassemble(blob);
        Assert.Contains("ps_2_0", text, StringComparison.Ordinal);
    }
}
