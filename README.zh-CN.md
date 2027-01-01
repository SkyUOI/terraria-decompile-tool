# terraria-decompile-tool

一个独立的跨平台命令行工具，用于将**本地正版** Terraria 反编译为兼容 `tModLoader` 的 `decompiled/` C# 源码与本地化资源目录结构——无需克隆庞大的 tModLoader 仓库、无需打补丁，也不包含任何加密游戏二进制或第三方私有 DLL。

[English README](README.md)

## 特性

- **跨平台且不锁版本：** 直接反编译本地 Windows（XNA）或 Linux/macOS（FNA/Mono）版 `Terraria.exe` 与 `TerrariaServer.exe`，无需内置加密 exe 或硬编码版本号。
- **零版权二进制：** 不携带 Re-Logic、XNA 或其他第三方游戏 DLL；缺少可选外部程序集（例如在 Linux 上反编译 Windows 版 exe 时的 XNA DLL）时仅输出警告，不会崩溃。
- **兼容 tModLoader 的输出结构：**
  - `Terraria/**/*.cs`（客户端源码；服务端独有类型以 `#if SERVER ... #endif` 包裹）
  - `Terraria/Localization/Content/<locale>/{Game,Items,Legacy,Main,NPCs,Projectiles,Town}.json`
  - `Terraria/Content/*.effect` + `*.disasm`（着色器二进制与反汇编文本，见下文）
  - `ReLogic/**/*.cs`（内嵌 `ReLogic.dll` 的反编译源码）
  - `Configuration.targets`、`Terraria/Terraria.csproj`、`ReLogic/ReLogic.csproj`
  - 可选 `--gdignore`，防止 Godot 误扫描生成 `.uid` 文件
- **一致的 Roslyn 格式化：** 使用 `ICSharpCode.Decompiler` 8.2 与来自 tModLoader（MIT）的语法树重写器（file-scoped namespace、单 Tab 缩进、K&R 大括号、单行 `if` 去花括号），确保现有解析脚本开箱即用。
- **安全清理机制：** 如果输出目录非空且不包含已有反编译标记，默认拒绝删除，除非显式传入 `--force`。

## 环境要求

- [.NET 10 SDK](https://dotnet.microsoft.com/download)
- 本地已合法购买并安装的 **Terraria**（Steam 或 GOG）

## 快速开始

```bash
git clone https://github.com/SkyUOI/terraria-decompile-tool.git
cd terraria-decompile-tool

# 自动查找本地 Terraria 安装目录
dotnet run --project src/TerrariaDecompileTool -c Release -- locate

# 检查可执行文件信息（不执行反编译）
dotnet run --project src/TerrariaDecompileTool -c Release -- inspect

# 反编译到 ./decompiled
dotnet run --project src/TerrariaDecompileTool -c Release -- -o ./decompiled
```

### Terraria3D 贡献者示例

```bash
dotnet run --project src/TerrariaDecompileTool -c Release -- \
  -o /path/to/Terraria3D/vanilla-source/decompiled \
  --gdignore
```

### 打包为 .NET 工具安装

```bash
dotnet pack src/TerrariaDecompileTool/TerrariaDecompileTool.csproj -c Release -o ./nupkg
dotnet tool install --global --add-source ./nupkg TerrariaDecompileTool

# 安装后可直接在任意目录运行：
terraria-decompile -o ./decompiled --gdignore
```

## 常用参数

| 参数 | 默认值 | 说明 |
| --- | --- | --- |
| `-i, --input <PATH>` | 自动检测 | Terraria 安装目录或 `.exe` 文件路径 |
| `-o, --output <DIR>` | `./decompiled` | 输出目录 |
| `--server-exe <PATH>` | 同级/自动下载 | 显式指定 `TerrariaServer.exe` 路径 |
| `--client-only` | `false` | 仅反编译客户端 |
| `--server-only` | `false` | 仅反编译服务端 |
| `--no-format` | `false` | 跳过 Roslyn 格式化 |
| `--no-project-files` | `false` | 不生成 `Configuration.targets` 和 `.csproj` |
| `--no-relogic` | `false` | 不反编译内嵌 `ReLogic.dll` |
| `--no-resources` | `false` | 不解压内嵌资源（如本地化 JSON） |
| `--no-shaders` | `false` | 不提取并反汇编 `Content` 目录中的 D3D9 着色器 |
| `--gdignore` | `false` | 在输出目录生成 `.gdignore` |
| `--ref-dir <DIR>` | `[]` | 额外的引用程序集搜索目录（可重复） |
| `--no-download` | `false` | 禁止联网下载 `.NETFramework 4.8.1` 引用包或服务端 exe |
| `-f, --force` | `false` | 强制覆盖无反编译标记的非空目录 |
| `-j, --jobs <N>` | CPU 核心数 | 最大并发数 |
| `--plain` | `false` | 使用纯文本进度输出 |

## 免责声明与许可

Terraria 是 Re-Logic 的商标与版权作品。本仓库不包含也不分发任何 Terraria 游戏本体、资源或反编译源码；请仅在本地对你合法拥有的正版游戏使用本工具，切勿提交或重新分发反编译产物。

本工具基于 [MIT 协议](LICENSE) 发布，第三方组件声明见 [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)。

## 着色器提取与反汇编

反编译时，工具会处理 Terraria `Content` 目录中的着色器：

- **Windows（XNA）**：`Content` 下的裸 `.cso` 文件（fxc 编译的 D3D9 字节码），复制到输出目录。
- **Linux/macOS（FNA）**：`PixelShader.xnb`、`TileShader.xnb`、`ScreenShader.xnb`——LZX 压缩的 XNB `EffectReader` 资产，使用从 MonoGame（经由 TConvert，源自 libmspack）移植的纯 C# LZX 解码器解包。

每个着色器文件输出两个文件到 `Terraria/Content/`：

- `<Name>.effect` / `<Name>.cso` — 提取出的原始着色器数据（Effect 容器或原始字节码）
- `<Name>.disasm` — fxc 风格的反汇编文本，包含每个 technique pass 的 `ps_2_0` / `vs_2_0` 反汇编以及 CTAB 常量表（寄存器名、类型与计数）

每个 pass 还会列出对应的 **preshader**（效果框架在 GPU 着色器运行前于 CPU 侧执行的常量预计算程序，从 `uTime`、`uImageSize`、`uShaderSpecificData` 等计算常量寄存器），包括 CLIT 字面量池（半像素偏移、动画相位系数等），并通过 CTAB 解析出符号寄存器名。

反汇编器为纯 C# 实现（基于公开的 D3D9 着色器 token 格式，opcode/寄存器定义与 Wine 的 `d3d9types.h` 交叉核对），无原生依赖，三个平台均可运行。使用 `--no-shaders` 可跳过此步骤。
