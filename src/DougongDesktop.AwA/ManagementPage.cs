using AwA.Arc;
using AwAUI.UI;
using AwAUI.Platform;
using DougongDesktop.Presentation;
using Button = AwA.Arc.Button;
using Input = AwA.Arc.Input;

namespace DougongDesktop.AwAFrontend;

public sealed partial class ManagementPage : Component
{
    public ArcExtensionHost Extensions { get; set; } = null!;
    public ConversationWorkspace Model { get; set; } = null!;
    public DesktopPreferences Preferences { get; set; } = null!;
    private bool _revealSection;
    private readonly Ref<Element> _activeLink = new();
    private readonly Ref<Element> _navigationLinks = new();
    private UIHost? _navigationHost;

    private readonly Ref<Element> _confirmBody = new();

    private void NavigateManagement(KeyEvent e)
    {
        if (e.DefaultPrevented || e.Modifiers != KeyModifiers.None) return;
        if (_confirmDialog != null)
        {
            if (e.PhysicalKey is not (PhysicalKey.PageUp or PhysicalKey.PageDown or PhysicalKey.Home or PhysicalKey.End) ||
                _confirmBody.Current?.ScrollController is not { } scroll || scroll.MaxOffset.Y <= 0) return;
            var page = Math.Max(1, scroll.ViewportSize.Height - 24);
            var offset = e.PhysicalKey switch
            {
                PhysicalKey.Home => 0,
                PhysicalKey.End => scroll.MaxOffset.Y,
                PhysicalKey.PageUp => scroll.OffsetY - page,
                _ => scroll.OffsetY + page
            };
            e.PreventDefault();
            e.StopPropagation();
            _ = scroll.ScrollTo(0, Math.Clamp(offset, 0, scroll.MaxOffset.Y), ScrollAnimation.Instant);
            return;
        }
        if (_discardPrompt != null || e.PhysicalKey is not (PhysicalKey.ArrowUp or PhysicalKey.ArrowDown or PhysicalKey.Home or PhysicalKey.End) ||
            _navigationLinks.Current is not { } links || Root?.FocusManager.FocusedElement is not { } focused) return;
        var rows = links.Children.Where(child => child.IsFocusable).ToArray();
        var index = Array.IndexOf(rows, focused);
        if (index < 0) return;
        var next = e.PhysicalKey switch
        {
            PhysicalKey.Home => 0,
            PhysicalKey.End => rows.Length - 1,
            PhysicalKey.ArrowUp => Math.Max(0, index - 1),
            _ => Math.Min(rows.Length - 1, index + 1)
        };
        e.PreventDefault();
        e.StopPropagation();
        if (Root.FocusManager.Focus(rows[next], FocusOrigin.Keyboard)) RevealLink(rows[next]);
    }
    private double _navigationHeight;

    private void CheckNavigationHeight(UIHost host)
    {
        var height = host.Root.ViewportSize.Height;
        if (_navigationHeight == height) return;
        _navigationHeight = height;
        if (Root?.FocusManager.FocusedElement is { } focused && _navigationLinks.Current?.Children.Contains(focused) == true)
            RevealLink(focused);
        else RevealActiveLink();
    }

    private void RevealActiveLink()
    {
        if (IsMounted && _activeLink.Current is { } item) RevealLink(item);
    }

    private static void RevealLink(Element item)
    {
        if (!item.IsAttached ||
            item.GetScrollContainer() is not { Element: { } owner } scroll) return;
        var row = item.GetBoundingClientRect();
        var bounds = owner.GetBoundingClientRect();
        if (row.Top < bounds.Top || row.Bottom > bounds.Bottom)
            _ = scroll.ScrollTo(0, scroll.OffsetY + row.Top - bounds.Top -
                (bounds.Height - row.Height) / 2, ScrollAnimation.Instant);
    }
    private readonly Ref<Element> _backButton = new();
    public DougongDesktop.App.Services.WorkspaceDesktop Desktop { get; set; } = null!;
    public string? SettingsRoute { get; set; }
    public bool StartFleet { get; set; }
    public bool StartTrajectory { get; set; }
    public bool StartAutomation { get; set; }
    public bool Sessions { get; set; }
    public bool Tasks { get; set; }
    public Action? ShowContext { get; set; }
    public bool StartMarket { get; set; }
    public bool Plugins { get; set; }
    public Action? Close { get; set; }

