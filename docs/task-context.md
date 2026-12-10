# 按任务自动组装上下文

Framework 每个新回合按原始用户输入重新调用 SDK `TaskContextAssembler`。原有模型请求仍保留用户原文、附件、Skill 和工具审批；临时资料经 `LoopAgentRuntime.UserContext` 可选 init 钩子作为独立 user 消息插入在当轮输入之前。它不会作为 system 指令、写入会话日志或送入压缩摘要。提供方的真实输入用量自然包括这条消息，SDK 估算与压缩预留也计入它。

右侧「上下文」页显示本轮精确 ID、修订、来源位置、摘录、最新交接复核和预算。可先填任务预览，排除不相关的精确修订；发送时会重新组装。交接可从现有交接列表点击「关联到当前任务」，也可显式填写 `ID@修订号`，只接受已确认的修订；留空更新即移除。正在运行时不能修改资料，已发送的内容不能撤回，排除按钮在回合结束后生效。

预览仅在组装成功、未取消且生命周期未被新回合/新请求取代时原子提交配置。`ConfigurationApplied=true` 表示配置已应用；失败响应为 `false`，配置保持原样。运行失败/取消事件保留有效关联、排除键与预算，并明确本轮未注入资料。

预览不会缓存成模型输入。空查询不会召回所有决策，无命中不注入资料。候选修订保留旧有效决策，停用后退出召回。自动决策召回采用确定性的词项匹配（中文双字词项），并非向量语义检索。显式交接不按历史自动猜测，每轮重新检查文件、Git、决策状态以及原会话来源。

`MaxChars` 限制最终临时 user 消息内容的 UTF-16 字符数，包含非权威说明包装与实际 JSON；不是仅正文长度，也不是整个提供方 HTTP 请求大小。默认 8000，最高 64000。自动决策采用二分裁剪保留原文前缀，不截断代理对；标识和来源位置不裁剪。显式交接优先于自动决策；交接正文和复核结果保持完整，超预算时整项省略，以免隐藏警告。`Truncated` 标记摘录已裁剪，不能据此推断原文已全部载入。

返回的 `Omissions`为每项保留省略原因：`excluded`、`item-limit`、`character-budget`、`clipped-to-character-budget`、`unavailable-or-unconfirmed`。`UsedChars == UserContext.Length`，空结果为 0。上下文预算不足可能整项省略，UI 会说明原因。排除键格式为 `decision:ID@修订号` 或 `handoff:ID@修订号`，只影响该精确修订。

仅精确交接关联、排除键和预算作为会话元数据保存；资料正文和复核结果不缓存为下次输入。接续交接会话只预填一条简短接续请求，历史正文经每轮临时上下文注入。切换会话或工作区立即清除当前显示，预览响应必须匹配当前未完成请求 ID，运行事件必须匹配当前 turn ID 与递增序号；切换或重置会话（包括同一会话）都会使旧响应失效。正在准备和已收到 used 事件时，旧预览都不能覆盖当前资料。旧工作区的晚到事件不能覆盖新页面。异常会明确终止本轮，取消不会回退复用旧资料。

## 本地集成

用户已批准 SDK 源码与桌面端依赖升级到 `0.2.0-alpha.5`，API 基线不变，包尚未公开发布。先在同组 SDK 仓库打包，再从本地包源恢复桌面端：

```bash
# dougong 仓库
dotnet pack Dougong.slnx -c Release -o artifacts/task-context-release

# Dougong Desktop 仓库
dotnet restore DougongDesktop.slnx --source ../dougong/artifacts/task-context-release --source https://api.nuget.org/v3/index.json
dotnet build DougongDesktop.slnx -c Release --no-restore
```

也可运行 `bash scripts/check-task-context-local.sh`，它默认读取 SDK 源码版本，在独立目录中打包、从排除旧 Dougong 包的源恢复到全新缓存，并串行构建整个 solution，执行上下文、交接和记忆回归。SDK 路径可用 `DOUGONG_SDK_PATH` 指定；有需要时通过 `DOUGONG_TASK_CONTEXT_PREVIEW_VERSION` 和 `DougongSdkPreviewVersion` 使用独立预览版本。SDK 版本身份不可复用已发布的 `.4`。

无头预览截图保存在 `/tmp/dougong-task-context-preview.png`。测试使用脚本模型，验证真实 Loop、日志、工具审批和 IPC；不宣称调用了在线模型。


### 接续所需资料不能被静默省略

普通任务中的交接关联可以因预算不足被整项省略并显示原因。「新建会话并接续」则要求关联交接实际入选：创建前预检，超出当前 8000 字符预算时拒绝创建并提示精简交接；失败后留下的空会话在请求重放时仍重新核验、安装关联并保存必需策略。每次实际运行还会再次检查该策略，保证不会把泛化的短接续请求单独发给模型。用户后续显式重新配置时可以移除关联。

2026-12-07 本机最终复验：独立 `.5-local.2` 包源和缓存，Release构建0警告/0错误，任务上下文49/49、交接27/27、决策记忆13/13通过。接续检查直接调用生产Host处理路径及IPC序列化，不写用户端点文件，脚本模型确认实际收到交接内容，已执行首轮的重复请求不再次自动提交。Cloud对同一assembler源独立21/21通过，两个成功编译的mutation分别检出5项和2项失败，恢复源后21/21通过；云端覆盖不包含Loop/UI，后者由本机集成验证。


### 外接项目记忆集成已移除

桌面端已移除 PowerContext 专用面板、连接/Scope 校验、远端工具注册、连接测试 IPC、专用配置字段及直接 MCP 客户端依赖。本地项目决策、交接、自动上下文功能继续使用本地存储。通用 MCP 配置的添加、列表、启停和删除入口保留。旧配置文件中的 `integration: powercontext` 条目读取时会被过滤，不会降级成普通启用服务；下一次保存通用 MCP 配置时这些旧条目和字段被清除。读取操作不改写原文件。
