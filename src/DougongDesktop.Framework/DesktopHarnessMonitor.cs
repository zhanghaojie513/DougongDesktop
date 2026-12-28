using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using Dougong.Agent;
using Dougong.Ai;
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
    private readonly string _bundlesRoot;
    private readonly string _packagesRoot;
    private readonly string _reviewsRoot;
    private readonly string _campaignsRoot;
    private readonly string _reflectionsRoot;
    private readonly string _settingsPath;
    private readonly EngineOptions? _engineOptions;
    private readonly HarnessBundleStore _bundleStore;
    private readonly HarnessReflectionLedger _reflectionLedger;
    private readonly AutoHarnessOrchestrator _orchestrator;
    private readonly object _diagnoserLock = new();
    private IHarnessDiagnoser? _groundedDiagnoser;
    private IDisposable? _diagnoserClient;
    private HttpClient? _diagnoserHttp;
    private volatile bool _semanticDiagnosisSetting;
    private readonly SemaphoreSlim _intakeGate = new(1, 1);
    private readonly SemaphoreSlim _rollbackGate = new(1, 1);
    private readonly CancellationTokenSource _shutdownCts = new();
    private readonly ConcurrentDictionary<string, Queue<bool>> _pluginHealth = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, HashSet<string>> _seenFaultTurns = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, HashSet<string>> _taintedVersions = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Task> _activeCampaigns = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, WeakReference<IAgentStore>> _liveStores = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, IReadOnlyList<HarnessActivePluginInfo>> _loadedPluginsBySession = new(StringComparer.Ordinal);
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
    private static HarnessPluginIsolationMode ConfiguredIsolationMode =>
        string.Equals(Environment.GetEnvironmentVariable("DOUGONG_HARNESS_PLUGIN_ISOLATION"), "in-process", StringComparison.OrdinalIgnoreCase)
            ? HarnessPluginIsolationMode.InProcessCollectible
            : HarnessPluginIsolationMode.OutOfProcessWorker;
    private sealed record HarnessMonitorSettings(bool SemanticDiagnosisEnabled);

    private bool IsSemanticDiagnosisEffective =>
        _semanticDiagnosisSetting || Environment.GetEnvironmentVariable("DOUGONG_HARNESS_SEMANTIC_DIAGNOSIS") == "1";

    private IHarnessDiagnoser ResolveActiveDiagnoser()
    {
        if (!IsSemanticDiagnosisEffective || _engineOptions is not { ApiKey.Length: > 0, Model.Length: > 0, BaseUrl.Length: > 0 })
            return new EvidenceHarnessDiagnoser();
        lock (_diagnoserLock)
        {
            if (_groundedDiagnoser is not null) return _groundedDiagnoser;
            var cfg = new ChatProviderConfig
            {
                Name = "desktop-harness-diagnoser",
                Protocol = _engineOptions.Protocol,
                BaseUrl = _engineOptions.BaseUrl,
                Model = _engineOptions.Model,
                MessagesPath = _engineOptions.MessagesPath
            };
            _diagnoserHttp = OutboundHttp.Create(Warn, TimeSpan.FromSeconds(60));
            var client = ChatClientFactory.Create(cfg, _engineOptions.ApiKey, _diagnoserHttp);
            _diagnoserClient = client as IDisposable;
            _groundedDiagnoser = new GroundedLlmHarnessDiagnoser(client);
            return _groundedDiagnoser;
        }
    }

    private sealed class DynamicDiagnoser(Func<IHarnessDiagnoser> resolve) : IHarnessDiagnoser
    {
        public Task<HarnessDiagnosis> DiagnoseAsync(HarnessEvidence evidence, CancellationToken cancellationToken) =>
            resolve().DiagnoseAsync(evidence, cancellationToken);
    }
    private int _cancelled;
    private sealed record Point(DateTime Time, bool Failed, bool Truncated);
    private int _damaged;
    private int _recovered;
    private AutoHarnessRunStats? _intakeStats;
    private int _draftTasks;
    private int _dispatchedClusters;
    private int _pluginAutoRollbacks;

    private DesktopHarnessMonitor(string directory, string sessionDirectory, EngineOptions? engineOptions = null)
    {
        _root = directory;
        _sessionDirectory = Path.GetFullPath(sessionDirectory);
        _intakeRoot = Path.Combine(directory, "intake");
        _bundlesRoot = Path.Combine(directory, "bundles");
        _packagesRoot = Path.Combine(directory, "packages");
        _reviewsRoot = Path.Combine(_intakeRoot, "reviews");
        _campaignsRoot = Path.Combine(directory, "campaigns");
        _reflectionsRoot = Path.Combine(directory, "reflections");
        _settingsPath = Path.Combine(directory, "settings.json");
        _engineOptions = engineOptions;
        Directory.CreateDirectory(_packagesRoot);
        Directory.CreateDirectory(_reviewsRoot);
        Directory.CreateDirectory(_campaignsRoot);
        Directory.CreateDirectory(_reflectionsRoot);
        _semanticDiagnosisSetting = LoadSettings(_settingsPath).SemanticDiagnosisEnabled;
        LoadTaintedVersions();
        _bundleStore = new HarnessBundleStore(_bundlesRoot);
        _reflectionLedger = new HarnessReflectionLedger(_reflectionsRoot);
        _orchestrator = new AutoHarnessOrchestrator(
            directory,
            new DynamicDiagnoser(ResolveActiveDiagnoser),
            applicationHandler: StageApplicationClusterAsync,
            sdkHandler: StageSdkClusterAsync);
        _sink = new(directory);
        _worker = Task.Run(RunAsync);
    }

    private static HarnessMonitorSettings LoadSettings(string path)
    {
        if (!File.Exists(path)) return new HarnessMonitorSettings(false);
        try
        {
            return JsonSerializer.Deserialize<HarnessMonitorSettings>(File.ReadAllBytes(path), Json)
                ?? new HarnessMonitorSettings(false);
        }
        catch { return new HarnessMonitorSettings(false); }
    }

    /// <summary>Durable redacted reflection ledger recording falsified hypotheses and plugin auto-rollbacks.</summary>
    public HarnessReflectionLedger ReflectionLedger => _reflectionLedger;

    /// <summary>Root directory of the local Auto Harness store (for host tests and diagnostics).</summary>
    public string RootDirectory => _root;

    /// <summary>Bundle store backing approved/active <c>agent-plugin.v1</c> bundles.</summary>
    public HarnessBundleStore BundleStore => _bundleStore;

    /// <summary>Directory holding verified extension packages referenced by bundle hashes.</summary>
    public string PackagesDirectory => _packagesRoot;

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
            var monitor = new DesktopHarnessMonitor(root, sessionDirectory, options);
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
                var policyId = IsSemanticDiagnosisEffective ? IntakePolicyId + "-llm" : IntakePolicyId;
                var orchestration = await _orchestrator.RunOnceAsync(
                    sources, new AutoHarnessPolicy(policyId), new AutoHarnessOrchestratorOptions(), ct)
                    .ConfigureAwait(false);
                var result = orchestration.Schedule;
                _intakeStats = result.Stats;
                _dispatchedClusters = orchestration.Dispatched.Count;
                Publish(Path.Combine(_intakeRoot, "aggregate.json"),
                    JsonSerializer.SerializeToUtf8Bytes(result.Aggregates, IndentedJson), overwrite: true);
                Publish(Path.Combine(_intakeRoot, "orchestration.json"),
                    JsonSerializer.SerializeToUtf8Bytes(new
                    {
                        policyId,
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

    // ─────────────────────────────────────────────────────────────
    // Item 1: agent-plugin.v1 运行时挂载（可回收 ALC + 零遮蔽宿主工具 + 拦截器/上下文/完成检查）
    // ─────────────────────────────────────────────────────────────

    public sealed class ActivePluginScope : IAsyncDisposable
    {
        private readonly DesktopHarnessMonitor _owner;
        private readonly string _sessionId;
        private readonly List<BoundPlugin> _plugins;
        private readonly string? _materializedSkillsRoot;
        private readonly IReadOnlyList<(string Source, string Directory)> _skillRoots;
        private long _turnSequence;
        private bool _disposed;

        internal sealed record BoundPlugin(
            PinnedHarnessSession Pinned,
            IsolatedHarnessPlugin? Isolated,
            LoadedHarnessPlugin? InProcess,
            HarnessPluginContext? Context,
            IReadOnlyList<IAgentTool> Tools,
            IReadOnlyList<IToolInterceptor> Interceptors,
            Func<AgentRunRequest, CancellationToken, ValueTask<string?>>? UserContextProvider)
        {
            public bool HasExecutablePlugin => Isolated is not null || InProcess is not null;
            public string PluginName => Isolated?.PluginName ?? InProcess?.Plugin.Name ?? Pinned.Bundle.Name;
            public string PackageHash => Isolated?.Reference.PackageHash ?? InProcess?.Reference.PackageHash ?? Pinned.Binding.Version.ContentHash;
            public string IsolationMode => Isolated is not null
                ? HarnessPluginIsolationMode.OutOfProcessWorker.ToString()
                : InProcess is not null
                    ? HarnessPluginIsolationMode.InProcessCollectible.ToString()
                    : "PolicyBundleOnly";
            public int? WorkerProcessId => Isolated?.WorkerProcessId;
        }

        internal ActivePluginScope(
            DesktopHarnessMonitor owner,
            string sessionId,
            List<BoundPlugin> plugins,
            string? materializedSkillsRoot = null,
            IReadOnlyList<(string Source, string Directory)>? skillRoots = null)
        {
            _owner = owner;
            _sessionId = sessionId;
            _plugins = plugins;
            _materializedSkillsRoot = materializedSkillsRoot;
            _skillRoots = skillRoots ?? [];
        }

        public bool HasPlugins => _plugins.Any(p => p.HasExecutablePlugin);
        public bool HasPolicyAssets => _plugins.Count > 0;
        public IReadOnlyList<(string Source, string Directory)> SkillRootDirectories => _skillRoots;

        internal string? ActiveTurnSampleKey()
        {
            var seq = Volatile.Read(ref _turnSequence);
            return seq > 0 ? $"{_sessionId}:run:{seq}" : null;
        }

        internal string BeginTurnSampleKey()
        {
            var seq = Interlocked.Increment(ref _turnSequence);
            return $"{_sessionId}:run:{seq}";
        }

        public IReadOnlyList<ISystemPromptSection> CreatePromptSections()
        {
            if (_disposed || _plugins.Count == 0) return [];
            var sections = new List<ISystemPromptSection>();
            foreach (var entry in _plugins)
            {
                var prompts = entry.Pinned.Bundle.Assets
                    .Where(a => a.Kind == HarnessAssetKind.SystemPrompt && !string.IsNullOrWhiteSpace(a.Content))
                    .Select(a => a.Content.Trim())
                    .ToArray();
                if (prompts.Length > 0)
                {
                    sections.Add(new ActiveBundlePromptSection(
                        entry.Pinned.Bundle.Name,
                        entry.Pinned.Binding.ActivationRevision,
                        string.Join("\n\n", prompts)));
                }
            }
            return sections;
        }

        private sealed class ActiveBundlePromptSection(string bundleName, long revision, string body) : ISystemPromptSection
        {
            public string Name => $"auto-harness-bundle:{bundleName}";
            public int Order => 185;
            public ValueTask<string?> BuildAsync(SystemPromptContext context, CancellationToken cancellationToken = default) =>
                ValueTask.FromResult<string?>($"# Auto Harness 激活能力包（{bundleName} · Rev #{revision}）\n\n{body}");
        }

        public void AttachToDispatcher(ToolDispatcher innerDispatcher, IToolDispatcher outerDispatcher)
        {
            if (_disposed || _plugins.Count == 0) return;
            var hostIds = innerDispatcher.Tools.Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
            var seenPluginIds = new HashSet<string>(StringComparer.Ordinal);
            var interceptors = new List<IToolInterceptor>(innerDispatcher.Interceptors);
            var summaries = new List<HarnessActivePluginInfo>();

            foreach (var entry in _plugins)
            {
                if (!entry.HasExecutablePlugin) continue;
                var allowed = entry.Pinned.Tools.AllowedToolIds.ToHashSet(StringComparer.Ordinal);
                var registeredIds = new List<string>();
                foreach (var tool in entry.Tools)
                {
                    if (tool is null) continue;
                    var id = tool.Descriptor.Id;
                    if (hostIds.Contains(id))
                    {
                        Warn($"agent-plugin '{entry.PluginName}' attempted to shadow host tool '{id}'; blocked.");
                        continue;
                    }
                    if (!seenPluginIds.Add(id))
                    {
                        Warn($"agent-plugin '{entry.PluginName}' registered duplicate tool '{id}'; blocked.");
                        continue;
                    }
                    if (!allowed.Contains(id))
                        continue;
                    outerDispatcher.Register(new HealthTrackedPluginTool(this, _owner, entry.Pinned.Bundle.Name, entry.Pinned.Binding.Version.ContentHash, tool));
                    registeredIds.Add(id);
                }

                foreach (var interceptor in entry.Interceptors)
                    if (interceptor is not null) interceptors.Add(interceptor);

                summaries.Add(new HarnessActivePluginInfo(
                    _sessionId,
                    entry.Pinned.Bundle.Name,
                    entry.Pinned.Binding.Version.ContentHash,
                    entry.PluginName,
                    entry.PackageHash,
                    registeredIds,
                    entry.Interceptors.Count,
                    entry.UserContextProvider is not null,
                    entry.IsolationMode,
                    entry.WorkerProcessId));
            }

            innerDispatcher.Interceptors = interceptors;
            if (summaries.Count > 0)
                _owner._loadedPluginsBySession[_sessionId] = summaries;
        }

        public Func<AgentRunRequest, CancellationToken, ValueTask<string?>> ComposeUserContext(
            Func<AgentRunRequest, CancellationToken, ValueTask<string?>> hostProvider)
        {
            var providers = _plugins
                .Select(p => p.UserContextProvider)
                .Where(p => p is not null)
                .Cast<Func<AgentRunRequest, CancellationToken, ValueTask<string?>>>()
                .ToArray();
            if (providers.Length == 0) return hostProvider;

            return async (req, ct) =>
            {
                var parts = new List<string>();
                var hostText = await hostProvider(req, ct).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(hostText)) parts.Add(hostText);
                var sampleKey = ActiveTurnSampleKey() ?? $"{req.SessionId}:ctx:{req.TurnId}";
                foreach (var entry in _plugins)
                {
                    if (entry.UserContextProvider is null) continue;
                    try
                    {
                        var extra = await entry.UserContextProvider(req, ct).ConfigureAwait(false);
                        if (!string.IsNullOrWhiteSpace(extra)) parts.Add(extra);
                    }
                    catch (Exception ex) when (!ct.IsCancellationRequested)
                    {
                        Warn("agent-plugin user-context: " + ex.GetType().Name);
                        await _owner.RecordPluginHealthAsync(
                            entry.Pinned.Bundle.Name, entry.Pinned.Binding.Version.ContentHash,
                            healthy: false, $"user-context {ex.GetType().Name}", ct, sampleKey).ConfigureAwait(false);
                    }
                }
                return parts.Count == 0 ? null : string.Join("\n\n", parts);
            };
        }

        public IAgentRuntime WrapCompletionChecks(IAgentRuntime inner) =>
            !HasPlugins ? inner : new CompletionCheckedRuntime(this, _owner, inner, _plugins);

        private sealed class HealthTrackedPluginTool(
            ActivePluginScope scope, DesktopHarnessMonitor owner, string bundleName, string versionHash, IAgentTool inner) : IAgentTool
        {
            public ToolDescriptor Descriptor => inner.Descriptor;
            public ToolPermission DescribePermission(JsonElement arguments) => inner.DescribePermission(arguments);
            public ToolExecutionPlan DescribeExecution(JsonElement arguments) => inner.DescribeExecution(arguments);
            public IReadOnlyList<string> DescribeFileDependencies(JsonElement arguments) => inner.DescribeFileDependencies(arguments);

            public async ValueTask<AgentToolResult> ExecuteAsync(ToolInvocation invocation, CancellationToken cancellationToken)
            {
                var sampleKey = scope.ActiveTurnSampleKey() ?? $"{scope._sessionId}:call:{invocation.InvocationId}";
                try
                {
                    var result = await inner.ExecuteAsync(invocation, cancellationToken).ConfigureAwait(false);
                    await owner.RecordPluginHealthAsync(bundleName, versionHash, healthy: true, "tool-ok", cancellationToken, sampleKey).ConfigureAwait(false);
                    return result;
                }
                catch (HarnessPluginFaultException ex)
                {
                    await owner.RecordPluginHealthAsync(bundleName, versionHash, healthy: false, $"tool-fault:{ex.FaultKind}", CancellationToken.None, sampleKey).ConfigureAwait(false);
                    throw;
                }
                catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
                {
                    await owner.RecordPluginHealthAsync(bundleName, versionHash, healthy: false, $"tool-error:{ex.GetType().Name}", CancellationToken.None, sampleKey).ConfigureAwait(false);
                    throw;
                }
            }
        }

        private sealed class CompletionCheckedRuntime(
            ActivePluginScope scope, DesktopHarnessMonitor owner, IAgentRuntime inner, List<BoundPlugin> plugins) : IAgentRuntime
        {
            public async IAsyncEnumerable<AgentEvent> RunAsync(
                AgentRunRequest request,
                [EnumeratorCancellation] CancellationToken cancellationToken = default)
            {
                var turnSampleKey = scope.BeginTurnSampleKey();
                var assistantText = new StringBuilder();
                await foreach (var evt in inner.RunAsync(request, cancellationToken).ConfigureAwait(false))
                {
                    var outEvt = evt;
                    if (evt is AgentEvent.TextDelta delta && !string.IsNullOrEmpty(delta.Text))
                        assistantText.Append(delta.Text);

                    if (evt is AgentEvent.RunFinished completed)
                    {
                        var rejectionNotes = new List<string>();
                        foreach (var entry in plugins)
                        {
                            if (!entry.HasExecutablePlugin) continue;
                            try
                            {
                                var outcome = entry.Isolated is not null
                                    ? await entry.Pinned.EvaluateCompletionWithIsolatedPluginAsync(
                                        entry.Isolated, request, completed.Outcome, assistantText.ToString(),
                                        hostChecks: [], ct: cancellationToken).ConfigureAwait(false)
                                    : await entry.Pinned.EvaluateCompletionWithPluginAsync(
                                        entry.InProcess!, request, completed.Outcome, assistantText.ToString(),
                                        hostChecks: [], ct: cancellationToken).ConfigureAwait(false);
                                if (!outcome.Accepted)
                                {
                                    var failed = string.Join(", ", outcome.Checks.Where(c => !c.Passed).Select(c => c.Name));
                                    Warn($"agent-plugin '{entry.PluginName}' completion check rejected: {failed}");
                                    rejectionNotes.Add($"[harness-completion-rejected:{entry.Pinned.Bundle.Name}:{failed}]");
                                }
                                else
                                {
                                    await owner.RecordPluginHealthAsync(
                                        entry.Pinned.Bundle.Name, entry.Pinned.Binding.Version.ContentHash,
                                        healthy: true, "ok", cancellationToken, turnSampleKey).ConfigureAwait(false);
                                }
                            }
                            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
                            {
                                Warn($"agent-plugin '{entry.PluginName}' completion check error: {ex.GetType().Name}");
                                await owner.RecordPluginHealthAsync(
                                    entry.Pinned.Bundle.Name, entry.Pinned.Binding.Version.ContentHash,
                                    healthy: false, $"completion-error:{ex.GetType().Name}", cancellationToken, turnSampleKey).ConfigureAwait(false);
                            }
                        }

                        if (rejectionNotes.Count > 0)
                        {
                            var suffix = string.Join(" ", rejectionNotes);
                            var combinedDiag = string.IsNullOrWhiteSpace(completed.Diagnostic)
                                ? suffix
                                : completed.Diagnostic + " " + suffix;
                            outEvt = completed with { Diagnostic = combinedDiag };
                        }
                    }

                    yield return outEvt;
                }
            }
        }

        public async ValueTask DisposeAsync()
        {
            if (_disposed) return;
            _disposed = true;
            _owner._loadedPluginsBySession.TryRemove(_sessionId, out _);
            foreach (var entry in _plugins)
            {
                try
                {
                    if (entry.Isolated is not null) await entry.Isolated.DisposeAsync().ConfigureAwait(false);
                    if (entry.InProcess is not null) await entry.InProcess.DisposeAsync().ConfigureAwait(false);
                }
                catch (Exception ex) { Warn("agent-plugin dispose: " + ex.GetType().Name); }
            }
            _plugins.Clear();
            if (!string.IsNullOrWhiteSpace(_materializedSkillsRoot))
            {
                try { if (Directory.Exists(_materializedSkillsRoot)) Directory.Delete(_materializedSkillsRoot, recursive: true); }
                catch { }
            }
        }
    }

    /// <summary>
    /// Pin and load all explicitly activated bundles for a session (both <c>agent-plugin.v1</c> executable extensions
    /// and pure <c>SystemPrompt</c>/<c>Skill</c> policy bundles).
    /// Defaults to E2 out-of-process worker isolation (<see cref="IsolatedHarnessPlugin"/>);
    /// set <c>DOUGONG_HARNESS_PLUGIN_ISOLATION=in-process</c> to use collectible ALC mode.
    /// </summary>
    public async Task<ActivePluginScope?> AttachActivePluginsAsync(string sessionId, CancellationToken ct = default)
    {
        var activeDir = Path.Combine(_bundlesRoot, "active");
        if (!Directory.Exists(activeDir)) return null;

        var isolationMode = ConfiguredIsolationMode;
        var bound = new List<ActivePluginScope.BoundPlugin>();
        string? skillsTempRoot = null;
        var skillRoots = new List<(string Source, string Directory)>();

        foreach (var file in Directory.EnumerateFiles(activeDir, "*.json").OrderBy(p => p, StringComparer.Ordinal))
        {
            var bundleName = Path.GetFileNameWithoutExtension(file);
            IsolatedHarnessPlugin? isolated = null;
            LoadedHarnessPlugin? loaded = null;
            try
            {
                var active = await _bundleStore.GetActiveAsync(bundleName, ct).ConfigureAwait(false);
                if (active is null) continue;
                var bundle = await _bundleStore.ReadAsync(active.Version, ct).ConfigureAwait(false);
                var extAsset = bundle.Assets.SingleOrDefault(a => a.Kind == HarnessAssetKind.ExecutionExtension);
                var hasPromptOrSkill = bundle.Assets.Any(a =>
                    (a.Kind == HarnessAssetKind.SystemPrompt && !string.IsNullOrWhiteSpace(a.Content))
                    || (a.Kind == HarnessAssetKind.Skill && !string.IsNullOrWhiteSpace(a.Content)));

                if (extAsset is null && !hasPromptOrSkill) continue;

                HarnessExtensionReference? reference = null;
                if (extAsset is not null)
                {
                    reference = JsonSerializer.Deserialize<HarnessExtensionReference>(extAsset.Content, Json);
                    if (reference is null || reference.Contract != HarnessExtensionContracts.AgentPlugin)
                    {
                        if (!hasPromptOrSkill) continue;
                        reference = null;
                    }
                }

                var pinned = await _bundleStore.BindSessionAsync(sessionId, bundleName, ct).ConfigureAwait(false);

                // Materialize any pinned Skill assets into a session-owned temporary skill root.
                var skillAssets = pinned.Bundle.Assets.Where(a => a.Kind == HarnessAssetKind.Skill && !string.IsNullOrWhiteSpace(a.Content)).ToArray();
                if (skillAssets.Length > 0)
                {
                    skillsTempRoot ??= Path.Combine(Path.GetTempPath(), "dougong-harness-skills-" + Guid.NewGuid().ToString("N"));
                    var bundleSkillsDir = Path.Combine(skillsTempRoot, SanitizeFileSegment(bundleName));
                    Directory.CreateDirectory(bundleSkillsDir);
                    foreach (var sk in skillAssets)
                    {
                        var slug = SanitizeFileSegment(string.IsNullOrWhiteSpace(sk.Target) ? "skill" : sk.Target);
                        var skDir = Path.Combine(bundleSkillsDir, slug);
                        Directory.CreateDirectory(skDir);
                        await File.WriteAllTextAsync(Path.Combine(skDir, "SKILL.md"), sk.Content, Encoding.UTF8, ct).ConfigureAwait(false);
                    }
                    skillRoots.Add(($"auto-harness:{bundleName}", bundleSkillsDir));
                }

                if (reference is null)
                {
                    bound.Add(new ActivePluginScope.BoundPlugin(pinned, null, null, null, [], [], null));
                    continue;
                }

                var ctx = new HarnessPluginContext(sessionId, pinned.Bundle.Name, pinned.Binding.Version.ContentHash, reference.PackageHash);
                if (isolationMode == HarnessPluginIsolationMode.OutOfProcessWorker)
                {
                    isolated = await IsolatedHarnessPlugin.StartAsync(
                        _packagesRoot, reference, ctx,
                        new IsolatedPluginOptions { CallTimeout = TimeSpan.FromSeconds(30) }, ct).ConfigureAwait(false);
                    var tools = isolated.CreateProxyTools();
                    var interceptors = isolated.CreateProxyInterceptors();
                    var userContext = isolated.CreateProxyUserContextProvider();
                    bound.Add(new ActivePluginScope.BoundPlugin(pinned, isolated, null, ctx, tools, interceptors, userContext));
                    isolated = null;
                }
                else
                {
                    loaded = await LoadedHarnessPlugin.LoadAsync(_packagesRoot, reference, ct).ConfigureAwait(false);
                    var tools = loaded.Plugin.CreateTools(ctx) ?? [];
                    var interceptors = loaded.Plugin.CreateInterceptors(ctx) ?? [];
                    var userContext = loaded.Plugin.CreateUserContextProvider(ctx);
                    bound.Add(new ActivePluginScope.BoundPlugin(pinned, null, loaded, ctx, tools, interceptors, userContext));
                    loaded = null;
                }
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                if (isolated is not null) await isolated.DisposeAsync().ConfigureAwait(false);
                if (loaded is not null) await loaded.DisposeAsync().ConfigureAwait(false);
                Warn($"agent-plugin load '{bundleName}': {ex.GetType().Name}");
            }
        }

        if (bound.Count == 0)
        {
            if (skillsTempRoot is not null && Directory.Exists(skillsTempRoot))
            {
                try { Directory.Delete(skillsTempRoot, recursive: true); } catch { }
            }
            return null;
        }
        return new ActivePluginScope(this, sessionId, bound, skillsTempRoot, skillRoots);
    }

    private string TaintedVersionsPath => Path.Combine(_bundlesRoot, "tainted-versions.json");

    private void LoadTaintedVersions()
    {
        if (!File.Exists(TaintedVersionsPath)) return;
        try
        {
            var raw = JsonSerializer.Deserialize<Dictionary<string, string[]>>(File.ReadAllBytes(TaintedVersionsPath), Json);
            if (raw is null) return;
            foreach (var kv in raw)
                _taintedVersions[kv.Key] = new HashSet<string>(kv.Value ?? [], StringComparer.OrdinalIgnoreCase);
        }
        catch { }
    }

    private void PersistTaintedVersions()
    {
        try
        {
            Directory.CreateDirectory(_bundlesRoot);
            var snapshot = _taintedVersions.ToDictionary(
                kv => kv.Key,
                kv => { lock (kv.Value) return kv.Value.Order(StringComparer.Ordinal).ToArray(); },
                StringComparer.Ordinal);
            Publish(TaintedVersionsPath, JsonSerializer.SerializeToUtf8Bytes(snapshot, IndentedJson), overwrite: true);
        }
        catch { }
    }

    public bool IsVersionTainted(string bundleName, string versionHash)
    {
        if (!_taintedVersions.TryGetValue(bundleName, out var set)) return false;
        lock (set) return set.Contains(versionHash);
    }

    private void MarkVersionTainted(string bundleName, string versionHash)
    {
        var set = _taintedVersions.GetOrAdd(bundleName, _ => new HashSet<string>(StringComparer.OrdinalIgnoreCase));
        lock (set) set.Add(versionHash);
        PersistTaintedVersions();
    }

    private void ClearVersionTainted(string bundleName, string versionHash)
    {
        if (!_taintedVersions.TryGetValue(bundleName, out var set)) return;
        var removed = false;
        lock (set) removed = set.Remove(versionHash);
        if (removed) PersistTaintedVersions();
    }

    /// <summary>
    /// Sliding health window for active <c>agent-plugin.v1</c> bundles: 3+ distinct turn faults within the latest 10 turns
    /// automatically roll back the bundle atomically to its previous stable version, quarantining the faulted hash
    /// so automatic rollback can never ping-pong back into a tainted version.
    /// </summary>
    public async Task RecordPluginHealthAsync(
        string bundleName, string versionHash, bool healthy, string faultReason, CancellationToken ct = default, string? turnSampleKey = null)
    {
        var key = bundleName + ":" + versionHash;
        if (!string.IsNullOrWhiteSpace(turnSampleKey))
        {
            var seenSet = _seenFaultTurns.GetOrAdd(key, _ => new HashSet<string>(StringComparer.Ordinal));
            if (!healthy)
            {
                lock (seenSet)
                {
                    if (!seenSet.Add(turnSampleKey))
                        return;
                    if (seenSet.Count > 128)
                        seenSet.Clear();
                }
            }
            else
            {
                // Do not let multiple tool calls inside a single healthy turn flush prior fault samples out of the 10-turn window.
                var okKey = "ok:" + turnSampleKey;
                lock (seenSet)
                {
                    if (!seenSet.Add(okKey))
                        return;
                    if (seenSet.Count > 128)
                        seenSet.Clear();
                }
            }
        }

        var queue = _pluginHealth.GetOrAdd(key, _ => new Queue<bool>());
        int faultCount;
        lock (queue)
        {
            queue.Enqueue(healthy);
            while (queue.Count > 10) queue.Dequeue();
            faultCount = queue.Count(ok => !ok);
        }

        if (healthy || faultCount < 3) return;

        await _rollbackGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var active = await _bundleStore.GetActiveAsync(bundleName, ct).ConfigureAwait(false);
            if (active is null || active.Version.ContentHash != versionHash || active.PreviousVersion is null)
                return;

            MarkVersionTainted(bundleName, versionHash);
            if (IsVersionTainted(bundleName, active.PreviousVersion.ContentHash))
            {
                lock (queue) queue.Clear();
                var suppressReason = $"Suppressed auto-rollback for '{bundleName}' from {versionHash[..Math.Min(12, versionHash.Length)]}: previous version {active.PreviousVersion.ContentHash[..Math.Min(12, active.PreviousVersion.ContentHash.Length)]} is already tainted (anti-ping-pong).";
                await _reflectionLedger.RecordAsync(new HarnessReflectionEntry(
                    Guid.NewGuid().ToString("N"),
                    $"bundle:{bundleName}",
                    $"auto-rollback-suppressed-rev-{active.Revision}",
                    $"Tainted rollback target {active.PreviousVersion.ContentHash[..Math.Min(12, active.PreviousVersion.ContentHash.Length)]}",
                    "PluginAutoRollbackSuppressed",
                    false,
                    suppressReason,
                    ["Do not auto-rollback into a previously faulted version hash; activate a freshly validated version or baseline."],
                    DateTimeOffset.UtcNow), ct).ConfigureAwait(false);
                Warn(suppressReason);
                return;
            }

            var reason = $"Auto-rollback after {faultCount} plugin faults: {HarnessEvidenceRedaction.Redact(faultReason)}";
            await _bundleStore.RollbackAsync(bundleName, active.Revision, reason, ct).ConfigureAwait(false);
            Interlocked.Increment(ref _pluginAutoRollbacks);
            lock (queue) queue.Clear();
            await _reflectionLedger.RecordAsync(new HarnessReflectionEntry(
                Guid.NewGuid().ToString("N"),
                $"bundle:{bundleName}",
                $"auto-rollback-rev-{active.Revision}",
                $"Active agent-plugin version {versionHash[..Math.Min(12, versionHash.Length)]}",
                "PluginAutoRollback",
                false,
                reason,
                [$"Avoid re-activating plugin behavior causing {faultReason}"],
                DateTimeOffset.UtcNow), ct).ConfigureAwait(false);
            Warn($"agent-plugin '{bundleName}' auto-rolled back from Rev #{active.Revision} ({faultReason}).");
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            Warn($"agent-plugin auto-rollback '{bundleName}': {ex.GetType().Name}");
        }
        finally
        {
            _rollbackGate.Release();
        }
    }

    // ─────────────────────────────────────────────────────────────
    // Item 2: 审阅面板总览查询 & 显式审批/回滚/演练命令
    // ─────────────────────────────────────────────────────────────

    private sealed record StagedWorkOrderReview(string ClusterId, string Status, string Reason, DateTimeOffset ReviewedAt);

    private sealed record ValidatedCandidateRecord(
        string CampaignId,
        HarnessBundleVersion Candidate,
        HarnessEvolutionResult Evaluation,
        HarnessDeliveryReceipt? Delivery = null);

    /// <summary>Stage a validated candidate bundle evaluation for explicit host approval in the UI.</summary>
    public async Task RegisterValidatedCandidateAsync(
        string campaignId,
        HarnessBundleVersion candidate,
        HarnessEvolutionResult evaluation,
        HarnessDeliveryReceipt? delivery = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(campaignId);
        ArgumentNullException.ThrowIfNull(candidate);
        ArgumentNullException.ThrowIfNull(evaluation);
        var dir = Path.Combine(_bundlesRoot, "candidates", candidate.Name);
        Directory.CreateDirectory(dir);
        var record = new ValidatedCandidateRecord(campaignId, candidate, evaluation, delivery);
        Publish(Path.Combine(dir, candidate.ContentHash + ".json"),
            JsonSerializer.SerializeToUtf8Bytes(record, IndentedJson), overwrite: true);
        await Task.CompletedTask;
    }

    public async Task<HarnessOverviewEvent> GetOverviewAsync(
        long sequence, string? requestId, string? message = null, string? error = null, CancellationToken ct = default)
    {
        var stats = _intakeStats;
        var statsPath = Path.Combine(_intakeRoot, "stats.json");
        if (stats is null && File.Exists(statsPath))
        {
            try
            {
                stats = JsonSerializer.Deserialize<AutoHarnessRunStats>(
                    await File.ReadAllBytesAsync(statsPath, ct).ConfigureAwait(false), Json);
            }
            catch (Exception) { }
        }

        var draftTasks = _draftTasks;
        var draftsPath = Path.Combine(_intakeRoot, "draft-tasks.json");
        if (File.Exists(draftsPath))
        {
            try
            {
                using var doc = JsonDocument.Parse(await File.ReadAllBytesAsync(draftsPath, ct).ConfigureAwait(false));
                if (doc.RootElement.ValueKind == JsonValueKind.Array) draftTasks = doc.RootElement.GetArrayLength();
            }
            catch (Exception) { }
        }

        var reviews = await ReadReviewsAsync(ct).ConfigureAwait(false);
        var workOrders = await ReadStagedWorkOrdersAsync(reviews, ct).ConfigureAwait(false);
        var bundles = await ReadBundlesAsync(ct).ConfigureAwait(false);
        var campaigns = await ReadCampaignsAsync(ct).ConfigureAwait(false);
        var reflections = await ReadReflectionsAsync(ct).ConfigureAwait(false);
        var activePlugins = _loadedPluginsBySession.Values.SelectMany(x => x).ToArray();

        return new HarnessOverviewEvent
        {
            Sequence = sequence,
            RequestId = requestId,
            Enabled = DailyEnabled,
            State = DailyEnabled ? "monitoring" : "disabled",
            IntakeRuns = stats?.Runs ?? 0,
            IntakeSessions = stats?.Sessions ?? 0,
            WorkItems = stats?.WorkItems ?? 0,
            Clusters = stats?.Clusters ?? 0,
            Dispatched = Math.Max(_dispatchedClusters, workOrders.Count),
            DraftTasks = draftTasks,
            PluginAutoRollbacks = _pluginAutoRollbacks,
            ReflectionScopes = CountReflectionScopes(),
            SemanticDiagnosisEnabled = IsSemanticDiagnosisEffective,
            IsolationMode = ConfiguredIsolationMode.ToString(),
            ActivationGate = "host-approval-required",
            ExtensionContract = HarnessExtensionContracts.AgentPlugin,
            LastRunUtc = stats?.LastRunUtc,
            WorkOrders = workOrders,
            Bundles = bundles,
            ActivePlugins = activePlugins,
            Campaigns = campaigns,
            Reflections = reflections,
            Message = message,
            Error = error,
        };
    }

    public async Task<HarnessOverviewEvent> ReviewAsync(
        long sequence, ReviewHarnessCommand command, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        try
        {
            switch (command.Action?.Trim().ToLowerInvariant())
            {
                case "run-intake":
                {
                    var result = await RunIntakePassAsync(ct).ConfigureAwait(false);
                    var msg = result is null ? "当前暂无含反馈的会话，未生成新工单。" : $"调度完成：扫描 {result.Stats.Sessions} 个会话，累计 {result.Stats.WorkItems} 个工作项，{result.Stats.Clusters} 个跨会话聚类。";
                    return await GetOverviewAsync(sequence, command.RequestId, message: msg, ct: ct).ConfigureAwait(false);
                }

                case "toggle-semantic-diagnosis":
                {
                    var next = command.EnableSemanticDiagnosis ?? !_semanticDiagnosisSetting;
                    _semanticDiagnosisSetting = next;
                    Publish(_settingsPath, JsonSerializer.SerializeToUtf8Bytes(new HarnessMonitorSettings(next), IndentedJson), overwrite: true);
                    var msg = next
                        ? "已开启 E1 语义归因诊断（GroundedLlmHarnessDiagnoser，仅对无显性报错的 Investigate 项发起受限归因）。"
                        : "已关闭 E1 语义归因诊断（恢复纯规则零模型调用 EvidenceHarnessDiagnoser）。";
                    return await GetOverviewAsync(sequence, command.RequestId, message: msg, ct: ct).ConfigureAwait(false);
                }

                case "deliver-pr":
                {
                    var campaignId = command.TargetId?.Trim() ?? "";
                    var ghRepo = command.GitHubRepository?.Trim() ?? "";
                    var reason = command.Reason?.Trim() ?? "";
                    var baseBranch = string.IsNullOrWhiteSpace(command.BaseBranch) ? "main" : command.BaseBranch.Trim();
                    if (string.IsNullOrWhiteSpace(campaignId))
                        return await GetOverviewAsync(sequence, command.RequestId, error: "缺少战役 ID。", ct: ct).ConfigureAwait(false);
                    if (string.IsNullOrWhiteSpace(ghRepo) || !ghRepo.Contains('/'))
                        return await GetOverviewAsync(sequence, command.RequestId, error: "请填写有效的 GitHub 仓库（格式 owner/repo）。", ct: ct).ConfigureAwait(false);
                    if (string.IsNullOrWhiteSpace(reason))
                        return await GetOverviewAsync(sequence, command.RequestId, error: "发起 Draft PR 必须填写审阅理由。", ct: ct).ConfigureAwait(false);

                    var recPath = Path.Combine(_campaignsRoot, SanitizeFileSegment(campaignId) + ".json");
                    if (!File.Exists(recPath))
                        return await GetOverviewAsync(sequence, command.RequestId, error: $"找不到战役记录：{campaignId}", ct: ct).ConfigureAwait(false);
                    var rec = JsonSerializer.Deserialize<HarnessCampaignRecordInfo>(await File.ReadAllBytesAsync(recPath, ct).ConfigureAwait(false), Json)
                        ?? throw new InvalidDataException("战役记录损坏。");
                    if (rec.Kind != "meta-harness" || string.IsNullOrWhiteSpace(rec.RepositoryPath))
                        return await GetOverviewAsync(sequence, command.RequestId, error: "仅已完成且关联本地 Git 仓库的 meta-harness 战役支持发起 Draft PR。", ct: ct).ConfigureAwait(false);

                    var draftPath = Path.Combine(_campaignsRoot, "runs", rec.Id, "campaigns", "desktop-" + rec.Id, "draft.json");
                    if (!File.Exists(draftPath))
                        return await GetOverviewAsync(sequence, command.RequestId, error: "未找到通过验证的 MetaPullRequestDraft（draft.json），禁止跳过验证提交 PR。", ct: ct).ConfigureAwait(false);
                    var draft = JsonSerializer.Deserialize<MetaPullRequestDraft>(await File.ReadAllBytesAsync(draftPath, ct).ConfigureAwait(false), Json)
                        ?? throw new InvalidDataException("MetaPullRequestDraft 无效。");

                    var remoteTip = await ResolveRemoteBranchTipAsync(rec.RepositoryPath, $"https://github.com/{ghRepo}.git", baseBranch, ct).ConfigureAwait(false);
                    var delivery = new GitHubMetaDraftDelivery(rec.RepositoryPath, ghRepo, baseBranch, draft.BaseCommit, remoteTip);
                    var prUri = await delivery.DeliverAsync(draft, ct).ConfigureAwait(false);
                    var updated = rec with
                    {
                        Status = "DraftPrDelivered",
                        PullRequestUrl = prUri?.ToString(),
                        Detail = $"Draft PR created by operator ({HarnessEvidenceRedaction.Redact(reason)})"
                    };
                    Publish(recPath, JsonSerializer.SerializeToUtf8Bytes(updated, IndentedJson), overwrite: true);
                    return await GetOverviewAsync(sequence, command.RequestId,
                        message: $"已创建 GitHub Draft PR：{prUri}", ct: ct).ConfigureAwait(false);
                }

                case "reject-work-order":
                {
                    var clusterId = command.TargetId?.Trim() ?? "";
                    var reason = command.Reason?.Trim() ?? "";
                    if (string.IsNullOrWhiteSpace(clusterId))
                        return await GetOverviewAsync(sequence, command.RequestId, error: "缺少工单聚类标识。", ct: ct).ConfigureAwait(false);
                    if (string.IsNullOrWhiteSpace(reason))
                        return await GetOverviewAsync(sequence, command.RequestId, error: "拒绝工单必须填写审阅理由。", ct: ct).ConfigureAwait(false);
                    var review = new StagedWorkOrderReview(clusterId, "Rejected", HarnessEvidenceRedaction.Redact(reason), DateTimeOffset.UtcNow);
                    Directory.CreateDirectory(_reviewsRoot);
                    Publish(Path.Combine(_reviewsRoot, SanitizeFileSegment(clusterId) + ".json"),
                        JsonSerializer.SerializeToUtf8Bytes(review, IndentedJson), overwrite: true);
                    return await GetOverviewAsync(sequence, command.RequestId, message: $"已标记拒绝工单 {clusterId}（原始证据保留）。", ct: ct).ConfigureAwait(false);
                }

                case "init-bundle":
                {
                    var bundleName = (command.TargetId ?? command.BundleName)?.Trim() ?? "";
                    var reason = command.Reason?.Trim() ?? "";
                    if (string.IsNullOrWhiteSpace(bundleName) || !IsSafeBundleSegment(bundleName))
                        return await GetOverviewAsync(sequence, command.RequestId, error: "请提供有效的能力包名称。", ct: ct).ConfigureAwait(false);
                    if (string.IsNullOrWhiteSpace(reason))
                        return await GetOverviewAsync(sequence, command.RequestId, error: "初始化活动基线必须填写审批理由。", ct: ct).ConfigureAwait(false);

                    var existing = await _bundleStore.GetActiveAsync(bundleName, ct).ConfigureAwait(false);
                    if (existing is not null)
                        return await GetOverviewAsync(sequence, command.RequestId, error: $"能力包 {bundleName} 已有活动基线（Rev #{existing.Revision}），禁止覆盖。", ct: ct).ConfigureAwait(false);

                    HarnessBundleVersion baseVer;
                    var existingVersions = await _bundleStore.ListVersionsAsync(bundleName, ct).ConfigureAwait(false);
                    var cleanExisting = new List<HarnessBundleVersion>();
                    foreach (var v in existingVersions)
                    {
                        var b = await _bundleStore.ReadAsync(v, ct).ConfigureAwait(false);
                        if (b.Assets.All(a => a.Kind != HarnessAssetKind.ExecutionExtension))
                            cleanExisting.Add(v);
                    }
                    if (cleanExisting.Count > 0)
                    {
                        baseVer = cleanExisting[0];
                    }
                    else
                    {
                        var seed = new HarnessBundle(bundleName, [
                            new(HarnessAssetKind.SystemPrompt, "main", "Use verified agent-plugin capabilities faithfully."),
                            new(HarnessAssetKind.ContextPolicy, "context", JsonSerializer.Serialize(new HarnessContextPolicy(128_000, 4096), Json)),
                            new(HarnessAssetKind.ToolPolicy, "tools", JsonSerializer.Serialize(new HarnessToolPolicy([]), Json)),
                            new(HarnessAssetKind.CompletionCheck, "checks", JsonSerializer.Serialize(new HarnessCompletionPolicy(["plugin_check"]), Json))
                        ]);
                        baseVer = await _bundleStore.ImportAsync(seed, ct).ConfigureAwait(false);
                    }

                    var activated = await _bundleStore.ActivateAsync(baseVer, 0, reason, ct).ConfigureAwait(false);
                    return await GetOverviewAsync(sequence, command.RequestId,
                        message: $"已初始化能力包 {bundleName} 的活动基线（Rev #{activated.Revision}，哈希 {baseVer.ContentHash[..12]}）。", ct: ct).ConfigureAwait(false);
                }

                case "evaluate-candidate":
                {
                    var bundleName = command.TargetId?.Trim() ?? "";
                    var versionHash = command.VersionHash?.Trim() ?? "";
                    var reason = command.Reason?.Trim() ?? "";
                    if (string.IsNullOrWhiteSpace(bundleName) || string.IsNullOrWhiteSpace(versionHash))
                        return await GetOverviewAsync(sequence, command.RequestId, error: "缺少能力包名称或候选版本哈希。", ct: ct).ConfigureAwait(false);
                    if (string.IsNullOrWhiteSpace(reason))
                        return await GetOverviewAsync(sequence, command.RequestId, error: "发起留出集配对评测必须填写审阅理由。", ct: ct).ConfigureAwait(false);
                    if (!IsSafeBundleSegment(bundleName) || !IsSafeBundleSegment(versionHash))
                        return await GetOverviewAsync(sequence, command.RequestId, error: "能力包名称或版本哈希格式无效（禁止路径穿越）。", ct: ct).ConfigureAwait(false);

                    var candidatesRoot = Path.GetFullPath(Path.Combine(_bundlesRoot, "candidates"));
                    var candidatePath = Path.GetFullPath(Path.Combine(candidatesRoot, bundleName, versionHash + ".json"));
                    if (!candidatePath.StartsWith(candidatesRoot + Path.DirectorySeparatorChar, StringComparison.Ordinal) || !File.Exists(candidatePath))
                        return await GetOverviewAsync(sequence, command.RequestId, error: "未找到待评测的候选制品记录。", ct: ct).ConfigureAwait(false);

                    var active = await _bundleStore.GetActiveAsync(bundleName, ct).ConfigureAwait(false);
                    if (active is null)
                        return await GetOverviewAsync(sequence, command.RequestId, error: $"能力包 {bundleName} 尚无活动基线，请先点击「初始化基线」显式激活初始基线。", ct: ct).ConfigureAwait(false);

                    if (_engineOptions is not { ApiKey.Length: > 0, Model.Length: > 0, BaseUrl.Length: > 0 })
                        return await GetOverviewAsync(sequence, command.RequestId, error: "留出集配对评测需要有效的模型连接配置。", ct: ct).ConfigureAwait(false);

                    var (devItems, valItems) = await LoadLocalEvaluationTasksAsync(ct).ConfigureAwait(false);
                    if (devItems.Count < 2 || valItems.Count < 2)
                        return await GetOverviewAsync(sequence, command.RequestId, error: $"留出集配对评测至少需要 4 条不重叠草稿/反馈任务（2 开发 + 2 留出），当前仅 {devItems.Count + valItems.Count} 条。", ct: ct).ConfigureAwait(false);

                    var unverifiedIds = devItems.Concat(valItems)
                        .Where(t => !HasIndependentHostVerifier(t))
                        .Select(t => t.Id)
                        .ToArray();
                    if (unverifiedIds.Length > 0)
                        return await GetOverviewAsync(sequence, command.RequestId,
                            error: $"留出集配对评测拒绝执行：每条任务必须具备宿主侧独立业务验收条件（在 intake/evaluation-tasks.json 提供 expectedSubstring / expectedExact / expectedRegex / expectedJson / checkCommand，或为标准 JSON 任务），缺失任务：{string.Join(", ", unverifiedIds)}。",
                            ct: ct).ConfigureAwait(false);

                    var devTasks = devItems.Select(t => new HarnessEvaluationTask(t.Id, t.Prompt)).ToArray();
                    var valTasks = valItems.Select(t => new HarnessEvaluationTask(t.Id, t.Prompt)).ToArray();
                    static string NormalizeEvalPrompt(string p) => p.ReplaceLineEndings("\n").Trim();
                    var devPromptSet = devTasks.Select(t => NormalizeEvalPrompt(t.Prompt)).ToHashSet(StringComparer.Ordinal);
                    if (devPromptSet.Count != devTasks.Length)
                        return await GetOverviewAsync(sequence, command.RequestId,
                            error: "开发集包含重复提示词，请提供互不重叠的独立开发任务。", ct: ct).ConfigureAwait(false);
                    if (valTasks.Any(t => devPromptSet.Contains(NormalizeEvalPrompt(t.Prompt))))
                        return await GetOverviewAsync(sequence, command.RequestId,
                            error: "开发集与留出集存在重复提示词（禁止仅改 taskId 复用开发题作为留出题）。", ct: ct).ConfigureAwait(false);
                    // Proposal/campaign-independent holdout identity: content-addressed by bundle + normalized prompt so different campaigns
                    // or renamed task IDs cannot reuse the same one-time holdout tasks.
                    var holdoutEvidenceIds = valTasks
                        .Select(t => "holdout-task:" + Key(bundleName + "\n" + NormalizeEvalPrompt(t.Prompt)))
                        .ToArray();
                    if (holdoutEvidenceIds.Distinct(StringComparer.Ordinal).Count() != holdoutEvidenceIds.Length)
                        return await GetOverviewAsync(sequence, command.RequestId,
                            error: "留出集包含重复提示词，请提供互不重叠的独立留出任务。", ct: ct).ConfigureAwait(false);

                    var candRecord = JsonSerializer.Deserialize<ValidatedCandidateRecord>(await File.ReadAllBytesAsync(candidatePath, ct).ConfigureAwait(false), Json)
                        ?? throw new InvalidDataException("候选记录损坏。");
                    var candBundle = await _bundleStore.ReadAsync(candRecord.Candidate, ct).ConfigureAwait(false);
                    var activeBundle = await _bundleStore.ReadAsync(active.Version, ct).ConfigureAwait(false);
                    static IReadOnlyList<string> ReadToolIds(HarnessBundle b) =>
                        b.Assets.SingleOrDefault(a => a.Kind == HarnessAssetKind.ToolPolicy) is { } asset
                            ? (JsonSerializer.Deserialize<HarnessToolPolicy>(asset.Content, Json)?.AllowedToolIds ?? [])
                            : [];
                    var allowedTools = ReadToolIds(activeBundle)
                        .Concat(ReadToolIds(candBundle))
                        .Distinct(StringComparer.Ordinal)
                        .ToArray();

                    var providerConfig = new ChatProviderConfig
                    {
                        Name = "desktop-harness-eval",
                        Protocol = _engineOptions.Protocol,
                        BaseUrl = _engineOptions.BaseUrl,
                        Model = _engineOptions.Model,
                        MessagesPath = _engineOptions.MessagesPath
                    };
                    using var http = OutboundHttp.Create(Warn, TimeSpan.FromMinutes(3));
                    var client = ChatClientFactory.Create(providerConfig, _engineOptions.ApiKey, http);
                    using var disp = client as IDisposable;

                    var taskSpecs = devItems.Concat(valItems).ToDictionary(t => t.Id, t => t, StringComparer.Ordinal);
                    var setId = "holdout-set-" + Key(string.Join("\n", holdoutEvidenceIds.Order(StringComparer.Ordinal)))[..16];
                    var engine = new HarnessEvolutionEngine(
                        _bundleStore,
                        new DesktopPrebuiltOptimizer(candBundle, $"Evaluate candidate {versionHash[..12]}"),
                        new DesktopPluginBundleEvaluator(client, _packagesRoot, ConfiguredIsolationMode, taskSpecs));
                    var evalPlan = new HarnessEvolutionPlan(bundleName, setId, "desktop-paired-evaluator-v1", devTasks, valTasks)
                    {
                        ValidationEvidenceIds = holdoutEvidenceIds,
                        AllowedToolIds = allowedTools,
                        MaximumRounds = 1,
                        Repeats = 1,
                        MaximumTaskExecutions = (devTasks.Length * 2) + (valTasks.Length * 2) + 4,
                        MaximumCampaignTokens = 400_000,
                        MaximumCampaignCost = null,
                        Currency = "USD",
                        Promotion = HarnessPromotionMode.CandidateOnly,
                        Gates = new HarnessPromotionPolicy
                        {
                            MinimumDevelopmentQualityGain = 0.05m,
                            MaximumDurationRatio = 1.5m,
                            MaximumTokenRatio = 1.25m,
                            RequireCostMetrics = false
                        }
                    };

                    var evalResult = await engine.RunAsync(evalPlan, ct).ConfigureAwait(false);
                    if (evalResult.Outcome != HarnessEvolutionOutcome.ValidatedCandidate || evalResult.Candidate != candRecord.Candidate)
                    {
                        await _reflectionLedger.RecordAsync(new HarnessReflectionEntry(
                            Guid.NewGuid().ToString("N"),
                            $"bundle:{bundleName}",
                            candRecord.CampaignId,
                            $"Candidate {versionHash[..Math.Min(12, versionHash.Length)]}",
                            evalResult.Outcome.ToString(),
                            false,
                            evalResult.Reason,
                            [$"Failed independent holdout evaluation ({evalResult.Outcome}): {evalResult.Reason}"],
                            DateTimeOffset.UtcNow), ct).ConfigureAwait(false);
                        return await GetOverviewAsync(sequence, command.RequestId,
                            error: $"留出集配对评测未通过（{evalResult.Outcome}）：{evalResult.Reason}", ct: ct).ConfigureAwait(false);
                    }

                    await RegisterValidatedCandidateAsync(candRecord.CampaignId, candRecord.Candidate, evalResult, candRecord.Delivery, ct).ConfigureAwait(false);
                    return await GetOverviewAsync(sequence, command.RequestId,
                        message: $"候选 {versionHash[..12]} 已通过独立开发集 + 一次性留出集配对评测，现已晋升为「待审批候选」，可点击「批准并激活」。", ct: ct).ConfigureAwait(false);
                }

                case "recover-cluster":
                {
                    var clusterId = command.TargetId?.Trim() ?? "";
                    var reason = command.Reason?.Trim() ?? "";
                    if (string.IsNullOrWhiteSpace(clusterId) || !IsSafeBundleSegment(clusterId))
                        return await GetOverviewAsync(sequence, command.RequestId, error: "缺少有效的聚类/工作项标识。", ct: ct).ConfigureAwait(false);
                    if (string.IsNullOrWhiteSpace(reason))
                        return await GetOverviewAsync(sequence, command.RequestId, error: "恢复中断认领必须填写操作理由。", ct: ct).ConfigureAwait(false);

                    var stamp = DateTimeOffset.UtcNow.ToString("yyyyMMddHHmmssfff");
                    var recovered = 0;
                    var clusterDir = Path.GetFullPath(Path.Combine(_root, "clusters", clusterId));
                    if (Directory.Exists(clusterDir))
                    {
                        var claim = Path.Combine(clusterDir, "claim.json");
                        var res = Path.Combine(clusterDir, "result.json");
                        if (File.Exists(claim) && !File.Exists(res))
                        {
                            File.Move(claim, Path.Combine(clusterDir, $"claim.recovered-{stamp}.json"), overwrite: false);
                            Publish(Path.Combine(clusterDir, $"recovery-{stamp}.json"),
                                JsonSerializer.SerializeToUtf8Bytes(new { clusterId, reason = HarnessEvidenceRedaction.Redact(reason), at = DateTimeOffset.UtcNow }, IndentedJson), overwrite: true);
                            recovered++;
                        }
                    }
                    if (recovered == 0)
                        return await GetOverviewAsync(sequence, command.RequestId, error: $"未找到可恢复的中断认领（已完成项禁止重置）：{clusterId}", ct: ct).ConfigureAwait(false);
                    return await GetOverviewAsync(sequence, command.RequestId, message: $"已归档并释放中断认领 {clusterId}，下次调度可重新处理。", ct: ct).ConfigureAwait(false);
                }

                case "approve-activate":
                {
                    var bundleName = command.TargetId?.Trim() ?? "";
                    var versionHash = command.VersionHash?.Trim() ?? "";
                    var reason = command.Reason?.Trim() ?? "";
                    if (string.IsNullOrWhiteSpace(bundleName) || string.IsNullOrWhiteSpace(versionHash))
                        return await GetOverviewAsync(sequence, command.RequestId, error: "缺少能力包名称或候选版本哈希。", ct: ct).ConfigureAwait(false);
                    if (string.IsNullOrWhiteSpace(reason))
                        return await GetOverviewAsync(sequence, command.RequestId, error: "宿主激活门禁拒绝：必须填写非空审批理由。", ct: ct).ConfigureAwait(false);
                    if (!IsSafeBundleSegment(bundleName) || !IsSafeBundleSegment(versionHash))
                        return await GetOverviewAsync(sequence, command.RequestId, error: "能力包名称或版本哈希格式无效（禁止路径穿越）。", ct: ct).ConfigureAwait(false);

                    var candidatesRoot = Path.GetFullPath(Path.Combine(_bundlesRoot, "candidates"));
                    var candidatePath = Path.GetFullPath(Path.Combine(candidatesRoot, bundleName, versionHash + ".json"));
                    if (!candidatePath.StartsWith(candidatesRoot + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                        return await GetOverviewAsync(sequence, command.RequestId, error: "候选路径越界，已拒绝激活。", ct: ct).ConfigureAwait(false);
                    if (!File.Exists(candidatePath))
                        return await GetOverviewAsync(sequence, command.RequestId, error: "未找到通过评测的候选记录，禁止绕过评测直接激活。", ct: ct).ConfigureAwait(false);

                    var candidateRecord = JsonSerializer.Deserialize<ValidatedCandidateRecord>(
                        await File.ReadAllBytesAsync(candidatePath, ct).ConfigureAwait(false), Json)
                        ?? throw new InvalidDataException("候选评测记录无效。");

                    if (!Guid.TryParseExact(candidateRecord.Evaluation.RunId, "N", out _))
                        return await GetOverviewAsync(sequence, command.RequestId,
                            error: "审批门禁拒绝：候选评测记录缺少规范的 32 位 RunId（禁止绕过评测日志激活）。",
                            ct: ct).ConfigureAwait(false);

                    JsonElement recordedJournal;
                    try
                    {
                        recordedJournal = await _bundleStore.ReadRunJournalAsync(candidateRecord.Evaluation.RunId, ct).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
                    {
                        return await GetOverviewAsync(sequence, command.RequestId,
                            error: "审批门禁拒绝：未找到对应的评测运行日志（journal.json），禁止绕过真实评测激活。",
                            ct: ct).ConfigureAwait(false);
                    }

                    if (!recordedJournal.TryGetProperty("result", out var recordedResultEl)
                        || JsonSerializer.Deserialize<HarnessEvolutionResult>(recordedResultEl, Json) != candidateRecord.Evaluation)
                        return await GetOverviewAsync(sequence, command.RequestId,
                            error: "审批门禁拒绝：候选评测记录与 store 中落盘的 journal.json 不一致。",
                            ct: ct).ConfigureAwait(false);

                    var currentActive = await _bundleStore.GetActiveAsync(bundleName, ct).ConfigureAwait(false);
                    if (candidateRecord.Evaluation.Original is null)
                        return await GetOverviewAsync(sequence, command.RequestId,
                            error: "审批门禁拒绝：候选评测记录缺少基线版本标识。",
                            ct: ct).ConfigureAwait(false);
                    if (currentActive?.Version != candidateRecord.Evaluation.Original)
                    {
                        var evalHash = candidateRecord.Evaluation.Original.ContentHash[..Math.Min(12, candidateRecord.Evaluation.Original.ContentHash.Length)];
                        var activeHash = currentActive is null
                            ? "none"
                            : currentActive.Version.ContentHash[..Math.Min(12, currentActive.Version.ContentHash.Length)];
                        return await GetOverviewAsync(sequence, command.RequestId,
                            error: $"审批门禁拒绝：当前活动基线已变更（该候选基于 {evalHash} 评测，当前活动版本为 {activeHash}），请基于最新活动基线重新评测。",
                            ct: ct).ConfigureAwait(false);
                    }

                    var gate = CreateActivationGate(_bundleStore, (_, _) =>
                        Task.FromResult(new HarnessActivationDecision(true, reason)));
                    var activation = await gate.RequestActivationAsync(
                        candidateRecord.CampaignId,
                        candidateRecord.Candidate,
                        candidateRecord.Evaluation,
                        candidateRecord.Delivery,
                        ct).ConfigureAwait(false);

                    if (!activation.Activated)
                        return await GetOverviewAsync(sequence, command.RequestId, error: activation.Reason, ct: ct).ConfigureAwait(false);

                    ClearVersionTainted(bundleName, versionHash);
                    return await GetOverviewAsync(sequence, command.RequestId,
                        message: $"已通过宿主门禁激活 {bundleName}（修订版 #{activation.Activation?.Revision}），新会话将自动挂载生效。", ct: ct).ConfigureAwait(false);
                }

                case "rollback-bundle":
                {
                    var bundleName = command.TargetId?.Trim() ?? "";
                    var reason = command.Reason?.Trim() ?? "";
                    if (string.IsNullOrWhiteSpace(bundleName))
                        return await GetOverviewAsync(sequence, command.RequestId, error: "缺少能力包名称。", ct: ct).ConfigureAwait(false);
                    if (string.IsNullOrWhiteSpace(reason))
                        return await GetOverviewAsync(sequence, command.RequestId, error: "回滚必须填写理由。", ct: ct).ConfigureAwait(false);

                    var active = await _bundleStore.GetActiveAsync(bundleName, ct).ConfigureAwait(false);
                    if (active is null)
                        return await GetOverviewAsync(sequence, command.RequestId, error: $"能力包 {bundleName} 当前无活动版本。", ct: ct).ConfigureAwait(false);
                    if (active.PreviousVersion is null)
                        return await GetOverviewAsync(sequence, command.RequestId, error: $"能力包 {bundleName} 无可回滚的上一版本。", ct: ct).ConfigureAwait(false);

                    var rolled = await _bundleStore.RollbackAsync(bundleName, active.Revision, reason, ct).ConfigureAwait(false);
                    return await GetOverviewAsync(sequence, command.RequestId,
                        message: $"已回滚能力包 {bundleName} 至修订版 #{rolled.Revision}。", ct: ct).ConfigureAwait(false);
                }

                case "launch-campaign":
                {
                    var clusterId = command.TargetId?.Trim() ?? "";
                    var kind = command.CampaignKind?.Trim().ToLowerInvariant() ?? "";
                    var reason = command.Reason?.Trim() ?? "";
                    if (string.IsNullOrWhiteSpace(clusterId) || kind is not ("agentic-patch" or "meta-harness" or "executable-plugin"))
                        return await GetOverviewAsync(sequence, command.RequestId, error: "请指定有效的工单聚类与演练类型（agentic-patch、meta-harness 或 executable-plugin）。", ct: ct).ConfigureAwait(false);
                    if (string.IsNullOrWhiteSpace(reason))
                        return await GetOverviewAsync(sequence, command.RequestId, error: "显式发起演练必须填写操作理由。", ct: ct).ConfigureAwait(false);

                    var repoPath = string.IsNullOrWhiteSpace(command.RepositoryPath) ? null : Path.GetFullPath(command.RepositoryPath.Trim());
                    var hasGit = repoPath is not null && Directory.Exists(Path.Combine(repoPath, ".git"));
                    var status = repoPath is null ? "StagedOperatorRequest" : hasGit ? "ReadyForIsolatedClone" : "InvalidRepositoryPath";
                    if (status == "InvalidRepositoryPath")
                        return await GetOverviewAsync(sequence, command.RequestId, error: $"目标路径不是有效 Git 仓库：{repoPath}", ct: ct).ConfigureAwait(false);

                    var allowedFiles = (command.AllowedFiles ?? [])
                        .Where(f => !string.IsNullOrWhiteSpace(f))
                        .Select(f => f.Trim())
                        .Distinct(StringComparer.Ordinal)
                        .ToArray();
                    var checkCmd = command.CheckCommand?.Trim();
                    var canExecuteLive = hasGit
                        && allowedFiles.Length > 0
                        && !string.IsNullOrWhiteSpace(checkCmd)
                        && _engineOptions is { ApiKey.Length: > 0, Model.Length: > 0, BaseUrl.Length: > 0 };

                    var campaignId = Guid.NewGuid().ToString("N")[..12];
                    var record = new HarnessCampaignRecordInfo(
                        campaignId,
                        clusterId,
                        kind,
                        canExecuteLive ? "Running" : status,
                        HarnessEvidenceRedaction.Redact(reason),
                        repoPath,
                        DateTimeOffset.UtcNow,
                        Detail: canExecuteLive ? "Isolated campaign started in background clone." : null);
                    Directory.CreateDirectory(_campaignsRoot);
                    var recordPath = Path.Combine(_campaignsRoot, record.Id + ".json");
                    Publish(recordPath, JsonSerializer.SerializeToUtf8Bytes(record, IndentedJson), overwrite: true);

                    if (canExecuteLive)
                    {
                        var failureDesc = string.IsNullOrWhiteSpace(command.FailureSummary)
                            ? $"Cluster {clusterId}: {HarnessEvidenceRedaction.Redact(reason)}"
                            : HarnessEvidenceRedaction.Redact(command.FailureSummary.Trim());
                        var candidateCount = Math.Clamp(command.CandidateCount ?? 1, 1, 5);
                        var id = record.Id;
                        var task = Task.Run(async () =>
                        {
                            try
                            {
                                await ExecuteIsolatedCampaignAsync(
                                    record, recordPath, repoPath!, allowedFiles, checkCmd!, command.BuildCommand?.Trim(),
                                    failureDesc, candidateCount, command, _engineOptions!, _shutdownCts.Token).ConfigureAwait(false);
                            }
                            finally
                            {
                                _activeCampaigns.TryRemove(id, out _);
                            }
                        });
                        _activeCampaigns[id] = task;
                        return await GetOverviewAsync(sequence, command.RequestId,
                            message: $"已在隔离克隆启动真实 {kind} 演练（{record.Id}，候选数 {candidateCount}），完成后刷新查看 Diff / 待批候选。", ct: ct).ConfigureAwait(false);
                    }

                    return await GetOverviewAsync(sequence, command.RequestId,
                        message: $"已登记人工确认的 {kind} 演练（{record.Id}，状态 {status}），未自动修改工作区或激活任何版本。", ct: ct).ConfigureAwait(false);
                }

                default:
                    return await GetOverviewAsync(sequence, command.RequestId, error: $"不支持的审阅操作：{command.Action}", ct: ct).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            return await GetOverviewAsync(sequence, command.RequestId, error: ex.Message, ct: ct).ConfigureAwait(false);
        }
    }

    private async Task<Dictionary<string, StagedWorkOrderReview>> ReadReviewsAsync(CancellationToken ct)
    {
        var map = new Dictionary<string, StagedWorkOrderReview>(StringComparer.Ordinal);
        if (!Directory.Exists(_reviewsRoot)) return map;
        foreach (var file in Directory.EnumerateFiles(_reviewsRoot, "*.json"))
        {
            try
            {
                var item = JsonSerializer.Deserialize<StagedWorkOrderReview>(
                    await File.ReadAllBytesAsync(file, ct).ConfigureAwait(false), Json);
                if (item is not null && !string.IsNullOrWhiteSpace(item.ClusterId))
                    map[item.ClusterId] = item;
            }
            catch (Exception) { }
        }
        return map;
    }

    private async Task<IReadOnlyList<HarnessWorkOrderInfo>> ReadStagedWorkOrdersAsync(
        Dictionary<string, StagedWorkOrderReview> reviews, CancellationToken ct)
    {
        var list = new List<HarnessWorkOrderInfo>();
        var stagedRoot = Path.Combine(_intakeRoot, "staged");
        if (!Directory.Exists(stagedRoot)) return list;
        foreach (var lane in new[] { "application", "sdk" })
        {
            var dir = Path.Combine(stagedRoot, lane);
            if (!Directory.Exists(dir)) continue;
            foreach (var file in Directory.EnumerateFiles(dir, "*.json").OrderBy(p => p, StringComparer.Ordinal))
            {
                try
                {
                    using var doc = JsonDocument.Parse(await File.ReadAllBytesAsync(file, ct).ConfigureAwait(false));
                    var root = doc.RootElement;
                    var clusterId = root.TryGetProperty("clusterId", out var c) ? c.GetString() ?? Path.GetFileNameWithoutExtension(file) : Path.GetFileNameWithoutExtension(file);
                    var route = root.TryGetProperty("route", out var r) ? r.GetString() ?? lane : lane;
                    var signal = root.TryGetProperty("signal", out var s) ? s.GetString() ?? "" : "";
                    var sessions = root.TryGetProperty("sessions", out var se) && se.TryGetInt32(out var sc) ? sc : 0;
                    var workItems = root.TryGetProperty("workItems", out var wi) && wi.TryGetInt32(out var wc) ? wc : 0;
                    var failures = root.TryGetProperty("failureSummaries", out var fs) && fs.ValueKind == JsonValueKind.Array
                        ? fs.EnumerateArray().Select(x => x.GetString() ?? "").Where(x => x.Length > 0).ToArray()
                        : [];
                    var prompts = root.TryGetProperty("extractedTasks", out var et) && et.ValueKind == JsonValueKind.Array
                        ? et.EnumerateArray().Select(x => x.TryGetProperty("prompt", out var p) ? p.GetString() ?? "" : "").Where(x => x.Length > 0).ToArray()
                        : [];
                    var review = reviews.GetValueOrDefault(clusterId);
                    list.Add(new HarnessWorkOrderInfo(
                        clusterId, lane, route, signal, sessions, workItems,
                        review?.Status ?? "StagedForReview", file, failures, prompts, review?.Reason));
                }
                catch (Exception) { }
            }
        }
        return list;
    }

    private async Task<IReadOnlyList<HarnessBundleInfo>> ReadBundlesAsync(CancellationToken ct)
    {
        var list = new List<HarnessBundleInfo>();
        var versionsRoot = Path.Combine(_bundlesRoot, "versions");
        if (!Directory.Exists(versionsRoot)) return list;

        foreach (var bundleDir in Directory.GetDirectories(versionsRoot).OrderBy(p => p, StringComparer.Ordinal))
        {
            var name = Path.GetFileName(bundleDir);
            try
            {
                var active = await _bundleStore.GetActiveAsync(name, ct).ConfigureAwait(false);
                var versions = await _bundleStore.ListVersionsAsync(name, ct).ConfigureAwait(false);
                foreach (var version in versions)
                {
                    var bundle = await _bundleStore.ReadAsync(version, ct).ConfigureAwait(false);
                    var extAsset = bundle.Assets.SingleOrDefault(a => a.Kind == HarnessAssetKind.ExecutionExtension);
                    HarnessExtensionReference? ext = null;
                    if (extAsset is not null)
                    {
                        try { ext = JsonSerializer.Deserialize<HarnessExtensionReference>(extAsset.Content, Json); }
                        catch (Exception) { }
                    }
                    var isActive = active?.Version == version;
                    var candidatePath = Path.Combine(_bundlesRoot, "candidates", name, version.ContentHash + ".json");
                    string? campaignId = null;
                    string? evalStatus = null;
                    var canActivate = false;
                    var canEvaluate = false;
                    if (File.Exists(candidatePath))
                    {
                        try
                        {
                            var cand = JsonSerializer.Deserialize<ValidatedCandidateRecord>(
                                await File.ReadAllBytesAsync(candidatePath, ct).ConfigureAwait(false), Json);
                            if (cand is not null && cand.Candidate == version)
                            {
                                campaignId = cand.CampaignId;
                                evalStatus = cand.Evaluation.Outcome.ToString();
                                if (cand.Evaluation.Outcome is HarnessEvolutionOutcome.ValidatedCandidate or HarnessEvolutionOutcome.Promoted)
                                    canActivate = !isActive;
                                else if (cand.Evaluation.Outcome == HarnessEvolutionOutcome.IncompleteEvaluation)
                                    canEvaluate = !isActive;
                            }
                        }
                        catch (Exception) { }
                    }
                    list.Add(new HarnessBundleInfo(
                        name, version.ContentHash, version.ByteLength,
                        isActive, isActive ? active!.Revision : 0,
                        isActive ? active!.Reason : null,
                        isActive ? active!.ChangedAt : null,
                        ext?.Contract, ext?.PackageHash,
                        isActive && active!.PreviousVersion is not null,
                        canActivate, campaignId,
                        canEvaluate, active is null, evalStatus));
                }
            }
            catch (Exception) { }
        }
        return list;
    }

    private async Task<IReadOnlyList<HarnessCampaignRecordInfo>> ReadCampaignsAsync(CancellationToken ct)
    {
        var list = new List<HarnessCampaignRecordInfo>();
        if (!Directory.Exists(_campaignsRoot)) return list;
        foreach (var file in Directory.EnumerateFiles(_campaignsRoot, "*.json"))
        {
            try
            {
                var item = JsonSerializer.Deserialize<HarnessCampaignRecordInfo>(
                    await File.ReadAllBytesAsync(file, ct).ConfigureAwait(false), Json);
                if (item is not null) list.Add(item);
            }
            catch (Exception) { }
        }
        return list.OrderByDescending(c => c.CreatedAt).ToArray();
    }

    /// <summary>Awaits all currently running background isolated campaigns (used by host tests and clean shutdown).</summary>
    public async Task WaitForCampaignsAsync(CancellationToken ct = default)
    {
        var snapshot = _activeCampaigns.Values.ToArray();
        if (snapshot.Length > 0)
            await Task.WhenAll(snapshot).WaitAsync(ct).ConfigureAwait(false);
    }

    private async Task<IReadOnlyList<HarnessReflectionSummaryInfo>> ReadReflectionsAsync(CancellationToken ct)
    {
        var list = new List<HarnessReflectionSummaryInfo>();
        if (!Directory.Exists(_reflectionsRoot)) return list;
        foreach (var file in Directory.EnumerateFiles(_reflectionsRoot, "*.json"))
        {
            try
            {
                var entries = JsonSerializer.Deserialize<List<HarnessReflectionEntry>>(
                    await File.ReadAllBytesAsync(file, ct).ConfigureAwait(false), Json);
                if (entries is null) continue;
                foreach (var e in entries)
                {
                    list.Add(new HarnessReflectionSummaryInfo(
                        e.ScopeKey, e.CampaignId, e.Stage, e.Succeeded,
                        e.Hypothesis, e.FailureSummary, e.RecordedAtUtc));
                }
            }
            catch (Exception) { }
        }
        return list.OrderByDescending(r => r.RecordedAt).Take(20).ToArray();
    }

    private async Task ExecuteIsolatedCampaignAsync(
        HarnessCampaignRecordInfo initial,
        string recordPath,
        string repoPath,
        string[] allowedFiles,
        string checkCommand,
        string? buildCommand,
        string failureSummary,
        int candidateCount,
        ReviewHarnessCommand command,
        EngineOptions options,
        CancellationToken ct)
    {
        try
        {
            var head = await RunGitHeadAsync(repoPath, ct).ConfigureAwait(false);
            var cmdParts = SplitCommandLine(checkCommand);
            if (cmdParts.Count == 0) throw new InvalidOperationException("CheckCommand is empty.");
            var checks = new List<SdkRepositoryCheck>();
            if (!string.IsNullOrWhiteSpace(buildCommand))
            {
                var bParts = SplitCommandLine(buildCommand);
                if (bParts.Count > 0)
                    checks.Add(new("build", bParts[0], bParts.Skip(1).ToArray(), BaselineExpectedExitCode: 0, CandidateExpectedExitCode: 0, TimeoutSeconds: 120));
            }
            checks.Add(new("regression", cmdParts[0], cmdParts.Skip(1).ToArray(), BaselineExpectedExitCode: 1, CandidateExpectedExitCode: 0, TimeoutSeconds: 120));

            var providerConfig = new ChatProviderConfig
            {
                Name = "desktop-harness",
                Protocol = options.Protocol,
                BaseUrl = options.BaseUrl,
                Model = options.Model,
                MessagesPath = options.MessagesPath
            };
            using var http = OutboundHttp.Create(Warn, TimeSpan.FromMinutes(5));
            var client = ChatClientFactory.Create(providerConfig, options.ApiKey!, http);
            using var disposableClient = client as IDisposable;

            var plan = new SdkPatchValidationPlan(repoPath, head, allowedFiles, checks)
            { RequireObservedImprovement = true };
            var failures = new Dictionary<string, string> { ["regression"] = failureSummary };
            var meter = (Microsoft.Extensions.AI.UsageDetails u) =>
                new HarnessResourceUsage((u.InputTokenCount ?? 0) + (u.OutputTokenCount ?? 0), 0m, "USD");

            var workRoot = Path.Combine(_campaignsRoot, "runs", initial.Id);
            Directory.CreateDirectory(workRoot);
            var scopeKey = $"cluster:{initial.ClusterId}:{initial.Kind}";
            var tournament = new HarnessTournamentOptions { CandidateCount = candidateCount, TotalMaxTokens = 120_000L * candidateCount };
            var agenticOpts = new AgenticPatchOptions { MaxToolRounds = 16, MaxTokens = 120_000, ReflectionScopeKey = scopeKey };

            HarnessCampaignRecordInfo finalRecord;
            if (initial.Kind == "executable-plugin")
            {
                var bundleName = string.IsNullOrWhiteSpace(command.BundleName)
                    ? "plugin-" + SanitizeFileSegment(initial.Id).ToLowerInvariant()
                    : command.BundleName.Trim().ToLowerInvariant();
                if (!IsSafeBundleSegment(bundleName))
                    throw new InvalidOperationException("BundleName 格式无效（禁止路径穿越）。");
                var artifactDir = string.IsNullOrWhiteSpace(command.ArtifactDirectory) ? "bin/Release/net11.0" : command.ArtifactDirectory.Trim();
                var entryPoint = command.EntryPoint?.Trim();
                var artifactFiles = (command.ArtifactFiles ?? []).Where(f => !string.IsNullOrWhiteSpace(f)).Select(f => f.Trim()).ToArray();
                if (string.IsNullOrWhiteSpace(entryPoint))
                    throw new InvalidOperationException("executable-plugin 战役需要提供 EntryPoint。");

                var validator = new SdkPatchValidator(Path.Combine(workRoot, "patches"));
                var agentic = new AgenticPatchCampaign(client, validator, meter);
                var result = await agentic.RunTournamentAsync(plan, failures, tournament, _reflectionLedger, agenticOpts, ct: ct).ConfigureAwait(false);
                if (result.Winner?.Validation is not { Outcome: SdkPatchValidationOutcome.ReviewReady, ImprovementObserved: true } val)
                {
                    finalRecord = initial with
                    {
                        Status = "PatchRejected",
                        OutputLocation = result.Winner?.GenerationDirectory ?? workRoot,
                        Detail = HarnessEvidenceRedaction.Redact(result.Reason)
                    };
                }
                else
                {
                    var candidateRoot = Path.GetFullPath(Path.Combine(val.Directory, "candidate"));
                    var builtDir = ResolveConfinedDirectory(candidateRoot, artifactDir);
                    artifactFiles = ExpandArtifactInventory(builtDir, entryPoint, artifactFiles);
                    var extRef = await HarnessExtensionPackages.CreateAsync(
                        builtDir, entryPoint, artifactFiles, _packagesRoot,
                        HarnessExtensionContracts.AgentPlugin, ct).ConfigureAwait(false);

                    // Smoke-verify inside default E2 OutOfProcessWorker (or in-process opt-out) before registering as candidate!
                    var active = await _bundleStore.GetActiveAsync(bundleName, ct).ConfigureAwait(false);
                    HarnessBundle baseBundle;
                    HarnessBundleVersion baseVersion;
                    if (active is not null)
                    {
                        baseVersion = active.Version;
                        baseBundle = await _bundleStore.ReadAsync(baseVersion, ct).ConfigureAwait(false);
                    }
                    else
                    {
                        baseBundle = new HarnessBundle(bundleName, [
                            new(HarnessAssetKind.SystemPrompt, "main", "Use verified agent-plugin capabilities faithfully."),
                            new(HarnessAssetKind.ContextPolicy, "context", JsonSerializer.Serialize(new HarnessContextPolicy(128_000, 4096), Json)),
                            new(HarnessAssetKind.ToolPolicy, "tools", JsonSerializer.Serialize(new HarnessToolPolicy([]), Json)),
                            new(HarnessAssetKind.CompletionCheck, "checks", JsonSerializer.Serialize(new HarnessCompletionPolicy(["plugin_check"]), Json))
                        ]);
                        baseVersion = await _bundleStore.ImportAsync(baseBundle, ct).ConfigureAwait(false);
                    }

                    var probeCtx = new HarnessPluginContext($"probe-{initial.Id}", bundleName, baseVersion.ContentHash, extRef.PackageHash);
                    string pluginName;
                    string[] discoveredToolIds;
                    if (ConfiguredIsolationMode == HarnessPluginIsolationMode.OutOfProcessWorker)
                    {
                        await using var iso = await IsolatedHarnessPlugin.StartAsync(
                            _packagesRoot, extRef, probeCtx, new IsolatedPluginOptions { CallTimeout = TimeSpan.FromSeconds(15) }, ct).ConfigureAwait(false);
                        pluginName = iso.PluginName;
                        discoveredToolIds = iso.CreateProxyTools().Select(t => t.Descriptor.Id).Distinct(StringComparer.Ordinal).ToArray();
                    }
                    else
                    {
                        await using var loaded = await LoadedHarnessPlugin.LoadAsync(_packagesRoot, extRef, ct).ConfigureAwait(false);
                        pluginName = loaded.Plugin.Name;
                        discoveredToolIds = (loaded.Plugin.CreateTools(probeCtx) ?? []).Where(t => t is not null).Select(t => t.Descriptor.Id).Distinct(StringComparer.Ordinal).ToArray();
                    }

                    var candAssets = new List<HarnessAssetChange>
                    {
                        new(HarnessAssetKind.ExecutionExtension, "execution", JsonSerializer.Serialize(extRef, Json))
                    };
                    if (active is null && discoveredToolIds.Length > 0)
                        candAssets.Add(new(HarnessAssetKind.ToolPolicy, "tools", JsonSerializer.Serialize(new HarnessToolPolicy(discoveredToolIds), Json)));
                    var candBundle = HarnessBundleCompiler.Apply(baseBundle, new HarnessChangeProposal(
                        result.Winner.Hypothesis ?? $"Executable plugin campaign {initial.Id}", [], candAssets));
                    var candVersion = await _bundleStore.ImportAsync(candBundle, ct).ConfigureAwait(false);
                    // Two-clone patch verification + smoke-load is not an independent behavior/holdout evaluation.
                    var eval = new HarnessEvolutionResult(
                        initial.Id, HarnessEvolutionOutcome.IncompleteEvaluation, baseVersion, candVersion,
                        0, result.Attempts.Count, result.TotalUsage.Tokens ?? 0, result.TotalUsage.Cost ?? 0m,
                        $"Two-clone patch checks and {ConfiguredIsolationMode} smoke-load passed for {pluginName}, but independent behavior/holdout evaluation has not been executed; non-activatable review artifact only.");
                    await RegisterValidatedCandidateAsync(initial.Id, candVersion, eval, ct: ct).ConfigureAwait(false);

                    finalRecord = initial with
                    {
                        Status = "ReviewArtifactReady",
                        OutputLocation = val.Directory,
                        Detail = $"已打包并隔离冒烟验证 {pluginName}（候选 {candVersion.ContentHash[..12]}），但尚未完成独立行为/留出集评测，不能直接批准激活。"
                    };
                }
            }
            else if (initial.Kind == "meta-harness")
            {
                var deliveryDir = Path.Combine(workRoot, "deliveries");
                var meta = new MetaHarnessCampaign(workRoot, client, meter);
                var result = await meta.RunTournamentAsync(
                    "desktop-" + initial.Id,
                    plan,
                    failures,
                    tournament,
                    _reflectionLedger,
                    agenticOptions: agenticOpts,
                    delivery: new LocalMetaDraftDelivery(deliveryDir),
                    ct: ct).ConfigureAwait(false);
                var outLoc = result.Winner?.Draft is not null
                    ? Path.Combine(deliveryDir, result.Winner.Draft.PatchHash[..16].ToLowerInvariant())
                    : result.Winner?.Agentic.Validation?.Directory ?? workRoot;
                finalRecord = initial with
                {
                    Status = result.Stage,
                    OutputLocation = outLoc,
                    Detail = HarnessEvidenceRedaction.Redact(result.Reason)
                };
            }
            else
            {
                var validator = new SdkPatchValidator(Path.Combine(workRoot, "patches"));
                var agentic = new AgenticPatchCampaign(client, validator, meter);
                var result = await agentic.RunTournamentAsync(
                    plan,
                    failures,
                    tournament,
                    _reflectionLedger,
                    agenticOpts,
                    ct: ct).ConfigureAwait(false);
                var ok = result.Winner?.Validation is { Outcome: SdkPatchValidationOutcome.ReviewReady, ImprovementObserved: true };
                finalRecord = initial with
                {
                    Status = ok ? "ReviewReady" : "PatchRejected",
                    OutputLocation = result.Winner?.Validation?.Directory ?? result.Winner?.GenerationDirectory ?? workRoot,
                    Detail = HarnessEvidenceRedaction.Redact(result.Reason)
                };
            }

            Publish(recordPath, JsonSerializer.SerializeToUtf8Bytes(finalRecord, IndentedJson), overwrite: true);
        }
        catch (Exception ex)
        {
            var failed = initial with
            {
                Status = "Failed",
                Detail = HarnessEvidenceRedaction.Redact($"{ex.GetType().Name}: {ex.Message}")
            };
            Publish(recordPath, JsonSerializer.SerializeToUtf8Bytes(failed, IndentedJson), overwrite: true);
        }
    }

    private int CountReflectionScopes() =>
        Directory.Exists(_reflectionsRoot) ? Directory.EnumerateFiles(_reflectionsRoot, "*.json").Count() : 0;

    private sealed record LocalEvaluationTaskItem(
        string Id,
        string Prompt,
        string? ExpectedSubstring = null,
        string? ExpectedExact = null,
        string? ExpectedRegex = null,
        string? ExpectedJson = null,
        string? CheckCommand = null,
        string? WorkingDirectory = null);

    private sealed record LocalEvaluationTaskFile(
        IReadOnlyList<LocalEvaluationTaskItem>? Development = null,
        IReadOnlyList<LocalEvaluationTaskItem>? Validation = null);

    private static bool HasIndependentHostVerifier(LocalEvaluationTaskItem item) =>
        !string.IsNullOrEmpty(item.ExpectedSubstring)
        || !string.IsNullOrEmpty(item.ExpectedExact)
        || !string.IsNullOrEmpty(item.ExpectedRegex)
        || !string.IsNullOrEmpty(item.ExpectedJson)
        || !string.IsNullOrWhiteSpace(item.CheckCommand)
        || HarnessJsonTasks.Recognize(item.Prompt) is not null;

    private async Task<(IReadOnlyList<LocalEvaluationTaskItem> Dev, IReadOnlyList<LocalEvaluationTaskItem> Val)> LoadLocalEvaluationTasksAsync(CancellationToken ct)
    {
        var structuredPath = Path.Combine(_intakeRoot, "evaluation-tasks.json");
        if (File.Exists(structuredPath))
        {
            try
            {
                using var doc = JsonDocument.Parse(await File.ReadAllBytesAsync(structuredPath, ct).ConfigureAwait(false));
                if (doc.RootElement.ValueKind == JsonValueKind.Object)
                {
                    var parsed = doc.RootElement.Deserialize<LocalEvaluationTaskFile>(Json) ?? new();
                    return (parsed.Development ?? [], parsed.Validation ?? []);
                }
                if (doc.RootElement.ValueKind == JsonValueKind.Array)
                {
                    var arr = doc.RootElement.Deserialize<LocalEvaluationTaskItem[]>(Json) ?? [];
                    var half = arr.Length / 2;
                    return (arr[..half], arr[half..]);
                }
            }
            catch { }
        }

        var all = new List<LocalEvaluationTaskItem>();
        var draftsPath = Path.Combine(_intakeRoot, "draft-tasks.json");
        if (File.Exists(draftsPath))
        {
            try
            {
                var drafts = JsonSerializer.Deserialize<LocalEvaluationTaskItem[]>(await File.ReadAllBytesAsync(draftsPath, ct).ConfigureAwait(false), Json);
                if (drafts is not null)
                {
                    foreach (var t in drafts)
                        if (!string.IsNullOrWhiteSpace(t.Id) && !string.IsNullOrWhiteSpace(t.Prompt) && all.All(x => x.Id != t.Id))
                            all.Add(t);
                }
            }
            catch { }
        }
        var mid = all.Count / 2;
        return (all.Take(mid).ToArray(), all.Skip(mid).ToArray());
    }

    private sealed class DesktopPrebuiltOptimizer(HarnessBundle candidate, string hypothesis) : IHarnessBundleOptimizer
    {
        public Task<HarnessOptimizationProposal> ProposeAsync(HarnessOptimizationRequest request, CancellationToken cancellationToken)
        {
            var ids = request.Observations.Where(o => !o.Passed).Select(o => o.TaskId).Distinct(StringComparer.Ordinal).ToArray();
            if (ids.Length == 0) ids = request.Observations.Select(o => o.TaskId).Take(1).ToArray();
            return Task.FromResult(new HarnessOptimizationProposal(candidate, hypothesis, ids, new HarnessResourceUsage(1, 0m, "USD")));
        }
    }

    private sealed class DesktopPluginBundleEvaluator(
        Microsoft.Extensions.AI.IChatClient client,
        string packagesDir,
        HarnessPluginIsolationMode isolationMode,
        IReadOnlyDictionary<string, LocalEvaluationTaskItem> taskSpecs) : IHarnessBundleEvaluator
    {
        public async Task<HarnessTaskEvaluation> EvaluateAsync(HarnessEvaluationRequest request, CancellationToken ct)
        {
            var metering = new EvalMeterClient(client);
            var pinned = HarnessPluginRuntime.CreateEvaluationSession(request);
            var approver = new EvalApprover();
            var agentReq = new AgentRunRequest(request.TrialId, "eval-1", [], request.Task.Prompt, 6);
            var sb = new StringBuilder();
            var outcome = AgentRunOutcome.Failed;
            IReadOnlyList<HarnessCheckResult> hostChecks;
            IReadOnlyList<HarnessCheckResult> checks;
            Stopwatch sw;

            if (pinned.ExecutionExtension is { Contract: HarnessExtensionContracts.AgentPlugin } extRef)
            {
                if (isolationMode == HarnessPluginIsolationMode.InProcessCollectible)
                {
                    await using var loaded = await LoadedHarnessPlugin.LoadAsync(packagesDir, extRef, ct).ConfigureAwait(false);
                    var runtime = pinned.CreateRuntimeWithPlugin(loaded, metering, [], approver);
                    sw = Stopwatch.StartNew();
                    await foreach (var ev in runtime.RunAsync(agentReq, ct).ConfigureAwait(false))
                    {
                        if (ev is AgentEvent.TextDelta d) sb.Append(d.Text);
                        if (ev is AgentEvent.RunFinished f) outcome = f.Outcome;
                    }
                    hostChecks = await BuildHostChecksAsync(request.Task, sb.ToString(), outcome, request.TrialId, ct).ConfigureAwait(false);
                    var comp = await pinned.EvaluateCompletionWithPluginAsync(loaded, agentReq, outcome, sb.ToString(), hostChecks, ct).ConfigureAwait(false);
                    sw.Stop();
                    checks = FillRequiredChecks(pinned.Completion.RequiredChecks, MergeAuthoritativeHostChecks(hostChecks, comp.Checks), request.TrialId);
                }
                else
                {
                    var ctx = new HarnessPluginContext(request.TrialId, request.Bundle.Name, request.Version.ContentHash, extRef.PackageHash);
                    await using var isolated = await IsolatedHarnessPlugin.StartAsync(
                        packagesDir, extRef, ctx, new IsolatedPluginOptions { CallTimeout = TimeSpan.FromSeconds(20) }, ct).ConfigureAwait(false);
                    var runtime = pinned.CreateRuntimeWithIsolatedPlugin(isolated, metering, [], approver);
                    sw = Stopwatch.StartNew();
                    await foreach (var ev in runtime.RunAsync(agentReq, ct).ConfigureAwait(false))
                    {
                        if (ev is AgentEvent.TextDelta d) sb.Append(d.Text);
                        if (ev is AgentEvent.RunFinished f) outcome = f.Outcome;
                    }
                    hostChecks = await BuildHostChecksAsync(request.Task, sb.ToString(), outcome, request.TrialId, ct).ConfigureAwait(false);
                    var comp = await pinned.EvaluateCompletionWithIsolatedPluginAsync(isolated, agentReq, outcome, sb.ToString(), hostChecks, ct).ConfigureAwait(false);
                    sw.Stop();
                    checks = FillRequiredChecks(pinned.Completion.RequiredChecks, MergeAuthoritativeHostChecks(hostChecks, comp.Checks), request.TrialId);
                }
            }
            else
            {
                var runtime = pinned.CreateRuntime(metering, [], approver);
                sw = Stopwatch.StartNew();
                await foreach (var ev in runtime.RunAsync(agentReq, ct).ConfigureAwait(false))
                {
                    if (ev is AgentEvent.TextDelta d) sb.Append(d.Text);
                    if (ev is AgentEvent.RunFinished f) outcome = f.Outcome;
                }
                hostChecks = await BuildHostChecksAsync(request.Task, sb.ToString(), outcome, request.TrialId, ct).ConfigureAwait(false);
                sw.Stop();
                checks = FillRequiredChecks(pinned.Completion.RequiredChecks, hostChecks, request.TrialId);
            }

            var hostPassed = hostChecks.All(c => c.Passed);
            var allPassed = outcome == AgentRunOutcome.Completed && hostPassed && checks.All(c => c.Passed);
            if (outcome != AgentRunOutcome.Completed && checks.All(c => c.Passed))
                checks = [.. checks, new HarnessCheckResult("run_completed", false, request.TrialId)];
            var quality = !hostPassed
                ? 0m
                : (checks.Count == 0 ? (allPassed ? 1m : 0m) : (decimal)checks.Count(c => c.Passed) / checks.Count);
            var metrics = new HarnessTaskMetrics(quality, Math.Max(0.050m, (decimal)sw.Elapsed.TotalSeconds),
                new HarnessResourceUsage(Math.Max(1L, metering.TotalTokens), 0m, "USD"));
            return new HarnessTaskEvaluation(true, allPassed, checks, metrics, allPassed ? "ok" : "failed", request.TrialId);
        }

        private async Task<IReadOnlyList<HarnessCheckResult>> BuildHostChecksAsync(
            HarnessEvaluationTask task, string output, AgentRunOutcome outcome, string evidenceId, CancellationToken ct)
        {
            var results = new List<HarnessCheckResult>();
            taskSpecs.TryGetValue(task.Id, out var spec);
            if (spec is not null)
            {
                if (!string.IsNullOrEmpty(spec.ExpectedExact))
                    results.Add(new("host_expected_exact", string.Equals(output.Trim(), spec.ExpectedExact.Trim(), StringComparison.Ordinal), evidenceId));
                if (!string.IsNullOrEmpty(spec.ExpectedSubstring))
                    results.Add(new("host_expected_substring", output.Contains(spec.ExpectedSubstring, StringComparison.Ordinal), evidenceId));
                if (!string.IsNullOrEmpty(spec.ExpectedRegex))
                {
                    bool matched;
                    try { matched = Regex.IsMatch(output, spec.ExpectedRegex, RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, TimeSpan.FromSeconds(1)); }
                    catch { matched = false; }
                    results.Add(new("host_expected_regex", matched, evidenceId));
                }
                if (!string.IsNullOrEmpty(spec.ExpectedJson))
                {
                    var graded = new HarnessRubric("json", true, []).Grade(spec.ExpectedJson, output.Trim(), evidenceId);
                    results.Add(new("host_expected_json", graded.All(c => c.Passed), evidenceId));
                }
                if (!string.IsNullOrWhiteSpace(spec.CheckCommand))
                {
                    var passed = await RunHostCheckCommandAsync(spec, output, outcome, ct).ConfigureAwait(false);
                    results.Add(new("host_check_command", passed, evidenceId));
                }
            }
            if (results.Count == 0 && HarnessJsonTasks.Recognize(task.Prompt) is { } jsonExample)
            {
                var graded = new HarnessRubric("json", true, []).Grade(jsonExample.Reference, output.Trim(), evidenceId);
                results.Add(new("host_json_reference", graded.All(c => c.Passed), evidenceId));
            }
            return results;
        }

        private static async Task<bool> RunHostCheckCommandAsync(
            LocalEvaluationTaskItem spec, string output, AgentRunOutcome outcome, CancellationToken ct)
        {
            var parts = SplitEvalCommandLine(spec.CheckCommand!);
            if (parts.Count == 0) return false;
            var tempOutput = Path.Combine(Path.GetTempPath(), $"dougong-desktop-eval-out-{Guid.NewGuid():N}.txt");
            try
            {
                await File.WriteAllTextAsync(tempOutput, output, Encoding.UTF8, ct).ConfigureAwait(false);
                var psi = new ProcessStartInfo(parts[0])
                {
                    WorkingDirectory = string.IsNullOrWhiteSpace(spec.WorkingDirectory) ? Environment.CurrentDirectory : Path.GetFullPath(spec.WorkingDirectory),
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false
                };
                foreach (var a in parts.Skip(1)) psi.ArgumentList.Add(a);
                foreach (var key in psi.Environment.Keys.ToArray())
                {
                    if (key.StartsWith("DOUGONG_PROVIDER", StringComparison.OrdinalIgnoreCase)
                        || key.EndsWith("_API_KEY", StringComparison.OrdinalIgnoreCase)
                        || key.StartsWith("DOTNET_STARTUP_HOOKS", StringComparison.OrdinalIgnoreCase)
                        || key.StartsWith("CORECLR_PROFILER", StringComparison.OrdinalIgnoreCase)
                        || key.StartsWith("COR_PROFILER", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(key, "LD_PRELOAD", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(key, "DYLD_INSERT_LIBRARIES", StringComparison.OrdinalIgnoreCase))
                        psi.Environment.Remove(key);
                }
                psi.Environment["DOUGONG_EVAL_TASK_ID"] = spec.Id;
                psi.Environment["DOUGONG_EVAL_OUTCOME"] = outcome.ToString();
                psi.Environment["DOUGONG_EVAL_OUTPUT_FILE"] = tempOutput;

                using var proc = Process.Start(psi);
                if (proc is null) return false;
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(30));
                try
                {
                    var stdoutTask = proc.StandardOutput.ReadToEndAsync(timeout.Token);
                    var stderrTask = proc.StandardError.ReadToEndAsync(timeout.Token);
                    await proc.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
                    await Task.WhenAll(stdoutTask, stderrTask).ConfigureAwait(false);
                    return proc.ExitCode == 0;
                }
                catch
                {
                    try { proc.Kill(entireProcessTree: true); } catch { }
                    return false;
                }
            }
            finally
            {
                try { if (File.Exists(tempOutput)) File.Delete(tempOutput); } catch { }
            }
        }

        private static List<string> SplitEvalCommandLine(string command)
        {
            var parts = new List<string>();
            var current = new StringBuilder();
            var inQuote = false;
            foreach (var ch in command)
            {
                if (ch == '"') { inQuote = !inQuote; continue; }
                if (char.IsWhiteSpace(ch) && !inQuote)
                {
                    if (current.Length > 0) { parts.Add(current.ToString()); current.Clear(); }
                    continue;
                }
                current.Append(ch);
            }
            if (current.Length > 0) parts.Add(current.ToString());
            return parts;
        }

        private static IReadOnlyList<HarnessCheckResult> MergeAuthoritativeHostChecks(
            IReadOnlyList<HarnessCheckResult> hostChecks, IReadOnlyList<HarnessCheckResult> pluginChecks)
        {
            var hostNames = hostChecks.Select(c => c.Name).ToHashSet(StringComparer.Ordinal);
            var merged = new List<HarnessCheckResult>(hostChecks.Count + pluginChecks.Count);
            merged.AddRange(hostChecks);
            foreach (var check in pluginChecks)
            {
                if (!hostNames.Contains(check.Name) && !check.Name.StartsWith("host_", StringComparison.Ordinal))
                    merged.Add(check);
            }
            return merged;
        }

        private static IReadOnlyList<HarnessCheckResult> FillRequiredChecks(
            IReadOnlyList<string> required, IReadOnlyList<HarnessCheckResult> actual, string evidenceId)
        {
            var list = actual.Select(c => string.IsNullOrWhiteSpace(c.EvidenceId) ? c with { EvidenceId = evidenceId } : c).ToList();
            foreach (var req in required)
                if (!list.Any(c => c.Name == req))
                    list.Add(new HarnessCheckResult(req, false, evidenceId));
            if (list.Count == 0)
                list.Add(new HarnessCheckResult("turn_completed", true, evidenceId));
            return list;
        }
    }

    private sealed class EvalApprover : IToolApprover
    {
        public ValueTask<ToolApprovalDecision> RequestApprovalAsync(ToolApprovalRequest request, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(ToolApprovalDecision.Allow("Isolated evaluation trial"));
    }

    private sealed class EvalMeterClient(Microsoft.Extensions.AI.IChatClient inner) : Microsoft.Extensions.AI.DelegatingChatClient(inner)
    {
        private long _tokens;
        public long TotalTokens => Interlocked.Read(ref _tokens);

        public override async IAsyncEnumerable<Microsoft.Extensions.AI.ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<Microsoft.Extensions.AI.ChatMessage> messages,
            Microsoft.Extensions.AI.ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await foreach (var update in base.GetStreamingResponseAsync(messages, options, cancellationToken).ConfigureAwait(false))
            {
                foreach (var u in update.Contents.OfType<Microsoft.Extensions.AI.UsageContent>())
                {
                    var count = u.Details.TotalTokenCount ?? ((u.Details.InputTokenCount ?? 0) + (u.Details.OutputTokenCount ?? 0));
                    if (count > 0) Interlocked.Add(ref _tokens, count);
                }
                yield return update;
            }
        }
    }

    private static async Task<string> ResolveRemoteBranchTipAsync(string repo, string remoteUrl, string baseBranch, CancellationToken ct)
    {
        var psi = new ProcessStartInfo("git") { WorkingDirectory = repo, RedirectStandardOutput = true, RedirectStandardError = true };
        psi.ArgumentList.Add("ls-remote");
        psi.ArgumentList.Add(remoteUrl);
        psi.ArgumentList.Add("refs/heads/" + baseBranch);
        psi.Environment["GIT_TERMINAL_PROMPT"] = "0";
        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start git ls-remote.");
        var stdout = await proc.StandardOutput.ReadToEndAsync(ct).ConfigureAwait(false);
        var stderr = await proc.StandardError.ReadToEndAsync(ct).ConfigureAwait(false);
        await proc.WaitForExitAsync(ct).ConfigureAwait(false);
        if (proc.ExitCode != 0 || string.IsNullOrWhiteSpace(stdout))
            throw new InvalidOperationException($"无法获取远端分支 '{baseBranch}' 最新提交：{stderr.Trim()}");
        var tab = stdout.IndexOf('\t');
        var sha = (tab > 0 ? stdout[..tab] : stdout).Trim();
        if (sha.Length != 40 || !sha.All(char.IsAsciiHexDigit))
            throw new InvalidOperationException($"远端分支 '{baseBranch}' 返回了无效提交哈希：{sha}");
        return sha.ToLowerInvariant();
    }

    private static async Task<string> RunGitHeadAsync(string repo, CancellationToken ct)
    {
        var psi = new ProcessStartInfo("git") { WorkingDirectory = repo, RedirectStandardOutput = true, RedirectStandardError = true };
        psi.ArgumentList.Add("rev-parse");
        psi.ArgumentList.Add("HEAD");
        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start git.");
        var stdout = await proc.StandardOutput.ReadToEndAsync(ct).ConfigureAwait(false);
        var stderr = await proc.StandardError.ReadToEndAsync(ct).ConfigureAwait(false);
        await proc.WaitForExitAsync(ct).ConfigureAwait(false);
        if (proc.ExitCode != 0) throw new InvalidOperationException($"git rev-parse HEAD failed: {stderr.Trim()}");
        return stdout.Trim();
    }

    private static List<string> SplitCommandLine(string command)
    {
        var parts = new List<string>();
        var current = new StringBuilder();
        var inQuote = false;
        foreach (var ch in command)
        {
            if (ch == '"') { inQuote = !inQuote; continue; }
            if (char.IsWhiteSpace(ch) && !inQuote)
            {
                if (current.Length > 0) { parts.Add(current.ToString()); current.Clear(); }
                continue;
            }
            current.Append(ch);
        }
        if (current.Length > 0) parts.Add(current.ToString());
        return parts;
    }

    private static string SanitizeFileSegment(string value) =>
        Regex.Replace(value, "[^A-Za-z0-9_-]", "_");

    private static bool IsSafeBundleSegment(string value) =>
        !string.IsNullOrWhiteSpace(value)
        && value.Length <= 128
        && !value.Contains("..", StringComparison.Ordinal)
        && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.');

    private static string ResolveConfinedDirectory(string rootDir, string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath) || Path.IsPathRooted(relativePath))
            throw new InvalidDataException("ArtifactDirectory 必须是候选克隆内的相对路径。");
        var fullRoot = Path.GetFullPath(rootDir);
        var fullTarget = Path.GetFullPath(Path.Combine(fullRoot, relativePath));
        if (!string.Equals(fullTarget, fullRoot, StringComparison.Ordinal)
            && !fullTarget.StartsWith(fullRoot + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw new InvalidDataException("ArtifactDirectory 越出了已验证的候选克隆目录。");
        for (var probe = fullTarget; probe.Length > fullRoot.Length; probe = Path.GetDirectoryName(probe)!)
        {
            if (Directory.Exists(probe) && new DirectoryInfo(probe).LinkTarget is not null)
                throw new InvalidDataException("ArtifactDirectory 禁止穿越符号链接。");
        }
        return fullTarget;
    }

    private static readonly HashSet<string> SharedHostAssemblies = new(StringComparer.OrdinalIgnoreCase)
    {
        "Dougong.Agent.dll",
        "Dougong.Evolution.dll",
        "Microsoft.Extensions.AI.Abstractions.dll",
    };

    public static string[] ExpandArtifactInventory(string builtDir, string entryPoint, string[] artifactFiles)
    {
        if (string.IsNullOrWhiteSpace(entryPoint))
            throw new InvalidDataException("executable-plugin 产物清单必须包含入口程序集。");

        if (artifactFiles.Length > 0)
        {
            var explicitNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var raw in artifactFiles)
            {
                var name = raw.Trim();
                if (!IsPlainArtifactFileName(name))
                    throw new InvalidDataException($"executable-plugin 产物文件名无效：{name}");
                explicitNames.Add(name);
            }
            if (!explicitNames.Contains(entryPoint))
                explicitNames.Add(entryPoint);
            if (explicitNames.Count > 32)
                throw new InvalidDataException("executable-plugin 产物文件超过 32 个上限。");
            return explicitNames.Order(StringComparer.Ordinal).ToArray();
        }

        var discovered = new List<string>();
        if (Directory.Exists(builtDir))
        {
            foreach (var path in Directory.EnumerateFiles(builtDir).Order(StringComparer.Ordinal))
            {
                var name = Path.GetFileName(path);
                if (!IsAutoDiscoverableArtifactName(name) || new FileInfo(path).LinkTarget is not null)
                    continue;
                discovered.Add(name);
            }
        }

        var names = new HashSet<string>(discovered, StringComparer.OrdinalIgnoreCase);
        if (!names.Contains(entryPoint))
        {
            var entryPath = Path.Combine(builtDir, entryPoint);
            if (!File.Exists(entryPath) || new FileInfo(entryPath).LinkTarget is not null)
                throw new InvalidDataException($"executable-plugin 入口程序集不存在或为符号链接：{entryPoint}");
            names.Add(entryPoint);
        }
        if (names.Count > 32)
            throw new InvalidDataException($"executable-plugin 自动发现的产物文件数 ({names.Count}) 超过 32 个上限，请显式指定 ArtifactFiles。");
        return names.Order(StringComparer.Ordinal).ToArray();
    }

    private static bool IsPlainArtifactFileName(string name) =>
        !string.IsNullOrWhiteSpace(name)
        && name.Length <= 128
        && name is not ("." or "..")
        && !name.Equals("manifest.json", StringComparison.OrdinalIgnoreCase)
        && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_');

    private static bool IsAutoDiscoverableArtifactName(string name) =>
        IsPlainArtifactFileName(name)
        && !SharedHostAssemblies.Contains(name)
        && !name.StartsWith("appsettings", StringComparison.OrdinalIgnoreCase)
        && (name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith(".deps.json", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith(".runtimeconfig.json", StringComparison.OrdinalIgnoreCase));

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
            pluginAutoRollbacks = _pluginAutoRollbacks,
            isolationMode = ConfiguredIsolationMode.ToString(),
            reflectionScopes = CountReflectionScopes(),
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
        _shutdownCts.Cancel();
        var running = _activeCampaigns.Values.ToArray();
        if (running.Length > 0)
        {
            try { await Task.WhenAll(running).WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false); }
            catch { }
        }
        ChatEvolution[] services;
        lock (_services) services = _services.Values.ToArray();
        foreach (var service in services) await service.DisposeAsync();
        ChatQuality[] workers;
        lock (_quality) workers = _quality.Values.ToArray();
        foreach (var worker in workers) await worker.DisposeAsync();
        _updates.Writer.TryComplete();
        await _worker.ConfigureAwait(false);
        _diagnoserClient?.Dispose();
        _diagnoserHttp?.Dispose();
        _intakeGate.Dispose();
        _rollbackGate.Dispose();
        _shutdownCts.Dispose();
    }
}
