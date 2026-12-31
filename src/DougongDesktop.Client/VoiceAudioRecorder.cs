using System.Diagnostics;
using System.Text.Json;

namespace DougongDesktop.App.Platform;

public interface IVoiceRecorder : IDisposable
{
    event Action<double, long>? LevelUpdated;
    event Action<string>? ErrorOccurred;
    Task<string?> StartAsync();
    Task<(byte[]? WavBytes, string? Error)> StopAndReadWavAsync();
    void Cancel();
}

internal interface IRecordingDevice : IVoiceRecorder
{
    bool IsRecording { get; }
}

public sealed class VoiceAudioRecorder : IVoiceRecorder
{
    private readonly IRecordingDevice _device = OperatingSystem.IsWindows() || OperatingSystem.IsLinux()
        ? new SdlVoiceRecorder() : new MacVoiceRecorder();

    public bool IsRecording => _device.IsRecording;
    public event Action<double, long>? LevelUpdated
    {
        add => _device.LevelUpdated += value;
        remove => _device.LevelUpdated -= value;
    }
    public event Action<string>? ErrorOccurred
    {
        add => _device.ErrorOccurred += value;
        remove => _device.ErrorOccurred -= value;
    }

    public Task<string?> StartAsync() => _device.StartAsync();
    public Task<(byte[]? WavBytes, string? Error)> StopAndReadWavAsync() => _device.StopAndReadWavAsync();
    public void Cancel() => _device.Cancel();
    public void Dispose() => _device.Dispose();
}

/// <summary>
/// 桌面端原生录音适配器：优先使用随包编译的 macOS Swift <c>dougong-voice-helper</c>（AVAudioEngine，输出实时电平与 16kHz PCM WAV），
/// 若未命中则回退本机 <c>rec</c>（SoX）。
/// </summary>
internal sealed class MacVoiceRecorder : IRecordingDevice
{
    private readonly object _sync = new();
    private Process? _process;
    private string? _wavPath;
    private bool _usingSwiftHelper;
    private Stopwatch? _stopwatch;
    private CancellationTokenSource? _readCts;

    public bool IsRecording
    {
        get { lock (_sync) return _process is { HasExited: false }; }
    }

    public event Action<double, long>? LevelUpdated;
    public event Action<string>? ErrorOccurred;

    public Task<string?> StartAsync()
    {
        lock (_sync)
        {
            if (_process is { HasExited: false })
                return Task.FromResult<string?>("当前正在录音中。");

            var wavPath = Path.Combine(Path.GetTempPath(), $"dougong-rec-{Guid.NewGuid():N}.wav");
            var helperPath = FindSwiftVoiceHelper();

            ProcessStartInfo psi;
            bool usingSwift;
            if (helperPath is not null)
            {
                psi = new ProcessStartInfo(helperPath)
                {
                    UseShellExecute = false,
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                };
                psi.ArgumentList.Add("record");
                psi.ArgumentList.Add(wavPath);
                usingSwift = true;
            }
            else if (OperatingSystem.IsMacOS() && File.Exists("/opt/homebrew/bin/rec"))
            {
                psi = new ProcessStartInfo("/opt/homebrew/bin/rec")
                {
                    UseShellExecute = false,
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                };
                psi.ArgumentList.Add("-q");
                psi.ArgumentList.Add("-r"); psi.ArgumentList.Add("16000");
                psi.ArgumentList.Add("-c"); psi.ArgumentList.Add("1");
                psi.ArgumentList.Add("-b"); psi.ArgumentList.Add("16");
                psi.ArgumentList.Add(wavPath);
                usingSwift = false;
            }
            else
            {
                return Task.FromResult<string?>("未找到可用的录音组件（dougong-voice-helper 或 SoX rec）。");
            }

            try
            {
                var proc = Process.Start(psi);
                if (proc is null)
                    return Task.FromResult<string?>("启动录音进程失败。");

                _process = proc;
                _wavPath = wavPath;
                _usingSwiftHelper = usingSwift;
                _stopwatch = Stopwatch.StartNew();
                _readCts = new CancellationTokenSource();
                var token = _readCts.Token;

                if (usingSwift)
                {
                    _ = Task.Run(async () => await ReadSwiftOutputLoopAsync(proc, token).ConfigureAwait(false), CancellationToken.None);
                }
                else
                {
                    _ = Task.Run(async () =>
                    {
                        while (!token.IsCancellationRequested && !proc.HasExited)
                        {
                            var ms = _stopwatch?.ElapsedMilliseconds ?? 0;
                            LevelUpdated?.Invoke(0.35, ms);
                            try { await Task.Delay(120, token).ConfigureAwait(false); } catch { break; }
                        }
                    }, CancellationToken.None);
                }

                return Task.FromResult<string?>(null);
            }
            catch (Exception ex)
            {
                CleanupFilesLocked();
                return Task.FromResult<string?>($"无法启动麦克风录音：{ex.Message}");
            }
        }
    }

