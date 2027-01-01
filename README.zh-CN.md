# terraria-decompile-tool

一个独立的跨平台命令行工具，用于将**本地正版** Terraria 反编译为兼容 `tModLoader` 的 `decompiled/` C# 源码与本地化资源目录结构——无需克隆庞大的 tModLoader 仓库、无需打补丁，也不包含任何加密游戏二进制或第三方私有 DLL。

[English README](README.md)

## 特性

- **跨平台且不锁版本：** 直接反编译本地 Windows（XNA）或 Linux/macOS（FNA/Mono）版 `Terraria.exe` 与 `TerrariaServer.exe`，无需内置加密 exe 或硬编码版本号。
- **零版权二进制：** 不携带 Re-Logic、XNA 或其他第三方游戏 DLL；缺少可选外部程序集（例如在 Linux 上反编译 Windows 版 exe 时的 XNA DLL）时仅输出警告，不会崩溃。
- **兼容 tModLoader 的输出结构：**
  - `Terraria/**/*.cs`（客户端源码；服务端独有类型以 `#if SERVER ... #endif` 包裹）
  - `Terraria/Localization/Content/<locale>/{Game,Items,Legacy,Main,NPCs,Projectiles,Town}.json`
  - `Terraria/Content/<Name>.effect` + `<Name>.fx` + `<Name>.disasm` + `<Name>/<Pass>.hlsl`（着色器原始二进制、高阶反编译 HLSL Effect、精确汇编，以及按 Pass 拆分的 `.hlsl` 与索引，见下文）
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

# 仅快速提取并反编译着色器（不跑 C# 反编译，秒级完成）
dotnet run --project src/TerrariaDecompileTool -c Release -- shaders -o ./decompiled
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

### `shaders` 子命令（只处理着色器）

```bash
# -i 支持 Terraria 安装目录、Content 目录，或单个 .xnb / .effect / .cso 文件；省略时自动检测本机 Steam 安装
dotnet run --project src/TerrariaDecompileTool -c Release -- shaders \
  -i /path/to/Terraria \
  -o /path/to/Terraria3D/vanilla-source/decompiled \
  --gdignore
```

输出固定写入 `<输出目录>/Terraria/Content/`，不会清空或修改目标目录中已有的 `.cs` 文件，适合单独刷新参考着色器。

## 着色器提取与反编译

Terraria 的三个核心着色器（`PixelShader`、`TileShader`、`ScreenShader`）在各平台均以 XNB `EffectReader` 资产形式分发（内部为 XNA4 `0xBCF00BCF` 包装 + `fx_2_0` `0xFEFF0901` 容器；Linux/macOS 的 `.xnb` 为 LZX 压缩，工具内置纯 C# LZX 解码器解包）。同时也支持裸 `.cso` 字节码。

完整反编译时（除非指定 `--no-shaders`）或通过 `shaders` 子命令，会在 `Terraria/Content/` 下生成：

| 输出文件 | 内容 |
| --- | --- |
| `<Name>.effect` | 提取出的原始 XNA4/FX9 Effect 二进制 |
| `<Name>.fx` | **高阶反编译 HLSL Effect 源码**：按真实执行顺序排列的 `technique` / `pass`、带精确维度和默认值的全局参数（如 `float3 uColor`、`float Epsilon = 1E-10`）、渲染状态，且已把 CPU 侧 preshader 表达式内联进去 |
| `<Name>.disasm` | **精确 fxc 风格汇编**：按容器内 Technique/Pass 顺序排列（不再按文件里逆序存储的 blob 顺序），标注每个着色器在 `.effect` 里的字节偏移（`@ 0x...`），附带修正后的 CTAB（`s0` 采样器寄存器前缀、`float2`/`float4x4` 维度与默认值）以及**属于该 shader 自身**的 `PRES` preshader 汇编与 `cN` 折叠表达式 |
| `<Name>/INDEX.md` | Pass 顺序、VS+PS 绑定、参数含义表；从原版 `DyeInitializer` / `ScreenEffectInitializer` 核实的调用侧映射（染料物品 ID、`Filters.Scene[...]` / `GameShaders.Misc[...]` 键名）；`TileShader` 的 Paint ID → Pass 索引完整映射表（`Main.ConvertPaintIdToTileShaderIndex`）；Godot `.gdshader` 迁移提示 |
| `<Name>/<Technique>.<Pass>.hlsl` | 每个 Pass 单独的 `.hlsl` 文件：顶部自包含 uniform 声明 + 高阶 HLSL（已内联 preshader）+ 下方对应精确汇编与折叠后的 `cN` 常量注释 |

核心正确性与技术要点：

- **FX9 结构化容器解析（非魔数扫描）**：直接解析 Technique / Pass / State / Parameter 表和 large object 表，正确还原正序 Pass 名称、VS+PS 组合以及默认值，解决 D3DX9 把 large object 逆序写入文件导致 `shader 1` 其实是最后一个 Pass 的问题。
- **Preshader 严格 1:1 就地绑定**：`PRES` 块嵌在对应 shader 的 Comment Token 里，就地解析，不再出现前面少一个 preshader 导致后面 50 个全部错位的情况。同时修复了 FXLC **操作数顺序（末位才是 destination）**、**标量广播标志位 `0x8000` 被掩码抹掉**、以及 PRSI 测试偏移错误；全部 71 个 preshader 的指令解码与 328 个输出分量已与 MojoShader 逐位交叉验证一致。
- **高阶 HLSL 重建（集成 MIT 协议的 [AndresTraks/HlslDecompiler](https://github.com/AndresTraks/HlslDecompiler)，纯 C# 源码内置）**：自动完成表达式树重建、preshader 内联（例如 `FilterCRT` 的 `uImageSize0 / uSceneSize`）以及 fxc 惯用法还原（`lerp`、`smoothstep`、`fmod`、`sin/cos`、多项式 `atan2`、`saturate` 等）。
- **Godot 4 迁移提醒**：`lerp(a,b,t)` 对应 `mix(a,b,t)`，`frac` 对应 `fract`，`saturate` 对应 `clamp(x, 0.0, 1.0)`；特别要注意 **HLSL `fmod(x, 1.0)` 保留被除数符号**（`x - trunc(x)`），与 Godot `fract()`（`x - floor(x)`，恒非负）不同。

## 免责声明与许可

Terraria 是 Re-Logic 的商标与版权作品。本仓库不包含也不分发任何 Terraria 游戏本体、资源或反编译源码；请仅在本地对你合法拥有的正版游戏使用本工具，切勿提交或重新分发反编译产物。

本工具基于 [MIT 协议](LICENSE) 发布，第三方组件声明见 [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)（包括 tModLoader、ICSharpCode.Decompiler、AndresTraks/HlslDecompiler、Roslyn、Spectre.Console 等）。
