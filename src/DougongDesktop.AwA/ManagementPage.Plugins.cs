using AwA.Arc;
using AwAUI.UI;

namespace DougongDesktop.AwAFrontend;

public sealed partial class ManagementPage
{
    private DshBundleInspection? _inspection;
    private DshMarketSearchResultEvent? _results;
    private string? _installing;
    private string? _configuration;
    private DshBundleVersionsEvent? _versions;

    private void PluginSettings(List<Node> content)
    {
        switch (_data)
        {
            case DshBundlesListedEvent list:
                var env = list.Environment;
                content.Add(Note($"Sidecar · {env.SidecarState}   Node · {env.NodeVersion ?? "未检测到"}   pnpm · {env.PnpmVersion ?? "未检测到"}"));
                if (env.SidecarError is { } error) content.Add(new Alert { Tone = AlertTone.Danger, Description = error });
                content.Add(Row(Btn("发现与安装", () => Open(Section.Market), "add-bundle", true),
                    Btn("内置插件配置", () => Open(Section.BuiltIns))));
                if (list.Bundles.Count == 0) content.Add(new EmptyState { Title = "暂无 DSH 组合包", Description = "可前往「发现与安装」浏览或通过包名安装 DSH 插件。" });
                foreach (var bundle in list.Bundles)
                {
                    var lines = new List<Node>
                    {
                        Row(Note($"{bundle.Name} · {bundle.Status} · {bundle.ToolCount} 个工具 · {bundle.SkillCount} 项技能"),
                            CopyIconBtn(bundle.Name, $"复制包名 {bundle.Name}")),
                        new Text(bundle.Description ?? ""),
                        Row(Btn(bundle.Enabled ? "停用" : "启用", () => Send(new ToggleDshBundleCommand
                            { RequestId = Id(), Name = bundle.Name, Enabled = !bundle.Enabled }), "bundle-toggle", disabled: Busy),
                            Btn("检查更新", () => Send(new CheckDshBundleVersionsCommand
                                { RequestId = Id(), PackageName = bundle.Name }), "bundle-versions", disabled: Busy),
                            Confirm(bundle.Name, "卸载", () => Send(new RemoveDshBundleCommand { RequestId = Id(), Name = bundle.Name }), danger: true))
                    };
                    if (_versions is { Error: null } versions && versions.PackageName == bundle.Name)
                    {
                        var update = versions.NewerVersions.FirstOrDefault(x => !x.Prerelease && x.HasBundle && string.IsNullOrWhiteSpace(x.Deprecated));
                        if (update is null) lines.Add(Note("暂无可用的稳定版本"));
                        else lines.Add(Confirm("update/" + bundle.Name, $"更新到 {update.Version}", () =>
                            Send(new InstallDshBundleCommand
                            {
                                RequestId = Id(), Spec = $"{bundle.Name}@{update.Version}", Enabled = bundle.Enabled,
                                Registry = versions.Registry, ExpectedName = bundle.Name, ExpectedVersion = update.Version, IsUpdate = true
                            })));
                    }
                    if (bundle is { Enabled: true, HasClientBundle: true, HasBundleConfig: true })
                    {
                        var expanded = _configuration == bundle.Name;
                        lines.Add(Btn(expanded ? "收起配置" : "打开插件配置", () =>
                        {
                            _configuration = expanded ? null : bundle.Name;
                            RefreshContent();
                        }, "client-config"));
                        if (expanded) lines.Add(new DshSlotView { HostUrl = env.ClientHostUrl, Bundle = bundle.Name,
                            Slot = "plugins.bundle.config", SlotId = bundle.Name });
                    }
                    if (bundle.Error is { } issue) lines.Add(new Alert { Tone = AlertTone.Danger, Description = issue });
                    foreach (var row in bundle.Rows.Where(x => x.Diagnostic is not null))
                        lines.Add(new Alert { Tone = AlertTone.Warning, Description = $"{row.ModuleName} · {row.Diagnostic}" });
                    var card = Block($"{bundle.Title ?? bundle.Name}   {bundle.Version}", [..lines]);
                    card.Key = bundle.Name;
                    content.Add(card);
                }
                break;
            case DshMarketIndexesListedEvent indexes: Market(content, indexes.Indexes); break;
            case BuiltInPluginsConfigEvent config: BuiltIns(content, config.Config); break;
            case McpServersListedEvent mcp:
                var remote = Get("transport") == "sse";
                content.Add(Block("添加连接器", Field("mcp-name", "名称"),
                    Row(SelectedBtn("标准输入输出", () => SetTransport("stdio"), "mcp-transport-stdio", !remote, Busy),
                        SelectedBtn("HTTP / SSE", () => SetTransport("sse"), "mcp-transport-sse", remote, Busy)),
                    Field("mcp-target", remote ? "服务地址" : "启动命令"),
                    Btn("添加连接器", AddServer, "mcp-add", true, Busy)));
                if (mcp.Servers.Count == 0) content.Add(new EmptyState { Title = "暂无已配置的 MCP 连接器", Description = "在上方填写名称与命令或 SSE 地址以新增外部工具连接器。" });
                foreach (var server in mcp.Servers)
                {
                    var card = Block(server.Name, Note(server.Transport), Row(
                        Btn(server.Enabled ? "停用" : "启用", () => Send(new SaveMcpServerCommand
                            { RequestId = Id(), Server = server with { Enabled = !server.Enabled } }), "mcp-toggle", disabled: Busy),
                        Confirm(server.Id, "删除", () => Send(new DeleteMcpServerCommand { RequestId = Id(), Id = server.Id }), danger: true)));
                    card.Key = server.Id;
                    content.Add(card);
                }
                break;
        }
    }

