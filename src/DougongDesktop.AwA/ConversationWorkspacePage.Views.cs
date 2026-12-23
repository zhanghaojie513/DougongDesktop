using AwA.Arc;
using AwAUI.UI;
using DougongDesktop.Presentation;

namespace DougongDesktop.AwAFrontend;

public partial class ConversationWorkspacePage
{
    private sealed record SessionView(string Id, string Title, Action Open);
    private sealed record PluginGuide(ConversationSession? Origin, string Workspace, string Slot, string Title, string Prompt);
    private PluginGuide? _guide;

    private IEnumerable<SessionView> OptionalViews()
    {
        if (Model.Current != null) yield return new("trajectory", "轨迹", OpenTrajectory);
        foreach (var panel in ConversationTabs)
            yield return new(panel.Id, panel.Title, () => Show(panel.Id));
        if (Model.Current != null) yield return new("fleet", "编队", OpenFleet);
    }

    private bool ViewPinned(string id) => !Preferences.FoldedViews.Contains(id);

    private static Node ViewTrigger(bool dock) => new AwA.Arc.Button
    {
        Class = dock ? "dock-more" : "views-more", Variant = ButtonVariant.Ghost,
        Children = [new Text(dock ? "更多工具" : "更多视图")]
    };

    private IReadOnlyList<ArcMenuItem> ViewMenu(bool dock)
    {
        var items = new List<ArcMenuItem>();
        var session = Model.Current;
        var workspace = Model.Workspace;
        bool Available() => IsMounted && Panel == 0 && !Model.Opening && Model.Current == session && Model.Workspace == workspace;
        if (!dock)
        {
            var views = OptionalViews().ToArray();
            foreach (var view in views.Where(v => !ViewPinned(v.Id)))
                items.Add(new("open/" + view.Id, view.Title, Active?.Id == view.Id ? "当前" : null, OnClick: () =>
                {
                    if (Available()) OptionalViews().FirstOrDefault(v => v.Id == view.Id)?.Open();
                }));
            if (items.Count != 0) items.Add(ArcMenuItem.Separator());
            foreach (var view in views)
            {
                bool pinned = ViewPinned(view.Id);
                items.Add(new("pin/" + view.Id, pinned ? $"从标签栏收起「{view.Title}」" : $"固定「{view.Title}」到标签栏",
                    OnClick: () =>
                    {
                        if (!Available() || !OptionalViews().Any(v => v.Id == view.Id)) return;
                        try { Preferences.SetViewPinned(view.Id, !pinned); }
                        catch (Exception ex) { CommandNotice("无法保存标签设置：" + ex.Message); }
                    }));
            }
            if (items.Count != 0) items.Add(ArcMenuItem.Separator());
        }
        items.Add(new("market", "浏览更多插件", IsEnabled: Model.Connected && !Model.Opening, OnClick: () =>
        {
            if (Available() && Model.Connected) ShowManagement(8);
        }));
        items.Add(new("create", "创建你的插件", IsEnabled: Model.CanPreparePlugin, OnClick: () =>
        {
            if (!Available() || !Model.CanPreparePlugin) return;
            var title = dock ? "右侧栏工具" : "会话视图";
            CaptureDialogOrigin();
            _guide = new(session, workspace, dock ? "sidebar.right.pane.tab" : "conversation.view",
                title, $"创建一个 DSH {title}插件。");
            Refresh();
        }));
        return items;
    }

    private void GuideChanged(bool open) { if (!open) CloseGuide(); }
    private void CloseGuide() { _guide = null; Refresh(); RestoreDialogOrigin(); }
    private void PreparePlugin()
    {
        if (_guide is not { } guide || guide.Origin != Model.Current || guide.Workspace != Model.Workspace ||
            !Model.CanPreparePlugin) return;
        CloseGuide();
        ClosePanel();
        Model.PreparePlugin(guide.Prompt);
    }
}
