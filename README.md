# terraria-decompile-tool

A standalone, cross-platform CLI tool to decompile a **locally owned** copy of Terraria into a `tModLoader`-compatible `decompiled/` C# source and localization layout—without cloning the full tModLoader repository, applying patches, or bundling any encrypted game binaries.

[中文文档](README.zh-CN.md)

## Features

- **Cross-platform & version-agnostic:** Works directly on your local Windows (XNA) or Linux/macOS (FNA/Mono) `Terraria.exe` and `TerrariaServer.exe`, without hardcoded game versions or encrypted assets.
- **Zero proprietary binaries:** Contains no Re-Logic, XNA, or third-party game DLLs. Unresolved optional assemblies (e.g., XNA assemblies when inspecting a Windows build on Linux) are reported cleanly instead of aborting.
- **tModLoader-compatible output layout:**
  - `Terraria/**/*.cs` (client code, with server-only types wrapped in `#if SERVER ... #endif`)
  - `Terraria/Localization/Content/<locale>/{Game,Items,Legacy,Main,NPCs,Projectiles,Town}.json`
  - `Terraria/Content/*.effect` + `*.disasm` (shader binaries and disassembly text, see below)
  - `ReLogic/**/*.cs` (decompiled embedded `ReLogic.dll`)
  - `Configuration.targets`, `Terraria/Terraria.csproj`, `ReLogic/ReLogic.csproj`
  - Optional `.gdignore` (`--gdignore`) for Godot-based projects
- **Consistent Roslyn formatting:** Uses `ICSharpCode.Decompiler` 8.2 + tModLoader's MIT-licensed syntax rewriters (file-scoped namespaces, single-tab indentation, K&R braces, braceless single-statement `if`s) so existing reference scripts and parsers work out of the box.
- **Safe output handling:** Refuses to delete a non-empty directory unless it already looks like a previous decompile output or `--force` is passed.

## Prerequisites

