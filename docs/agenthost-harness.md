# AgentHost 聊天质量与本机监控

桌面应用通过 EngineClient 启动独立 AgentHost。每个引擎进程启动一个 DesktopHarnessMonitor，退出时停止。已有进程不会热加载新程序集。界面关闭后若引擎仍在运行，监控也会继续。无需登录项或额外服务。

主会话使用 Dougong.Evolution 0.3.0-alpha.2 的 HarnessLiveCapture。普通聊天沿用原有运行时。用户明确要求“只输出 JSON 对象”等格式时，额外检查最终文本的 JSON 语法和顶层类型。这不能证明内容正确，不会据此晋级。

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

## 日常反馈与故障恢复

桌面端默认从 nuget.org 使用 `0.3.0-alpha.2`。日常评价、JSON 回放、开发任务路由，以及共识验证、独立评分、局部/双模块修复经验复用、仓库修复入口和 Auto Harness 编排器（`AutoHarnessOrchestrator` + `HarnessHostActivationGate`）均已随公开包直接编译（不再需要本机 `DOUGONG_CONSENSUS_PREVIEW` 预览宏）。普通构建不读取旧的 `artifacts/daily-feed/version.txt`。如需联调未发布的 SDK，可用 `bash scripts/stage-daily-sdk.sh` 指定一次性本地包源，下一次常规 `dotnet build DougongDesktop.slnx -c Release` 会重新还原公开版本。

引擎随桌面连接启动。连接中断时桌面客户端在两分钟内最多尝试三次恢复，依次等待 1、2、4 秒，串行重连，重新打开当前会话并刷新列表。不会重新发送任务、工具调用或审批。关闭客户端取消重连。应用关闭期间不提供系统守护服务。设置页的诊断信息读取心跳与端点 PID，超过 90 秒的旧心跳不视为可用。状态在打开设置页和连接状态变化时更新。

日常任务不要求进化前缀。启动前设置 DOUGONG_CHAT_QUALITY=0 可关闭，DOUGONG_HARNESS_CAPTURE=0 关闭整个监控。原有聊天历史仍按桌面设置保存。诊断随 observations 和 SHA-256 备份保存，只新增分类、计数和状态，不新增正文。status.json 的 daily 汇总区分已核实、格式匹配、未判定、不匹配、执行不完整、重试与纠正。普通反馈无额外模型请求、不自动回放、不参与晋级。可核对的请求示例包括“请读取 LICENSE，只返回第1行”“读取 global.json，只输出 sdk.version 字段的值”“运行 dotnet build，只输出退出码”。执行工具仍遵循原审批策略。

四批隔离真实模型 IPC 验收使用普通聊天和仓库文件，共 14 轮、25 次模型请求、11 次工具调用。不同开发快照的记录均保留。3 条按原文件独立核实，5 条严格格式或内容不匹配，6 条证据不足。检测到一次重试和一次纠正。第一批构建任务使用复制的 IPC 源文件，因继承了 SDK 的 XML 文档构建设置而返回非零，模型答对数字但附加了解释。后续独立 Release 任务隔离了构建属性，模型给命令追加了输出语句，原命令退出码不单独采信。模型未报告总 token 数，全部保留为计量不完整。以上是主动发起的实测，未使用用户历史流量。崩溃恢复使用本机模拟模型和真实客户端、宿主进程验证。

```bash
python3 scripts/check-desktop-recovery.py
python3 scripts/audit-daily-feedback.py ../dougong/artifacts/desktop-chat
```

第一项在 macOS 隔离目录测试进程退出和会话恢复。第二项只读本机四批验收目录，按原始会话及工作区独立核对已通过的答案和备份。

## 日常 JSON 自动优化

默认只做日常诊断。仅在允许将匹配输入和模型输出落盘并发送给同配置模型进行付费回放的独立环境中，在启动 AgentHost 前设置 `DOUGONG_DAILY_JSON_REPLAY=1`。配置、输入、反馈和版本按业务隔离。开关关闭后不恢复该业务的付费工作。该开关不改变旧的提交分类与统计任务配置。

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

2026-12-18 使用 0.2.0-alpha.8 在隔离目录完成实测验收（运行 9c48345832364ac7979d8fc7914e6969）。前台 10 题反馈 3/10 通过并触发同配置配对，原版开发 5/10 → 候选 10/10（耗时 0.935 倍，token 0.919 倍），独立保留 1/2 → 2/2（耗时 1.095 倍，token 1.000 倍），晋级至修订版 2；重启后连续 10 题全部通过（10/10），备份恢复副本模拟退化后回滚至修订版 3。未改日常用户配置或开启普通聊天自动回放。

