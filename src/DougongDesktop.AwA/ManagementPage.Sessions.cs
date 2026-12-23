using AwAUI.UI;

namespace DougongDesktop.AwAFrontend;

public sealed partial class ManagementPage
{
    private void SessionData(List<Node> content)
    {
        var blocked = !Model.Connected || Model.ManagingSession || Model.Opening || Busy;
        if (Model.SessionOperationStatus is { } status) content.Add(Note(status));
        if (Model.Current is { } active)
        {
            content.Add(Block("导出日志 · " + active.Title,
                Note("日志可能含对话和工具输出。请选择可信目录，同名文件不会被覆盖。"),
                Field("export-dir", "保存目录"),
                Row(Btn("选择目录", () => PickPath("export-dir"), "export-folder", disabled: blocked),
                    Btn("导出 ZIP", () => Export("zip"), "export-zip", true, blocked),
                    Btn("导出 JSONL", () => Export("jsonl"), "export-jsonl", disabled: blocked))));
        }
        content.Add(Block("导入会话", Note("请先在「内置与实验性插件」启用会话导入。选择包含对话 JSON 的 ZIP，日志包不适用于此处。每次导入都会新建会话。"),
            Field("import-file", "对话 ZIP 文件"), Field("import-dir", "目标工作区"),
            Row(Btn("选择 ZIP", () => PickPath("import-file"), "import-pick", disabled: blocked),
                Btn("选择工作区", () => PickPath("import-dir"), "import-folder", disabled: blocked),
                Btn("导入会话", Import, "import-start", true, blocked))));
        if (Model.Current is { } current)
        {
            var deleting = _confirm == "delete/" + current.Id;
            var remove = Btn(deleting ? "确认永久删除" : "删除当前会话", () =>
            {
                if (deleting) { _confirm = null; Model.DeleteSession(current.Id); }
                else { _confirm = "delete/" + current.Id; Refresh(); }
            }, "session-delete", disabled: blocked || !Model.CanDeleteSession);
            remove.Variant = global::AwA.Arc.ButtonVariant.Danger;
            var hint = deleting ? "将永久删除此会话、草稿及本地日志，无法撤销。"
                : Model.CanDeleteSession ? "若只想隐藏此会话，可返回会话选择归档。" : "请等待当前操作结束并保存文件修改。";
            content.Add(Block("删除会话", Note($"{current.Title} · {current.Id}"), Note(hint),
                deleting ? Row(remove, Btn("取消", () => { _confirm = null; Refresh(); }, "delete-cancel")) : Row(remove)));
        }
    }

    private void Export(string format)
    {
        var directory = Get("export-dir");
        if (!Path.IsPathFullyQualified(directory) || !Directory.Exists(directory)) { Status("请选择有效的保存目录。"); return; }
        if (Model.Current is not { } session || Root?.Host?.Dispatcher is not { } dispatcher) return;
        var id = session.Id;
        if (id.Length == 0 || id.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || id.Contains('\\'))
        { Status("会话标识不能用作文件名。"); return; }
        var path = Path.Combine(directory, format == "zip" ? $"session-{id}.zip" : $"{id}.jsonl");
        if (File.Exists(path)) { Status("同名文件已存在，请选择其他目录或先移动原文件。"); return; }
        _confirm = null;
        Status("");
        Model.ExportLog(id, format, path, callback => dispatcher.Post(callback));
    }

    private void Import()
    {
        var file = Get("import-file");
        var directory = Get("import-dir");
        if (!Path.IsPathFullyQualified(file) || !File.Exists(file) || !file.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        { Status("请选择已有的 ZIP 文件。"); return; }
        if (!Path.IsPathFullyQualified(directory) || !Directory.Exists(directory)) { Status("请选择有效的目标工作区。"); return; }
        _confirm = null;
        Status("");
        Model.ImportSessions(file, directory);
    }

    private async void PickPath(string key)
    {
        if (Busy || Root?.Platform.Files is not { IsSupported: true } storage || Root.Host?.Dispatcher is not { } dispatcher) return;
        var operation = _nativeOperation = new object();
        _confirm = null;
        Refresh();
        string? path = null, error = null;
        try
        {
            path = key == "import-file"
                ? (await storage.OpenFilesAsync(new() { Title = "选择对话 ZIP 文件" })).FirstOrDefault()?.Path
                : (await storage.OpenFolderAsync(new() { Title = "选择目录" }))?.Path;
        }
        catch (Exception ex) { error = ex.Message; }
        dispatcher.Post(() =>
        {
            if (_nativeOperation != operation) return;
            _nativeOperation = null;
            if (path != null)
            {
                _fields[key] = path;
                if (_section is Section.Providers or Section.Automation or Section.Decisions or Section.Handoffs or Section.BuiltIns or Section.Subagent or Section.Voice)
                    _formDirty = true;
                if (key == "native-feed") _entries = [];
            }
            Status(error ?? "");
        });
    }
}