    private void SetTransport(string transport)
    {
        _fields["transport"] = transport;
        _fields.Remove("mcp-target");
        RefreshContent();
    }

    private void AddServer()
    {
        var transport = Optional("transport") ?? "stdio";
        var target = Get("mcp-target");
        if (Get("mcp-name") == "" || target == "" || (transport == "sse" &&
            (!Uri.TryCreate(target, UriKind.Absolute, out var url) || url.Scheme is not ("https" or "http"))))
        { Status("请填写名称和有效的命令或服务地址"); return; }
        Send(new SaveMcpServerCommand { RequestId = Id(), Server = new("", Get("mcp-name"), transport, target) });
    }

    private void Inspect(string spec, string? registry)
    {
        if (spec.Length == 0) { Status("请填写插件包名或地址"); return; }
        _inspection = null;
        if (!string.IsNullOrWhiteSpace(registry) && !WebSource(registry)) { Status("请输入有效的 HTTP(S) npm 安装源地址。"); return; }
        Send(new InspectDshBundleCommand { RequestId = Id(), Spec = spec, Registry = registry });
    }

    private void Market(List<Node> content, IReadOnlyList<DshMarketIndexSummary> indexes)
    {
        if (_selection != null) { MarketDetail(content, _selection); return; }
        void Registry(string address)
        {
            _fields["bundle-registry"] = address;
            _inspection = null;
            Status(address == "" ? "已选择默认安装源" : "已选择 " + address);
        }
        content.Add(Block("通过包名安装", Field("bundle-spec", "包名、版本或地址"),
            Row(Btn("默认安装源", () => Registry(""), "registry-default", disabled: Busy),
                Btn("npm 官方源", () => Registry("https://registry.npmjs.org/"), "registry-npm", disabled: Busy),
                Btn("中国大陆镜像源", () => Registry("https://registry.npmmirror.com/"), "registry-mirror", disabled: Busy)),
            Field("bundle-registry", "本次安装的 npm 源（可自定义，留空使用默认源）"),
            Btn("检查插件", () => Inspect(Get("bundle-spec"), Optional("bundle-registry")), "inspect-bundle", true, Busy)));
        if (_inspection is { } check)
        {
            var valid = check is { IsBundle: true, Compatible: true, Problem: null, Name.Length: > 0, Version.Length: > 0 };
            var button = Btn("确认安装", () => Send(new InstallDshBundleCommand
            {
                RequestId = Id(), Spec = check.Spec, Registry = check.Registry,
                ExpectedName = check.Name, ExpectedVersion = check.Version
            }), "install-bundle", true, !valid || Busy);
            content.Add(Block($"{check.Name ?? check.Spec}   {check.Version}", Note(check.Registry is { Length: > 0 } source ? $"实际安装源 · {source}" : check.Spec),
                new Text(check.Description ?? ""), Note(check.Problem ?? check.Diagnostic ?? (valid ? "请确认来源可信，安装后会启用插件。" : "插件不兼容")), button));
        }
        var urls = indexes.Select(x => x.Url).ToArray();
        void SetIndexes(IEnumerable<string> values)
        {
            _results = null;
            Send(new SetDshMarketIndexesCommand { RequestId = Id(), Urls = values.Distinct().ToArray() });
        }
        void Search(string url, int offset = 0) => Send(new SearchDshMarketCommand
            { RequestId = Id(), IndexUrl = url, Text = Get("market-query"), Offset = offset });
        content.Add(Block("DSH 插件市场", Field("index-url", "索引地址"),
            Btn("添加索引", () =>
            {
                if (Get("index-url") == "") { Status("请填写索引地址"); return; }
                SetIndexes(urls.Append(Get("index-url")));
            }, "add-index", disabled: Busy), Field("market-query", "关键词")));
        if (indexes.Count == 0) content.Add(new EmptyState { Title = "暂无插件市场索引", Description = "可在上方添加自定义索引地址以浏览和搜索 DSH 插件。" });
        foreach (var index in indexes)
        {
            var card = Block(index.Title ?? index.Url, Note(index.Error ?? index.Url),
                Row(Btn("搜索", () => Search(index.Url), "search-index", disabled: Busy),
                    Confirm(index.Url, "移除索引", () => SetIndexes(urls.Where(url => url != index.Url)), danger: true)));
            card.Key = index.Url;
            content.Add(card);
        }
        if (_results is not { } result) return;
        content.Add(Note($"找到 {result.Total} 个插件"));
        foreach (var plugin in result.Plugins)
        {
            var version = plugin.Versions.FirstOrDefault(x => x.Compatible && x.Version == plugin.DefaultVersion)
                ?? plugin.Versions.FirstOrDefault(x => x.Compatible);
            var info = plugin.Versions.FirstOrDefault(x => x.Version == plugin.DefaultVersion) ?? version ?? plugin.Versions.FirstOrDefault();
            var card = Block(plugin.Title, Note(plugin.Description ?? plugin.Name),
                Row(Btn("详情", () =>
                    {
                        if (info != null) ReadDetail(new(result.IndexUrl, plugin, info));
                    }, "market-detail", disabled: info == null || Busy),
                    Btn(version is null ? "暂无兼容版本" : $"检查 {version.Version}", () =>
                    {
                        if (version != null) Inspect(version.Install.Spec, version.Install.Registry);
                    }, disabled: version is null || Busy)));
            card.Key = plugin.Name;
            content.Add(card);
        }
        if (result.NextOffset is int next)
            content.Add(Btn("下一页", () => Search(result.IndexUrl, next), disabled: Busy));
    }