- [.NET 10 SDK](https://dotnet.microsoft.com/download)
- A legally owned local installation of **Terraria** (Steam or GOG)

## Quick Start

```bash
git clone https://github.com/SkyUOI/terraria-decompile-tool.git
cd terraria-decompile-tool

# Auto-detect your local Terraria installation
dotnet run --project src/TerrariaDecompileTool -c Release -- locate

# Inspect detected executable(s) without decompiling
dotnet run --project src/TerrariaDecompileTool -c Release -- inspect

# Decompile into ./decompiled
dotnet run --project src/TerrariaDecompileTool -c Release -- -o ./decompiled
```

### Example: Generating `vanilla-source/decompiled` for Terraria3D

```bash
dotnet run --project src/TerrariaDecompileTool -c Release -- \
  -o /path/to/Terraria3D/vanilla-source/decompiled \
  --gdignore
```

### Install as a Local/Global .NET Tool

```bash
dotnet pack src/TerrariaDecompileTool/TerrariaDecompileTool.csproj -c Release -o ./nupkg
dotnet tool install --global --add-source ./nupkg TerrariaDecompileTool

# Then run directly from anywhere:
terraria-decompile -o ./decompiled --gdignore
```

## CLI Reference

| Command | Description |
| --- | --- |
| `terraria-decompile` / `decompile` | Decompile Terraria executables (default command) |
| `terraria-decompile locate` | Print the auto-detected Steam/GOG Terraria directory |
| `terraria-decompile inspect [PATH]` | Show assembly version, framework, FNA/XNA flavor, embedded DLLs, and localization count |

| Option | Default | Description |
| --- | --- | --- |
| `-i, --input <PATH>` | auto-detect | Terraria install directory or `.exe` file path |
| `-o, --output <DIR>` | `./decompiled` | Target output directory |
| `--server-exe <PATH>` | sibling/download | Explicit path to `TerrariaServer.exe` |
| `--client-only` | `false` | Decompile only the client executable |
| `--server-only` | `false` | Decompile only the server executable |
| `--no-format` | `false` | Skip post-decompile Roslyn formatting |
| `--no-project-files` | `false` | Skip generating `Configuration.targets` and `.csproj` files |
| `--no-relogic` | `false` | Skip decompiling embedded `ReLogic.dll` |
| `--no-resources` | `false` | Skip extracting embedded resources (localization JSONs, etc.) |
| `--no-shaders` | `false` | Skip extracting and disassembling the D3D9 shaders from the Content directory |
| `--gdignore` | `false` | Write an empty `.gdignore` file into the output directory |
| `--ref-dir <DIR>` | `[]` | Extra assembly reference search directory (repeatable) |
| `--no-download` | `false` | Do not download `.NETFramework 4.8.1` refs or `TerrariaServer.exe` |
| `-f, --force` | `false` | Allow overwriting a non-empty directory without a decompile marker |
| `-j, --jobs <N>` | CPU count | Maximum parallel worker count |
| `--plain` | `false` | Plain text progress logs instead of interactive progress bars |

## Cross-Platform Notes

- **Linux / macOS (FNA/Mono build):** Terraria ships with `FNA.dll` and Mono `mscorlib.dll` in the same folder, so decompilation runs cleanly and fully offline (`--no-download` works out of the box if `TerrariaServer.exe` is already present).
- **Windows (XNA build):** Decompiles your local `Terraria.exe` and `TerrariaServer.exe` directly.
- **Inspecting a Windows XNA `.exe` on Linux:** Pass `-i path/to/Terraria_win.exe --client-only`. If `mscorlib.dll` is not beside the executable, the tool caches `Microsoft.NETFramework.ReferenceAssemblies.net481` under your user cache directory (unless `--no-download` is set). Any missing XNA assemblies are listed as optional warnings without failing.

## Shader Extraction & Disassembly

During decompilation, the shaders in Terraria's `Content` directory are processed:

- **Windows (XNA build):** raw `.cso` files (fxc-compiled D3D9 byte code) are copied to the output directory.
- **Linux/macOS (FNA build):** `PixelShader.xnb`, `TileShader.xnb`, and `ScreenShader.xnb` are LZX-compressed XNB `EffectReader` assets, unpacked with a pure-C# LZX decoder ported from MonoGame (via TConvert, originally derived from libmspack).

Each shader file produces two files under `Terraria/Content/`:

- `<Name>.effect` / `<Name>.cso` — the extracted raw shader data (effect container or raw byte code)
- `<Name>.disasm` — fxc-style disassembly text, covering every technique pass (`ps_2_0` / `vs_2_0`) plus the CTAB constant table (register names, types and counts)

Each pass also lists its **preshader** when present (the CPU-side program that computes constant registers from `uTime`, `uImageSize`, `uShaderSpecificData`, etc. before the GPU shader runs), including the CLIT literal pool (half-pixel offsets, animation phase factors) with symbolic register names resolved through the CTAB.

The disassembler is a pure C# implementation of the publicly documented D3D9 shader token format (opcode/register definitions cross-checked against Wine's `d3d9types.h`), with no native dependencies and works on all three platforms. Pass `--no-shaders` to skip this step.

## Legal Notice & Disclaimer

Terraria is a trademark and copyright of Re-Logic. This repository does **not** contain, distribute, or provide access to any copyrighted Terraria binaries, assets, or source code. Users must supply their own legally purchased copy of Terraria, and decompiled output is strictly for local reference and must **never** be committed or redistributed.

## License & Acknowledgments

Released under the [MIT License](LICENSE). See [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md) for attributions, including [tModLoader](https://github.com/tModLoader/tModLoader), [ILSpy / ICSharpCode.Decompiler](https://github.com/icsharpcode/ILSpy), [Roslyn](https://github.com/dotnet/roslyn), and [Spectre.Console](https://github.com/spectreconsole/spectre.console).