### 开发任务验收

在启动桌面应用前将 `DOUGONG_EDIT_MANIFEST` 指向受信清单的绝对路径。默认关闭，启用会向当前模型发送开发指令和局部代码，并可触发付费配对。仅使用允许外发的代码。清单含全文件和审核答案，本地证据及备份可能含代码，按项目资料保护。切换清单需要重启宿主。

清单为 UTF-8 JSON 数组，最多 16 MiB、256 项。每项含 File、Line、Instruction、Source、ExpectedSha256，可选 ReviewLine。格式与可复现样本见 SDK 的 docs/auto-harness.md 和 samples/auto-harness-live/freeze_development.py。每题新建会话，先用 `预留验收：开发验收：<File>` 登记独立保留项，再用 `开发验收：<File>` 提交开发任务。File 为清单中的标签。清单缺失、无效、文件未登记时本地返回，不转交普通聊天。不会写入实际项目。

查看 auto-harness/status.json 中 daily.editReplay 与 promotionScope。具体得分以 service 下对应配置的 feedback、executions、store/runs 和 delivery 为准。按模型配置和清单摘要隔离，自动晋级只影响该范围内的新会话。真实验收开发 6/10 → 10/10，保留 2/2 → 2/2，重启后 2/2。本机备份恢复副本完成模拟健康回滚。日常配置保持不变。离线回归运行 `python3 scripts/check-edit-evolution.py`。

### 多文件项目与跨任务配对

启动 AgentHost 前设置 `DOUGONG_PROJECT_MANIFEST` 为宿主审核过的 JSON 文件绝对路径，最多 16 MiB。与 `DOUGONG_EDIT_MANIFEST` 同时设置会关闭两种开发路由。清单格式见 SDK 的 HarnessProject 和 samples/auto-harness-live/freeze_projects_v2.py。每个任务有独立的 Id、Requirement、Files、Examples、Tests。代码运行于 Jint 的受限环境，模型可以看到源码和公开样例。不要登记私密工程或不可信清单。付费回放、代码及回执本机留存都只在显式启用后发生。

服务名 code-project。新会话首条用 `预留验收：开发验收：项目ID` 登记两题，再分别用 `开发验收：项目ID` 执行十个独立开发任务。项目 ID 只用于清单查找。结果写入对应服务的 projects、executions、delivery、store/runs。升级或换清单前保留原始清单和本机 ZIP、摘要文件。备份只覆盖服务目录，外置清单由宿主自行保管。

跨任务配对需要当前已晋级的父运行。在同一配置启动新进程，将 `DOUGONG_PROJECT_TRANSFER` 指向另一个绝对路径 JSON 文件（最多 16 KiB）。例如

```json
{"ParentRun":"已验证父运行的32位ID","Domains":{"route-cost":"routing","run-length":"compression"}}
```

在新会话输入 `开发验收：@transfer`。每题会付费执行原版和候选各一次，按领域独立验证，禁止重新使用开发或保留任务。宿主负责确认业务领域确实不同。迁移仅生成报告和备份，不触发额外晋级，未通过不得对外宣称泛化。没有入口配置时不会把该命令交给普通模型。

### 多模块任务的补充行为检查

SDK 支持在 `DOUGONG_PROJECT_MANIFEST` 的公开 `Examples` 中设置 `Relation`。宿主需先确认业务满足相应关系。可选值为 `rename-symbol`（字符重命名）、`permutation`（排列不影响结果）、`idempotent`（整组重复或每项重复均不影响结果）。私有 `Tests` 不可声明关系。未声明时沿用原流程。

AgentHost 在隔离任务中把初始代码、公开样例交给 SDK。SDK 生成反例并重新检查提交，启用分阶段工作流后可在提交前纠正一次。失败时桌面端显示拒绝提示。本机服务目录中的 `boundaries/<evidenceId>.json` 记录派生样例、初始失败索引、被拒提交的索引和最终通过数。请同时核对 `executions` 中的行为、来源、回执和实际用量。此入口仅适用于登记的 JavaScript 任务，不会遍历或改写当前工作区。

### 自动推断公开样例关系

