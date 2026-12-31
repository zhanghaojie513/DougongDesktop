using AwA.Arc;
using AwAUI.UI;

namespace DougongDesktop.AwAFrontend;

public sealed partial class ManagementPage
{
    private HarnessOverviewEvent? _harnessOverview;

    private void RequestHarnessReview(
        string action,
        string? targetId = null,
        string? versionHash = null,
        string? reason = null,
        string? campaignKind = null,
        string? repositoryPath = null,
        string? allowedFilesCsv = null,
        string? checkCommand = null,
        string? pluginSpec = null,
        string? githubRepo = null)
    {
        if (Busy || !Model.Connected) return;
        var allowed = string.IsNullOrWhiteSpace(allowedFilesCsv)
            ? null
            : allowedFilesCsv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        string? bundleName = null, entryPoint = null, artifactDir = null;
        IReadOnlyList<string>? artifactFiles = null;
        if (!string.IsNullOrWhiteSpace(pluginSpec))
        {
            var parts = pluginSpec.Split('|', StringSplitOptions.TrimEntries);
            if (parts.Length >= 1 && parts[0].Length > 0) bundleName = parts[0];
            if (parts.Length >= 2 && parts[1].Length > 0) entryPoint = parts[1];
            if (parts.Length >= 3 && parts[2].Length > 0) artifactDir = parts[2];
            if (parts.Length >= 4 && parts[3].Length > 0)
                artifactFiles = parts[3].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        }
        Send(new ReviewHarnessCommand
        {
            RequestId = Id(),
            Action = action,
            TargetId = targetId,
            VersionHash = versionHash,
            Reason = reason,
            CampaignKind = campaignKind,
            RepositoryPath = repositoryPath,
            AllowedFiles = allowed,
            CheckCommand = string.IsNullOrWhiteSpace(checkCommand) ? null : checkCommand.Trim(),
            BundleName = bundleName,
            EntryPoint = entryPoint,
            ArtifactDirectory = artifactDir,
            ArtifactFiles = artifactFiles,
            GitHubRepository = string.IsNullOrWhiteSpace(githubRepo) ? null : githubRepo.Trim(),
        });
    }

