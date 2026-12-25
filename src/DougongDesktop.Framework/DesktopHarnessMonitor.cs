using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using Dougong.Agent;
using Dougong.Evolution;

namespace DougongDesktop.Framework;

/// <summary>One local monitor per AgentHost. Transport health does not grade the user's task.</summary>
public sealed class DesktopHarnessMonitor : IHarnessLiveObservationSink, IAsyncDisposable
{
    private const string IntakePolicyId = "desktop-evidence-v1";
    private const string IntakeSignal = "__intake__";
    private readonly string _root;
    private readonly string _sessionDirectory;
    private readonly string _intakeRoot;
    private readonly AutoHarnessOrchestrator _orchestrator;
    private readonly SemaphoreSlim _intakeGate = new(1, 1);
    private readonly ConcurrentDictionary<string, WeakReference<IAgentStore>> _liveStores = new(StringComparer.Ordinal);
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
        _liveStores[store.SessionId] = new WeakReference<IAgentStore>(store);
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
    private static readonly JsonSerializerOptions IndentedJson = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private static readonly Regex CategoryPrefix = new(@"\A\[([a-z0-9-]+)\]\s*(.*)\z", RegexOptions.Singleline | RegexOptions.CultureInvariant);
    private readonly HashSet<string> _seen = new();
    private readonly List<Point> _recent = new();
    private long _requests;
    private readonly Dictionary<string, int> _verdicts = new();
    private readonly Dictionary<string, int> _followUps = new();
    private int _toolFailures = 0, _retries = 0, _unmetered = 0;
    private static bool DailyEnabled => Environment.GetEnvironmentVariable("DOUGONG_CHAT_QUALITY") != "0";
    private int _cancelled;
    private sealed record Point(DateTime Time, bool Failed, bool Truncated);
    private int _damaged;
    private int _recovered;
    private AutoHarnessRunStats? _intakeStats;
    private int _draftTasks;
    private int _dispatchedClusters;

    private DesktopHarnessMonitor(string directory, string sessionDirectory)
    {
        _root = directory;
        _sessionDirectory = Path.GetFullPath(sessionDirectory);
        _intakeRoot = Path.Combine(directory, "intake");
        _orchestrator = new AutoHarnessOrchestrator(
            directory,
            new EvidenceHarnessDiagnoser(),
            applicationHandler: StageApplicationClusterAsync,
            sdkHandler: StageSdkClusterAsync);
        _sink = new(directory);
        _worker = Task.Run(RunAsync);
    }

    /// <summary>
    /// Host policy gate for activating any validated bundle (including <c>agent-plugin.v1</c> extensions).
    /// Fails closed unless an explicit host approval callback approves the proposal with a non-empty reason.
    /// </summary>
    public static HarnessHostActivationGate CreateActivationGate(
        HarnessBundleStore store,
        Func<HarnessActivationProposal, CancellationToken, Task<HarnessActivationDecision>>? confirm = null) =>
        new(store, confirm ?? ((_, _) => Task.FromResult(
            new HarnessActivationDecision(false, "Host activation approval callback not configured."))));

    public static DesktopHarnessMonitor? Start(EngineOptions options)
    {
        if (Environment.GetEnvironmentVariable("DOUGONG_HARNESS_CAPTURE") is "0" or "false") return null;
        try
        {
            var sessionDirectory = Path.GetFullPath(Path.TrimEndingDirectorySeparator(options.SessionDirectory));
            var root = Path.Combine(Path.GetDirectoryName(sessionDirectory)!, "auto-harness");
            var monitor = new DesktopHarnessMonitor(root, sessionDirectory);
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
        { EvaluateDailyTasks = DailyEnabled };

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
            if (observation.Daily is { } d)
            {
                _verdicts[d.Verdict] = _verdicts.GetValueOrDefault(d.Verdict) + 1;
                if (d.FollowUp != "none") _followUps[d.FollowUp] = _followUps.GetValueOrDefault(d.FollowUp) + 1;
                _toolFailures += d.ToolFailures;
                _retries += d.Retries;
                if (observation.ModelRequests.Count > 0 && !d.UsageComplete) _unmetered++;
            }
            _recent.Add(point);
            _recent.Sort((a, b) => b.Time.CompareTo(a.Time));
            if (_recent.Count > 10) _recent.RemoveAt(10);
        }
        catch (Exception ex) { _damaged++; Warn(ex.GetType().Name); }
    }