    private void LoadBuiltIns(BuiltInPluginsConfigSnapshot config)
    {
        _fields.Remove("search-key");
        _fields.Remove("fetch-key");
        _fields["search-url"] = config.WebSearch.SearchBaseUrl ?? "";
        _fields["fetch-url"] = config.WebSearch.FetchBaseUrl ?? "";
        _fields["sub-model"] = config.Subagent.DefaultModel ?? "";
        _fields["allowed"] = string.Join(", ", config.Subagent.AllowedModels ?? []);
        _fields["choose-model"] = config.Subagent.AllowModelSelection ? "on" : "";
        _fields["depth"] = config.Subagent.MaxDepth.ToString();
        _fields["active"] = config.Subagent.MaxActive.ToString();
        _fields["search"] = config.WebSearch.SearchProvider;
        _fields["fetch"] = config.WebSearch.FetchProvider;
        _fields["count"] = config.WebSearch.SearchCount.ToString();
        _fields["parallel"] = config.AgentLoop.MaxParallelToolCalls.ToString();
        _fields["timeout"] = config.Shell.TimeoutMs.ToString();
        _fields["bytes"] = config.Shell.MaxOutputBytes.ToString();
    }

    private void BuiltIns(List<Node> content, BuiltInPluginsConfigSnapshot config)
    {
        Node Choices(string key, params string[] values) =>
            Row([..values.Select(value => SelectedBtn(value, () => { _fields[key] = value; _formDirty = true; Refresh(); },
                $"{key}-{value}", Get(key) == value, Busy))]);
        content.Add(Row(Btn("保存内置插件设置", () => SaveBuiltIns(config), "builtin-save", true, Busy),
            Note("密钥留空时保留原值。实验性插件开关单独生效。")));
        SubagentFields(content);
        content.Add(Btn("选择模型与恢复默认值", () => GuardUnsaved("切换页面将放弃当前未保存的修改。", () => Open(Section.Subagent)), "subagent-settings", disabled: Busy));
        content.Add(Block("网页搜索", Choices("search", "auto", "duckduckgo", "tavily", "brave", "custom", "disabled"),
            Field("count", "结果数量（1–50）"), Field("search-url", "搜索地址（可选）"), Field("search-key", "搜索 API Key", true)));
        content.Add(Block("网页获取", Choices("fetch", "http", "jina", "custom", "disabled"),
            Field("fetch-url", "获取地址（可选）"), Field("fetch-key", "获取 API Key", true)));
        content.Add(Block("智能体循环", Field("parallel", "并行工具调用上限")));
        content.Add(Block("终端执行器", Field("timeout", "超时（毫秒）"), Field("bytes", "输出上限（字节）")));
        content.Add(Heading("实验性插件"));
        content.Add(Btn("管理电脑操作权限", () => GuardUnsaved("切换页面将放弃当前未保存的修改。", () => Open(Section.ComputerUse)), "cua-settings", disabled: Busy));
        content.Add(Btn("配置语音输入", () => GuardUnsaved("切换页面将放弃当前未保存的修改。", () => Open(Section.Voice)), "voice-settings", disabled: Busy));
        foreach (var (id, title) in Experiments)
        {
            var enabled = config.ExperimentalFlags?.GetValueOrDefault(id) == true;
            content.Add(new Switch { Key = id, Id = "exp-" + id, Label = title, Checked = enabled, Disabled = Busy,
                CheckedChanged = value => Send(new UpdateBuiltInPluginsConfigCommand
                { RequestId = Id(), ExperimentalFlags = new Dictionary<string, bool> { [id] = value } }) });
        }
    }

