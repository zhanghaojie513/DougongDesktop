using AwA.Arc;
using AwAUI.UI;

namespace DougongDesktop.AwAFrontend;

public sealed partial class ManagementPage
{
    private sealed record MarketSelection(string Index, DshMarketPluginInfo Plugin, DshMarketVersionInfo Version);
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

    private void BackToMarket()
    {
        _pending = null;
        _selection = null;
        _detail = null;
        Status("");
    }

    private void MarketDetail(List<Node> content, MarketSelection selection)
    {
        var plugin = selection.Plugin;
        var version = selection.Version;
        content.Add(Row(Btn("返回搜索结果", BackToMarket, "market-back"),
            Btn("重新加载详情", () => ReadDetail(selection, true), "market-reload", disabled: Busy || !Model.Connected),
            Btn("检查安装", () =>
            {
                BackToMarket();
                Inspect(version.Install.Spec, version.Install.Registry);
            }, "market-inspect", true, !version.Compatible || Busy || !Model.Connected)));
        content.Add(Heading(plugin.Title));
        content.Add(Note($"{plugin.Name}@{version.Version} · {plugin.Author ?? "作者未提供"} · {plugin.InstalledVersion ?? "未安装"}"));
        if (plugin.Description is { Length: > 0 } description) content.Add(new Text(description));
        content.Add(Note("索引 · " + selection.Index));
        content.Add(Note($"来源 · {version.Source.Type} · {version.Source.Url ?? version.Install.Registry ?? version.Source.Registry ?? version.Install.Spec}"));
        if (plugin.Repository is { } repo) content.Add(Note("仓库 · " + repo.Url));
        if (plugin.Homepage != null) content.Add(Note("主页 · " + plugin.Homepage));
        content.Add(Note(version.Compatible ? "兼容当前环境" : version.CompatibilityReason ?? "当前环境不兼容"));
        if (plugin.Versions.Count > 1)
            content.Add(Row([..plugin.Versions.Select(v =>
            {
                var btn = SelectedBtn(v.Version, () => ReadDetail(selection with { Version = v }), "market-version", v == version, Busy || v == version);
                btn.Key = v.Version;
                return (Node)btn;
            })]));
        if (_detail is not { } detail) return;
        if (detail.Status != "ok" || string.IsNullOrWhiteSpace(detail.Markdown))
        {
            content.Add(Note("此版本未提供说明文档。"));
            return;
        }
        content.Add(Note(detail.Origin == "repository" ? "仓库 README" : "插件 README"));
        content.Add(new Markdown { Text = detail.Markdown, Services = AwAApplication.MarkdownServices, IsPaced = false, OpensLinks = false });
    }
}
