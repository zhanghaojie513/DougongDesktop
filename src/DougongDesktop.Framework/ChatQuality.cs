using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using System.Text.RegularExpressions;
using Dougong.Agent;
using Dougong.Ai;
using Dougong.Evolution;
using Microsoft.Extensions.AI;

namespace DougongDesktop.Framework;

internal sealed class ChatQuality : IAsyncDisposable
{
    private readonly bool _text;
    private string Name => _text ? "chat-word-count" : "chat-statistics";
    private string[] Fields => _text ? ChatStatistics.TextFields : ChatStatistics.Fields;
    private readonly string _root;
    private readonly HarnessBundleStore _store;
    private readonly ChatProtocol _protocol;
    private readonly string? _effort = BuiltInPluginsConfigStore.Current.ReasoningEffort;
    private bool ConfigurationMatches => _effort == BuiltInPluginsConfigStore.Current.ReasoningEffort;
    private readonly Channel<Sample> _queue = Channel.CreateBounded<Sample>(64);
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _worker;
    private readonly SemaphoreSlim _init = new(1);
    private sealed record Sample(ChatStatistics Task, HarnessBundleBinding Binding, HarnessTaskEvaluation Score, IChatClient Client);
    private sealed record Health(long Revision, bool[] Window);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private HarnessBundle Baseline => new(Name, [
        new(HarnessAssetKind.SystemPrompt,"main",_text ? ChatStatistics.TextInstruction : ChatStatistics.Instruction),
        new(HarnessAssetKind.ContextPolicy,"context",JsonSerializer.Serialize(new HarnessContextPolicy(128000,8192))),
        new(HarnessAssetKind.ToolPolicy,"tools",JsonSerializer.Serialize(new HarnessToolPolicy([]))),
        new(HarnessAssetKind.CompletionCheck,"checks",JsonSerializer.Serialize(new HarnessCompletionPolicy([..Fields,"format"])))
    ]);

    internal ChatQuality(string root, ChatProtocol protocol, bool text)
    {
        _text = text;
        _root = root;
        _protocol = protocol;
        _store = new(Path.Combine(root, "store"));
        _worker = Task.Run(Pump);
    }

    internal static IAgentRuntime Wrap(Func<bool, ChatQuality> select, IAgentRuntime inner, IChatClient client, IAgentStore store) =>
        new Router(select, inner, client, store);

    private async Task<PinnedHarnessSession> Bind(string id, CancellationToken ct)
    {
        await _init.WaitAsync(ct);
        try
        {
            if (await _store.GetActiveAsync(Name, ct) == null)
            {
                var version = await _store.ImportAsync(Baseline, ct);
                await _store.ActivateAsync(version, 0, "Desktop chat baseline", ct);
            }
            return await _store.BindSessionAsync(ChatStatistics.Hash(id), Name, ct);
        }
        finally { _init.Release(); }
    }

    private sealed class Router(Func<bool, ChatQuality> select, IAgentRuntime inner, IChatClient client, IAgentStore store) : IAgentRuntime
    {
        public async IAsyncEnumerable<AgentEvent> RunAsync(AgentRunRequest request, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            var task = request.History.Count == 0 ? ChatStatistics.Parse(request.UserInput) : null;
            ChatQuality? owner = null;
            PinnedHarnessSession? session = null;
            if (task != null)
            {
                try
                {
                    owner = select(task.Text != null);
                    if (owner.ConfigurationMatches) session = await owner.Bind(request.SessionId, cancellationToken);
                }
                catch (Exception ex) when (!cancellationToken.IsCancellationRequested) { Warn(ex); }
            }
            if (task == null || session == null || owner == null)
            {
                // An explicit JSON-only request provides a format check, not a semantic verdict.
                // Leave the engine, tools and native completion semantics untouched.
                var format = Regex.Match(request.UserInput,
                    @"(?:只(?:需|能)?|仅)(?:输出|返回)\s*(?:一个)?\s*JSON\s*(对象|数组)?",
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
                var text = format.Success ? new StringBuilder() : null;
                var completed = false;
                await foreach (var item in inner.RunAsync(request, cancellationToken))
                {
                    if (text != null)
                    {
                        if (item is AgentEvent.ToolCallCompleted) text.Clear();
                        if (item is AgentEvent.TextDelta delta)
                        {
                            if (text.Length + delta.Text.Length > 262144) text = null;
                            else text.Append(delta.Text);
                        }
                        if (item is AgentEvent.RunFinished end) completed = end.Outcome == AgentRunOutcome.Completed;
                    }
                    yield return item;
                }
                if (text != null && completed && !cancellationToken.IsCancellationRequested)
                {
                    try { select(false).CheckJson(request, format.Groups[1].Value, text.ToString()); }
                    catch (Exception ex) { Warn(ex); }
                }
                yield break;
            }
            var evidence = ChatStatistics.Hash(request.SessionId + "|" + request.TurnId);
            var attempt = new Attempt(task, client, owner._protocol);
            await foreach (var item in attempt.Run(session, request, store, cancellationToken)) yield return item;
            if (cancellationToken.IsCancellationRequested || attempt.Cancelled) yield break;
            try
            {
                var score = attempt.Score(evidence);
                if (!owner._queue.Writer.TryWrite(new(task, session.Binding, score, client)))
                    Console.Error.WriteLine("[chat-quality] feedback queue unavailable");
            }
            catch (Exception ex) { Warn(ex); }
        }
    }