    private enum Section { Providers, Appearance, Permissions, Presets, Memories, Notifications, Subagent, Installed, Market, BuiltIns, Mcp, Packages, Voice, ComputerUse, Harness, Handoffs, Decisions, Jobs, Agents, Sessions, Automation, Trajectory, Fleet }
    private static readonly string[] Titles = ["模型提供商", "外观", "权限", "智能体预设", "记忆", "系统通知", "子智能体参数", "已安装", "发现与安装", "内置与实验性插件", "MCP 连接器", "NuGet 原生包", "语音输入", "电脑操作", "Auto Harness", "任务交接", "项目决策", "后台任务", "子智能体", "会话管理", "自动化任务", "会话轨迹", "智能体编队"];
    public static int DiagnosticNavBuildCount { get; private set; }
    public static int DiagnosticContentBuildCount => ManagementSectionHost.DiagnosticBuildCount;
    private readonly State<int> _version = new(0);
    private ManagementSectionHost? _sectionHost;
    private Section _section;
    private readonly Dictionary<string, string> _fields = new();
    private readonly HashSet<string> _collapsedGroups = new(StringComparer.Ordinal);
    private readonly HashSet<string> _expandedBlocks = new(StringComparer.Ordinal);
    private ServerEvent? _data;
    private string? _pending;
    private enum DraftKind { Preset, Memory, Mcp, MarketIndex }
    private sealed record PendingDraft(string RequestId, DraftKind Kind, string? Transport = null);
    private PendingDraft? _pendingDraft;
    private sealed record ConfirmDialogState(string Key, string Title, string Description, Action Action, bool Danger, string Css);
    private Element? _dialogOrigin;
    private ConfirmDialogState? _confirmDialog
    {
        get;
        set
        {
            if (value != null && field == null) _dialogOrigin = Root?.FocusManager.FocusedElement;
            field = value;
        }
    }

    private void RestoreDialogFocus()
    {
        var origin = _dialogOrigin;
        _dialogOrigin = null;
        var section = _section;
        Root?.RequestAfterLayout(() =>
        {
            if (!IsMounted || _section != section || _confirmDialog != null || _discardPrompt != null) return;
            if (origin is { IsAttached: true, IsFocusable: true } && origin.Focus()) return;
            _activeLink.Current?.Focus();
        });
    }

    private bool _formDirty;
    private bool _cancellingInstall;
    private Action? _pendingNavigation;
    private string? _discardPrompt;
    public ToastStore Notices { get; set; } = new();
    private string _progress = "";
    private bool Busy => _pending is not null || _nativeOperation is not null;
    private bool HasUnsavedChanges =>
        (_section == Section.Providers && (EditingModel || _catalogEdited || _resetModels || _formDirty)) ||
        (_section == Section.Automation && _editingTask != null && _formDirty) ||
        (_section == Section.Decisions && _decision != null && _formDirty) ||
        (_section == Section.Handoffs && _handoff?.State == "draft" && _formDirty) ||
        (_section is Section.BuiltIns or Section.Subagent or Section.Voice && _formDirty);

    internal void RequestClose() => GuardUnsaved("返回会话将放弃未保存的修改。", () => Close?.Invoke());

    private void GuardUnsaved(string prompt, Action proceed)
    {
        if (!HasUnsavedChanges)
        {
            _pendingNavigation = null;
            _discardPrompt = null;
            proceed();
            return;
        }
        _dialogOrigin = Root?.FocusManager.FocusedElement;
        _pendingNavigation = proceed;
        _discardPrompt = prompt;
        Refresh();
    }

    private void ConfirmDiscardNavigation()
    {
        _dialogOrigin = null;
        var action = _pendingNavigation;
        _pendingNavigation = null;
        _discardPrompt = null;
        _formDirty = false;
        _catalogEdited = _resetModels = false;
        _draftModel = null;
        _editingTask = null;
        _decision = null;
        action?.Invoke();
    }

    private void CancelDiscardNavigation()
    {
        _pendingNavigation = null;
        _discardPrompt = null;
        Refresh();
        RestoreDialogFocus();
    }
    private static string Id() => Guid.NewGuid().ToString("N");
    private void Refresh() => _version.Value = _version.Peek() + 1;
    private void RefreshContent()
    {
        if (_sectionHost is { IsMounted: true } host) host.Refresh();
        else Refresh();
    }
    // Reveal the start of the result, even when its card is taller than the viewport.
    private void RevealResult(Ref<Element> result, double precedingSpace = 8)
    {
        var section = _section;
        Root?.RequestAfterLayout(() =>
        {
            if (!IsMounted || _section != section || result.Current is not { IsAttached: true } element ||
                element.GetScrollContainer() is not { Element: { } owner } scroll) return;
            var viewport = owner.GetBoundingClientRect();
            var row = element.GetBoundingClientRect();
            if (row.Top < viewport.Top || row.Top + Math.Min(200, viewport.Height) > viewport.Bottom)
                _ = scroll.ScrollTo(0, scroll.OffsetY + row.Top - viewport.Top - precedingSpace, ScrollAnimation.Instant);
        });
    }

    private void Progress(string message)
    {
        Notices.Dismiss("management");
        _progress = message;
        Refresh();
    }

    private void Status(string message)
    {
        _progress = "";
        if (string.IsNullOrWhiteSpace(message)) Notices.Dismiss("management");
        else Notices.Show(new ToastOptions { Id = "management", Title = message });
        Refresh();
    }

