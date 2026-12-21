using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using Dougong.Agent;
using Dougong.Ai;
using Dougong.Evolution;
using Microsoft.Extensions.AI;

namespace DougongDesktop.Framework;

// Persistent evaluation is limited to explicit enrollment or host-enabled JSON and isolated edit tasks.
internal sealed class ChatEvolution : IAsyncDisposable
{
    private const string Live = "参与进化：";
    private const string Reserve = "预留验收：";
    private const string Prompt = "请按项目的 Keep a Changelog 约定将以下 Git 提交归入 Added、Fixed、Changed 三组。返回 JSON 对象，每组仅列短提交号，按原顺序，不遗漏，不附说明。";
    private const string Goal = "Semantic JSON object for release notes, required array fields Added, Fixed, Changed. " +
        "Use only conventional commit prefix before scope or colon: feat maps to Added, fix to Fixed, everything else to Changed, " +
        "including release, merge, docs and test even when subject mentions a fix. Use bare seven-character commit IDs, " +
        "retain input order within each group and include empty groups. Ignore whitespace and object key order.";
    private readonly string root;
    private readonly string key;
    private readonly ObservedModel model;
    private readonly HttpClient http;
    private readonly ChatProtocol protocol;
    private readonly CancellationTokenSource stop = new();
    private readonly Channel<bool> signals = Channel.CreateBounded<bool>(1);
    private readonly Task worker;
    private readonly SemaphoreSlim gate = new(1);
    private HarnessService? service;
    private readonly string? effort;
    private readonly bool direct;
    private readonly bool dailyJson;
    private const string EditPrefix = "开发验收：";
    private readonly bool editing;
    private static ProjectReceiptRecovery? receipts;
    private static readonly Lazy<HarnessProjectCatalog?> Projects = new(() =>
    {
        var path = Environment.GetEnvironmentVariable("DOUGONG_PROJECT_MANIFEST");
        if (string.IsNullOrWhiteSpace(path) || Environment.GetEnvironmentVariable("DOUGONG_CHAT_QUALITY") == "0") return null;
        try
        {
            if (!Path.IsPathFullyQualified(path) || new FileInfo(path).Length > 16 * 1024 * 1024 ||
                !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DOUGONG_EDIT_MANIFEST")))
                throw new InvalidDataException();
            var projects = JsonSerializer.Deserialize<HarnessProject[]>(File.ReadAllBytes(path))!;
            var history = Environment.GetEnvironmentVariable("DOUGONG_PROJECT_HISTORY");
            bool synthesize = Environment.GetEnvironmentVariable("DOUGONG_PROJECT_SYNTHESIS") == "1";
            var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
            T[]? Load<T>(string? file)
            {
                if (string.IsNullOrWhiteSpace(file)) return null;
                if (!Path.IsPathFullyQualified(file) || new FileInfo(file).Length > 4 * 1024 * 1024)
                    throw new InvalidDataException();
                return JsonSerializer.Deserialize<T[]>(File.ReadAllBytes(file), json) ?? throw new InvalidDataException();
            }
            var evidence = Load<HarnessRelationHistory>(history);
            var traces = Load<HarnessTaskEvaluation>(Environment.GetEnvironmentVariable("DOUGONG_PROJECT_TOOL_HISTORY"));
            var witnesses = Load<HarnessProjectWitness>(Environment.GetEnvironmentVariable("DOUGONG_PROJECT_WITNESSES"));
            bool requireGraph = Environment.GetEnvironmentVariable("DOUGONG_PROJECT_REQUIRE_GRAPH") == "1";
            var recovery = Load<HarnessTaskEvaluation>(Environment.GetEnvironmentVariable("DOUGONG_PROJECT_RECOVERY_HISTORY"));
            bool requireOpen = Environment.GetEnvironmentVariable("DOUGONG_PROJECT_REQUIRE_OPEN") == "1";
            var independent = Environment.GetEnvironmentVariable("DOUGONG_INDEPENDENT_CASES");
            var pin = Environment.GetEnvironmentVariable("DOUGONG_INDEPENDENT_SHA256");
            if (!string.IsNullOrEmpty(independent) || !string.IsNullOrEmpty(pin))
            {
#if DOUGONG_CONSENSUS_PREVIEW
                if (!requireOpen || !synthesize || requireGraph || traces == null || witnesses == null ||
                    recovery == null || evidence != null || string.IsNullOrWhiteSpace(independent) ||
                    !Path.IsPathFullyQualified(independent) || new FileInfo(independent).Length > 16777216 ||
                    string.IsNullOrWhiteSpace(pin)) throw new InvalidDataException();
                var independentCatalog=HarnessProjectCatalog.WithIndependentScoring(projects,File.ReadAllBytes(independent),pin,
                        structuralReview: Environment.GetEnvironmentVariable("DOUGONG_STRUCTURAL_REVIEW") == "1");
                var experience=Environment.GetEnvironmentVariable("DOUGONG_REPAIR_EXPERIENCE");
                var approved=Environment.GetEnvironmentVariable("DOUGONG_REPAIR_SHA256");
                if (experience!=null || approved!=null)
                {
                    if (experience==null || !Path.IsPathFullyQualified(experience) || new FileInfo(experience).Length>1048576 ||
                        string.IsNullOrEmpty(approved)) throw new InvalidDataException("Invalid repair experience.");
                    independentCatalog=projects.All(p=>p.Files.Count==2)
                        ? independentCatalog.WithModuleRepairs(File.ReadAllBytes(experience),approved)
                        : independentCatalog.WithRepairExperience(File.ReadAllBytes(experience),approved);
                }
                return independentCatalog.WithVerifiedToolFlow(traces,witnesses).WithRecoveryHistory(recovery);
#else
                throw new InvalidDataException("Independent scoring needs the SDK preview.");
#endif
            }
            if (requireOpen != projects.Any(p => p.OpenVerifier != null))
                throw new InvalidDataException("Explicit differential verifier mode required.");
#if DOUGONG_CONSENSUS_PREVIEW
            // Isolated diagnostics have no grading service or promotion path.
            if (requireOpen && ConsensusMode && !requireGraph && !synthesize && traces == null &&
                evidence == null && witnesses == null && recovery == null &&
                Environment.GetEnvironmentVariable("DOUGONG_PROJECT_REPAIR") == "1" &&
                projects.All(p => p.Tests.Length == 0 && p.OpenVerifier?.Consensus != null))
                return new HarnessProjectCatalog(projects);
#endif
            if (requireOpen || requireGraph || witnesses != null || recovery != null)
            {
                if (!synthesize || traces == null || witnesses == null)
                    throw new InvalidDataException("Project dependencies require synthesis and approved traces.");
                var flow = HarnessProjectCatalog.WithDataFlow(projects,traces,witnesses,evidence);
                if (requireGraph && !flow.HasCompleteGraphCoverage)
                    throw new InvalidDataException("Incomplete graph coverage.");
                if (recovery == null) return flow;
                var verified = flow.WithRecoveryHistory(recovery);
                receipts = ProjectReceiptRecovery.Load(projects,recovery);
                return verified;
            }
            var catalog = synthesize ? HarnessProjectCatalog.WithSynthesis(projects,evidence)
                : evidence != null ? HarnessProjectCatalog.WithInference(projects,evidence) : new HarnessProjectCatalog(projects);
            return traces == null ? catalog : catalog.WithToolHistory(traces);
        }
        catch (Exception ex) { Warn("Project manifest: " + ex.GetType().Name); return null; }
    });
    private static readonly Lazy<HarnessVerifierRequest[]?> Authoring = new(() =>
    {
        var file=Environment.GetEnvironmentVariable("DOUGONG_PROJECT_AUTHOR");
        if (string.IsNullOrWhiteSpace(file) || Environment.GetEnvironmentVariable("DOUGONG_CHAT_QUALITY")=="0") return null;
        try
        {
            if (!Path.IsPathFullyQualified(file) || new FileInfo(file).Length>1024*1024 ||
                !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DOUGONG_PROJECT_MANIFEST")) ||
                !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DOUGONG_EDIT_MANIFEST"))) return null;
            var rows=JsonSerializer.Deserialize<HarnessVerifierRequest[]>(File.ReadAllBytes(file))!;
            if(rows.Length is <1 or >128 || rows.Any(r=>!Regex.IsMatch(r.Id,@"\A[a-z0-9-]{1,64}\z")) ||
                rows.Select(r=>r.Id).Distinct().Count()!=rows.Length)return null;
            return rows;
        }
        catch(Exception ex){ Warn(ex.GetType().Name);return null; }
    });
    private static bool ConsensusMode => Environment.GetEnvironmentVariable("DOUGONG_PROJECT_CONSENSUS") == "1";
    internal static string EditScope => Authoring.Value!=null ? "author-verifier" : Projects.Value != null ? "code-project" : "code-edit";
    private static readonly Lazy<HarnessEditCatalog?> Catalog = new(() =>
    {
        var file = Environment.GetEnvironmentVariable("DOUGONG_EDIT_MANIFEST");
        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DOUGONG_PROJECT_MANIFEST")) || string.IsNullOrWhiteSpace(file) || Environment.GetEnvironmentVariable("DOUGONG_CHAT_QUALITY") == "0") return null;
        try
        {
            if (!Path.IsPathFullyQualified(file) || new FileInfo(file).Length > 16 * 1024 * 1024) throw new InvalidDataException();
            return new HarnessEditCatalog(JsonSerializer.Deserialize<HarnessEditCase[]>(File.ReadAllBytes(file))!);
        }
        catch (Exception ex) { Warn("Edit manifest: " + ex.GetType().Name); return null; }
    });
#if DOUGONG_CONSENSUS_PREVIEW
    private static readonly Lazy<RepositoryRepair?> Repository = new(() =>
    {
        var file=Environment.GetEnvironmentVariable("DOUGONG_REPOSITORY_BATCH");
        var pin=Environment.GetEnvironmentVariable("DOUGONG_REPOSITORY_SHA256");
        if(string.IsNullOrEmpty(file) || string.IsNullOrEmpty(pin) ||
            Environment.GetEnvironmentVariable("DOUGONG_CHAT_QUALITY")!="1") return null;
        try
        {
            if(!Path.IsPathFullyQualified(file) || new FileInfo(file).Length>4194304) return null;
            return new RepositoryRepair(File.ReadAllBytes(file),pin);
        }
        catch(Exception e) { Warn("Repository batch: "+e.GetType().Name); return null; }
    });
#endif
    internal static string? EditIdentity(string key) =>
#if DOUGONG_CONSENSUS_PREVIEW
        Repository.Value is {} repository ? ChatStatistics.Hash("repository-v1/"+key+repository.Digest) :
#endif
        Authoring.Value is {} requests ?
        ChatStatistics.Hash((ConsensusMode ? "consensus-v1/" : "author-v1/")+key+JsonSerializer.Serialize(requests)) : Projects.Value is { } p
        ? ChatStatistics.Hash("project-v1/"+key+p.Digest) : Catalog.Value is { } c ? ChatStatistics.Hash("edit-v1/"+key+c.Digest) : null;
    internal static bool JsonEnabled => Environment.GetEnvironmentVariable("DOUGONG_DAILY_JSON_REPLAY") == "1"
        && Environment.GetEnvironmentVariable("DOUGONG_CHAT_QUALITY") != "0";
    internal static string JsonIdentity(string key) => ChatStatistics.Hash("daily-json-v1/" + key);

    internal static string Identity(EngineOptions options, string? effort) => ChatStatistics.Hash(JsonSerializer.Serialize(new
    {
        version = 1,
        options.Model,
        options.BaseUrl,
        options.Protocol,
        options.MessagesPath,
        options.MaxOutputTokens,
        options.ContextWindowTokens,
        effort
    }));

    internal ChatEvolution(string directory, string identity, EngineOptions options, string? reasoning, bool json = false, bool edit = false)
    {
        dailyJson = json; editing = edit;
        root = directory;
        key = identity;
        protocol = options.Protocol;
        effort = reasoning;
        direct = protocol == ChatProtocol.AnthropicMessages && options.Model == "glm-5.3-flash" && effort == null;
        http = direct ? OutboundHttp.CreateWithHandler(new DirectMode(), Warn, TimeSpan.FromSeconds(420)) : OutboundHttp.Create(Warn, TimeSpan.FromSeconds(420));
        var config = new ChatProviderConfig
        {
            Name = "desktop-harness",
            Model = options.Model,
            BaseUrl = options.BaseUrl,
            Protocol = protocol,
            MessagesPath = options.MessagesPath
        };
        model = new ObservedModel(new ReasoningEffortChatClient(ChatClientFactory.Create(config, options.ApiKey!, http), () => effort));
        using (ExecutionContext.SuppressFlow()) worker = Task.Run(Pump);
        if (File.Exists(Path.Combine(root, "contract.json"))) signals.Writer.TryWrite(true);
    }

    // Only foreground model requests belong to the currently open IPC turn.
    private sealed class ObservedModel(IChatClient raw) : DelegatingChatClient(raw)
    {
        internal readonly AsyncLocal<HarnessLiveCapture?> Current = new();
        private IChatClient Target => Current.Value?.WrapClient(InnerClient) ?? InnerClient;
        public override Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
            => Target.GetResponseAsync(messages, options, cancellationToken);
        public override IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
            => Target.GetStreamingResponseAsync(messages, options, cancellationToken);
    }

    private static void Warn(string message) => Console.Error.WriteLine("[chat-evolution] " + message);
    private sealed class DirectMode : DelegatingHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var json = JsonNode.Parse(await request.Content!.ReadAsStringAsync(ct))!;
            json["thinking"] = new JsonObject { ["type"] = "disabled" };
            request.Content.Dispose();
            request.Content = new StringContent(json.ToJsonString(), Encoding.UTF8, "application/json");
            return await base.SendAsync(request, ct);
        }
    }
    private sealed class Deny : IToolApprover
    {
        public ValueTask<ToolApprovalDecision> RequestApprovalAsync(ToolApprovalRequest request, CancellationToken ct = default)
            => ValueTask.FromResult(ToolApprovalDecision.Deny("Tool-free classification"));
    }