将 `DOUGONG_PROJECT_MANIFEST` 指向未标注的新项目 JSON，`DOUGONG_PROJECT_HISTORY` 指向受信任的本机开发证据 JSON，两者都使用绝对路径。历史文件最多 4 MiB，由 SDK 的 `ReadDevelopmentHistoryAsync` 从上一批已登记的前台记录导出。文件含提交代码，勿放入公开仓库。未配置历史时保持原清单行为，空数组可用于只依赖公开样例的整数数组任务。错误配置会停用项目入口。

AgentHost 在读取清单时调用 `HarnessProjectCatalog.WithInference`，运行中不会根据保留验收结果重新选择检查。每条已启用的补充检查在本机 `boundaries/<evidenceId>.json` 保存决策来源。可核对模块、种子索引、佐证样例索引和历史证据 ID。只有一个文本样例时，SDK 会在原代码上运行两个基本多文种平面字符对照，佐证索引为空。该模式只适用于授权的登记任务。

### 自动生成可执行验证器

AgentHost 启动时可配置 `DOUGONG_PROJECT_SYNTHESIS=1` 和 `DOUGONG_PROJECT_MANIFEST`（绝对路径）。SDK 在登记多模块任务前，从公开整数数组样例中寻找追加一项前后的对应关系，枚举短表达式并用未参与拟合的公开样例验证。无需在任务中填写公式或关系名。若另有 `DOUGONG_PROJECT_HISTORY`，未生成程序的其他模块可继续使用历史推断。不开启这一选项时沿用现有路径。

建议每个目标模块提供两组不同起点的连续前缀，包含正负变化及正负极值。至少要有八对前缀，最后约三分之一用于确认。证据不足时保留原有检查。执行记录中的 `boundaries/<evidenceId>.json` 含程序、初始失败和提交结果。程序以前缀 `append-v1:` 标识，作用于登记的整数数组任务。原始清单和本机配置由宿主管理，不自动读取日常聊天。

### 结构化任务与工具顺序验收

AgentHost 使用绝对路径 `DOUGONG_PROJECT_MANIFEST` 并开启 `DOUGONG_PROJECT_SYNTHESIS=1` 后，SDK 可从公开样例学习逐码点字符串映射、对象分组归并和状态转换。可选的 `DOUGONG_PROJECT_HISTORY` 为其他模块补充历史推断。不要同时指定单文件编辑清单。

可将 `DOUGONG_PROJECT_TOOL_HISTORY` 指向本机受信的宿主评测数组（绝对路径，最多 4 MiB，3 至 32 份不同且通过的记录）。历史轨迹必须具有一致的工具顺序。空数组或无效历史会停用该项目清单。每次执行在服务目录的 `tool-paths/` 留存顺序与核验结果，`boundaries/` 保存派生检查。桌面实测覆盖 inspect_project → submit_project，允许一次宿主确认未生效的重试。模型最终回执另行评分。

2026-12-18 隔离 IPC 验收中开发完整通过 2/10 → 9/10，保留 0/2 → 2/2，隔离库晋级至修订版 2。物流任务 parcel 的下游状态判断退步，跨业务迁移被拒。恢复副本模拟退化后回滚至修订版 3。未修改日常应用进程。

### 跨模块与工具数据依赖

AgentHost 启动前，在已有项目清单、合成开关及受信工具历史的基础上，将 `DOUGONG_PROJECT_WITNESSES` 设为本机绝对路径，指向与历史一一对应的 HarnessProjectWitness 数组（最多 4 MiB）。每项含 evidenceId、files、examples、receipt。文件会含代码和工具回执，应留在本机。缺少对应历史或校验不一致时停用该清单，未设置时沿用原路径。

SDK 从公开样例或受限需求语句推断单跳组合，在 boundaries/ 记录 flow-v1 反例。工具侧从历史推断复制和 SHA256 依赖，实时核对读入文件、实际提交及回执，tool-data/ 只保存依赖、摘要和通过状态。模型最终回执另行严格匹配。该功能限已登记开发任务，未开启普通聊天数据上传。

### 多跳分支与失败恢复

本机 AgentHost 的开发验收沿用项目清单、合成开关、工具历史及见证文件。启用 `DOUGONG_PROJECT_REQUIRE_GRAPH=1` 后，SDK 要求所有任务都能从公开样例重建多跳路径，否则停用该清单。可将 `DOUGONG_PROJECT_RECOVERY_HISTORY` 指向本机受信的评测数组（绝对路径，不超过 4 MiB），直接成功与首次提交未生效后修正成功各至少三份。协议不一致或无法确认时拒绝载入。