    protected override void OnMount()
    {
        Root?.RequestAfterLayout(() => { if (IsMounted) _backButton.Current?.Focus(); });
        Root!.Input.PreviewKeyDown += NavigateManagement;
        _navigationHost = Root.Host;
        if (_navigationHost != null) _navigationHost.FrameCompleted += CheckNavigationHeight;
        BindTrace?.Invoke(this);
        Extensions.DirectoryChanged += DirectoryChanged;
        Model.ManagementReply += Receive;
        Model.Changed += ConnectionChanged;
        Open(StartMarket ? Section.Market : StartFleet ? Section.Fleet : StartTrajectory ? Section.Trajectory : StartAutomation ? Section.Automation : Sessions ? Section.Sessions : Tasks ? Section.Handoffs : Plugins ? Section.Installed : Route(SettingsRoute));
    }

    private static Section Route(string? route) => route switch
    {
        "general" => Section.Appearance,
        "permissions" => Section.Permissions,
        "plugins" => Section.BuiltIns,
        "presets" => Section.Presets,
        "notifications" => Section.Notifications,
        "subagents" => Section.Subagent,
        "memories" => Section.Memories,
        "harness" => Section.Harness,
        _ => Section.Providers
    };

    internal static string RouteTitle(string route) => Titles[(int)Route(route)];

    protected override void OnUnmount()
    {
        Notices.Dismiss("management");
        StopPolling();
        if (Root != null) Root.Input.PreviewKeyDown -= NavigateManagement;
        if (_navigationHost != null) _navigationHost.FrameCompleted -= CheckNavigationHeight;
        _navigationHost = null;
        BindTrace?.Invoke(null);
        Extensions.DirectoryChanged -= DirectoryChanged;
        Model.ManagementReply -= Receive;
        Model.Changed -= ConnectionChanged;
        _sectionHost = null;
        _nativeOperation = null;
        _fields.Clear();
    }

    private void ConnectionChanged()
    {
        if (_section == Section.ComputerUse && !Model.Connected)
        {
            _cuaRequest = null;
            _confirmDialog = null;
            _pending = null;
            _pendingDraft = null;
            _data = null;
            Status("连接已断开，请重新连接后刷新");
        }
        if (_section == Section.Voice)
        {
            if (!Model.VoiceConfigPending)
            {
                if (_voiceSaving)
                {
                    _voiceSaving = false;
                    if (Model.VoiceNotice == "语音配置已保存。") _formDirty = false;
                }
                if (Model.Voice is { } voice && !_fields.ContainsKey("voice-provider")) LoadVoice(voice);
            }
            Refresh();
        }
        if (_section >= Section.Handoffs)
        {
            if (!DougongDesktop.Ui.Core.WorkspaceCatalog.PathComparer.Equals(Model.Workspace, _workspace) || Model.Current?.Id != _sessionId)
            {
                if (HasUnsavedChanges)
                {
                    _review = null;
                    _taskRequest = null;
                    _pending = null;
                    _pendingDraft = null;
                    Status(Model.Connected
                        ? "当前工作区或会话已变更，未保存草稿已保留，请先复制后再返回。"
                        : "连接已断开，未保存草稿已保留，请先复制或重新连接后再操作。");
                    return;
                }
                Close?.Invoke();
                return;
            }
            if (!Model.Connected) { _review = null; _taskRequest = null; }
            Refresh();
        }
        if (!Model.Connected && Busy && _section != Section.Packages)
        {
            _pending = _installing = null;
            _pendingDraft = null;
            _cancellingInstall = false;
            Status("连接已断开，请重新连接后刷新");
        }
    }

    private void Open(Section section)
    {
        _nativeOperation = null;
        StopPolling();
        _editingTask = null;
        _taskRequest = null;
        _review = null;
        _handoff = null;
        _decision = null;
        _formDirty = false;
        _voiceSaving = false;
        _pendingNavigation = null;
        _discardPrompt = null;
        _cancellingInstall = false;
        _workspace = Model.Workspace;
        _sessionId = Model.Current?.Id;
        _cuaRequest = null;
        if (_section != Section.Fleet || section != Section.Fleet) ResetFleet();
        ResetTrajectory();
        _section = section;
        _revealSection = true;
        _collapsedGroups.Remove(GroupTitleFor(section));
        _expandedBlocks.Clear();
        _data = null;
        _confirmDialog = null;
        _pending = null;
        _pendingDraft = null;
        _fields.Clear();
        _profile = null;
        ResetEditor(null, null, null);
        _inspection = null;
        _installing = null;
        _results = null;
        _returnPlugin = null;
        _selection = null;
        _detail = null;
        _versions = null;
        _progress = "";
        Notices.Dismiss("management");
        if (section == Section.Notifications)
        {
            CheckNotifications();
            return;
        }
        if (section == Section.Voice)
        {
            if (Model.TrackingPreparation && Model.Voice is { } state) LoadVoice(state);
            else Model.RefreshVoice();
            Refresh();
            return;
        }
        if (section == Section.Packages)
        {
            _editDirectory = false;
            _fields["native-feed"] = Preferences.PluginFeed ?? "";
            _entries = [];
            _packages = [];
            ReadPackages();
            return;
        }
        if (section >= Section.Handoffs)
        {
            OpenTaskSection();
            return;
        }
        var id = Id();
        ClientCommand? command = section switch
        {
            Section.Providers => new GetProviderConfigCommand { RequestId = id },
            Section.Permissions => new ListPermissionPresetsCommand { RequestId = id },
            Section.Presets => new ListAgentPresetsCommand { RequestId = id },
            Section.Memories => new ListMemoriesCommand { RequestId = id, Workspace = Model.Workspace },
            Section.Installed => new ListDshBundlesCommand { RequestId = id },
            Section.Market => new ListDshMarketIndexesCommand { RequestId = id },
            Section.BuiltIns or Section.Subagent => new GetBuiltInPluginsConfigCommand { RequestId = id },
            Section.ComputerUse => new GetCuaStatusCommand { RequestId = id },
            Section.Harness => new GetHarnessOverviewCommand { RequestId = id },
            Section.Mcp => new ListMcpServersCommand { RequestId = id },
            _ => null
        };
        if (command is not null) Send(command);
        else Refresh();
    }

