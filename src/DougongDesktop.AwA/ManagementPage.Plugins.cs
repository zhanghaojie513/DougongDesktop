using AwA.Arc;
using AwAUI.Svg;
using AwAUI.UI;
using Button = AwA.Arc.Button;

namespace DougongDesktop.AwAFrontend;

public sealed partial class ManagementPage
{
    private DshBundleInspection? _inspection;
    private DshMarketSearchResultEvent? _results;
    private string? _installing;
    private string? _configuration;
    private DshBundleVersionsEvent? _versions;

    private sealed record ExperimentDescriptor(
        string Id,
        string Title,
        string Description,
        SvgDocument Icon,
        bool InMoreOnly = false,
        bool ShowExperimentalBadge = true);

    private void PluginSettings(List<Node> content)
    {
        switch (_data)
        {
            case DshBundlesListedEvent list: InstalledBundles(content, list); break;
            case DshMarketIndexesListedEvent indexes: Market(content, indexes.Indexes); break;
            case BuiltInPluginsConfigEvent config: BuiltIns(content, config.Config); break;
            case McpServersListedEvent mcp: McpConnectors(content, mcp); break;
        }
    }

    private void InstalledBundles(List<Node> content, DshBundlesListedEvent list)
    {
        var env = list.Environment;
        var sidecarReady = string.IsNullOrWhiteSpace(env.SidecarError) &&
            string.Equals(env.SidecarState, "running", StringComparison.OrdinalIgnoreCase);
        var sidecarTone = env.SidecarError is not null
            ? BadgeVariant.Danger
            : sidecarReady
                ? BadgeVariant.Success
                : BadgeVariant.Warning;

        var envNodes = new List<Node>
        {
            Row(
                BadgePill($"Sidecar · {env.SidecarState}", sidecarTone, showDot: true),
                BadgePill($"Node · {env.NodeVersion ?? "未检测到"}", env.NodeAvailable ? BadgeVariant.Secondary : BadgeVariant.Warning),
                BadgePill($"pnpm · {env.PnpmVersion ?? "未检测到"}", env.PnpmAvailable ? BadgeVariant.Secondary : BadgeVariant.Warning),
                BadgePill(env.GitAvailable ? "Git · 可用" : "Git · 未检测到", BadgeVariant.Secondary)),
            Row(
                IconBtn(DesktopIcons.Search, "发现与安装", () => Open(Section.Market), "add-bundle", primary: true),
                IconBtn(DesktopIcons.Settings, "内置插件配置", () => Open(Section.BuiltIns)),
                IconBtn(DesktopIcons.Layers, "MCP 连接器", () => Open(Section.Mcp), ghost: true),
                IconBtn(DesktopIcons.FolderOpen, "NuGet 原生包", () => Open(Section.Packages), ghost: true))
        };
        if (env.SidecarError is { } error)
            envNodes.Insert(1, new Alert { Tone = AlertTone.Danger, Title = "Sidecar 异常", Description = error });

        content.Add(PluginCard(
            "插件运行环境",
            DesktopIcons.Layers,
            "管理通过 DSH 运行时加载的工具、技能与前端扩展槽位。",
            badges: [BadgePill(sidecarReady ? "环境就绪" : "需要检查", sidecarTone, showDot: true)],
            body: [.. envNodes]));

        if (list.Bundles.Count == 0)
        {
            content.Add(new EmptyState
            {
                Icon = DesktopIcons.Package,
                Title = "暂无 DSH 组合包",
                Description = "在「发现与安装」中浏览市场，或通过包名与 Git 地址安装插件。"
            });
            return;
        }

        var enabledBundles = list.Bundles.Where(x => x.Enabled).ToArray();
        var disabledBundles = list.Bundles.Where(x => !x.Enabled).ToArray();
        content.Add(PluginSectionHeader(
            DesktopIcons.Package,
            "已安装 DSH 组合包",
            $"已启用 {enabledBundles.Length} 个",
            BadgePill($"{list.Bundles.Count} 个")));

        void RenderBundleGroup(string? groupTitle, DshBundleInfo[] group)
        {
            if (group.Length == 0) return;
            if (groupTitle is not null)
                content.Add(SubGroupLabel(groupTitle, group.Length));
            foreach (var bundle in group)
                content.Add(BuildBundleCard(bundle, env));
        }

        if (enabledBundles.Length > 0 && disabledBundles.Length > 0)
        {
            RenderBundleGroup("已启用", enabledBundles);
            RenderBundleGroup("已停用", disabledBundles);
        }
        else
        {
            RenderBundleGroup(null, [.. list.Bundles]);
        }
    }