`boundaries/` 中的 faults 记录出错模块及可能受影响的下游。draftDigest 记录完整草案的摘要，draftMatched 标明最终提交是否逐字采用。模型仍需主动提交全部模块。完整状态表可在候选检查时编译草案，部分状态表仅在首次拒绝后提供待复核建议。未知边不会成为验证答案。工具侧 `recovery/` 区分正常提交、一次拒绝后修复、超限、未经确认的重复及最终交付偏差。回执恢复只读原始记录，不重复调用工具，不改历史评分。

这些设置面向登记的隔离开发任务。日常聊天不自动转为开发训练任务。

### 开放式编程任务

在独立 AgentHost 配置目录中使用以下入口。保持日常聊天与验收数据隔离。

- 生成阶段仅将 `DOUGONG_PROJECT_AUTHOR` 指向公开请求数组的绝对路径，清空项目与编辑清单。新会话输入 `开发验收：@author/<id>`。产物保存在该服务的 verifiers 目录。
- 主评测阶段使用单独的配置目录。设置 `DOUGONG_PROJECT_REQUIRE_OPEN=1`，使用包含 OpenVerifier 的受信项目清单、既有工具历史与见证、恢复历史和合成开关，关闭图覆盖要求。普通项目开发和预留入口保持不变。
- 独立修复阶段使用只含已提交开发快照的另一份清单。显式设置 `DOUGONG_PROJECT_REPAIR=1`，在新会话输入 `开发验收：@repair/<id>`。repairs 目录只记录通过差分检查的替换内容或失败计数。未覆盖原文件，不改变评测结果与活动版本。禁止用保留任务作为修复输入。

### 只读恢复开发任务的提交回执

仅适用于启用了开放式编程和已验证恢复历史的项目。模型已提交正确代码但改写了工具回执时，宿主可以单独授权把原始回执交付给新会话。回执包含完整代码，默认关闭。

1. 审核目标前台任务及最终工具回执。将获准的 32 位小写 evidenceId 和原始回执的 SHA-256 大写十六进制摘要写入受信 JSON 对象，键为 evidenceId，值为摘要。不要自动批准所有记录。
2. 令 `DOUGONG_PROJECT_RECEIPTS` 指向该文件的绝对路径。保留原有项目清单、模型配置、工具历史和服务目录。重启 AgentHost。
3. 在新会话输入 `开发验收：@receipt/<evidenceId>`。宿主核对前台反馈、执行记录、绑定和输出摘要，重新运行公开、独立和差分检查，再交由 SDK 校验工具轨迹及回执摘要。只有全部匹配才返回原件。不会重发工具调用、改写评分或触发晋级。

2026-12-18 隔离实测中，开放式验证器生成覆盖 `diamond` 与 `run-length-encoding` 两道新题；主评测两题提交代码均通过全部公开与差分检查，但因模型转述回执与原件不一致判失败，授权后通过 `@receipt/<evidenceId>` 均只读恢复原件（哈希与原始工具结果一致，未授权请求被拒）。独立修复验收中 `say` 由 13/17 提升至 17/17，`transpose` 补丁未通过检查被拦截，`isbn-verifier` 维持 19/19。

### 无参考实现的诊断预览

在相邻 SDK 仓库使用新版源码时，以 `bash scripts/stage-daily-sdk.sh` 构建本机预览。正式 alpha.8 不提供此功能。仅在隔离的 AgentHost 中使用，启用聊天质量与采集，设置 `DOUGONG_PROJECT_CONSENSUS=1`。

1. 将 `DOUGONG_PROJECT_AUTHOR` 指向仅含 Id、Requirement、Examples 的 JSON 数组绝对路径。新会话输入 `开发验收：@author/<id>`。每题最多 8 次模型请求，生成器和验证程序保存在本机 service 目录下的 verifiers 中。
2. 关闭作者进程，将对应 JSON 作为项目的 OpenVerifier，保留空 Oracle。纯诊断时将 Tests 设为 []。重新启动独立宿主，清除作者、历史、依赖与合成配置，设置 `DOUGONG_PROJECT_MANIFEST` 为清单绝对路径、`DOUGONG_PROJECT_REQUIRE_OPEN=1`、`DOUGONG_PROJECT_REPAIR=1`。新会话输入 `开发验收：@repair/<id>`。
3. 在 repairs 目录检查原文件摘要、退步数和建议代码。无独立评分的补丁仅供审阅。不得用同模型的共识代替晋级验收。含独立评分的任务仍走原有轨迹和依赖校验。

### 独立评分预览

