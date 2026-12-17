using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Dougong.Agent;
using Dougong.Evolution;

namespace DougongDesktop.Framework;

/// <summary>One local monitor per AgentHost. Transport health does not grade the user's task.</summary>
public sealed class DesktopHarnessMonitor : IHarnessLiveObservationSink, IAsyncDisposable
{
    private readonly string _root;
    private readonly Dictionary<string, ChatEvolution> _services = new();
    private ChatEvolution SelectService(EngineOptions options, bool json = false, bool edit = false)
    {
        var effort = BuiltInPluginsConfigStore.Current.ReasoningEffort;
        var key = ChatEvolution.Identity(options, effort);
        if (edit) key = ChatEvolution.EditIdentity(key) ?? throw new InvalidOperationException();
        if (json) key = ChatEvolution.JsonIdentity(key);
        lock (_services)
        {
            if (!_services.TryGetValue(key, out var service))
                _services[key] = service = new ChatEvolution(Path.Combine(_root, "service", key), key, options, effort, json, edit);
            return service;
        }
    }

    private readonly Dictionary<string, ChatQuality> _quality = new();
    internal IAgentRuntime WithQuality(IAgentRuntime runtime, Microsoft.Extensions.AI.IChatClient client, IAgentStore store, EngineOptions options, HarnessLiveCapture capture)
    {
        if (Environment.GetEnvironmentVariable("DOUGONG_CHAT_QUALITY") == "0") return ChatEvolution.Wrap(runtime, client, store, null, null);
        ChatQuality Select(bool text)
        {
            var key = Key(JsonSerializer.Serialize(new { text, options.Model, options.BaseUrl, options.Protocol, options.MessagesPath, options.ContextWindowTokens, options.MaxOutputTokens, BuiltInPluginsConfigStore.Current.ReasoningEffort }));
            lock (_quality)
            {
                if (!_quality.TryGetValue(key, out var quality))
                    _quality[key] = quality = new ChatQuality(Path.Combine(_root, "quality", key), options.Protocol, text);
                return quality;
            }
        }
        return ChatEvolution.Wrap(ChatQuality.Wrap(Select, runtime, client, store), client, store, () => SelectService(options), capture,
            ChatEvolution.JsonEnabled ? () => SelectService(options, true) : null,
            ChatEvolution.EditIdentity("") != null ? () => SelectService(options, edit:true) : null);
    }
    private readonly FileHarnessLiveObservationSink _sink;
    private readonly Channel<string> _updates = Channel.CreateUnbounded<string>(
        new UnboundedChannelOptions { SingleReader = true });
    private readonly Task _worker;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly HashSet<string> _seen = new();
    private readonly List<Point> _recent = new();
    private long _requests;
    private readonly Dictionary<string, int> _verdicts = new();
    private readonly Dictionary<string, int> _followUps = new();
    private int _toolFailures = 0, _retries = 0, _unmetered = 0;
#if DOUGONG_DAILY_FEEDBACK
    private static bool DailyEnabled => Environment.GetEnvironmentVariable("DOUGONG_CHAT_QUALITY") != "0";
#else
    private static bool DailyEnabled => false;
#endif
    private int _cancelled;
    private sealed record Point(DateTime Time, bool Failed, bool Truncated);
    private int _damaged;
    private int _recovered;

    private DesktopHarnessMonitor(string directory)
    {
        _root = directory;
        _sink = new(directory);
        _worker = Task.Run(RunAsync);
    }