    private void SubagentFields(List<Node> content)
    {
        content.Add(Block("子智能体", Field("depth", "最大深度（0 表示禁止嵌套）"), Field("active", "最大并发数"),
            Field("sub-model", "默认模型（可选）"), Field("allowed", "可选模型（用英文逗号分隔）"),
            new Switch { Id = "choose-model", Label = "允许智能体选择模型", Checked = Get("choose-model") == "on", Disabled = Busy,
                CheckedChanged = value => { _fields["choose-model"] = value ? "on" : ""; _formDirty = true; Refresh(); } }));
    }

    private string[] AllowedModels() => Get("allowed")
        .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
        .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    private SubagentPluginUpdate? SubagentUpdate(SubagentPluginConfig config)
    {
        var depth = Optional("depth");
        var active = Optional("active");
        var models = AllowedModels();
        bool choose = Get("choose-model") == "on";
        if (depth != null && (!int.TryParse(depth, out var d) || d < 0))
            Status("最大深度必须是非负整数");
        else if (active != null && (!int.TryParse(active, out var a) || a < 1))
            Status("最大并发数必须是正整数");
        else if (choose && models.Length == 0)
            Status("请至少指定一个可选模型");
        else
        {
            int? Limit(string? text, int current) => int.TryParse(text, out int n) && n != current ? n : null;
            return new(MaxDepth: Limit(depth, config.MaxDepth), ResetMaxDepth: depth == null,
                MaxActive: Limit(active, config.MaxActive), ResetMaxActive: active == null,
                DefaultModel: Optional("sub-model"), ClearDefaultModel: Optional("sub-model") == null,
                AllowModelSelection: choose, AllowedModels: models);
        }
        return null;
    }