沿用独立的预览 AgentHost 和项目合成入口，开启聊天质量、采集、DOUGONG_PROJECT_REQUIRE_OPEN 与 DOUGONG_PROJECT_SYNTHESIS。保持工具历史、依赖见证及恢复历史配置。将 DOUGONG_PROJECT_MANIFEST 指向公开任务文件，关闭作者、关系历史和状态图模式。

另外设置 DOUGONG_INDEPENDENT_CASES 为独立结果文件绝对路径，DOUGONG_INDEPENDENT_SHA256 为预先批准的文件 SHA-256 大写十六进制值。批准值应保存在模型不可写的启动配置中。每个项目的 Tests 为空。独立文件的每条记录包含 Id、Source、Requirement、Cases。每题前两条公开，随后六条可提供反馈，剩余至少四条独立评分。证据缺失、冲突或被改写时拒绝加载，不回退到模型自评。

在新会话中先用“预留验收：开发验收：任务名”登记两个保留任务，再以“开发验收：任务名”运行十个不同开发任务。达到失败窗口后服务自动配对。通过门槛仅晋级本机隔离的 Harness 版本。原始评分、回放数据和备份均留在本机。正式 alpha.8 构建不支持此入口。

在上述独立评分预览中设置 `DOUGONG_STRUCTURAL_REVIEW=1` 可启用 SDK 的结构检查和精简重试反馈。候选工作流仅在首次提交被拒后允许一次更正。长输入和输出可能只显示片段，偏移量按 JSON 字符串计算。不得据此推断完整用例已通过。工具回执仍需包含完整源码，独立评分用例不会发送给模型。切换 SDK 版本时使用独立的预览目录，避免混用不同版本的反馈。

局部修复预览需要在上述配置中同时设置 `DOUGONG_REPAIR_EXPERIENCE`（历史摘要绝对路径）和 `DOUGONG_REPAIR_SHA256`（经批准的大写 SHA-256），并使用包含 WithRepairExperience 的本地 SDK 预览包。缺少任一值、摘要不符或任务重叠时拒绝加载。历史输入应来自已结束的其他批次。SDK 在提交前按已记账用量收紧生成上限，首次拒绝后允许用唯一文本片段替换。边界记录中的 repairMatches、limits 和 localEdit 分别表示匹配条数、请求输出上限和是否尝试局部修改。是否通过以执行评分为准。日常配置不默认启用。

### P0 预检与诊断记录

本地预览版 AgentHost 经上述独立评分入口加载 SDK，无需更换日常桌面实例。模型只能看到当前公开输入、受限的修复建议和重试反馈。首次被拒时，SDK 会在隔离环境中验证单处改动。只有能修复全部共享失败且保持原先通过项的唯一补丁才返回给模型，是否提交仍由模型决定。私有验收继续在提交后执行。

在独立预览目录的服务根目录下，attempts 保存评分前的请求与提交快照，boundaries 保存共享检查和重试信息，executions 保存结果，projects 保存已提交代码。按同一 evidenceId 关联。interrupted 保存宿主仍能落盘的异常记录。原始响应和代码可能含敏感信息，不应上传整个配置目录或将完整日志作为下一轮模型输入。跨批只使用经过筛选的历史摘要与单独保管的摘要值。

### P1 双文件经验复用（本机预览）

在显式启用本地 SDK 预览的 AgentHost 上，独立评分项目清单全部为双文件并启用 `DOUGONG_STRUCTURAL_REVIEW=1` 时，`DOUGONG_REPAIR_EXPERIENCE` 和 `DOUGONG_REPAIR_SHA256` 指向经审核的模块经验文件及其固定摘要。单文件仍使用原数值经验格式。两种格式不可混用。工具历史、来源见证和恢复历史继续必需。

模块经验含历史源码，宿主必须确认允许将匹配函数交给模型，不能直接导入日常用户会话。SDK 在检查项目和首次拒绝后验证候选，保留已通过的提交文件。模型仍要显式提交两份代码。查看隔离实例的 boundaries 中的 draftDigest 和 draftMatched 可区分给出建议与逐字采用。晋级只由独立评测决定。日常实例和默认 alpha.8 配置未变。

## 仓库修复预览

隔离预览实例通过 DOUGONG_REPOSITORY_BATCH 与 DOUGONG_REPOSITORY_SHA256 固定可信清单和摘要。开发验收入口使用 `@repository/baseline/<id>` 或 `@repository/candidate/<id>`。候选在 SDK 内对模型返回的行范围执行结构预检。原始请求与隔离补丁分别保存，检查结果不回传模型。ReviewReady 只表示可以审阅。Avro 保留集超出耗时门槛，日常实例未启用。

