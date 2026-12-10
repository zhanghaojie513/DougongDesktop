# 交接文档（切换到 macOS 继续开发）

> **这份文档写给"在 Mac 上重新打开这个项目的下一个会话"**。
> 目标：读完之后能立刻构建、跑检查、知道现在停在哪、下一步做什么。
>
> 写于 2026-11-05，2026-11-06 修订（Mac 实测结论 + Arc 0.4.0 + 组件重扫）。
> **当前状态：166 条检查全绿（架构守卫 93 + 无头 UI 73），构建 0 警告 0 错误。**

---

## 一、这个项目是什么

**Dougong Desktop**：以 `Dougong SDK` 为 agent 框架、`TKCode.Arc` 为 UI 框架的
桌面客户端示范项目，UI 与功能按 **1:1 复刻 dsh 桌面端**
（`deepseek-ai/deepseek-harness`）推进。

四层架构，两条硬禁令（由架构检查守卫）：

```
App (Avalonia UI)  ──禁引 SDK──►  Ipc (纯契约)  ◄── Framework (唯一知 SDK)
                                        ▲
                                   AgentHost (引擎进程)
```

- **App 不得引用 SDK**
- **Framework 不得引用 Arc**

因此 "SDK 数据 → UI 类型" 只能走 IPC 纯数据。改动时越界会被
`app-does-not-reference-sdk` 与 `sdk-side-has-no-ui-dependencies` 拦下。

---

## 二、Mac 上第一次跑起来

### 1. 前置

```bash
dotnet --version     # 需要 .NET 11 SDK（global.json 钉 11.0.100，rollForward latestFeature）
python3 --version    # 只有改配色 token 时才需要
```

> **注意事项**：Homebrew 装的 SDK 在 `/usr/local/share/dotnet`，
> 默认可能不在 PATH 里。报 `command not found: dotnet` 时先
> `export PATH="/usr/local/share/dotnet:$PATH"`，或写进 `~/.zshrc`。
> 实测 10.0.403 可用（`rollForward: latestFeature` 覆盖 10.0.4xx）。

### 2. 构建与自检

```bash
cd <repo>
scripts/rebuild.sh DougongDesktop.slnx Release
scripts/all-checks.sh
```

**期望**：`ALL CHECKS PASS`，架构守卫 93 条 + 无头 UI 73 条（两者正向/反证都对齐）。

`all-checks.sh` 做两件事——正向跑一遍，再用 `--break=<slug>` 逐条破坏，
确认**每条检查真的会红**。反证不生效会被判 FAIL（"检查抓不到真违规"）。

### 3. 跑起来看界面

```bash
src/DougongDesktop.App/bin/Release/net11.0/DougongDesktop.App
```

无 provider 时用自检数据看渲染：

```bash
DOUGONG_UI_SELFTEST=1 src/DougongDesktop.App/bin/Release/net11.0/DougongDesktop.App
```

### 4. 环境变量一览（自检开关）

| 变量 | 作用 |
|---|---|
| `DOUGONG_UI_SELFTEST=1` | 灌入 13 条样本消息（含审批、流式、超长工具输出） |
| `DOUGONG_UI_APPROVAL=1` | 走真实 `ShowApproval` 路径，验证输入区待决锁 |
| `DOUGONG_UI_QUESTION=1` | 走真实 `ShowUserQuestion` 路径，验证附着式多题提问卡片与草稿（P8d D2） |
| `DOUGONG_UI_GOAL=1` | 在输入区顶部注入示例会话目标，验证目标上下文条带（P8d D6） |
| `DOUGONG_UI_JOBS=1` | 注入示例后台任务与流式输出，验证可展开后台任务托盘（P8d D5） |
| `DOUGONG_UI_SKILL=1` | 注入示例 Skill 斜杠命令与 Skill 调用卡片（P8d D7） |
| `DOUGONG_UI_DELIVERABLE=1` | 注入示例回合交付物与行级 diff（P8d D3） |
| `DOUGONG_UI_PAGINATION=1` | 注入 16 轮分页历史，验证顶部「加载更早」按钮、锚点补偿与 M13 未加载刻度（P8g M14） |
| `DOUGONG_UI_STRESS=N` | 灌 N 条，验证虚拟化（1000 条只建少量容器） |
| `DOUGONG_UI_NAV=1` | 驱动目录导航：根 → `src/` → 回退，验证累加与复位 |
| `DOUGONG_UI_RUNNING=1\|2` | `1` 只看运行状态行；`2` 走完整流程（起→停→标已停止） |
| `DOUGONG_UI_SCROLL=end` | 滚到底再 dump（验证贴底与尾部条目） |
| `DOUGONG_UI_TOOLFIRST=1` | **把工具条目前置**，强制它们进视口——验证工具卡构建路径 |
| `DOUGONG_UI_PROBE=1` | 打开**组件探针窗口**（不启动主界面）。单独验某个 Arc 控件，绕开虚拟化 |
| `DOUGONG_UI_SETTINGS=1` | 启动时直接切到设置面板（省得手动点侧栏） |
| `DOUGONG_UI_PLUGINS_PAGE=1` | 启动时直接切到插件管理面板（P8e E1） |
| `DOUGONG_UI_MARKETPLACE=1` | 启动时直接切到插件市场分区并注入示例索引结果（P8e E2/E3） |
| `DOUGONG_SETTINGS_SECTION=N` | 设置页默认选中第 N 个分区（0=提供商 1=权限 2=外观 3=诊断） |
| `DOUGONG_UI_TERMINAL=1` | 启动时切到右栏终端 tab，并灌一段带转义序列的内容 |
| `DOUGONG_UI_BROWSER=1\|<url>` | 启动时切到右栏内置浏览器 tab（传网址时自动校验并导航，P8f F5） |
| `DOUGONG_UI_TRAJECTORY=1` | 启动时切到右栏轨迹 tab（配合 `DOUGONG_UI_SELFTEST=1` 可无 provider 验收） |
| `DOUGONG_UI_DOCK=1` | 右栏改用 Arc 的 `DockLayout`（分裂标签树，P8e E4）而非平铺 `Tabs` |