    private void SubagentSettings(List<Node> content, SubagentPluginConfig config)
    {
        void Save()
        {
            if (SubagentUpdate(config) is { } update)
                Send(new UpdateBuiltInPluginsConfigCommand { RequestId = Id(), Subagent = update });
        }
        void Set(string name, string value)
        {
            _fields[name] = value;
            _formDirty = true;
            Status("更改尚未保存");
        }
        content.Add(Row(Btn("保存子智能体参数", Save, "subagent-save", true, Busy),
            Btn($"恢复深度（{config.DefaultMaxDepth}）", () => Set("depth", ""), "reset-depth", disabled: Busy),
            Btn($"恢复并发（{config.DefaultMaxActive}）", () => Set("active", ""), "reset-active", disabled: Busy),
            Btn("继承主模型", () => Set("sub-model", ""), "inherit-model", disabled: Busy)));
        content.Add(Note("深度和并发留空时恢复默认值。模型使用 提供商/模型 ID，留空时继承主模型。"));
        if (Model.TeamEnabled) content.Add(Note("团队模式下实际并发上限至少为 4。"));
        SubagentFields(content);
        var allowed = AllowedModels();
        var comparer = StringComparer.OrdinalIgnoreCase;
        var rows = new List<Node>();
        foreach (var route in Model.Models.Select(m => $"{m.ProviderId}/{m.Id}").Distinct(comparer))
        {
            bool selected = allowed.Contains(route, comparer);
            var row = Row(SelectedBtn(route, () => Set("sub-model", route), "subagent-model",
                    comparer.Equals(Get("sub-model"), route), Busy),
                SelectedBtn(selected ? "移出可选模型" : "加入可选模型", () =>
                    Set("allowed", string.Join(", ", selected ? allowed.Except([route], comparer) : allowed.Append(route))),
                    "subagent-allow", selected, Busy));
            row.Key = route;
            rows.Add(row);
        }
        if (rows.Count > 0) content.Add(Block("点击模型设为默认", [..rows]));
    }

    private void SaveBuiltIns(BuiltInPluginsConfigSnapshot config)
    {
        if (SubagentUpdate(config.Subagent) is not { } update) return;
        int? Change(string key, int current)
        {
            if (!int.TryParse(Get(key), out int value) || value < 1) throw new FormatException();
            return value == current ? null : value;
        }
        try
        {
            Send(new UpdateBuiltInPluginsConfigCommand
            {
                RequestId = Id(),
                Subagent = update,
                WebSearch = new(SearchProvider: Get("search"), FetchProvider: Get("fetch"), SearchCount: Change("count", config.WebSearch.SearchCount),
                    SearchBaseUrl: Get("search-url"), FetchBaseUrl: Get("fetch-url"),
                    SearchApiKey: Optional("search-key"), FetchApiKey: Optional("fetch-key")),
                AgentLoop = new(Change("parallel", config.AgentLoop.MaxParallelToolCalls)),
                Shell = new(TimeoutMs: Change("timeout", config.Shell.TimeoutMs), MaxOutputBytes: Change("bytes", config.Shell.MaxOutputBytes))
            });
        }
        catch (FormatException) { Status("请输入有效的整数，只有最大深度可以为 0"); }
    }

    private static readonly (string Id, string Title)[] Experiments =
    [
        ("voice-input", "语音输入"),
        ("read-aloud", "语音朗读"),
        ("custom-plugin-market", "自定义插件索引"),
        ("auto-review", "自动授权审查"),
        ("forge-worktree", "变更请求与工作树"),
        ("connectors", "连接器"),
        ("inspector-profile", "开发者工具"),
        ("cua-bundle", "自动电脑操作"),
        ("timeline", "时间线"),
        ("persistent-terminal", "持久终端"),
        ("cot-translation", "思考过程机器翻译"),
        ("session-search", "会话搜索"),
        ("session-titles", "随对话更新的标题"),
        ("badge-skill", "徽章技能"),
        ("ralph-loop", "Ralph 循环"),
        ("chat-import", "会话导入"),
        ("office-preview", "Office 只读预览"),
        ("subagent-codex", "Codex 子智能体"),
        ("subagent-claude-code", "Claude Code 子智能体"),
    ];
}
