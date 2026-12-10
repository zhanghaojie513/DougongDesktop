using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using DougongDesktop.Ipc;
using TKCode.Arc;
using ArcBadge = TKCode.Arc.Badge;
using ArcButton = TKCode.Arc.Button;

namespace DougongDesktop.App.Shell;

/// <summary>会话上下文构成快照（供会话区「上下文」Tab 实时渲染）。</summary>
public sealed record ConversationContextSummary(
    string SessionId,
    string SessionTitle,
    int UserMessages,
    int AssistantMessages,
    int ToolCalls,
    int ReasoningBlocks,
    long EstimatedUserTokens,
    long EstimatedAssistantTokens,
    long EstimatedReasoningTokens,
    long EstimatedToolTokens,
    IReadOnlyList<(string Role, string Label, long EstTokens, string Preview)> RecentNodes);

/// <summary>
/// 会话顶部「上下文」Tab 视图（对齐 DSH <c>dsh-context</c> 的 <c>tab.context</c>）：
/// 融合展示当前会话的实时 Token/上下文窗口遥测、分类构成条、节点明细，以及来自运行中
/// <c>dsh-context</c> Node Sidecar 的 <c>/api/dsh-context/snapshot</c> 实时投影状态。
/// </summary>
public sealed class SessionContextInsightPanel : UserControl
{
    private readonly TextBlock _subtitleText = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap };
    private readonly ArcBadge _statusBadge = new() { Content = "运行中", Tone = BadgeTone.Success };
    private readonly StackPanel _kpiGrid = new() { Orientation = Orientation.Horizontal, Spacing = 10 };
    private readonly Grid _barTrack = new() { Height = 10 };
    private readonly StackPanel _legendRow = new() { Orientation = Orientation.Horizontal, Spacing = 14 };
    private readonly StackPanel _projectionBanner = new() { Spacing = 4 };
    private readonly StackPanel _nodesHost = new() { Spacing = 6 };
    private readonly DshPluginWebView _pluginWebView = new() { IsVisible = false };
    private readonly ScrollArea _fallbackScroll;

    private DshBundleInfo? _bundle;
    private string? _clientHostUrl;
    private int _turns;
    private int _steps;
    private UsageReportedEvent? _usage;
    private ConversationContextSummary? _summary;
    private string? _liveSnapshotJson;
    private string? _liveError;
    private string? _highlightedPreview;

    /// <summary>承载真实 <c>dsh-context/lib/client.js</c> React 界面的原生 WebView 宿主。</summary>
    public DshPluginWebView PluginWebView => _pluginWebView;

    /// <summary>高亮指定消息在上下文节点列表中的对应行（由助手尾行「在上下文中查看」触发）。</summary>
    public void HighlightMessagePreview(string? previewText)
    {
        _highlightedPreview = string.IsNullOrWhiteSpace(previewText)
            ? null
            : previewText.Replace('\r', ' ').Replace('\n', ' ').Trim();
        if (_highlightedPreview is { Length: > 120 })
            _highlightedPreview = _highlightedPreview[..120] + "…";
        Render();
    }

    public event Action? RefreshRequested;

    public SessionContextInsightPanel()
    {
        IsVisible = false;
        DshTheme.Bind(this, BackgroundProperty, () => DshTheme.PageBackground);

        var title = new TextBlock
        {
            Text = "上下文浏览器",
            FontSize = 16,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        };
        DshTheme.Bind(title, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);
        DshTheme.Bind(_subtitleText, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);

        var refreshBtn = new ArcButton
        {
            Content = "刷新",
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
        };
        AutomationProperties.SetAutomationId(refreshBtn, "SessionContextRefreshButton");
        refreshBtn.Click += (_, _) => RefreshRequested?.Invoke();

        var headerLeft = new StackPanel
        {
            Spacing = 2,
            Children =
            {
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 8,
                    VerticalAlignment = VerticalAlignment.Center,
                    Children = { title, _statusBadge },
                },
                _subtitleText,
            },
        };
        var headerRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 12 };
        Grid.SetColumn(headerLeft, 0);
        Grid.SetColumn(refreshBtn, 1);
        refreshBtn.VerticalAlignment = VerticalAlignment.Center;
        headerRow.Children.Add(headerLeft);
        headerRow.Children.Add(refreshBtn);

        var barContainer = new Border
        {
            CornerRadius = new CornerRadius(5),
            ClipToBounds = true,
            Child = _barTrack,
        };
        DshTheme.Bind(barContainer, Border.BackgroundProperty, () => DshTheme.Layer3);

        var breakdownCard = WrapCard(new StackPanel
        {
            Spacing = 10,
            Children =
            {
                SectionTitle("上下文构成分布"),
                barContainer,
                _legendRow,
            },
        });

        var projectionCard = WrapCard(new StackPanel
        {
            Spacing = 6,
            Children =
            {
                SectionTitle("dsh-context 实时投影状态"),
                _projectionBanner,
            },
        });

        var nodesCard = WrapCard(new StackPanel
        {
            Spacing = 8,
            Children =
            {
                SectionTitle("当前会话上下文节点"),
                _nodesHost,
            },
        });

        var body = new StackPanel
        {
            Spacing = 14,
            Margin = new Thickness(24, 18, 24, 28),
            MaxWidth = 920,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Children =
            {
                headerRow,
                _kpiGrid,
                breakdownCard,
                projectionCard,
                nodesCard,
            },
        };

        _fallbackScroll = new ScrollArea
        {
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            Content = body,
        };

        _pluginWebView.LiveAttachmentChanged += SyncWebViewVisibility;
        Content = new Grid
        {
            Children = { _fallbackScroll, _pluginWebView },
        };

        Render();
    }

    public void SetBundle(DshBundleInfo? bundle)
    {
        _bundle = bundle;
        SyncPluginWebView();
        Render();
    }

    public void SetClientHostUrl(string? clientHostUrl)
    {
        _clientHostUrl = string.IsNullOrWhiteSpace(clientHostUrl) ? null : clientHostUrl.TrimEnd('/');
        SyncPluginWebView();
    }

    public void UpdateUsage(int turns, int steps, UsageReportedEvent? usage)
    {
        _turns = turns;
        _steps = steps;
        _usage = usage;
        Render();
    }

    public void UpdateSessionSummary(ConversationContextSummary? summary)
    {
        _summary = summary;
        _pluginWebView.UpdateSessionId(summary?.SessionId);
        Render();
    }

    private void SyncPluginWebView()
    {
        var canHostClient = !string.IsNullOrWhiteSpace(_clientHostUrl)
                            && _bundle is { Enabled: true, HasClientBundle: true };
        _pluginWebView.IsVisible = canHostClient;
        if (canHostClient)
        {
            _pluginWebView.LoadSlot(
                _clientHostUrl,
                _bundle!.Name,
                slotName: "conversation.view",
                slotId: "context",
                sessionId: _summary?.SessionId);
        }
        SyncWebViewVisibility();
    }

    private void SyncWebViewVisibility()
    {
        _fallbackScroll.IsVisible = !_pluginWebView.IsLiveAttached;
    }

    public void ApplyLiveSnapshot(string? bodyJson, string? error = null)
    {
        _liveSnapshotJson = bodyJson;
        _liveError = error;
        Render();
    }

    private void Render()
    {
        var ver = _bundle?.Version is { Length: > 0 } v ? $"v{v}" : "已激活";
        var projCount = _bundle?.ProjectionCount ?? 3;
        var routeCount = _bundle?.RouteCount ?? 15;
        _statusBadge.Content = $"dsh-context {ver}";
        _statusBadge.Tone = BadgeTone.Success;
        _subtitleText.Text = _summary is { SessionTitle.Length: > 0 } s
            ? $"当前会话：{s.SessionTitle} · 已桥接 {projCount} 个实时投影与 {routeCount} 个后端接口"
            : $"由已启用的 dsh-context 插件提供 · {projCount} 个实时投影 · {routeCount} 个后端接口";

        // ── 1. KPI 卡片 ─────────────────────────────────────────
        _kpiGrid.Children.Clear();

        var ctxUsed = (long)(_usage?.EstimatedContextTokens ?? _usage?.VerifiedInputTokens ?? _usage?.InputTokens ?? 0);
        var ctxWin = (long)(_usage?.ContextWindowTokens ?? 0);
        var estTotal = (_summary?.EstimatedUserTokens ?? 0)
                       + (_summary?.EstimatedAssistantTokens ?? 0)
                       + (_summary?.EstimatedReasoningTokens ?? 0)
                       + (_summary?.EstimatedToolTokens ?? 0);
        var displayUsed = ctxUsed > 0 ? ctxUsed : estTotal;
        var pct = _usage?.WindowRatio is > 0 and var r
            ? Math.Clamp(r * 100.0, 0, 100)
            : (ctxWin > 0 ? Math.Clamp((double)displayUsed / ctxWin * 100.0, 0, 100) : 0);

        _kpiGrid.Children.Add(KpiCard(
            "上下文占用",
            displayUsed > 0 ? $"{FormatTokens(displayUsed)} tok" : "0 tok",
            ctxWin > 0 ? $"窗口 {FormatTokens(ctxWin)} ({pct:F1}%)" : "基于会话内容估算"));

        var turns = Math.Max(_turns, _usage?.TurnCount ?? 0);
        if (turns == 0) turns = Math.Max(_summary?.UserMessages ?? 0, 0);
        var steps = Math.Max(_steps, _usage?.StepCount ?? 0);
        if (steps == 0) steps = (_summary?.ToolCalls ?? 0) + (_summary?.AssistantMessages ?? 0);
        _kpiGrid.Children.Add(KpiCard(
            "轮次 / 步数",
            $"{turns} 轮 · {steps} 步",
            $"工具调用 {_summary?.ToolCalls ?? 0} 次 · 思考块 {_summary?.ReasoningBlocks ?? 0} 段"));

        var cumIn = _usage?.CumulativeInputTokens ?? 0;
        var cumCache = _usage?.CumulativeCacheReadTokens ?? 0;
        var cacheRate = cumIn > 0 ? $"{Math.Clamp((double)cumCache / cumIn * 100.0, 0, 100):F0}%" : "—";
        var totalTok = (long)(_usage is null
            ? displayUsed
            : (_usage.CumulativeInputTokens + _usage.CumulativeOutputTokens) is > 0 and var cum
                ? cum
                : (_usage.TotalTokens ?? displayUsed));
        _kpiGrid.Children.Add(KpiCard(
            "累计用量 / 缓存",
            $"{FormatTokens(totalTok)} tok",
            $"缓存命中 {cacheRate}"));

        _kpiGrid.Children.Add(KpiCard(
            "插件后端",
            $"{projCount} 投影 · {routeCount} 接口",
            string.IsNullOrWhiteSpace(_liveError) ? "Sidecar 实时在线" : $"路由提示：{_liveError}"));

        // ── 2. 分类构成条 ───────────────────────────────────────
        var userTok = _summary?.EstimatedUserTokens ?? 0;
        var asstTok = _summary?.EstimatedAssistantTokens ?? 0;
        var reasonTok = _summary?.EstimatedReasoningTokens ?? 0;
        var toolTok = _summary?.EstimatedToolTokens ?? 0;
        var sysAndToolsTok = _usage is { SystemPromptTokens: > 0 } or { ToolDefinitionTokens: > 0 }
            ? (long)(_usage.SystemPromptTokens ?? 0) + (_usage.ToolDefinitionTokens ?? 0)
            : Math.Max(0, displayUsed - (userTok + asstTok + reasonTok + toolTok));
        var sum = Math.Max(1, sysAndToolsTok + userTok + asstTok + reasonTok + toolTok);

        var segments = new (string Label, long Value, Func<Color> ColorFn)[]
        {
            ("系统与工具定义", sysAndToolsTok, () => DshTheme.LabelTertiary),
            ("用户输入", userTok, () => DshTheme.Accent),
            ("助手回复", asstTok, () => DshTheme.Success),
            ("推理思考", reasonTok, () => DshTheme.Warning),
            ("工具输出", toolTok, () => DshTheme.LabelSecondary),
        };

        _barTrack.Children.Clear();
        _barTrack.ColumnDefinitions.Clear();
        _legendRow.Children.Clear();

        var col = 0;
        foreach (var seg in segments)
        {
            var weight = seg.Value > 0 ? Math.Max(0.02, (double)seg.Value / sum) : 0;
            if (weight > 0)
            {
                _barTrack.ColumnDefinitions.Add(new ColumnDefinition(weight, GridUnitType.Star));
                var part = new Border();
                var colorFn = seg.ColorFn;
                DshTheme.Bind(part, Border.BackgroundProperty, colorFn);
                Grid.SetColumn(part, col++);
                _barTrack.Children.Add(part);
            }

            var dot = new Border { Width = 8, Height = 8, CornerRadius = new CornerRadius(4), VerticalAlignment = VerticalAlignment.Center };
            var legendColor = seg.ColorFn;
            DshTheme.Bind(dot, Border.BackgroundProperty, legendColor);
            var text = new TextBlock { Text = $"{seg.Label} {FormatTokens(seg.Value)}", FontSize = 11.5 };
            DshTheme.Bind(text, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);
            _legendRow.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 5,
                VerticalAlignment = VerticalAlignment.Center,
                Children = { dot, text },
            });
        }

        // ── 3. dsh-context 实时快照诊断 ─────────────────────────
        _projectionBanner.Children.Clear();
        if (!string.IsNullOrWhiteSpace(_liveError))
        {
            var err = new TextBlock { Text = $"调用 /api/dsh-context/snapshot 失败：{_liveError}", FontSize = 12, TextWrapping = TextWrapping.Wrap };
            DshTheme.Bind(err, TextBlock.ForegroundProperty, () => DshTheme.Danger);
            _projectionBanner.Children.Add(err);
        }
        else if (!string.IsNullOrWhiteSpace(_liveSnapshotJson))
        {
            var (sessionCount, matchedTurns, matchedTokens) = ParseSnapshotBrief(_liveSnapshotJson, _summary?.SessionId);
            var line = new TextBlock
            {
                Text = $"已从 dsh-context Sidecar 获取实时快照：覆盖 {sessionCount} 个持久化会话"
                       + (matchedTurns is not null ? $" · 当前会话投影 {matchedTurns} 轮 / {FormatTokens(matchedTokens ?? 0)} tok" : " · 当前会话实时同步中"),
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
            };
            DshTheme.Bind(line, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);
            _projectionBanner.Children.Add(line);
        }
        else
        {
            var waiting = new TextBlock
            {
                Text = "点击右上角「刷新」或打开已有会话即可实时拉取 dsh-context /api/dsh-context/snapshot 投影。",
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
            };
            DshTheme.Bind(waiting, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);
            _projectionBanner.Children.Add(waiting);
        }

        // ── 4. 上下文节点清单 ───────────────────────────────────
        _nodesHost.Children.Clear();
        var nodes = _summary?.RecentNodes ?? [];
        if (nodes.Count == 0)
        {
            var empty = new TextBlock { Text = "当前会话暂无上下文条目。发送一条消息后这里会实时展示各轮上下文构成。", FontSize = 12 };
            DshTheme.Bind(empty, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);
            _nodesHost.Children.Add(empty);
        }
        else
        {
            foreach (var node in nodes.TakeLast(40).Reverse())
            {
                var tone = node.Role switch
                {
                    "user" => BadgeTone.Info,
                    "assistant" => BadgeTone.Success,
                    "reasoning" => BadgeTone.Warning,
                    _ => BadgeTone.Neutral,
                };
                var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 10 };
                var badge = new ArcBadge { Content = node.Label, Tone = tone, VerticalAlignment = VerticalAlignment.Center };
                var preview = new TextBlock
                {
                    Text = node.Preview,
                    FontSize = 12,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                DshTheme.Bind(preview, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);
                var tok = new TextBlock
                {
                    Text = $"~{FormatTokens(node.EstTokens)} tok",
                    FontSize = 11.5,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                DshTheme.Bind(tok, TextBlock.ForegroundProperty, () => DshTheme.LabelTertiary);
                Grid.SetColumn(badge, 0);
                Grid.SetColumn(preview, 1);
                Grid.SetColumn(tok, 2);
                row.Children.Add(badge);
                row.Children.Add(preview);
                row.Children.Add(tok);

                var isHighlighted = !string.IsNullOrWhiteSpace(_highlightedPreview)
                    && string.Equals(node.Preview, _highlightedPreview, StringComparison.Ordinal);
                var itemBorder = new Border
                {
                    CornerRadius = new CornerRadius(8),
                    BorderThickness = new Thickness(isHighlighted ? 1.5 : 1),
                    Padding = new Thickness(10, 7),
                    Child = row,
                };
                if (isHighlighted)
                {
                    DshTheme.Bind(itemBorder, Border.BackgroundProperty, () => DshTheme.WithAlpha(DshTheme.Accent, 18));
                    DshTheme.Bind(itemBorder, Border.BorderBrushProperty, () => DshTheme.Accent);
                }
                else
                {
                    DshTheme.Bind(itemBorder, Border.BackgroundProperty, () => DshTheme.PageBackground);
                    DshTheme.Bind(itemBorder, Border.BorderBrushProperty, () => DshTheme.BorderL3);
                }
                _nodesHost.Children.Add(itemBorder);
            }
        }
    }

    internal static (int SessionCount, int? MatchedTurns, long? MatchedTokens) ParseSnapshotBrief(string json, string? targetSessionId)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("value", out var val) || val.ValueKind != JsonValueKind.Object)
                return (0, null, null);

            var count = 0;
            int? matchedTurns = null;
            long? matchedTokens = null;
            foreach (var prop in val.EnumerateObject())
            {
                count++;
                if (!string.IsNullOrWhiteSpace(targetSessionId)
                    && string.Equals(prop.Name, targetSessionId, StringComparison.Ordinal))
                {
                    if (prop.Value.TryGetProperty("contextTimeline", out var tl))
                    {
                        if (tl.TryGetProperty("counts", out var cnt) && cnt.TryGetProperty("turns", out var tEl) && tEl.TryGetInt32(out var tv))
                            matchedTurns = tv;
                        if (tl.TryGetProperty("current", out var cur) && cur.TryGetProperty("total", out var totEl) && totEl.TryGetInt64(out var tok))
                            matchedTokens = tok;
                    }
                }
            }
            return (count, matchedTurns, matchedTokens);
        }
        catch
        {
            return (0, null, null);
        }
    }

    internal static string FormatTokens(long n) => n switch
    {
        >= 1_000_000 => $"{n / 1_000_000.0:F2}M",
        >= 1_000 => $"{n / 1_000.0:F1}K",
        _ => n.ToString(),
    };

    private static Border KpiCard(string label, string value, string hint)
    {
        var lbl = new TextBlock { Text = label, FontSize = 11.5 };
        var val = new TextBlock { Text = value, FontSize = 17, FontWeight = FontWeight.SemiBold };
        var sub = new TextBlock { Text = hint, FontSize = 11, TextWrapping = TextWrapping.Wrap };
        DshTheme.Bind(lbl, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);
        DshTheme.Bind(val, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);
        DshTheme.Bind(sub, TextBlock.ForegroundProperty, () => DshTheme.LabelTertiary);
        var card = WrapCard(new StackPanel { Spacing = 4, Children = { lbl, val, sub } });
        card.MinWidth = 175;
        return card;
    }

    private static TextBlock SectionTitle(string text)
    {
        var tb = new TextBlock { Text = text, FontSize = 13, FontWeight = FontWeight.SemiBold };
        DshTheme.Bind(tb, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);
        return tb;
    }

    private static Border WrapCard(Control child)
    {
        var border = new Border
        {
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(14, 12),
            Child = child,
        };
        DshTheme.Bind(border, Border.BackgroundProperty, () => DshTheme.Layer2);
        DshTheme.Bind(border, Border.BorderBrushProperty, () => DshTheme.BorderL3);
        return border;
    }
}

