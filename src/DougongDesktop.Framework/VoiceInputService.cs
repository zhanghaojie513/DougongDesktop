using System.Diagnostics;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DougongDesktop.Ipc;

namespace DougongDesktop.Framework;

/// <summary>
/// 语音输入后端服务（对齐 DSH <c>dsh-experimental-speech-to-text</c> + <c>sensevoice</c>）：
/// 支持三套可切换引擎：
/// <list type="bullet">
/// <item><c>apple-speech</c>：macOS 原生 <c>SFSpeechRecognizer</c>（零下载、开箱即用）</item>
/// <item><c>sensevoice-local</c>：DSH 同款本地 SenseVoiceSmall int8 ONNX + Silero VAD（按需从 HF/HF-Mirror 下载并校验 SHA-256）</item>
/// <item><c>cloud-whisper</c>：OpenAI 兼容 <c>/v1/audio/transcriptions</c> 端点</item>
/// </list>
/// </summary>
public sealed class VoiceInputService : IDisposable
{
    public const string ProviderAppleSpeech = "apple-speech";
    public const string ProviderSenseVoice = "sensevoice-local";
    public const string ProviderCloudWhisper = "cloud-whisper";

    public const int MinWavBytes = 46;
    public const int MaxWavBytes = 16 * 1024 * 1024;

    private static readonly UTF8Encoding Utf8NoBom = new(false);

    public sealed record PinnedAsset(string Name, string SubDir, string RelativeHfPath, long Bytes, string Sha256);

    /// <summary>与 DSH <c>dsh-experimental-speech-to-text-sensevoice/runtime/assets.json</c> 完全一致的固定校验清单。</summary>
    public static readonly IReadOnlyList<PinnedAsset> SenseVoicePinnedAssets =
    [
        new(
            Name: "model.int8.onnx",
            SubDir: "sensevoice-onnx",
            RelativeHfPath: "/csukuangfj/sherpa-onnx-sense-voice-zh-en-ja-ko-yue-2024-07-17/resolve/2365baeacb507f821a0c8120fcee3d484dba7a07/model.int8.onnx",
            Bytes: 239_233_841,
            Sha256: "c71f0ce00bec95b07744e116345e33d8cbbe08cef896382cf907bf4b51a2cd51"),
        new(
            Name: "tokens.txt",
            SubDir: "sensevoice-onnx",
            RelativeHfPath: "/csukuangfj/sherpa-onnx-sense-voice-zh-en-ja-ko-yue-2024-07-17/resolve/2365baeacb507f821a0c8120fcee3d484dba7a07/tokens.txt",
            Bytes: 315_894,
            Sha256: "f449eb28dc567533d7fa59be34e2abca8784f771850c78a47fb31a31429a1dc"),
        new(
            Name: "silero_vad.onnx",
            SubDir: "silero",
            RelativeHfPath: "/csukuangfj/vad/resolve/fba88cd2e921609e7675c3aaf51e0b9b295da4bc/silero_vad.onnx",
            Bytes: 1_807_522,
            Sha256: "a35ebf52fd3ce5f1469b2a36158dba761bc47b973ea3382b3186ca15b1f5af28"),
    ];

    public static readonly string[] DefaultModelOrigins =
    [
        "https://huggingface.co",
        "https://hf-mirror.com",
    ];

    public sealed record PersistedVoiceConfig
    {
        public string Provider { get; init; } = OperatingSystem.IsMacOS() ? ProviderAppleSpeech : ProviderCloudWhisper;
        public string Language { get; init; } = "auto";
        public string ModelOrigin { get; init; } = "auto";
        public string CloudEndpoint { get; init; } = "https://api.openai.com/v1/audio/transcriptions";
        public string CloudModel { get; init; } = "whisper-1";
        public string? CloudApiKey { get; init; }
    }

    private readonly string _dataRoot;
    private readonly string _configPath;
    private readonly IReadOnlyList<PinnedAsset> _assets;
    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private readonly object _sync = new();

    private PersistedVoiceConfig _config;
    private CancellationTokenSource? _prepareCts;
    private bool _preparing;
    private double _prepareProgress;
    private string? _prepareMessage;
    private string? _lastError;