    private HarnessResourceUsage Meter(UsageDetails u)
    {
        if (dailyJson || editing) return new(u.InputTokenCount >= 0 && u.OutputTokenCount >= 0 && u.TotalTokenCount > 0
            ? u.TotalTokenCount : null, null, "PLAN");
        var cache = protocol == ChatProtocol.AnthropicMessages ? (u.CachedInputTokenCount ?? 0) + (u.AdditionalCounts?.GetValueOrDefault("anthropic.cache_creation_input_tokens") ?? 0) : 0;
        return new(checked(u.InputTokenCount + u.OutputTokenCount + cache), null, "PLAN");
    }

    private async Task<HarnessService> Open(CancellationToken ct)
    {
        if (service != null) return service;
        if (editing && Projects.Value is { } projects) return service = await projects.OpenAsync(root,key,model,Meter,ct);
        if (editing) return service = await Catalog.Value!.OpenAsync(root,key,model,Meter,ct);
        if (dailyJson)
            return service = await HarnessService.OpenAsync(HarnessJsonTasks.Options(root, key), model, Meter, _ => [], new Deny(), ct);
        var baseline = new HarnessBundle("changelog", [
            new(HarnessAssetKind.SystemPrompt,"main","You are a release engineering assistant. Follow the user's format and conventional commit types."),
            new(HarnessAssetKind.ContextPolicy,"context",JsonSerializer.Serialize(new HarnessContextPolicy(128000,8192))),
            new(HarnessAssetKind.ToolPolicy,"tools",JsonSerializer.Serialize(new HarnessToolPolicy([]))),
            new(HarnessAssetKind.CompletionCheck,"checks",JsonSerializer.Serialize(new HarnessCompletionPolicy(["json","reference"])))]);
        var options = new HarnessServiceOptions(root, key, Goal, baseline,
            new("""{"Added":[],"Fixed":[],"Changed":["abc1234"]}""", ["""{ "Changed":["abc1234"],"Fixed":[],"Added":[] }"""], ["{}", """{"Added":[],"Fixed":["abc1234"],"Changed":[]}"""]));
        return service = await HarnessService.OpenAsync(options, model, Meter, _ => [], new Deny(), ct);
    }

