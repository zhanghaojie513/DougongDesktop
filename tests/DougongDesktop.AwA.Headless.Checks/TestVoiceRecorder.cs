using DougongDesktop.App.Platform;

internal sealed class TestVoiceRecorder : IVoiceRecorder
{
    public event Action<double, long>? LevelUpdated;
    public event Action<string>? ErrorOccurred;
    public bool Cancelled { get; private set; }
    public bool Disposed { get; private set; }

    public Task<string?> StartAsync()
    {
        LevelUpdated?.Invoke(.4, 1200);
        return Task.FromResult<string?>(null);
    }

    public void Deny() => ErrorOccurred?.Invoke("麦克风权限被拒绝");
    public void Cancel() => Cancelled = true;
    public void Dispose() => Disposed = true;

    public TaskCompletionSource<(byte[]?, string?)>? PendingStop { get; set; }
    public Task<(byte[]? WavBytes, string? Error)> StopAndReadWavAsync()
    {
        if (PendingStop != null) return PendingStop.Task;
        using var ms = new MemoryStream();
        using var writer = new BinaryWriter(ms);
        writer.Write("RIFF"u8);
        writer.Write(356);
        writer.Write("WAVEfmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(16000);
        writer.Write(32000);
        writer.Write((short)2);
        writer.Write((short)16);
        writer.Write("data"u8);
        writer.Write(320);
        writer.Write(new byte[320]);
        return Task.FromResult<(byte[]?, string?)>((ms.ToArray(), null));
    }
}
