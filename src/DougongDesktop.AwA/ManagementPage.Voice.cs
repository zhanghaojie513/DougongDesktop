using AwA.Arc;
using AwAUI.UI;

namespace DougongDesktop.AwAFrontend;

public sealed partial class ManagementPage
{
    private bool _voiceSaving;

    private void LoadVoice(VoiceStatusEvent state)
    {
        _fields["voice-provider"] = state.Provider;
        _fields["voice-language"] = state.Language;
        _fields["voice-origin"] = state.ModelOrigin;
        _fields["voice-endpoint"] = state.CloudEndpoint ?? "";
        _fields["voice-model"] = state.CloudModel ?? "";
        _fields["voice-key"] = "";
        _formDirty = false;
    }

    private static string Permission(string? value) => value switch
    {
        "authorized" => "已授权", "denied" => "已拒绝", "restricted" => "受限",
        "not-determined" => "尚未请求", _ => value ?? "未知"
    };

    private void VoiceSettings(List<Node> content)
    {
        var busy = Busy || !Model.Connected || Model.VoiceConfigPending;
        var locked = busy || Model.PreparingVoice || Model.CancellingVoice;
        content.Add(Row(Btn(Model.VoiceEnabled ? "停用语音输入" : "启用语音输入", () =>
            Send(new UpdateBuiltInPluginsConfigCommand { RequestId = Id(),
                ExperimentalFlags = new Dictionary<string, bool> { ["voice-input"] = !Model.VoiceEnabled } }),
            "voice-toggle", disabled: busy), Note("启用后可在会话输入区录音或选择 WAV 文件。")));
        if (Model.VoiceNotice != null) content.Add(Note(Model.VoiceNotice));
        if (Model.Voice is not { } state)
        {
            content.Add(Note(Model.VoiceConfigPending ? "正在读取语音配置…" : Model.Connected ? "暂未获取到语音状态，请点击刷新。" : "引擎未连接，重新连接后可刷新。"));
            return;
        }
        var engine = state.Provider switch
        {
            "apple-speech" => "Apple Speech",
            "sensevoice-local" => "本地 SenseVoice",
            "cloud-whisper" => "云端 Whisper",
            _ => state.Provider
        };
        content.Add(Note($"当前引擎 · {engine} · {(state.Ready ? "已就绪" : "未就绪")} · 麦克风 {Permission(state.MicPermission)} · 系统语音 {Permission(state.SpeechPermission)}"));
        Node Option(string field, string id, string label, string? suffix = null) => SelectedBtn(label, () =>
        {
            _fields[field] = id;
            _formDirty = true;
            _confirmDialog = null;
            Refresh();
        }, field + "-" + (suffix ?? id), Get(field) == id, locked);
        content.Add(Row(Option("voice-provider", "apple-speech", "Apple Speech（macOS）"),
            Option("voice-provider", "sensevoice-local", "本地 SenseVoice"),
            Option("voice-provider", "cloud-whisper", "云端 Whisper")));
        content.Add(Row(Option("voice-language", "auto", "自动"), Option("voice-language", "zh", "中文"),
            Option("voice-language", "en", "英语"), Option("voice-language", "ja", "日语"),
            Option("voice-language", "ko", "韩语"), Option("voice-language", "yue", "粤语")));
        var cloud = Get("voice-provider") == "cloud-whisper";
        if (cloud)
        {
            content.Add(Note("转写会将录音上传至下方服务，请确认服务地址可信。"));
            content.Add(Field("voice-endpoint", "Whisper 转写地址", disabled: locked));
            content.Add(Field("voice-model", "云端模型", disabled: locked));
            content.Add(Field("voice-key", state.HasCloudApiKey ? "API 密钥（已保存，留空保留）" : "API 密钥", secret: true, disabled: locked));
        }
        var save = Btn("保存语音配置", () => SaveVoice(false), "voice-save", true, locked);
        content.Add(cloud && state.HasCloudApiKey
            ? Row(save, Confirm("voice-clear", "清除已保存密钥", () => SaveVoice(true), locked,
                css: "voice-clear-key", danger: true, subject: "云端 Whisper 的 API 密钥"))
            : save);
        var prepare = Model.PreparingVoice
            ? Btn(Model.CancellingVoice ? "正在取消…" : "取消准备", Model.CancelVoicePrepare,
                "voice-cancel-prepare", disabled: Model.CancellingVoice || !state.Preparing || !Model.Connected)
            : Btn(state.SenseVoiceModelsCached ? "重新校验模型" : "下载并准备模型",
                () => Model.PrepareVoice(Get("voice-origin")), "voice-prepare", disabled: locked);
        content.Add(Row(Heading("SenseVoice 离线模型"), prepare));
        if (Model.PreparingVoice)
            content.Add(new Progress { Value = state.Preparing ? state.PrepareProgress : 0, Max = 1,
                Class = "voice-progress", ShowLabel = true, Label = "模型准备进度" });
        if (state.PrepareMessage != null) content.Add(Note(state.PrepareMessage));
        content.Add(Note("离线转写还需要在 DSH 环境中安装 sherpa-onnx-node。"));
        content.Add(Note(state.SenseVoiceModelsCached ? "本地文件已通过校验。" : "约 240 MB，下载后校验模型与 VAD 文件。"));
        content.Add(Row(Option("voice-origin", "auto", "自动选源"),
            Option("voice-origin", "https://hf-mirror.com", "HF Mirror", "mirror"),
            Option("voice-origin", "https://huggingface.co", "Hugging Face", "huggingface")));
    }

    private void SaveVoice(bool clear)
    {
        if (Model.Voice is not { } state) return;
        var cloud = Get("voice-provider") == "cloud-whisper";
        var endpoint = Get("voice-endpoint");
        if (cloud && !clear && (!Uri.TryCreate(endpoint, UriKind.Absolute, out var url) ||
            !(url.Scheme == "https" || url.Scheme == "http" && url.IsLoopback)))
        { Status("请填写 HTTPS 转写地址或本机 HTTP 地址。"); return; }
        if (cloud && !clear && state.HasCloudApiKey && endpoint != state.CloudEndpoint && Optional("voice-key") == null)
        { Status("转写地址已更改，请为新地址填写密钥或先清除旧密钥。"); return; }
        var command = new UpdateVoiceConfigCommand
        {
            RequestId = Id(), Provider = clear ? null : Get("voice-provider"),
            Language = clear ? null : Get("voice-language"), ModelOrigin = clear ? null : Get("voice-origin"),
            CloudEndpoint = cloud && !clear ? endpoint : null, CloudModel = cloud && !clear ? Get("voice-model") : null,
            CloudApiKey = clear ? "" : cloud ? Optional("voice-key") : null
        };
        _fields["voice-key"] = "";
        _voiceSaving = true;
        Status("");
        Model.SaveVoice(command);
    }
}
