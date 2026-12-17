# AgentHost 聊天质量与本机监控

桌面应用通过 EngineClient 启动独立 AgentHost。每个引擎进程启动一个 DesktopHarnessMonitor，退出时停止。已有进程不会热加载新程序集。界面关闭后若引擎仍在运行，监控也会继续。无需登录项或额外服务。

主会话使用 Dougong.Evolution 0.2.0-alpha.7 的 HarnessLiveCapture。普通聊天沿用原有运行时。用户明确要求“只输出 JSON 对象”等格式时，额外检查最终文本的 JSON 语法和顶层类型。这不能证明内容正确，不会据此晋级。

## 统计类任务

仅在新会话首条消息匹配下列明确契约时启用专用无工具路径。例如

- 请帮我统计这组数据的个数、合计、平均值、最小值和最大值，平均值保留两位小数：1.23,4.56,-8
- 请统计以下文本的总字符数、汉字数、英文字母数、数字数和空白数：今天发布 SDK v2。

数字支持 2 到 256 个十进制数，整数部分最多 12 位，小数最多 4 位。评分使用定点整数，候选使用 decimal。文字限定 1 到 2048 个非代理字符，无首尾空白及回车。汉字限 U+4E00 至 U+9FFF，英文字母和数字限 ASCII。评分采用正则，候选逐字符分类。逐项检查五个值、五行格式和截断。候选由预定义规则添加本机计算结果供模型参考。没有改写通用聊天提示、开放新工具或自动编写任意代码。

默认开启。启动引擎前设置 DOUGONG_CHAT_QUALITY=0 可关闭质量路由和付费回放，保留运行观察。DOUGONG_HARNESS_CAPTURE=0 关闭两者。核对 status.json 的 process、at、automaticPromotion 和 promotionScope 可确认当前引擎是否加载。

## 统计类窗口、回放与激活

按任务类型、模型、端点、协议、上下文、输出限制和推理档位隔离。按反馈到达顺序收集 12 个去重输入，前 2 个保留，后 10 个开发。数字重排及尾零不构成新输入。未完成、截断或用量不完整使整批失去资格，已冻结输入不能补跑替换。开发集和最近十次各至少失败 3 次才启动。未满批的输入仅保存在进程内，重启后不从用户历史补采。

触发后，原始任务会再次发送到同配置模型，**会消耗模型额度**。先对开发集原版、候选各执行 10 次，通过后保留集各 2 次。仅开发执行结果用于生成策略。每轮最多 24 次任务、300 万 token、1 小时。每任务 12 次请求、420 秒，输出上限 8192。开发质量增益至少 0.05，保留集不得下降，逐项已通过检查不得退步。各阶段耗时比上限 1.5，token 比上限 1.25。按用量计量，未估算货币费用。

仅当 SDK 完成验证、日志回读一致、配置仍匹配并完成本机评测备份后，按版本号原子激活。新会话使用新版本。托管候选最近十次有三次失败时自动回滚，用户取消不计。监控心跳的 healthAlert 是引擎故障指标，与任务正确性分开。

## 本机证据与恢复

默认目录为 ~/.dougong-desktop/auto-harness，自定义会话目录时与会话目录同级。监控每 30 秒更新心跳。observations 和 backups 记录运行指标与 SHA-256 副本，重启校验并补回缺失观察，冲突计入 damaged。quality 下按配置分目录保存 feedback、format、health.json、claims、decisions 和 store。质量记录保存哈希标识、检查结果和用量，不包含聊天正文。原有桌面聊天历史仍按原规则保存。哈希不能保证低熵输入无法被推测。

评测、晋级和回滚快照位于 quality 下各配置目录的 backups 子目录。审计脚本校验文件清单、哈希、版本、配对检查和资源门槛。恢复只写入新目录，避免覆盖运行库。建议先用隔离 HOME 启动恢复副本。副本仅在本机，不能抵御整盘损失。请保留足够磁盘空间，快照不自动过期。

