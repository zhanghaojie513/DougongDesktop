# 项目决策记忆

在「设置 → 通用设置 → 项目决策记忆」管理当前工作区的决策。数据保存于用户目录的 `.dougong-desktop/project-decisions.jsonl`，由 SDK 提供修订存储和检索。

## 保存与修订

点击「新增决策」，填写标题、内容、原因与适用范围、来源位置和原文摘录。来源位置可以使用 `session:会话ID@记录序号` 或 `document:文档路径:行号`。点击「保存并启用」表示用户明确批准本次内容。

点击现有条目的「修订与来源」，可以查看每个修订的来源位置与原文摘录，并编辑新版本。保存会检查读取时的修订号；如果其他操作已更新记录，请刷新并重新打开修订。

来源核验时间没有记录时，页面会提示使用前核对原始资料。保存引用和摘录会保留当时的证据快照，来源文件之后的变化需要重新核实。

「筛选决策」在当前项目列表中按标题、内容或来源位置筛选。切换工作区会清空上一项目的列表、历史和编辑内容，再读取新工作区数据。

## Agent 的使用方式

新创建的会话自动获得以下工具。

- `project_memory_search` 检索当前有效决策，返回有界文本、精确修订号和来源引用。
- `project_memory_read` 读取一条决策的完整内容及原文摘录，支持指定历史修订号，也标明当前有效修订。
- `project_memory_propose` 保存候选，供桌面端审核。

可以请求“查找这个项目的通信方案并引用依据”，或者“记住这个决定供后续使用”。模型提议会显示为「待审核」，用户检查来源后点击「审核并启用」。候选修订待审核时，上次启用的版本仍可检索。点击「停用决策」后，该决策退出召回，历史继续保留。

检索采用本地词语匹配和中文相邻字匹配，默认最多返回 5 条、合计 6000 字符。历史资料应结合当前项目文件和指令使用。

## NuGet 来源与本地 SDK 联调

项目决策记忆随 `0.2.0-alpha.3` 发布；当前桌面端依赖已直接从公开源 `nuget.org` 升级并验证至 **`0.3.0-alpha.1`**（含自动上下文、连接器 SSE 加固、共识验证、仓库修复与 Auto Harness M1–M3 编排/激活门禁），日常构建无需本地包源。以下本地打包步骤仅用于 SDK 未发布改动的开发联调；新改动应使用独立预览版本号：

```bash
# dougong 仓库根目录
dotnet pack Dougong.slnx -c Release -o artifacts/project-memory

# Dougong Desktop 仓库根目录
dotnet restore DougongDesktop.slnx --source ../dougong/artifacts/project-memory --source https://api.nuget.org/v3/index.json
dotnet build DougongDesktop.slnx -c Release
```

桌面端保持 NuGet 包引用，与 SDK 仓库通过包产物交换接口。

## 验证

```bash
dotnet run --project tests/DougongDesktop.ProjectMemory.Checks -c Release
dotnet run --project tests/DougongDesktop.ProjectMemory.Checks -c Release --no-build -- --break=revision
```

正向检查覆盖表单 → IPC → Framework → SDK → 展示的保存、修订、来源、停用、候选审核和重启流程。第二条命令应失败，验证过期修订检查能发现反例。两项均已加入 `scripts/all-checks.sh`。
