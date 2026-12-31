namespace DougongDesktop.Presentation;

public sealed partial class ConversationWorkspace
{
    private const string Creator = "builtin-creator";
    private sealed record PluginDraft(string Request, ConversationSession? Origin, string Workspace, string Prompt);
    private PluginDraft? _pluginDraft;

    public bool NeedsCreatorSession => Current is not { Items.Count: 0 };
    public bool CanPreparePlugin => CanStartSession && !Configuring && (Current == null || CanCompose);

    public void PreparePlugin(string prompt)
    {
        if (!CanPreparePlugin || string.IsNullOrWhiteSpace(prompt)) return;
        var draft = new PluginDraft(Id(), Current, Workspace, prompt.Trim());
        if (ActivePresetId == Creator) ContinuePlugin(draft);
        else
        {
            _pluginDraft = draft;
            Configure(new ActivateAgentPresetCommand { RequestId = draft.Request, Id = Creator });
        }
    }

    private void ContinuePlugin(PluginDraft draft)
    {
        if (draft.Origin != Current || draft.Workspace != Workspace || !CanPreparePlugin) return;
        if (ActivePresetId != Creator)
        {
            ComposerError = "未切换到创造模式，已保留原草稿。";
            return;
        }
        // The engine keeps the preset of a session with existing messages.
        if (NeedsCreatorSession) Create(draft.Prompt);
        else AppendReference(Current!, draft.Prompt, newLine: true);
    }
}