**输出全在 stderr**。诊断行带 `OK` 或 `（**…**）` 标记，扫一眼就知道哪项坏了。

---

## 三、Mac 适配——Windows 侧已改掉的三处

这三处是切到 Mac 之前**为跨平台专门修的**（Mac 上实测确认有效）。
Mac 上又新发现的三处见 §4.2 之后的"四之二"节。

### 1. 脚本里的 `tasklist` / `taskkill`

`scripts/rebuild.sh` 与 `scripts/all-checks.sh` 原来只用 Windows 命令杀进程。
Mac 上 `tasklist` 不存在 → 条件静默为假 → **进程杀不掉、DLL 被占用** →
构建报错但脚本继续跑，看到旧产物。现已按 `uname -s` 分支：Windows 走
`tasklist/taskkill`，其他走 `pkill -f`。

### 2. 写死的 Windows 字体

4 处写的是 `"Geist Mono, Consolas, monospace"`。Windows 上 Geist 先命中所以看不出问题；
macOS 上没有 Consolas，**静默回退到系统 monospace**——字形变、行宽变，
等宽对齐的键值预览会错位。

已收成 `DshTheme.MonoFont`（`fonts:GeistMono, Geist Mono, Menlo, monospace`）。
`WithArcFonts()` 在 `Program.cs` 里已注册内嵌 Geist Mono，随包分发，三平台一致。
新增检查 `ui-fonts-work-on-macos` 钉住这条（拦 Consolas / Segoe UI / 微软雅黑 / Cascadia）。

### 3. 引擎可执行文件名

`IEngineLocator.cs:131` 已按 `OperatingSystem.IsWindows()` 补 `.exe`，**这处原本就对**。

---

## 四、Mac 验证结果（2026-11-05 已实测，结论取代原"待验证"清单）

**已跑通**：Release 构建 0 警告 0 错误，**127 条检查全绿**。
下面逐条记录实测结论。

### 4.1 窗口装饰 —— 已修（原"风险最高"）

`MainWindow.cs:79-80` 仍开 `ExtendClientAreaToDecorationsHint = true`。
**macOS 上红绿灯确实叠在自绘内容上**，位置由系统决定——不分支就会压住左侧
「收起侧栏」图标（下图的分支修掉的正是这个）。

已按平台分支修掉（`AppShell.BuildTitlebar`）：

| | Windows | macOS |
|---|---|---|
| 左侧内边距 | 8px | **80px**（`Columns.MacTrafficLightInset`） |
| 自绘 —/□/✕ | 有 | **无**（系统红绿灯已提供） |

自检实测：`标题栏按钮` 从 **6 个降到 3 个**（剩下的 3 个是「收起侧栏 / 应用 / 编辑」，不是窗口按钮）。
新增检查 `titlebar-branches-for-macos` 钉住这条，反证已验证能变红。

**视觉已确认**（2026-11-06 截图复核）：红绿灯在最左，与「收起侧栏」图标之间
有肉眼可见的空隙，图标未被压住；标题栏右侧干净，没有残留的自绘 —/□/✕。
80px 这个估算是够用的。