    private static HarnessExample? Parse(string input)
    {
        if (input.Length > 16384) return null;
        var lines = input.ReplaceLineEndings("\n").TrimEnd().Split('\n');
        if (lines.Length is < 3 or > 65 || lines[0] != Prompt) return null;
        var groups = new Dictionary<string, List<string>> { { "Added", [] }, { "Fixed", [] }, { "Changed", [] } };
        var rows = new List<string>();
        var keys = new HashSet<string>();
        foreach (var line in lines.Skip(1))
        {
            var m = Regex.Match(line, @"\A([0-9a-f]{40})[ \t]+([a-z]{1,32})(?:\([^)]*\))?!?(?::.*)?\z", RegexOptions.NonBacktracking);
            if (!m.Success) return null;
            var hash = m.Groups[1].Value;
            if (!keys.Add(hash[..7])) return null;
            var type = m.Groups[2].Value;
            groups[type switch { "feat" => "Added", "fix" => "Fixed", _ => "Changed" }].Add(hash[..7]);
            // Never retain or replay commit messages, scopes or workspace paths.
            rows.Add(hash + "\t" + type + ":");
        }
        return new(ChatStatistics.Hash(string.Join("\n", keys.Order(StringComparer.Ordinal))), Prompt + "\n" + string.Join("\n", rows), JsonSerializer.Serialize(groups));
    }