    private Card BuildBundleCard(DshBundleInfo bundle, DshEnvironmentStatus env)
    {
        var problem = ResolveBundleProblem(bundle);
        DshBundleVersionEntry? update = null;
        string? versionRegistry = null;
        var hasVersionCheck = _versions is { Error: null } checkedVersions && checkedVersions.PackageName == bundle.Name;
        if (hasVersionCheck)
        {
            versionRegistry = _versions!.Registry;
            update = _versions.NewerVersions.FirstOrDefault(x =>
                !x.Prerelease && x.HasBundle && string.IsNullOrWhiteSpace(x.Deprecated));
        }

        var badges = new List<Node>();
        if (bundle.Version is { Length: > 0 } ver)
            badges.Add(BadgePill($"v{ver}"));
        if (problem is { } tag)
            badges.Add(BadgePill(tag.Label, tag.Variant, showDot: true));
        else
            badges.Add(BadgePill(bundle.Enabled ? "已启用" : "已停用",
                bundle.Enabled ? BadgeVariant.Success : BadgeVariant.Secondary, showDot: bundle.Enabled));
        if (update is not null)
            badges.Add(BadgePill($"可更新至 {update.Version}", BadgeVariant.Warning));
        if (bundle.HasClientBundle)
            badges.Add(BadgePill("界面扩展"));

        var capabilityParts = new List<string>
        {
            bundle.Status,
            $"{bundle.ToolCount} 个工具",
            $"{bundle.SkillCount} 项技能"
        };
        if (bundle.CommandCount > 0) capabilityParts.Add($"{bundle.CommandCount} 条命令");
        if (bundle.ClientSlots is { Count: > 0 } slots) capabilityParts.Add($"{slots.Count} 个视图槽位");

        var lines = new List<Node>
        {
            Row(
                MonoNote(bundle.Name),
                CopyIconBtn(bundle.Name, $"复制包名 {bundle.Name}"),
                Note(string.Join(" · ", capabilityParts)))
        };
        if (!string.IsNullOrWhiteSpace(bundle.Description))
            lines.Add(BodyText(bundle.Description));
        if (!string.IsNullOrWhiteSpace(bundle.Source))
            lines.Add(FactLine("来源", bundle.Source, mono: true));

        var actions = new List<Node>
        {
            Btn(bundle.Enabled ? "停用" : "启用", () => Send(new ToggleDshBundleCommand
                { RequestId = Id(), Name = bundle.Name, Enabled = !bundle.Enabled }), "bundle-toggle", disabled: Busy),
            IconBtn(DesktopIcons.RefreshCw, "检查更新", () => Send(new CheckDshBundleVersionsCommand
                { RequestId = Id(), PackageName = bundle.Name }), "bundle-versions", disabled: Busy)
        };

        var hasConfigSlot = bundle is { Enabled: true, HasClientBundle: true, HasBundleConfig: true };
        var expanded = hasConfigSlot && _configuration == bundle.Name;
        if (hasConfigSlot)
        {
            actions.Add(IconBtn(DesktopIcons.Settings, expanded ? "收起配置" : "打开插件配置", () =>
            {
                _configuration = expanded ? null : bundle.Name;
                RefreshContent();
            }, "client-config"));
        }
        actions.Add(Confirm(bundle.Name, "卸载", () => Send(new RemoveDshBundleCommand
            { RequestId = Id(), Name = bundle.Name }), danger: true, subject: bundle.Title is { Length: > 0 } title ? $"{title}（{bundle.Name}）" : bundle.Name));
        lines.Add(Row([.. actions]));

        if (hasVersionCheck)
        {
            if (update is null)
            {
                lines.Add(Note("暂无可用的稳定版本"));
            }
            else
            {
                lines.Add(Box("dg-admin-item",
                    Row(
                        BadgePill($"发现新版本 v{update.Version}", BadgeVariant.Warning),
                        Confirm("update/" + bundle.Name, $"更新到 {update.Version}", () =>
                            Send(new InstallDshBundleCommand
                            {
                                RequestId = Id(),
                                Spec = $"{bundle.Name}@{update.Version}",
                                Enabled = bundle.Enabled,
                                Registry = versionRegistry,
                                ExpectedName = bundle.Name,
                                ExpectedVersion = update.Version,
                                IsUpdate = true
                            })))));
            }
        }

        if (expanded)
        {
            lines.Add(new DshSlotView
            {
                HostUrl = env.ClientHostUrl,
                Bundle = bundle.Name,
                Slot = "plugins.bundle.config",
                SlotId = bundle.Name
            });
        }
        if (bundle.Error is { } issue)
            lines.Add(new Alert { Tone = AlertTone.Danger, Title = "加载异常", Description = issue });
        var diagIdx = 0;
        foreach (var row in bundle.Rows.Where(x => x.Diagnostic is not null))
            lines.Add(new Alert { Key = $"{bundle.Name}:diag:{diagIdx++}", Tone = AlertTone.Warning, Description = $"{row.ModuleName} · {row.Diagnostic}" });

        var card = PluginCard(
            bundle.Title ?? bundle.Name,
            bundle.HasClientBundle ? DesktopIcons.Layers : DesktopIcons.Package,
            badges: badges,
            accentIcon: bundle.Enabled && problem is null,
            body: [.. lines]);
        card.Key = bundle.Name;
        return card;
    }

    private static (string Label, BadgeVariant Variant)? ResolveBundleProblem(DshBundleInfo bundle)
    {
        if (bundle.Status == "error" || !string.IsNullOrWhiteSpace(bundle.Error))
            return ("异常", BadgeVariant.Danger);
        if (bundle.Status == "missing")
            return ("包不可用", BadgeVariant.Warning);
        if (bundle.Status == "not-bundle")
            return ("未运行", BadgeVariant.Danger);
        return null;
    }

