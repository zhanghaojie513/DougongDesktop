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
