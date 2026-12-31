using System.Buffers.Binary;

namespace DougongDesktop.Presentation;

public sealed partial class ConversationWorkspace
{
    public bool VoiceEnabled { get; private set; }
    public VoiceStatusEvent? Voice { get; private set; }
    public string? VoiceNotice { get; private set; }
    public bool VoiceConfigPending => _pending.Values.Any(c => c is GetVoiceStatusCommand or UpdateVoiceConfigCommand);
    public bool PreparingVoice => Voice?.Preparing == true || TrackingPreparation;
    public bool CancellingVoice { get; private set; }
    public bool TrackingPreparation => _pending.Values.Any(c => c is PrepareVoiceModelCommand);
    private long _voiceSequence;

    private void EnableVoice(bool enabled)
    {
        VoiceEnabled = enabled;
        if (enabled)
        {
            if (Voice == null) RefreshVoice();
            return;
        }
        foreach (var request in _pending.Values.OfType<TranscribeVoiceCommand>().ToArray())
        {
            Forget(request.RequestId);
            Get(request.SessionId).VoiceNotice = null;
        }
    }

    public void RefreshVoice()
    {
        if (!Connected || VoiceConfigPending || TrackingPreparation) return;
        VoiceNotice = "正在读取语音配置…";
        Send(new GetVoiceStatusCommand { RequestId = Id() });
        Notify();
    }

    public void SaveVoice(UpdateVoiceConfigCommand command)
    {
        if (!Connected || VoiceConfigPending || PreparingVoice || CancellingVoice) return;
        VoiceNotice = "正在保存语音配置…";
        Send(command);
        Notify();
    }

    public void PrepareVoice(string origin)
    {
        if (!Connected || VoiceConfigPending || PreparingVoice || CancellingVoice) return;
        VoiceNotice = "正在请求准备模型…";
        Send(new PrepareVoiceModelCommand { RequestId = Id(), ModelOrigin = origin });
        Notify();
    }

    public void CancelVoicePrepare()
    {
        if (!Connected || !PreparingVoice || CancellingVoice) return;
        CancellingVoice = true;
        VoiceNotice = "正在取消模型准备…";
        Send(new CancelVoicePrepareCommand { RequestId = Id() });
        Notify();
    }

    private void ApplyVoice(VoiceStatusEvent status, ClientCommand command)
    {
        if (status.Sequence > 0 && status.Sequence < _voiceSequence) return;
        _voiceSequence = status.Sequence;
        Voice = status;
        if (!status.Preparing)
        {
            CancellingVoice = false;
            foreach (var request in _pending.Values.Where(c => c is PrepareVoiceModelCommand or CancelVoicePrepareCommand).ToArray())
                Forget(request.RequestId);
        }
        VoiceNotice = status.Error ?? command switch
        {
            UpdateVoiceConfigCommand => "语音配置已保存。",
            _ when CancellingVoice => "正在取消模型准备…",
            _ => null
        };
    }

    public bool Transcribing(string id) => _pending.Values.Any(c => c is TranscribeVoiceCommand t && t.SessionId == id);

    public bool Transcribe(string id, byte[] wav)
    {
        if (Current?.Id != id || !CanCompose || !VoiceEnabled || VoiceConfigPending ||
            Voice is not { Ready: true } voice || Transcribing(id)) return false;
        if (!IsVoiceWav(wav))
        {
            Current.VoiceNotice = "请使用不超过 16 MB 的 16 kHz PCM WAV 音频（单声道、16 位）。";
            Notify();
            return false;
        }
        Current.VoiceNotice = null;
        Send(new TranscribeVoiceCommand { RequestId = Id(), SessionId = id, AudioBase64 = Convert.ToBase64String(wav),
            Provider = voice.Provider, Language = voice.Language });
        Notify();
        return true;
    }

    // WAV files can contain metadata chunks before or between fmt and data.
    private static bool IsVoiceWav(ReadOnlySpan<byte> wav)
    {
        if (wav.Length is < 46 or > 16 * 1024 * 1024 || !wav.StartsWith("RIFF"u8) ||
            !wav[8..].StartsWith("WAVE"u8)) return false;
        var chunks = wav[12..];
        var pcm = false;
        while (chunks.Length >= 8)
        {
            var length = BinaryPrimitives.ReadInt32LittleEndian(chunks[4..]);
            if (length < 0 || length > chunks.Length - 8) return false;
            if (chunks.StartsWith("fmt "u8))
            {
                pcm = length >= 16 && BinaryPrimitives.ReadUInt16LittleEndian(chunks[8..]) == 1 &&
                    BinaryPrimitives.ReadUInt16LittleEndian(chunks[10..]) == 1 &&
                    BinaryPrimitives.ReadUInt32LittleEndian(chunks[12..]) == 16000 &&
                    BinaryPrimitives.ReadUInt16LittleEndian(chunks[22..]) == 16;
            }
            if (chunks.StartsWith("data"u8)) return pcm && length >= 2 && length % 2 == 0;
            var next = 8 + length + (length & 1);
            if (next > chunks.Length) return false;
            chunks = chunks[next..];
        }
        return false;
    }

    private void ApplyTranscript(VoiceTranscribedEvent result, TranscribeVoiceCommand command)
    {
        var session = Get(command.SessionId);
        if (result.SessionId != command.SessionId) session.VoiceNotice = "转写结果与会话不匹配。";
        else if (!string.IsNullOrWhiteSpace(result.Error)) session.VoiceNotice = "语音转写失败 · " + result.Error;
        else if (string.IsNullOrWhiteSpace(result.Text)) session.VoiceNotice = "未识别到清晰语音，请重试。";
        else
        {
            if (session.Draft.Length > 0 && !char.IsWhiteSpace(session.Draft[^1])) session.Draft += " ";
            session.Draft += result.Text.Trim();
            session.VoiceNotice = null;
        }
    }
}
