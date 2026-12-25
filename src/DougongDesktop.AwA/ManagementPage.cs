using AwA.Arc;
using AwAUI.UI;
using DougongDesktop.Presentation;
using Button = AwA.Arc.Button;
using Input = AwA.Arc.Input;

namespace DougongDesktop.AwAFrontend;

public sealed partial class ManagementPage : Component
{
    public ArcExtensionHost Extensions { get; set; } = null!;
    public ConversationWorkspace Model { get; set; } = null!;
    public DesktopPreferences Preferences { get; set; } = null!;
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
    private readonly State<int> _version = new(0);
    private Section _section;
    private readonly Dictionary<string, string> _fields = new();
    private ServerEvent? _data;
    private string? _pending;
    private string? _confirm;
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
        _pendingNavigation = proceed;
        _discardPrompt = prompt;
        Refresh();
    }

    private void ConfirmDiscardNavigation()
    {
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
    }
    private static string Id() => Guid.NewGuid().ToString("N");
    private void Refresh() => _version.Value = _version.Peek() + 1;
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
        BindTrace?.Invoke(null);
        Extensions.DirectoryChanged -= DirectoryChanged;
        Model.ManagementReply -= Receive;
        Model.Changed -= ConnectionChanged;
        _nativeOperation = null;
        _fields.Clear();
    }

    private void ConnectionChanged()
    {
        if (_section == Section.ComputerUse && !Model.Connected)
        {
            _cuaRequest = null;
            _confirm = _pending = null;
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
        _data = null;
        _confirm = _pending = null;
        _fields.Clear();
        _profile = null;
        ResetEditor(null, null, null);
        _inspection = null;
        _installing = null;
        _results = null;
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

    private void Send(ClientCommand command)
    {
        if (Busy) return;
        _confirm = null;
        if (_section == Section.ComputerUse) _cuaRequest = command;
        _pending = command.RequestId;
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
            _confirm = null;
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
        _installing = _pending = null;
        _cancellingInstall = false;
        if (error is null)
        {
            if (reply is ProviderConfigEvent or BuiltInPluginsConfigEvent)
                _formDirty = false;
            if (reply is AgentPresetsListedEvent)
            {
                _fields.Remove("preset-name");
                _fields.Remove("preset-prompt");
            }
            else if (reply is MemoriesListedEvent)
            {
                _fields.Remove("memory-key");
                _fields.Remove("memory-value");
            }
            else if (reply is McpServersListedEvent)
            {
                _fields.Remove("mcp-name");
                _fields.Remove("mcp-target");
            }
            else if (reply is DshMarketIndexesListedEvent)
            {
                _fields.Remove("index-url");
            }
        }
        if (error is null && reply is not (ProviderModelsFetchedEvent or DshMarketSearchResultEvent or DshMarketDetailEvent or DshBundleInspectedEvent or DshBundleVersionsEvent))
            _data = reply;
        Status(error ?? (reply is ProviderConfigEvent { Saved: true } or BuiltInPluginsConfigEvent { Saved: true }
            ? "已保存" : ""));
    }

    protected override Node Build()
    {
        _ = _version.Value;
        var back = Btn("返回会话", RequestClose, "admin-back");
        back.Ref = _backButton;
        var nav = new List<Node> { back };
        void Group(string title, params Section[] sections)
        {
            nav.Add(Heading(title));
            foreach (var section in sections)
            {
                var target = section;
                nav.Add(SelectedBtn(Titles[(int)target], () =>
                {
                    if (target == _section) return;
                    GuardUnsaved("切换页面将放弃当前未保存的修改。", () => Open(target));
                }, $"admin-{target}", target == _section, nav: true));
            }
        }
        Group("通用", Section.Appearance, Section.Notifications, Section.Memories);
        Group("模型与智能体", Section.Providers, Section.Presets, Section.Subagent);
        Group("权限与设备", Section.Permissions, Section.Voice, Section.ComputerUse);
        Group("插件管理", Section.Installed, Section.Market, Section.BuiltIns, Section.Mcp, Section.Packages);
        Group("任务中心", Section.Harness, Section.Fleet, Section.Trajectory, Section.Handoffs, Section.Decisions, Section.Jobs, Section.Agents, Section.Sessions, Section.Automation);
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
            content.Add(Note(Busy ? "正在加载…" : Model.Connected ? "暂未加载数据，可点击上方「刷新」重试。" : "引擎未连接，重新连接后可刷新。"));
        }
        if (_section == Section.Providers)
            content.Insert(0, Btn("打开配置文件", OpenProviderFile, "admin-open-config",
                disabled: Preferences.ProviderConfigPath == null || _openingConfig));
        if (_installing is { } targetInstall)
            content.Insert(0, Btn(_cancellingInstall ? "正在取消安装…" : "取消安装", () =>
            {
                if (_cancellingInstall) return;
                _cancellingInstall = true;
                Refresh();
                Model.RequestManagement(new CancelDshInstallCommand { RequestId = Id(), TargetRequestId = targetInstall });
            }, "admin-cancel-install", disabled: _cancellingInstall));
        var navBar = Box("dg-admin-nav", [..nav]);
        navBar.Role = Role.Navigation;
        navBar.AriaLabel = "设置与管理导航";
        var mainChildren = new List<Node>
        {
            Row(Heading(Titles[(int)_section]), Btn("刷新", () => GuardUnsaved("刷新将放弃未保存的修改。", () => Open(_section)), "admin-refresh", disabled: Busy || Model.Opening))
        };
        if (_progress.Length > 0)
        {
            var progressNode = Note(_progress);
            progressNode.Attributes["aria-live"] = "polite";
            mainChildren.Add(progressNode);
        }
        mainChildren.Add(Box("dg-admin-scroll", Box("dg-admin-stack", [..content])));
        var rootChildren = new List<Node> { navBar, Box("dg-admin-main", [..mainChildren]) };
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
                        CloseLabel = "取消",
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
                ]
            });
        }
        return Box("dg-admin", [..rootChildren]);
    }

    private static Div Box(string css, params Node[] children) => new() { Class = css, Children = [.. children] };
    private static Div Row(params Node[] children) => Box("dg-admin-row", children);
    private static Div Heading(string text) => Box("dg-admin-heading", new Text(text));
    private static Div Note(string text) => Box("dg-admin-note", new Text(text));
    private static Card Block(string title, params Node[] children) => new()
    {
        Children = [new CardHeader { Children = [new CardTitle { Children = [new Text(title)] }] },
            new CardContent { Children = [Box("dg-admin-stack", children)] }]
    };

    private static Button Btn(string text, Action action, string css = "", bool primary = false, bool disabled = false, bool danger = false) =>
        new() { Children = [new Text(text)], Class = css,
            Variant = danger ? ButtonVariant.Danger : primary ? ButtonVariant.Primary : ButtonVariant.Secondary,
            Disabled = disabled, OnClick = _ => action() };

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

    private Node Confirm(string key, string title, Action action, bool disabled = false, string css = "admin-confirm", bool danger = false)
    {
        var armed = _confirm == key;
        var trigger = Btn(armed ? "确认" + title : title, () =>
        {
            if (_confirm == key) { _confirm = null; action(); }
            else { _confirm = key; Refresh(); }
        }, css, disabled: Busy || disabled, danger: danger);
        if (!armed) return trigger;
        return Row(trigger, Btn("取消", () => { _confirm = null; Refresh(); }, "admin-confirm-cancel", disabled: Busy));
    }

    private string Get(string key) => _fields.GetValueOrDefault(key, "").Trim();
    private string? Optional(string key) => Get(key) is { Length: > 0 } value ? value : null;
    private Div Field(string key, string label, bool secret = false, bool multiline = false, bool? disabled = null)
    {
        var value = _fields.GetValueOrDefault(key, "");
        void Update(string text)
        {
            _fields[key] = text;
            if (_section is Section.Providers or Section.Automation or Section.Decisions or Section.Handoffs or Section.BuiltIns or Section.Subagent or Section.Voice)
                _formDirty = true;
            if (_section == Section.Providers && key == "provider-model") Refresh();
            if (_section == Section.Subagent && key is "allowed" or "sub-model") Refresh();
            if (key == "native-feed" && _entries.Count != 0)
            {
                _entries = [];
                Status("安装源已更改，请重新搜索。");
            }
            if (key is "bundle-spec" or "bundle-registry" && _inspection is not null)
            {
                _inspection = null;
                Refresh();
            }
            if (_confirm is not null) { _confirm = null; Refresh(); }
        }
        var isDisabled = disabled ?? (Busy || (_section == Section.Voice && Model.VoiceConfigPending));
        var rest = new AttributeDictionary { ["aria-label"] = label };
        Node field = multiline
            ? new Textarea { Id = key, Rest = rest, Value = value, ValueChanged = Update, Disabled = isDisabled }
            : new Input { Id = key, Rest = rest, Value = value, ValueChanged = Update, Disabled = isDisabled, InputType = secret ? "password" : "text" };
        return Box("dg-admin-field", new Text(label), field);
    }
}