    private void CheckJson(AgentRunRequest request, string shape, string output)
    {
        bool valid = false;
        var kind = JsonValueKind.Undefined;
        try
        {
            using var document = JsonDocument.Parse(output);
            kind = document.RootElement.ValueKind;
            valid = shape switch
            {
                "对象" => kind == JsonValueKind.Object,
                "数组" => kind == JsonValueKind.Array,
                _ => true
            };
        }
        catch (JsonException) { }
        var id = ChatStatistics.Hash(request.SessionId + "|" + request.TurnId);
        var score = new { id, check = "json-format", shape, kind, valid, at = DateTimeOffset.UtcNow };
        Write(Path.Combine("format", id + ".json"), score);
        Write(Path.Combine("backups", "format", id + ".json"), score);
    }

    private sealed class NoTools : IToolApprover
    {
        public ValueTask<ToolApprovalDecision> RequestApprovalAsync(ToolApprovalRequest request, CancellationToken ct = default)
            => ValueTask.FromResult(ToolApprovalDecision.Deny("Standalone arithmetic"));
    }

    private sealed class Meter(IChatClient client, ChatProtocol protocol) : DelegatingChatClient(client)
    {
        internal int Requests;
        internal readonly List<long> Bills = [];
        internal bool Truncated;
        public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
            ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            if (++Requests > 12) throw new InvalidOperationException("Chat request budget exhausted");
            await foreach (var update in base.GetStreamingResponseAsync(messages, options, cancellationToken))
            {
                Truncated |= update.FinishReason == ChatFinishReason.Length;
                if (update.AdditionalProperties?.TryGetValue("dougong.terminal-signal", out var flag) == true && flag is true &&
                    update.Contents.OfType<UsageContent>().SingleOrDefault()?.Details is { InputTokenCount: >= 0, OutputTokenCount: >= 0 } usage)
                {
                    var extra = protocol == ChatProtocol.AnthropicMessages ?
                        (usage.CachedInputTokenCount ?? 0) + (usage.AdditionalCounts?.GetValueOrDefault("anthropic.cache_creation_input_tokens") ?? 0) : 0;
                    Bills.Add(checked(usage.InputTokenCount.Value + usage.OutputTokenCount.Value + extra));
                }
                yield return update;
            }
        }
    }

    private sealed class Attempt(ChatStatistics task, IChatClient client, ChatProtocol protocol)
    {
        private readonly Meter _meter = new(client, protocol);
        private readonly Stopwatch _watch = new();
        private readonly StringBuilder _answer = new();
        private AgentRunOutcome? _outcome;
        internal bool Cancelled => _outcome == AgentRunOutcome.Cancelled;

        internal async IAsyncEnumerable<AgentEvent> Run(PinnedHarnessSession session, AgentRunRequest request, IAgentStore? store,
            [EnumeratorCancellation] CancellationToken ct)
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(TimeSpan.FromSeconds(420));
            _watch.Start();
            var runtime = session.CreateRuntime(_meter, [], new NoTools(), store, task.Calculation(session.Bundle));
            await foreach (var item in runtime.RunAsync(request, deadline.Token))
            {
                if (item is AgentEvent.TextDelta text) _answer.Append(text.Text);
                if (item is AgentEvent.RunFinished end) _outcome = end.Outcome;
                yield return item;
            }
            _watch.Stop();
        }

