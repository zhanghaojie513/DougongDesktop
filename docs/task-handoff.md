# 任务交接

在「设置 → 通用设置 → 任务交接」把当前会话的进度整理为可审阅的记录，再启动新会话接续。

## 操作流程

1. 在需要交接的工作区打开原会话，等待当前回合结束。
2. 点击「生成交接草稿」。目标、进度和历史检查来自实际会话日志，并保留记录序号和原文摘录。
3. 审阅目标与进度，补齐完成条件、遗留事项、阻塞原因、下一步。未执行检查命令与相对文件路径按行填写，关联决策使用 `决策ID@修订号`。
4. 可先保存草稿；审阅后点击「确认保存交接」。已确认版本只读，历史检查的通过/失败结论不能在表单中修改。
5. 点击「检查后接续」，查看 Git 分支、HEAD、工作区及文件内容变化，核对关联决策和未执行检查。出现差异或待核实事项时，先勾选确认。
6. 点击「新建会话并接续」。引擎立即再次核对；检查后已核对文件、历史检查证据或来源可用性变化会使旧确认失效，需重新检查。成功后打开新会话，将已确认交接作为首条输入，使用正常模型、工具和审批流程继续。

历史通过只表示原会话记录，新的会话仍需核实当前文件和必要检查。草稿生成器不会猜测完成条件和下一步；助手文字中的“通过”也不会被当成真实工具退出码。

## 数据与边界

交接日志保存于 `~/.dougong-desktop/task-handoffs.jsonl`，项目决策继续使用独立日志。工作区之间隔离，修改使用精确修订号，日志持有单写者租约。来源会话消失时仍可查看保留的摘录，但接续检查会明确提示人工核实。

复核覆盖 Git 状态、已修改/未跟踪文件及显式引用文件，最多 100 个文件、每文件 4 MiB。未记录的干净文件不属于快照范围。非 Git 工作区及读取受限的文件会显示待核实事项。交接使用本地记录，不依赖外接记忆服务，也不复制原会话全部历史。

重复投递同一个接续请求会打开同一个新会话。新会话首条交接输入写入元数据，便于创建后尚未提交输入时恢复。实际执行后的工具结果仍通过正常会话日志保留。

## 本地集成与验证

任务交接自 SDK `0.2.0-alpha.4` 提供；当前桌面端已升级到待发布的 `0.2.0-alpha.5`，请先按 [上下文集成说明](task-context.md) 生成本地包，再恢复。

```bash
# Dougong Desktop 仓库
dotnet restore DougongDesktop.slnx --source ../dougong/artifacts/task-context-release --source https://api.nuget.org/v3/index.json
dotnet build DougongDesktop.slnx -c Release --no-restore
dotnet run --project tests/DougongDesktop.TaskHandoff.Checks -c Release --no-build
```

联调尚未发布的 SDK 改动时，可在同组 dougong 仓库执行 `dotnet pack Dougong.slnx -c Release -o artifacts/task-handoff`，再向 restore 添加 `--source ../dougong/artifacts/task-handoff`。新改动请使用独立预览版本号，避免与已发布包复用版本。

运行 `-- --render` 可输出 `/tmp/dougong-task-handoff-preview.png`。`-- --break=review-token` 会把过期凭据替换为新凭据，使预期拒绝断言失败，用于证明检查能发现失效保护的缺失。全部检查已接入 `scripts/all-checks.sh`。

## 界面组件参考

页面沿用 Arc 原生控件和间距令牌，使用属性如下。

- [Textarea](https://docs.tkcode.si/components/textarea.api.md)：`Label`、`Text`、`IsReadOnly`、`ErrorMessage`。
- [Button](https://docs.tkcode.si/components/button.api.md)：`Content`、`Variant`，配合 Avalonia 的可见/可用状态和点击事件。
- [Switch](https://docs.tkcode.si/components/switch.api.md)：`IsChecked`，并提供可访问名称。

确认表单和接续面板分阶段显示，使用 `Space2`、`Space3` 间距令牌，无自定义颜色和动画。
