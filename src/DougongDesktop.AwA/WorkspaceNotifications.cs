using AwA.Arc;
using AwAUI.Platform;
using AwAUI.UI;

namespace DougongDesktop.AwAFrontend;

public partial class ConversationWorkspacePage
{
    public NotificationService? NotificationOverride { get; set; }
    private readonly Queue<(string Kind, string Session, string Id)> _recentNotifications = new();

    private void NotifyBackground(ServerEvent message)
    {
        // Remember foreground events too, so reconnecting in the background cannot replay them.
        var (kind, session, id, body) = message switch
        {
            ApprovalRequestedEvent { Request: var a } => ("approval", a.SessionId, a.RequestId, "有操作等待审批"),
            UserQuestionRequestedEvent { Request: var q } => ("question", q.SessionId, q.RequestId, "智能体正在等待你的回答"),
            TurnCompletedEvent t when t.Status != TurnStatus.Running => ("turn", t.SessionId, t.TurnId, t.Status switch
            {
                TurnStatus.Failed => "本轮执行失败",
                TurnStatus.Cancelled => "本轮已取消",
                _ => "本轮已完成"
            }),
            _ => default
        };
        if (kind is null || _recentNotifications.Contains((kind, session, id))) return;
        _recentNotifications.Enqueue((kind, session, id));
        if (_recentNotifications.Count > 256) _recentNotifications.Dequeue();

        var host = Root?.Host;
        if (host?.Dispatcher is not { } dispatcher || !ShouldNotify() || (NotificationOverride ?? host.Window.Notifications) is not { } service) return;
        _ = DeliverAsync();

        bool ShouldNotify() => IsMounted && Model.Connected && Preferences.NotificationsEnabled && !host.Window.IsActive;

        async Task DeliverAsync()
        {
            try
            {
                if (await service.GetPermissionAsync() == NotificationPermission.Granted)
                    dispatcher.Post(() => { if (ShouldNotify()) _ = ShowAsync(); });
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
        }

        async Task ShowAsync()
        {
            try { await service.ShowAsync(new NotificationRequest { Title = "斗拱", Body = body }); }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
        }
    }
}

public sealed partial class ManagementPage
{
    public NotificationService? NotificationOverride { get; set; }
    private NotificationPermission? _permission;

    private void NotificationSettings(List<Node> content)
    {
        void Toggle(bool enabled)
        {
            try { Preferences.SetNotifications(enabled); Status("已保存"); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
            { Status("无法写入通知偏好，请检查 ui.json"); }
        }
        content.Add(Block("会话提醒",
            new Switch { Id = "notifications-enabled", Label = "启用系统通知", Checked = Preferences.NotificationsEnabled,
                Disabled = Busy, CheckedChanged = Toggle },
            Note("窗口在后台时，提醒你审批操作、回答问题和查看回合结果。通知中不显示会话内容。")));
        var permission = _permission switch
        {
            NotificationPermission.Granted => "已获通知权限",
            NotificationPermission.Denied => "系统已拒绝通知，请在系统设置中允许通知后刷新",
            NotificationPermission.Unsupported => "当前平台不支持系统通知",
            NotificationPermission.NotDetermined => "尚未申请通知权限",
            _ => "未获取通知权限状态"
        };
        if (_permission == NotificationPermission.Granted && !Preferences.NotificationsEnabled)
            permission += " · 启用系统通知后可发送测试通知";
        content.Add(Block("系统权限", Note(permission), Row(Btn("申请权限", () => CheckNotifications(request: true), "notification-request",
                disabled: Busy || _permission != NotificationPermission.NotDetermined),
            Btn("发送测试通知", () => CheckNotifications(test: true), "notification-test",
                disabled: Busy || !Preferences.NotificationsEnabled || _permission != NotificationPermission.Granted))));
    }

    private async void CheckNotifications(bool request = false, bool test = false)
    {
        if (Busy) return;
        var host = Root?.Host;
        if (host?.Dispatcher is not { } dispatcher || (NotificationOverride ?? host.Window.Notifications) is not { } service)
        {
            _permission = NotificationPermission.Unsupported;
            Status("");
            return;
        }
        var operation = _nativeOperation = new object();
        _permission = null;
        Progress("正在检查通知权限…");
        NotificationPermission? result = null;
        string status = "";
        try
        {
            if (test)
            {
                var id = await service.ShowAsync(new NotificationRequest { Title = "斗拱", Body = "这是一条测试通知" });
                status = id is null ? "系统未接受测试通知" : "已发送测试通知";
            }
            result = request ? await service.RequestPermissionAsync() : await service.GetPermissionAsync();
        }
        catch (Exception) { status = "无法访问系统通知，请刷新后重试"; }
        dispatcher.Post(() =>
        {
            if (!IsMounted || operation != _nativeOperation) return;
            _nativeOperation = null;
            _permission = result;
            Status(status);
        });
    }
}