> 若日后再改标题栏布局：单独截 `screencapture -x` 复核一次。
> 控件树只能证明分支生效，证明不了"没被压住"——这次的结论来自像素，不是控件树。

### 4.2 毛玻璃 —— 比预期好，没有降级

```
[shell] 毛玻璃 请求=AcrylicBlur/Blur/None 实际=AcrylicBlur（生效）
```

**HANDOFF 原来预测"很可能降级为 None"，实测没有。** macOS 上 Avalonia 原生支持
AcrylicBlur，配色不需要按不透明底重调。

### 4.3 滚动条外观 —— 仍属已知偏差

未改动。macOS 默认浮层式滚动条与 dsh 的常驻 5px 细条不同。
这是**超出预期外的偏差**，不影响功能。

### 4.4 DumpLayout 会输出两组数据，这是预期


窗口宽度不变（1280），但自检期间 `DumpLayout` 被调用两次，**右栏状态不同**：

```
[shell] 窗口 1280 x 820
[shell] Conversation.Scroll  1000.0 x 354.0   ← 第一次：右栏还没展开
...
[shell] 窗口 1280 x 820
[shell] Conversation.Scroll   424.0 x 354.0   ← 第二次：右栏展开后中区被压窄
```

**第二次才是最终状态**。第一次在 `ConnectEngineAsync` 之前，
布局尚未就绪，所以带 `（布局未完成，不判定）` 的条目是正常的，不是 bug。

判断布局有没有问题，只看**第二次** dump。

---

## 四之二、Mac 上发现并修掉的三个问题
这三处都是 **Windows 上不可能发现**的（要么没暴露，要么行为不同）。

### 1. 脚本没有可执行位（macOS 直接跑不了）

`scripts/*.sh` 在 git 里是 `100644`。Windows 上用 `bash script.sh` 调用所以看不出来，
Mac 上直接 `./scripts/rebuild.sh` 就是 `permission denied`。

已 `git update-index --chmod=+x` 改成 `100755`（三个脚本都改了）。

### 2. `.py` 工作区是 CRLF（仓库里是 LF）

`.gitattributes` 已规定 `*.py eol=lf`，但 Windows 检出留下的工作区文件是 CRLF。
`python3` 会因为 shebang 后的 `\r` 报错。已重新检出修正。

### 3. `all-checks.sh` 的反证清单漏了 4 条检查

**这是本轮最值得记的一条**：正向 82 条全 PASS、脚本打印 `ALL CHECKS PASS`，
但反证区只跑了 78 条。漏掉的 4 条（`settings-store-is-swappable`、
`platform-calls-stay-in-adapters`、`run-clock-excludes-failure`、
`run-clock-counts-waiting`）**从未被证明能变红**。

按 §8.4 的道理，等于这 4 条从没被验证过。已补上，并加了一道自保：
正向输出里的每一条 slug 都必须出现在反证清单里，否则脚本 exit 1。
自保已验证——故意删一条清单项，脚本报
`FAIL（以下检查没有反证： sdk-files-stay-contained ）` 并返回 1。

### 另外：两条会误导人的诊断已修

- `ResizablePanel 数量 0（期望 3）` —— 三栏早就改成 Grid + 像素求解
  （`AppShell.cs:287`），"期望 3"是**过时断言**，会让人以为布局退化了。
  改成 `（预期 0：三栏是 Grid+像素求解）`。
- `ToolCall 0 张` —— **0 张不等于坏了**。消息流的视口只有 353px，
  排在中间的工具卡本来就进不了视口，虚拟化不构建它。
  实测：前置工具条目后 5 张全部渲染，Input/Duration/Summary 都对。
  诊断已补上数据侧条数与提示。新增 `DOUGONG_UI_TOOLFIRST=1` 走这条验证路径。

---

## 五、当前进度

### 总览（166 条检查全绿）

| 阶段 | 状态 |
|---|---|
| P0–P7 | ✅ 完成（含五次复检修正） |
| P8a 布局骨架 | ✅ 11/13（1 项等上游，1 项明确不做，待办清零） |
| P8b 会话与输入 | ✅ 5/6（引用来源无数据） |
| **P8g 中区会话域** | 🟡 **16 ✅ / 1 🟡 / 0 ⬜ / 6 ➖**（97%，`⬜` 清零） |
| P8c 设置域 | ✅ 6 ✅ / 1 ⏳ / 1 ➖ |
| P8d 会话增强 | ✅ 7/7（100%） |
| P8e 插件体系 | 🟡 7 ✅ / 1 🟡 / 0 ⬜（94%，`⬜` 清零） |
| P8f 终端与浏览器 | ✅ 5/5（100%） |

