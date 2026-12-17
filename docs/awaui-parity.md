# 会话工作台功能差异清单

对照基线为 `6653359` 的 Avalonia 主窗及当前保留的兼容宿主。审计范围包括 [MainWindow](../src/DougongDesktop.App/Views/MainWindow.cs)、[旧 Shell](../src/DougongDesktop.App/Shell)、[AwAUI 页面](../src/DougongDesktop.AwA)、[会话状态](../src/DougongDesktop.Presentation/ConversationWorkspace.cs) 和引擎 IPC。表中列出源码可见的入口和缺口。原生平台的焦点、系统权限、输入法等需要单独实测。

**保留兼容宿主。** 任务中心与会话压缩已通过无头交互验证。会话管理、自动化任务、插件市场详情和 DSH 上下文快照已接入，语音输入和电脑操作已通过无头检查。

## 工作台与弹窗

| 区域及旧实现 | AwAUI 已有入口 | 仍需迁移或验证 |
| --- | --- | --- |
| 窗口与标题栏 · AppShell | 新建、选择工作区、切换两栏、重连、进入设置和插件管理、命令面板、macOS 文件与编辑及视图菜单、[窗口位置与尺寸恢复、两栏宽度持久化、右栏最大化](awaui-migration.md#窗口与分栏布局)、[全窗文件拖放与反馈](awaui-migration.md#全窗拖放与附件草稿) | Windows 与 Linux 原生窗口恢复实测、各平台原生拖放实测 |
| 侧栏 · SidebarView | 会话列表、切换、标题和工作区即时过滤、主动搜索历史正文、命中片段、清除、归档三态筛选、恢复和撤销、会话管理与删除确认、[置顶、最近工作区和搜索结果键盘导航](awaui-migration.md#侧栏导航与文件操作)、工作区分组和树、手动排序、工作区重命名和移除确认、非当前会话的重命名、分叉和归档 | — |
| 会话标题与操作 · MainWindow | 重命名改用标题下方表单，可取消。分叉等待匹配的打开事件。归档保留原配置文件字段，侧栏可撤销。命令面板支持复制整段会话 Markdown。会话管理支持 ZIP 对话导入、ZIP 与 JSONL 日志导出和结果提示 | 旧版通知浮层、会话快捷操作菜单、外部应用打开 |
| 消息流 · ConversationView、MessageActions | Markdown、加载更早消息、跟随最新、推理和工具详情展开、用户与助手消息复制、审批与提问、推理翻译、助手消息反馈与撤销、技能调用卡片、交付文件跳转、[单轮用量和会话上下文明细](awaui-migration.md#用量明细)、右键引用消息、[计划评审与指定消息分叉](awaui-migration.md#计划评审与指定消息分叉)、[阅读位置恢复、消息朗读和工具卡片](awaui-migration.md#阅读位置朗读和工具卡片) | Windows 与 Linux 系统语音实测 |
| 输入区 · Composer、GoalStripBar | 文本、附件多选与移除、仅发送附件、按会话保存草稿和恢复发送失败的附件、发送、停止、[运行中追加消息、排队和取消排队](awaui-migration.md#运行中追加消息与队列)、模型切换、推理强度、全局权限、技能补全、目标编辑及状态操作、会话压缩与自定义重点、进度和重试、语音录制与 WAV 转写、[智能体预设快捷切换、团队模式和内置斜杠命令](awaui-migration.md#智能体预设与内置命令) | 实机麦克风验证 |
| 扩展视图 · ConversationChromePanels、TrajectoryPanel | 会话正文、插件视图、参考资料预览与排除、任务交接与接续、项目决策与证据、后台任务输出与停止、子智能体取消和领取结果、自动化任务编辑与执行、执行会话跳转 | 轨迹、智能体群组、上下文详情 |
| 文件与改动 · RightDock、DocumentPreviewPanel | 目录浏览、图片和 Markdown 预览、文本编辑保存、改动列表和预览、引用到输入区、放弃编辑确认、[行内和并排差异、编辑器选择、文件管理器定位和目录终端](awaui-migration.md#差异阅读编辑器和目录终端) | 各平台外部应用实机验证 |
| 其他 Dock 页 · BrowserPanel、TerminalPanel | 计划、参考资料、按工作区和目录复用 PTY、终端输入与尺寸同步、浏览器地址校验和前进后退刷新、[终端退出与重启、跨窗口恢复会话 Dock 布局和终端目录](awaui-migration.md#终端退出与布局恢复) | 长时间运行、真实键盘焦点和粘贴、复杂网页导航、Windows 和 Linux 终端实测 |
| 设置 · SettingsView、SettingsModalOverlay | 独立管理页、模型提供商、模型获取、主题、减少动效、权限、预设、记忆、返回与 Esc、[分区直达、系统通知与子智能体参数](awaui-migration.md#设置分区与系统通知)、[配置文件打开、工作详情和焦点恢复](awaui-migration.md#配置文件工作详情和焦点恢复) | 原生通知与系统文件关联实测 |
| 插件管理 · PluginsView | 已安装、市场搜索与分版本 README、DSH 上下文快照路由、安装检查、升级启停卸载、内置和实验开关、MCP、原生插件目录切换、NuGet 源管理与回滚、npm 安装源选择、语音配置和模型准备与取消、电脑操作状态与系统隐私入口、应用授权与撤销 | 原生目录选择器与系统隐私面板实机跳转 |
| 第三方 UI · SlotRegistry、ContextMenuBuilder | AwA 扩展主区、右栏、侧栏、底部、浮层、四类右键目标、DSH WebView 槽位、卸载清理、文件与消息内置菜单、会话置顶与复制 ID、未归档会话重命名、分叉和归档、工作区路径复制、重命名、移除、定位和编辑器打开 | Avalonia 控件插件需重新适配。子菜单当前以带路径的条目显示。其他类型的外部应用打开 |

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

## P1 剩余工作建议顺序

按上表单列验收平台能力，优先验证系统文件关联、通知授权与语音朗读。

## IPC 复查和实施顺序

运行 `python3 scripts/audit-awaui-commands.py` 可重新列出差异。脚本以 Contract.cs 注册的命令名为准，对比两个宿主源码的文本引用，跳过构建输出。本轮旧端引用 73 种，新端引用 74 种，交集 73 种。新增的 `session/branch-message` 只由 AwAUI 宿主发起。此统计包含类型引用和注释，无法证明按钮可达、请求成功或界面等价。

电脑操作接入 `cua/status`、`cua/open-privacy`、`cua/set-app-auth`。使用方式和实机验证范围见[电脑操作](awaui-migration.md#电脑操作)。

复验入口为 `dotnet run --project tests/DougongDesktop.AwA.Headless.Checks -c Release`。该检查使用模拟 IPC 回复、真实 AwAUI 控件和临时配置文件。原生 WebView 验证命令见[迁移手册](awaui-migration.md#第三方-ui-扩展)。