    private void Send(ClientCommand command, DraftKind? draft = null, string? draftTransport = null)
    {
        if (Busy) return;
        _confirmDialog = null;
        if (_section == Section.ComputerUse) _cuaRequest = command;
        _pending = command.RequestId;
        _pendingDraft = draft is { } kind ? new(command.RequestId, kind, draftTransport) : null;
        if (command is InstallDshBundleCommand) { _installing = command.RequestId; _cancellingInstall = false; }
        Progress("正在处理…");
        Model.RequestManagement(command);
    }

    private void Receive(ServerEvent reply)
    {
        if ((_section is Section.Trajectory or Section.Fleet) && reply is SessionOpenedEvent or TurnStartedEvent or TurnCompletedEvent
            or ItemAddedEvent or ItemUpdatedEvent or SubagentsListedEvent or SubagentUpdatedEvent)
            _turns = null;
        if (_section == Section.Automation && reply is ScheduledTasksListedEvent { RequestId: null } update)
        {
            _data = update;
            _confirmDialog = null;
            Refresh();
            return;
        }
        if (_pending is null) return;
        if (reply is DshInstallProgressEvent progress && progress.TargetRequestId == _pending)
        {
            Progress(progress.Stage);
            return;
        }
        if (reply.RequestId != _pending) return;
        if (_cuaRequest != null) { ReceiveComputerUse(reply, _cuaRequest); return; }
        if (_taskRequest != null) { ReceiveProject(reply); return; }
        string? error;
        switch (reply)
        {
            case CommandFailedEvent failed: error = failed.Message; break;
            case ProviderConfigEvent provider:
                error = provider.Error;
                if (error is null) LoadProvider(provider.Config);
                break;
            case ProviderModelsFetchedEvent fetched:
                error = fetched.Error;
                if (error is null) error = ShowCandidates(fetched.Models);
                break;
            case PermissionPresetListedEvent: error = null; break;
            case AgentPresetsListedEvent list: error = list.Error; break;
            case MemoriesListedEvent list: error = list.Error; break;
            case McpServersListedEvent list: error = list.Error; break;
            case BuiltInPluginsConfigEvent config:
                error = config.Error;
                if (error is null) LoadBuiltIns(config.Config);
                break;
            case DshBundlesListedEvent list: error = list.Error; break;
            case DshMarketIndexesListedEvent indexes: error = indexes.Error; break;
            case DshMarketSearchResultEvent result:
                error = result.Error;
                _results = result;
                _returnPlugin = null;
                break;
            case DshMarketDetailEvent detail when _selection is { } target:
                error = detail.Name != target.Plugin.Name || detail.Version != target.Version.Version
                    ? "返回的插件或版本与请求不符，请刷新索引。"
                    : detail.Error ?? (detail.Status == "error" ? "读取详情失败，请重试。" : null);
                if (error == null) _detail = detail;
                break;
            case DshBundleInspectedEvent inspected:
                _inspection = inspected.Inspection;
                error = _inspection.Problem;
                break;
            case DshBundleVersionsEvent versions:
                _versions = versions;
                error = versions.Error;
                break;
            case DshBundleChangedEvent change:
                _installing = _pending = null;
                _pendingDraft = null;
                _cancellingInstall = false;
                if (change.Error is null) Open(Section.Installed);
                else Status(change.Error);
                return;
            case HarnessOverviewEvent harness:
                _harnessOverview = harness;
                error = harness.Error;
                break;
            default: return;
        }
        var pendingDraft = _pendingDraft;
        _installing = _pending = null;
        _pendingDraft = null;
        _cancellingInstall = false;
        if (error is null)
        {
            if (reply is ProviderConfigEvent or BuiltInPluginsConfigEvent)
                _formDirty = false;
            if (pendingDraft is { } draft && draft.RequestId == reply.RequestId)
            {
                if (reply is AgentPresetsListedEvent && draft.Kind == DraftKind.Preset)
                {
                    _fields.Remove("preset-name");
                    _fields.Remove("preset-description");
                    _fields.Remove("preset-prompt");
                }
                else if (reply is MemoriesListedEvent && draft.Kind == DraftKind.Memory)
                {
                    _fields.Remove("memory-key");
                    _fields.Remove("memory-value");
                }
                else if (reply is McpServersListedEvent && draft.Kind == DraftKind.Mcp)
                {
                    _fields.Remove("mcp-name");
                    if (draft.Transport is { } transport)
                    {
                        _fields.Remove("mcp-draft-" + transport);
                        if ((Optional("transport") ?? "stdio") == transport)
                            _fields.Remove("mcp-target");
                    }
                }
                else if (reply is DshMarketIndexesListedEvent && draft.Kind == DraftKind.MarketIndex)
                {
                    _fields.Remove("index-url");
                }
            }
        }
        if (error is null && reply is not (ProviderModelsFetchedEvent or DshMarketSearchResultEvent or DshMarketDetailEvent or DshBundleInspectedEvent or DshBundleVersionsEvent))
            _data = reply;
        Status(error ?? (reply is ProviderConfigEvent { Saved: true } or BuiltInPluginsConfigEvent { Saved: true }
            ? "已保存" : ""));
        if (error == null && reply is DshMarketSearchResultEvent) RevealResult(_marketResults);
    }

