# 会话工作台功能差异清单

本次以 `76003ba` 及本轮变更为新端基线，对照同一工作树中保留的 [Avalonia 主窗](../src/DougongDesktop.App/Views/MainWindow.cs)、[旧 Shell](../src/DougongDesktop.App/Shell)、[AwAUI 页面](../src/DougongDesktop.AwA)、[共享状态](../src/DougongDesktop.Presentation) 和[无头检查](../tests/DougongDesktop.AwA.Headless.Checks/Program.cs)。范围包括 11 个功能区域、13 组快捷键及 IPC 命令引用。清单按功能入口、剩余交互和平台验证分别记录。

P1-1 已接入独立智能体编队、主控摘要、成员和跨轮活动详情。P1-2 已接入上下文构成、消息双向定位与实时快照。P1-3 已接入三类泳道、范围框选、时长切换和批量折叠。P1-4 已接入行列定位、默认应用、浏览器预设及外部跳转。Windows、Linux 已接入默认麦克风录制，实体设备权限、拔插和录音质量列入平台实测。P2 已接入会话标签管理、市场快捷入口、插件创建引导、[临时提示与扩展菜单](awaui-migration.md#临时提示与扩展菜单)。

## 工作台与弹窗

| 区域及旧实现 | AwAUI 已有入口 | 功能复检结论 |
| --- | --- | --- |
| 窗口与标题栏 · AppShell | 新建、选择工作区、切换两栏、重连、进入设置和插件管理、命令面板、macOS 文件与编辑及视图菜单、[窗口位置与尺寸恢复、两栏宽度持久化、右栏最大化](awaui-migration.md#窗口与分栏布局)、[全窗文件拖放与反馈](awaui-migration.md#全窗拖放与附件草稿) | 见平台矩阵 |
| 侧栏 · SidebarView | 会话列表、切换、标题和工作区即时过滤、主动搜索历史正文、命中片段、清除、归档三态筛选、恢复和撤销、会话管理与删除确认、[置顶、最近工作区和搜索结果键盘导航](awaui-migration.md#侧栏导航与文件操作)、工作区分组和树、手动排序、工作区重命名和移除确认、非当前会话的重命名、分叉和归档 | 已补待答标记、归档恢复和目标工作区的应用子菜单 |
| 会话标题与操作 · MainWindow | 重命名改用标题下方表单，可取消。分叉等待匹配的打开事件。归档保留原配置文件字段，侧栏可撤销。命令面板支持复制整段会话 Markdown。会话管理支持 ZIP 对话导入、ZIP 与 JSONL 日志导出和结果提示、[更多操作与分类反馈](awaui-migration.md#会话轨迹与快捷操作)、[会话标签管理](awaui-migration.md#会话标签与插件创建) | 已接入归档提示和撤销 |
| 消息流 · ConversationView、MessageActions | Markdown、加载更早消息、跟随最新、推理和工具详情展开、用户与助手消息复制、审批与提问、推理翻译、助手消息反馈与撤销、技能调用卡片、交付文件跳转、[单轮用量和会话上下文明细](awaui-migration.md#用量明细)、右键引用消息、[计划评审与指定消息分叉](awaui-migration.md#计划评审与指定消息分叉)、[阅读位置恢复、消息朗读和工具卡片](awaui-migration.md#阅读位置朗读和工具卡片) | 已补[审批提问与回合收尾](awaui-migration.md#审批提问与回合收尾)、[轮次导航与后台任务栏](awaui-migration.md#轮次导航与后台任务栏)。快捷键及计时见下文 |
| 输入区 · Composer、GoalStripBar | 文本、附件多选与移除、仅发送附件、按会话保存草稿和恢复发送失败的附件、发送、停止、[运行中追加消息、排队和取消排队](awaui-migration.md#运行中追加消息与队列)、模型切换、推理强度、全局权限、技能补全、目标编辑及状态操作、会话压缩与自定义重点、进度和重试、语音录制与 WAV 转写、[智能体预设快捷切换、团队模式和内置斜杠命令](awaui-migration.md#智能体预设与内置命令) | 麦克风实测见平台矩阵 |
| 扩展视图 · ConversationChromePanels、TrajectoryPanel | 会话正文、插件视图、参考资料预览与排除、任务交接与接续、项目决策与证据、后台任务输出与停止、子智能体取消和领取结果、自动化任务编辑与执行、执行会话跳转、[会话轨迹、泳道分析与交接](awaui-migration.md#会话轨迹与快捷操作)、[智能体编队](awaui-migration.md#智能体编队)、[DSH 上下文构成、消息定位和实时快照](awaui-migration.md#插件市场详情和上下文洞察) | 平台实测见下表 |
| 文件与改动 · RightDock、DocumentPreviewPanel | 目录浏览、图片和 Markdown 预览、文本编辑保存、[行列定位与默认应用](awaui-migration.md#文件定位与浏览器)、改动列表和预览、引用到输入区、放弃编辑确认、[行内和并排差异、编辑器选择、文件管理器定位和目录终端](awaui-migration.md#差异阅读编辑器和目录终端) | 默认应用关联待实测 |
| 其他 Dock 页 · BrowserPanel、TerminalPanel | 计划、参考资料、按工作区和目录复用 PTY、终端输入与尺寸同步、浏览器地址校验、前进后退刷新、[预设与系统浏览器跳转](awaui-migration.md#文件定位与浏览器)、[终端退出与重启、跨窗口恢复会话 Dock 布局和终端目录](awaui-migration.md#终端退出与布局恢复) | 见平台矩阵 |
| 设置 · SettingsView、SettingsModalOverlay | 独立管理页、模型提供商、模型获取、能力与密钥来源展示、主题、减少动效、权限、预设、记忆、返回与 Esc、[分区直达、系统通知与子智能体参数](awaui-migration.md#设置分区与系统通知)、[配置文件打开、工作详情和焦点恢复](awaui-migration.md#配置文件工作详情和焦点恢复) | 见平台矩阵 |
| 插件管理 · PluginsView | 已安装、市场搜索与分版本 README、DSH 上下文快照路由、安装检查、升级启停卸载、内置和实验开关、MCP、原生插件目录切换、[目录监听和单独卸载](awaui-migration.md#原生扩展目录监听与应用打开)、NuGet 源管理与回滚、npm 安装源选择、语音配置和模型准备与取消、电脑操作状态与系统隐私入口、应用授权与撤销、[插件市场快捷入口与创建引导](awaui-migration.md#会话标签与插件创建) | 见平台矩阵 |
| 第三方 UI · SlotRegistry、ContextMenuBuilder | AwA 扩展主区、右栏、侧栏、底部、浮层、四类右键目标、DSH WebView 槽位、卸载清理、文件与消息内置菜单、会话置顶与复制 ID、未归档会话重命名、分叉和归档、工作区路径复制、重命名、移除、定位和编辑器打开 | 已接入分层菜单和键盘导航，旧控件插件需适配 |

## 快捷键

主修饰键在 macOS 为 ⌘，在 Windows 和 Linux 为 Ctrl。命令面板可从工作台快捷键、工具栏和 macOS 原生菜单打开。绑定见 [ConversationWorkspacePage.Actions.cs](../src/DougongDesktop.AwA/ConversationWorkspacePage.Actions.cs)。

| 按键 | 行为 | 本轮验证 |
| --- | --- | --- |
| 主键 + N | 新建会话 | 无头通过，管理页、未保存文件阻止误触 |
| 主键 + 逗号 | 设置 | 无头通过 |
| 主键 + B | 折叠与恢复侧栏 | 无头通过 |
| 主键 + 反斜杠 | 切换右栏 | 无头通过 |
| 主键 + P | 显示文件页，未打开文件时刷新目录 | 无头通过，保留编辑草稿 |
| 主键 + T | 显示浏览器页 | 无头通过 |
| 主键 + Alt + G | 重命名当前会话 | 无头通过，标题等引擎列表回复后更新 |
| 主键 + Alt + F | 分叉当前会话 | 无头通过，含失败后重试 |
| 主键 + Shift + A | 归档当前会话 | 无头通过，含重新读取配置和撤销 |
| Ctrl + 反引号 | 显示终端页 | 无头通过，启动 PTY 仍由按钮触发 |
| Esc | 退出管理页、浮层、重命名、扩展页或关闭未修改的文件预览 | 管理页、重命名、文件保护无头通过。浮层关闭顺序仍需手测 |
| ⌘ + O | 系统工作区目录选择器 | 已接入，待 macOS 原生实测 |
| 主键 + K | [命令面板](awaui-migration.md#命令面板) | 无头通过，覆盖直接输入、方向键、回车、两级 Esc、焦点恢复和遮罩点击。AppKit 菜单入口已实测 |

## 剩余验证与兼容性

本轮优先处理可能导致误批准、漏答、草稿丢失或消息无法继续操作的行为。下列差异仍需开发，不能用 IPC 命令覆盖率或平台复测代替。

| 顺序 | 旧版行为与当前差异 | 验收条件 |
| --- | --- | --- |
| P1-5 提供商配置 | 旧版 `SettingsView.cs` 可编辑自定义模型列表、上下文窗口、输出上限、输入能力和重试策略。`ManagementPage.Settings.cs` 已能选模型、查看能力，缺少完整编辑流程 | 获取模型后增删和修改，验证非法配置，保存重读并切换提供商，确认密钥和未编辑字段保留 |
| P1-6 浏览器停止加载 | `BrowserPanel.ReloadOrStop` 加载时可停止，`WorkspaceBrowser.awaui` 只有刷新 | 慢页、重定向、失败、停止后重试都能恢复按钮状态，检查后退与前进历史 |
| P2 审批和提问键盘操作 | `ApprovalCard`、`AskUserQuestionCard` 支持 Esc 拒绝或取消，完整答案可从自定义输入框按 Enter 提交。新卡片已提供按钮 | 仅处理焦点所在卡片，输入法组字、上层弹窗、超时或正在提交时不得误答 |
| P2 回合用时 | `RunStatusLine` 统计扣除暂停的整轮耗时。当前工具耗时和请求倒计时无法反映整轮用时 | 用可控时钟复验等待答复、恢复、切换会话和结束时的累计值 |

本轮在独立代码快照上通过 Release 构建（0 警告、0 错误）、AwAUI.Headless、98 项架构检查、37 项任务交接检查、96 项 Avalonia 无头检查及 macOS 原生 WebView 脚本。旧端检查用于确认基线，未将其折算成新端覆盖率。

**兼容和发布**　旧 Avalonia 控件型插件需适配 AwAUI 扩展契约。实验性插件有开关不表示外部运行时或设备已就绪。NativeAOT 的 IPC 序列化问题单独追踪，见[发布记录](awaui-migration.md#phase-4--验证与发布)。

## 跨平台验收矩阵

“历史”沿用之前的记录。“待测”表示缺少本轮对应环境的证据。原生 WebView 检查覆盖 DSH 渲染、主题、会话切换、槽位、卸载及通过 AwAUI 输入管理器分派的右键操作。它没有验证系统鼠标驱动和浏览器默认菜单。

| 验收对象 | macOS | Windows | Linux |
| --- | --- | --- | --- |
| 真实引擎与会话 | 模拟 IPC 已覆盖排队、重试与过期。真实引擎并发提问、断连重连、停止及后台任务输出待测 | 同左 | 同左 |
| 原生扩展目录 | 无头测试使用临时目录，真实插件升级、文件占用和连续替换待测 | DLL 锁定、覆盖升级和目录切换待测 | 大小写、连续写入及监听资源释放待测 |
| 第三方插件界面、面板与菜单 | 本轮 WKWebView 通过 | 历史 WebView2 通过，当前提交待复跑 | 历史 Ubuntu 24.04 WebKitGTK + Xvfb 通过，当前提交及 Wayland 待测 |
| 窗口恢复与多显示器 | 历史应用包尺寸、位置、最大化验证，跨屏待测 | 缩放、负坐标与恢复待测 | X11 与 Wayland 分别验证窗口大小及合成器允许的定位 |
| 原生输入与焦点 | 历史 AppKit 菜单通过，中文输入法、文件拖放、选择器、层叠弹窗退出待测 | 同项待测，核对 Ctrl 快捷键 | 同项待测，核对桌面门户选择器 |
| 系统集成 | 通知授权、系统文件关联、访达、编辑器、隐私设置跳转待测 | 通知、文件关联、资源管理器、编辑器待测 | 通知服务、xdg-open、FileManager1 与降级路径待测 |
| 语音 | 历史 say 合成通过，播放、麦克风授权和转写待测 | x64 录音测试包已交叉发布，录音、取消重开、System.Speech 播放和转写待实测 | ARM64 容器已通过 SDL 虚拟输入录音、取消、释放与重试。实体录音、espeak-ng 播放、缺少依赖提示和转写待实测 |
| 终端与内置浏览器 | 已有真实 PTY 目录检查，长任务、键盘粘贴、浏览器重定向待测 | ConPTY 启停、缩放、粘贴及浏览器导航待测 | forkpty 启停、缩放、粘贴及浏览器导航待测 |

历史 CI 证据来自 [Native WebView #49695839553](https://github.com/zhanghaojie513/DougongDesktop/actions/runs/49695839553) 的 `7724b0f`。当前工作流的 push 触发范围是 `verify/awa-webview-*`。验收脚本及依赖见[第三方 UI 扩展](awaui-migration.md#第三方-ui-扩展)。

## IPC 复查和实施顺序

运行 `python3 scripts/audit-awaui-commands.py` 可重新列出差异。脚本以 Contract.cs 注册的命令名为准，对比两个宿主源码的文本引用，跳过构建输出。本轮旧端引用 73 种，新端引用 74 种，交集 73 种。新增的 `session/branch-message` 只由 AwAUI 宿主发起。此统计包含类型引用和注释，无法证明按钮可达、请求成功或界面等价。

电脑操作接入 `cua/status`、`cua/open-privacy`、`cua/set-app-auth`。使用方式和实机验证范围见[电脑操作](awaui-migration.md#电脑操作)。

复验入口为 `dotnet run --project tests/DougongDesktop.AwA.Headless.Checks -c Release`。该检查使用模拟 IPC 回复、真实 AwAUI 控件和临时配置文件。原生 WebView 验证命令见[迁移手册](awaui-migration.md#第三方-ui-扩展)。
