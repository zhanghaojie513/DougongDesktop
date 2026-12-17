using AwAUI.UI;
using DougongDesktop.App.Services;

namespace DougongDesktop.AwAFrontend;

public partial class ConversationTranscript
{
    private ScrollController? _scroll;
    private void AttachHistory()
    {
        if (!IsMounted || _history.Current?.ScrollController is not { } scroll) return;
        _scroll = scroll;
        scroll.Scrolled += OnScroll;
        RestoreReading();
    }

    protected override void OnUnmount()
    {
        if (_scroll != null) _scroll.Scrolled -= OnScroll;
        _scroll = null;
        StopReading();
    }

    private void OnScroll(ScrollEvent e) => CaptureReading();

    private void CaptureReading()
    {
        if (_history.Current is not { } history || _scroll == null || _scroll.ViewportSize.Height <= 0) return;
        if (_scroll.MaxOffset.Y - _scroll.OffsetY < 28)
        {
            Session.Reading = null;
            return;
        }
        var top = history.GetBoundingClientRect().Y;
        int first = -1;
        foreach (var child in history.Children)
        {
            if (child.GetAttribute("data-message") is not { } id) continue;
            if (first < 0) first = Session.IndexOf(id);
            var bounds = child.GetBoundingClientRect();
            if (bounds.Bottom > top)
            {
                Session.Reading = new(id, bounds.Y - top, Math.Max(0, Session.IndexOf(id) - first));
                return;
            }
        }
    }

    private void RestoreReading()
    {
        if (!IsMounted || _history.Current is not { } history || _scroll == null || _scroll.ViewportSize.Height <= 0) return;
        if (Session.Reading is { } position &&
            history.Children.FirstOrDefault(c => c.GetAttribute("data-message") == position.ItemId) is { } row)
        {
            var delta = row.GetBoundingClientRect().Y - history.GetBoundingClientRect().Y - position.Top;
            if (Math.Abs(delta) > 0.5)
                _ = _scroll.ScrollTo(0, _scroll.OffsetY + delta, ScrollAnimation.Instant);
            CaptureReading();
        }
        else FollowLatest();
    }

    private void FollowLatest()
    {
        if (!IsMounted || _scroll == null) return;
        Session.Reading = null;
        _ = _scroll.ScrollTo(0, _scroll.MaxOffset.Y, ScrollAnimation.Instant);
    }

    public Func<string, CancellationToken, Task> Speak { get; set; } = MessageSpeech.SpeakAsync;
    private CancellationTokenSource? _speech;
    private readonly State<string?> _speaking = new((string?)null);
    private readonly State<string?> _speechError = new((string?)null);
    private string? SpeakingId => _speaking.Value;
    private string? SpeechError => _speechError.Value;

    private void StopReading()
    {
        var current = _speech;
        _speech = null;
        current?.Cancel();
        _speaking.Value = null;
        _speechError.Value = null;
    }

    private async void ReadAloud(AssistantMessageItem item)
    {
        var stop = _speaking.Peek() == item.Id;
        StopReading();
        if (stop || !Model.ReadAloudEnabled || item.IsStreaming || Root?.Host?.Dispatcher is not { } dispatcher) return;
        var text = MessageSpeech.Clean(item.Text);
        if (text.Length == 0) return;
        var request = _speech = new CancellationTokenSource();
        _speaking.Value = item.Id;
        string? error = null;
        try { await Speak(text, request.Token); }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception) { error = "朗读失败，请检查系统语音服务后重试"; }
        dispatcher.Post(() =>
        {
            request.Dispose();
            if (!IsMounted || _speech != request) return;
            _speech = null;
            _speaking.Value = null;
            _speechError.Value = error;
        });
    }
}
