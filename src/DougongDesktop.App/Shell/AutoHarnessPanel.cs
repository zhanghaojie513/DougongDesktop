using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using DougongDesktop.Ipc;
using TKCode.Arc;
using TKCode.Arc.DesignTokens;
using ArcButton = TKCode.Arc.Button;
using ArcInput = TKCode.Arc.Input;

namespace DougongDesktop.App.Shell;

/// <summary>
/// Auto Harness 审阅与显式宿主激活门禁面板（SDK 0.3.0-alpha.2）：
/// 展示跨会话脱敏工单、已挂载可回收 <c>agent-plugin.v1</c> 插件、候选/活动能力包，
/// 并通过显式人工审批理由触发 <c>HarnessHostActivationGate</c> 激活、回滚或演练登记。
/// </summary>
public sealed class AutoHarnessPanel : UserControl
{
    private readonly TextBlock _summary = Label("点击「刷新」加载 Auto Harness 编排状态与待审工单。");
    private readonly TextBlock _status = Label("");
    private readonly ArcInput _reason = new() { Placeholder = "审阅 / 审批 / 回滚理由（必填）", MinWidth = 240 };
    private readonly ArcInput _repoPath = new() { Placeholder = "隔离演练目标 Git 仓库路径（可选）", MinWidth = 240 };
    private readonly ArcInput _allowedFiles = new() { Placeholder = "允许修改文件（逗号分隔，填后可真跑隔离演练）", MinWidth = 240 };
    private readonly ArcInput _checkCommand = new() { Placeholder = "基线失败校验命令（如 python3 test_calc.py）", MinWidth = 240 };
    private readonly ArcInput _pluginSpec = new() { Placeholder = "插件战役参数：bundleName|entry.dll|artifactDir|可选文件列表（仅 executable-plugin）", MinWidth = 240 };
    private readonly ArcInput _githubRepo = new() { Placeholder = "GitHub Draft PR 目标仓库（owner/repo，可选）", MinWidth = 240 };
    private readonly StackPanel _plugins = new();
    private readonly StackPanel _workOrders = new();
    private readonly StackPanel _bundles = new();
    private readonly StackPanel _campaigns = new();
    private readonly StackPanel _reflections = new();
    private readonly ArcButton _refreshBtn;
    private readonly ArcButton _runIntakeBtn;
    private readonly ArcButton _semanticToggleBtn;

    public event Action? RefreshRequested;
    public event Action<ReviewHarnessCommand>? ReviewRequested;

    public HarnessOverviewEvent? LatestOverview { get; private set; }

    public AutoHarnessPanel()
    {
        _refreshBtn = MakeButton("刷新状态", ButtonVariant.Secondary, () => RefreshRequested?.Invoke());
        _runIntakeBtn = MakeButton("立即运行诊断调度", ButtonVariant.Primary, () => SendReview("run-intake"));
        _semanticToggleBtn = MakeButton("开启语义归因诊断", ButtonVariant.Secondary, () => SendReview("toggle-semantic-diagnosis"));

        var body = new StackPanel
        {
            Children =
            {
                _summary,
                Row(_runIntakeBtn, _semanticToggleBtn, _refreshBtn),
                _status,
                _reason,
                _repoPath,
                _allowedFiles,
                _checkCommand,
                _pluginSpec,
                _githubRepo,
                Heading("运行时已挂载 agent-plugin.v1 扩展"),
                _plugins,
                Heading("待审跨会话工单"),
                _workOrders,
                Heading("能力包与宿主激活门禁"),
                _bundles,
                Heading("显式演练与 Draft PR 交付"),
                _campaigns,
                Heading("反思账本（已证伪假设与自动回滚教训）"),
                _reflections,
            },
        };
        foreach (var stack in new[] { body, _plugins, _workOrders, _bundles, _campaigns, _reflections })
            ArcTokens.Bind(stack, StackPanel.SpacingProperty, ArcDesignTokenKind.Space2);
        Content = body;
    }

