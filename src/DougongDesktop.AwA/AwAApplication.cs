using AwA.Arc;
using AwA.Arc.Dock;
using AwA.Arc.Terminal;
using AwA.Arc.Special.Ai;
using AwAUI;
using AwAUI.Platform;
using AwAUI.UI;
using DougongDesktop.Presentation;

namespace DougongDesktop.AwAFrontend;

public sealed class AwAApplication : Application
{
    public ArcExtensionHost Extensions { get; } = new();
    public ArcProbeViewModel Probe { get; } = new();
    public DesktopPreferences Preferences { get; init; } = new();
    public TaskContextViewModel? TaskContext { get; init; }
    public ConversationWorkspace? Workspace { get; init; }
    public Action? Reconnect { get; init; }

    public override void Initialize()
    {
        ArcControls.Register();
        ArcTablesControls.Register();
        ArcSpecialAiAgentsControls.Register();
        ArcSpecialAiOpsControls.Register();
        ArcDockControls.Register();
        ArcTerminalControls.Register();
        ArcTheme.Register();
    }

    public override void OnFrameworkInitializationCompleted()
    {
        Node page = Workspace is { } workspace
            ? CreateWorkspaceView(workspace)
            : TaskContext is { } context
                ? new TaskContextPage { ViewModel = context }
                : new ArcProbePage { ViewModel = Probe };
        switch (Lifetime)
        {
            case DesktopApplicationLifetime desktop:
                desktop.MainWindow = new Window(new WindowOptions
                {
                    Title = "Dougong Desktop · AwAUI",
                    Size = Workspace is null ? new Size(760, 720) : new Size(1380, 860),
                }) { Content = page };
                break;
            case SingleViewApplicationLifetime singleView:
                singleView.MainView = page;
                break;
        }
    }

    public Node CreateWorkspaceView(ConversationWorkspace workspace)
    {
        Extensions.Attach(workspace);
        Extensions.Reload(Preferences.PluginDirectory);
        return new ConversationWorkspacePage { Model = workspace, Reconnect = Reconnect, Preferences = Preferences, Extensions = Extensions };
    }

    public void ConfigureHost(UIHost host, IAppearancePreference? preference)
    {
        using var stream = typeof(AwAApplication).Assembly
            .GetManifestResourceStream("DougongDesktop.AwAFrontend.Styles.tokens.css")!;
        using var reader = new StreamReader(stream);
        host.AddStyleSheet(reader.ReadToEnd(), "dougong-tokens");
        ArcTheme.Attach(host.Root);

        void UpdateTheme() => ArcTheme.SetDark(host.Root, Probe.Appearance switch
        {
            ProbeAppearance.Dark => true,
            ProbeAppearance.Light => false,
            _ => preference?.PrefersDark == true,
        });

        void OnPreferenceChanged(bool _) => UpdateTheme();
        void OnAppearanceChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
        {
            if (args.PropertyName == nameof(ArcProbeViewModel.Appearance)) UpdateTheme();
        }

        void ApplyPreferences()
        {
            Probe.Appearance = Preferences.Appearance;
            ArcTheme.Apply(ArcThemeManager.Peek() with { MotionLevel = Preferences.Reduced ? ArcMotionLevel.Reduced : ArcMotionLevel.Full });
            UpdateTheme();
        }
        Preferences.Changed += ApplyPreferences;
        ApplyPreferences();
        Probe.PropertyChanged += OnAppearanceChanged;
        if (preference is not null) preference.PrefersDarkChanged += OnPreferenceChanged;
        host.Closed += _ =>
        {
            Extensions.Dispose();
            Preferences.Changed -= ApplyPreferences;
            Probe.PropertyChanged -= OnAppearanceChanged;
            if (preference is not null) preference.PrefersDarkChanged -= OnPreferenceChanged;
        };
        UpdateTheme();
    }
}