    protected override Node Build()
    {
        var chromeRev = _version.Value;
        DiagnosticNavBuildCount++;
        var back = Btn("返回会话", RequestClose, "admin-back");
        back.Variant = ButtonVariant.Ghost;
        back.Children = [Glyph(DesktopIcons.ArrowLeft), new Text("返回会话")];
        back.Ref = _backButton;
        var nav = new List<Node>();
        void Group(string title, params Section[] sections)
        {
            var containsActive = Array.IndexOf(sections, _section) >= 0;
            var collapsed = !containsActive && _collapsedGroups.Contains(title);
            var groupRest = new AttributeDictionary
            {
                ["aria-expanded"] = collapsed ? "false" : "true",
                ["aria-label"] = $"{title}分组"
            };
            nav.Add(new Button
            {
                Class = "dg-admin-nav-group",
                Variant = ButtonVariant.Ghost,
                Rest = groupRest,
                Children = [Glyph(collapsed ? DesktopIcons.ChevronRight : DesktopIcons.ChevronDown), new Text(title)],
                OnClick = _ =>
                {
                    if (containsActive) return;
                    if (!_collapsedGroups.Add(title)) _collapsedGroups.Remove(title);
                    Refresh();
                }
            });
            if (collapsed) return;
            foreach (var section in sections)
            {
                var target = section;
                var link = SelectedBtn(Titles[(int)target], () =>
                {
                    if (target == _section) return;
                    GuardUnsaved("切换页面将放弃当前未保存的修改。", () => Open(target));
                }, $"admin-{target}", target == _section, nav: true);
                if (target == _section)
                {
                    link.Ref = _activeLink;
                    if (_revealSection)
                    {
                        _revealSection = false;
                        Root?.RequestAfterLayout(RevealActiveLink);
                    }
                }
                link.Children = [Glyph(SectionIcon(target)), Box("dg-admin-nav-label", new Text(Titles[(int)target]))];
                link.Rest ??= new AttributeDictionary();
                link.Rest["aria-label"] = Titles[(int)target];
                nav.Add(link);
            }
        }
        Group("通用", Section.Appearance, Section.Notifications, Section.Memories);
        Group("模型与智能体", Section.Providers, Section.Presets, Section.Subagent);
        Group("权限与设备", Section.Permissions, Section.Voice, Section.ComputerUse);
        Group("插件管理", Section.Installed, Section.Market, Section.BuiltIns, Section.Mcp, Section.Packages);
        Group("运行监控", Section.Harness, Section.Fleet, Section.Trajectory, Section.Sessions);
        Group("协作与自动化", Section.Handoffs, Section.Decisions, Section.Jobs, Section.Agents, Section.Automation);
        var links = Box("dg-admin-links", [..nav]);
        links.Ref = _navigationLinks;
        var navBar = Box("dg-admin-nav", back, links);
        navBar.Role = Role.Navigation;
        navBar.AriaLabel = "设置与管理导航";
        var mainChildren = new List<Node>
        {
            BuildPageHeader()
        };
        if (_progress.Length > 0)
        {
            var progress = Box("dg-admin-progress-wrap",
                new Progress { Indeterminate = true, Class = "dg-admin-progress", Label = _progress });
            progress.Attributes["aria-live"] = "polite";
            mainChildren.Add(progress);
        }
        mainChildren.Add(new ManagementSectionHost
        {
            Key = "section-host",
            ChromeRevision = chromeRev,
            RenderContent = BuildSectionContent,
            OnMounted = host => _sectionHost = host
        });
        var rootChildren = new List<Node> { navBar, Box("dg-admin-main", [..mainChildren]) };
        if (_confirmDialog is { } confirm)
        {
            rootChildren.Add(new Dialog
            {
                Open = true,
                OpenChanged = open => { if (!open) CancelConfirm(); },
                Children =
                [
                    new DialogContent
                    {
                        Class = "dg-dialog", CloseLabel = "取消",
                        RenderBody = () => new Fragment
                        {
                            Children =
                            [
                                new DialogHeader
                                {
                                    Children =
                                    [
                                        new DialogTitle { Children = [new Text("确认" + confirm.Title)] },
                                        new Div
                                        {
                                            Class = "dg-confirm-body", Ref = _confirmBody,
                                            Children = [new DialogDescription { Children = [new Text(confirm.Description)] }]
                                        }
                                    ]
                                },
                                new DialogFooter
                                {
                                    Children =
                                    [
                                        Btn("取消", CancelConfirm, "admin-confirm-cancel", disabled: Busy),
                                        Btn("确认" + confirm.Title, ExecuteConfirm, $"admin-confirm-ok {confirm.Css}",
                                            primary: !confirm.Danger, danger: confirm.Danger, disabled: Busy)
                                    ]
                                }
                            ]
                        }
                    }
                ]
            });
        }
        if (_discardPrompt is { } discard)
        {
            rootChildren.Add(new Dialog
            {
                Open = true,
                OpenChanged = open => { if (!open) CancelDiscardNavigation(); },
                Children =
                [
                    new DialogContent
                    {
                        Class = "dg-dialog", CloseLabel = "取消",
                        RenderBody = () => new Fragment
                        {
                            Children =
                            [
                                new DialogHeader
                                {
                                    Children =
                                    [
                                        new DialogTitle { Children = [new Text("未保存的修改")] },
                                        new DialogDescription { Children = [new Text(discard)] }
                                    ]
                                },
                                new DialogFooter
                                {
                                    Children =
                                    [
                                        Btn("继续编辑", CancelDiscardNavigation, "admin-keep-editing"),
                                        Btn("放弃修改", ConfirmDiscardNavigation, "admin-discard-changes", danger: true)
                                    ]
                                }
                            ]
                        }
                    }
                ]
            });
        }
        return Box("dg-admin", [..rootChildren]);
    }

