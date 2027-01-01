# terraria-decompile-tool

A standalone, cross-platform CLI tool to decompile a **locally owned** copy of Terraria into a `tModLoader`-compatible `decompiled/` C# source and localization layout—without cloning the full tModLoader repository, applying patches, or bundling any encrypted game binaries.

[中文文档](README.zh-CN.md)

## Features

- **Cross-platform & version-agnostic:** Works directly on your local Windows (XNA) or Linux/macOS (FNA/Mono) `Terraria.exe` and `TerrariaServer.exe`, without hardcoded game versions or encrypted assets.
- **Zero proprietary binaries:** Contains no Re-Logic, XNA, or third-party game DLLs. Unresolved optional assemblies (e.g., XNA assemblies when inspecting a Windows build on Linux) are reported cleanly instead of aborting.
- **tModLoader-compatible output layout:**
  - `Terraria/**/*.cs` (client code, with server-only types wrapped in `#if SERVER ... #endif`)
  - `Terraria/Localization/Content/<locale>/{Game,Items,Legacy,Main,NPCs,Projectiles,Town}.json`
  - `Terraria/Content/<Name>.effect` + `<Name>.fx` + `<Name>.disasm` + `<Name>/<Pass>.hlsl` (shader binaries, high-level decompiled HLSL effect, exact assembly, and per-pass HLSL + index, see below)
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

# Decompile ONLY shaders (fast; into ./decompiled/Terraria/Content/)
dotnet run --project src/TerrariaDecompileTool -c Release -- shaders -o ./decompiled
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
| `terraria-decompile shaders [-i PATH] [-o DIR] [--gdignore]` | Extract and decompile only shaders (`.xnb` / `.effect` / `.cso`) without running the C# decompiler. `-i` accepts a Terraria install dir, a `Content` dir, or a single `.xnb` / `.effect` / `.cso` file |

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

## Shader Extraction & Decompilation

Terraria's shaders (`PixelShader`, `TileShader`, `ScreenShader`) ship as XNB `EffectReader` assets containing XNA 4 wrapped `fx_2_0` effect binaries (`0xBCF00BCF` → `0xFEFF0901`). On Linux/macOS (FNA) these `.xnb` files are LZX-compressed and unpacked with a pure-C# LZX decoder ported from MonoGame (via TConvert, originally derived from libmspack). Bare `.cso` shader byte code is also supported.

During full decompilation (unless `--no-shaders` is passed) — or standalone via the fast **`shaders`** command — each effect produces the following under `Terraria/Content/`:

| Output | Contents |
| --- | --- |
| `<Name>.effect` | Raw extracted XNA4/FX9 effect binary |
| `<Name>.fx` | **High-level decompiled HLSL Effect**: full `technique` / `pass` blocks with pass names in execution order, typed global parameters and defaults (e.g. `Epsilon = 1E-10`), render states, and preshaders already inlined |
| `<Name>.disasm` | **Exact fxc-style assembly**, ordered by technique/pass (not reversed storage order), with each shader's file offset (`@ 0x...`), CTAB table (`(s0)` sampler registers, `float2`/`float4x4` widths, defaults) and its own embedded `PRES` preshader plus symbolic `cN` folding |
| `<Name>/INDEX.md` | Index of every pass in container order (`Passes[0]..[N-1]`), VS/PS bindings and offsets, parameter meanings, verified C# call-site hints (dye item IDs, `Filters.Scene[...]` / `GameShaders.Misc[...]` keys), `TileShader` Paint ID → Pass index table (`Main.ConvertPaintIdToTileShaderIndex`), and Godot `.gdshader` porting notes |
| `<Name>/<Technique>.<Pass>.hlsl` | Per-pass file with self-contained uniform declarations, lifted HLSL (with preshader expressions inlined), and the exact assembly + folded `cN` constants below |

Key correctness properties:

- **FX9 container structure is parsed, not magic-scanned** — Pass names, execution order, VS+PS groupings, parameter defaults and non-shader render states are recovered directly from `Technique`/`Pass`/`State` tables. Large objects stored in reverse order in the binary are mapped back to their true Pass indices.
- **Preshaders (`PRES`) are bound 1:1 to their shader** — Each `PRES` comment lives inside its owning shader's token stream and is parsed there (never matched by array index across the file). FXLC operand order (destination **last**) and the scalar-broadcast flag (`0x8000` opcode bit) are respected, verified against MojoShader's own parser and executor across all 71 Terraria preshaders.
- **High-level lifting via [AndresTraks/HlslDecompiler](https://github.com/AndresTraks/HlslDecompiler) (MIT)** — Vendored as pure C# in `src/HlslDecompiler/`. It folds preshader expressions into `uImageSize0 / uSceneSize`, `1 - uColor`, etc., and recovers HLSL idioms (`lerp`, `smoothstep`, `fmod`, `sin`/`cos`, polynomial `atan2`, `saturate`).
- **Godot 4 notes** — Per-pass files and `INDEX.md` call out HLSL → `.gdshader` differences (notably `fmod` vs `fract`, `lerp` → `mix`, and render-target Y orientation). Remember that `fmod(x, 1.0)` in HLSL keeps the dividend's sign (`x - trunc(x)`), unlike `fract()`.

## Legal Notice & Disclaimer

Terraria is a trademark and copyright of Re-Logic. This repository does **not** contain, distribute, or provide access to any copyrighted Terraria binaries, assets, or source code. Users must supply their own legally purchased copy of Terraria, and decompiled output is strictly for local reference and must **never** be committed or redistributed.

## License & Acknowledgments

Released under the [MIT License](LICENSE). See [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md) for attributions, including [tModLoader](https://github.com/tModLoader/tModLoader), [ILSpy / ICSharpCode.Decompiler](https://github.com/icsharpcode/ILSpy), [AndresTraks/HlslDecompiler](https://github.com/AndresTraks/HlslDecompiler), [Roslyn](https://github.com/dotnet/roslyn), and [Spectre.Console](https://github.com/spectreconsole/spectre.console).