    /// <summary>
    /// Persist user feedback to the SDK sidecar (<c>.feedback</c>, never inside the session log)
    /// and schedule a local, zero-model-cost evidence intake &amp; cross-session aggregation pass.
    /// </summary>
    public async Task RecordFeedbackAsync(
        string? sessionId,
        string itemId,
        DougongDesktop.Ipc.FeedbackRating rating,
        string? reason,
        SessionRuntime? liveRuntime = null,
        CancellationToken ct = default)
    {
        if (!DailyEnabled || string.IsNullOrWhiteSpace(sessionId)) return;
        try
        {
            var jsonlPath = SessionIndexStore.JsonlPath(_sessionDirectory, sessionId);
            if (!File.Exists(jsonlPath)) return;
            var records = await SnapshotSessionRecordsAsync(sessionId, jsonlPath, liveRuntime, ct).ConfigureAwait(false);
            var sequence = ResolveFeedbackSequence(records, itemId);
            if (sequence <= 0) return;

            using var store = new JsonlMessageFeedbackStore(JsonlMessageFeedbackStore.PathFor(jsonlPath));
            var listed = await store.ListAsync(ct).ConfigureAwait(false);
            var existing = listed.Items.FirstOrDefault(i => i.RecordSequence == sequence);

            if (rating == DougongDesktop.Ipc.FeedbackRating.None)
            {
                if (existing is not null)
                    await store.DeleteAsync(new MessageFeedbackDelete(sequence, existing.Version), ct).ConfigureAwait(false);
                return;
            }

            var (category, note) = ParseFeedbackReason(reason);
            var sdkRating = rating == DougongDesktop.Ipc.FeedbackRating.Up
                ? Dougong.Agent.FeedbackRating.Positive
                : Dougong.Agent.FeedbackRating.Negative;
            await store.PutAsync(new MessageFeedbackPut(sequence, sdkRating, note, category, existing?.Version), ct)
                .ConfigureAwait(false);

            if (sdkRating == Dougong.Agent.FeedbackRating.Negative)
                _updates.Writer.TryWrite(IntakeSignal);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            Warn("intake-feedback: " + ex.GetType().Name);
        }
    }

