using AwA.Arc;
using AwAUI.UI;
using DougongDesktop.App.Platform;
using DougongDesktop.Presentation;
using Button = AwA.Arc.Button;

namespace DougongDesktop.AwAFrontend;

public sealed partial class VoiceInput : Component
{
    public ConversationWorkspace Model { get; set; } = null!;
    public ConversationSession Session { get; set; } = null!;
    public Func<IVoiceRecorder> CreateRecorder { get; set; } = null!;
    private readonly State<int> _revision = new(0);
    private IVoiceRecorder? _recorder;
    private object? _operation;
    private string? _error;
    private double _level;
    private long _ms;
    private bool _stopping;

    protected override void OnMount() => Model.Changed += Changed;
    protected override void OnUnmount()
    {
        Model.Changed -= Changed;
        Release();
    }

    private void Changed()
    {
        if (Model.Current != Session || !Model.CanCompose || !Model.VoiceEnabled) Release();
        Refresh();
    }

    private void Refresh() => _revision.Value = _revision.Peek() + 1;

    private void Release()
    {
        _operation = null;
        _stopping = false;
        _recorder?.Dispose();
        _recorder = null;
    }

    private void Cancel()
    {
        _recorder?.Cancel();
        Release();
        _error = null;
        Refresh();
    }

    private async void Record()
    {
        if (_operation != null || Root?.Host?.Dispatcher is not { } dispatcher) return;
        var operation = _operation = new object();
        _error = null;
        _level = 0;
        _ms = 0;
        void Fail(string message) => dispatcher.Post(() =>
        {
            if (_operation != operation) return;
            Release();
            _error = message;
            Refresh();
        });
        try
        {
            var recorder = _recorder = CreateRecorder();
            recorder.ErrorOccurred += Fail;
            recorder.LevelUpdated += (level, ms) => dispatcher.Post(() =>
            {
                if (_operation != operation || _stopping) return;
                _level = level;
                _ms = ms;
                Refresh();
            });
            Refresh();
            if (await recorder.StartAsync() is { } error) Fail(error);
        }
        catch (Exception ex) { Fail(ex.Message); }
    }

    private async void ReadAudio(bool file)
    {
        if (_stopping || Root?.Host?.Dispatcher is not { } dispatcher) return;
        if (file ? _operation != null : _recorder == null) return;
        var operation = _operation ??= new object();
        _stopping = true;
        _error = null;
        Refresh();
        byte[]? bytes = null;
        string? error = null;
        try
        {
            if (file)
            {
                if (Root.Platform.Files is not { IsSupported: true } storage) throw new InvalidOperationException("文件选择器不可用。");
                var path = (await storage.OpenFilesAsync(new() { Title = "选择 16 kHz 单声道 PCM WAV" })).FirstOrDefault()?.Path;
                if (path != null)
                {
                    if (new FileInfo(path).Length > 16 * 1024 * 1024) throw new IOException("音频超过 16 MB。");
                    bytes = await File.ReadAllBytesAsync(path);
                    if (bytes.Length < 12 ||
                        bytes[0] != (byte)'R' || bytes[1] != (byte)'I' || bytes[2] != (byte)'F' || bytes[3] != (byte)'F' ||
                        bytes[8] != (byte)'W' || bytes[9] != (byte)'A' || bytes[10] != (byte)'V' || bytes[11] != (byte)'E')
                        throw new InvalidDataException("请选择有效的 WAV 音频文件（RIFF/WAVE 格式）。");
                }
            }
            else (bytes, error) = await _recorder!.StopAndReadWavAsync();
        }
        catch (Exception ex) { error = ex.Message; }
        dispatcher.Post(() =>
        {
            if (_operation != operation) return;
            Release();
            _error = error;
            if (bytes != null && error == null) Model.Transcribe(Session.Id, bytes);
            Refresh();
        });
    }

    protected override Node Build()
    {
        _ = _revision.Value;
        var children = new List<Node>();
        var active = Model.Voice;
        var ready = active?.Ready == true && Model.CanCompose && !Model.VoiceConfigPending;
        if (Model.Transcribing(Session.Id))
        {
            var status = new Div { Class = "dg-admin-note", Children = [new Text("正在转写语音…")] };
            status.Attributes["aria-live"] = "polite";
            children.Add(status);
        }
        else if (_operation != null)
        {
            if (_stopping)
            {
                var status = new Div { Class = "dg-admin-note", Children = [new Text("正在读取音频…")] };
                status.Attributes["aria-live"] = "polite";
                children.Add(status);
            }
            else
            {
                children.Add(new Progress { Class = "voice-level", Value = _level, Max = 1, Label = "麦克风电平" });
                var status = new Div { Class = "dg-admin-note", Children = [new Text($"录音中 · {_ms / 1000.0:F1} 秒")] };
                status.Attributes["aria-live"] = "polite";
                children.Add(status);
                children.Add(new Button { Class = "voice-stop", Children = [new Text("停止并转写")], OnClick = _ => ReadAudio(false) });
            }
            children.Add(new Button { Class = "voice-cancel", Variant = ButtonVariant.Secondary,
                Children = [new Text("取消")], OnClick = _ => Cancel() });
        }
        else
        {
            children.Add(new Button { Class = "voice-record", Variant = ButtonVariant.Secondary, Disabled = !ready,
                Children = [new Text("录音")], OnClick = _ => Record() });
            children.Add(new Button { Class = "voice-wav", Variant = ButtonVariant.Ghost, Disabled = !ready,
                Children = [new Text("转写 WAV")], OnClick = _ => ReadAudio(true) });
            if (active?.Provider == "cloud-whisper")
                children.Add(new Text($"云端转写 · {active.CloudEndpoint}"));
            if (active?.Ready != true)
                children.Add(new Text(Model.VoiceConfigPending ? "正在读取语音配置…" : "请在「插件管理 → 语音输入」配置引擎。"));
            if ((_error ?? Session.VoiceNotice) is { } message)
            {
                var notice = new Div { Class = "dg-cua-error", Children = [new Text(message)] };
                notice.Attributes["aria-live"] = "polite";
                children.Add(notice);
            }
        }
        return new Div { Class = "dg-admin-row", Children = [..children] };
    }
}