```bash
python3 scripts/audit-chat-quality.py "$snapshot"
python3 scripts/audit-chat-quality.py "$snapshot" --restore-to "$new_directory"
dotnet build src/DougongDesktop.AgentHost -c Release
python3 scripts/check-agenthost-harness.py
python3 scripts/check-chat-quality.py
```

两项检查使用临时 HOME、真实进程与 IPC、本机模拟模型。覆盖反馈、去重、截断不替换、24 次配对、资源拒绝、健康窗口零额外调用、晋级、重启、回滚、恢复副本重新服务和损坏拒绝。

## 真实模型诊断记录

2026-12-16，在隔离 AgentHost 用 glm-5.3-flash 执行公开数据构造的聊天任务。文件大小、季度汇率、短稿三批各 12/12 正确，未触发优化。半年汇率和混排长文均发生输出截断。两条失败输入在独立诊断库预加载计算策略后均答对。首次汇率诊断因配置分组变化仍加载原版，再现截断，按实际加载版本记录。诊断未进入正式评测或用户配置。尚无日常用户流量触发且通过晋级的证据。

## HarnessService 提交分类

在新会话第一条消息中粘贴以下模板。首行须完整匹配。把示例换成 2 至 64 条不同的 Git 提交，使用 40 位小写 SHA 和空格或制表符分隔的常规提交类型。可以使用 `git log -5 --format='%H %s'` 取得输入，粘贴前可自行删除冒号后的正文。

```text
参与进化：请按项目的 Keep a Changelog 约定将以下 Git 提交归入 Added、Fixed、Changed 三组。返回 JSON 对象，每组仅列短提交号，按原顺序，不遗漏，不附说明。
f30b2af18fa4cd8ae2ec8057eb5a96da581d4dd7 feat:
84d45b50884a804d708873c6c136753e09d3b fix:
```

使用「预留验收：」替换「参与进化：」可单独登记一组保留样本。每次另开会话，每组提交互不重叠。前台只交付通过检查的 JSON。宿主按 feat、fix、其余类型分别计算 Added、Fixed、Changed，保留组内顺序、空组及七位短号。模型生成的评分规则先通过独立正反例校准。优化器只能查看开发证据，候选可选择由宿主执行分组规则。普通对话不会进入这个业务。

**登记和回放会使用模型额度。** 首次建立规则也会调用模型。专用客户端无工具权限，glm-5.3-flash 的 Anthropic 协议在未选推理档时关闭 thinking。最近十个独立任务均完成且至少三次失败，并有两个未用保留任务时，后台按上述质量、行为和资源门槛评测。开发通过后才执行保留验收。仅激活通过验证的版本，新会话采用该版本，健康窗口触发退化时回滚。服务在新反馈和引擎启动时推进。关闭方式同上。更换同一端点的密钥后需重启引擎以刷新专用客户端。

`auto-harness/service/<配置哈希>/` 保存规则、规范化输入（提交号和类型）、参考答案、模型输出、反馈、执行记录、版本和交付包。原始输入仍保存在桌面会话历史中。不要公开这些目录。轮次结束或回滚后的本机快照在 `service/backups/<配置哈希>/`。恢复时先核对 ZIP 的 SHA-256 和相邻 .sha256 文件，再解压到全新隔离 HOME 下对应的 `.dougong-desktop/auto-harness/service/<配置哈希>/`，以相同模型配置启动。不要覆盖正在使用的目录。

### 2026-12-16 桌面 IPC 验收

隔离 AgentHost 使用 glm-5.3-flash 和本仓库 6653359 起的 110 个真实提交，按每组 5 条冻结。运行 8ac5af6f12734c04b2923fd89df13819 的开发配对从 0/10 提升到 10/10（耗时 1.075 倍，token 1.076 倍），独立保留从 0/2 提升到 2/2（耗时 0.559 倍，token 1.177 倍）。晋级至修订版 2 后，重启并另开 10 个会话，历史答案全部与 Git 重算结果一致。首批前台调用未计入外层监控的 requests，SDK 逐题用量完整。接线修复后重启批次记录 10 次请求。此验收使用显式发起的任务，未将策略复制到日常配置。回滚通过本地模拟模型的截断注入验证。