    public static DesktopHarnessMonitor? Start(EngineOptions options)
    {
        if (Environment.GetEnvironmentVariable("DOUGONG_HARNESS_CAPTURE") is "0" or "false") return null;
        try
        {
            var root = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(Path.TrimEndingDirectorySeparator(options.SessionDirectory)))!,
                "auto-harness");
            var monitor = new DesktopHarnessMonitor(root);
            if (Environment.GetEnvironmentVariable("DOUGONG_CHAT_QUALITY") != "0" && !string.IsNullOrWhiteSpace(options.ApiKey) &&
                File.Exists(Path.Combine(root, "service", ChatEvolution.Identity(options, BuiltInPluginsConfigStore.Current.ReasoningEffort), "contract.json")))
                monitor.SelectService(options);
            if (ChatEvolution.JsonEnabled && !string.IsNullOrWhiteSpace(options.ApiKey) &&
                File.Exists(Path.Combine(root, "service", ChatEvolution.JsonIdentity(ChatEvolution.Identity(options, BuiltInPluginsConfigStore.Current.ReasoningEffort)), "contract.json")))
                monitor.SelectService(options, true);
            if (!string.IsNullOrWhiteSpace(options.ApiKey) &&
                ChatEvolution.EditIdentity(ChatEvolution.Identity(options, BuiltInPluginsConfigStore.Current.ReasoningEffort)) is { } editKey &&
                File.Exists(Path.Combine(root, "service", editKey, "contract.json")))
                monitor.SelectService(options,edit:true);
            return monitor;
        }
        catch (Exception ex) { Warn(ex.GetType().Name); return null; }
    }

    private static void Warn(string detail) => Console.Error.WriteLine("[auto-harness] " + detail);
    private static string Hash(byte[] data) => Convert.ToHexString(SHA256.HashData(data));
    private static string Key(string text) => Hash(Encoding.UTF8.GetBytes(text));

    internal HarnessLiveCapture Capture(EngineOptions options) => new(this,
        Key(JsonSerializer.Serialize(new { options.Model, options.Protocol, options.ContextWindowTokens, options.BaseUrl })),
        TimeSpan.Zero, Warn)
#if DOUGONG_DAILY_FEEDBACK
        { EvaluateDailyTasks = DailyEnabled }