    private void McpConnectors(List<Node> content, McpServersListedEvent mcp)
    {
        var remote = Get("transport") == "sse";
        content.Add(PluginCard(
            "添加连接器",
            DesktopIcons.CirclePlus,
            "支持本地 stdio 启动命令与远程 HTTP / SSE 端点，保存后立即供智能体调用。",
            body:
            [
                Field("mcp-name", "名称"),
                Row(
                    Note("传输方式"),
                    SelectedBtn("标准输入输出", () => SetTransport("stdio"), "mcp-transport-stdio", !remote, Busy),
                    SelectedBtn("HTTP / SSE", () => SetTransport("sse"), "mcp-transport-sse", remote, Busy)),
                Field("mcp-target", remote ? "服务地址" : "启动命令"),
                Row(IconBtn(DesktopIcons.CirclePlus, "添加连接器", AddServer, "mcp-add", primary: true, disabled: Busy))
            ]));

        var enabledCount = mcp.Servers.Count(x => x.Enabled);
        content.Add(PluginSectionHeader(
            DesktopIcons.Layers,
            "已配置的 MCP 连接器",
            mcp.Servers.Count > 0 ? $"共 {mcp.Servers.Count} 个，已启用 {enabledCount} 个" : "接入外部工具、文件系统或企业 API 服务",
            BadgePill($"{mcp.Servers.Count} 个")));

        if (mcp.Servers.Count == 0)
        {
            content.Add(new EmptyState
            {
                Icon = DesktopIcons.Layers,
                Title = "暂无已配置的 MCP 连接器",
                Description = "在上方填写名称与命令或 SSE 地址以新增外部工具连接器。"
            });
            return;
        }

        foreach (var server in mcp.Servers)
        {
            var isSse = string.Equals(server.Transport, "sse", StringComparison.OrdinalIgnoreCase);
            var body = new List<Node>
            {
                Row(
                    MonoNote(server.CommandOrUrl),
                    CopyIconBtn(server.CommandOrUrl, $"复制 {server.Name} 连接地址或命令"))
            };
            if (server.Args is { Count: > 0 } args)
                body.Add(FactLine("参数", string.Join(" ", args), mono: true));
            body.Add(Row(
                Btn(server.Enabled ? "停用" : "启用", () => Send(new SaveMcpServerCommand
                    { RequestId = Id(), Server = server with { Enabled = !server.Enabled } }), "mcp-toggle", disabled: Busy),
                Confirm(server.Id, "删除", () => Send(new DeleteMcpServerCommand { RequestId = Id(), Id = server.Id }), danger: true, subject: $"{server.Name} · {server.Id}")));

            var card = PluginCard(
                server.Name,
                isSse ? DesktopIcons.ExternalLink : DesktopIcons.Terminal,
                badges:
                [
                    BadgePill(server.Transport.ToUpperInvariant()),
                    BadgePill(server.Enabled ? "已启用" : "已停用",
                        server.Enabled ? BadgeVariant.Success : BadgeVariant.Secondary, showDot: server.Enabled)
                ],
                accentIcon: server.Enabled,
                body: [.. body]);
            card.Key = server.Id;
            content.Add(card);
        }
    }

    private void SetTransport(string transport)
    {
        var previous = Optional("transport") ?? "stdio";
        if (previous == transport) return;
        _fields["mcp-draft-" + previous] = _fields.GetValueOrDefault("mcp-target", "");
        _fields["transport"] = transport;
        _fields["mcp-target"] = _fields.GetValueOrDefault("mcp-draft-" + transport, "");
        RefreshContent();
    }