```bash
python3 scripts/check-chat-evolution.py
python3 scripts/audit-chat-evolution.py ../dougong/artifacts/desktop-chat/sdk7-first
```

第一项使用 Release 版 AgentHost 和本机模拟模型，第二项需要保留的本机真实验收目录，均不调用付费模型。

## 日常反馈与故障恢复（2026-12-17 本机预览）

运行 `bash scripts/stage-daily-sdk.sh` 从同级 SDK 仓库打包一组独立版本的本机 NuGet 到 artifacts/daily-feed 并构建。可用 DOUGONG_SDK_PATH 指向其他本机 SDK 目录。标记文件 version.txt 存在时使用该预览，移除标记后重新还原、构建即可退回公开 alpha.7。公开版仍提供原有监控和专用进化服务，不包含 Daily。没有发布新 NuGet。

引擎随桌面连接启动。连接中断时桌面客户端在两分钟内最多尝试三次恢复，依次等待 1、2、4 秒，串行重连，重新打开当前会话并刷新列表。不会重新发送任务、工具调用或审批。关闭客户端取消重连。应用关闭期间不提供系统守护服务。设置页的诊断信息读取心跳与端点 PID，超过 90 秒的旧心跳不视为可用。状态在打开设置页和连接状态变化时更新。

日常任务不要求进化前缀。启动前设置 DOUGONG_CHAT_QUALITY=0 可关闭，DOUGONG_HARNESS_CAPTURE=0 关闭整个监控。原有聊天历史仍按桌面设置保存。诊断随 observations 和 SHA-256 备份保存，只新增分类、计数和状态，不新增正文。status.json 的 daily 汇总区分已核实、格式匹配、未判定、不匹配、执行不完整、重试与纠正。普通反馈无额外模型请求、不自动回放、不参与晋级。可核对的请求示例包括“请读取 LICENSE，只返回第1行”“读取 global.json，只输出 sdk.version 字段的值”“运行 dotnet build，只输出退出码”。执行工具仍遵循原审批策略。

四批隔离真实模型 IPC 验收使用普通聊天和仓库文件，共 14 轮、25 次模型请求、11 次工具调用。不同开发快照的记录均保留。3 条按原文件独立核实，5 条严格格式或内容不匹配，6 条证据不足。检测到一次重试和一次纠正。第一批构建任务使用复制的 IPC 源文件，因继承了 SDK 的 XML 文档构建设置而返回非零，模型答对数字但附加了解释。后续独立 Release 任务隔离了构建属性，模型给命令追加了输出语句，原命令退出码不单独采信。模型未报告总 token 数，全部保留为计量不完整。以上是主动发起的实测，未使用用户历史流量。崩溃恢复使用本机模拟模型和真实客户端、宿主进程验证。

```bash
python3 scripts/check-desktop-recovery.py
python3 scripts/audit-daily-feedback.py ../dougong/artifacts/desktop-chat
```

第一项在 macOS 隔离目录测试进程退出和会话恢复。第二项只读本机四批验收目录，按原始会话及工作区独立核对已通过的答案和备份。

## 日常 JSON 自动优化（P1 本机预览）

使用新的本地 SDK 预览包时，默认只做日常诊断。仅在允许将匹配输入和模型输出落盘并发送给同配置模型进行付费回放的独立环境中，在启动 AgentHost 前设置 `DOUGONG_DAILY_JSON_REPLAY=1`。配置、输入、反馈和版本按业务隔离。开关关闭后不恢复该业务的付费工作。该开关不改变旧的提交分类与统计任务配置。

新会话可使用下列两种格式。每次输入 2 到 64 行，行长不超过 512，避免输入私密信息。预留两份互不重叠的独立任务时，在首行前加“预留验收：”。其余匹配输入直接进入前台服务。不同样本不要重复数据行。无关聊天不会自动转成评测任务。