    private Node BuildSectionContent()
    {
        var content = new List<Node>();
        if (_section >= Section.Handoffs) TaskContent(content);
        else if (_section == Section.Harness) HarnessSettings(content);
        else if (_section == Section.ComputerUse && _data is CuaStatusEvent) ComputerUseSettings(content);
        else if (_section == Section.Voice) VoiceSettings(content);
        else if (_section == Section.Notifications) NotificationSettings(content);
        else if (_section == Section.Subagent && _data is BuiltInPluginsConfigEvent built) SubagentSettings(content, built.Config.Subagent);
        else if (_section == Section.Appearance) Appearance(content);
        else if (_section == Section.Packages) NativePackages(content);
        else if (_data is not null)
        {
            if (_section < Section.Installed) Settings(content);
            else PluginSettings(content);
        }
        else
        {
            BuildSectionPlaceholder(content);
        }
        if (_installing is { } targetInstall)
            content.Insert(0, Btn(_cancellingInstall ? "正在取消安装…" : "取消安装", () =>
            {
                if (_cancellingInstall) return;
                _cancellingInstall = true;
                RefreshContent();
                Model.RequestManagement(new CancelDshInstallCommand { RequestId = Id(), TargetRequestId = targetInstall });
            }, "admin-cancel-install", disabled: _cancellingInstall, loading: _cancellingInstall));
        // A new section starts at the top. Keep scroll position on in-section updates.
        var scroll = Box("dg-admin-scroll", Box("dg-admin-stack", [..content]));
        // Only nested plots and text fields should pan horizontally.
        if (_section is Section.Fleet or Section.Trajectory or Section.Handoffs)
            scroll.Style = "overflow-x:hidden;";
        // Editing replaces the list. A scrolled list offset would hide the form actions.
        scroll.Key = _section switch
        {
            Section.Market when _selection != null => "market-detail",
            Section.Automation when _editingTask != null => "schedule-editor",
            Section.Decisions when _decision != null => "decision-editor",
            _ => _section.ToString()
        };
        return scroll;
    }

    private Node BuildPageHeader()
    {
        var titleBlock = new Div
        {
            Class = "dg-admin-header-title",
            Children =
            [
                new Badge { Variant = BadgeVariant.Secondary, Children = [new Text(GroupTitleFor(_section))] },
                new Div { Class = "dg-admin-heading", Role = Role.Heading, Children = [new Text(Titles[(int)_section])] }
            ]
        };
        var actions = new List<Node>();
        if (!Model.Connected)
            actions.Add(new Badge { Variant = BadgeVariant.Danger, Children = [new Text("未连接")] });
        if (_section == Section.Providers)
            actions.Add(Btn("打开配置文件", OpenProviderFile, "admin-open-config",
                disabled: Preferences.ProviderConfigPath == null || _openingConfig, loading: _openingConfig));
        actions.Add(Btn("刷新", () => GuardUnsaved("刷新将放弃未保存的修改。", () => Open(_section)),
            "admin-refresh", disabled: Busy || Model.Opening, loading: Busy, ariaLabel: "刷新当前页面"));
        return Box("dg-admin-header", titleBlock, Box("dg-admin-row", [..actions]));
    }