    internal static IAgentRuntime Wrap(IAgentRuntime inner, IChatClient client, IAgentStore store, Func<ChatEvolution>? select, HarnessLiveCapture? capture, Func<ChatEvolution>? json = null, Func<ChatEvolution>? edit = null)
        => new Router(inner, client, store, select, capture, json, edit);

    private sealed class Router(IAgentRuntime inner, IChatClient client, IAgentStore store, Func<ChatEvolution>? select, HarnessLiveCapture? capture, Func<ChatEvolution>? json, Func<ChatEvolution>? edit) : IAgentRuntime
    {
        public IAsyncEnumerable<AgentEvent> RunAsync(AgentRunRequest request, CancellationToken cancellationToken = default)
        {
            var reserved = request.UserInput.StartsWith(Reserve, StringComparison.Ordinal);
            var explicitLive = request.UserInput.StartsWith(Live, StringComparison.Ordinal);
            var input = request.UserInput[(reserved ? Reserve.Length : explicitLive ? Live.Length : 0)..];
            var development = input.StartsWith(EditPrefix,StringComparison.Ordinal);
            HarnessExample? task = null;
#if DOUGONG_CONSENSUS_PREVIEW
            if (development && edit!=null && request.History.Count==0 && !reserved && !explicitLive &&
                Repository.Value!=null && Regex.IsMatch(input[EditPrefix.Length..],@"\A@repository/(baseline|candidate|active|preflight|binding|scope)/[a-z][a-z0-9-]{0,62}\z"))
                task=new HarnessExample(input[EditPrefix.Length..],input,"{}");
            else
#endif
            if (development && edit!=null && request.History.Count==0 && !reserved && !explicitLive &&
                Authoring.Value is {} requests && requests.Any(r=>input==EditPrefix+"@author/"+r.Id))
                task=new HarnessExample(input[EditPrefix.Length..],input,"{}");
            else if (development && edit != null && request.History.Count == 0 && !reserved && !explicitLive &&
                Projects.Value != null && receipts != null &&
                Regex.IsMatch(input[EditPrefix.Length..], @"\A@receipt/[0-9a-f]{32}\z"))
                task = new HarnessExample(input[EditPrefix.Length..],input,"{}");
            else if (development && edit != null && request.History.Count == 0 && !reserved && !explicitLive &&
                Projects.Value != null && Environment.GetEnvironmentVariable("DOUGONG_PROJECT_REPAIR")=="1" &&
                Regex.IsMatch(input[EditPrefix.Length..], @"\A@repair/[a-z0-9-]{1,64}\z"))
                task=new HarnessExample(input[EditPrefix.Length..],input,"{}");
            else if (development && edit != null && request.History.Count == 0 && input == EditPrefix+"@transfer" &&
                !reserved && !explicitLive && Projects.Value != null &&
                !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DOUGONG_PROJECT_TRANSFER")))
                task = new HarnessExample("@transfer",input,"{}");
            else if (development && edit != null && request.History.Count == 0)
            {
                try { var label = input[EditPrefix.Length..].Trim(); task = Projects.Value?.Example(label) ?? Catalog.Value?.Example(label); }
                catch (KeyNotFoundException) { }
            }
            else if (json != null && request.History.Count == 0) task = HarnessJsonTasks.Recognize(input);
            if (!development && task == null && !reserved && !explicitLive) return inner.RunAsync(request, cancellationToken);
            var item = task ?? (request.History.Count == 0 ? Parse(input) : null);
            var bridge = new Response(client, development ? edit : task != null ? json : select, item, reserved, request.SessionId, capture);
            // Let the normal SDK loop own input/answer commits, cancellation and usage events.
            return new LoopAgentRuntime(bridge, new ToolDispatcher(new Deny()), new FixedStoreAccessor(store)).RunAsync(request, cancellationToken);
        }
    }