/// <summary>
/// 左侧侧边栏 DSH 扩展插件全局工作台页（如点击左侧「上下文洞察」打开的跨会话上下文总览页，
/// 或点击其他已激活 DSH 扩展插件入口打开的插件面板）。
/// </summary>
public sealed class DshPluginWorkspaceView : UserControl
{
    private readonly TextBlock _titleText = new() { FontSize = 20, FontWeight = FontWeight.SemiBold };
    private readonly TextBlock _subtitleText = new() { FontSize = 12.5, TextWrapping = TextWrapping.Wrap };
    private readonly ArcBadge _statusBadge = new() { Content = "运行中", Tone = BadgeTone.Success };
    private readonly StackPanel _metricsRow = new() { Orientation = Orientation.Horizontal, Spacing = 10 };
    private readonly StackPanel _bodyHost = new() { Spacing = 10 };
    private readonly DshPluginWebView _pluginWebView = new() { IsVisible = false };
    private readonly ScrollArea _fallbackScroll;

    private string _activeBundleName = "dsh-context";
    private DshBundleInfo? _bundle;
    private string? _clientHostUrl;
    private IReadOnlyList<SessionSummary> _sessions = [];
    private string? _snapshotJson;
    private string? _snapshotError;

    public string ActiveBundleName => _activeBundleName;

