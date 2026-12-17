# Dougong Desktop 渐进迁移到 AwAUI

本轮以提交 `6653359` 为盘点基线，使用 NuGet 的 AwAUI 0.2.20 和 AwA.Arc 0.1.11。AwA.Arc 的包名前缀是 `AwAUI.Arc`，C# 命名空间是 `AwA.Arc`。

参考 [AwAUI 编码规则](https://awaui.com/llms/rules.txt)、[Avalonia 迁移手册](https://awaui.com/llms/migration.txt)和 [TKCode.Arc → AwA.Arc 控件与设计令牌迁移对照指南](https://github.com/AwAUI/AwA.Arc/blob/main/docs/migration-from-tkcode-arc.md)。

入口、弹窗、快捷键与 IPC 差异见[会话工作台功能差异清单](awaui-parity.md)。

## Phase 0 · 盘点与组件栈

| 盘点项 | 当前实现 | 迁移安排 |
| --- | --- | --- |
| `.axaml` | 只有 [App.axaml](../src/DougongDesktop.App/App.axaml) 和 [ArcProbeWindow.axaml](../src/DougongDesktop.App/Views/ArcProbeWindow.axaml)。业务页面以 C# 构建 | [AwAApplication](../src/DougongDesktop.AwA/AwAApplication.cs) 对应新的应用启动和生命周期，[ArcProbePage.awaui](../src/DougongDesktop.AwA/ArcProbePage.awaui) 覆盖探针的基础控件、Markdown、表格、四个 Agent 控件和主题。首个实际业务切片选择本轮参考资料 |
| 自定义控件 | `DougongDesktop.App` 有 31 个显式派生自 `UserControl` 的类型，另有窗口、`NativeControlHost` 和自绘控件。所用控件还包括用工厂组装的 Sidebar、标签页和弹层 | 先迁任务上下文、项目决策、交接和设置表单。再迁对话、输入器及其批准卡和状态组件，最后迁 Dock、终端、文件预览、浏览器和插件界面承载 |
| 绑定与转换 | 产品源码中未发现 `IValueConverter` 或 `IMultiValueConverter` 实现。原任务上下文表单使用字符串绑定，`AppShellViewModel.ActivePanel` 是 Avalonia 属性，`Composer` 读取旧控件的 `PART_*` | 将表单、选中项和请求状态抽为纯 C# ViewModel，用带 getter/setter 的 `ObservableStateAdapter.For` 接入。将 `PART_*` 改成 AwA.Arc 的公开插槽、参数和事件。格式化和状态文案继续用强类型投影 |
| `TopLevel` 与平台调用 | 14 处显式 `TopLevel.GetTopLevel`。涉及会话、终端、轨迹、插件和详情弹层的剪贴板，输入器与文档预览的存储选择，弹层焦点和工作区选择器挂载判断。主窗还直接使用 `Clipboard`、`StorageProvider`、通知和外部程序启动 | 剪贴板走 `Root?.Input.Clipboard`，文件选择走 `Root?.StorageProvider`，URI/文件打开走 `Root?.Launcher`。焦点走 FocusScope 和 Root 焦点管理，通知走平台服务。对显式选择第三方编辑器的行为保留桌面适配器 |
| 原生宿主和扩展 | `NativeWebViewHost`、`PtySession`、`TerminalPanel`、`DocumentPreviewPanel`、`RightDock`、`IDesktopUiExtension` 与 `SlotRegistry` | WebView 评估 `AwAUI.WebView` 的导航、叠层和生命周期。终端将现有 PTY 接到 AwA.Arc `ITerminalBackend`，验证工作区隔离与退出回收。Dock 和文件预览分别验证布局持久化与编辑器性能。插件 UI 需要新的宿主契约与兼容策略，因为旧插件的模板签名包含 Avalonia 控件 |

产品有 AI 对话、工具运行、命令面板和工作区等场景。若按手册只在 Fluent 与 Shadcn 中选择，优先采用 Shadcn 的组合方式。Fluent 的优势在于经典桌面表单与 DataGrid/TreeDataGrid，本仓库未发现后两者的使用。按本次指定的生态，实际组件栈选 **AwA.Arc**，由其 Primitives、Tables、Markdown 和 Special.Ai 提供当前切片的组件与主题，禁用标记编译器内置组件命名空间，避免同名 `Button` 等组件解析到另一套库。

后续包按功能引入。对话优先评估 `AwAUI.Arc.Chat`、`AwAUI.Arc.Markdown` 和 `AwAUI.Arc.Blocks.Ai`，外壳评估 `AwAUI.Arc.Blocks.App` 与 `AwAUI.Arc.Dock`，工作区工具评估 `AwAUI.Arc.Terminal` 与 `AwAUI.Arc.Editor.Controls`。会话和 Dock 已通过无头检查并切为默认入口。

## Phase 1 · 宿主和共享边界

| 工程 | 职责 |
| --- | --- |
| `DougongDesktop.Ipc` | 保留现有命令、事件、快照和线上协议 |
| `DougongDesktop.Framework`、`DougongDesktop.AgentHost` | 继续提供业务规则、会话运行时及服务端 |
| `DougongDesktop.Presentation` | 共享会话、任务、导航、阅读位置、工作详情和轨迹投影，只依赖 IPC 和 .NET |
| `DougongDesktop.Client` | 自旧 App 提取引擎客户端与端点发现。宿主注入通知调度器。桌面文件端点与进程启动仍由 `IEngineLocator` 的实现负责 |
| `DougongDesktop.AwA` | 共享页面、AwA.Arc 注册和 CSS，处理两种应用生命周期 |
| `DougongDesktop.AwA.Desktop` | `AwAppBuilder`、桌面后端、渲染器、F12 DevTools 和业务切片的 IPC 接线 |
| `DougongDesktop.App`、`DougongDesktop.Ui.Core` | 兼容桌面入口和 Avalonia 插件契约。后续逐步移出无 UI 依赖的投影，槽位、视觉模板及运行时插件激活随新宿主迁移 |

## Phase 2 · CSS 与布局

[styles/tokens.css](../src/DougongDesktop.AwA/Styles/tokens.css) 将现有 DSH 语义色转成 `--dg-background`、`--dg-surface`、`--dg-foreground`、`--dg-muted` 和 `--dg-border`。页面 CSS 以组件为作用域。系统、浅色、深色三种模式由 AwA.Arc 主题附加到根元素，并监听 AwAUI 的系统外观服务。后续将强调色、间距与字体映射到 AwA.Arc token，逐个迁移旧弹层、焦点与窗口装饰行为。

## Phase 3 · 首个业务切片

[TaskContextPage.awaui](../src/DougongDesktop.AwA/TaskContextPage.awaui) 移植了原来用 C# 实现的「本轮参考资料」，包括预览、显式交接、资料来源、预算、排除项和错误状态。旧右栏与 AwAUI 页面共用 [TaskContextViewModel](../src/DougongDesktop.Presentation/TaskContextViewModel.cs)。ViewModel 继续校验请求 ID、会话、工作区与回合顺序。AwAUI 以强类型适配器双向读写表单，并在组件卸载时释放订阅。

默认入口为 `DougongDesktop.AwA.Desktop`。无参数打开会话工作台，初始目录取 `DOUGONG_WORKSPACE` 或当前目录。使用 AwA.Arc ChatComposer 发送消息，支持流式 Markdown、停止、审批与提问。右侧 DockLayout 提供文件、改动、计划、参考资料、终端、浏览器。按会话恢复 Dock 布局，按工作区和启动目录复用终端。

### 会话输入与消息操作

[输入工具栏](../src/DougongDesktop.AwA/ComposerTools.awaui)与设置页共享引擎配置。模型列表只展示已保存且可用、自定义、环境变量就绪或当前已配置的服务商，按服务商和模型 ID 区分同名模型。推理强度按模型能力列出，选“默认”可清除覆盖值。模型、推理强度和权限属于全局配置，权限切换需要再次确认。选中状态取自引擎回复。

- 输入 `/` 可补全当前工作区中允许手动触发的技能，也可通过“技能”插入后补充参数。仅限用户触发的技能保留 `UserSkill` 和原始指令。技能调用卡片可展开查看参数与结果。
- “目标”面板可创建、编辑、暂停、继续、完成和清除目标。清除需要再次确认。会话上方显示目标阶段、轮次和阻塞原因。
- 助手消息结束后可以评价、填写负面反馈原因或撤销评分。引擎将这些事件写入本地诊断日志，撤销会追加一条事件。客户端以 IPC 发送完成为反馈状态依据。
- 在插件管理中开启“思考过程机器翻译”后，展开已结束的推理即可按需翻译成简体中文。翻译服务可能使用当前模型。原文保留，失败可重试。切换会话和更新原文均会隔离旧回复。

[无头验证](../tests/DougongDesktop.AwA.Headless.Checks/Program.cs)使用真实 AwAUI 控件和模拟 IPC 回复，覆盖上述操作、迟到响应、失败与重试，不需要模型密钥。

### 设置和插件管理

工作台左下角的两个入口打开 [ManagementPage](../src/DougongDesktop.AwA/ManagementPage.cs)，保留原会话和 Dock。管理页用 AwA.Arc 的 Card、Button、Input、Textarea 和 Switch 构建，按请求 ID 接收引擎回复。切换分区后忽略上一分区的迟到回复。

- [设置](../src/DougongDesktop.AwA/ManagementPage.Settings.cs)支持提供商档案、模型获取、外观、全局权限、智能体预设和记忆。主题与减少动态效果写入现有 `ui.json`，保留其他字段。提供商密钥留空时保留已存值，清除需要确认。
- [插件管理](../src/DougongDesktop.AwA/ManagementPage.Plugins.cs)支持 DSH 清单、诊断、索引搜索、安装前检查、安装、更新、启停、卸载、内置配置、实验开关与 MCP 连接器。
- [NuGet 原生包](../src/DougongDesktop.AwA/ManagementPage.Packages.cs)支持市场搜索和本地包选择。两个宿主复用 `DougongDesktop.Packages`。两个宿主通过 `IPackageActivation` 分别接入 AwAUI 和 Avalonia 扩展加载与回滚。

### 窗口与分栏布局

主工作台关闭时将普通窗口的位置、客户区尺寸和最大化状态写入 `ui.json`，沿用 `windowX`、`windowY`、`windowWidth`、`windowHeight` 和 `windowMaximized`。下次启动先校正到可见显示器的工作区，再恢复最大化。最小化状态不会作为启动状态。平台不允许程序定位窗口时保留已保存的坐标，由窗口管理器决定实际位置。组件验证页和独立参考资料窗口不写入工作台布局。

拖动会话区两侧的 AwA.Arc 分隔线，或聚焦分隔线后用左右方向键调整宽度。宽度按逻辑像素保存到 `sidebarWidth` 和 `rightbarWidth`。拖动结束后合并写入，关闭前仍有未保存的更改会立即写入。侧栏宽度为 264 至 420。右栏打开时优先给会话区保留 400，右栏不足 300 时暂时隐藏，窗口加宽后恢复。

点击 Dock 顶部的「最大化右栏」可使用剩余空间，最多占窗口宽度的 70%。点击「还原右栏」或收起再打开右栏可恢复原宽度。最大化右栏不会覆盖保存的分栏宽度，也不会改变系统窗口的最大化状态。

AwAUI.Headless 覆盖分隔线拖动、键盘调宽、布局重新挂载、窗口跨启动恢复、离屏坐标校正、最大化过渡和最小化退出。macOS 临时应用包验证了移动、调整大小、最大化后重启和还原。Windows 和 Linux 的原生窗口行为仍需实测。

### 侧栏导航与文件操作

- 右键置顶会话或取消置顶，沿用 `ui.json` 的 `pinnedSessionIds`。组内默认按更新时间倒序。最近工作区列表排除当前目录，切换前校验目录并保护未保存的编辑。
- 点击「单列表」循环切换按工作区分组、工作区树和单列表。沿用已有的 `sessionListMode`，没有设置时默认单列表。点击工作区折叠或展开，树模式包含子目录。搜索会临时切到单列表，支持工作区别名，清空后恢复折叠状态。
- 右键工作区名称或当前路径可重命名显示标题或确认从侧栏移除。移除会清除别名和最近列表中的对应项，会话归入「未分组」，保留子工作区、磁盘目录、会话记录和当前编辑。重新选择该目录即可恢复分组。
- 右键普通会话选择「上移会话」或「下移会话」自动开启手动排序。移动限于同组，跳过已置顶和已归档项，搜索时不可移动。点击排序按钮可切回最近更新，手动顺序保存在 `ui.json` 的 `manualSessionOrder`。
- 在搜索框按 Enter 搜索历史正文，按上下键聚焦匹配的未归档会话，Enter 打开，Esc 清空搜索。归档项保留恢复按钮。
- 文件行和预览页可把工作区相对路径追加为 `@路径`。右键菜单支持进入目录、预览、复制相对路径和引用。引用消息时最多取 240 个 UTF-16 代码单元，保留换行，已有输入和附件不变。
- 点击会话标题旁的「交付文件」进入改动列表，列表和差异页均可预览未删除文件。编辑未保存时禁止跳转覆盖草稿。点击「返回文件列表」后，可继续编辑或确认放弃。文件和内容必须与确认时一致。
- 内置菜单和插件菜单共用注册表。切换或卸载插件后，内置项仍可使用。会话右键支持复制 ID、置顶和取消置顶，以及对任意未归档会话重命名、分叉和归档。
- 重命名其他会话时，在弹窗中修改标题，收到引擎返回的列表后再显示新名称。归档其他会话可撤销，当前会话和草稿保持不变。分叉直接使用所选会话的 ID，收到匹配的打开回执后切到新分支所在的工作区。

### 会话轨迹与快捷操作

会话标题下点击「轨迹」，或在命令面板搜索「查看会话轨迹」。任务中心也提供相同入口。新旧宿主共享 [TrajectorySessionStore](../src/DougongDesktop.Ui.Core/TrajectoryProjection.cs)。快照建立历史轮次，实时事件更新当前会话的工具、推理、助手回复和子智能体状态。清空会话显示时同时清除轨迹。没有引擎时间戳的开始与结束事件按客户端收到的时间记录，部分历史耗时由相邻事件估算。

[AwA.Arc AgentTimeline](../src/DougongDesktop.AwA/ManagementPage.Trajectory.cs) 按智能体显示执行与交接。搜索匹配所有轮次的消息、参数、结果和诊断。上一轮和下一轮在匹配轮次之间移动，事件列表每次显示 40 条。点击事件查看详情，选择子智能体事件可查看来源和交接方向。时间线保留所选轮次的完整上下文。可从「管理子智能体」进入已有的取消和领取结果流程。

「更多操作」提供复制会话 Markdown、导出日志、查看轨迹、工作区编辑器、文件管理器、目录终端和会话反馈。反馈通过已有的 `feedback/submit` 写入本地引擎诊断。分类和说明至少填写一项，发送失败可保留内容重试。发送状态按会话隔离。

### 阅读位置、朗读和工具卡片

工作台在内存中为每个会话记录首条可见消息及其相对视口的偏移。加载更早消息、收到流式更新或切回会话时恢复该位置。消息已被清除时回到末尾。点击「跳到最新」或发送消息后恢复跟随。

在「内置与实验性插件」打开「语音朗读」，点击已完成的助手回复下方的「朗读」。再次点击停止，切换回复、会话或关闭插件会停止当前朗读。朗读前移除 Markdown 标记，以「代码片段」代替代码块，最多朗读 4000 个 UTF-16 代码单元。通过标准输入调用 macOS 的 say、Windows 的 System.Speech 或 Linux 的 espeak-ng。

普通工具调用使用 Arc ToolCall，默认折叠。参数解析失败时显示原文。JSON 对象与数组使用结构化视图，其余结果按文本显示。历史卡片只读，审批仍通过输入区的实时请求完成。结果未知时提示人工核实，避免重复执行。

### 差异阅读、编辑器和目录终端

- 在「改动」中选择文件，完整快照使用只读 AwA.Arc `DiffEditor`。默认行内对比，可切换并排、折叠未改动行、查看统一补丁，点击「上一处」和「下一处」在改动间跳转。只有局部补丁时按原始行显示分块、删除和新增标记。截断原因和二进制提示保留，删除项不提供打开入口。
- 右键工作区、文件或子目录可选择本机编辑器或文件管理器。文件预览和差异页也提供入口。应用探测复用 Avalonia 宿主的目录和 PATH 清单，最近一次使用的编辑器记录在 `preferredOpenInApp`。外部编辑器读取磁盘版本，未保存的草稿保留在工作台。
- 定位文件时，macOS 使用访达，Windows 使用资源管理器，Linux 先请求 FileManager1 选中文件，服务不可用时打开父目录。文件和子目录操作拒绝绝对路径、父目录跳转和链接穿越。
- 在文件页点击「目录终端」或右键子目录选择「在此目录打开终端」，直接以目标目录启动 PTY。同一工作区内按启动目录复用会话，终端顶部可以切换。切换不会向已经运行的命令发送输入。无头检查在 macOS 使用真实 PTY 核对工作目录，通过拦截启动参数检查外部应用调用。

### 终端退出与布局恢复

- 「退出」和「重启」只作用于选中的终端，运行中需要确认。退出保留屏幕，重启清空屏幕并从原启动目录创建新的 PTY。命令行自然退出会显示退出码。关窗释放所有终端。
- 工作台在 `ui.json` 中保存左右栏显隐、右栏最大化和原有的两栏宽度。Arc Dock 按会话保存标签顺序、活动面板、分屏和比例。未打开会话时按工作区保存。布局改变后等待 250 毫秒再写入，关窗或卸载会立即保存未写入的修改。删除会话时移除对应布局。
- 恢复使用当前注册的面板。已卸载的插件会被跳过，缺失的内置面板会补回，无效版本回退到默认文件页。最多保留 64 份 Dock 布局和 64 个工作区的终端目录。每个工作区记录选中目录和最多 31 个子目录，根目录始终可用。
- 恢复终端时会重新验证相对目录，跳过失效路径、链接和越界目录。恢复只显示启动目录和选中项，不保存终端输入或输出，也不会自动启动 shell。点击「启动终端」开始新进程。

### 计划评审与指定消息分叉

`/plan` 发起计划请求。成功的 `exit_plan_mode` 工具结果以 Markdown 展示，优先读取结果里的 `plan`。结构化待办计划用 AwA.Arc 的 `AgentPlan` 展示，可调整步骤后批准。已开始或完成的计划只展示进度，右侧 Dock 仍可查看步骤状态。

- 会话空闲且没有排队消息时，可评审最新方案。「提出修改意见」会在已有草稿后添加提示并聚焦输入框。「批准并开始实施」仅发送确认后的方案，保留原草稿和附件。引擎确认开始新回合后显示已批准。启动失败可重试。评审标识由当前进程按会话维护。
- 用户消息和已完成的助手消息支持「从此消息分叉」。新会话包含选中消息，省略之后的对话。从用户消息分叉时不包含后面的回答。若选中的回复发起工具调用，SDK 会保留配对结果。标题栏和快捷键仍分叉整个会话。
- 需配套的 AgentHost 支持 `session/branch-message`。引擎按会话、轮次和条目 ID 匹配快照，再按顺序核对已提交记录，无法确认时拒绝创建。活跃会话持有独占写锁，分叉通过存储接口读取已提交日志，在会话目录生成临时副本，调用 SDK 后清理。截断分支不继承源会话的累计用量。

AwAUI.Headless 检查编辑后批准、修改意见、失败恢复、拒绝重复操作、分叉请求与迟到回执。TaskHandoff.Checks 使用真实 AgentHost 和隔离日志，验证重复文本、用户消息、工具配对、无效边界、整段分叉和源文件完整性。

### 用量明细

点击助手消息下的用量，查看本轮输入、输出、模型和缓存明细。优先显示引擎的轮次汇总，旧事件缺少汇总时使用上报的输入和输出。重新打开会话时使用历史轮次明细，避免最后一次模型调用覆盖整轮用量。

会话区顶部的「会话用量」显示累计输入、输出和缓存。展开可查看估算上下文、窗口容量、实测输入、消息和工具占用、首个 Token 耗时与输出速度等已上报数据。没有用量事件时隐藏该入口。

### 全窗拖放与附件草稿

在可输入的会话中，可把本地文件或目录拖到侧栏、聊天区或右侧 Dock。窗口显示投放提示，移出或取消后提示消失。松开后返回会话并聚焦输入框，附件只加入当前草稿。管理页、命令面板、重命名和模态弹层打开时暂停接收，引擎确认本轮开始后可继续添加附件。

「添加附件」支持多选文件。文件选择和拖放共用路径校验与去重逻辑，显示成功、重复和无效项数量。可以逐项移除，也可留空消息选择「仅发送附件」。附件随会话保留在内存中。发送前会再次检查路径，启动请求失败时恢复草稿。发送沿用 `StartTurnCommand.Attachments`，传递本机路径，不复制文件。普通文本和网页链接不会作为文件导入。

工作台根节点使用 `Div.OnDragEnter`、`OnDragOver`、`OnDragLeave` 和 `OnDrop`，绕过 [AwAUI 0.2.20 的标记编译错误 AW4012](https://github.com/AwAUI/AwAUI/issues/52)。AwAUI.Headless 用临时文件、窗口拖放事件和文件选择器验证遮罩范围、跨栏、取消、去重、混合发送、仅发附件、失败恢复和会话隔离。测试还模拟 X11 的 MIME 声明和 Wayland 的 URI 占位符。各平台文件管理器到原生窗口的拖放仍需实测。

### 智能体预设与内置命令

在输入框上方点击「默认预设」可查看说明、切换新会话的智能体预设或恢复默认。已有对话继续使用原预设。团队协作开关更新全局内置插件配置，和模型、推理强度一样等待引擎回执。切换失败保留原值。

输入 `/` 查看内置命令和技能补全，点击候选项后可补充参数再发送。内置名称优先。运行中可以排队计划请求，本地操作需等回合结束且队列清空。

| 命令 | 行为 |
| --- | --- |
| `/new`、`/clear` | 新建会话、清空当前显示的消息流 |
| `/model`、`/permission` | 打开选择器。唯一匹配的模型 ID 或服务商/模型 ID 可直接切换，权限键仍需确认 |
| `/goal`、`/plan` | 编辑目标或用参数创建和修改目标、向智能体发送只读计划请求 |
| `/feedback`、`/compact` | 填写会话反馈、压缩历史。支持预填反馈详情和压缩重点 |
| `/export` | 打开会话数据页，选择目录和 ZIP 或 JSONL 格式 |
| `/plugins`、`/settings`、`/browser` | 打开插件管理、设置或浏览器。地址仅接受 HTTP 和 HTTPS |

### 运行中追加消息与队列

引擎确认本轮开始后，输入框重新开放。按 Enter 或点击发送按钮把消息加入当前会话的队尾，Shift+Enter 换行。也可以仅排队附件。每条消息保存当时的文本、技能调用和附件路径。选择「取消排队」只移除对应消息，当前回合继续运行。

- 正常完成一轮后，自动从该会话队首发送一条。切换到别的会话后原队列仍可继续执行。队列仅保存在本次应用进程中。
- 「停止并发送」把草稿放到队首，请求停止本轮，等引擎确认后再启动新回合。当前 IPC 没有向生成中的请求插入文本的接口。取消队首消息不会撤回已经发出的停止请求。
- 单独点击「停止本轮」、回合失败或队首附件失效都会暂停队列。可逐条取消或点击「继续发送」。启动请求被拒绝时，原消息回到队首，正在编辑的草稿保持不变。

AwAUI.Headless 覆盖键盘和按钮排队、单条取消、附件快照、顺序发送、停止与优先发送、失败恢复、迟到通知和跨会话隔离。SessionRuntime 在释放本轮运行状态后才发布完成事件，支持收到完成通知后立即启动下一轮。

### macOS 应用菜单

工作台通过 AwAUI 的应用级 `NativeMenuBar` 接入「文件」「编辑」「视图」。页面和平台服务均就绪后安装菜单，工作台卸载时恢复原菜单。文件菜单支持新会话与打开工作区。编辑菜单可打开目标编辑器，也可清空当前显示的消息流，这不会删除已保存的会话。视图菜单可切换两栏、打开命令面板和设置。模态窗口、重命名和管理页沿用工作台快捷键的操作限制。

AwAUI.Headless 检查菜单服务先到和页面先挂载两种顺序、卸载恢复、文件编辑保护、目标编辑、清空和打开命令面板。macOS 应用包另行验证了 AppKit 菜单中的「视图 → 命令面板」。

升级到 AwA.Arc 0.1.11 后，宿主在初始化时调用 `ArcHighlighting.Enable()`，Markdown 代码块使用 Monarch 高亮。无头检查覆盖 C# 增量追加和未知语言识别。

### 配置文件、工作详情和焦点恢复

在设置中点击「打开配置文件」，会通过系统默认应用打开 `~/.dougong-desktop/provider-config.json`。文件不存在时创建空 JSON 对象，Unix 下初始权限为 0600。已有文件保持原样。配置可能包含密钥，请勿将内容发到聊天中。

「外观 → 工作详情」沿用 `ui.json` 的 `transcriptView`、`collapseTiming` 和 `foldedReplies`，只改变会话显示。紧凑模式收起过程且不显示推理预览。标准模式在运行时预览当前步骤。详细模式展开运行中的步骤。完整模式始终显示全部回复和步骤。可选择回合完成或下一次输入时折叠，并选择保留所有助手回复或仅最终答复。折叠后可手动展开。审批、计划评审、未知结果和不可逆操作保持可见。

进入管理页时焦点移到「返回会话」，后台工作台退出键盘焦点顺序。Esc 或点击返回时优先恢复先前控件，命令面板跳转沿用面板打开前的焦点。原控件失效时尝试聚焦会话输入框。

### 设置分区与系统通知

设置左栏分为通用、模型与智能体、权限与设备、插件管理、任务中心。命令面板可按分区名称搜索。`/settings` 默认打开模型提供商，也可追加 `general`、`models`、`permissions`、`plugins`（内置插件）、`presets`、`notifications`、`subagents` 或 `memories`。

系统通知沿用 `ui.json` 的 `notificationsEnabled`，缺省开启。首次使用可在「系统通知」申请权限并发送测试通知。窗口在后台且系统已授权时，会提醒审批、提问和回合结束。通知只显示事件类型或结果。每个工作台保留最近 256 条事件标识，避免重复提醒。AwAUI.Headless 验证了授权状态、开关持久化、前后台切换和重放过滤。各平台原生通知中心的展示仍需实机验证。

「子智能体参数」只提交内置插件配置中的 `Subagent`。深度可为 0，并发至少为 1，两项可分别恢复默认。默认模型留空时继承主模型，允许智能体选择模型时需指定至少一个可选模型。设置可从已配置模型中选择，也可手动填写提供商和模型组成的路径。

### 命令面板

在会话工作台点击工具栏「命令」，或按 macOS 的 ⌘+K、Windows 和 Linux 的 Ctrl+K。面板用 AwA.Arc 的 Dialog、Input 和 Button 组成，打开后可直接输入命令、英文关键词、会话标题、会话 ID 或工作区路径。按 ↑ 和 ↓ 循环选择，回车执行，也可点击结果或翻页。Esc 先清空搜索，再关闭面板。点击遮罩可直接关闭。

命令涵盖新建与切换会话、复制整段 Markdown、进入日志导出、打开设置、插件、任务中心和自动化任务、切换两栏、外观、减弱动效及工作区。日志导出沿用会话管理页的保存目录与格式选择。工作区候选来自最近使用记录和会话目录。切换工作区前检查目录是否存在。文件未保存或正在保存时，隐藏会丢失编辑的切换命令。

管理页、重命名和其他模态浮层打开时，工作台快捷键暂停。面板关闭后回到原输入位置，进入管理页或正在打开会话时跳过焦点恢复。无头检查使用窗口键盘和指针事件验证搜索、执行、关闭、焦点恢复与草稿保护。

### 自定义插件目录和安装源

在「插件管理 → NuGet 原生包」中，选择「更改插件目录」，通过目录选择器或绝对路径指定已有目录。确认切换后立即卸载当前扩展、扫描目标目录并刷新已安装列表。只选择可信目录，加载时会执行其中的扩展代码。恢复默认目录会重新加载 `~/.dougong-desktop/plugins`，不会移动或删除原目录中的文件。

NuGet 安装源支持 HTTP(S) 服务地址、本地目录和 JSON 索引。搜索使用输入框中的值，点击「保存安装源」后跨启动保留。「恢复 nuget.org」会清除自定义源。修改源后需要重新搜索。原生插件目录与源分别保存在 `ui.json` 的 `pluginDirectory`、`pluginFeedUrl` 中。设置 `DOUGONG_UI_PLUGINS` 或 `DOUGONG_PLUGIN_FEED` 时，对应设置由环境变量接管，其他设置仍可编辑。

「发现与安装 → 通过包名安装」单独选择 DSH 的 npm 源，支持默认、npm 官方、中国大陆镜像和自定义 HTTP(S) 地址。修改源后需重新检查插件。安装确认使用检查返回的源、包名和版本。此选择不写入 NuGet 配置。

无头检查使用临时目录和本地样例包验证保存、重置、切换、安装、卸载和扩展重新加载。npm 检查与安装通过模拟 IPC 验证请求参数。原生目录选择器仍需桌面实测。

### 电脑操作

打开「插件管理 → 电脑操作」，或在「内置与实验性插件」点击「管理电脑操作权限」。macOS 宿主会检查辅助程序、辅助功能和屏幕录制状态。首次编译辅助程序需要 Swift 工具链。点击对应按钮进入系统设置，修改后回到此页点击「刷新」。启用自动操作还需打开「自动电脑操作」实验开关。

输入 Bundle ID 或点击「从运行中的应用选择」。只有点击此按钮才请求运行中的应用清单。核对标识后再次点击确认，长期授权对所有会话生效。修改输入会重置确认。受保护的应用无法授权。撤销会同时移除该应用的长期和会话授权，即使辅助程序不可用，也可以清理已有记录。

无头检查使用真实控件与模拟 IPC 回执。引擎检查通过 macOS 辅助程序只读查询权限、枚举应用，并用临时目录验证授权持久化、撤销和保存失败。实际系统设置跳转与手动授予系统权限需在桌面验证。

### 语音输入

打开「插件管理 → 语音输入」，启用实验性语音输入，选择识别引擎与语言后保存。页面显示引擎就绪状态、麦克风和系统语音权限。启用开关即时生效，配置表单单独保存。

- **Apple Speech** 需要 macOS。AgentHost 发布时携带 Swift 辅助程序源码，首次编译需要本机 Swift 工具链。
- **SenseVoice** 可以自动选择模型源，也可以选择 HF Mirror 或 Hugging Face。下载约 240 MB，页面跟随引擎进度显示，取消时保留已校验文件。模型准备完毕后，离线转写还需要 DSH 环境中的 `sherpa-onnx-node`。
- **云端 Whisper** 将选中的音频发送至配置的转写地址。请先核对服务地址和模型。密钥留空保留原值，清除需要再次确认。变更云端地址时请填写新密钥或先清除旧密钥。

在空闲会话中点击「录音」，可查看录音时长和电平。「取消」丢弃当前录音，「停止并转写」把识别文字追加到原会话草稿，发送前可以编辑。离开录音界面时释放麦克风。原生录音沿用 macOS 适配器，其他平台可选择「转写 WAV」，支持不超过 16 MB 的 16 kHz 单声道 16 位 PCM WAV。

无头检查使用模拟录音和 IPC 回执，验证配置、进度、取消、重试、权限拒绝、音频校验、跨会话隔离和草稿回填。引擎检查使用本地测试服务与小型模型样本验证 Whisper multipart 请求、准备取消和 SHA-256 校验。真实麦克风、完整模型推理和外部云端服务需要单独验证。

### 插件市场详情和上下文洞察

在「插件管理 → 发现与安装」选择索引并搜索，点击「详情」查看作者、安装来源、兼容性和 README。切换版本时，客户端按索引地址、包名和版本请求文档。可重新加载，或返回原搜索结果。只有兼容版本可进入「检查安装」，安装前仍需确认检查结果。详情中的 Markdown 链接不自动打开。

启用 `dsh-context` 后，从侧栏打开上下文总览，或在会话标签页查看当前会话的轮次、步数与 Token 数。两个入口均通过 `InvokeDshRouteCommand` 请求 `POST /api/dsh-context/snapshot`。总览支持选择会话。插件提供客户端槽位时保留其 WebView，缺少槽位时由 AwA.Arc 直接展示快照。路由失败可点「重试快照」。停用插件会移除面板并停止接收旧请求的回复。

AwAUI.Headless 使用模拟 IPC 验证版本匹配、无文档、Markdown 渲染、安装参数、当前会话与总览、失效回复、错误重试和插件停用。架构检查另外验证市场详情读取和真实 Node Sidecar 示例路由。

### 第三方 UI 扩展

[扩展契约](../src/DougongDesktop.AwA.Extensions/IAwAUiExtension.cs)使用 AwAUI `Node`。迁移旧插件时，将 `IDesktopUiExtension.Build()` 返回的 Avalonia 控件改写为 AwA.Arc 组件，在 `IAwAUiExtension.GetPanels()` 返回面板工厂。已有 Avalonia 二进制仍由兼容宿主加载。[示例项目](../samples/SampleAwAPlugin/README.md)可直接打包试用。

| 槽位 | 显示位置 |
|---|---|
| `rightdock.tabs`、`shell.trailing` | 右侧 Dock 标签 |
| `main` | 侧栏入口打开主面板，保留会话，禁止占用 `conversation` |
| `shell.leading`、`shell.bottom` | 左侧栏、会话底栏 |
| `shell.overlay` | 侧栏入口打开可关闭的浮层 |

[ArcExtensionHost](../src/DougongDesktop.AwA/ArcExtensionHost.cs)扫描插件目录的顶层 DLL 与安装清单目录。每个程序集最多一个入口。每个扩展使用独立的可回收加载上下文，宿主共享契约与 AwAUI 类型。卸载会撤销面板和菜单，释放实现了 `IDisposable` 的实例。重载时面板使用新的挂载标识，避免旧回调残留。加载上下文只隔离依赖，插件具有宿主进程的访问权限。

菜单沿用 `IContextMenuContributor` 和 `ContextMenuRegistry`，支持条件、禁用、分组、优先级和快捷键提示。子菜单以带父级名称的扁平菜单项展示。助手 Markdown 通过捕获阶段打开 Arc 下拉菜单，其他目标使用 Arc ContextMenu。

DSH 的 `conversation.view`、`sidebar.panellist`、`sidebar.right.pane.tab` 和 `plugins.bundle.config` 由 [DshSlotView](../src/DougongDesktop.AwA/DshSlotView.cs)接入。原插件的 Web 内容由 AwAUI WebView 显示，宿主只连接本机插件服务。桌面入口按运行平台显式注册 WebView 后端。同一插件槽位切换主题或会话时，宿主通过 `__DSH_HOST_UPDATE__` 更新页面。接口缺失或调用失败时，宿主按最新参数重新导航。

无头测试验证槽位入口、主题、会话参数、菜单目标更新和扩展移除。[原生检查](../tests/DougongDesktop.AwA.WebView.Checks/Program.cs)在临时目录创建 React 示例插件，启动 DSH Sidecar 和平台 WebView，检查四类槽位的 DOM 尺寸、按钮回调、主题和会话同步、重新导航与组件卸载。随后在同一窗口动态加载 SampleAwAPlugin 的右栏面板，通过 AwAUI 输入管理器分派鼠标右键和左键事件，验证菜单选中 guide.md 后面板文本更新，再检查卸载。该测试不模拟系统鼠标驱动，也不覆盖 WebView 内的浏览器默认菜单。

原生检查需要 .NET 11 SDK 和 Node.js 20+，独立于 `all-checks.sh`。[Native WebView 工作流](../.github/workflows/native-webview.yml)分别在 Windows 和 Ubuntu 执行原生及无头检查。

- Windows 需要 Microsoft Edge WebView2 Runtime。桌面应用与检查程序均使用 STA 入口。在仓库根目录运行 `node tests/DougongDesktop.AwA.WebView.Checks/check.mjs`。
- macOS 在图形桌面运行 `bash scripts/check-awaui-webview-macos.sh`，使用 WKWebView。
- Ubuntu 24.04 使用 WebKitGTK 和 X11 虚拟显示。已有 X11 桌面时可省略命令中的 `dbus-run-session -- xvfb-run -a`。

```sh
sudo apt-get install -y libwebkit2gtk-4.1-0 xvfb xauth dbus-x11 libxkbcommon-x11-0 fonts-noto-cjk
dbus-run-session -- xvfb-run -a node tests/DougongDesktop.AwA.WebView.Checks/check.mjs
```

### 运行方式

Windows 和 Linux 上分别用以下命令打开工作台与组件验证页。

```sh
dotnet run --project src/DougongDesktop.AwA.Desktop -c Release
dotnet run --project src/DougongDesktop.AwA.Desktop -c Release -- --probe
```

打开已有会话的实际任务上下文。页面复用现有引擎客户端，点击「更新关联并预览」会和旧右栏一样保存该会话的参考资料配置。

```sh
dotnet run --project src/DougongDesktop.AwA.Desktop -c Release -- --task-context "$SESSION_ID" "$WORKSPACE"
```

macOS 的 AppKit 通知服务要求从 `.app` 启动。以下脚本生成本地应用包后运行，可直接接收相同的参数。

```sh
bash scripts/run-awaui-macos.sh
bash scripts/run-awaui-macos.sh --probe
bash scripts/run-awaui-macos.sh --task-context "$SESSION_ID" "$WORKSPACE"
```

在任一命令尾部追加 `--software` 可用软件渲染，追加 `--devtools` 可自动打开开发工具。

### 会话管理

在侧栏打开「会话管理」。没有选中会话时也可导入。文件和目录既可通过系统选择器指定，也可填写绝对路径。

- **删除**　核对当前会话标题和 ID，再确认永久删除。请先结束正在进行的回合或压缩并保存文件修改。只有匹配的引擎回执确认会话从列表消失，界面才清除当前选择。只需隐藏时可使用归档。
- **导出日志**　选择目录后导出 ZIP 或原始 JSONL。保存时使用当前会话 ID 生成文件名，同名文件不会被覆盖。日志可能包含对话与工具输出。
- **导入对话**　在「插件管理 → 内置与实验性插件」打开会话导入。选择包含对话 JSON 的 ZIP 和目标工作区。导出日志包与导入对话包格式不同。每次导入分配新 ID，重复导入会产生副本。若部分成功，先查看已导入数量和错误，再决定是否重试。

### 自动化任务

在「任务中心 → 自动化任务」查看引擎的任务列表。新任务默认暂停，填写名称、提示词、工作区和 1 至 10080 分钟的间隔。首次时间按本地时间填写，留空时启用后会在下次调度检查运行。引擎每 30 秒检查一次计划。已有执行记录的任务从上次运行时间计算间隔。

任务可以编辑、暂停、启用、立即执行或删除。手动执行和删除需要再次确认。提交执行请求后，查看任务卡片的最近状态，或打开对应执行会话。编辑时收到的运行记录会保留。

### 会话压缩

在空闲会话的输入区点「压缩」，可填写要保留的重点，留空使用默认摘要。点击「开始压缩」会保留原聊天草稿。也可在聊天框输入 `/compact` 或 `/compact 保留接口契约和未完成事项`，支持命令补全。压缩只处理已有历史，不发送附件。

发送期间显示加载指示。客户端写入请求后显示「正在等待压缩结果」。引擎只返回最终结果，界面不估计百分比。成功后展示合并消息数与压缩前后的估算用量。历史较短时展示引擎给出的原因。遇到错误可点「重试压缩」，用原指令和新请求 ID 重试。断线时请先重连。进度和重试信息按会话保存在内存中。

### 任务中心

从会话侧栏打开「任务中心」。交接和项目决策按工作区读取，后台任务按当前会话读取。

- **任务交接**　回合结束后生成草稿。编辑时每行填写一项，决策引用用 `ID@修订号`。保存时保留已执行检查及来源。提交后可关联到当前会话的参考资料，或检查 Git、文件和决策变化后在新会话接续。遇到差异或警告时须先确认。引擎拒绝旧检查结果后须重新检查。
- **项目决策**　填写标题、决策、依据、来源引用和摘录，保存为候选修订。可查看历史证据、审核启用或停用。写入时带上预期修订号，冲突时保留编辑内容。
- **后台任务**　展开后按游标追加输出，每项最多保留最近 256 Ki 个 UTF-16 代码单元。在此页每两秒检查运行状态和已展开的输出，离开时停止轮询。停止任务需要二次确认。
- **子智能体**　引擎返回共享注册表，列表可能包含其他会话的条目。操作前请核对 ID 和来源回合。取消请求发出后以引擎状态为准。确认领取后引擎会注销结果，领取内容留在当前会话的内存中，退出应用后不保留。

AwAUI.Headless 使用真实控件和模拟 IPC 回执，覆盖交接修订与接续、决策冲突、输出重试与去重、子智能体领取和跨会话隔离。引擎行为由 TaskHandoff、ProjectMemory、TaskContext 检查另外验证。

## Phase 4 · 验证与发布

```sh
dotnet run --project tests/DougongDesktop.AwA.Headless.Checks -c Release
STOP_RUNNING_APPS=0 bash scripts/all-checks.sh
```

`AwAUI.Headless` 覆盖组件布局、真实指针和文字输入、ViewModel 双向同步、Markdown 内容、CSS 主题解析、预览 IPC 请求、来源和预算显示、精确交接关联以及迟到响应隔离。会话检查覆盖发送、流式更新、停止、断线重连入口、文件预览、差异、计划、终端挂载、浏览器地址校验和跨会话标签恢复。设置与插件测试模拟 IPC 回复，并在临时目录实际搜索、安装、重载和卸载包含 UI 扩展的本地技能包，验证升级失败回滚和四类真实右键点击。原任务上下文集成测试继续验证共享逻辑与实际引擎事件的交互。旧 UI 与新切片的检查并入同一脚本。

macOS arm64 的 NativeAOT 发布在现有 IPC 的反射 JSON 序列化处报 `IL2026`、`IL3050`。需要迁移 `ClientCommand`、`ServerEvent` 与嵌套多态类型到 `JsonSerializerContext`，保留现有判别器、键名、顺序和未知事件处理，并重新运行协议兼容检查。后续还需要在真实窗口验证系统 IME、剪贴板、文件选择、Dock 和 Linux/Windows 包；这些属于平台验证。