    private static string GroupTitleFor(Section section) => section switch
    {
        Section.Appearance or Section.Notifications or Section.Memories => "通用",
        Section.Providers or Section.Presets or Section.Subagent => "模型与智能体",
        Section.Permissions or Section.Voice or Section.ComputerUse => "权限与设备",
        Section.Installed or Section.Market or Section.BuiltIns or Section.Mcp or Section.Packages => "插件管理",
        Section.Harness or Section.Fleet or Section.Trajectory or Section.Sessions => "运行监控",
        _ => "协作与自动化"
    };

    private void BuildSectionPlaceholder(List<Node> content)
    {
        if (Busy)
        {
            content.Add(new Card
            {
                Class = "dg-admin-skeleton-card",
                Children =
                [
                    new CardContent
                    {
                        Children =
                        [
                            Box("dg-admin-stack",
                                new Skeleton { Shape = SkeletonShape.Text, Lines = 4, IsLoading = true, Class = "dg-admin-skeleton" },
                                Note("正在加载…"))
                        ]
                    }
                ]
            });
            return;
        }
        if (!Model.Connected)
        {
            content.Add(new EmptyState
            {
                Class = "admin-empty-disconnected",
                Title = "引擎未连接",
                Description = "与本地 AgentHost 的连接已断开，重新连接后可刷新恢复数据。",
                ActionLabel = "刷新重试",
                OnAction = () => Open(_section)
            });
            return;
        }
        content.Add(new EmptyState
        {
            Class = "admin-empty-retry",
            Title = "暂未加载数据",
            Description = "当前页面尚未收到响应，可重新拉取最新状态。",
            ActionLabel = "立即刷新",
            OnAction = () => Open(_section)
        });
    }

    private void CancelConfirm()
    {
        if (_confirmDialog is null) return;
        _confirmDialog = null;
        Refresh();
        RestoreDialogFocus();
    }

    private void ExecuteConfirm()
    {
        if (_confirmDialog is not { } pending) return;
        _confirmDialog = null;
        _dialogOrigin = null;
        pending.Action();
        Refresh();
    }

    private Node ExpandableTextBlock(string key, string text, string collapsedMaxHeight, bool mono = false)
    {
        var isLong = text.Length > 420 || text.Count(c => c == '\n') >= 8;
        var expanded = isLong && _expandedBlocks.Contains(key);
        var bodyClass = mono ? "dg-task-output-body" : "dg-trace-text-body";
        var body = new Div { Class = bodyClass, Children = [new Text(text)] };
        Node contentNode = expanded
            ? body
            : new ScrollArea
            {
                Class = mono ? "dg-task-output" : "dg-trace-text",
                MaxHeight = collapsedMaxHeight,
                ShowFadeMask = true,
                FadeSizePx = 24,
                Children = [body]
            };
        if (!isLong) return contentNode;
        var toggleRest = new AttributeDictionary { ["aria-expanded"] = expanded ? "true" : "false" };
        var toggle = new Button
        {
            Class = "dg-expand-text",
            Variant = ButtonVariant.Ghost,
            Rest = toggleRest,
            Children = [new Text(expanded ? "收起" : "展开全部")],
            OnClick = _ =>
            {
                if (!_expandedBlocks.Add(key)) _expandedBlocks.Remove(key);
                RefreshContent();
            }
        };
        return Box("dg-expand-block", contentNode, toggle);
    }

    private static AwAUI.UI.Icon Glyph(AwAUI.Svg.SvgDocument icon) =>
        new() { Document = icon, Size = DesktopIcons.ActionSize };

    private static AwAUI.Svg.SvgDocument SectionIcon(Section section) => section switch
    {
        Section.Appearance => DesktopIcons.Palette,
        Section.Notifications => DesktopIcons.Bell,
        Section.Memories => DesktopIcons.Database,
        Section.Providers => DesktopIcons.Cpu,
        Section.Presets => DesktopIcons.User,
        Section.Subagent => DesktopIcons.SlidersHorizontal,
        Section.Permissions => DesktopIcons.Key,
        Section.Voice => DesktopIcons.Volume2,
        Section.ComputerUse => DesktopIcons.ShieldCheck,
        Section.Installed => DesktopIcons.Package,
        Section.Market => DesktopIcons.Globe,
        Section.BuiltIns => DesktopIcons.Layers,
        Section.Mcp => DesktopIcons.Server,
        Section.Packages => DesktopIcons.HardDrive,
        Section.Harness => DesktopIcons.Gauge,
        Section.Fleet => DesktopIcons.Users,
        Section.Trajectory => DesktopIcons.ChartLine,
        Section.Sessions => DesktopIcons.MessageSquare,
        Section.Handoffs => DesktopIcons.GitBranch,
        Section.Decisions => DesktopIcons.Flag,
        Section.Jobs => DesktopIcons.Activity,
        Section.Agents => DesktopIcons.Brain,
        Section.Automation => DesktopIcons.Calendar,
        _ => DesktopIcons.Settings
    };

