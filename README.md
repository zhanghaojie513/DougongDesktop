<div align="center">

<img src="assets/logo.png" width="104" alt="Dougong Desktop">

# Dougong Desktop

**Dougong SDK 的原生桌面参考宿主 · 兼容 DSH 与原生 `.NET / NuGet` 双插件生态的 AI 工作台**

<sub>基于 .NET 11 · AwAUI · AwA.Arc 的跨平台原生桌面客户端</sub>

<br>

[![Dougong SDK](https://img.shields.io/badge/Dougong_SDK-0.2.0--alpha.8-2f6f5e?style=flat-square)](https://github.com/zhanghaojie513/Dougong)
[![.NET](https://img.shields.io/badge/.NET-11.0-512bd4?style=flat-square)](https://dotnet.microsoft.com/)
[![Avalonia](https://img.shields.io/badge/Avalonia-12.2.1-8b44ac?style=flat-square)](https://avaloniaui.net/)
[![TKCode.Arc](https://img.shields.io/badge/TKCode.Arc-1.3.4-e07a5f?style=flat-square)](https://github.com/AIDotNet/TKCode.Arc)
[![build](https://github.com/zhanghaojie513/DougongDesktop/actions/workflows/build.yml/badge.svg)](https://github.com/zhanghaojie513/DougongDesktop/actions/workflows/build.yml)
[![license](https://img.shields.io/badge/license-MIT-1f883d?style=flat-square)](LICENSE)

</div>

---

> [!NOTE]
> **Dougong Desktop** 既是一个可直接日常使用的原生多工作区 AI 桌面工作台，也是 [Dougong SDK](https://github.com/zhanghaojie513/Dougong) 的**架构示范宿主**——用测试守卫和真实运行链路，证明 **可内嵌、可扩展、可替换** 三项设计承诺在生产级桌面应用中完全成立。

---

## 为什么做它

<table>
<tr>
<td width="33%" valign="top">

### 可内嵌

Agent 运行时不应只停留在 CLI。

`AgentHost` 直接通过 NuGet 消费 `Dougong.Agent` / `Dougong.Ai` / `Dougong.Hosting` / [`Dougong.Evolution`](docs/agenthost-harness.md)，在独立引擎进程中管理多会话、流式输出、审批闸门、上下文压缩与持久化。

</td>
<td width="33%" valign="top">

### 双生态可扩展

一套桌面端同时承载两种插件体系：

- **原生 `.NET / NuGet (.nupkg)` 全栈插件**：单包同时提供后端 C# AI 工具 / 提示词 / `SKILL.md` 技能，以及前端 AwA.Arc 面板与右键菜单，后端和 JIT 版前端支持 ALC 热加载，NativeAOT 前端需要预编译 UI 扩展；
- **DSH 组合包插件**：通过内嵌 Node Cordis Sidecar 与离线 React 19 WebView，直接运行 DSH 社区插件与市场生态。

</td>
<td width="33%" valign="top">

### 彻底可替换

UI 与 Agent SDK 之间由自持的 `DougongDesktop.Ipc` 强隔离。

`App` 与 `Ui.Core` 对 `Dougong.*` **零引用**——替换底层 Agent 引擎只需重写 `Framework` 一层，**界面代码一行不改**。

</td>
</tr>
</table>

---

## 核心特性

### 1. 四种内置智能体模式 + 自定义预设
- **标准模式**：完整文件读写、终端、代码检索、计划模式、网页检索、子智能体派发与文档工具。
- **PTC 模式（Programmatic Tool Calling）**：在受 Node `--permission` 权限沙箱约束的持久化 JS 执行器内，通过 `await tools.<name>(args)` 与 `Promise.all` 批量/并行编排宿主工具并聚合精简结果。
- **极简模式**：仅保留终端与基础读取能力，适合低开销任务与模型基础能力对比。
- **创造模式**：用自然语言定制工作台本身——内置 `dsh-doc` 指南与最小模板、`cordis_inspect` 运行时只读检查器、`plugin_manager` 热装/验包工具与 `agent_preset` 预设管理器，可直接生成并热安装 **DSH 插件** 或 **原生 `.nupkg` 全栈插件**。
- **会话级模式锁定**：每个会话持久化记录创建时的 Agent 模式，切换新会话模式不影响已有历史会话。

### 2. 双生态插件系统（支持热加载）

| 插件生态 | 技术栈 | 能力范围 | 热加载与隔离机制 |
|---|---|---|---|
| **斗拱原生 `.nupkg` 全栈插件** | C# (`net11.0`) + `DougongDesktop.Framework` + 可选 AwAUI (`DougongDesktop.AwA.Extensions`) | 后端 `IDesktopAgentExtension`（C# `IAgentTool`、`ISystemPromptSection`、随包 `skills/*/SKILL.md` 与 `/slash` 命令）+ 前端 `IAwAUiExtension`（右栏 Tab / 主区面板 / 底条 / 浮层）+ `IContextMenuContributor` | 后端支持动态加载。RC5 的 NativeAOT UI 仅支持随宿主编译的托管界面，开发版 JIT UI 可动态加载 DLL |
| **DSH 组合包插件** | Node ESM + Cordis 4 + 离线 React 19 WebView | 兼容 `dsh-context`、`dsh-image-gen` 等 DSH 插件包；内置 25+ 宿主服务（`tools` / `skills` / `systemPrompt` / `sessionProjections` / `sessions` / `sessionQuery` / `attachments` / `credentials` / `connection.fetch` / `webServer` / `storageDomain` 等）与全槽位 WebView 视图 | 独立 Node Sidecar 进程隔离；插件升级/卸载自动重启 Sidecar 清理模块图，支持插件市场搜索与一键安装 |

### 3. 高完成度桌面工作台体验
- **多工作区侧栏**：支持按工作区归组、扁平视图切换、实时搜索、置顶、归档（含撤销 Toast）、重命名（含防重名校验）、会话分叉、Finder 定位与「在应用中打开」级联子菜单，完整支持键盘快捷键（`⌘N` 新会话、`⌘K` 命令面板、`⌥⌘G` 重命名、`⌥⌘F` 分叉、`⇧⌘A` 归档）。
- **流式对话与可控执行**：实时流式 `Markdown` 与语法高亮代码块、多步回复按时间顺序自然分段、思考过程折叠与可选翻译、可交互 `AgentPlan` 计划审阅卡片（同意 / 继续规划 / 暂停 / 重来）、内联四档工具审批卡片、`AskUserQuestion` 交互问答、本轮 Token 用量明细与跳转导轨。
- **IDE 级右栏 Dock**：基于 `TKCode.Arc.Dock` 的分裂标签树，内置 Monaco 级 `CodeEditor` 文件预览（PieceTree / Monarch 语法高亮 / Minimap / 页内查找 / 折叠）、Git Diff 改动审阅、真实 PTY 集成终端（`TerminalView`）、内置浏览器预览，以及自动聚合已安装 DSH 插件的「开始」引导页。
- **工程记忆与外设扩展**：内置 **项目决策记忆（Project Decision Memory）**、**按任务上下文（Task Context）**、**任务交接（Task Handoff）**、**L1 用户偏好记忆**、**MCP 服务桥接**（stdio / Streamable HTTP & SSE）、**自动化定时任务**、**子智能体编排** 与 **macOS Computer Use**（按应用精细授权与敏感应用拦截）。
- **主题与无障碍**：基于 DSH 双态 Token 的浅色 / 深色主题实时联动，遵循系统与手动 **减弱动效（Reduced Motion）**，完整支持模态焦点陷阱与 `:focus-visible` 键盘焦点环。

---

## 架构与三条硬边界

<div align="center">

![Dougong Desktop 架构图](assets/architecture.gif)

<sub>动态架构图 · <a href="assets/architecture.png">静态高清 PNG</a> · <a href="assets/architecture.excalidraw">可编辑 Excalidraw 源文件</a></sub>

</div>

<details>
<summary><b>查看纯文本分层示意图</b></summary>

```text
┌──────────────────────────────────────────────────────────────────────┐
│  DougongDesktop.AwA.Desktop               AwAUI + AwA.Arc            │
│  桌面 UI 进程 · RC5 NativeAOT · 会话、Dock、设置与插件管理            │
└──────────────────┬─────────────────────────────┬─────────────────────┘
                   │                             │
                   ▼                             ▼
┌─────────────────────────────────┐   ┌────────────────────────────────┐
│  DougongDesktop.AwA.Extensions  │   │  DougongDesktop.Ipc            │
│  纯 UI 扩展契约 · Slot · ALC     │   │  自持协议契约 · NDJSON over TCP │
│  （零 SDK 依赖）                 │   │  （仅依赖 BCL，零外部包）        │
└─────────────────────────────────┘   └────────────────▲───────────────┘
                                                       │
┌──────────────────────────────────────────────────────┴───────────────┐
│  DougongDesktop.Framework                 唯一允许引用 Dougong.* 的层  │
│  SessionComposer · 工具装配 · 内置插件 · NativeAgentExtensionLoader   │
└──────────────────────────────────────────────────────▲───────────────┘
                                                       │
┌──────────────────────────────────────────────────────┴───────────────┐
│  DougongDesktop.AgentHost                 独立引擎进程 · JIT          │
│  IPC 服务端 · 会话调度 · 原生后端 ALC · dsh-sidecar (Node Cordis)      │
└──────────────────────────────────────────────────────────────────────┘
```

</details>

### 由测试强约束的架构守卫（非文档口头约定）

| 守卫规则 | 为什么重要 | 验证方式 |
|---|---|---|
| `App` / `Ui.Core` **严禁引用任何 `Dougong.*`** | 换掉底层 Agent 引擎时 UI 层一行不改 | `Architecture.Checks` + `--break=app-does-not-reference-sdk` |
| `Ipc` / `Framework` / `AgentHost` **严禁引用 Avalonia / Arc** | 防止 UI 技术栈污染引擎层与插件边界 | `Architecture.Checks` + `--break=sdk-side-has-no-ui-dependencies` |
| `Ipc` **仅允许依赖 BCL** | 确保前后端只通过纯数据契约通信 | `Architecture.Checks` + `--break=ipc-depends-on-nothing-but-bcl` |
| `Framework` 引用 SDK 的源码文件受预算锁定（当前 `13`） | 防止 SDK 类型在框架层无序扩散，每次新增均需显式复审 | `Architecture.Checks` + `--break=sdk-files-stay-contained` |

> [!TIP]
> **每一条核心检查都配有 `--break=<slug>` 反证模式**：故意注入违规时检查必须准确变红。从没红过的检查等于没有检查。

---

## 快速开始

[RC 安装包、平台依赖与验收记录](docs/awaui-rc.md)

### 环境要求

- **.NET SDK `11.0.100`** 或更高版本（见 [global.json](global.json)）
- **macOS / Windows / Linux**（RC5 使用 NativeAOT 桌面端和自包含 JIT 引擎，开发命令默认使用 JIT）
- **Node.js 20+ & `pnpm`**（可选，用于运行 DSH 生态插件 Sidecar 与 PTC 沙箱模式）

### 启动应用

```bash
# macOS
bash scripts/run-awaui-macos.sh

# Windows / Linux
dotnet run --project src/DougongDesktop.AwA.Desktop -c Release
```

默认打开 AwA.Arc 会话工作台，自动连接本地 AgentHost。选择工作区后即可新建会话。右栏提供文件、改动、计划、参考资料、终端和浏览器。详见[迁移与验证说明](docs/awaui-migration.md)。

首次使用时，在左下角「设置 → 模型提供商」中选择内置服务或新增自定义服务，填写地址、模型和 API Key，点击「保存并应用」。也可使用下方环境变量。

「插件管理」可管理 DSH 组合包、内置与实验性插件、MCP 连接器和 NuGet 原生包。依赖 Avalonia 的插件自带界面仍需通过 `dotnet run --project src/DougongDesktop.App -c Release` 打开兼容宿主。

<details>
<summary><b>高级：使用环境变量覆盖引擎配置（可选）</b></summary>

| 环境变量 | 说明 |
|---|---|
| `DOUGONG_PROVIDER_BASE` | 模型服务 Base URL |
| `DOUGONG_PROVIDER_MODEL` | 默认模型名称 |
| `DOUGONG_PROVIDER_KEY` | 模型 API Key |
| `DOUGONG_PROVIDER_PROTOCOL` | 协议类型：`openai`（默认）/ `anthropic` / `responses` |
| `DOUGONG_ANTHROPIC_PATH` | 自定义 Anthropic Messages 路径（默认 `/v1/messages`） |
| `DOUGONG_CONTEXT_WINDOW` | 显式指定模型上下文窗口大小 |
| `DOUGONG_MAX_OUTPUT` | 单次最大输出 Token 数（默认 `4096`） |
| `DOUGONG_SESSION_DIR` | 会话 JSONL 持久化目录（默认 `~/.dougong-desktop/sessions`） |
| `DOUGONG_WORKSPACE` | 启动默认工作区目录 |
| `DOUGONG_UI_PLUGINS` | 覆盖原生 `.NET / NuGet` 插件扫描目录（默认 `~/.dougong-desktop/plugins`） |

</details>

### 构建与全量自检

```bash
# Release 构建（开启 TreatWarningsAsErrors，要求 0 警告 / 0 错误）
dotnet build DougongDesktop.slnx -c Release

# 运行全部 6 套确定性回归测试 + 正向/反证守卫（不联网、不依赖模型密钥）
bash scripts/all-checks.sh
```

也可以按需单独运行任意一套验证工程：

```bash
dotnet run --project tests/DougongDesktop.Architecture.Checks -c Release
dotnet run --project tests/DougongDesktop.AwA.Headless.Checks -c Release
dotnet run --project tests/DougongDesktop.Ui.Headless.Checks -c Release
dotnet run --project tests/DougongDesktop.ProjectMemory.Checks -c Release
dotnet run --project tests/DougongDesktop.TaskContext.Checks -c Release
dotnet run --project tests/DougongDesktop.TaskHandoff.Checks -c Release

# 插件原生窗口验证，按系统选择一条命令，需要 Node.js 20+
# Windows 桌面，需安装 Microsoft Edge WebView2 Runtime
node tests/DougongDesktop.AwA.WebView.Checks/check.mjs
# Ubuntu 24.04，需安装 WebKitGTK 4.1 和 Xvfb，详见 docs/awaui-migration.md
dbus-run-session -- xvfb-run -a node tests/DougongDesktop.AwA.WebView.Checks/check.mjs
# macOS 图形桌面
bash scripts/check-awaui-webview-macos.sh
```

### 调试工具（仅开发期）

- **Spyglass 视觉树调试器**（Debug 构建内置）：运行 Debug 版本后按 `Ctrl+Shift+I` 打开可视化调试器，详见 [docs/spyglass-usage.md](docs/spyglass-usage.md)。
- **组件探针窗口**：绕开消息流虚拟化单独预览 Arc 控件：
  ```bash
  DOUGONG_UI_PROBE=1 src/DougongDesktop.App/bin/Release/net11.0/DougongDesktop.App
  ```

---

## 编写原生 `.nupkg` 全栈插件

除了在应用内切换到 **「创造模式」** 直接让 AI 帮你生成、打包并热安装插件外，你也可以手动创建原生 `.NET / NuGet (.nupkg)` 插件：

1. **后端 AI 扩展（可选）**：引用宿主的 `DougongDesktop.Framework.dll` 与 `Dougong.Agent.dll`（均设 `<Private>false</Private>`），实现 `IDesktopAgentExtension`：
   - `CreateTools(context)` → 注册 C# `IAgentTool`（自动接入审批与路径策略守卫）；
   - `CreatePromptSections(context)` → 注入 `ISystemPromptSection`；
   - 在 `.csproj` 中打包 `<None Include="skills/**" Pack="true" PackagePath="skills" />`，即可随包注入 `SKILL.md` 技能与 `/slash` 命令。
2. **前端 UI 扩展（可选）**。参考[目标查看器示例](samples/SampleAwAPlugin/SampleExtension.cs)，实现 `IAwAUiExtension`，返回用 AwA.Arc 构建的面板。实现 `IContextMenuContributor` 后，可为文件、消息、会话和工作区提供右键操作。
3. **打包与安装**。运行 `dotnet pack samples/SampleAwAPlugin -c Release`，在「插件管理 → NuGet 原生包 → 选择本地 .nupkg」中选择生成的包。使用 JIT 开发宿主时，安装后即可使用，手动替换 DLL 后点击「重新加载扩展」。NativeAOT 安装版会跳过动态 UI DLL，详见[插件兼容性](docs/awaui-rc.md#插件兼容性)。插件在宿主进程中执行，请仅安装可信来源的包。

> 完整的最小可编译模板与契约查询可在创造模式中调用 `skill("dsh-doc")` 与 `cordis_inspect` 直接获取。

---

## 仓库结构

```text
src/
├── DougongDesktop.Ipc/             纯 IPC 协议契约（NDJSON over TCP，零外部依赖）
├── DougongDesktop.Framework/       SDK 装配层、内置插件工具、NativeAgentExtensionLoader
├── DougongDesktop.AgentHost/       独立引擎宿主进程 + dsh-sidecar (Node Cordis / React 19 WebView)
├── DougongDesktop.Ui.Core/         Avalonia 兼容契约和旧版槽位
├── DougongDesktop.Packages/        共享 NuGet 安装、市场检索与菜单注册表
├── DougongDesktop.Client/          引擎客户端与 PTY
├── DougongDesktop.Presentation/    会话与参考资料状态
├── DougongDesktop.AwA.Extensions/  AwAUI 插件入口与面板契约
├── DougongDesktop.AwA/             AwA.Arc 页面与 Dock
├── DougongDesktop.AwA.Desktop/     默认桌面宿主
└── DougongDesktop.App/             Avalonia 兼容宿主

tests/
├── DougongDesktop.Architecture.Checks/   架构边界守卫、工具/插件/协议全链路验证（含 --break 反证）
├── DougongDesktop.Ui.Headless.Checks/    Avalonia Headless 真实控件树与交互回归（含 --break 反证）
├── DougongDesktop.ProjectMemory.Checks/  项目决策记忆存储与并发冲突验证
├── DougongDesktop.TaskContext.Checks/    按任务上下文组装与持久化验证
└── DougongDesktop.TaskHandoff.Checks/    跨会话任务交接与安全凭据隔离验证

scripts/
└── all-checks.sh                   CI 与本地共用的全量构建 + 5 套自检 + 反证脚本
```

### 文档地图

| 文档 | 内容说明 |
|---|---|
| [HANDOFF.md](HANDOFF.md) | 跨机器 / 新会话接手指南、构建与排障经验 |
| [docs/dsh-parity-spec.md](docs/dsh-parity-spec.md) | DSH 行为与视觉对齐规格（带源码出处） |
| [docs/dsh-parity-progress.md](docs/dsh-parity-progress.md) | 逐项对齐进度清单 |
| [docs/arc-1.0-inventory.md](docs/arc-1.0-inventory.md) | TKCode.Arc 组件盘点与产品落地映射 |
| [docs/project-decision-memory.md](docs/project-decision-memory.md) | 项目决策记忆设计与边界说明 |
| [docs/task-context.md](docs/task-context.md) | 按任务上下文注入机制说明 |
| [docs/task-handoff.md](docs/task-handoff.md) | 任务交接协议与审阅流程 |
| [docs/ipc-protocol-readiness.md](docs/ipc-protocol-readiness.md) | IPC 协议独立成包评估标准 |
| [docs/spyglass-usage.md](docs/spyglass-usage.md) | Debug 模式下 Spyglass 视觉树调试指南 |

---

## 与 Dougong SDK 的关系

- 通过 **nuget.org** 显式消费 `Dougong.Agent` / `Dougong.Ai` / `Dougong.Hosting` / [`Dougong.Evolution`](docs/agenthost-harness.md)（当前 `0.2.0-alpha.8`），不做跨仓 `ProjectReference`。
- 所有依赖版本集中维护在 [Directory.Packages.props](Directory.Packages.props)，并由 `PackageVersionChecks` 自动校验 Avalonia 与 TKCode.Arc 版本配对及 Builder 注册完整性。

---

<div align="center">

**MIT License**

<sub>[Dougong SDK](https://github.com/zhanghaojie513/Dougong) · [TKCode.Arc](https://github.com/AIDotNet/TKCode.Arc) · [Avalonia](https://avaloniaui.net/)</sub>

</div>
