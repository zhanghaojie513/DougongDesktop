using AwA.Arc;
using AwAUI.UI;

namespace DougongDesktop.AwAFrontend;

public sealed partial class ManagementPage
{
    private sealed record MarketSelection(string Index, DshMarketPluginInfo Plugin, DshMarketVersionInfo Version);
    private readonly Ref<Element> _marketResults = new();
    private readonly Ref<Element> _marketActions = new();
    private string? _returnPlugin;
    private MarketSelection? _selection;
    private DshMarketDetailEvent? _detail;

    private void ReadDetail(MarketSelection selection, bool refresh = false)
    {
        if (Busy) return;
        _selection = selection;
        _detail = null;
        _inspection = null;
        Send(new ReadDshMarketDetailCommand
        {
            RequestId = Id(), IndexUrl = selection.Index, Name = selection.Plugin.Name,
            Version = selection.Version.Version, Language = "zh", Refresh = refresh
        });
    }

    private void BackToMarket(bool reveal = true)
    {
        _pending = null;
        _returnPlugin = reveal ? _selection?.Plugin.Name : null;
        _selection = null;
        _detail = null;
        Status("");
        if (reveal) RevealResult(_marketActions, 140);
    }

    private void MarketDetail(List<Node> content, MarketSelection selection)
    {
        var plugin = selection.Plugin;
        var version = selection.Version;

        content.Add(Row(
            IconBtn(DesktopIcons.ArrowLeft, "返回搜索结果", () => BackToMarket(), "market-back", ghost: true),
            IconBtn(DesktopIcons.RefreshCw, "重新加载详情", () => ReadDetail(selection, true), "market-reload", disabled: Busy || !Model.Connected),
            IconBtn(DesktopIcons.CirclePlus, "检查安装", () =>
            {
                BackToMarket(false);
                Inspect(version.Install.Spec, version.Install.Registry);
            }, "market-inspect", primary: true, disabled: !version.Compatible || Busy || !Model.Connected)));

        var badges = new List<Node>
        {
            BadgePill($"v{version.Version}"),
            BadgePill(version.Compatible ? "兼容当前环境" : "当前环境不兼容",
                version.Compatible ? BadgeVariant.Success : BadgeVariant.Warning, showDot: true),
            BadgePill(plugin.InstalledVersion is { Length: > 0 } installed ? $"已安装 v{installed}" : "未安装",
                plugin.InstalledVersion is { Length: > 0 } ? BadgeVariant.Success : BadgeVariant.Secondary)
        };
        if (!string.IsNullOrWhiteSpace(plugin.Category))
            badges.Add(BadgePill(plugin.Category));

        var sourceSummary = $"{version.Source.Type} · {version.Source.Url ?? version.Install.Registry ?? version.Source.Registry ?? version.Install.Spec}";
        var summaryBody = new List<Node>
        {
            Row(
                MonoNote($"{plugin.Name}@{version.Version}"),
                CopyIconBtn($"{plugin.Name}@{version.Version}", $"复制插件标识 {plugin.Name}@{version.Version}"),
                Note($"作者 · {plugin.Author ?? "作者未提供"}"))
        };
        if (plugin.Description is { Length: > 0 } description)
            summaryBody.Add(BodyText(description));
        if (!version.Compatible)
        {
            summaryBody.Add(new Alert
            {
                Tone = AlertTone.Warning,
                Title = "版本不兼容",
                Description = version.CompatibilityReason ?? "当前环境不兼容"
            });
        }

        var facts = new List<Node>
        {
            FactLine("索引", selection.Index, mono: true, trailing: CopyIconBtn(selection.Index, "复制索引地址")),
            FactLine("来源", sourceSummary, mono: true)
        };
        if (!string.IsNullOrWhiteSpace(version.EnginesDsh))
            facts.Add(FactLine("宿主版本要求", version.EnginesDsh, mono: true));
        if (plugin.Repository is { } repo)
            facts.Add(FactLine("仓库", repo.Url, mono: true, trailing: CopyIconBtn(repo.Url, "复制仓库地址")));
        if (!string.IsNullOrWhiteSpace(plugin.Homepage))
            facts.Add(FactLine("主页", plugin.Homepage, mono: true, trailing: CopyIconBtn(plugin.Homepage, "复制主页地址")));

        summaryBody.Add(Box("dg-admin-item", [.. facts]));

        content.Add(PluginCard(
            plugin.Title,
            DesktopIcons.Package,
            badges: badges,
            accentIcon: version.Compatible,
            body: [.. summaryBody]));

        if (plugin.Versions.Count > 1)
        {
            content.Add(PluginCard(
                "版本列表",
                DesktopIcons.Layers,
                "切换不同版本以核对兼容性与说明文档。",
                badges: [BadgePill($"{plugin.Versions.Count} 个版本")],
                body:
                [
                    Row([.. plugin.Versions.Select(v =>
                    {
                        var btn = SelectedBtn(v.Version, () => ReadDetail(selection with { Version = v }), "market-version", v == version, Busy || v == version);
                        btn.Key = v.Version;
                        return (Node)btn;
                    })])
                ]));
        }

        if (_detail is not { } detail)
        {
            if (Busy) content.Add(Note("正在加载插件说明文档…"));
            return;
        }
        if (detail.Status != "ok" || string.IsNullOrWhiteSpace(detail.Markdown))
        {
            content.Add(new EmptyState
            {
                Icon = DesktopIcons.FileText,
                Title = "此版本未提供说明文档。",
                Description = "可切换其他版本，或点击「重新加载详情」再次尝试获取 README。"
            });
            return;
        }

        content.Add(PluginCard(
            detail.Origin == "repository" ? "仓库 README" : "插件 README",
            DesktopIcons.FileText,
            body:
            [
                new Markdown { Text = detail.Markdown, Services = AwAApplication.MarkdownServices, IsPaced = false, OpensLinks = false }
            ]));
    }
}
