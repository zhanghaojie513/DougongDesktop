using AwAUI.UI;
using DougongDesktop.Ui.Core;

namespace DougongDesktop.AwAFrontend;

public sealed partial class ManagementPage
{
    private bool _editDirectory;

    private void PackageSources(List<Node> content)
    {
        var origin = Preferences.DirectoryOverridden ? "DOUGONG_UI_PLUGINS"
            : Preferences.CustomPluginDirectory == null ? "默认目录" : "自定义目录";
        content.Add(Note($"{origin} · {Preferences.PluginDirectory}"));
        if (!Preferences.DirectoryOverridden)
        {
            if (_editDirectory)
                content.Add(Block("更改原生插件目录",
                    Note("切换会卸载当前扩展，立即加载新目录中的代码。仅选择可信目录。原目录的文件会保留。"),
                    Field("native-directory", "插件目录绝对路径"),
                    Row(Btn("选择目录", () => PickPath("native-directory"), "directory-pick", disabled: Busy),
                        Confirm("directory", "切换目录", () => ChangeDirectory(false), css: "directory-save"),
                        Btn("取消更改", () => ToggleDirectory(false), "directory-cancel", disabled: Busy))));
            else
                content.Add(Row(Btn("更改插件目录", () => ToggleDirectory(true), "directory-edit", disabled: Busy),
                    Confirm("default-directory", "恢复默认目录", () => ChangeDirectory(true),
                        Preferences.CustomPluginDirectory == null, "directory-reset")));
        }
        var source = Preferences.PluginFeed ?? NuGetPluginInstaller.DefaultServiceIndexUrl;
        if (Preferences.FeedOverridden)
            content.Add(Note("DOUGONG_PLUGIN_FEED · " + source));
        else
            content.Add(Block("NuGet 安装源", Note($"已配置 · {source}。搜索使用下方输入的源，保存后下次仍可使用。"),
                Field("native-feed", "服务地址、本地目录或 JSON 索引（留空使用 nuget.org）"),
                Row(Btn("保存安装源", () => SaveFeed(false), "feed-save", disabled: Busy),
                    Btn("选择本地源", () => PickPath("native-feed"), "feed-pick", disabled: Busy),
                    Btn("恢复 nuget.org", () => SaveFeed(true), "feed-reset", disabled: Busy))));
    }

    private void ToggleDirectory(bool edit)
    {
        _editDirectory = edit;
        _confirmDialog = null;
        _fields["native-directory"] = Preferences.PluginDirectory ?? "";
        Status("");
    }

    private void ChangeDirectory(bool reset)
    {
        if (!reset && Optional("native-directory") == null) { Status("请填写插件目录。"); return; }
        try
        {
            Preferences.SavePluginDirectory(reset ? null : Get("native-directory"));
        }
        catch (Exception ex) { Status("无法更改插件目录：" + ex.Message); return; }
        _editDirectory = false;
        _packages = [];
        _entries = [];
        Extensions.Reload(Preferences.PluginDirectory);
        ReadPackages(reset ? "已恢复默认目录" : "已切换插件目录");
    }

    private static bool WebSource(string value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https"
        && uri.Host.Length > 0 && uri.UserInfo.Length == 0;

    private bool TryPackageFeed(out string? feed)
    {
        feed = Preferences.FeedOverridden ? Preferences.PluginFeed : Optional("native-feed");
        if (feed == null || WebSource(feed)) return true;
        var path = Uri.TryCreate(feed, UriKind.Absolute, out var uri) && uri.IsFile ? uri.LocalPath : feed;
        if (Path.IsPathFullyQualified(path) && (Directory.Exists(path) || File.Exists(path))) return true;
        Status("请输入 HTTP(S) 安装源地址或已有的本地目录、索引文件绝对路径。");
        return false;
    }

    private void SaveFeed(bool reset)
    {
        string? feed = null;
        if (!reset && !TryPackageFeed(out feed)) return;
        try { Preferences.SavePluginFeed(feed); }
        catch (Exception ex) { Status("无法保存安装源：" + ex.Message); return; }
        _fields["native-feed"] = feed ?? "";
        _entries = [];
        _confirmDialog = null;
        Status(feed == null ? "已恢复 nuget.org" : "已保存安装源");
    }
}
