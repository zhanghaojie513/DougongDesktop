using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using AwAUI.Platform;

namespace DougongDesktop.AwAFrontend;

// AwAUI 0.3.25 passes stack-based global blocks to asynchronous AppKit callbacks.
// Keep native block ownership in clang and correlate each reply independently.
public sealed class MacNotifications : NotificationService
{
    private delegate void Reply(long token, int value);
    private static readonly ConcurrentDictionary<long, TaskCompletionSource<int>> Pending = new();
    private static readonly Reply Complete = (token, value) =>
    {
        if (Pending.TryRemove(token, out var source)) source.TrySetResult(value);
    };
    private static long _next;

    [DllImport("DougongNotifications")]
    private static extern void dg_permission(long token, int request, Reply reply);

    [DllImport("DougongNotifications")]
    private static extern void dg_notify(long token,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string id,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string title,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string body, Reply reply);

    private static async Task<int> Invoke(Action<long> start, TimeSpan timeout, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var token = Interlocked.Increment(ref _next);
        var source = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        Pending[token] = source;
        try
        {
            start(token);
            return await source.Task.WaitAsync(timeout, ct).ConfigureAwait(false);
        }
        finally { Pending.TryRemove(token, out _); }
    }

    public override Task<NotificationPermission> GetPermissionAsync() => Permission(false);
    public override Task<NotificationPermission> RequestPermissionAsync() => Permission(true);

    private static async Task<NotificationPermission> Permission(bool request)
    {
        var status = await Invoke(token => dg_permission(token, request ? 1 : 0, Complete),
            TimeSpan.FromSeconds(request ? 120 : 10)).ConfigureAwait(false);
        return status switch
        {
            0 => NotificationPermission.NotDetermined,
            1 => NotificationPermission.Denied,
            2 or 3 or 4 => NotificationPermission.Granted,
            _ => NotificationPermission.Unsupported
        };
    }

    public override async Task<string?> ShowAsync(NotificationRequest request, CancellationToken cancellationToken = default)
    {
        var id = request.Id ?? Guid.NewGuid().ToString("N");
        var accepted = await Invoke(token => dg_notify(token, id, request.Title, request.Body, Complete),
            TimeSpan.FromSeconds(10), cancellationToken).ConfigureAwait(false);
        return accepted == 1 ? id : null;
    }
}