**总体完成度 98%**（57✅ / 2🟡 / **0⬜**，不含 ⏳ 与 ➖，全仓 `⬜` 清零）。

详见 `docs/dsh-parity-progress.md`（状态清单）与
`docs/dsh-parity-spec.md`（规格，含 §7.5 中区会话域全部出处行号）。

### P8g 中区明细

**不在这里重复**。逐项状态、难度、卡点全部维护在
`docs/dsh-parity-progress.md` §P8g——那份是可勾选的清单，
这里再抄一份只会漂移（本轮就漂了：M11 转 ✅ 后两边数字对不上过）。

现在只记一条容易误解的：

> **M22 消息级虚拟化：dsh 没有，我们有。** dsh 的消息流是全量 `map`
> （`ChatFlow.tsx:52-63`），我们用了 `VirtualizingStackPanel`——这是**超出**而非欠缺。
> 不拆，但诊断口径必须按"可见容器"算，不能按总条目算
> （这条踩过两次：反馈条数量、用户气泡数量）。

---

## 六、下一步建议

**推荐顺序**：转 P8c 设置域。M12 已经做完（见下）。

### M12 已结案：Arc 自身足够，没有写一行实现

2026-11-06 用探针窗口（`DOUGONG_UI_PROBE=1`）实测：`Markdown` 的
`DefaultServices` 渲染 fence 时已经给出 **`csharp` 语言标签、语法高亮、
复制按钮、自动换行开关、12 行折叠**——M12 要的三件事全在，
既不需要 `CodeBlock` 也不需要包装。

**踩的坑值得记**：从产品界面根本看不到代码块。消息流虚拟化 + 视口 353px，
带代码的那条永远在视口外，所以 `CodeBlock 0 个` 既可能是"没渲染"
也可能是"视口外"——和 `ToolCall 0 张` 完全相同。最后是把控件单独摆进
探针窗口、截图才定论的。

新增检查 `markdown-codeblock-uses-arc-defaults` 守住两件事：
助手正文必须直接 `new Markdown()`（自己接管会让语言标签/复制按钮消失）、
不许覆写 `Services`（漏掉 `MarkdownHighlightPlugin` 会让高亮静默变纯文本）。

### 两个组件可替换自建实现

2026-11-06 重扫组件时发现的，都属"旧结论说没有、其实有"：

| 自建的东西 | 可换成的 Arc 组件 | 差异 |
|---|---|---|
| `FeedbackBar`（赞/踩） | **`FeedbackActions`**（Special，public） | **2026-11-27 已替换**：`FeedbackBar` 改由 `FeedbackActions` 驱动，`Leading` 嵌 `CopyButton`、`Trailing` 放时间戳，带原因 chips / 备注 / 致谢 / 失败重试 |
| `RunClock`（计时） | 无。`AgentStatusRunClock` 是 **internal**，外部写不出来 | 自建是对的，保持现状 |

> 换 `FeedbackActions` 前先确认它的 `Leading`/`Trailing` 插槽够不够嵌我们现有的
> 复制按钮与时间戳——它设计成"给自有消息行用"，应该对得上，但没实测过。

### 已关闭的待办

- ~~人眼看红绿灯位置~~ —— **2026-11-06 截图确认**：红绿灯与「收起侧栏」图标
  之间有明显空隙，未被压住；右侧无残留自绘按钮。80px 够用。
- 滚动条（§4.3）：**未处理**，解法已明确——`Arc.ScrollArea` 自带细悬浮滚动条
  + 边缘渐隐，正对上 dsh 的常驻细条。已记为 P8a 的 A13（⬜），不在"待办建议"里重复。


---

## 七、Mac 上需要重新准备的外部资源

Windows 上这两个路径是本地拷贝，**Mac 上要重新 clone**：

```bash
# dsh 源码（规格里所有行号出处都指向它，commit 必须对上 e8f7b93 / 0.2.2-rc.2）
git clone https://github.com/deepseek-ai/deepseek-harness dsh-src
cd deepseek-harness && git checkout e8f7b93

# Arc 源码（查组件是否存在、哪些是 internal 用）
git clone https://github.com/AIDotNet/TKCode.Arc arc-src
```

**这两个不是构建依赖**——只在"复核规格有没有写错"和"查 Arc 组件能不能用"时才需要。
构建只要 nuget.org 上的公开包。

---

## 八、几条踩过的坑（省时间用）

### 8.1 "编译通过"和"检查全绿"都证明不了功能能用