    private void AddServer()
    {
        var transport = Optional("transport") ?? "stdio";
        var target = Get("mcp-target");
        if (Get("mcp-name") == "" || target == "" || (transport == "sse" &&
            (!Uri.TryCreate(target, UriKind.Absolute, out var url) || url.Scheme is not ("https" or "http"))))
        { Status("请填写名称和有效的命令或服务地址"); return; }
        Send(new SaveMcpServerCommand { RequestId = Id(), Server = new("", Get("mcp-name"), transport, target) },
            DraftKind.Mcp, transport);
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
        var currentRegistry = Get("bundle-registry");
        content.Add(PluginCard(
            "通过包名安装",
            DesktopIcons.CirclePlus,
            "支持 npm 包名、指定版本（name@1.2.0）或 Git 地址，安装前会校验插件结构与兼容性。",
            body:
            [
                Field("bundle-spec", "包名、版本或地址"),
                Row(
                    Note("快捷安装源"),
                    SelectedBtn("默认安装源", () => Registry(""), "registry-default", currentRegistry == "", Busy),
                    SelectedBtn("npm 官方源", () => Registry("https://registry.npmjs.org/"), "registry-npm", currentRegistry == "https://registry.npmjs.org/", Busy),
                    SelectedBtn("中国大陆镜像源", () => Registry("https://registry.npmmirror.com/"), "registry-mirror", currentRegistry == "https://registry.npmmirror.com/", Busy)),
                Field("bundle-registry", "本次安装的 npm 源（可自定义，留空使用默认源）"),
                Row(IconBtn(DesktopIcons.Search, "检查插件", () => Inspect(Get("bundle-spec"), Optional("bundle-registry")), "inspect-bundle", primary: true, disabled: Busy))
            ]));

        if (_inspection is { } check)
        {
            var valid = check is { IsBundle: true, Compatible: true, Problem: null, Name.Length: > 0, Version.Length: > 0 };
            var checkBadges = new List<Node>();
            if (check.Version is { Length: > 0 } ver) checkBadges.Add(BadgePill($"v{ver}"));
            if (check.SpecKind is { Length: > 0 } kind) checkBadges.Add(BadgePill(kind));
            checkBadges.Add(BadgePill(valid ? "校验通过" : "无法安装",
                valid ? BadgeVariant.Success : BadgeVariant.Danger, showDot: true));

            var checkBody = new List<Node>
            {
                FactLine("安装来源", check.Registry is { Length: > 0 } source ? $"实际安装源 · {source}" : check.Spec, mono: true)
            };
            if (!string.IsNullOrWhiteSpace(check.EnginesDsh))
                checkBody.Add(FactLine("宿主版本要求", check.EnginesDsh, mono: true));
            if (!string.IsNullOrWhiteSpace(check.Description))
                checkBody.Add(BodyText(check.Description));
            if (!valid)
            {
                checkBody.Add(new Alert
                {
                    Tone = AlertTone.Danger,
                    Title = "安装前检查未通过",
                    Description = check.Problem ?? check.Diagnostic ?? "插件不兼容"
                });
            }
            else
            {
                checkBody.Add(new Alert
                {
                    Tone = AlertTone.Warning,
                    Description = check.Diagnostic ?? "请确认来源可信，DSH 插件将在独立 Node Sidecar 中加载，安装后会启用插件。"
                });
            }
            checkBody.Add(Row(
                IconBtn(DesktopIcons.CirclePlus, "确认安装", () => Send(new InstallDshBundleCommand
                {
                    RequestId = Id(),
                    Spec = check.Spec,
                    Registry = check.Registry,
                    ExpectedName = check.Name,
                    ExpectedVersion = check.Version
                }), "install-bundle", primary: true, disabled: !valid || Busy),
                Btn("取消预览", () => { _inspection = null; RefreshContent(); }, disabled: Busy)));

            content.Add(PluginCard(
                check.Name ?? check.Spec,
                DesktopIcons.Package,
                badges: checkBadges,
                accentIcon: valid,
                body: [.. checkBody]));
        }

        var urls = indexes.Select(x => x.Url).ToArray();
        void SetIndexes(IEnumerable<string> values, bool clearDraft = false)
        {
            _results = null;
            Send(new SetDshMarketIndexesCommand { RequestId = Id(), Urls = values.Distinct().ToArray() },
                clearDraft ? DraftKind.MarketIndex : null);
        }
        void Search(string url, int offset = 0, bool refresh = false) => Send(new SearchDshMarketCommand
        {
            RequestId = Id(),
            IndexUrl = url,
            Text = Get("market-query"),
            Offset = offset,
            Refresh = refresh
        });

        var marketBody = new List<Node>
        {
            Field("index-url", "索引地址"),
            Row(IconBtn(DesktopIcons.CirclePlus, "添加索引", () =>
            {
                if (Get("index-url") == "") { Status("请填写索引地址"); return; }
                SetIndexes(urls.Append(Get("index-url")), clearDraft: true);
            }, "add-index", disabled: Busy)),
            Field("market-query", "关键词")
        };

        if (indexes.Count == 0)
        {
            marketBody.Add(new EmptyState
            {
                Icon = DesktopIcons.Search,
                Title = "暂无插件市场索引",
                Description = "可在上方添加自定义索引地址以浏览和搜索 DSH 插件。"
            });
        }
        else
        {
            marketBody.Add(SubGroupLabel("已添加索引", indexes.Count));
            foreach (var index in indexes)
            {
                var idxLines = new List<Node>
                {
                    Row(
                        TitleText(index.Title ?? index.Url),
                        BadgePill($"{index.PluginCount} 个插件"),
                        index.Error is not null
                            ? BadgePill("索引异常", BadgeVariant.Danger, showDot: true)
                            : index.FetchedAt is { } fetchedAt
                                ? Note($"更新于 {fetchedAt.LocalDateTime:g}")
                                : Note("就绪")),
                    Row(
                        MonoNote(index.Url),
                        CopyIconBtn(index.Url, $"复制索引地址 {index.Url}"))
                };
                if (!string.IsNullOrWhiteSpace(index.Description))
                    idxLines.Add(Note(index.Description));
                if (!string.IsNullOrWhiteSpace(index.Error))
                    idxLines.Add(new Alert { Key = $"idx-err:{index.Url}", Tone = AlertTone.Danger, Description = index.Error });
                idxLines.Add(Row(
                    IconBtn(DesktopIcons.Search, "搜索", () => Search(index.Url), "search-index", primary: indexes.Count == 1, disabled: Busy),
                    IconBtn(DesktopIcons.RefreshCw, "刷新索引", () => Search(index.Url, 0, refresh: true), disabled: Busy),
                    Confirm(index.Url, "移除索引", () => SetIndexes(urls.Where(url => url != index.Url)), danger: true, subject: index.Url)));
                var idxItem = Box("dg-admin-item", [.. idxLines]);
                idxItem.Key = index.Url;
                marketBody.Add(idxItem);
            }
        }

        content.Add(PluginCard(
            "DSH 插件市场",
            DesktopIcons.Search,
            "添加 format: 1 插件市场索引，按关键词检索兼容插件并查看说明文档。",
            badges: [BadgePill($"{indexes.Count} 个索引")],
            body: [.. marketBody]));

        if (_results is not { } result) return;

        var heading = PluginSectionHeader(
            DesktopIcons.Package,
            "搜索结果",
            result.IndexTitle ?? result.IndexUrl,
            BadgePill($"找到 {result.Total} 个插件"));
        heading.Ref = _marketResults;
        content.Add(heading);

        if (result.Plugins.Count == 0)
        {
            content.Add(new EmptyState
            {
                Icon = DesktopIcons.Search,
                Title = "没有匹配的 DSH 插件",
                Description = "可调整搜索关键词或刷新索引后重试。",
                ActionLabel = "清空关键词重试",
                OnAction = () =>
                {
                    _fields["market-query"] = "";
                    Search(result.IndexUrl, 0, refresh: true);
                }
            });
            return;
        }

        foreach (var plugin in result.Plugins)
        {
            var version = plugin.Versions.FirstOrDefault(x => x.Compatible && x.Version == plugin.DefaultVersion)
                ?? plugin.Versions.FirstOrDefault(x => x.Compatible);
            var info = plugin.Versions.FirstOrDefault(x => x.Version == plugin.DefaultVersion) ?? version ?? plugin.Versions.FirstOrDefault();

            var (statusLabel, statusVariant) = plugin.InstallationStatus switch
            {
                "installed" => ("已安装", BadgeVariant.Success),
                "update-available" => ("有新版本", BadgeVariant.Warning),
                "provided" => ("随附提供", BadgeVariant.Secondary),
                _ => version is not null ? ("可安装", BadgeVariant.Secondary) : ("不兼容", BadgeVariant.Warning)
            };

            var badges = new List<Node> { BadgePill(statusLabel, statusVariant, showDot: plugin.InstallationStatus == "installed") };
            if (info is not null) badges.Add(BadgePill($"v{info.Version}"));
            if (!string.IsNullOrWhiteSpace(plugin.Category)) badges.Add(BadgePill(plugin.Category));

            var metaParts = new List<string> { plugin.Name };
            if (!string.IsNullOrWhiteSpace(plugin.Author)) metaParts.Add($"作者：{plugin.Author}");
            if (info is not null) metaParts.Add($"来源：{info.Source.Type}");
            if (!string.IsNullOrWhiteSpace(plugin.InstalledVersion)) metaParts.Add($"已装 v{plugin.InstalledVersion}");

            var body = new List<Node>
            {
                Note(string.Join(" · ", metaParts))
            };
            if (!string.IsNullOrWhiteSpace(plugin.Description))
                body.Add(BodyText(plugin.Description));
            if (plugin.Labels.Count > 0)
                body.Add(Row([.. plugin.Labels.Take(4).Select(l => (Node)BadgePill(l))]));

            var actions = Row(
                IconBtn(DesktopIcons.FileText, "详情", () =>
                {
                    if (info != null) ReadDetail(new(result.IndexUrl, plugin, info));
                }, "market-detail", disabled: info == null || Busy),
                IconBtn(DesktopIcons.CirclePlus, version is null ? "暂无兼容版本" : $"检查 {version.Version}", () =>
                {
                    if (version != null) Inspect(version.Install.Spec, version.Install.Registry);
                }, primary: version is not null && plugin.InstallationStatus != "installed", disabled: version is null || Busy));
            if (plugin.Name == _returnPlugin) actions.Ref = _marketActions;
            body.Add(actions);

            var card = PluginCard(
                plugin.Title,
                DesktopIcons.Package,
                badges: badges,
                accentIcon: plugin.InstallationStatus == "installed",
                body: [.. body]);
            card.Key = plugin.Name;
            content.Add(card);
        }

        if (result.NextOffset is int next)
            content.Add(Row(Btn("下一页", () => Search(result.IndexUrl, next), disabled: Busy)));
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
        Node Choices(string key, params (string Value, string Label)[] options) =>
            Row([.. options.Select(option => SelectedBtn(option.Label, () =>
            {
                _fields[key] = option.Value;
                _formDirty = true;
                Refresh();
            }, $"{key}-{option.Value}", Get(key) == option.Value, Busy))]);

        Node[] saveBarBadges = _formDirty ? [BadgePill("有未保存修改", BadgeVariant.Warning)] : [];
        content.Add(Box("dg-admin-item",
            Row(
                [
                    IconBtn(DesktopIcons.Save, "保存内置插件设置", () => SaveBuiltIns(config), "builtin-save", primary: true, disabled: Busy),
                    .. saveBarBadges,
                    Note("密钥留空时保留原值。实验性插件开关单独即时生效。")
                ])));

        content.Add(PluginSectionHeader(
            DesktopIcons.Settings,
            "内置插件配置",
            "调整四大官方核心内置插件的运行参数与提供方",
            BadgePill("4 项")));

        SubagentFields(content, config.Subagent,
            Row(IconBtn(DesktopIcons.Cpu, "选择模型与恢复默认值",
                () => GuardUnsaved("切换页面将放弃当前未保存的修改。", () => Open(Section.Subagent)),
                "subagent-settings", disabled: Busy)));

        content.Add(PluginCard(
            "网页搜索",
            DesktopIcons.Search,
            "选择网页搜索提供方、结果条数与可选自定义端点。",
            badges: config.WebSearch.HasSearchApiKey ? [BadgePill("已配置密钥", BadgeVariant.Success)] : null,
            body:
            [
                Choices("search",
                    ("auto", "自动选择"),
                    ("duckduckgo", "DuckDuckGo"),
                    ("tavily", "Tavily"),
                    ("brave", "Brave"),
                    ("custom", "自定义"),
                    ("disabled", "禁用")),
                Field("count", $"结果数量（1–50，默认 {config.WebSearch.DefaultSearchCount}）"),
                Field("search-url", "搜索地址（可选）"),
                Field("search-key", config.WebSearch.HasSearchApiKey ? "搜索 API Key（已保存，留空保留）" : "搜索 API Key", true)
            ]));

        content.Add(PluginCard(
            "网页获取",
            DesktopIcons.ExternalLink,
            "选择网页正文抓取提供方与可选自定义端点。",
            badges: config.WebSearch.HasFetchApiKey ? [BadgePill("已配置密钥", BadgeVariant.Success)] : null,
            body:
            [
                Choices("fetch",
                    ("http", "本机直接获取"),
                    ("jina", "Jina Reader"),
                    ("custom", "自定义"),
                    ("disabled", "禁用")),
                Field("fetch-url", "获取地址（可选）"),
                Field("fetch-key", config.WebSearch.HasFetchApiKey ? "获取 API Key（已保存，留空保留）" : "获取 API Key", true)
            ]));

        content.Add(PluginCard(
            "智能体循环",
            DesktopIcons.RefreshCw,
            $"控制单轮工具调用并发上限（默认 {config.AgentLoop.DefaultMaxParallelToolCalls}）。",
            body: [Field("parallel", "并行工具调用上限")]));

        content.Add(PluginCard(
            "终端执行器",
            DesktopIcons.Terminal,
            $"限制每条命令的最长运行时间与输出字节上限（默认 {config.Shell.DefaultTimeoutMs} ms / {config.Shell.DefaultMaxOutputBytes} B）。",
            body:
            [
                Field("timeout", "超时（毫秒）"),
                Field("bytes", "输出上限（字节）")
            ]));

        var enabledExpCount = Experiments.Count(x => config.ExperimentalFlags?.GetValueOrDefault(x.Id) == true);
        content.Add(PluginSectionHeader(
            DesktopIcons.Sparkles,
            "实验性插件",
            "以下开关切换后立即生效，无需点击上方保存按钮",
            BadgePill($"已开启 {enabledExpCount} / {Experiments.Length}")));

        var primaryExperiments = Experiments.Where(x => !x.InMoreOnly).ToArray();
        var moreExperiments = Experiments.Where(x => x.InMoreOnly).ToArray();

        content.Add(BuildExperimentGroupCard(
            "常用实验性插件",
            "核心交互扩展，涵盖语音、插件索引、自动审查、工作树与连接器。",
            primaryExperiments,
            config));

        content.Add(BuildExperimentGroupCard(
            "更多实验性功能",
            "进阶与按需启用的官方扩展能力，含自动电脑操作、诊断与第三方子智能体。",
            moreExperiments,
            config));
    }