        internal HarnessTaskEvaluation Score(string id)
        {
            var checks = task.Grade(_answer.ToString(), id);
            var metered = _meter.Requests > 0 && _meter.Requests == _meter.Bills.Count;
            var complete = _outcome == AgentRunOutcome.Completed && metered && !_meter.Truncated;
            var passed = complete && checks.All(c => c.Passed);
            return new(complete, passed, [.. checks, new("not-truncated", !_meter.Truncated, id)],
                new(passed ? 1 : 0, (decimal)_watch.Elapsed.TotalSeconds, new(metered ? _meter.Bills.Sum() : null, null, "PLAN")),
                string.Join(",", checks.Where(c => !c.Passed).Select(c => c.Name)), id)
            {
                ExecutionEvidence = JsonSerializer.SerializeToElement(new
                {
                    nativeOutcome = _outcome,
                    requests = _meter.Requests,
                    bills = _meter.Bills,
                    truncated = _meter.Truncated,
                    outputHash = ChatStatistics.Hash(_answer.ToString())
                })
            };
        }
    }

    private sealed class Optimizer(ChatQuality owner) : IHarnessBundleOptimizer
    {
        public Task<HarnessOptimizationProposal> ProposeAsync(HarnessOptimizationRequest request, CancellationToken ct)
        {
            var failures = request.Observations.Where(r => r.Checks.Any(c => !c.Passed && owner.Fields.Contains(c.Name)))
                .Select(r => r.TaskId).Distinct().ToArray();
            var assets = request.CurrentBundle.Assets.ToList();
            if (failures.Length > 0) assets.Add(new(HarnessAssetKind.SystemPrompt, "calculator", owner._text ? ChatStatistics.TextPolicy : ChatStatistics.Policy));
            return Task.FromResult(new HarnessOptimizationProposal(new(owner.Name, assets),
                owner._text ? "Classify characters locally for observed counting errors" : "Use decimal aggregation for observed statistical errors", failures, new(0, null, "PLAN")));
        }
    }

    private sealed class Evaluator(ChatQuality owner, Dictionary<string, ChatStatistics> tasks, IChatClient client) : IHarnessBundleEvaluator
    {
        public async Task<HarnessTaskEvaluation> EvaluateAsync(HarnessEvaluationRequest r, CancellationToken ct)
        {
            if (!owner.ConfigurationMatches) throw new InvalidOperationException("Reasoning effort changed");
            var task = tasks[r.Task.Id];
            var dir = Path.Combine(owner._root, "trials", r.TrialId);
            var store = new HarnessBundleStore(dir);
            if (await store.ImportAsync(r.Bundle, ct) != r.Version) throw new InvalidDataException();
            await store.ActivateAsync(r.Version, 0, "Paired chat replay", ct);
            var session = await store.BindSessionAsync(r.TrialId, owner.Name, ct);
            var attempt = new Attempt(task, client, owner._protocol);
            await foreach (var _ in attempt.Run(session, new(r.TrialId, "chat", [], task.Prompt), null, ct)) { }
            return attempt.Score(r.TrialId);
        }
    }

    private void Write(string path, object value)
    {
        var full = Path.Combine(_root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        var temp = full + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(value, Json)); File.Move(temp, full, true); }
        finally { File.Delete(temp); }
    }

    private void Backup(string reason, HarnessBundleActivation active)
    {
        var dir = Path.Combine(_root, "backups", Guid.NewGuid().ToString("N"));
        var hashes = new Dictionary<string, string>();
        foreach (var kind in new[] { "store", "feedback", "claims", "decisions" })
        {
            var source = Path.Combine(_root, kind);
            if (!Directory.Exists(source)) continue;
            foreach (var file in Directory.EnumerateFiles(source, "*.json", SearchOption.AllDirectories))
            {
                var path = Path.GetRelativePath(_root, file);
                var dest = Path.Combine(dir, path);
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                File.Copy(file, dest);
                hashes[path] = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(dest)));
            }
        }
        var health = Path.Combine(_root, "health.json");
        if (File.Exists(health))
        {
            var copy = Path.Combine(dir, "health.json");
            File.Copy(health, copy);
            hashes["health.json"] = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(copy)));
        }
        Write(Path.Combine(dir, "manifest.json"), new { reason, active, hashes });
    }

    private static void Warn(Exception ex) => Console.Error.WriteLine("[chat-quality] " + ex.GetType().Name);
    private async Task Pump()
    {
        var ct = _stop.Token;
        var batch = new List<(ChatStatistics Task, bool Passed, bool Completed)>();
        long revision = 0;
        try
        {
            await foreach (var sample in _queue.Reader.ReadAllAsync(ct))
            {
                try
                {
                    var current = await _store.GetActiveAsync(Name, ct);
                    if (current == null || current.Revision != sample.Binding.ActivationRevision || current.Version != sample.Binding.Version) continue;
                    if (revision != current.Revision) { revision = current.Revision; batch.Clear(); }
                    var path = Path.Combine("feedback", sample.Score.EvidenceId + ".json");
                    if (File.Exists(Path.Combine(_root, path))) continue;
                    Write(path, new { sample.Task.Id, sample.Binding, sample.Score, at = DateTimeOffset.UtcNow });
                    var healthPath = Path.Combine(_root, "health.json");
                    var previous = File.Exists(healthPath) ? JsonSerializer.Deserialize<Health>(File.ReadAllBytes(healthPath), Json) : null;
                    var window = (previous?.Revision == revision ? previous.Window : []).Append(sample.Score.Passed).TakeLast(10).ToArray();
                    Write("health.json", new Health(revision, window));
                    if (current.PreviousVersion != null && current.Reason.StartsWith("Chat quality ", StringComparison.Ordinal))
                    {
                        if (window.Length == 10 && window.Count(p => !p) >= 3)
                        {
                            var restored = await _store.RollbackAsync(Name, revision, "Desktop chat health rollback", ct);
                            Write("decisions/rollback-" + revision + ".json", new { current, restored, window });
                            Backup("rollback", restored);
                        }
                        continue;
                    }
                    if (File.Exists(Path.Combine(_root, "claims", sample.Task.Id + ".json")) ||
                        batch.Any(t => t.Task.Id == sample.Task.Id)) continue;
                    batch.Add((sample.Task, sample.Score.Passed, sample.Score.Completed));
                    if (batch.Count < 12) continue;
                    var incomplete = batch.Any(t => !t.Completed);
                    var failures = batch.Skip(2).Count(t => !t.Passed);
                    var frozen = batch.Select(t => t.Task).ToArray();
                    batch.Clear();
                    // Assignment is chronological, before consulting any scores. The first two never enter development.
                    var set = Guid.NewGuid().ToString("N");
                    foreach (var task in frozen) Write(Path.Combine("claims", task.Id + ".json"), new { set });
                    if (incomplete || failures < 3 || window.Length != 10 || window.Count(p => !p) < 3)
                    {
                        Write("decisions/" + set + ".json", new
                        {
                            set, reason = incomplete ? "incomplete" : "below-trigger",
                            development = frozen.Skip(2).Select(t => t.Id), holdout = frozen.Take(2).Select(t => t.Id)
                        });
                        continue;
                    }
                    var held = frozen.Take(2).ToArray();
                    var development = frozen.Skip(2).ToArray();
                    static HarnessEvaluationTask Ref(ChatStatistics t) => new(t.Id, "中文统计问答，复算五项统计值");
                    var plan = new HarnessEvolutionPlan(Name, set, Name + "-v1", development.Select(Ref).ToArray(), held.Select(Ref).ToArray())
                    {
                        ValidationEvidenceIds = held.Select(t => t.Id).ToArray(),
                        Repeats = 1,
                        MaximumRounds = 1,
                        MaximumTaskExecutions = 24,
                        MaximumCampaignTokens = 3_000_000,
                        MaximumCampaignCost = null,
                        Currency = "PLAN",
                        Timeout = TimeSpan.FromHours(1),
                        Promotion = HarnessPromotionMode.CandidateOnly,
                        Gates = new() { MinimumDevelopmentQualityGain = .05m, MaximumDurationRatio = 1.5m, MaximumTokenRatio = 1.25m, RequireCostMetrics = false }
                    };
                    var engine = new HarnessEvolutionEngine(_store, new Optimizer(this), new Evaluator(this, frozen.ToDictionary(t => t.Id), sample.Client));
                    var result = await engine.RunAsync(plan, ct);
                    Write("decisions/" + set + ".json", new { plan, result });
                    Backup("evaluation", current);
                    if (!ConfigurationMatches || result.Outcome != HarnessEvolutionOutcome.ValidatedCandidate || result.Candidate == null || result.Original != current.Version) continue;
                    var journal = await _store.ReadRunJournalAsync(result.RunId, ct);
                    if (journal.GetProperty("stage").GetString() != "finished" ||
                        journal.GetProperty("result").Deserialize<HarnessEvolutionResult>(Json) != result) continue;
                    var active = await _store.ActivateAsync(result.Candidate, revision, "Chat quality " + result.RunId, ct);
                    Write("decisions/activation-" + active.Revision + ".json", active);
                    Backup("promoted", active);
                }
                catch (Exception ex) when (!ct.IsCancellationRequested) { Warn(ex); }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }

    public async ValueTask DisposeAsync()
    {
        _queue.Writer.TryComplete();
        _stop.CancelAfter(TimeSpan.FromSeconds(3));
        await _worker.ConfigureAwait(false);
        _stop.Dispose();
        _init.Dispose();
    }
}