    private sealed class Response(IChatClient client, Func<ChatEvolution>? select, HarnessExample? item, bool reserve, string session, HarnessLiveCapture? capture)
        : DelegatingChatClient(client)
    {
        public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
            ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            string text;
            long? tokens = null;
            if (select == null) text = "聊天进化已关闭，未发送或登记该任务。";
            else if (item == null) text = "请在新会话中核对任务格式、开发清单与文件名。未加入评测。";
            else
            {
                try
                {
                    var result = await select().Submit(session, item, reserve, capture, cancellationToken);
                    text = result.Text; tokens = result.Tokens;
                }
                catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
                {
                    Warn(ex.GetType().Name);
                    text = "本次任务未完成。请检查输入是否重复、模型配置和本机评测记录。";
                }
            }
            yield return new(ChatRole.Assistant, text);
            if (tokens != null) yield return new(ChatRole.Assistant, [new UsageContent(new UsageDetails { TotalTokenCount = tokens })]);
        }
    }

    // Only explicitly authorized, foreground submissions may return source to a new session.
    private sealed class ProjectReceiptRecovery(HarnessToolRecovery policy, HarnessProject[] tasks,
        Dictionary<string,string> approved)
    {
        private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

        internal static ProjectReceiptRecovery? Load(HarnessProject[] projects,HarnessTaskEvaluation[] history)
        {
            var path = Environment.GetEnvironmentVariable("DOUGONG_PROJECT_RECEIPTS");
            if (string.IsNullOrWhiteSpace(path)) return null;
            if (!Path.IsPathFullyQualified(path) || new FileInfo(path).Length > 65536 ||
                projects.Any(p => p.OpenVerifier == null)) throw new InvalidDataException();
            var allow = JsonSerializer.Deserialize<Dictionary<string,string>>(File.ReadAllBytes(path));
            if (allow is not { Count: > 0 and <= 128 } || allow.Any(pair =>
                !Guid.TryParseExact(pair.Key,"N",out _) || pair.Value is not { Length: 64 } ||
                !pair.Value.All(char.IsAsciiHexDigit))) throw new InvalidDataException();
            return new(HarnessToolRecovery.Learn(history) ?? throw new InvalidDataException(), projects, allow);
        }

        internal string? Recover(string root,string id,HarnessProjectCatalog catalog,CancellationToken ct)
        {
            if (!approved.TryGetValue(id,out var expected)) return null;
            JsonElement Read(string dir)
            {
                var file = Path.Combine(root,dir,id+".json");
                if (new FileInfo(file).Length > 4 * 1024 * 1024) throw new InvalidDataException();
                return JsonSerializer.Deserialize<JsonElement>(File.ReadAllBytes(file));
            }
            var feedback = Read("feedback");
            var execution = Read("executions");
            if (!JsonElement.DeepEquals(feedback.GetProperty("score"),execution.GetProperty("score")) ||
                !JsonElement.DeepEquals(feedback.GetProperty("binding"),execution.GetProperty("binding"))) return null;
            var score = feedback.GetProperty("score").Deserialize<HarnessTaskEvaluation>(Web)!;
            if (score.EvidenceId != id || score.ExecutionEvidence is not {} evidence ||
                evidence.GetProperty("trace").GetProperty("outputHash").GetString() !=
                ChatStatistics.Hash(execution.GetProperty("output").GetString()!)) return null;
            var task = tasks.Single(t => ChatStatistics.Hash(catalog.Example(t.Id).Key) == feedback.GetProperty("id").GetString());
            var files = Read("projects").Deserialize<Dictionary<string,string>>()!;
            if (catalog.Review(task.Id,files,ct) != (task.Examples.Length,task.Tests.Length,catalog.DerivedCount(task.Id)))
                return null;
            var receipt = JsonSerializer.Serialize(new { project=task.Id, changes=files.Select(f => new {
                file=f.Key, before=ChatStatistics.Hash(task.Files[f.Key]), after=ChatStatistics.Hash(f.Value), source=f.Value }) });
            return ChatStatistics.Hash(receipt) == expected ? policy.RecoverReceipt(score,receipt) : null;
        }
    }