    private Card BuildExperimentGroupCard(
        string title,
        string description,
        ExperimentDescriptor[] items,
        BuiltInPluginsConfigSnapshot config)
    {
        var enabledInGroup = items.Count(x => config.ExperimentalFlags?.GetValueOrDefault(x.Id) == true);
        var rows = new List<Node>();
        foreach (var item in items)
        {
            var enabled = config.ExperimentalFlags?.GetValueOrDefault(item.Id) == true;
            var quickAction = ExperimentQuickAction(item.Id);

            var badges = new List<Node>();
            if (item.ShowExperimentalBadge) badges.Add(BadgePill("实验性"));
            if (enabled) badges.Add(BadgePill("已开启", BadgeVariant.Success, showDot: true));

            var switchNode = new Switch
            {
                Key = item.Id,
                Id = "exp-" + item.Id,
                Label = item.Title,
                Checked = enabled,
                Disabled = Busy,
                CheckedChanged = value => Send(new UpdateBuiltInPluginsConfigCommand
                {
                    RequestId = Id(),
                    ExperimentalFlags = new Dictionary<string, bool> { [item.Id] = value }
                })
            };

            var topLeft = new Div
            {
                Class = "dg-plugin-row",
                Children = [PluginIconBadge(item.Icon, accent: enabled), switchNode, .. badges]
            };

            var topRow = new Div
            {
                Class = "dg-plugin-split",
                Children = quickAction is not null ? [topLeft, quickAction] : [topLeft]
            };

            var entry = Box("dg-admin-item", topRow, Note(item.Description));
            entry.Key = "exp-row:" + item.Id;
            rows.Add(entry);
        }

        return PluginCard(
            title,
            DesktopIcons.Sparkles,
            description,
            badges: [BadgePill($"{enabledInGroup} / {items.Length} 已开启")],
            body: [.. rows]);
    }