    /// <summary>承载真实 DSH 插件 <c>lib/client.js</c>（<c>main</c> 槽位）的原生 WebView 宿主。</summary>
    public DshPluginWebView PluginWebView => _pluginWebView;

    public event Action<string>? OpenSessionContextRequested;
    public event Action<string>? RefreshRequested;
    public event Action? OpenPluginsRequested;

    public DshPluginWorkspaceView()
    {
        DshTheme.Bind(this, BackgroundProperty, () => DshTheme.PageBackground);
        DshTheme.Bind(_titleText, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);
        DshTheme.Bind(_subtitleText, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);

        var refreshBtn = new ArcButton
        {
            Content = "刷新数据",
            Variant = ButtonVariant.Secondary,
            Size = ControlSize.Small,
        };
        AutomationProperties.SetAutomationId(refreshBtn, "DshPluginWorkspaceRefreshButton");
        refreshBtn.Click += (_, _) => RefreshRequested?.Invoke(_activeBundleName);

        var pluginsBtn = new ArcButton
        {
            Content = "管理插件",
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
        };
        AutomationProperties.SetAutomationId(pluginsBtn, "DshPluginWorkspacePluginsButton");
        pluginsBtn.Click += (_, _) => OpenPluginsRequested?.Invoke();

        var headerLeft = new StackPanel
        {
            Spacing = 4,
            Children =
            {
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 10,
                    VerticalAlignment = VerticalAlignment.Center,
                    Children = { _titleText, _statusBadge },
                },
                _subtitleText,
            },
        };
        var headerActions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { refreshBtn, pluginsBtn },
        };
        var headerGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 12 };
        Grid.SetColumn(headerLeft, 0);
        Grid.SetColumn(headerActions, 1);
        headerGrid.Children.Add(headerLeft);
        headerGrid.Children.Add(headerActions);

        var root = new StackPanel
        {
            Spacing = 18,
            Margin = new Thickness(32, 24, 32, 36),
            MaxWidth = 960,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Children =
            {
                headerGrid,
                _metricsRow,
                _bodyHost,
            },
        };

        _fallbackScroll = new ScrollArea
        {
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            Content = root,
        };

        _pluginWebView.LiveAttachmentChanged += SyncWebViewVisibility;
        Content = new Grid
        {
            Children = { _fallbackScroll, _pluginWebView },
        };

        Render();
    }

    public void ShowBundle(DshBundleInfo? bundle, string bundleName, IReadOnlyList<SessionSummary>? sessions = null, string? clientHostUrl = null)
    {
        _activeBundleName = bundleName;
        _bundle = bundle;
        if (sessions is not null) _sessions = sessions;
        if (clientHostUrl is not null)
            _clientHostUrl = string.IsNullOrWhiteSpace(clientHostUrl) ? null : clientHostUrl.TrimEnd('/');
        SyncPluginWebView();
        Render();
    }

    public void SetClientHostUrl(string? clientHostUrl)
    {
        _clientHostUrl = string.IsNullOrWhiteSpace(clientHostUrl) ? null : clientHostUrl.TrimEnd('/');
        SyncPluginWebView();
    }

    private void SyncPluginWebView()
    {
        var canHostClient = !string.IsNullOrWhiteSpace(_clientHostUrl)
                            && _bundle is { Enabled: true, HasClientBundle: true };
        _pluginWebView.IsVisible = canHostClient;
        if (canHostClient)
        {
            _pluginWebView.LoadSlot(
                _clientHostUrl,
                _activeBundleName,
                slotName: "main",
                slotId: _activeBundleName,
                sessionId: _sessions.FirstOrDefault()?.Id);
        }
        SyncWebViewVisibility();
    }

    private void SyncWebViewVisibility()
    {
        _fallbackScroll.IsVisible = !_pluginWebView.IsLiveAttached;
    }

    public void UpdateSessions(IReadOnlyList<SessionSummary> sessions)
    {
        _sessions = sessions;
        Render();
    }

    public void ApplyContextSnapshot(string? snapshotJson, string? error = null)
    {
        _snapshotJson = snapshotJson;
        _snapshotError = error;
        Render();
    }

    private void Render()
    {
        var isContext = string.Equals(_activeBundleName, "dsh-context", StringComparison.OrdinalIgnoreCase);
        _titleText.Text = isContext ? "上下文洞察" : (_bundle?.Title ?? _activeBundleName);
        _statusBadge.Content = _bundle?.Version is { Length: > 0 } v ? $"运行中 · v{v}" : "运行中";
        _statusBadge.Tone = _bundle?.Status == "error" ? BadgeTone.Danger : BadgeTone.Success;
        _subtitleText.Text = isContext
            ? "由已启用的 dsh-context 插件提供 · 跨会话上下文构成、实时投影与快捷跳转"
            : (_bundle?.Description ?? $"DSH 扩展插件 {_activeBundleName} 工作台");

        _metricsRow.Children.Clear();
        _bodyHost.Children.Clear();

        if (!isContext)
        {
            _metricsRow.Children.Add(MetricCard("工具", (_bundle?.ToolCount ?? 0).ToString(), "已桥接至 Agent"));
            _metricsRow.Children.Add(MetricCard("Skills", (_bundle?.SkillCount ?? 0).ToString(), "斜杠与技能目录"));
            _metricsRow.Children.Add(MetricCard("投影 / 接口", $"{_bundle?.ProjectionCount ?? 0} / {_bundle?.RouteCount ?? 0}", "Node Sidecar 运行中"));

            var note = new TextBlock
            {
                Text = "该 DSH 扩展插件的后端能力已在独立 Node Sidecar 中激活并生效。你可以在「管理插件」中随时停用、刷新或卸载。",
                FontSize = 13,
                TextWrapping = TextWrapping.Wrap,
            };
            DshTheme.Bind(note, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);
            _bodyHost.Children.Add(WrapCard(note));
            return;
        }

        // 解析 /api/dsh-context/snapshot 的跨会话统计
        var perSession = ParseAllSessionSnapshots(_snapshotJson);
        var covered = Math.Max(perSession.Count, _sessions.Count);
        var totalTurns = perSession.Values.Sum(x => x.Turns);
        var totalTokens = perSession.Values.Sum(x => x.TotalTokens);

        _metricsRow.Children.Add(MetricCard("覆盖会话", covered.ToString(), $"已持久化 {_sessions.Count} 条会话"));
        _metricsRow.Children.Add(MetricCard("实时投影", (_bundle?.ProjectionCount ?? 3).ToString(), "contextTimeline / Headers / Activity"));
        _metricsRow.Children.Add(MetricCard("后端接口", (_bundle?.RouteCount ?? 15).ToString(), "/api/dsh-context/* 已在线"));
        _metricsRow.Children.Add(MetricCard("快照累计", $"{SessionContextInsightPanel.FormatTokens(totalTokens)} tok", $"已投影 {totalTurns} 轮"));

        if (!string.IsNullOrWhiteSpace(_snapshotError))
        {
            var err = new TextBlock { Text = $"拉取 /api/dsh-context/snapshot 异常：{_snapshotError}", FontSize = 12, TextWrapping = TextWrapping.Wrap };
            DshTheme.Bind(err, TextBlock.ForegroundProperty, () => DshTheme.Danger);
            _bodyHost.Children.Add(WrapCard(err));
        }

        var listTitle = new TextBlock { Text = "全部会话上下文一览", FontSize = 14, FontWeight = FontWeight.SemiBold };
        DshTheme.Bind(listTitle, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);
        _bodyHost.Children.Add(listTitle);

        if (_sessions.Count == 0)
        {
            var empty = new TextBlock { Text = "当前工作区暂无会话。新建一次对话后即可在此查看跨会话上下文统计。", FontSize = 12.5 };
            DshTheme.Bind(empty, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);
            _bodyHost.Children.Add(WrapCard(empty));
            return;
        }

        foreach (var session in _sessions)
        {
            perSession.TryGetValue(session.Id, out var snap);
            var title = new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(session.Title) ? session.Id : session.Title,
                FontSize = 13.5,
                FontWeight = FontWeight.Medium,
            };
            DshTheme.Bind(title, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);

            var meta = new TextBlock
            {
                Text = snap is not null
                    ? $"ID：{session.Id} · 投影 {snap.Turns} 轮 / {snap.Steps} 步 · {SessionContextInsightPanel.FormatTokens(snap.TotalTokens)} tok · 更新于 {session.UpdatedAt.ToLocalTime():MM-dd HH:mm}"
                    : $"ID：{session.Id} · 更新于 {session.UpdatedAt.ToLocalTime():MM-dd HH:mm}",
                FontSize = 11.5,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            DshTheme.Bind(meta, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);

            var openBtn = new ArcButton
            {
                Content = "打开上下文",
                Variant = ButtonVariant.Ghost,
                Size = ControlSize.Small,
                VerticalAlignment = VerticalAlignment.Center,
            };
            AutomationProperties.SetAutomationId(openBtn, $"DshContextOpenSession_{session.Id}");
            var sid = session.Id;
            openBtn.Click += (_, _) => OpenSessionContextRequested?.Invoke(sid);

            var left = new StackPanel { Spacing = 3, Children = { title, meta } };
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 12 };
            Grid.SetColumn(left, 0);
            Grid.SetColumn(openBtn, 1);
            row.Children.Add(left);
            row.Children.Add(openBtn);
            _bodyHost.Children.Add(WrapCard(row));
        }
    }

    private sealed record SessionSnapStat(int Turns, int Steps, long TotalTokens);

    private static Dictionary<string, SessionSnapStat> ParseAllSessionSnapshots(string? json)
    {
        var map = new Dictionary<string, SessionSnapStat>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(json)) return map;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("value", out var val) || val.ValueKind != JsonValueKind.Object)
                return map;

            foreach (var prop in val.EnumerateObject())
            {
                var turns = 0;
                var steps = 0;
                long total = 0;
                if (prop.Value.TryGetProperty("contextTimeline", out var tl))
                {
                    if (tl.TryGetProperty("counts", out var cnt))
                    {
                        if (cnt.TryGetProperty("turns", out var tEl) && tEl.TryGetInt32(out var tv)) turns = tv;
                        if (cnt.TryGetProperty("steps", out var sEl) && sEl.TryGetInt32(out var sv)) steps = sv;
                    }
                    if (tl.TryGetProperty("current", out var cur)
                        && cur.TryGetProperty("total", out var totEl) && totEl.TryGetInt64(out var tok))
                    {
                        total = tok;
                    }
                }
                map[prop.Name] = new SessionSnapStat(turns, steps, total);
            }
        }
        catch { }
        return map;
    }

    private static Border MetricCard(string label, string value, string hint)
    {
        var lbl = new TextBlock { Text = label, FontSize = 11.5 };
        var val = new TextBlock { Text = value, FontSize = 18, FontWeight = FontWeight.SemiBold };
        var sub = new TextBlock { Text = hint, FontSize = 11, TextWrapping = TextWrapping.Wrap };
        DshTheme.Bind(lbl, TextBlock.ForegroundProperty, () => DshTheme.LabelSecondary);
        DshTheme.Bind(val, TextBlock.ForegroundProperty, () => DshTheme.LabelPrimary);
        DshTheme.Bind(sub, TextBlock.ForegroundProperty, () => DshTheme.LabelTertiary);
        var card = WrapCard(new StackPanel { Spacing = 4, Children = { lbl, val, sub } });
        card.MinWidth = 185;
        return card;
    }

    private static Border WrapCard(Control child)
    {
        var border = new Border
        {
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(14, 12),
            Child = child,
        };
        DshTheme.Bind(border, Border.BackgroundProperty, () => DshTheme.Layer2);
        DshTheme.Bind(border, Border.BorderBrushProperty, () => DshTheme.BorderL3);
        return border;
    }
}