    public void Apply(HarnessOverviewEvent overview)
    {
        LatestOverview = overview;
        _summary.Text = $"状态：{(overview.Enabled ? "监控中" : "已停用")} · 隔离：{overview.IsolationMode} · 语义诊断：{(overview.SemanticDiagnosisEnabled ? "已开启" : "关闭(纯规则)")} · 门禁：{overview.ActivationGate}\n" +
            $"调度 {overview.IntakeRuns} 轮 · 会话 {overview.IntakeSessions} · 工作项 {overview.WorkItems} · 聚类 {overview.Clusters} · 工单 {overview.Dispatched} · 草稿 {overview.DraftTasks} · 插件自动回滚 {overview.PluginAutoRollbacks} · 反思账本 {overview.ReflectionScopes}";
        _semanticToggleBtn.Content = overview.SemanticDiagnosisEnabled ? "关闭语义归因诊断" : "开启语义归因诊断";
        _status.Text = !string.IsNullOrWhiteSpace(overview.Error)
            ? "错误：" + overview.Error
            : overview.Message ?? "";
        _runIntakeBtn.IsEnabled = overview.Enabled;

        _plugins.Children.Clear();
        if (overview.ActivePlugins.Count == 0)
        {
            _plugins.Children.Add(Muted("当前无活动会话挂载 agent-plugin.v1 可回收扩展。"));
        }
        else
        {
            foreach (var p in overview.ActivePlugins)
            {
                var iso = p.WorkerProcessId is { } pid ? $"{p.IsolationMode} PID={pid}" : p.IsolationMode;
                _plugins.Children.Add(Label(
                    $"{p.PluginName}（包 {p.BundleName} · 会话 {p.SessionId} · {iso}）\n" +
                    $"工具：{(p.ToolIds.Count > 0 ? string.Join(", ", p.ToolIds) : "无")} · 拦截器 {p.InterceptorCount} · 动态上下文 {(p.HasUserContextProvider ? "已启用" : "无")}"));
            }
        }

        _workOrders.Children.Clear();
        if (overview.WorkOrders.Count == 0)
        {
            _workOrders.Children.Add(Muted("暂无待审跨会话工单。"));
        }
        else
        {
            foreach (var order in overview.WorkOrders)
            {
                var id = order.ClusterId;
                var card = new StackPanel
                {
                    Spacing = 4,
                    Children =
                    {
                        Label($"[{order.Status}] {order.Lane}/{order.Route} · 信号：{order.Signal} · {order.Sessions} 会话 / {order.WorkItemCount} 工作项"),
                        Muted($"聚类 {id[..Math.Min(12, id.Length)]}" + (order.ReviewNote is { Length: > 0 } rn ? $" · 审阅备注：{rn}" : "")),
                        Row(
                            MakeButton("发起 ExecutablePlugin", ButtonVariant.Primary, () => SendReview("launch-campaign", id, campaignKind: "executable-plugin")),
                            MakeButton("发起 AgenticPatch", ButtonVariant.Secondary, () => SendReview("launch-campaign", id, campaignKind: "agentic-patch")),
                            MakeButton("发起 MetaHarness", ButtonVariant.Secondary, () => SendReview("launch-campaign", id, campaignKind: "meta-harness")),
                            MakeButton("标记拒绝", ButtonVariant.Danger, () => SendReview("reject-work-order", id))),
                    },
                };
                _workOrders.Children.Add(card);
            }
        }

        _bundles.Children.Clear();
        if (overview.Bundles.Count == 0)
        {
            _bundles.Children.Add(Muted("本地 bundles 仓库暂无候选或活动能力包。"));
        }
        else
        {
            foreach (var b in overview.Bundles)
            {
                var name = b.Name;
                var hash = b.ContentHash;
                var actions = new List<Control>();
                if (b.CanActivate)
                    actions.Add(MakeButton("批准并激活（宿主门禁）", ButtonVariant.Primary, () => SendReview("approve-activate", name, hash)));
                if (b.IsActive && b.HasPreviousVersion)
                    actions.Add(MakeButton("回滚上一版", ButtonVariant.Danger, () => SendReview("rollback-bundle", name, hash)));
                var card = new StackPanel
                {
                    Spacing = 4,
                    Children =
                    {
                        Label($"{name} · {(b.IsActive ? $"活动 Rev #{b.ActiveRevision}" : b.CanActivate ? "待审批候选" : "历史快照")} · {hash[..Math.Min(12, hash.Length)]}"),
                        Muted($"扩展契约：{b.ExtensionContract ?? "无"}" + (b.ActivationReason is { Length: > 0 } ar ? $" · 理由：{ar}" : "")),
                    },
                };
                if (actions.Count > 0) card.Children.Add(Row([..actions]));
                _bundles.Children.Add(card);
            }
        }

        _campaigns.Children.Clear();
        if (overview.Campaigns.Count == 0)
        {
            _campaigns.Children.Add(Muted("暂无显式演练登记。"));
        }
        else
        {
            foreach (var c in overview.Campaigns)
            {
                var campId = c.Id;
                var line = $"{c.Id} · {c.Kind} · {c.Status} · 理由：{c.Reason}";
                if (!string.IsNullOrWhiteSpace(c.Detail)) line += $"\n详情：{c.Detail}";
                if (!string.IsNullOrWhiteSpace(c.OutputLocation)) line += $"\n输出：{c.OutputLocation}";
                if (!string.IsNullOrWhiteSpace(c.PullRequestUrl)) line += $"\nDraft PR：{c.PullRequestUrl}";
                var card = new StackPanel { Spacing = 4, Children = { Label(line) } };
                if (c.Kind == "meta-harness" && c.Status is "Delivered" or "ReviewReady" && string.IsNullOrWhiteSpace(c.PullRequestUrl))
                    card.Children.Add(Row(MakeButton("发起 GitHub Draft PR", ButtonVariant.Secondary, () => SendReview("deliver-pr", campId))));
                _campaigns.Children.Add(card);
            }
        }

        _reflections.Children.Clear();
        if (overview.Reflections.Count == 0)
        {
            _reflections.Children.Add(Muted("反思账本暂无记录（失败假设与插件自动回滚会自动写入此处并注入下一轮提示词）。"));
        }
        else
        {
            foreach (var r in overview.Reflections)
            {
                var statusTag = r.Succeeded ? "PASS" : "FAIL";
                _reflections.Children.Add(Label(
                    $"[{statusTag}] {r.Stage} · {r.ScopeKey} · {r.RecordedAt.LocalDateTime:g}\n" +
                    $"假设：{r.Hypothesis}\n摘要：{r.FailureSummary}"));
            }
        }
    }

    private void SendReview(string action, string? targetId = null, string? versionHash = null, string? campaignKind = null)
    {
        var allowed = string.IsNullOrWhiteSpace(_allowedFiles.Text)
            ? null
            : _allowedFiles.Text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        string? bundleName = null, entryPoint = null, artifactDir = null;
        IReadOnlyList<string>? artifactFiles = null;
        if (!string.IsNullOrWhiteSpace(_pluginSpec.Text))
        {
            var parts = _pluginSpec.Text.Split('|', StringSplitOptions.TrimEntries);
            if (parts.Length >= 1 && parts[0].Length > 0) bundleName = parts[0];
            if (parts.Length >= 2 && parts[1].Length > 0) { entryPoint = parts[1]; artifactFiles = [parts[1]]; }
            if (parts.Length >= 3 && parts[2].Length > 0) artifactDir = parts[2];
            if (parts.Length >= 4 && parts[3].Length > 0)
                artifactFiles = parts[3].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            else if (!string.IsNullOrWhiteSpace(artifactDir) && Directory.Exists(artifactDir) && !string.IsNullOrWhiteSpace(entryPoint))
            {
                artifactFiles = Directory.EnumerateFiles(artifactDir)
                    .Select(Path.GetFileName)
                    .Where(name => !string.IsNullOrWhiteSpace(name)
                        && (name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)
                            || name.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
                            || name.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase)))
                    .Cast<string>()
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Take(32)
                    .ToArray();
                if (!artifactFiles.Contains(entryPoint, StringComparer.OrdinalIgnoreCase))
                    artifactFiles = [entryPoint, .. artifactFiles];
            }
        }
        ReviewRequested?.Invoke(new ReviewHarnessCommand
        {
            RequestId = Guid.NewGuid().ToString("N"),
            Action = action,
            TargetId = targetId,
            VersionHash = versionHash,
            Reason = _reason.Text?.Trim(),
            CampaignKind = campaignKind,
            RepositoryPath = string.IsNullOrWhiteSpace(_repoPath.Text) ? null : _repoPath.Text.Trim(),
            AllowedFiles = allowed,
            CheckCommand = string.IsNullOrWhiteSpace(_checkCommand.Text) ? null : _checkCommand.Text.Trim(),
            BundleName = bundleName,
            EntryPoint = entryPoint,
            ArtifactDirectory = artifactDir,
            ArtifactFiles = artifactFiles,
            GitHubRepository = string.IsNullOrWhiteSpace(_githubRepo.Text) ? null : _githubRepo.Text.Trim(),
        });
    }

    private static ArcButton MakeButton(string text, ButtonVariant variant, Action onClick)
    {
        var button = new ArcButton { Content = text, Variant = variant, Size = ControlSize.Small };
        button.Click += (_, _) => onClick();
        return button;
    }

    private static StackPanel Row(params Control[] controls)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        foreach (var control in controls) panel.Children.Add(control);
        return panel;
    }

    private static TextBlock Heading(string text) => new() { Text = text, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
    private static TextBlock Label(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap };
    private static TextBlock Muted(string text)
    {
        var tb = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Opacity = 0.72 };
        return tb;
    }
}
