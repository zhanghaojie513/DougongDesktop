using DougongDesktop.App.Services;
using System.Threading.Channels;

// Driven only by check-desktop-recovery.py in a fresh temporary profile.
if (args.Length != 2 || Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) != args[1]
    || !File.Exists(Path.Combine(args[1], "isolated-test"))) return 2;
DesktopProtocol.RegisterMessages();
await using var engine = new EngineClient(log: Console.Error.WriteLine);
var snapshots = Channel.CreateUnbounded<SessionSnapshot>();
var changes = Channel.CreateUnbounded<WorkspaceChangedEvent>();
var turns = Channel.CreateUnbounded<TurnCompletedEvent>();
engine.EventReceived += evt =>
{
    if (evt is SessionOpenedEvent opened) snapshots.Writer.TryWrite(opened.Snapshot);
    if (evt is WorkspaceChangedEvent changed) changes.Writer.TryWrite(changed);
    if (evt is TurnCompletedEvent done) turns.Writer.TryWrite(done);
};
using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(50));
var ct = timeout.Token;
if (!await engine.ConnectAsync(args[0], ct)) return 3;
await engine.SendAsync(new CreateSessionCommand { RequestId = "new", Workspace = Path.Combine(args[1], "work") }, ct);
var session = (await snapshots.Reader.ReadAsync(ct)).Id;
engine.AttachedSessionId = session;
await engine.SendAsync(new StartTurnCommand { RequestId = "once", SessionId = session, Input = "只回复：PRIVATE_RESPONSE" }, ct);
await turns.Reader.ReadAsync(ct);
Console.WriteLine("READY");
var restored = await snapshots.Reader.ReadAsync(ct);
if (restored.Id != session || restored.Turns.Count != 1 || restored.IsRunning) return 4;
await engine.SendAsync(new StartTurnCommand { RequestId = "next", SessionId = session, Input = "不对，请换一种说法。" }, ct);
if ((await turns.Reader.ReadAsync(ct)).SessionId != session) return 5;
await changes.Reader.ReadAsync(ct);
// The recovered host must have a fresh heartbeat belonging to the new AgentHost.
if (!DesktopMonitorStatus.Summary().StartsWith("监控中", StringComparison.Ordinal)) return 6;
Console.WriteLine("RECOVERED");
return 0;
