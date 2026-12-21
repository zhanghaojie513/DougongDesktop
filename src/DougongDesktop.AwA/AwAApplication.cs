using DougongDesktop.App.Platform;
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
    private NativeMenuBar? _menuBar;
    private ConversationWorkspacePage? _workspacePage;
    private UIHost? _primaryHost;

    // Desktop may mount the window content before ConfigureHost supplies the platform services.
    public void AttachMenuBar(NativeMenuBar menuBar)
    {
        _menuBar = menuBar;
        _workspacePage?.InstallMenu(menuBar);
    }

    private void MountWorkspace(ConversationWorkspacePage? page)
    {
        _workspacePage = page;
        if (_menuBar != null) page?.InstallMenu(_menuBar);
    }

    public ArcExtensionHost Extensions { get; } = new();
    public ArcProbeViewModel Probe { get; } = new();
    public DesktopPreferences Preferences { get; init; } = new();
    public TaskContextViewModel? TaskContext { get; init; }
    public ConversationWorkspace? Workspace { get; init; }
    public Func<IVoiceRecorder> CreateRecorder { get; init; } = () => new VoiceAudioRecorder();
    public DougongDesktop.App.Services.WorkspaceDesktop Desktop { get; init; } = new();
    public Action? Reconnect { get; init; }

    public override void Initialize()
    {
        ArcControls.Register();
        ArcHighlighting.Enable();
        ArcTablesControls.Register();
        ArcSpecialAiAgentsControls.Register();
        ArcSpecialAiOpsControls.Register();
        ArcDockControls.Register();
        ArcTerminalControls.Register();
        ArcEditorControls.Register();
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
                var options = Workspace == null ? new WindowOptions { Size = new Size(760, 720) }
                    : WorkspaceWindow.Options(Preferences);
                options.Title = "Dougong Desktop · AwAUI";
                var window = new Window(options) { Content = page };
                if (Workspace != null)
                    window.Opened += opened => WorkspaceWindow.Track(opened.Host!, Preferences);
                desktop.MainWindow = window;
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
        return new ConversationWorkspacePage { Mounted = MountWorkspace, Desktop = Desktop, Model = workspace, CreateRecorder = CreateRecorder, Reconnect = Reconnect, Preferences = Preferences, Extensions = Extensions };
    }

    public void ConfigureHost(UIHost host, IAppearancePreference? preference, IReducedMotionPreference? reducedMotion = null)
    {
        _primaryHost ??= host;
        var isPrimary = ReferenceEquals(_primaryHost, host);

        using var stream = typeof(AwAApplication).Assembly
            .GetManifestResourceStream("DougongDesktop.AwAFrontend.Styles.tokens.css")!;
        using var reader = new StreamReader(stream);
        host.AddStyleSheet(reader.ReadToEnd(), "dougong-tokens");
        ArcTheme.Attach(host.Root);

        void SyncTheme()
        {
            var dark = Probe.Appearance switch
            {
                ProbeAppearance.Dark => true,
                ProbeAppearance.Light => false,
                _ => preference?.PrefersDark == true,
            };
            var appearance = dark ? ArcAppearance.Dark : ArcAppearance.Light;
            var motion = Preferences.Reduced || reducedMotion?.PrefersReducedMotion == true
                ? ArcMotionLevel.Reduced
                : ArcMotionLevel.Full;
            var current = ArcThemeManager.Peek();
            if (current.Appearance != appearance || current.MotionLevel != motion)
                ArcTheme.Apply(current with { Appearance = appearance, MotionLevel = motion });
        }

        void DispatchSyncTheme()
        {
            if (host.Dispatcher is { } dispatcher) dispatcher.Post(SyncTheme);
            else SyncTheme();
        }

        void OnPreferenceChanged(bool _) => DispatchSyncTheme();
        void OnReducedMotionChanged(bool _) => DispatchSyncTheme();
        void OnAppearanceChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
        {
            if (args.PropertyName == nameof(ArcProbeViewModel.Appearance)) SyncTheme();
        }

        void ApplyPreferences()
        {
            Probe.Appearance = Preferences.Appearance;
            SyncTheme();
        }
        Preferences.Changed += ApplyPreferences;
        ApplyPreferences();
        Probe.PropertyChanged += OnAppearanceChanged;
        if (preference is not null) preference.PrefersDarkChanged += OnPreferenceChanged;
        if (reducedMotion is not null) reducedMotion.PrefersReducedMotionChanged += OnReducedMotionChanged;
        host.Closed += _ =>
        {
            if (isPrimary) Extensions.Dispose();
            Preferences.Changed -= ApplyPreferences;
            Probe.PropertyChanged -= OnAppearanceChanged;
            if (preference is not null) preference.PrefersDarkChanged -= OnPreferenceChanged;
            if (reducedMotion is not null) reducedMotion.PrefersReducedMotionChanged -= OnReducedMotionChanged;
        };
    }
}