    private void HarnessSettings(List<Node> content)
    {
        var overview = _harnessOverview ?? _data as HarnessOverviewEvent;
        if (overview is null)
        {
            BuildSectionPlaceholder(content);
            return;
        }

        if (!string.IsNullOrWhiteSpace(overview.Error))
            content.Add(new Alert { Tone = AlertTone.Danger, Description = overview.Error });
        if (!string.IsNullOrWhiteSpace(overview.Message))
            content.Add(new Alert { Tone = AlertTone.Success, Description = overview.Message });

        var summary = new List<Node>
        {
            Row(
                new Badge { Variant = overview.Enabled ? BadgeVariant.Success : BadgeVariant.Secondary,
                    Children = [new Text(overview.Enabled ? "运行中" : "已停用")] },
                new Badge { Variant = BadgeVariant.Secondary, Children = [new Text($"隔离 · {overview.IsolationMode}")] },
                new Badge { Variant = overview.SemanticDiagnosisEnabled ? BadgeVariant.Success : BadgeVariant.Secondary,
                    Children = [new Text(overview.SemanticDiagnosisEnabled ? "语义诊断 · 已开启" : "语义诊断 · 纯规则")] },
                new Badge { Variant = BadgeVariant.Secondary, Children = [new Text($"门禁 · {overview.ActivationGate}")] },
                new Badge { Variant = BadgeVariant.Secondary, Children = [new Text($"扩展契约 · {overview.ExtensionContract}")] }),
            Note($"调度 {overview.IntakeRuns} 轮 · 会话 {overview.IntakeSessions} · 工作项 {overview.WorkItems} · 跨会话聚类 {overview.Clusters} · 已暂存工单 {overview.Dispatched} · 脱敏草稿 {overview.DraftTasks} · 插件自动回滚 {overview.PluginAutoRollbacks} · 反思账本 {overview.ReflectionScopes}" +
                (overview.LastRunUtc is { } last ? $" · 最近调度 {last.LocalDateTime:g}" : "")),
            Note("所有候选能力包与插件必须经显式人工审批理由并通过宿主 HarnessHostActivationGate（CAS 修订校验）方可激活；纯本地诊断不消耗模型额度。"),
            Row(
                Btn("立即运行诊断调度", () => RequestHarnessReview("run-intake"), "harness-run-intake",
                    primary: true, disabled: Busy || !Model.Connected || !overview.Enabled),
                Btn(overview.SemanticDiagnosisEnabled ? "关闭语义归因诊断" : "开启语义归因诊断",
                    () => RequestHarnessReview("toggle-semantic-diagnosis"), "harness-toggle-semantic",
                    disabled: Busy || !Model.Connected))
        };
        content.Add(Block("Auto Harness 编排总览", [..summary]));

        var reviewInputs = new List<Node>
        {
            Field("harness-reason", "审阅 / 审批 / 回滚理由（激活、拒绝、回滚、发起演练与 Draft PR 必填）"),
            Field("harness-repo", "隔离演练目标 Git 仓库路径（可选，留空仅登记人工请求）"),
            Field("harness-allowed", "允许修改文件（逗号分隔，与校验命令一起填可触发真实隔离战役）"),
            Field("harness-check", "基线失败校验命令（可选，如 python3 test_calc.py）"),
            Field("harness-plugin-spec", "插件战役参数（可选，格式 bundleName|entry.dll|artifactDir|可选文件列表）"),
            Field("harness-github-repo", "GitHub Draft PR 目标仓库（可选，格式 owner/repo）")
        };
        content.Add(Block("审阅与门禁凭证", [..reviewInputs]));

        var pluginNodes = new List<Node>();
        if (overview.ActivePlugins.Count == 0)
        {
            pluginNodes.Add(new EmptyState
            {
                Title = "当前活动会话未挂载扩展",
                Description = "批准并激活含 agent-plugin.v1 的能力包后，新会话将自动在可回收 ALC 中挂载其工具、拦截器、动态上下文与完成检查。"
            });
        }
        else
        {
            foreach (var plugin in overview.ActivePlugins)
            {
                var iso = plugin.WorkerProcessId is { } pid ? $"{plugin.IsolationMode} PID={pid}" : plugin.IsolationMode;
                var card = Box("dg-admin-item",
                    Row(new Badge { Variant = BadgeVariant.Success, Children = [new Text(plugin.PluginName)] },
                        new Badge { Variant = BadgeVariant.Secondary, Children = [new Text(iso)] },
                        Note($"包 {plugin.BundleName} · 会话 {plugin.SessionId}"),
                        CopyIconBtn(plugin.PackageHash, $"复制 {plugin.PluginName} 扩展包哈希")),
                    Note($"工具：{(plugin.ToolIds.Count > 0 ? string.Join(", ", plugin.ToolIds) : "无")} · 拦截器 {plugin.InterceptorCount} · 动态上下文 {(plugin.HasUserContextProvider ? "已启用" : "无")}"),
                    Note($"Bundle {plugin.BundleHash[..Math.Min(12, plugin.BundleHash.Length)]} · Package {plugin.PackageHash[..Math.Min(12, plugin.PackageHash.Length)]}"));
                card.Key = plugin.SessionId + ":" + plugin.BundleName + ":" + plugin.PluginName;
                pluginNodes.Add(card);
            }
        }
        content.Add(Block($"运行时已挂载 agent-plugin.v1 扩展（{overview.ActivePlugins.Count}）", [..pluginNodes]));

        var workOrderNodes = new List<Node>();
        if (overview.WorkOrders.Count == 0)
        {
            workOrderNodes.Add(new EmptyState
            {
                Title = "暂无待审跨会话工单",
                Description = "当至少两个会话出现同类工具/构建失败并收到负面反馈时，AutoHarnessOrchestrator 会在此暂存脱敏工单。"
            });
        }
        else
        {
            foreach (var order in overview.WorkOrders)
            {
                var id = order.ClusterId;
                var detail = new List<Node>
                {
                    Row(new Badge { Variant = order.Status == "Rejected" ? BadgeVariant.Danger : BadgeVariant.Warning,
                            Children = [new Text(order.Status)] },
                        new Badge { Variant = BadgeVariant.Secondary, Children = [new Text($"{order.Lane} · {order.Route}")] },
                        Note($"聚类 {id[..Math.Min(12, id.Length)]} · {order.Sessions} 会话 · {order.WorkItemCount} 工作项"),
                        CopyIconBtn(id, $"复制聚类 ID {id}")),
                    Note($"信号：{order.Signal}")
                };
                if (order.FailureSummaries.Count > 0)
                    detail.Add(Note("失败摘要：" + string.Join(" | ", order.FailureSummaries.Take(3))));
                if (order.DraftTaskPrompts.Count > 0)
                    detail.Add(Note("脱敏任务样例：" + order.DraftTaskPrompts[0]));
                if (!string.IsNullOrWhiteSpace(order.ReviewNote))
                    detail.Add(Note("审阅备注：" + order.ReviewNote));
                detail.Add(Row(
                    Btn("发起 ExecutablePlugin 演练", () => RequestHarnessReview("launch-campaign", id,
                        reason: Get("harness-reason"), campaignKind: "executable-plugin", repositoryPath: Optional("harness-repo"),
                        allowedFilesCsv: Optional("harness-allowed"), checkCommand: Optional("harness-check"),
                        pluginSpec: Optional("harness-plugin-spec")),
                        "harness-launch-plugin", primary: true, disabled: Busy || !Model.Connected),
                    Btn("发起 AgenticPatch 演练", () => RequestHarnessReview("launch-campaign", id,
                        reason: Get("harness-reason"), campaignKind: "agentic-patch", repositoryPath: Optional("harness-repo"),
                        allowedFilesCsv: Optional("harness-allowed"), checkCommand: Optional("harness-check")),
                        "harness-launch-agentic", disabled: Busy || !Model.Connected),
                    Btn("发起 MetaHarness 演练", () => RequestHarnessReview("launch-campaign", id,
                        reason: Get("harness-reason"), campaignKind: "meta-harness", repositoryPath: Optional("harness-repo"),
                        allowedFilesCsv: Optional("harness-allowed"), checkCommand: Optional("harness-check")),
                        "harness-launch-meta", disabled: Busy || !Model.Connected),
                    Btn("标记拒绝", () => RequestHarnessReview("reject-work-order", id, reason: Get("harness-reason")),
                        "harness-reject", disabled: Busy || !Model.Connected || order.Status == "Rejected", danger: true)));
                var item = Box("dg-admin-item", [..detail]);
                item.Key = id;
                workOrderNodes.Add(item);
            }
        }
        content.Add(Block($"待审跨会话工单（{overview.WorkOrders.Count}）", [..workOrderNodes]));

        var bundleNodes = new List<Node>();
        if (overview.Bundles.Count == 0)
        {
            bundleNodes.Add(new EmptyState
            {
                Title = "暂无候选或活动能力包",
                Description = "本地 bundles 仓库尚未导入任何已验证候选或活动能力包。"
            });
        }
        else
        {
            foreach (var bundle in overview.Bundles)
            {
                var name = bundle.Name;
                var hash = bundle.ContentHash;
                var rowActions = new List<Node>();
                if (bundle.CanEvaluate && bundle.NeedsBaselineInit)
                {
                    rowActions.Add(Btn("初始化基线", () => RequestHarnessReview("init-bundle", name, reason: Get("harness-reason")),
                        "harness-init-bundle", primary: true, disabled: Busy || !Model.Connected));
                }
                if (bundle.CanEvaluate)
                {
                    rowActions.Add(Btn("运行留出集配对评测", () => RequestHarnessReview("evaluate-candidate", name, hash, Get("harness-reason")),
                        "harness-evaluate", primary: !bundle.NeedsBaselineInit, disabled: Busy || !Model.Connected || bundle.NeedsBaselineInit));
                }
                if (bundle.CanActivate)
                {
                    rowActions.Add(Btn("批准并激活（宿主门禁）", () => RequestHarnessReview("approve-activate", name, hash, Get("harness-reason")),
                        "harness-approve", primary: true, disabled: Busy || !Model.Connected));
                }
                if (bundle.IsActive && bundle.HasPreviousVersion)
                {
                    rowActions.Add(Btn("回滚上一版", () => RequestHarnessReview("rollback-bundle", name, hash, Get("harness-reason")),
                        "harness-rollback", disabled: Busy || !Model.Connected, danger: true));
                }
                var badgeVariant = bundle.IsActive
                    ? BadgeVariant.Success
                    : (bundle.CanActivate || bundle.CanEvaluate)
                        ? BadgeVariant.Warning
                        : BadgeVariant.Secondary;
                var badgeLabel = bundle.IsActive
                    ? $"活动 · Rev #{bundle.ActiveRevision}"
                    : bundle.CanActivate
                        ? "待审批候选"
                        : bundle.CanEvaluate
                            ? "待补评测制品"
                            : "历史快照";
                var detail = new List<Node>
                {
                    Row(new Badge { Variant = badgeVariant, Children = [new Text(badgeLabel)] },
                        Note($"{name} · {hash[..Math.Min(12, hash.Length)]} · {bundle.ByteLength} B"),
                        CopyIconBtn(hash, $"复制能力包 {name} 哈希")),
                    Note($"扩展契约：{bundle.ExtensionContract ?? "无"}" +
                        (bundle.EvaluationStatus is { Length: > 0 } es ? $" · 评测：{es}" : "") +
                        (bundle.ActivationReason is { Length: > 0 } r ? $" · 激活理由：{r}" : "") +
                        (bundle.CandidateCampaignId is { Length: > 0 } cid ? $" · 演练 {cid}" : ""))
                };
                if (rowActions.Count > 0) detail.Add(Row([..rowActions]));
                var item = Box("dg-admin-item", [..detail]);
                item.Key = name + ":" + hash;
                bundleNodes.Add(item);
            }
        }
        content.Add(Block($"能力包与显式激活门禁（{overview.Bundles.Count}）", [..bundleNodes]));

        if (overview.Campaigns.Count > 0)
        {
            var campaignNodes = overview.Campaigns.Select(c =>
            {
                var campId = c.Id;
                var lines = new List<Node>
                {
                    Row(new Badge { Key = $"kind:{campId}", Variant = BadgeVariant.Secondary, Children = [new Text(c.Kind)] },
                        Note($"{c.Id} · 聚类 {c.ClusterId[..Math.Min(12, c.ClusterId.Length)]} · {c.Status} · {c.CreatedAt.LocalDateTime:g}")),
                    Note("理由：" + c.Reason + (c.RepositoryPath is { Length: > 0 } rp ? $" · 仓库 {rp}" : ""))
                };
                if (!string.IsNullOrWhiteSpace(c.Detail)) lines.Add(Note("详情：" + c.Detail));
                if (!string.IsNullOrWhiteSpace(c.OutputLocation)) lines.Add(Note("输出：" + c.OutputLocation));
                if (!string.IsNullOrWhiteSpace(c.PullRequestUrl)) lines.Add(Note("Draft PR：" + c.PullRequestUrl));
                if (c.Kind == "meta-harness" && c.Status is "Delivered" or "ReviewReady" && string.IsNullOrWhiteSpace(c.PullRequestUrl))
                {
                    lines.Add(Row(Btn("发起 GitHub Draft PR", () => RequestHarnessReview("deliver-pr", campId,
                        reason: Get("harness-reason"), githubRepo: Optional("harness-github-repo")),
                        "harness-deliver-pr", disabled: Busy || !Model.Connected)));
                }
                var node = Box("dg-admin-item", [..lines]);
                node.Key = c.Id;
                return (Node)node;
            }).ToArray();
            content.Add(Block($"显式演练与 Draft PR 交付（{overview.Campaigns.Count}）", campaignNodes));
        }

        var reflectionNodes = new List<Node>();
        if (overview.Reflections.Count == 0)
        {
            reflectionNodes.Add(new EmptyState
            {
                Title = "反思账本暂无记录",
                Description = "失败假设与插件自动回滚教训会自动写入并注入下一轮提示词。"
            });
        }
        else
        {
            foreach (var r in overview.Reflections)
            {
                var card = Box("dg-admin-item",
                    Row(new Badge { Variant = r.Succeeded ? BadgeVariant.Success : BadgeVariant.Danger,
                            Children = [new Text(r.Succeeded ? "PASS" : "FAIL")] },
                        new Badge { Variant = BadgeVariant.Secondary, Children = [new Text(r.Stage)] },
                        Note($"{r.ScopeKey} · {r.RecordedAt.LocalDateTime:g}")),
                    Note("假设：" + r.Hypothesis),
                    Note("摘要：" + r.FailureSummary));
                card.Key = r.ScopeKey + ":" + r.CampaignId + ":" + r.RecordedAt.Ticks;
                reflectionNodes.Add(card);
            }
        }
        content.Add(Block($"反思账本（{overview.Reflections.Count}）", [..reflectionNodes]));
    }
}
