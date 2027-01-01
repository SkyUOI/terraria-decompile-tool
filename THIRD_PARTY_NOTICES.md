# Third-Party Notices

This project incorporates or adapts code and libraries licensed under open-source terms. Full copyright notices and license texts are included below.

---

## tModLoader

- Repository: https://github.com/tModLoader/tModLoader
- License: MIT License

Parts of the decompilation orchestration, Steam directory detection, embedded resource path mapping, project file generation, and Roslyn C# syntax formatting rewriters were adapted from tModLoader's `setup/Core/` toolchain.

```
Copyright 2019 tModLoader Team

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

---

## ICSharpCode.Decompiler (ILSpy)

- Repository: https://github.com/icsharpcode/ILSpy
- License: MIT License
- Copyright: Copyright (c) AlphaSierraPapa for the SharpDevelop Team

Used via NuGet package (`ICSharpCode.Decompiler`) to decompile .NET IL assemblies into C#.

---

## Microsoft.CodeAnalysis (Roslyn)

- Repository: https://github.com/dotnet/roslyn
- License: MIT License
- Copyright: Copyright (c) .NET Foundation and Contributors

Used via NuGet package (`Microsoft.CodeAnalysis.CSharp.Workspaces`) to format decompiled C# syntax trees.

---

## Spectre.Console / Spectre.Console.Cli

- Repository: https://github.com/spectreconsole/spectre.console
- License: MIT License
- Copyright: Copyright (c) Patrik Svensson, Phil Scott, Nils Andresen

Used via NuGet packages (`Spectre.Console`, `Spectre.Console.Cli`) for CLI parsing and console output.

---

## LZX Decoder (Core/LzxDecoder.cs, Core/LzxBuffer.cs, Core/HuffTable.cs)

- Derived from: libmspack (https://www.gnu.org/software/libmspack/), via MonoGame's LzxDecoder.cs and TriggerDeath's TConvert port
- License: LGPL 2.1 OR Microsoft Public License (Ms-PL) (dual licensed, see file headers)
- Copyright: (C) 2003-2004 Stuart Caie, (C) 2011 Ali Scissons; LZX created by Jonathan Forbes and Tomi Poutanen

Used to decompress LZX-compressed XNB Effect assets (Terraria's Linux/macOS shader files). The ported files retain their original licensing headers.

---

## D3D9 Shader Token Definitions (Core/ShaderDisassembler.cs)

- Reference: opcode, register type, swizzle and modifier encodings were cross-checked against Wine's `include/d3d9types.h` (https://wiki.winehq.org/Wine, LGPL 2.1) and Microsoft's publicly documented XNB/shader token format.

The disassembler's container and CTAB/PRESHADER parsing is original MIT-licensed C# written for this project.

---

## HlslDecompiler (AndresTraks/HlslDecompiler)

- Repository: https://github.com/AndresTraks/HlslDecompiler
- Commit: `9380f14` (vendored source subset under `src/HlslDecompiler/`, without NUnit tests, CLI `Program.cs`, or the Xbox 360 Xenos translator; `Reader/EffectReader.cs` additionally accepts the XNA 4 `0xBCF00BCF` wrapper)
- License: MIT License
- Copyright: (c) 2016 Andres Traks

Used as a .NET library project reference (`src/HlslDecompiler/HlslDecompiler.csproj`) to lift D3D9 `ps_2_0`/`vs_2_0` instruction streams and `fx_2_0` effect structures into high-level HLSL (expression trees, preshader folding, fxc idiom recovery) and to emit fxc-style assembly listings.

```
The MIT License (MIT)

Copyright (c) 2016 Andres Traks

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

---

## MojoShader (format reference only, not linked)

- Repository: https://github.com/icculus/mojoshader (bundled in FNA)
- License: zlib License, Copyright Ryan C. Gordon

Binary layout offsets of the `fx_2_0` effect container and `PRES`/`PRSI`/`FXLC`/`CLIT` preshader blocks were cross-checked against MojoShader's `mojoshader_effects.c` and `mojoshader.c` so the C# parsers produce matching results. MojoShader itself is **not** linked or bundled; this tool remains pure managed C# with no native shader dependencies.