```text
请把以下各行按原顺序转成字符串数组，只输出 JSON 数组。
Debug
Release
```

```text
请将以下键值对转成对象，所有值保留为字符串，只输出 JSON 对象。
platform=macOS
arch=arm64
```

本次验收在隔离目录完成。前台反馈触发同配置配对，原版开发 2/10、保留 1/2，候选分别 10/10 和 2/2，重启后 10/10。SDK 记录位于 docs/auto-harness.md。模拟退化仅用于恢复副本，未改日常用户配置或开启普通聊天自动回放。

### 开发任务验收

本机预览版执行 `bash scripts/stage-daily-sdk.sh` 后，在启动桌面应用前将 `DOUGONG_EDIT_MANIFEST` 指向受信清单的绝对路径。公开 alpha.7 不启用此功能。默认关闭，启用会向当前模型发送开发指令和局部代码，并可触发付费配对。仅使用允许外发的代码。清单含全文件和审核答案，本地证据及备份可能含代码，按项目资料保护。切换清单需要重启宿主。

清单为 UTF-8 JSON 数组，最多 16 MiB、256 项。每项含 File、Line、Instruction、Source、ExpectedSha256，可选 ReviewLine。格式与可复现样本见 SDK 的 docs/auto-harness.md 和 samples/auto-harness-live/freeze_development.py。每题新建会话，先用 `预留验收：开发验收：<File>` 登记独立保留项，再用 `开发验收：<File>` 提交开发任务。File 为清单中的标签。清单缺失、无效、文件未登记时本地返回，不转交普通聊天。不会写入实际项目。

查看 auto-harness/status.json 中 daily.editReplay 与 promotionScope。具体得分以 service 下对应配置的 feedback、executions、store/runs 和 delivery 为准。按模型配置和清单摘要隔离，自动晋级只影响该范围内的新会话。真实验收开发 6/10 → 10/10，保留 2/2 → 2/2，重启后 2/2。本机备份恢复副本完成模拟健康回滚。日常配置保持不变。离线回归运行 `python3 scripts/check-edit-evolution.py`。

### 多文件项目与跨任务配对

使用本机预览 SDK。启动 AgentHost 前设置 `DOUGONG_PROJECT_MANIFEST` 为宿主审核过的 JSON 文件绝对路径，最多 16 MiB。与 `DOUGONG_EDIT_MANIFEST` 同时设置会关闭两种开发路由。清单格式见 SDK 的 HarnessProject 和 samples/auto-harness-live/freeze_projects_v2.py。每个任务有独立的 Id、Requirement、Files、Examples、Tests。代码运行于 Jint 的受限环境，模型可以看到源码和公开样例。不要登记私密工程或不可信清单。付费回放、代码及回执本机留存都只在显式启用后发生。

服务名 code-project。新会话首条用 `预留验收：开发验收：项目ID` 登记两题，再分别用 `开发验收：项目ID` 执行十个独立开发任务。项目 ID 只用于清单查找。结果写入对应服务的 projects、executions、delivery、store/runs。升级或换清单前保留原始清单和本机 ZIP、摘要文件。备份只覆盖服务目录，外置清单由宿主自行保管。

跨任务配对需要当前已晋级的父运行。在同一配置启动新进程，将 `DOUGONG_PROJECT_TRANSFER` 指向另一个绝对路径 JSON 文件（最多 16 KiB）。例如

```json
{"ParentRun":"已验证父运行的32位ID","Domains":{"route-cost":"routing","run-length":"compression"}}
```

在新会话输入 `开发验收：@transfer`。每题会付费执行原版和候选各一次，按领域独立验证，禁止重新使用开发或保留任务。宿主负责确认业务领域确实不同。迁移仅生成报告和备份，不触发额外晋级，未通过不得对外宣称泛化。没有入口配置时不会把该命令交给普通模型。