本项目多次出现：编译 0 错误、检查全绿，但功能是坏的。
典型例子——`DesktopProtocol.Json` 定义了却一处没用，桌面端特有消息
根本发不出去（模型目录一直空），只有读运行时日志才发现。

**所以每次都要跑一次真实应用看 stderr。**

### 8.2 定义了但没人用 —— 已出现 5 次

- `DenyAndStop` 是假的（只有 `Approved`/`Reason`，表达不了"还要停回合"）
- `PickFilesAsync` 反射查不到（internal），白写了 200 行 `IFilePicker`
- `FileSelected` 事件没有订阅者
- `SetContextItems` 没有调用者
- `_compensating` 有声明有读有重置，**从没有一处置 true**

新加事件/字段后，用 `grep` 确认**真的有触发点和订阅者**。

### 8.3 贴底逻辑改过四轮，四次都是运行时抓到的

①阈值 80（凭手感）→ ②改 25 但"跨阈值"判断被内容增长误伤（停在距底 572px）
→ ③改为比较"Offset 是否变小"→ ④手算 `_scroll.Offset` 静默失败，
改用 `ScrollToEnd()` 并在 Background/Loaded/Render 三个优先级各排一次。

**静态检查全程绿。** 涉及滚动、布局时序的问题只能靠运行时观察。

### 8.4 检查的反证必须真能变红

`chat-no-fake-streaming-caret` 第一版反证往源码尾部追加 `// ▍`，
被注释过滤跳过 → **反证不变红，等于这条检查从没被验证过**。
改成追加非注释代码后才正确变红。

写新检查时，先确认 `--break=<slug>` 真的失败。

### 8.5 误报比漏报更伤

诊断输出查 `TextBlock.IsVisible` 判断空状态 Hero 是否显示，
得到"13 条消息时 Hero 仍显示"的假警报——父容器隐藏后子元素
`IsVisible` 仍是 true。要用 `IsEffectivelyVisible`。

**一次误报会训练人忽略这条输出**，之后真问题也看不见了。

### 8.6 依赖与打包的三个坑（来自已归档的 bootstrap 文档）

1. **子工程不能放进 `dougong/` 子目录**。`Directory.Build.props` /
   `Directory.Packages.props` 沿目录向上查找，进子目录会继承 SDK 的
   `ManagePackageVersionsCentrally=true`，而 SDK 的中央版本文件只声明 4 个包，
   于是 Avalonia 一行行报 NU1008。**必须同级。**
2. **`Dougong.Cli` 是 `PackAsTool=true`**，包里只有 `tools/` 没有 `lib/`，
   `PackageReference` 引不到。要用组合能力就引 `Dougong.Hosting`。
3. **Arc 的发布节奏很快**（0.3.2 → 0.4.0 只隔一周，且 0.4.0 新增了整个
   PropertyGrid 组件族）。版本写死在 `Directory.Packages.props`，
   升级时按 §8.7 的流程走。

### 8.7 升 Arc 的验证流程（0.4.0 那次总结的）

"编译通过 + 检查全绿"不够——组件库升级可能只改视觉。实际要做的：

1. 按元数据**逐类型比对**新旧 DLL 的 `public` 顶层类型集合（增/删/改）。
   只看类型名就能发现"删了东西"，这是最便宜的第一道。
2. 跑 `all-checks.sh`（架构守卫 84 条含反证 + 无头 UI 5 条）。
3. **启动应用截图，与升级前的截图并排比**。0.4.0 那次就是靠这一步
   确认外观零差异的。
4. 单独验一遍风险最高的组件（那次是 `ToolCall`：用
   `DOUGONG_UI_TOOLFIRST=1` 前置工具条目，确认四种状态都渲染）。

> 本次结论：0.4.0 相对 0.3.2 **删除 0 个类型**，新增 25 个全属 `PropertyGrid` 一族
> （我们用不到），所以外观无变化。详见 `docs/dsh-parity-spec.md` §6.14。

---

## 九、文件地图