    public async Task<(byte[]? WavBytes, string? Error)> StopAndReadWavAsync()
    {
        Process? proc;
        string? wavPath;
        bool usingSwift;
        CancellationTokenSource? readCts;

        lock (_sync)
        {
            proc = _process;
            wavPath = _wavPath;
            usingSwift = _usingSwiftHelper;
            readCts = _readCts;
            _process = null;
            _wavPath = null;
            _readCts = null;
            _stopwatch?.Stop();
        }

        if (proc is null || string.IsNullOrWhiteSpace(wavPath))
            return (null, "当前未处于录音状态。");

        try
        {
            if (!proc.HasExited)
            {
                if (usingSwift)
                {
                    try
                    {
                        await proc.StandardInput.WriteLineAsync("stop").ConfigureAwait(false);
                        await proc.StandardInput.FlushAsync().ConfigureAwait(false);
                    }
                    catch { }
                }
                else
                {
                    try { proc.Kill(entireProcessTree: false); } catch { }
                }

                using var waitCts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                try { await proc.WaitForExitAsync(waitCts.Token).ConfigureAwait(false); }
                catch
                {
                    try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
                }
            }

            readCts?.Cancel();
            readCts?.Dispose();
            proc.Dispose();

            if (!File.Exists(wavPath))
                return (null, "录音文件未生成，请检查麦克风权限后重试。");

            if (new FileInfo(wavPath).Length > 16 * 1024 * 1024)
                return (null, "录音超过 16 MB，请缩短录音后重试。");
            var bytes = await File.ReadAllBytesAsync(wavPath).ConfigureAwait(false);
            if (bytes.Length < 46)
                return (null, "录音时间过短，未捕获到有效音频。");
            return (bytes, null);
        }
        catch (Exception ex)
        {
            return (null, $"读取录音文件失败：{ex.Message}");
        }
        finally
        {
            try { if (File.Exists(wavPath)) File.Delete(wavPath); } catch { }
        }
    }

    public void Cancel()
    {
        lock (_sync)
        {
            try { _readCts?.Cancel(); } catch { }
            _readCts?.Dispose();
            _readCts = null;
            try
            {
                if (_process is { HasExited: false } p)
                    p.Kill(entireProcessTree: true);
            }
            catch { }
            try { _process?.Dispose(); } catch { }
            _process = null;
            _stopwatch?.Stop();
            CleanupFilesLocked();
        }
    }

    private async Task ReadSwiftOutputLoopAsync(Process proc, CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var line = await proc.StandardOutput.ReadLineAsync(ct).ConfigureAwait(false);
                if (line is null) break;
                var trimmed = line.Trim();
                if (!trimmed.StartsWith('{')) continue;

                try
                {
                    using var doc = JsonDocument.Parse(trimmed);
                    var type = doc.RootElement.TryGetProperty("type", out var t) ? t.GetString() : null;
                    if (type == "level")
                    {
                        var rms = doc.RootElement.TryGetProperty("rms", out var r) && r.TryGetDouble(out var rv) ? rv : 0.1;
                        var ms = doc.RootElement.TryGetProperty("elapsedMs", out var e) && e.TryGetInt64(out var ev) ? ev : 0;
                        LevelUpdated?.Invoke(rms, ms);
                    }
                    else if (type == "error")
                    {
                        var err = doc.RootElement.TryGetProperty("error", out var er) ? er.GetString() : "录音失败。";
                        ErrorOccurred?.Invoke(err ?? "录音失败。");
                    }
                }
                catch { }
            }
        }
        catch { }
    }

    private static string? FindSwiftVoiceHelper()
    {
        if (!OperatingSystem.IsMacOS()) return null;
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var path = Path.Combine(home, ".dougong-desktop", "native", "dougong-voice-helper");
        return File.Exists(path) ? path : null;
    }

    private void CleanupFilesLocked()
    {
        if (!string.IsNullOrWhiteSpace(_wavPath))
        {
            try { if (File.Exists(_wavPath)) File.Delete(_wavPath); } catch { }
            _wavPath = null;
        }
    }

    public void Dispose() => Cancel();
}