同一预览环境可以通过 DOUGONG_REPOSITORY_POLICY_STORE 指向独立策略库的绝对路径。新会话的 `@repository/active/<id>` 固定读取活动版本并验证清单摘要，证据按活动版本分目录。第二批已在本机策略库晋级，后续迁移未通过。`@repository/preflight/<id>` 单独试用迁移后的参数修复，证据与正式候选隔离。两个入口都不写回源仓库。

`@repository/binding/<id>` 在参数预检后增加 SDK 绑定检查，证据写入独立的 repository-binding 目录。`@repository/active/<id>` 校验清单摘要后按策略版本读取经验复用、参数预检及绑定检查设置。Thrift 的隔离策略库已晋级至第 2 版，但迁移未通过，未切换日常配置。

## Auto Harness 证据诊断、跨会话编排与脱敏工单（0.3.0-alpha.2）

用户通过界面提交消息或会话反馈（`feedback/submit`）时，`DesktopHarnessMonitor` 将评价写入会话伴生文件 `<session>.jsonl.feedback`（使用 SDK `JsonlMessageFeedbackStore`，不写入主会话日志、不进入模型上下文）。收到负面反馈且未关闭 `DOUGONG_CHAT_QUALITY` 时，后台调度 SDK `0.3.0-alpha.2` 的 `AutoHarnessOrchestrator` + `EvidenceHarnessDiagnoser`（纯本地基于已提交工具/构建记录分流与聚类，零模型调用、不自动激活任何版本），并在 `auto-harness/` 下持久化：

- `intake/stats.json`：累计调度轮次、工作项与跨会话聚类计数（非敏感汇总指标及 `dispatched` / `activationGate` 同步至 `status.json` 的 `intake` 字段）。
- `intake/aggregate.json`：由 `AutoHarnessAggregator` 生成的跨会话信号汇总与重复问题聚类（`sessions >= 2`）。
- `clusters/<clusterId>/{claim,work-order,result}.json`：由 `AutoHarnessOrchestrator` 维护的跨会话聚类持久化认领与防重复派发记录。
- `intake/orchestration.json` 与 `intake/staged/{application,sdk}/<clusterId>.json`：按路由落盘的脱敏待审工单（经过 `HarnessEvidenceRedaction.Redact` 过滤密钥与邮箱，`activated: false`），所有可执行扩展（`agent-plugin.v1`）激活均需通过 `DesktopHarnessMonitor.CreateActivationGate`（`HarnessHostActivationGate`，默认 fail-closed 拒绝）。
- `intake/draft-tasks.json`：由 `HarnessTaskFactory` 从失败回合提取并脱敏的待审评测任务草稿；原始证据快照保留在私密工作项目录中。
- `bundles/` 与 `packages/`：由 SDK `HarnessBundleStore` 与 `HarnessExtensionPackages` 维护的不可变能力包、已验证候选评测记录（`bundles/candidates/<name>/<hash>.json`）和 SHA-256 校验后的 `agent-plugin.v1` 扩展包。仅当宿主操作者在桌面端管理页显式填写审批理由并经 `HarnessHostActivationGate`（CAS 激活）批准后，新会话才会通过 `SessionComposer` → `DesktopHarnessMonitor.AttachActivePluginsAsync` 在可回收 `AssemblyLoadContext` 中加载该插件，支持扩展工具（自动阻止遮蔽宿主内置工具与重复注册、遵守 `AllowedToolIds`）、`IToolInterceptor`、动态 `UserContext` 与 `EvaluateCompletionWithPluginAsync` 完成检查，并在会话关闭时卸载释放。
- 桌面端审阅与审批入口：IPC 新增 `harness/overview`（`GetHarnessOverviewCommand` → `HarnessOverviewEvent`）与 `harness/review`（`ReviewHarnessCommand`，支持 `run-intake`、`reject-work-order`、`approve-activate`、`rollback-bundle`、`launch-campaign` 显式登记 `agentic-patch` / `meta-harness` 演练目标）；AwAUI 在管理页「任务中心 → Auto Harness」提供独立面板，Avalonia 在「设置 → 通用 → Auto Harness 审阅与激活门禁」提供同等管理面板。

离线回归验证包含在 `python3 scripts/check-agenthost-harness.py`、`DougongDesktop.Architecture.Checks` 与 `DougongDesktop.AwA.Headless.Checks`。