| 路径 | 作用 |
|---|---|
| `src/DougongDesktop.App/Shell/ConversationView.cs` | **中区主体**（1526 行），条目分派、滚动跟随、空状态 |
| `src/DougongDesktop.App/Shell/MessageActions.cs` | 用户消息时间 + 复制 |
| `src/DougongDesktop.App/Shell/RunStatusLine.cs` | "深度求索中" 状态行 |
| `src/DougongDesktop.App/Shell/FeedbackBar.cs` | 赞/踩 + 复制 + 时间（包装 Arc `FeedbackActions`） |
| `src/DougongDesktop.App/Shell/ApprovalCard.cs` | 审批四档 + 倒计时 |
| `src/DougongDesktop.App/Shell/Composer.cs` | 输入区（包装 Arc `AiComposer`） |
| `src/DougongDesktop.App/Shell/RightDock.cs` | 右栏 5 tab（含目录面包屑导航） |
| `src/DougongDesktop.App/Shell/DshTheme.cs` | dsh token 取色层 + `MonoFont` |
| `src/DougongDesktop.Ui.Core/Columns.cs` | **布局与中区常量唯一真源** |
| `src/DougongDesktop.App/Views/MainWindow.cs` | 装配根（1318 行），含 `DumpLayout` 诊断 |
| `tests/DougongDesktop.Architecture.Checks/ConversationChecks.cs` | 中区 9 条检查 |
| `docs/dsh-parity-spec.md` | 规格，§7.5 是中区全部出处 |
| `docs/dsh-parity-progress.md` | 状态清单（70 项，含维护记录） |

### 一条规矩

**任何硬编码数值都必须引用 `Columns.cs` / `ConversationMetrics`**，
否则改一次 dsh 规格就要满仓库找数字。颜色必须走 `DshTheme` / `DshTokens`
（`chat-colors-come-from-tokens` 会拦手调色，黑白灰叠加层除外）。

---

## 十、提交状态

**工作区干净，全部已推送。** 接手时 `git status --short` 应为空。

最近 5 个提交：

```
b70fec8 docs: 重新扫描 Arc 0.4.0 全量组件，纠正 4 条用不了的推荐
a00c727 chore(deps): TKCode.Arc 0.3.2-preview.2 → 0.4.0-preview.1
290d30e fix(mac): 脚本可执行位 + 反证清单补 4 条 + 标题栏平台分支
b142d43 feat(p8g): 中区会话域纳入 1:1 复刻范围（9 项）+ 跨平台适配
f96dab2 feat(p8b): 附件栏——Arc 自带完整链路，删掉多余的抽象
```

**当前状态**：166 条检查全绿，构建 0 警告 0 错误，
Arc `1.3.2-preview.6`，Avalonia `12.2.0`，SDK `0.2.0-alpha.1`。

## 2026-12-03 PowerContext 首版接入

插件的连接器页新增项目绑定表单与连接测试。Framework 使用 Dougong.Mcp 0.2.0-alpha.2 装配 Streamable HTTP 工具，仅导出带 scope_id 的项目记忆和交接操作。工作区、Scope 和令牌环境变量名随既有 MCP 配置持久化。新会话加载对应项目的连接快照，远端调用保留审批与工作区独占语义。

新增 tests/DougongDesktop.PowerContext.Checks，15 项检查覆盖真实本机 MCP 协议交互、Scope 隔离、拒绝写审批和表单交互。使用与联调步骤见 docs/powercontext.md。真实服务尚待用户提供地址与 Scope ID。

构建时修正了原工作区中的 SDK API 不匹配，包括会话搜索字段、聊天导入的 CommitAsync 格式和自动审查的未知权限判定，并补齐原 UI 代码的编译项。架构预算从 8 增到 9，以容纳 Framework 的 PowerContext 适配文件；反馈栏检查适配原有朗读按钮容器。

## 2026-12-03 项目决策记忆

设置的通用分区新增项目决策管理，支持来源引用、原文摘录、修订历史、筛选、审核候选与停用。新会话注册 project_memory_search/read/propose，模型提议保持 Candidate，人工审核后生效。

用户明确批准 SDK 与桌面端依赖统一到 0.2.0-alpha.3。`.3` 已发布，桌面端已从 nuget.org 恢复验证；当前任务交接工作版本为 `.4`，通过本地 NuGet 包验证，尚待发布。Framework 的 SDK 引用文件预算为 10，新增 ProjectDecisionService 负责存储生命周期和 IPC 数据投影。

本轮完整 scripts/all-checks.sh 通过，包括 93 项架构检查、84 项 UI 检查、15 项 PowerContext 检查、13 项项目记忆检查及脚本的全部反例。新增项目记忆检查覆盖真实 UI → IPC → Framework → SDK 的保存、修订、来源查看、停用、候选审核与重启流程。已有工作区改动与本轮新增内容均保留待审。

## 2026-12-04 结构化任务交接

用户已批准 SDK 源码及桌面端四项依赖统一到 `0.2.0-alpha.4`；API 基线保持原值。本轮未发布 NuGet、未提交工作区中的既有或新增改动。SDK 正式版本本地包在同组 dougong/artifacts/task-handoff；发布前恢复命令见 docs/task-handoff.md。