#endif
        ;

    public async Task RecordAsync(HarnessLiveObservation observation, CancellationToken cancellationToken)
    {
        // Only opaque identities, stream digests, outcomes, counts and timings leave the turn.
        var row = observation with
        {
            SessionId = Key(observation.SessionId),
            TurnId = Key(observation.TurnId),
            ModelRequests = observation.ModelRequests.Select(r => r with
            {
                ModelId = r.ModelId is null ? null : Key(r.ModelId),
                Protocol = null,
                FinishReason = r.FinishReason is "stop" or "length" or "tool_calls" or null ? r.FinishReason : "other"
            }).ToArray()
        };
        await _sink.RecordAsync(row, cancellationToken).ConfigureAwait(false);
        _updates.Writer.TryWrite(row.Id);
    }

    private static void Publish(string path, byte[] data, bool overwrite = false)
    {
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temp, data);
            File.Move(temp, path, overwrite);
        }
        finally { File.Delete(temp); }
    }

    private string Primary(string id) => Path.Combine(_root, "observations", id + ".json");
    private string Copies => Path.Combine(_root, "backups");

    private void Observe(string id, string? backup = null)
    {
        if (_seen.Contains(id) || !Guid.TryParseExact(id, "N", out _)) return;
        try
        {
            var primary = Primary(id);
            var bytes = File.ReadAllBytes(backup ?? primary);
            var target = Path.Combine(Copies, id + "." + Hash(bytes) + ".json");
            if (backup != null && backup != target) throw new InvalidDataException("Backup digest mismatch");
            var observation = JsonSerializer.Deserialize<HarnessLiveObservation>(bytes, Json);
            if (observation?.Id != id || observation.ModelRequests == null) throw new InvalidDataException();
            if (backup == null && !File.Exists(target)) Publish(target, bytes);
            if (!File.ReadAllBytes(target).AsSpan().SequenceEqual(bytes)) throw new InvalidDataException();
            if (backup != null && !File.Exists(primary))
            {
                Publish(primary, bytes);
                _recovered++;
            }
            if (backup != null && !File.ReadAllBytes(primary).AsSpan().SequenceEqual(bytes))
                throw new InvalidDataException("Observation differs from backup");
            var point = new Point(File.GetLastWriteTimeUtc(target),
                !observation.EnumerationCompleted || observation.NativeOutcome != AgentRunOutcome.Completed,
                observation.ModelRequests.Any(r => r.FinishReason == "length"));
            _seen.Add(id);
            _requests += observation.ModelRequests.Count;
            if (observation.Cancelled || observation.NativeOutcome == AgentRunOutcome.Cancelled)
            {
                _cancelled++;
                return;
            }
#if DOUGONG_DAILY_FEEDBACK
            if (observation.Daily is { } d)
            {
                _verdicts[d.Verdict] = _verdicts.GetValueOrDefault(d.Verdict) + 1;
                if (d.FollowUp != "none") _followUps[d.FollowUp] = _followUps.GetValueOrDefault(d.FollowUp) + 1;
                _toolFailures += d.ToolFailures;
                _retries += d.Retries;
                if (observation.ModelRequests.Count > 0 && !d.UsageComplete) _unmetered++;
            }
#endif
            _recent.Add(point);
            _recent.Sort((a, b) => b.Time.CompareTo(a.Time));
            if (_recent.Count > 10) _recent.RemoveAt(10);
        }
        catch (Exception ex) { _damaged++; Warn(ex.GetType().Name); }
    }

    private void Heartbeat(string state)
    {
        var failures = _recent.Count(p => p.Failed);
        Publish(Path.Combine(_root, "status.json"), JsonSerializer.SerializeToUtf8Bytes(new
        {
            state,
            at = DateTimeOffset.UtcNow,
            process = Environment.ProcessId,
            turns = _seen.Count,
            requests = _requests,
            cancelled = _cancelled,
            daily = new { enabled = DailyEnabled, verdicts = _verdicts, followUps = _followUps,
                toolFailures = _toolFailures, retries = _retries, missingUsage = _unmetered, replay = ChatEvolution.JsonEnabled,
                editReplay = ChatEvolution.EditIdentity("") != null },
            recentTurns = _recent.Count,
            recentFailures = failures,
            recentTruncations = _recent.Count(p => p.Truncated),
            healthAlert = _recent.Count == 10 && failures >= 3,
            recovered = _recovered,
            damaged = _damaged,
            automaticPromotion = Environment.GetEnvironmentVariable("DOUGONG_CHAT_QUALITY") != "0",
            promotionScope = new[] { "chat-statistics", "chat-word-count", "changelog" }
                .Concat(ChatEvolution.JsonEnabled ? ["daily-json"] : Array.Empty<string>())
                .Concat(ChatEvolution.EditIdentity("") != null ? [ChatEvolution.EditScope] : Array.Empty<string>())
        }), true);
    }

    private async Task RunAsync()
    {
        try
        {
            Directory.CreateDirectory(Path.Combine(_root, "observations"));
            Directory.CreateDirectory(Copies);
            var backed = new HashSet<string>();
            foreach (var path in Directory.EnumerateFiles(Copies, "*.json"))
            {
                var id = Path.GetFileName(path).Split('.')[0];
                backed.Add(id);
                Observe(id, path);
            }
            foreach (var path in Directory.EnumerateFiles(Path.Combine(_root, "observations"), "*.json"))
            {
                var id = Path.GetFileNameWithoutExtension(path);
                if (!backed.Contains(id)) Observe(id);
            }
            var reader = _updates.Reader;
            var ready = reader.WaitToReadAsync().AsTask();
            while (true)
            {
                try { Heartbeat("monitoring"); }
                catch (IOException ex) { Warn(ex.GetType().Name); }
                if (await Task.WhenAny(ready, Task.Delay(TimeSpan.FromSeconds(30))) != ready) continue;
                if (!await ready) break;
                while (reader.TryRead(out var id)) Observe(id);
                ready = reader.WaitToReadAsync().AsTask();
            }
            Heartbeat("stopped");
        }
        catch (Exception ex) { _updates.Writer.TryComplete(); Warn(ex.GetType().Name); }
    }

    public async ValueTask DisposeAsync()
    {
        ChatEvolution[] services;
        lock (_services) services = _services.Values.ToArray();
        foreach (var service in services) await service.DisposeAsync();
        ChatQuality[] workers;
        lock (_quality) workers = _quality.Values.ToArray();
        foreach (var worker in workers) await worker.DisposeAsync();
        _updates.Writer.TryComplete();
        await _worker.ConfigureAwait(false);
    }
}
