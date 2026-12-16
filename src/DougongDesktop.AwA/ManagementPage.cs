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
    public bool Plugins { get; set; }
    public Action? Close { get; set; }

    private enum Section { Providers, Appearance, Permissions, Presets, Memories, Installed, Market, BuiltIns, Mcp, Packages }
    private static readonly string[] Titles = ["模型提供商", "外观", "权限", "智能体预设", "记忆", "已安装", "发现与安装", "内置与实验性插件", "MCP 连接器", "NuGet 原生包"];
    private readonly State<int> _version = new(0);
    private Section _section;
    private readonly Dictionary<string, string> _fields = new();
    private ServerEvent? _data;
    private string? _pending;
    private string? _confirm;
    private string _status = "";
    private bool Busy => _pending is not null || _nativeOperation is not null;
    private static string Id() => Guid.NewGuid().ToString("N");
    private void Refresh() => _version.Value = _version.Peek() + 1;
    private void Status(string message) { _status = message; Refresh(); }

    protected override void OnMount()
    {
        Model.ManagementReply += Receive;
        Model.Changed += ConnectionChanged;
        Open(Plugins ? Section.Installed : Section.Providers);
    }

    protected override void OnUnmount()
    {
        Model.ManagementReply -= Receive;
        Model.Changed -= ConnectionChanged;
        _nativeOperation = null;
        _fields.Clear();
    }

    private void ConnectionChanged()
    {
        if (!Model.Connected && Busy && _section != Section.Packages)
        {
            _pending = _installing = null;
            Status("连接已断开，请重新连接后刷新");
        }
    }

    private void Open(Section section)
    {
        _nativeOperation = null;
        _section = section;
        _data = null;
        _confirm = _pending = null;
        _fields.Clear();
        _profile = null;
        _models = [];
        _inspection = null;
        _installing = null;
        _results = null;
        _versions = null;
        _status = "";
        if (section == Section.Packages)
        {
            _fields["native-feed"] = Preferences.PluginFeed ?? "";
            _entries = [];
            _packages = [];
            ReadPackages();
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
            Section.BuiltIns => new GetBuiltInPluginsConfigCommand { RequestId = id },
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
        _pending = command.RequestId;
        if (command is InstallDshBundleCommand) _installing = command.RequestId;
        Status("正在处理…");
        Model.RequestManagement(command);
    }

    private void Receive(ServerEvent reply)
    {
        if (_pending is null) return;
        if (reply is DshInstallProgressEvent progress && progress.TargetRequestId == _pending)
        {
            Status(progress.Stage);
            return;
        }
        if (reply.RequestId != _pending) return;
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
                _models = fetched.Models;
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
                if (change.Error is null) Open(Section.Installed);
                else Status(change.Error);
                return;
            default: return;
        }
        _installing = _pending = null;
        if (error is null && reply is not (ProviderModelsFetchedEvent or DshMarketSearchResultEvent or DshBundleInspectedEvent or DshBundleVersionsEvent))
            _data = reply;
        Status(error ?? (reply is ProviderConfigEvent { Saved: true } or BuiltInPluginsConfigEvent { Saved: true }
            ? "已保存" : ""));
    }

    protected override Node Build()
    {
        _ = _version.Value;
        var nav = new List<Node> { Btn("返回会话", () => Close?.Invoke(), "admin-back") };
        foreach (var section in Enum.GetValues<Section>())
        {
            if (section == Section.Providers) nav.Add(Heading("设置"));
            if (section == Section.Installed) nav.Add(Heading("插件管理"));
            nav.Add(Btn(Titles[(int)section], () => Open(section), $"admin-{section}", section == _section));
        }
        var content = new List<Node>();
        if (_section == Section.Appearance) Appearance(content);
        else if (_section == Section.Packages) NativePackages(content);
        else if (_data is not null)
        {
            if (_section < Section.Installed) Settings(content);
            else PluginSettings(content);
        }
        if (_installing is { } target)
            content.Insert(0, Btn("取消安装", () => Model.RequestManagement(
                new CancelDshInstallCommand { RequestId = Id(), TargetRequestId = target })));
        return Box("dg-admin", Box("dg-admin-nav", [..nav]),
            Box("dg-admin-main",
                Row(Heading(Titles[(int)_section]), Btn("刷新", () => Open(_section), "admin-refresh", disabled: Busy)),
                Note(_status),
                Box("dg-admin-scroll", Box("dg-admin-stack", [..content]))));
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

    private static Button Btn(string text, Action action, string css = "", bool primary = false, bool disabled = false) =>
        new() { Children = [new Text(text)], Class = css, Variant = primary ? ButtonVariant.Primary : ButtonVariant.Secondary,
            Disabled = disabled, OnClick = _ => action() };

    private Button Confirm(string key, string title, Action action, bool disabled = false) =>
        Btn(_confirm == key ? "确认" + title : title, () =>
        {
            if (_confirm == key) action();
            else { _confirm = key; Refresh(); }
        }, "admin-confirm", disabled: Busy || disabled);

    private string Get(string key) => _fields.GetValueOrDefault(key, "").Trim();
    private string? Optional(string key) => Get(key) is { Length: > 0 } value ? value : null;
    private Div Field(string key, string label, bool secret = false, bool multiline = false)
    {
        var value = _fields.GetValueOrDefault(key, "");
        void Update(string text)
        {
            _fields[key] = text;
            if (key is "bundle-spec" or "bundle-registry" && _inspection is not null)
            {
                _inspection = null;
                Refresh();
            }
            if (_confirm is not null) { _confirm = null; Refresh(); }
        }
        Node field = multiline
            ? new Textarea { Id = key, Value = value, ValueChanged = Update, Disabled = Busy }
            : new Input { Id = key, Value = value, ValueChanged = Update, Disabled = Busy, InputType = secret ? "password" : "text" };
        return Box("dg-admin-field", new Text(label), field);
    }
}
