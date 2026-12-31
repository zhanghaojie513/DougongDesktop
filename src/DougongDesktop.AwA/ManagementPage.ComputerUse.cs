using AwAUI.UI;

namespace DougongDesktop.AwAFrontend;

public sealed partial class ManagementPage
{
    private ClientCommand? _cuaRequest;
    private readonly Ref<Element> _runningApps = new();
    private readonly Ref<Element> _applicationForm = new();

    private void ReceiveComputerUse(ServerEvent reply, ClientCommand request)
    {
        if (reply is not (CuaStatusEvent or CommandFailedEvent)) return;
        _cuaRequest = null;
        _pending = null;
        if (reply is CommandFailedEvent failed)
        {
            Status(failed.Message);
            return;
        }

        var state = (CuaStatusEvent)reply;
        _data = state;
        var message = "";
        if (request is SetCuaAppAuthorizationCommand change)
        {
            var match = state.AuthorizedApps.FirstOrDefault(app =>
                StringComparer.OrdinalIgnoreCase.Equals(app.BundleId, change.BundleId));
            if (change.Authorized ? match?.Scope != "always" : match != null)
                message = "授权状态未按预期更新，请刷新后核对。";
            else if (change.Authorized)
            {
                _fields.Clear();
                message = "已长期授权 " + change.BundleId;
            }
            else message = "已撤销 " + change.BundleId;
        }
        else if (request is OpenCuaPrivacySettingsCommand && state.Error == null)
            message = "已打开系统设置。更改后请返回此页刷新。";
        else if (request is GetCuaStatusCommand { IncludeRunningApps: true } && state.RunningApps.Count == 0)
            message = "未找到可选择的应用，请先启动目标应用。";
        Status(message);
        if (request is GetCuaStatusCommand { IncludeRunningApps: true } && state.RunningApps.Count > 0)
            RevealResult(_runningApps, precedingSpace: 48);
    }

    private void ComputerUseSettings(List<Node> content)
    {
        if (_data is not CuaStatusEvent state) return;
        var ready = state.Supported && state.HelperReady;
        var summary = new List<Node> { Note($"宿主平台 · {state.Platform}") };
        if (state.Error is { Length: > 0 } error) summary.Add(Box("dg-cua-error", new Text(error)));
        if (state.HelperBundlePath is { } path) summary.Add(Note(path));
        if (ready)
        {
            summary.Add(Note("请在系统设置的“隐私与安全性”中允许 DougongComputerUse，返回后刷新。"));
            summary.Add(Permission("辅助功能", state.AccessibilityGranted, "accessibility"));
            summary.Add(Permission("屏幕录制", state.ScreenRecordingGranted, "screen_recording"));
        }
        content.Add(Block(!state.Supported ? "当前平台不支持电脑操作" : ready ? "辅助程序已就绪" : "辅助程序未就绪", [..summary]));

        var grants = new List<Node> { Note("撤销会清除该应用的长期授权和所有会话授权。") };
        foreach (var app in state.AuthorizedApps)
        {
            var scope = app.Scope == "always" ? "长期" : "会话";
            var row = Row(Note($"{app.AppName} · {app.BundleId} · {scope}"),
                Confirm("revoke:" + app.BundleId, "撤销", () => Send(new SetCuaAppAuthorizationCommand
                {
                    RequestId = Id(), BundleId = app.BundleId, Authorized = false
                }), css: "cua-revoke", danger: true, subject: $"{app.AppName} · {app.BundleId}"));
            row.Key = app.BundleId;
            grants.Add(row);
        }
        if (state.AuthorizedApps.Count == 0) grants.Add(Note("暂无已授权应用"));
        content.Add(Block($"已授权应用（{state.AuthorizedApps.Count}）", [..grants]));
        if (!ready) return;

        var form = new List<Node>
        {
            Note("长期授权对所有会话生效，直到手动撤销。使用前还需在内置与实验性插件中开启“自动电脑操作”。"),
            Field("cua-id", "应用标识（Bundle ID）"),
            Field("cua-name", "应用名称（可选）"),
            Btn("长期授权", () => GrantApplication(state), "cua-grant", disabled: Busy),
            Btn("从运行中的应用选择", () => Send(new GetCuaStatusCommand
                { RequestId = Id(), IncludeRunningApps = true }), "cua-list", disabled: Busy)
        };
        var choices = new List<Node>();
        foreach (var app in state.RunningApps)
        {
            var btn = Btn($"{app.AppName} · {app.BundleId}", () =>
            {
                _confirmDialog = null;
                _fields["cua-id"] = app.BundleId;
                _fields["cua-name"] = app.AppName;
                _data = state with { RunningApps = [] };
                Status("");
                RevealResult(_applicationForm);
            }, "cua-select", disabled: Busy);
            btn.Key = app.BundleId;
            choices.Add(btn);
        }
        if (choices.Count > 0)
        {
            var results = Box("dg-admin-stack", [.. choices]);
            results.Ref = _runningApps;
            form.Add(results);
        }
        var editor = Box("cua-application", Block("添加应用", [..form]));
        editor.Ref = _applicationForm;
        content.Add(editor);

        Node Permission(string label, bool allowed, string pane) =>
            Row(Box(allowed ? "dg-cua-ok" : "dg-cua-warning", new Text(label + (allowed ? " · 已允许" : " · 未允许"))),
                Btn("打开" + label + "设置", () => Send(new OpenCuaPrivacySettingsCommand
                    { RequestId = Id(), Pane = pane }), "cua-" + pane, disabled: Busy));
    }

    private void GrantApplication(CuaStatusEvent state)
    {
        var id = Get("cua-id");
        if (id.Split('.').Any(part => part.Length == 0 || part.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-')))
        {
            Status("请输入有效的 Bundle ID，例如 com.apple.finder。");
            return;
        }
        if (state.AuthorizedApps.Any(app => app.Scope == "always" && StringComparer.OrdinalIgnoreCase.Equals(app.BundleId, id)))
        {
            Status("该应用已有长期授权。");
            return;
        }
        var name = Optional("cua-name");
        var target = name == null ? id : $"{name} · {id}";
        _confirmDialog = new ConfirmDialogState("grant", "长期授权",
            $"允许电脑操作访问「{target}」。授权对所有会话生效，直到手动撤销。",
            () => Send(new SetCuaAppAuthorizationCommand
            {
                RequestId = Id(), BundleId = id, AppName = name, Authorized = true
            }), false, "cua-grant");
        Refresh();
    }
}