设置 → 通用设置新增任务交接入口。Framework 的 TaskHandoffService 从真实会话日志生成草稿，核验历史通过/失败证据，绑定精确决策修订并保存确认版本。接续前核对 Git、文件摘要、决策及历史检查来源；复核凭据变化时拒绝旧确认，差异与待核实事项必须明确确认。新会话使用独立 ID、仅以交接作为首条输入，继续正常工具/审批流程。请求重放使用稳定会话 ID，首条输入写入会话元数据以便中断恢复。

IPC 增加 handoff/command 和 handoff/result，SessionOpenedEvent 可携带新会话的交接输入。App 不直接依赖 SDK。SDK 文件预算为 11，新增 Framework 适配文件；SessionComposer 补齐文件工具派发所需 WorkspacePathGuard。界面沿用 Arc Textarea/Button/Switch 和间距令牌。

`.4` 完整 scripts/all-checks.sh 通过：93 项架构检查、84 项无头 UI 检查、15 项 PowerContext、13 项项目记忆、21 项任务交接，以及脚本全部反例。构建 0 警告、0 错误。任务交接检查覆盖 UI/真实 IPC 序列化/Framework/SDK、伪造历史成功拒绝、草稿限制、跨项目隔离、文件变化令旧确认失效、决策停用、来源丢失、重放 ID、首条输入持久化、连接失败重试及重启后精确读取。界面已渲染并检查，预览在 /tmp/dougong-task-handoff-preview.png。SDK 另有真实 LoopAgentRuntime 新会话读取目标文件的确定性检查。本轮未调用在线模型验证实际任务执行。

### `.4` 发布后核验（2026-12-04）

用户已发布 SDK `0.2.0-alpha.4`。使用全新临时包缓存及 HTTP 缓存、清除其他包源与回退目录后，仅从 nuget.org 恢复完整 solution，SDK 包元数据来源确认是公开源。随后 Release 构建通过（0 警告、0 错误），任务交接 21 项与项目决策记忆 13 项回归均通过。无需再添加本地 SDK 包源；Directory.Packages.props、docs/task-handoff.md 和项目记忆文档已更新发布状态。未修改版本号、API 基线或提交工作区改动。

## 2026-12-04 按任务自动上下文（本地集成）

实现及用法见 `docs/task-context.md`。每轮在 SDK Loop 临时 user 钩子真实注入自动有效决策和显式确认的交接，保留原输入与正常工具/审批；正文/复核不进入日志或摘要，元数据仅保存关联/排除/预算。Context Tab 增量显示精确来源/修订/预算/省略，可预览、排除和从交接列表显式关联。切换会话/项目立即清除旧显示，晚到旧事件不能覆盖；取消/失败不回退复用旧资料。

正式 `.4` pin 未改；新 API 需本地预览，运行 `bash scripts/check-task-context-local.sh`。该脚本打包 `.5-local.1` 到独立feed，排除所有旧Dougong缓存包，只复用第三方包归档，使用全新NuGet缓存恢复和构建整个solution，并执行上下文36项、交接21项、记忆13项；全部退出0，构建0警告0错误。新检查还验证真实Loop/日志/工具审批/压缩与IPC，浅深主题两种accent已渲染检查。SDK pack包含ApiCompat，正式版本/基线选择仍由用户授权。

云端因模型配置503及会话停止未完成独立验收，不得宣称云端通过；本机日志 `/tmp/dougong-task-context-final-check.log`，原生UI截图 `/tmp/dougong-task-context-preview.png`，SDK源码转运包 `/tmp/dougong-task-context-sdk-transfer.json`。尚未提交、push或发布。

### 上下文审查修复：请求/回合关联与配置原子性

`TaskContextPanel` 现在只接受当前 pending request ID 的预览，以及当前运行 turn ID/递增序号的资料事件。BeginTurn 清除预览关联，同会话 SetSession 也建立新视图生命周期；迟到预览在准备窗口、assembling、used 后均被拒绝。transport 失败也按 request ID 关联。MainWindow 从运行会话快照恢复当前 turn 关联。

`TaskContextSession.ConfigureAsync` 用拟议策略组装预览，成功且未取消/未被新回合或后续配置取代后才原子提交。`ConfigurationApplied` 明确预览是否应用；失败/取消不改策略。运行资料失败/取消保留有效策略元数据并标记本轮无上下文；失效回合不会覆盖新回合 Latest 或返回旧 bundle。

