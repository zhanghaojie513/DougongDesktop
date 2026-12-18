using System.Buffers.Binary;
using System.Diagnostics;
using SDL3;

namespace DougongDesktop.App.Platform;

/// <summary>Capture the default Windows/Linux input. SDL converts device PCM to the transcription format.</summary>
internal sealed class SdlVoiceRecorder : IRecordingDevice
{
    private const int Rate = 16000;
    private const int Header = 44;
    private const int MaxBytes = 16 * 1024 * 1024;
    private static readonly object AudioLifecycle = new();
    private readonly object _gate = new();
    private readonly byte[] _buffer = new byte[Rate / 5]; // 100 ms at two bytes per sample
    private readonly Stopwatch _idle = new();
    private MemoryStream? _wav;
    private nint _stream;
    private Timer? _timer;
    private bool _initialized;
    private bool _disposed;

    public event Action<double, long>? LevelUpdated;
    public event Action<string>? ErrorOccurred;
    public bool IsRecording { get { lock (_gate) return _stream != 0; } }

    public Task<string?> StartAsync()
    {
        lock (_gate)
        {
            if (_disposed) return Task.FromResult<string?>("录音设备已释放。");
            if (_stream != 0) return Task.FromResult<string?>("当前正在录音中。");
            try
            {
                // Called from the desktop thread. Balance only our own audio reference.
                lock (AudioLifecycle) _initialized = SDL.InitSubSystem(SDL.InitFlags.Audio);
                if (!_initialized) throw DeviceError();
                var spec = new SDL.AudioSpec { Freq = Rate, Channels = 1, Format = SDL.AudioFormat.AudioS16LE };
                _stream = SDL.OpenAudioDeviceStream(SDL.AudioDeviceDefaultRecording, in spec, null, 0);
                if (_stream == 0 || !SDL.ResumeAudioStreamDevice(_stream)) throw DeviceError();
                _wav = new MemoryStream();
                _wav.SetLength(Header);
                _wav.Position = Header;
                _idle.Restart();
                // A queued callback from a cancelled recording must never read its successor.
                _timer = new Timer(Poll, _wav, 80, 80);
                return Task.FromResult<string?>(null);
            }
            catch (Exception ex)
            {
                Release();
                return Task.FromResult<string?>($"无法启动麦克风，请检查默认输入设备和录音权限。{ex.Message}");
            }
        }
    }

    private static IOException DeviceError() => new($"音频设备错误 · {SDL.GetError()}");

    private void Poll(object? state)
    {
        string? error = null;
        double rms = 0;
        long elapsed = 0;
        lock (_gate)
        {
            if (_wav == null || state != _wav) return;
            try
            {
                rms = Drain(_wav);
                if (_idle.Elapsed >= TimeSpan.FromSeconds(5))
                    throw new IOException("麦克风未返回音频，请检查设备连接和录音权限。");
                elapsed = (_wav.Length - Header) * 1000 / (Rate * 2);
            }
            catch (Exception ex)
            {
                error = ex.Message;
                Release();
            }
        }
        if (error != null) ErrorOccurred?.Invoke(error);
        else LevelUpdated?.Invoke(rms, elapsed);
    }

    private double Drain(MemoryStream wav)
    {
        double energy = 0;
        int samples = 0;
        while (true)
        {
            int count = SDL.GetAudioStreamData(_stream, _buffer, _buffer.Length);
            if (count < 0) throw DeviceError();
            if (count == 0) break;
            if (wav.Length + count > MaxBytes) throw new IOException("录音超过 16 MB，请缩短录音后重试。");
            wav.Write(_buffer, 0, count);
            _idle.Restart();
            for (int i = 0; i < count; i += 2)
            {
                double sample = BinaryPrimitives.ReadInt16LittleEndian(_buffer.AsSpan(i)) / 32768.0;
                energy += sample * sample;
                samples++;
            }
        }
        return samples == 0 ? 0 : Math.Sqrt(energy / samples);
    }

    public Task<(byte[]? WavBytes, string? Error)> StopAndReadWavAsync()
    {
        lock (_gate)
        {
            if (_wav == null) return Task.FromResult<(byte[]?, string?)>((null, "当前未处于录音状态。"));
            try
            {
                if (!SDL.PauseAudioStreamDevice(_stream) || !SDL.FlushAudioStream(_stream)) throw DeviceError();
                Drain(_wav);
                int length = (int)_wav.Length;
                if (length <= Header) throw new IOException("录音时间过短，未捕获到有效音频。");
                _wav.Position = 0;
                using var writer = new BinaryWriter(_wav, System.Text.Encoding.UTF8, leaveOpen: true);
                writer.Write("RIFF"u8);
                writer.Write(length - 8);
                writer.Write("WAVEfmt "u8);
                writer.Write(16);
                writer.Write((short)1);
                writer.Write((short)1);
                writer.Write(Rate);
                writer.Write(Rate * 2);
                writer.Write((short)2);
                writer.Write((short)16);
                writer.Write("data"u8);
                writer.Write(length - Header);
                return Task.FromResult<(byte[]?, string?)>((_wav.ToArray(), null));
            }
            catch (Exception ex) { return Task.FromResult<(byte[]?, string?)>((null, ex.Message)); }
            finally { Release(); }
        }
    }

    private void Release()
    {
        _timer?.Dispose();
        _timer = null;
        _idle.Reset();
        if (_stream != 0) SDL.DestroyAudioStream(_stream); // also closes its device
        _stream = 0;
        if (_initialized)
        {
            lock (AudioLifecycle) SDL.QuitSubSystem(SDL.InitFlags.Audio);
            _initialized = false;
        }
        Array.Clear(_buffer);
        if (_wav == null) return;
        _wav.GetBuffer().AsSpan(0, (int)_wav.Length).Clear();
        _wav.Dispose();
        _wav = null;
    }

    public void Cancel() { lock (_gate) Release(); }
    public void Dispose() { lock (_gate) { _disposed = true; Release(); } }
}