    private Node? ExperimentQuickAction(string id) => id switch
    {
        "voice-input" => IconBtn(DesktopIcons.Settings, "配置语音输入",
            () => GuardUnsaved("切换页面将放弃当前未保存的修改。", () => Open(Section.Voice)),
            "voice-settings", disabled: Busy),
        "cua-bundle" => IconBtn(DesktopIcons.ShieldCheck, "管理电脑操作权限",
            () => GuardUnsaved("切换页面将放弃当前未保存的修改。", () => Open(Section.ComputerUse)),
            "cua-settings", disabled: Busy),
        "custom-plugin-market" => IconBtn(DesktopIcons.Search, "打开插件市场",
            () => GuardUnsaved("切换页面将放弃当前未保存的修改。", () => Open(Section.Market)),
            disabled: Busy, ghost: true),
        "connectors" => IconBtn(DesktopIcons.Layers, "管理连接器",
            () => GuardUnsaved("切换页面将放弃当前未保存的修改。", () => Open(Section.Mcp)),
            disabled: Busy, ghost: true),
        _ => null
    };

    private void SubagentFields(List<Node> content, SubagentPluginConfig? config = null, Node? footer = null)
    {
        var depthValue = Get("depth");
        var activeValue = Get("active");
        var summaryBadge = depthValue == "0"
            ? BadgePill("禁止嵌套")
            : BadgePill($"深度 {(depthValue.Length > 0 ? depthValue : config?.DefaultMaxDepth.ToString() ?? "1")} · 并发 {(activeValue.Length > 0 ? activeValue : config?.DefaultMaxActive.ToString() ?? "8")}");

        var body = new List<Node>
        {
            Field("depth", "最大深度（0 表示禁止嵌套）"),
            Field("active", "最大并发数"),
            Field("sub-model", "默认模型（可选）"),
            Field("allowed", "可选模型（用英文逗号分隔）"),
            new Switch
            {
                Id = "choose-model",
                Label = "允许智能体选择模型",
                Checked = Get("choose-model") == "on",
                Disabled = Busy,
                CheckedChanged = value => { _fields["choose-model"] = value ? "on" : ""; _formDirty = true; Refresh(); }
            }
        };
        if (footer is not null) body.Add(footer);

        content.Add(PluginCard(
            "子智能体",
            DesktopIcons.Users,
            "设置子智能体的递归层级、并发数量和默认模型路由。",
            badges: [summaryBadge],
            body: [.. body]));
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

        var actionBody = new List<Node>
        {
            Row(
                IconBtn(DesktopIcons.Save, "保存子智能体参数", Save, "subagent-save", primary: true, disabled: Busy),
                Btn($"恢复深度（{config.DefaultMaxDepth}）", () => Set("depth", ""), "reset-depth", disabled: Busy),
                Btn($"恢复并发（{config.DefaultMaxActive}）", () => Set("active", ""), "reset-active", disabled: Busy),
                Btn("继承主模型", () => Set("sub-model", ""), "inherit-model", disabled: Busy)),
            Note("深度和并发留空时恢复默认值。模型使用 提供商/模型 ID，留空时继承主模型。")
        };
        if (Model.TeamEnabled)
            actionBody.Add(new Alert { Tone = AlertTone.Warning, Description = "团队模式下实际并发上限至少为 4。" });

        content.Add(PluginCard(
            "参数操作与默认值",
            DesktopIcons.Settings,
            badges: _formDirty ? [BadgePill("有未保存修改", BadgeVariant.Warning)] : null,
            body: [.. actionBody]));

        SubagentFields(content, config);

        var allowed = AllowedModels();
        var comparer = StringComparer.OrdinalIgnoreCase;
        var routes = Model.Models.Select(m => $"{m.ProviderId}/{m.Id}").Distinct(comparer).ToArray();
        if (routes.Length == 0)
        {
            content.Add(new EmptyState
            {
                Icon = DesktopIcons.Cpu,
                Title = "暂无已发现的模型路由",
                Description = "请先在「模型提供商」配置服务，或在上方直接输入 提供商/模型 ID。",
                ActionLabel = "前往模型提供商",
                OnAction = () => GuardUnsaved("切换页面将放弃当前未保存的修改。", () => Open(Section.Providers))
            });
            return;
        }

        var rows = new List<Node>();
        foreach (var route in routes)
        {
            bool isDefault = comparer.Equals(Get("sub-model"), route);
            bool selected = allowed.Contains(route, comparer);
            var row = new Div
            {
                Key = route,
                Class = "dg-admin-item dg-plugin-split",
                Children =
                [
                    SelectedBtn(route, () => Set("sub-model", route), "subagent-model", isDefault, Busy),
                    SelectedBtn(selected ? "移出可选模型" : "加入可选模型", () =>
                        Set("allowed", string.Join(", ", selected ? allowed.Except([route], comparer) : allowed.Append(route))),
                        "subagent-allow", selected, Busy)
                ]
            };
            rows.Add(row);
        }
        content.Add(PluginCard(
            "点击模型设为默认",
            DesktopIcons.Cpu,
            "左侧按钮将模型设为子智能体默认模型，右侧按钮控制是否加入可选白名单。",
            badges: [BadgePill($"{routes.Length} 个路由")],
            body: [.. rows]));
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

    // ── 插件页本地排版辅助（复用 --dg-* / --arc-* 令牌与 DesktopIcons，窄屏自动换行）──

    private static Badge BadgePill(string text, BadgeVariant variant = BadgeVariant.Secondary, bool showDot = false) =>
        new() { Variant = variant, ShowDot = showDot, Children = [new Text(text)] };

    private static Button IconBtn(
        SvgDocument icon,
        string text,
        Action action,
        string css = "",
        bool primary = false,
        bool disabled = false,
        bool danger = false,
        bool ghost = false,
        string? ariaLabel = null) =>
        new()
        {
            Class = css,
            Variant = danger ? ButtonVariant.Danger : primary ? ButtonVariant.Primary : ghost ? ButtonVariant.Ghost : ButtonVariant.Secondary,
            Disabled = disabled,
            Rest = ariaLabel is null ? null : new AttributeDictionary { ["aria-label"] = ariaLabel },
            Children = [new Icon { Document = icon, Size = DesktopIcons.HintSize }, new Text(text)],
            OnClick = _ => action()
        };

    private static Div PluginIconBadge(SvgDocument icon, bool accent = false) =>
        new()
        {
            Class = accent ? "dg-plugin-icon dg-plugin-accent" : "dg-plugin-icon",
            Children = [new Icon { Document = icon, Size = DesktopIcons.ActionSize }]
        };

    private static Div PluginSectionHeader(
        SvgDocument icon,
        string title,
        string? subtitle = null,
        Node? badge = null)
    {
        var titleRow = new List<Node>
        {
            new Icon { Document = icon, Size = DesktopIcons.ActionSize },
            Heading(title)
        };
        if (badge is not null) titleRow.Add(badge);

        var children = new List<Node>
        {
            new Div
            {
                Class = "dg-plugin-row",
                Children = [.. titleRow]
            }
        };
        if (!string.IsNullOrWhiteSpace(subtitle)) children.Add(Note(subtitle));
        return new Div
        {
            Class = "dg-plugin-heading",
            Children = [.. children]
        };
    }

    private static Div SubGroupLabel(string title, int count) =>
        new()
        {
            Class = "dg-plugin-row",
            Children = [Note(title), BadgePill(count.ToString())]
        };

    private static Card PluginCard(
        string title,
        SvgDocument? icon = null,
        string? description = null,
        IReadOnlyList<Node>? badges = null,
        bool accentIcon = false,
        params Node[] body)
    {
        var titleChildren = new List<Node>();
        if (icon is not null) titleChildren.Add(PluginIconBadge(icon, accent: accentIcon));
        titleChildren.Add(new CardTitle { Children = [new Text(title)] });
        if (badges is { Count: > 0 }) titleChildren.AddRange(badges);

        var headerChildren = new List<Node>
        {
            new Div
            {
                Class = "dg-plugin-row",
                Children = [.. titleChildren]
            }
        };
        if (!string.IsNullOrWhiteSpace(description))
            headerChildren.Add(new CardDescription { Children = [new Text(description)] });

        return new Card
        {
            Children =
            [
                new CardHeader { Children = [.. headerChildren] },
                new CardContent { Children = [Box("dg-admin-stack", body)] }
            ]
        };
    }

    private static Div TitleText(string text) =>
        new()
        {
            Style = "font-weight:600;color:var(--dg-foreground);overflow-wrap:anywhere;",
            Children = [new Text(text)]
        };

    private static Div BodyText(string text) =>
        new()
        {
            Style = "font-size:var(--dg-body-size);color:var(--dg-foreground);overflow-wrap:anywhere;",
            Children = [new Text(text)]
        };

    private static Div MonoNote(string text) =>
        new()
        {
            Style = "font-family:var(--dg-font-mono);font-size:var(--arc-type-xs);color:var(--dg-muted);overflow-wrap:anywhere;",
            Children = [new Text(text)]
        };

    private static Div FactLine(string label, string value, bool mono = false, Node? trailing = null)
    {
        var items = new List<Node>
        {
            Note(label + " ·"),
            new Div
            {
                Style = mono
                    ? "font-family:var(--dg-font-mono);font-size:var(--arc-type-xs);color:var(--dg-foreground);overflow-wrap:anywhere;min-width:0;"
                    : "font-size:var(--arc-type-sm);color:var(--dg-foreground);overflow-wrap:anywhere;min-width:0;",
                Children = [new Text(value)]
            }
        };
        if (trailing is not null) items.Add(trailing);
        return new Div
        {
            Class = "dg-plugin-row",
            Children = [.. items]
        };
    }

    private static readonly ExperimentDescriptor[] Experiments =
    [
        // 主列表 6 项（与 Avalonia 旧版 / DSH 主列表顺序对齐）
        new("voice-input", "语音输入",
            "配置语音识别服务或下载本地 SenseVoice 模型后，使用录音转写为文字输入。",
            DesktopIcons.Volume2),
        new("read-aloud", "语音朗读",
            "配置语音合成服务后，朗读助手回复内容。",
            DesktopIcons.Volume2),
        new("custom-plugin-market", "自定义插件索引",
            "在插件页添加“发现”入口，从你添加的插件索引中浏览和安装插件。",
            DesktopIcons.Search),
        new("auto-review", "自动授权审查",
            "每次工具调用前由模型对照你的要求检查，获准的调用立即运行，被拒绝的调用等你审批。",
            DesktopIcons.ShieldCheck),
        new("forge-worktree", "变更请求与工作树",
            "在会话侧栏跟踪 GitHub PR / GitLab MR 的检查状态与差异，并用独立工作树隔离任务。",
            DesktopIcons.GitBranch),
        new("connectors", "连接器",
            "在插件管理中启用外部连接器（含 MCP 服务）的查看、接入与管理。",
            DesktopIcons.Package),

        // 更多 13 项（与 Avalonia 旧版 / DSH MORE_BUNDLES 顺序对齐）
        new("inspector-profile", "开发者工具",
            "用于排查问题：查看会话诊断记录与每轮/每步的上下文、耗时、缓存和工具成本。",
            DesktopIcons.Code, InMoreOnly: true),
        new("cua-bundle", "自动电脑操作",
            "允许智能体在系统授权范围内直接操作电脑上的应用程序。",
            DesktopIcons.Layers, InMoreOnly: true),
        new("timeline", "时间线",
            "在长程任务中维护任务树，通过实时进度与阶段汇报跟踪进展。",
            DesktopIcons.List, InMoreOnly: true),
        new("persistent-terminal", "持久终端",
            "提供在多次工具调用间保持运行的侧栏终端，便于启动开发服务器或 REPL 并随时接管。",
            DesktopIcons.Terminal, InMoreOnly: true),
        new("cot-translation", "思考过程机器翻译",
            "展开思考过程时自动翻译为所选语言，并支持随时切换回原文。",
            DesktopIcons.Brain, InMoreOnly: true),
        new("session-search", "会话搜索",
            "检索同一工作区的历史会话内容，快速回顾过往问题与解决方案。",
            DesktopIcons.Search, InMoreOnly: true),
        new("session-titles", "随对话更新的标题",
            "根据全部对话内容动态更新会话标题，而非仅依据第一条消息。",
            DesktopIcons.Sparkles, InMoreOnly: true),
        new("badge-skill", "徽章技能",
            "让智能体为文档、PR 等产出自动生成项目状态徽章。",
            DesktopIcons.Flag, InMoreOnly: true),
        new("ralph-loop", "Ralph 循环",
            "按目标多轮自动委派并持续推进，直至达成目标、受阻或达到轮次上限。",
            DesktopIcons.RefreshCw, InMoreOnly: true),
        new("chat-import", "会话导入",
            "支持上传导出的会话 ZIP 压缩包，将历史对话导入所选工作区。",
            DesktopIcons.Archive, InMoreOnly: true),
        new("office-preview", "Office 只读预览",
            "实验性原生 Office 文档只读预览，仅在桌面端渲染。",
            DesktopIcons.FileText, InMoreOnly: true),
        new("subagent-codex", "Codex 子智能体",
            "使用 Codex 原生认证和设置委派单个任务。",
            DesktopIcons.Cpu, InMoreOnly: true, ShowExperimentalBadge: false),
        new("subagent-claude-code", "Claude Code 子智能体",
            "使用 Claude Code 原生认证和设置委派单个任务。",
            DesktopIcons.Cpu, InMoreOnly: true, ShowExperimentalBadge: false),
    ];
}