    /// <summary>
    /// Run one local Auto Harness intake + cross-session clustering + redacted draft task pass.
    /// Produces review artifacts only; never invokes models or activates versions.
    /// </summary>
    public async Task<AutoHarnessScheduleResult?> RunIntakePassAsync(CancellationToken ct = default)
    {
        if (!DailyEnabled || !Directory.Exists(_sessionDirectory)) return null;
        await _intakeGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var sources = new List<AutoHarnessSessionSource>();
            var feedbackStores = new List<JsonlMessageFeedbackStore>();
            try
            {
                foreach (var feedbackPath in Directory.EnumerateFiles(_sessionDirectory, "*" + JsonlMessageFeedbackStore.Suffix)
                    .OrderBy(p => p, StringComparer.Ordinal))
                {
                    if (sources.Count >= 128) break;
                    var jsonlPath = feedbackPath[..^JsonlMessageFeedbackStore.Suffix.Length];
                    if (!jsonlPath.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase) || !File.Exists(jsonlPath))
                        continue;
                    var sessionId = Path.GetFileNameWithoutExtension(jsonlPath);
                    var records = await SnapshotSessionRecordsAsync(sessionId, jsonlPath, null, ct).ConfigureAwait(false);
                    if (records.Count == 0) continue;
                    var fbStore = new JsonlMessageFeedbackStore(feedbackPath);
                    feedbackStores.Add(fbStore);
                    sources.Add(new AutoHarnessSessionSource(new SnapshotAgentStore(sessionId, records), fbStore));
                }

                if (sources.Count == 0) return null;
                var orchestration = await _orchestrator.RunOnceAsync(
                    sources, new AutoHarnessPolicy(IntakePolicyId), new AutoHarnessOrchestratorOptions(), ct)
                    .ConfigureAwait(false);
                var result = orchestration.Schedule;
                _intakeStats = result.Stats;
                _dispatchedClusters = orchestration.Dispatched.Count;
                Publish(Path.Combine(_intakeRoot, "aggregate.json"),
                    JsonSerializer.SerializeToUtf8Bytes(result.Aggregates, IndentedJson), overwrite: true);
                Publish(Path.Combine(_intakeRoot, "orchestration.json"),
                    JsonSerializer.SerializeToUtf8Bytes(new
                    {
                        policyId = IntakePolicyId,
                        activationGate = "host-approval-required",
                        extensionContract = HarnessExtensionContracts.AgentPlugin,
                        dispatched = orchestration.Dispatched
                    }, IndentedJson), overwrite: true);

                var evidences = new List<HarnessEvidence>();
                foreach (var item in result.Aggregates.Items)
                {
                    var evidencePath = Path.Combine(_intakeRoot, item.Id, "evidence.json");
                    if (!File.Exists(evidencePath)) continue;
                    var evidence = JsonSerializer.Deserialize<HarnessEvidence>(
                        await File.ReadAllBytesAsync(evidencePath, ct).ConfigureAwait(false), Json);
                    if (evidence is not null) evidences.Add(evidence);
                }
                var drafts = HarnessTaskFactory.FromEvidenceItems(evidences)
                    .Select(t => t with { Prompt = HarnessEvidenceRedaction.Redact(t.Prompt) })
                    .ToArray();
                _draftTasks = drafts.Length;
                Publish(Path.Combine(_intakeRoot, "draft-tasks.json"),
                    JsonSerializer.SerializeToUtf8Bytes(drafts, IndentedJson), overwrite: true);
                return result;
            }
            finally
            {
                foreach (var fbStore in feedbackStores) fbStore.Dispose();
            }
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            Warn("intake-pass: " + ex.GetType().Name);
            return null;
        }
        finally
        {
            _intakeGate.Release();
        }
    }

    private async Task<IReadOnlyList<StoreRecord>> SnapshotSessionRecordsAsync(
        string sessionId, string jsonlPath, SessionRuntime? liveRuntime, CancellationToken ct)
    {
        if (liveRuntime is not null && string.Equals(liveRuntime.SessionId, sessionId, StringComparison.Ordinal))
            return await liveRuntime.SnapshotCommittedRecordsAsync(ct).ConfigureAwait(false);
        if (_liveStores.TryGetValue(sessionId, out var weak) && weak.TryGetTarget(out var liveStore))
        {
            try
            {
                var list = new List<StoreRecord>();
                await foreach (var record in liveStore.ReadCommittedAsync(ct).ConfigureAwait(false))
                    list.Add(record with { Payload = record.Payload.Clone() });
                return list;
            }
            catch (ObjectDisposedException)
            {
                _liveStores.TryRemove(sessionId, out _);
            }
        }
        return await ReadJsonlSnapshotAsync(jsonlPath, ct).ConfigureAwait(false);
    }

    private static async Task<IReadOnlyList<StoreRecord>> ReadJsonlSnapshotAsync(string path, CancellationToken ct)
    {
        var records = new List<StoreRecord>();
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096, useAsync: true);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        while (await reader.ReadLineAsync(ct).ConfigureAwait(false) is { } line)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            try
            {
                using var doc = JsonDocument.Parse(line);
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object) continue;
                var hasSeq = root.TryGetProperty("Sequence", out var seqEl) || root.TryGetProperty("sequence", out seqEl);
                var hasKind = root.TryGetProperty("Kind", out var kindEl) || root.TryGetProperty("kind", out kindEl);
                var hasPayload = root.TryGetProperty("Payload", out var payloadEl) || root.TryGetProperty("payload", out payloadEl);
                if (!hasSeq || !hasKind || !hasPayload || seqEl.ValueKind != JsonValueKind.Number || kindEl.ValueKind != JsonValueKind.String)
                    continue;
                if (!seqEl.TryGetInt64(out var seq) || !Enum.TryParse<StoreRecordKind>(kindEl.GetString(), out var kind))
                    continue;
                records.Add(new StoreRecord(seq, kind, payloadEl.Clone()));
            }
            catch (JsonException) { break; }
        }
        return records;
    }

    private static long ResolveFeedbackSequence(IReadOnlyList<StoreRecord> records, string itemId)
    {
        if (records.Count == 0) return 0;
        if (long.TryParse(itemId, out var explicitSeq) && records.Any(r => r.Sequence == explicitSeq && r.Kind == StoreRecordKind.ModelResponse))
            return explicitSeq;
        for (int i = records.Count - 1; i >= 0; i--)
        {
            if (records[i].Kind == StoreRecordKind.ModelResponse)
                return records[i].Sequence;
        }
        return 0;
    }

    private static (FeedbackCategory? Category, string? Note) ParseFeedbackReason(string? reason)
    {
        if (string.IsNullOrWhiteSpace(reason)) return (null, null);
        var trimmed = reason.Trim();
        var match = CategoryPrefix.Match(trimmed);
        if (!match.Success) return (null, trimmed);
        FeedbackCategory? category = match.Groups[1].Value switch
        {
            "task-result" => FeedbackCategory.TaskResult,
            "instruction-following" => FeedbackCategory.InstructionFollowing,
            "product-interaction" => FeedbackCategory.ProductInteraction,
            "service-stability" => FeedbackCategory.ServiceStability,
            "resource-cost" => FeedbackCategory.ResourceCost,
            "security-privacy-permission" => FeedbackCategory.SecurityPrivacyPermission,
            "other" => FeedbackCategory.Other,
            _ => null
        };
        if (category is null) return (null, trimmed);
        var rest = match.Groups[2].Value.Trim();
        return (category, rest.Length > 0 ? rest : null);
    }

    private sealed class SnapshotAgentStore(string sessionId, IReadOnlyList<StoreRecord> records) : IAgentStore
    {
        public string SessionId => sessionId;
        public StoreDurability Durability => StoreDurability.SurvivesProcessCrash;
        public ValueTask CommitAsync(StoreRecord record, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Read-only intake snapshot.");
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        public async IAsyncEnumerable<StoreRecord> ReadCommittedAsync([EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            foreach (var record in records)
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield return record;
            }
            await Task.CompletedTask;
        }
    }

    private Task<HarnessClusterOutcome> StageApplicationClusterAsync(HarnessClusterWorkOrder order, CancellationToken ct) =>
        StageClusterWorkOrderAsync("application", order,
            "Sanitized application work order staged; host approval required before running campaigns or activating plugins.", ct);

    private Task<HarnessClusterOutcome> StageSdkClusterAsync(HarnessClusterWorkOrder order, CancellationToken ct) =>
        StageClusterWorkOrderAsync("sdk", order,
            "Sanitized SDK Meta work order staged; explicit MetaHarnessCampaign launch required.", ct);

    private Task<HarnessClusterOutcome> StageClusterWorkOrderAsync(
        string lane, HarnessClusterWorkOrder order, string reason, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var dir = Path.Combine(_intakeRoot, "staged", lane);
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, order.ClusterId + ".json");
        var payload = new
        {
            clusterId = order.ClusterId,
            lane,
            route = order.Cluster.Route.ToString(),
            signal = HarnessEvidenceRedaction.Redact(order.Cluster.Signal),
            sessions = order.Cluster.Sessions,
            workItems = order.Cluster.WorkItemIds.Count,
            workItemIds = order.Cluster.WorkItemIds,
            extractedTasks = order.ExtractedTasks
                .Select(t => t with { Prompt = HarnessEvidenceRedaction.Redact(t.Prompt) })
                .ToArray(),
            failureSummaries = order.FailureSummaries
                .Select(HarnessEvidenceRedaction.Redact)
                .ToArray(),
            activationGate = "host-approval-required",
            extensionContract = HarnessExtensionContracts.AgentPlugin
        };
        Publish(path, JsonSerializer.SerializeToUtf8Bytes(payload, IndentedJson), overwrite: true);
        return Task.FromResult(new HarnessClusterOutcome(
            order.ClusterId,
            order.Cluster.Route,
            order.Cluster.Signal,
            "StagedForReview",
            reason,
            DeliveryLocation: path,
            Activated: false));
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
            intake = _intakeStats is { } intakeStats
                ? new { runs = intakeStats.Runs, sessions = intakeStats.Sessions, workItems = intakeStats.WorkItems,
                    clusters = intakeStats.Clusters, dispatched = _dispatchedClusters, draftTasks = _draftTasks,
                    activationGate = "host-approval-required", lastRunUtc = intakeStats.LastRunUtc }
                : new { runs = 0, sessions = 0, workItems = 0, clusters = 0, dispatched = _dispatchedClusters,
                    draftTasks = _draftTasks, activationGate = "host-approval-required", lastRunUtc = (DateTimeOffset?)null },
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
                bool runIntake = false;
                while (reader.TryRead(out var id))
                {
                    if (id == IntakeSignal) runIntake = true;
                    else Observe(id);
                }
                if (runIntake) await RunIntakePassAsync().ConfigureAwait(false);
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
        _intakeGate.Dispose();
    }
}