    public VoiceInputService(
        string? dataRoot = null,
        HttpClient? httpClient = null,
        IReadOnlyList<PinnedAsset>? assetsOverride = null)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        _dataRoot = string.IsNullOrWhiteSpace(dataRoot)
            ? Path.Combine(home, ".dougong-desktop", "voice")
            : Path.GetFullPath(dataRoot);
        _configPath = Path.Combine(_dataRoot, "voice-input.json");
        _assets = assetsOverride ?? SenseVoicePinnedAssets;
        _ownsHttp = httpClient is null;
        _http = httpClient ?? new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        _config = LoadConfig();
    }

    public string DataRoot => _dataRoot;

    public PersistedVoiceConfig CurrentConfig
    {
        get { lock (_sync) return _config; }
    }

    public VoiceStatusEvent BuildStatusSnapshot(long sequence, string? requestId = null, string? errorOverride = null)
    {
        PersistedVoiceConfig cfg;
        bool preparing;
        double progress;
        string? msg;
        string? lastErr;
        lock (_sync)
        {
            cfg = _config;
            preparing = _preparing;
            progress = _prepareProgress;
            msg = _prepareMessage;
            lastErr = _lastError;
        }

        var (micPerm, speechPerm) = QueryMacPermissionsReadOnly();
        var senseVoiceCached = AreAllSenseVoiceAssetsVerified();
        var ready = cfg.Provider switch
        {
            ProviderAppleSpeech => OperatingSystem.IsMacOS() && EnsureMacHelperPath() is not null,
            ProviderSenseVoice => senseVoiceCached,
            ProviderCloudWhisper => !string.IsNullOrWhiteSpace(cfg.CloudEndpoint) && !string.IsNullOrWhiteSpace(cfg.CloudApiKey),
            _ => false,
        };

        return new VoiceStatusEvent
        {
            Sequence = sequence,
            RequestId = requestId,
            Provider = cfg.Provider,
            Language = cfg.Language,
            ModelOrigin = cfg.ModelOrigin,
            CloudEndpoint = cfg.CloudEndpoint,
            CloudModel = cfg.CloudModel,
            HasCloudApiKey = !string.IsNullOrWhiteSpace(cfg.CloudApiKey),
            Ready = ready,
            Preparing = preparing,
            PrepareProgress = progress,
            PrepareMessage = msg,
            MicPermission = micPerm,
            SpeechPermission = speechPerm,
            SenseVoiceModelsCached = senseVoiceCached,
            Error = errorOverride ?? lastErr,
        };
    }

    public VoiceStatusEvent UpdateConfig(UpdateVoiceConfigCommand cmd, long sequence)
    {
        lock (_sync)
        {
            var nextProvider = NormalizeProvider(cmd.Provider ?? _config.Provider);
            var nextLang = string.IsNullOrWhiteSpace(cmd.Language) ? _config.Language : cmd.Language.Trim().ToLowerInvariant();
            var nextOrigin = string.IsNullOrWhiteSpace(cmd.ModelOrigin) ? _config.ModelOrigin : cmd.ModelOrigin.Trim();
            var nextEndpoint = cmd.CloudEndpoint is not null ? cmd.CloudEndpoint.Trim() : _config.CloudEndpoint;
            var nextModel = cmd.CloudModel is not null ? cmd.CloudModel.Trim() : _config.CloudModel;
            var nextKey = cmd.CloudApiKey is not null
                ? (string.IsNullOrWhiteSpace(cmd.CloudApiKey) ? null : cmd.CloudApiKey.Trim())
                : _config.CloudApiKey;

            _config = new PersistedVoiceConfig
            {
                Provider = nextProvider,
                Language = nextLang,
                ModelOrigin = nextOrigin,
                CloudEndpoint = string.IsNullOrWhiteSpace(nextEndpoint) ? "https://api.openai.com/v1/audio/transcriptions" : nextEndpoint,
                CloudModel = string.IsNullOrWhiteSpace(nextModel) ? "whisper-1" : nextModel,
                CloudApiKey = nextKey,
            };
            _lastError = null;
            SaveConfig(_config);
        }

        return BuildStatusSnapshot(sequence, cmd.RequestId);
    }

    /// <summary>校验本地 SenseVoice 模型缓存完整性（仅检查文件大小与 SHA-256，不发起网络请求）。</summary>
    public bool AreAllSenseVoiceAssetsVerified()
    {
        foreach (var asset in _assets)
        {
            var path = AssetLocalPath(asset);
            if (!MatchesPinnedAsset(path, asset))
                return false;
        }
        return true;
    }

    /// <summary>按需下载并校验 SenseVoiceSmall ONNX + tokens + Silero VAD，支持取消与实时进度回调。</summary>
    public async Task<VoiceStatusEvent> PrepareSenseVoiceAsync(
        string? originOverride,
        Func<long> nextSequence,
        Func<VoiceStatusEvent, Task>? onProgress,
        string? requestId = null,
        CancellationToken outerCt = default)
    {
        CancellationTokenSource cts;
        lock (_sync)
        {
            if (_preparing)
                return BuildStatusSnapshot(nextSequence(), requestId, "语音模型正在准备中，请稍候。");

            cts = CancellationTokenSource.CreateLinkedTokenSource(outerCt);
            _prepareCts = cts;
            _preparing = true;
            _prepareProgress = 0;
            _prepareMessage = "正在检查本地语音模型缓存…";
            _lastError = null;
        }

        async Task EmitAsync(double progress, string message, string? err = null)
        {
            lock (_sync)
            {
                _prepareProgress = Math.Clamp(progress, 0, 1);
                _prepareMessage = message;
                if (err is not null) _lastError = err;
            }
            if (onProgress is not null)
                await onProgress(BuildStatusSnapshot(nextSequence(), requestId, err)).ConfigureAwait(false);
        }

        try
        {
            await EmitAsync(0.02, "正在校验已缓存的 SenseVoice 模型文件…").ConfigureAwait(false);
            var missing = _assets.Where(a => !MatchesPinnedAsset(AssetLocalPath(a), a)).ToList();
            if (missing.Count == 0)
            {
                lock (_sync) { _preparing = false; _prepareProgress = 1.0; _prepareMessage = "本地 SenseVoice 模型已就绪。"; }
                return BuildStatusSnapshot(nextSequence(), requestId);
            }

            var origins = ResolveCandidateOrigins(originOverride ?? CurrentConfig.ModelOrigin);
            var orderedOrigins = await ProbeFastestOriginsAsync(origins, missing[0].RelativeHfPath, cts.Token).ConfigureAwait(false);

            var totalBytes = Math.Max(1L, missing.Sum(a => a.Bytes));
            long completedBeforeCurrent = 0;

            for (var idx = 0; idx < missing.Count; idx++)
            {
                var asset = missing[idx];
                var targetPath = AssetLocalPath(asset);
                Directory.CreateDirectory(Path.GetDirectoryName(targetPath)!);
                Exception? lastEx = null;
                var downloaded = false;

                foreach (var origin in orderedOrigins)
                {
                    cts.Token.ThrowIfCancellationRequested();
                    var url = origin.TrimEnd('/') + asset.RelativeHfPath;
                    var partPath = targetPath + $".part-{Guid.NewGuid():N}";
                    try
                    {
                        await EmitAsync(
                            (double)completedBeforeCurrent / totalBytes,
                            $"正在从 {new Uri(origin).Host} 下载 {asset.Name} ({idx + 1}/{missing.Count})…").ConfigureAwait(false);

                        using var req = new HttpRequestMessage(HttpMethod.Get, url);
                        using var res = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
                        if (!res.IsSuccessStatusCode)
                            throw new HttpRequestException($"HTTP {(int)res.StatusCode}");

                        await using (var remote = await res.Content.ReadAsStreamAsync(cts.Token).ConfigureAwait(false))
                        await using (var local = File.Create(partPath))
                        using (var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
                        {
                            var buf = new byte[64 * 1024];
                            long fileRead = 0;
                            var lastReport = Environment.TickCount64;
                            while (true)
                            {
                                var n = await remote.ReadAsync(buf, cts.Token).ConfigureAwait(false);
                                if (n <= 0) break;
                                await local.WriteAsync(buf.AsMemory(0, n), cts.Token).ConfigureAwait(false);
                                hasher.AppendData(buf, 0, n);
                                fileRead += n;

                                var now = Environment.TickCount64;
                                if (now - lastReport >= 200)
                                {
                                    lastReport = now;
                                    var pct = (double)(completedBeforeCurrent + fileRead) / totalBytes;
                                    await EmitAsync(pct, $"正在下载 {asset.Name}：{fileRead / 1024d / 1024d:0.1} / {asset.Bytes / 1024d / 1024d:0.1} MB").ConfigureAwait(false);
                                }
                            }

                            if (fileRead != asset.Bytes)
                                throw new IOException($"文件大小不匹配：期望 {asset.Bytes} 字节，实际 {fileRead} 字节");

                            var actualSha = Convert.ToHexString(hasher.GetHashAndReset()).ToLowerInvariant();
                            if (!string.Equals(actualSha, asset.Sha256, StringComparison.OrdinalIgnoreCase))
                                throw new IOException($"SHA-256 校验失败：{asset.Name}");
                        }

                        File.Move(partPath, targetPath, overwrite: true);
                        completedBeforeCurrent += asset.Bytes;
                        downloaded = true;
                        break;
                    }
                    catch (OperationCanceledException)
                    {
                        try { if (File.Exists(partPath)) File.Delete(partPath); } catch { }
                        throw;
                    }
                    catch (Exception ex)
                    {
                        try { if (File.Exists(partPath)) File.Delete(partPath); } catch { }
                        lastEx = ex;
                    }
                }

                if (!downloaded)
                    throw new IOException($"下载 {asset.Name} 失败：{lastEx?.Message ?? "所有镜像源均不可用"}");
            }

            lock (_sync)
            {
                _preparing = false;
                _prepareProgress = 1.0;
                _prepareMessage = "本地 SenseVoice 模型已下载并校验通过。";
                _lastError = null;
            }
            return BuildStatusSnapshot(nextSequence(), requestId);
        }
        catch (OperationCanceledException)
        {
            lock (_sync)
            {
                _preparing = false;
                _prepareMessage = "已取消模型下载（已校验文件已保留）。";
            }
            return BuildStatusSnapshot(nextSequence(), requestId);
        }
        catch (Exception ex)
        {
            lock (_sync)
            {
                _preparing = false;
                _lastError = ex.Message;
                _prepareMessage = $"模型准备失败：{ex.Message}";
            }
            return BuildStatusSnapshot(nextSequence(), requestId, ex.Message);
        }
        finally
        {
            lock (_sync)
            {
                _prepareCts?.Dispose();
                _prepareCts = null;
            }
        }
    }

    public void CancelPrepare()
    {
        lock (_sync)
        {
            try { _prepareCts?.Cancel(); } catch { }
        }
    }

    /// <summary>校验 16-bit PCM WAV 录音头与字节范围（对齐 DSH 推理前严格输入校验）。</summary>
    public static string? ValidateWav(byte[]? wavBytes)
    {
        if (wavBytes is null || wavBytes.Length < MinWavBytes)
            return "录音数据过短或为空，请重新录制。";
        if (wavBytes.Length > MaxWavBytes)
            return $"录音体积超过上限（{MaxWavBytes / 1024 / 1024} MB）。";
        if (wavBytes[0] != (byte)'R' || wavBytes[1] != (byte)'I' || wavBytes[2] != (byte)'F' || wavBytes[3] != (byte)'F'
            || wavBytes[8] != (byte)'W' || wavBytes[9] != (byte)'A' || wavBytes[10] != (byte)'V' || wavBytes[11] != (byte)'E')
        {
            return "音频格式无效，仅支持标准 WAV（RIFF/WAVE）。";
        }
        return null;
    }

    /// <summary>把录音 WAV 转写为纯文本。</summary>
    public async Task<VoiceTranscribedEvent> TranscribeAsync(
        TranscribeVoiceCommand cmd,
        long sequence,
        CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        var cfg = CurrentConfig;
        var provider = NormalizeProvider(cmd.Provider ?? cfg.Provider);
        var lang = string.IsNullOrWhiteSpace(cmd.Language) ? cfg.Language : cmd.Language.Trim().ToLowerInvariant();

        byte[] wavBytes;
        try
        {
            wavBytes = Convert.FromBase64String(cmd.AudioBase64 ?? string.Empty);
        }
        catch
        {
            return Fail("音频 Base64 编码无效。");
        }

        if (ValidateWav(wavBytes) is { } wavError)
            return Fail(wavError);

        try
        {
            string text = provider switch
            {
                ProviderAppleSpeech => await TranscribeAppleSpeechAsync(wavBytes, lang, ct).ConfigureAwait(false),
                ProviderCloudWhisper => await TranscribeCloudWhisperAsync(wavBytes, lang, cfg, ct).ConfigureAwait(false),
                ProviderSenseVoice => await TranscribeSenseVoiceAsync(wavBytes, lang, ct).ConfigureAwait(false),
                _ => throw new InvalidOperationException($"不支持的语音识别引擎：{provider}"),
            };

            return new VoiceTranscribedEvent
            {
                Sequence = sequence,
                RequestId = cmd.RequestId,
                SessionId = cmd.SessionId,
                Text = text.Trim(),
                Provider = provider,
                Language = lang,
                DurationMs = sw.ElapsedMilliseconds,
            };
        }
        catch (OperationCanceledException)
        {
            return Fail("语音转写已取消。");
        }
        catch (Exception ex)
        {
            return Fail(ex.Message);
        }

        VoiceTranscribedEvent Fail(string error) => new()
        {
            Sequence = sequence,
            RequestId = cmd.RequestId,
            SessionId = cmd.SessionId,
            Provider = provider,
            Language = lang,
            DurationMs = sw.ElapsedMilliseconds,
            Error = error,
        };
    }

    private async Task<string> TranscribeAppleSpeechAsync(byte[] wavBytes, string language, CancellationToken ct)
    {
        if (!OperatingSystem.IsMacOS())
            throw new PlatformNotSupportedException("macOS 原生语音识别仅支持 macOS，请切换到云端 Whisper 或本地 SenseVoice。");

        var helper = EnsureMacHelperPath()
            ?? throw new InvalidOperationException("未找到或无法编译 macOS 语音辅助程序 dougong-voice-helper。");

        var tmpWav = Path.Combine(Path.GetTempPath(), $"dougong-stt-{Guid.NewGuid():N}.wav");
        try
        {
            await File.WriteAllBytesAsync(tmpWav, wavBytes, ct).ConfigureAwait(false);
            var psi = new ProcessStartInfo(helper)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            psi.ArgumentList.Add("transcribe");
            psi.ArgumentList.Add(tmpWav);
            psi.ArgumentList.Add(language);

            using var proc = Process.Start(psi)
                ?? throw new InvalidOperationException("无法启动 dougong-voice-helper。");
            var stdout = await proc.StandardOutput.ReadToEndAsync(ct).ConfigureAwait(false);
            var stderr = await proc.StandardError.ReadToEndAsync(ct).ConfigureAwait(false);
            await proc.WaitForExitAsync(ct).ConfigureAwait(false);

            var line = stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault();
            if (string.IsNullOrWhiteSpace(line))
                throw new InvalidOperationException(string.IsNullOrWhiteSpace(stderr) ? "macOS 语音识别未返回结果。" : stderr.Trim());

            using var doc = JsonDocument.Parse(line);
            if (!doc.RootElement.TryGetProperty("ok", out var okEl) || !okEl.GetBoolean())
            {
                var err = doc.RootElement.TryGetProperty("error", out var errEl) ? errEl.GetString() : "语音识别失败。";
                throw new InvalidOperationException(err ?? "语音识别失败。");
            }
            return doc.RootElement.TryGetProperty("text", out var txtEl) ? txtEl.GetString() ?? string.Empty : string.Empty;
        }
        finally
        {
            try { if (File.Exists(tmpWav)) File.Delete(tmpWav); } catch { }
        }
    }

    private async Task<string> TranscribeCloudWhisperAsync(
        byte[] wavBytes, string language, PersistedVoiceConfig cfg, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(cfg.CloudEndpoint))
            throw new InvalidOperationException("请先在「插件 → 语音输入」中配置云端 Whisper API 地址。");
        if (string.IsNullOrWhiteSpace(cfg.CloudApiKey))
            throw new InvalidOperationException("请先在「插件 → 语音输入」中配置云端 Whisper API Key。");

        using var form = new MultipartFormDataContent();
        var fileContent = new ByteArrayContent(wavBytes);
        fileContent.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
        form.Add(fileContent, "file", "recording.wav");
        form.Add(new StringContent(string.IsNullOrWhiteSpace(cfg.CloudModel) ? "whisper-1" : cfg.CloudModel), "model");
        if (!string.IsNullOrWhiteSpace(language) && !string.Equals(language, "auto", StringComparison.OrdinalIgnoreCase))
            form.Add(new StringContent(language), "language");

        using var req = new HttpRequestMessage(HttpMethod.Post, cfg.CloudEndpoint) { Content = form };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", cfg.CloudApiKey);

        using var res = await _http.SendAsync(req, ct).ConfigureAwait(false);
        var body = await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!res.IsSuccessStatusCode)
            throw new HttpRequestException($"云端语音转写返回 HTTP {(int)res.StatusCode}：{Truncate(body, 200)}");

        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("text", out var txtEl) && txtEl.ValueKind == JsonValueKind.String)
                return txtEl.GetString() ?? string.Empty;
        }
        catch { }
        return body.Trim();
    }

    private async Task<string> TranscribeSenseVoiceAsync(byte[] wavBytes, string language, CancellationToken ct)
    {
        if (!AreAllSenseVoiceAssetsVerified())
            throw new InvalidOperationException("本地 SenseVoice 模型尚未下载或校验未通过，请先在「插件 → 语音输入」点击「下载并准备模型」。");

        var sherpaModulePath = ResolveSherpaOnnxNodePath();
        if (sherpaModulePath is null)
            throw new InvalidOperationException("本机未检测到 sherpa-onnx-node 运行时，请在插件设置中改用「macOS 原生语音识别」或「云端 Whisper API」。");

        var modelPath = AssetLocalPath(_assets[0]);
        var tokensPath = AssetLocalPath(_assets[1]);
        var tmpWav = Path.Combine(Path.GetTempPath(), $"dougong-sv-{Guid.NewGuid():N}.wav");
        try
        {
            await File.WriteAllBytesAsync(tmpWav, wavBytes, ct).ConfigureAwait(false);
            var script = """
                import { createRequire } from "node:module";
                const require = createRequire(import.meta.url);
                const sherpa = require(process.env.DOUGONG_SHERPA_PATH);
                const wave = sherpa.readWave(process.env.DOUGONG_WAV_PATH);
                const recognizer = new sherpa.OfflineRecognizer({
                  featConfig: { sampleRate: 16000, featureDim: 80 },
                  modelConfig: {
                    senseVoice: {
                      model: process.env.DOUGONG_SV_MODEL,
                      language: process.env.DOUGONG_SV_LANG === "auto" ? "" : process.env.DOUGONG_SV_LANG,
                      useInverseTextNormalization: 1
                    },
                    tokens: process.env.DOUGONG_SV_TOKENS,
                    numThreads: 2,
                    provider: "cpu"
                  }
                });
                const stream = recognizer.createStream();
                stream.acceptWaveform({ sampleRate: wave.sampleRate, samples: wave.samples });
                recognizer.decode(stream);
                const res = recognizer.getResult(stream);
                console.log(JSON.stringify({ ok: true, text: (res?.text || "").trim() }));
                """;

            var psi = new ProcessStartInfo("node")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            psi.ArgumentList.Add("--input-type=module");
            psi.ArgumentList.Add("-e");
            psi.ArgumentList.Add(script);
            psi.Environment["DOUGONG_SHERPA_PATH"] = sherpaModulePath;
            psi.Environment["DOUGONG_WAV_PATH"] = tmpWav;
            psi.Environment["DOUGONG_SV_MODEL"] = modelPath;
            psi.Environment["DOUGONG_SV_TOKENS"] = tokensPath;
            psi.Environment["DOUGONG_SV_LANG"] = language;

            using var proc = Process.Start(psi)
                ?? throw new InvalidOperationException("无法启动 Node SenseVoice 推理进程。");
            var stdout = await proc.StandardOutput.ReadToEndAsync(ct).ConfigureAwait(false);
            var stderr = await proc.StandardError.ReadToEndAsync(ct).ConfigureAwait(false);
            await proc.WaitForExitAsync(ct).ConfigureAwait(false);

            var line = stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault();
            if (proc.ExitCode != 0 || string.IsNullOrWhiteSpace(line))
                throw new InvalidOperationException($"SenseVoice 推理失败：{Truncate(stderr, 240)}");

            using var doc = JsonDocument.Parse(line);
            return doc.RootElement.TryGetProperty("text", out var t) ? t.GetString() ?? string.Empty : string.Empty;
        }
        finally
        {
            try { if (File.Exists(tmpWav)) File.Delete(tmpWav); } catch { }
        }
    }

    private static string? ResolveSherpaOnnxNodePath()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string[] candidates =
        [
            Path.Combine(home, ".dougong-desktop", "dsh-profile", "node_modules", "sherpa-onnx-node"),
            "/Applications/DeepSeek Harness.app/Contents/Resources/app.asar.unpacked/dsh/node_modules/sherpa-onnx-node",
        ];
        return candidates.FirstOrDefault(Directory.Exists);
    }

    public static string? EnsureMacHelperPath()
    {
        if (!OperatingSystem.IsMacOS()) return null;
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var binPath = Path.Combine(home, ".dougong-desktop", "native", "dougong-voice-helper");

        var swiftSource = FindNativeSwiftSource("voice-macos", "main.swift");
        if (swiftSource is null)
            return File.Exists(binPath) ? binPath : null;

        var hashPath = binPath + ".sha256";
        var srcHash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(swiftSource))).ToLowerInvariant();
        if (File.Exists(binPath) && File.Exists(hashPath)
            && string.Equals(File.ReadAllText(hashPath).Trim(), srcHash, StringComparison.OrdinalIgnoreCase))
        {
            return binPath;
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(binPath)!);
            var psi = new ProcessStartInfo("/usr/bin/swiftc")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            psi.ArgumentList.Add("-O");
            psi.ArgumentList.Add(swiftSource);
            psi.ArgumentList.Add("-framework"); psi.ArgumentList.Add("Foundation");
            psi.ArgumentList.Add("-framework"); psi.ArgumentList.Add("AVFoundation");
            psi.ArgumentList.Add("-framework"); psi.ArgumentList.Add("Speech");
            psi.ArgumentList.Add("-o"); psi.ArgumentList.Add(binPath);

            using var proc = Process.Start(psi);
            if (proc is null) return File.Exists(binPath) ? binPath : null;
            proc.WaitForExit(30_000);
            if (proc.ExitCode == 0 && File.Exists(binPath))
            {
                File.WriteAllText(hashPath, srcHash, Utf8NoBom);
                return binPath;
            }
        }
        catch { }

        return File.Exists(binPath) ? binPath : null;
    }

    public static string? FindNativeSwiftSource(string folderName, string fileName)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; i < 8 && dir is not null; i++)
        {
            var candidate = Path.Combine(dir.FullName, "native", folderName, fileName);
            if (File.Exists(candidate)) return candidate;
            dir = dir.Parent;
        }
        var cwdCandidate = Path.Combine(Directory.GetCurrentDirectory(), "native", folderName, fileName);
        return File.Exists(cwdCandidate) ? cwdCandidate : null;
    }

    private static (string? Mic, string? Speech) QueryMacPermissionsReadOnly()
    {
        if (!OperatingSystem.IsMacOS()) return (null, null);
        var helper = EnsureMacHelperPath();
        if (helper is null) return (null, null);
        try
        {
            var psi = new ProcessStartInfo(helper)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            psi.ArgumentList.Add("status");
            using var proc = Process.Start(psi);
            if (proc is null) return (null, null);
            var stdout = proc.StandardOutput.ReadToEnd();
            proc.WaitForExit(2000);
            var line = stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault();
            if (string.IsNullOrWhiteSpace(line)) return (null, null);
            using var doc = JsonDocument.Parse(line);
            var mic = doc.RootElement.TryGetProperty("micPermission", out var m) ? m.GetString() : null;
            var speech = doc.RootElement.TryGetProperty("speechPermission", out var s) ? s.GetString() : null;
            return (mic, speech);
        }
        catch
        {
            return (null, null);
        }
    }

    private string AssetLocalPath(PinnedAsset asset) =>
        Path.Combine(_dataRoot, "models", asset.SubDir, asset.Name);

    private static bool MatchesPinnedAsset(string path, PinnedAsset asset)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length != asset.Bytes) return false;
            using var fs = File.OpenRead(path);
            var actual = Convert.ToHexString(SHA256.HashData(fs)).ToLowerInvariant();
            return string.Equals(actual, asset.Sha256, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static string[] ResolveCandidateOrigins(string? originSetting)
    {
        if (string.IsNullOrWhiteSpace(originSetting)
            || string.Equals(originSetting, "auto", StringComparison.OrdinalIgnoreCase))
        {
            return DefaultModelOrigins;
        }
        return [originSetting.Trim().TrimEnd('/')];
    }

    private async Task<string[]> ProbeFastestOriginsAsync(string[] origins, string sampleRelPath, CancellationToken ct)
    {
        if (origins.Length <= 1) return origins;

        using var probeCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        probeCts.CancelAfter(TimeSpan.FromSeconds(3));
        var tasks = origins.Select(async origin =>
        {
            var sw = Stopwatch.StartNew();
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Head, origin.TrimEnd('/') + sampleRelPath);
                using var res = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, probeCts.Token).ConfigureAwait(false);
                return (Origin: origin, Ok: res.IsSuccessStatusCode, Ms: sw.ElapsedMilliseconds);
            }
            catch
            {
                return (Origin: origin, Ok: false, Ms: long.MaxValue);
            }
        }).ToArray();

        var results = await Task.WhenAll(tasks).ConfigureAwait(false);
        return results
            .OrderByDescending(r => r.Ok)
            .ThenBy(r => r.Ms)
            .Select(r => r.Origin)
            .ToArray();
    }

    public static string NormalizeProvider(string? provider) =>
        (provider ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            ProviderAppleSpeech or "apple" or "macos" => ProviderAppleSpeech,
            ProviderSenseVoice or "sensevoice" or "local" => ProviderSenseVoice,
            ProviderCloudWhisper or "whisper" or "cloud" => ProviderCloudWhisper,
            _ => OperatingSystem.IsMacOS() ? ProviderAppleSpeech : ProviderCloudWhisper,
        };

    private PersistedVoiceConfig LoadConfig()
    {
        try
        {
            if (File.Exists(_configPath))
            {
                var json = File.ReadAllText(_configPath, Utf8NoBom);
                var parsed = JsonSerializer.Deserialize<PersistedVoiceConfig>(json, DesktopProtocol.Json);
                if (parsed is not null)
                    return parsed with { Provider = NormalizeProvider(parsed.Provider) };
            }
        }
        catch { }
        return new PersistedVoiceConfig();
    }

    private void SaveConfig(PersistedVoiceConfig cfg)
    {
        Directory.CreateDirectory(_dataRoot);
        var json = JsonSerializer.Serialize(cfg, new JsonSerializerOptions(DesktopProtocol.Json) { WriteIndented = true });
        File.WriteAllText(_configPath, json, Utf8NoBom);
    }

    private static string Truncate(string? text, int max) =>
        string.IsNullOrWhiteSpace(text) ? string.Empty : (text.Length <= max ? text.Trim() : text[..max].Trim() + "…");

    public void Dispose()
    {
        CancelPrepare();
        if (_ownsHttp) _http.Dispose();
    }
}