完整 solution Release 构建退出0，新增上下文检查现为46/46（包含真实SessionRuntime+Loop→UI的扣住预览响应/新回合used/迟到响应时序）；日志 `/tmp/dougong-task-context-review-fix.log`。SDK组装器未改，云端验收SHA继续为 `198f499426b747317f238a486982ce9acbadfdfb7f7a577452fe31e007263fd6`，无需重传SDK源码或重启云端。


## 2026-12-07 继续验收收尾

旧Cloud设备映射失效后，协调者通过新workspace入口恢复同源独立验收（task_148_0924 / session074fdb5…）。Assembler锁定SHA198f4994…263fd6，公开Agent`.4`依赖编译，21/21通过；破坏优先级与原子省略的两个mutation编译成功后分别检出5、2项失败，恢复原源又21/21通过。此前“Cloud未通过”的记录已被取代；详见同组SDK docs/task-context-cloud-verification.json。

接续预算边界已修复：BuildResumePlan在创建前预检完整必需资料，Host创建/空会话重放安装RequireHandoffs策略，真实Loop每次重查；超预算/不可用时拒绝启动，不把泛化短请求单独交给模型。失败创建释放runtime，稳定ID重放仍先验证，已执行首轮的重放不自动提交。只保存关联/排除/预算/必需标志，不缓存正文。SessionComposer增加独立日志路径构造重载供独立宿主/检查使用，不碰默认用户数据。

全新`.5-local.2`缓存/包源，solution Release构建0警告/0错误；上下文49/49、交接27/27、记忆13/13通过。新增Host处理函数/实际IPC序列化/脚本模型验证预算拒绝、空会话修复、模型实际收到交接及首轮不重复提交。测试与实际feed的Agent DLL SHA一致7c1f120e4e17855e86d4c379f6c84da14c5f88a9260d5b8c18a7a29c3a13ed00。日志/tmp/dg-context-resume-final-{build,context,handoff,memory}.log。为避免Avalonia共享编译产物锁，预览脚本串行构建并禁用build servers，显式固定RestorePackagesPath；默认预览身份更新为local.2，防止global旧local.1假命中。

TaskContext检查已加入全量脚本。正式版本号/公开依赖/API基线未擅自改，已按SDK HANDOFF规则询问是否升`.5`。未提交、push或发布。

补充检查：当前工作区架构94项、无头UI85项正向通过；TaskContextSession集中承接SDK组装，Framework SDK文件预算经复审从11到12，预算反证正确变红。原工作区实验性插件新增两条检查的反证也已补入脚本并验证变红，避免全量脚本漏项。交接review-token反证命中唯一预期失败。全量脚本已纳入上下文49项；本轮未重复跑旧版本所有反例。


## 2026-12-07 移除外接项目记忆后升级 `.5`

用户明确要求先移除外接 PowerContext，再升级。已移除专用面板/Workspace与Scope配置、连接测试IPC、HTTP Scope校验、远端工具接线/释放、专用测试工程及说明文档；Framework不再直接引用Dougong.Mcp。通用MCP配置CRUD、本地决策记忆/交接/上下文保留。配置读取只识别旧integration标记做过滤，不改写文件，也不把旧记录转成启用的通用服务；下次保存通用配置清除旧条目。新增5项迁移/通用表单回归，通过后才升级SDK与桌面依赖声明到`.5`，API基线未动。

SDK `.5` 本地完整包在同组 dougong/artifacts/task-context-release，共8包，尚未发布。桌面端直接使用Agent/Ai/Hosting `.5`；原Mcp直接依赖随外接适配器移除，SDK的通用Mcp包仍保留。恢复与开发命令见docs/task-context.md，集成脚本默认读取SDK源码Version，预览覆盖只在显式指定时使用。

正式`.5`从独立task-context-desktop-cache恢复，Release构建0警告/0错误，迁移后上下文54项、交接27项、记忆13项正向通过。Framework SDK引用预算随移除适配器从12收回11。全量反例已全部按预期变红，脚本最终ALL CHECKS PASS；脚本以STOP_RUNNING_APPS=0运行，保留已有AgentHost进程，不因验证升级而中断用户实例。未提交、push或发布。


最终验证日志：/tmp/dg-alpha5-desktop-all.log，273项正向（上下文54、交接27、记忆13、架构94、UI85）与148项反例全部通过。产品源码中专用PowerContext类型/连接测试IPC均不存在，仅配置迁移读取器保留旧标记识别；普通MCP表单/配置保存有独立回归。正式恢复依赖图中Agent/Ai/Hosting/Kernel/HostProtocol均`.5`，无Dougong.Mcp/ModelContextProtocol客户端包。实际桌面运行的Agent DLL与正式`.5`本地包逐字节一致。既有运行中的引擎进程未中断，重新启动应用后加载新版本。