    private static Div Box(string css, params Node[] children) => new() { Class = css, Children = [.. children] };
    private static Div Row(params Node[] children) => Box("dg-admin-row", children);
    private static Div Heading(string text) => Box("dg-admin-heading", new Text(text));
    private static Div Note(string text) => Box("dg-admin-note", new Text(text));
    private static Card Block(string title, params Node[] children) => new()
    {
        Children = [new CardHeader { Children = [new CardTitle
            {
                Class = title.Length > 64 ? "dg-long-title" : null,
                Rest = title.Length > 64 ? new AttributeDictionary { ["title"] = title } : null,
                Children = [new Text(title)]
            }] },
            new CardContent { Children = [Box("dg-admin-stack", children)] }]
    };

    private static Button Btn(string text, Action action, string css = "", bool primary = false, bool disabled = false, bool danger = false, bool loading = false, string? ariaLabel = null) =>
        new() { Children = [new Text(text)], Class = css,
            Variant = danger ? ButtonVariant.Danger : primary ? ButtonVariant.Primary : ButtonVariant.Secondary,
            Disabled = disabled, IsLoading = loading,
            Rest = ariaLabel is null ? null : new AttributeDictionary { ["aria-label"] = ariaLabel },
            OnClick = _ => action() };

    private static CopyButton CopyIconBtn(string text, string ariaLabel) =>
        new()
        {
            Text = text,
            IconOnly = true,
            Variant = ButtonVariant.Ghost,
            Class = "dg-copy-btn",
            Rest = new AttributeDictionary { ["aria-label"] = ariaLabel }
        };

    private static Button SelectedBtn(string text, Action action, string css, bool selected, bool disabled = false, bool nav = false)
    {
        var rest = new AttributeDictionary();
        if (nav) { if (selected) rest["aria-current"] = "page"; }
        else rest["aria-pressed"] = selected ? "true" : "false";
        return new()
        {
            Children = [new Text(text)],
            Class = css,
            Variant = selected ? ButtonVariant.Secondary : ButtonVariant.Ghost,
            Disabled = disabled,
            Rest = rest.Count > 0 ? rest : null,
            OnClick = _ => action()
        };
    }

    private Node Confirm(string key, string title, Action action, bool disabled = false, string css = "admin-confirm", bool danger = false, string? subject = null, string? description = null)
    {
        if (description == null)
        {
            description = string.IsNullOrWhiteSpace(subject)
                ? $"确认要执行「{title}」吗？"
                : $"将对「{subject}」执行此操作。";
            if (danger) description += "确认后立即生效。";
        }
        return Btn(title, () =>
        {
            _confirmDialog = new ConfirmDialogState(key, title, description, action, danger, css);
            Refresh();
        }, css, disabled: Busy || disabled, danger: danger);
    }

    private string Get(string key) => _fields.GetValueOrDefault(key, "").Trim();
    private string? Optional(string key) => Get(key) is { Length: > 0 } value ? value : null;
    private Node Field(string key, string label, bool secret = false, bool multiline = false, bool? disabled = null)
    {
        var value = _fields.GetValueOrDefault(key, "");
        void Update(string text)
        {
            _fields[key] = text;
            if (_section is Section.Providers or Section.Automation or Section.Decisions or Section.Handoffs or Section.BuiltIns or Section.Subagent or Section.Voice)
                _formDirty = true;
            if (_section == Section.Providers && key == "provider-model") RefreshContent();
            if (_section == Section.Subagent && key is "allowed" or "sub-model") RefreshContent();
            if (key == "native-feed" && _entries.Count != 0)
            {
                _entries = [];
                Status("安装源已更改，请重新搜索。");
            }
            if (key is "bundle-spec" or "bundle-registry" && _inspection is not null)
            {
                _inspection = null;
                RefreshContent();
            }
            if (_confirmDialog is not null) { _confirmDialog = null; Refresh(); }
        }
        var isDisabled = disabled ?? (Busy || (_section == Section.Voice && Model.VoiceConfigPending));
        var rest = new AttributeDictionary { ["aria-label"] = label };
        Node field = multiline
            ? new Textarea { Id = key, Rest = rest, Value = value, ValueChanged = Update, Disabled = isDisabled }
            : new Input { Id = key, Rest = rest, Value = value, ValueChanged = Update, Disabled = isDisabled, InputType = secret ? "password" : "text" };
        return new FormField
        {
            Id = key,
            Label = label,
            Disabled = isDisabled,
            Class = "dg-admin-field",
            Child = field
        };
    }
}