    private sealed record Transfer(string ParentRun,Dictionary<string,string> Domains);

    private async Task<(string Text, long? Tokens)> Submit(string session, HarnessExample item, bool reserve, HarnessLiveCapture? capture, CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            model.Current.Value = capture;
#if DOUGONG_CONSENSUS_PREVIEW
            if(editing && item.Key.StartsWith("@repository/",StringComparison.Ordinal) && Repository.Value is {} repo)
            {
                var parts=item.Key.Split('/');
                var scoped=parts[1]=="scope";
                var binding=scoped || parts[1]=="binding";
                var normalize=binding || parts[1]=="preflight";
                var reuse=normalize || parts[1]=="candidate";
                var destination=Path.Combine(root,"repository");
                if(parts[1]=="active")
                {
                    var folder=Environment.GetEnvironmentVariable("DOUGONG_REPOSITORY_POLICY_STORE");
                    if(string.IsNullOrEmpty(folder) || !Path.IsPathFullyQualified(folder) || !Directory.Exists(folder))
                        throw new InvalidDataException("No repository policy store configured.");
                    var store=new HarnessBundleStore(folder);
                    var active=await store.GetActiveAsync("repository-repair",ct) ?? throw new InvalidDataException("No active repository policy.");
                    var policy=await store.ReadAsync(active.Version,ct);
                    (reuse,normalize,binding)=RepositoryCampaign.ReadSettings(policy,repo.Digest);
                    scoped=RepositoryCampaign.UsesScope(policy,repo.Digest);
                    destination=Path.Combine(root,"repository-active",active.Version.ContentHash);
                }
                if(parts[1]=="preflight")destination=Path.Combine(root,"repository-preflight");
                if(parts[1]=="binding")destination=Path.Combine(root,"repository-binding");
                if(parts[1]=="scope")destination=Path.Combine(root,"repository-scope");
                var run=await repo.RunAsync(parts[2],reuse,destination,model,Meter,ct,normalize,binding,scoped);
                return ($"仓库任务 {run.Id}，隔离检查结果 {run.Validation.Outcome}。没有修改原仓库。",run.Bills.Sum());
            }
#endif
            if (editing && item.Key.StartsWith("@receipt/",StringComparison.Ordinal) && Projects.Value is {} receiptCatalog)
                return (receipts?.Recover(root,item.Key["@receipt/".Length..],receiptCatalog,ct) ?? "未授权或回执核验失败。",null);
            if(editing && item.Key.StartsWith("@repair/",StringComparison.Ordinal) && Projects.Value is {} catalog)
            {
                var id=item.Key["@repair/".Length..];
                var folder=Directory.CreateDirectory(Path.Combine(root,"repairs")).FullName;
                var path=Path.Combine(folder,id+".json");
                if(File.Exists(path))return ("已有诊断记录。",null);
                var fix=await catalog.RepairAsync(id,model,ct);
                await using var file=File.Open(path,FileMode.CreateNew);
                await JsonSerializer.SerializeAsync(file,fix,cancellationToken:ct);
#if DOUGONG_CONSENSUS_PREVIEW
                if (fix.Regressions > 0) return ($"检测到 {fix.Regressions} 条行为退步，已拒绝补丁。",fix.Tokens);
                if (!fix.HasIndependentTests && fix.Replacement != null)
                    return ("补丁通过自主检查，缺少独立评分，仅供审阅，禁止晋级。",fix.Tokens);
#endif
                return (fix.Replacement != null ? "补丁已通过差分检查，待独立验收。" :
                    fix.FailedBefore == 0 ? "未发现差分错误。" : "补丁未通过，保留原文件。",fix.Tokens);
            }
            if(editing && item.Key.StartsWith("@author/",StringComparison.Ordinal) && Authoring.Value is {} requests)
            {
                var task=requests.Single(r=>item.Key=="@author/"+r.Id);
                var dir=Path.Combine(root,"verifiers");
                Directory.CreateDirectory(dir);
                var output=Path.Combine(dir,task.Id+".json");
                if(File.Exists(output))return ("验证器已生成。",null);
                if (ConsensusMode)
                {
#if DOUGONG_CONSENSUS_PREVIEW
                    var saved = Environment.GetEnvironmentVariable("DOUGONG_PROJECT_CALIBRATION");
                    HarnessOpenVerifier verifier;
                    if (string.IsNullOrEmpty(saved)) verifier = await HarnessConsensus.GenerateAsync(task,model,ct);
                    else
                    {
                        var input = Path.Combine(saved,task.Id+".json");
                        if (!Path.IsPathFullyQualified(saved) || new FileInfo(input).Length > 524288)
                            throw new InvalidDataException();
                        var draft = JsonSerializer.Deserialize<HarnessOpenVerifier>(await File.ReadAllBytesAsync(input,ct))!;
                        verifier = await HarnessConsensus.ResolveAsync(task,draft,model,ct);
                    }
                    var witnesses = verifier.Consensus!;
                    await using var file = File.Open(output,FileMode.CreateNew);
                    await JsonSerializer.SerializeAsync(file,verifier,cancellationToken:ct);
                    long Usage(HarnessConsensus x) => x.Direct.Tokens+x.Alternative.Tokens+x.Predicate.Tokens+(x.TieBreaker?.Tokens ?? 0);
                    var used = string.IsNullOrEmpty(saved) ? verifier.Program.Tokens+Usage(witnesses)+
                        (verifier.PriorConsensus == null ? 0 : Usage(verifier.PriorConsensus)) :
                        witnesses.TieBreaker?.Tokens ?? 0;
                    return ("已生成待验证的多路验证器。",used);
#else
                    return ("无参考验证需要启用对应的 SDK 预览构建。",null);
#endif
                }
                var program=await HarnessOpenVerifier.GenerateAsync(task,model,ct);
                await using var dest=File.Open(output,FileMode.CreateNew);
                await JsonSerializer.SerializeAsync(dest,program,cancellationToken:ct);
                return ("已生成待验证的测试程序。",program.Tokens);
            }
            var sdk = await Open(ct);
            if (editing && item.Key == "@transfer")
            {
                var path = Environment.GetEnvironmentVariable("DOUGONG_PROJECT_TRANSFER")!;
                if (!Path.IsPathFullyQualified(path) || new FileInfo(path).Length > 16384) throw new InvalidDataException();
                var plan = JsonSerializer.Deserialize<Transfer>(await File.ReadAllBytesAsync(path,ct))!;
                var result = await sdk.EvaluateProjectTransferAsync(plan.ParentRun,plan.Domains,ct);
                var report = Path.Combine(root,"transfer-"+result.RunId+".json");
                await File.WriteAllBytesAsync(report, JsonSerializer.SerializeToUtf8Bytes(new {plan.ParentRun,plan.Domains,result}),ct);
                var active = await sdk.ActiveAsync(ct) ?? throw new InvalidDataException();
                Backup(new HarnessCycle("Transfer",active.Revision,result.RunId));
                return ($"跨任务配对 {result.Outcome}，运行 {result.RunId}，未更改激活版本。",result.KnownTokens);
            }
            // A reordered or partially overlapping set cannot turn reserved commits into training inputs.
            IEnumerable<string> Rows(string prompt) => prompt.ReplaceLineEndings("\n").Split('\n')
                .Skip(1).Where(x => x.Length > 0).Select(x => dailyJson ? x : x[..40]);
            var ids = editing ? null : Rows(item.Prompt).ToHashSet();
            var directory = Path.Combine(root, "examples");
            if (ids != null && Directory.Exists(directory))
            {
                foreach (var file in Directory.EnumerateFiles(directory, "*.json"))
                {
                    using var previous = JsonDocument.Parse(await File.ReadAllBytesAsync(file, ct));
                    var prompt = previous.RootElement.GetProperty("example").GetProperty("prompt").GetString()!;
                    if (Rows(prompt).Any(ids.Contains))
                        return ("该批数据与已登记样本重叠，未重复评测。", null);
                }
            }
            if (reserve)
            {
                await sdk.ReserveAsync(item, ct);
                signals.Writer.TryWrite(true);
                return ("已登记一次性保留样本，仅用于独立验收。", null);
            }
            var reply = await sdk.ServeAsync(session, item, ct);
            if (reply.Recorded) signals.Writer.TryWrite(true);
            if (editing && Projects.Value != null && !reply.Evaluation.Passed &&
                reply.Evaluation.Checks.Any(c=>c.Name=="boundary" && !c.Passed))
                return ("自动生成的边界检查未通过。未交付修改，检查记录位于本机服务的 boundaries 目录。",reply.Evaluation.Metrics?.Usage.Tokens);
            return (reply.Evaluation.Passed ? reply.Output : "本次模型输出未通过任务检查，未作为有效结果交付。", reply.Evaluation.Metrics?.Usage.Tokens);
        }
        finally { model.Current.Value = null; gate.Release(); }
    }

    private async Task Pump()
    {
        var ct = stop.Token;
        try
        {
            await foreach (var _ in signals.Reader.ReadAllAsync(ct))
            {
                try
                {
                    await gate.WaitAsync(ct);
                    HarnessService sdk;
                    try { sdk = await Open(ct); }
                    finally { gate.Release(); }
                    var cycle = await sdk.AdvanceAsync(ct);
                    await gate.WaitAsync(ct);
                    try
                    {
                        var state = Path.Combine(root, "status.json");
                        await File.WriteAllBytesAsync(state + ".tmp", JsonSerializer.SerializeToUtf8Bytes(new { cycle, at = DateTimeOffset.UtcNow, direct }), ct);
                        File.Move(state + ".tmp", state, true);
                        if (cycle.RunId != null || cycle.Stage == "RolledBack") Backup(cycle);
                    }
                    finally { gate.Release(); }
                }
                catch (Exception ex) when (!ct.IsCancellationRequested) { Warn(ex.GetType().Name); }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }

    private void Backup(HarnessCycle cycle)
    {
        var folder = Directory.CreateDirectory(Path.Combine(root, "..", "backups", key)).FullName;
        var file = Path.Combine(folder, $"{cycle.Revision}-{cycle.RunId}.zip");
        var temp = file + ".tmp";
        try
        {
            File.Delete(temp);
            ZipFile.CreateFromDirectory(root, temp);
            using var stream = File.OpenRead(temp);
            var digest = Convert.ToHexString(SHA256.HashData(stream));
            stream.Dispose();
            File.Move(temp, file, true);
            File.WriteAllText(file + ".sha256", digest);
        }
        finally { File.Delete(temp); }
    }

    public async ValueTask DisposeAsync()
    {
        signals.Writer.TryComplete();
        stop.CancelAfter(TimeSpan.FromSeconds(5));
        await worker;
        model.Dispose(); http.Dispose(); stop.Dispose(); gate.Dispose();
    }
}
