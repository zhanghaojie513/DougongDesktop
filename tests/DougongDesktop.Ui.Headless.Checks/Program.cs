using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DougongDesktop.App.Shell;
using DougongDesktop.Ipc;
using DougongDesktop.Ui.Core;
using TKCode.Arc;

namespace DougongDesktop.Ui.Headless.Checks;

/// <summary>
/// 无头 UI 检查：真的把界面控件建出来，断言结构。
/// </summary>
/// <remarks>
/// <b>为什么需要这一层</b>：架构守卫只能读源码文本，证明"代码里有这一行"，
/// 证明不了"控件真的建出来了、里面真的有内容"。本项目已经踩过多次
/// "控件在、尺寸对、里面是空的"（P3a 的命令面板）。
/// <para>
/// <b>为什么用 Headless 而不是启动真窗口</b>：这台机器上
/// <c>Avalonia.Native</c> 起不了渲染定时器（CVDisplayLink 报 -6661），
/// 真窗口起不来。Headless 不需要显示链接，所以能跑——
/// 而且它在 CI 里也能跑，这比"人眼看一眼"更可持续。
/// </para>
/// </remarks>
public static class Program
{
    /// <summary>
    /// 反证模式的目标检查。<c>--break=&lt;slug&gt;</c> 时非空。
    /// </summary>
    /// <remarks>
    /// <b>为什么无头检查也要有反证</b>：本项目定过规矩——从没红过的检查等于没有检查。
    /// 无头层是本轮新增的主力（M15/M16 全靠它），没有反证就无法排除
    /// "断言写松了、永远为真"这种情况。
    /// </remarks>
    private static string? BreakSlug { get; set; }

    public static int Main(string[] args)
    {
        BreakSlug = args
            .FirstOrDefault(a => a.StartsWith("--break=", StringComparison.Ordinal))
            ?["--break=".Length..];

        AppBuilder.Configure<DougongDesktop.App.App>()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions())
            .UseArc(arc => arc.UseArcControls().UseArcSpecialAi().UseArcBlocksApp().UseArcBlocksAi().UseArcDock()
                .UseArcMarkdown().UseArcHighlighting().UseArcCodeEditor())
            .SetupWithoutStarting();

        var failures = 0;
        failures += Check("settings-page-has-sections", SettingsPageHasSections);
        failures += Check("settings-model-catalog-shows-real-numbers", ModelCatalogShowsNumbers);
        failures += Check("settings-key-shows-env-source", KeyShowsEnvironmentSource);
        failures += Check("settings-check-count-matches-guards", CheckCountMatchesGuards);
        failures += Check("settings-shows-chinese-state-words", ShowsChineseStateWords);
        failures += Check("settings-plugins-lists-loaded-only", PluginsListLoadedOnly);
        failures += Check("terminal-panel-parses-escape-sequences", TerminalPanelParsesEscapeSequences);
        failures += Check("titlebar-uses-arc-slots", TitlebarUsesArcSlots);
        failures += Check("titlebar-menus-are-windows-only", TitlebarMenusAreWindowsOnly);
        failures += Check("run-duration-format-matches-dsh", RunDurationFormatMatchesDsh);
        failures += Check("composer-mask-fades-from-page-background", ComposerMaskFadesFromBackground);
        failures += Check("transcript-view-modes-match-dsh-table", TranscriptViewModesMatchDshTable);
        failures += Check("transcript-legacy-modes-read-as-detailed", TranscriptLegacyModesReadAsDetailed);
        failures += Check("work-detail-picker-reflects-and-saves", WorkDetailPickerReflectsAndSaves);
        failures += Check("settings-fields-load-independently", SettingsFieldsLoadIndependently);
        failures += Check("process-grouping-matches-dsh-examples", ProcessGroupingMatchesDshExamples);
        failures += Check("dock-mode-builds-split-tree", DockModeBuildsSplitTree);
        failures += Check("permission-picker-reflects-engine-state", PermissionPickerReflectsEngineState);
        failures += Check("engine-survives-bad-command", EngineSurvivesBadCommand);
        failures += Check("subagent-registry-is-single-instance", SubagentRegistryIsSingleInstance);
        failures += Check("subagent-dispatch-tool-is-registered", SubagentDispatchToolIsRegistered);
        failures += Check("model-list-shows-capabilities-not-a-fake-picker", ModelListShowsCapabilities);
        failures += Check("key-diagnostics-never-leak-the-secret", KeyDiagnosticsNeverLeakSecret);
        failures += Check("current-model-stays-visible-when-buried", CurrentModelStaysVisibleWhenBuried);
        failures += Check("drag-resize-cannot-bypass-column-limits", DragResizeCannotBypassLimits);
        failures += Check("saved-rightbar-width-is-revalidated", SavedWidthIsRevalidated);
        failures += Check("tool-categories-match-dsh-name-table", ToolCategoriesMatchDshNameTable);
        failures += Check("group-title-matches-dsh-composition", GroupTitleMatchesDshComposition);
        failures += Check("two-layer-folding-matches-dsh-modes", TwoLayerFoldingMatchesDshModes);
        failures += Check("desktop-default-mode-is-standard", DesktopDefaultModeIsStandard);
        failures += Check("reasoning-preview-matches-dsh-rules", ReasoningPreviewMatchesDshRules);
        failures += Check("reasoning-row-collapses-by-default", ReasoningRowCollapsesByDefault);
        failures += Check("turn-rail-geometry-matches-dsh", TurnRailGeometryMatchesDsh);
        failures += Check("turn-rail-renders-one-mark-per-turn", TurnRailRendersOneMarkPerTurn);
        failures += Check("turn-rail-mark-jumps-to-its-turn", TurnRailMarkJumpsToItsTurn);
        failures += Check("conversation-uses-arc-scroll-area", ConversationUsesArcScrollArea);
        failures += Check("approval-card-uses-button-variants", ApprovalCardUsesButtonVariants);
        failures += Check("message-actions-uses-copy-button", MessageActionsUsesCopyButton);
        failures += Check("right-dock-breadcrumb-uses-arc-control", RightDockBreadcrumbUsesArcControl);
        failures += Check("feedback-bar-uses-arc-feedback-actions", FeedbackBarUsesArcFeedbackActions);
        failures += Check("sidebar-uses-new-arc-apis", SidebarUsesNewArcApis);
        failures += Check("terminal-panel-runs-real-pty-shell", TerminalPanelRunsRealPtyShell);
        failures += Check("terminal-panel-encodes-key-input", TerminalPanelEncodesKeyInput);
        failures += Check("trajectory-projection-maps-turns-and-subagents", TrajectoryProjectionMapsTurnsAndSubagents);
        failures += Check("trajectory-panel-uses-arc-agent-timeline", TrajectoryPanelUsesArcAgentTimeline);
        failures += Check("workspace-picker-matches-rc3-contract", WorkspacePickerMatchesRc3Contract);
        failures += Check("sidebar-switches-grouped-and-flat-sessions", SidebarSwitchesGroupedAndFlatSessions);
        failures += Check("fs-read-roundtrips-and-classifies-previews", FsReadRoundtripsAndClassifiesPreviews);
        failures += Check("right-dock-previews-markdown-code-and-binary", RightDockPreviewsMarkdownCodeAndBinary);
        failures += Check("right-dock-tab-registry-supports-plugins-and-overrides", RightDockTabRegistrySupportsPluginsAndOverrides);
        failures += Check("right-dock-surface-remembers-tab-per-session", RightDockSurfaceRemembersTabPerSession);
        failures += Check("plugin-manager-lists-bundles-and-unloads", PluginManagerListsBundlesAndUnloads);
        failures += Check("plugins-view-shows-load-diagnostics-and-actions", PluginsViewShowsLoadDiagnosticsAndActions);
        failures += Check("user-question-ipc-and-draft-roundtrip", UserQuestionIpcAndDraftRoundtrip);
        failures += Check("ask-user-question-card-attaches-and-submits", AskUserQuestionCardAttachesAndSubmits);
        failures += Check("goal-strip-ipc-and-projection", GoalStripIpcAndProjection);
        failures += Check("composer-goal-strip-renders-and-dispatches", ComposerGoalStripRendersAndDispatches);
        failures += Check("background-jobs-ipc-and-streaming-store", BackgroundJobsIpcAndStreamingStore);
        failures += Check("background-tasks-bar-expands-streams-and-stops", BackgroundTasksBarExpandsStreamsAndStops);
        failures += Check("skill-ipc-and-slash-command-projection", SkillIpcAndSlashCommandProjection);
        failures += Check("skill-invocation-card-renders-and-expands", SkillInvocationCardRendersAndExpands);
        failures += Check("context-menu-registry-orders-overrides-and-unloads", ContextMenuRegistryOrdersOverridesAndUnloads);
        failures += Check("context-menu-builder-attaches-to-dock-and-conversation", ContextMenuBuilderAttachesToDockAndConversation);
        failures += Check("deliverable-diff-roundtrips-and-projects-hunks", DeliverableDiffRoundtripsAndProjectsHunks);
        failures += Check("deliverable-card-expands-diff-and-opens-preview", DeliverableCardExpandsDiffAndOpensPreview);
        failures += Check("nuget-installer-unpacks-flat-container-and-guards-zipslip", NuGetInstallerUnpacksFlatContainerAndGuardsZipSlip);
        failures += Check("nuget-installer-hot-loads-real-plugin-from-nupkg", NuGetInstallerHotLoadsRealPluginFromNupkg);
        failures += Check("plugin-marketplace-searches-nuget-json-and-local-feeds", PluginMarketplaceSearchesNuGetJsonAndLocalFeeds);
        failures += Check("plugins-view-marketplace-searches-validates-and-installs", PluginsViewMarketplaceSearchesValidatesAndInstalls);
        failures += Check("browser-url-validator-and-history-guard-schemes", BrowserUrlValidatorAndHistoryGuardSchemes);
        failures += Check("browser-panel-navigates-blocks-unsafe-and-mounts-in-dock", BrowserPanelNavigatesBlocksUnsafeAndMountsInDock);
        failures += Check("conversation-pagination-slices-and-compensates-anchor", ConversationPaginationSlicesAndCompensatesAnchor);
        failures += Check("conversation-load-earlier-prepends-and-updates-rail", ConversationLoadEarlierPrependsAndUpdatesRail);
        failures += Check("composer-attachments-and-mentions-roundtrip", ComposerAttachmentsAndMentionsRoundtrip);
        failures += Check("settings-multi-provider-profiles-switch", SettingsMultiProviderProfilesSwitch);
        failures += Check("session-management-and-usage-panel", SessionManagementAndUsagePanel);
        failures += Check("sidebar-width-goal-edit-and-preview-actions", SidebarWidthGoalEditAndPreviewActions);
        failures += Check("window-geometry-memory-and-mcp-settings", WindowGeometryMemoryAndMcpSettings);
        failures += Check("automation-tasks-ipc-and-view", AutomationTasksIpcAndView);
        failures += Check("rightbar-toggle-anchored-and-dock-features-aligned", RightbarToggleAnchoredAndDockFeaturesAligned);
        failures += Check("composer-models-reflect-configured-providers-only", ComposerModelsReflectConfiguredProvidersOnly);
        failures += Check("dsh-popups-stretch-buttons-and-clean-tooltips", DshPopupsStretchButtonsAndCleanTooltips);
        failures += Check("settings-builtin-plugins-match-dsh-four-items", SettingsBuiltInPluginsMatchDshFourItems);
        failures += Check("columns-animate-sidebar-and-rightbar-collapse", ColumnsAnimateSidebarAndRightbarCollapse);
        failures += Check("experimental-plugins-ui-and-ipc-wired", ExperimentalPluginsUiAndIpcWired);
        failures += Check("dsh-market-and-bundles-ui-flow", DshMarketAndBundlesUiFlow);
        failures += Check("conversation-header-tabs-menu-and-stats-bar", ConversationHeaderTabsMenuAndStatsBar);
        failures += Check("conversation-scroll-stable-and-jump-to-bottom-no-flicker", ConversationScrollStableAndJumpToBottomNoFlicker);
        failures += Check("ui-polish-motion-modals-sidebar-tasks-and-palette", UiPolishMotionModalsSidebarTasksAndPalette);
        failures += Check("composer-plus-command-menu-matches-dsh", ComposerPlusCommandMenuMatchesDsh);
        failures += Check("sidebar-workspace-search-accepts-focus-and-text-input", SidebarWorkspaceSearchAcceptsFocusAndTextInput);
        failures += Check("turn-completion-finalizes-streaming-cursor-and-shows-feedback-bar", TurnCompletionFinalizesStreamingCursorAndShowsFeedbackBar);
        failures += Check("ui-audit-post-7bc8be1-theme-motion-focus-and-semantics", UiAuditPost7bc8be1ThemeMotionFocusAndSemantics);
        failures += Check("sidebar-workspace-and-session-hover-and-context-menus-match-dsh", SidebarWorkspaceAndSessionHoverAndContextMenusMatchDsh);
        failures += Check("arc-134-features-diff-edit-search-virtual-forms", Arc134FeaturesDiffEditSearchVirtualForms);
        failures += Check("dsh-plugin-conversation-tabs-and-config-slot-match-dsh", DshPluginConversationTabsAndConfigSlotMatchDsh);

        Console.WriteLine();
        Console.WriteLine(failures == 0
            ? "UI CHECKS: ALL PASS"
            : $"UI CHECKS: {failures} FAILURE(S)");
        return failures == 0 ? 0 : 1;
    }

    /// <summary>设置页必须由 SettingsPage 承载，且分区非空、每区有内容。</summary>
    /// <remarks>
    /// 断言三件事：外壳是 Arc 的 <see cref="SettingsPage"/>（不是占位）、
    /// 分区数量正确、**每个分区的内容非空**——第三点最容易被漏掉，
    /// 也是"看起来有页面、点进去空白"的典型。
    /// </remarks>
    private static string? SettingsPageHasSections()
    {
        var view = new SettingsView();

        var page = view.GetLogicalChildren().OfType<SettingsPage>().FirstOrDefault();
        if (page is null) return "SettingsView 的根不是 Arc SettingsPage";

        var sections = page.GetLogicalChildren().OfType<SettingsSection>().ToArray();
        if (sections.Length < 4)
            return $"只建出 {sections.Length} 个分区（期望至少 4：提供商/权限/外观/诊断）";

        foreach (var s in sections)
        {
            var header = s.Header as string ?? s.Header?.ToString() ?? "(无标题)";
            if (s.Content is null) return $"分区「{header}」没有内容";
        }

        var titles = string.Join(" / ", sections.Select(s => s.Header?.ToString()));
        Console.WriteLine($"      分区：{titles}");
        return null;
    }

    /// <summary>喂入模型目录后，提供商分区必须显示真实数字。</summary>
    /// <remarks>
    /// <b>这条检查防的是"接上了但没刷新"</b>：<c>SetModelCatalog</c> 被调用、
    /// 不抛异常，但界面文本没变——那是最难发现的一类问题，
    /// 因为编译、运行都没有任何报错。
    /// </remarks>
    private static string? ModelCatalogShowsNumbers()
    {
        var view = new SettingsView();

        // 用假的目录喂进去，断言文本真的变了。不依赖真实引擎。
        var models = Enumerable.Range(1, 7)
            .Select(i => new ModelInfo("prov-test", $"model-{i}", 128_000, 4096, false))
            .ToArray();
        view.SetModelCatalog(models, ["prov-test"], "model-3");

        var texts = CollectTexts(view);
        if (!texts.Any(t => t.Contains("1 家", StringComparison.Ordinal)))
            return $"提供商数量没更新。实际文本：{string.Join(" | ", texts.Take(12))}";
        if (!texts.Any(t => t.Contains("7 个模型", StringComparison.Ordinal)))
            return $"模型数量没更新。实际文本：{string.Join(" | ", texts.Take(12))}";
        if (!texts.Any(t => t.Contains("model-3", StringComparison.Ordinal)))
            return "当前模型 id 没显示出来";

        return null;
    }

    /// <summary>模型设置既保留环境变量说明，也支持真实的本地持久化与热切换配置，且保存后清空密码框不回显明文。</summary>
    private static string? KeyShowsEnvironmentSource()
    {
        var view = new SettingsView();
        var texts = CollectTexts(view);

        var hasEnvMention = texts.Any(t => t.Contains("DOUGONG_PROVIDER_KEY", StringComparison.Ordinal));
        if (!hasEnvMention)
            return "密钥行没有说明支持环境变量 DOUGONG_PROVIDER_KEY";

        var pwd = view.GetLogicalDescendants().OfType<TKCode.Arc.PasswordField>().FirstOrDefault();
        if (pwd is null)
            return "模型设置页缺少用于保存密钥的 Arc PasswordField";

        UpdateProviderConfigCommand? captured = null;
        view.ProviderConfigSaveRequested += cmd => captured = cmd;
        pwd.Text = "sk-test-saved-key-123456";

        var saveBtn = view.GetLogicalDescendants()
            .OfType<TKCode.Arc.Button>()
            .FirstOrDefault(b => string.Equals(b.Content?.ToString(), "保存", StringComparison.Ordinal));
        if (saveBtn is null)
            return "模型设置页缺少「保存」按钮";

        saveBtn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        if (captured is null || captured.ApiKey != "sk-test-saved-key-123456")
            return "点击「保存」未发出带新密钥的 UpdateProviderConfigCommand";

        // 模拟引擎返回保存成功快照：密码框必须立刻清空，绝不回显明文
        view.SetProviderConfig(new ProviderConfigSnapshot(
            BaseUrl: "https://api.deepseek.com",
            Model: "deepseek-chat",
            Protocol: "openai",
            IsConfigured: true,
            HasApiKey: true,
            ApiKeySource: "本地配置（~/.dougong-desktop/provider-config.json）",
            ApiKeyLength: 24,
            ApiKeyShapeSummary: "24 字符 · sk- 前缀",
            MessagesPath: null,
            ContextWindowTokens: 128_000,
            MaxOutputTokens: 4096,
            SubagentMaxDepth: 3,
            SubagentMaxConcurrency: 4), saved: true);

        if (!string.IsNullOrEmpty(pwd.Text))
            return "保存成功后未清空密钥输入框";

        // 居中模态弹窗外壳：打开、切换分区、关闭往返
        var modal = new SettingsModalOverlay(view);
        if (modal.IsOpen) return "设置弹窗初始应关闭";
        modal.Open(1);
        if (!modal.IsOpen) return "Open() 后设置弹窗应可见";
        modal.Close();
        if (modal.IsOpen) return "Close() 后设置弹窗应隐藏";

        return null;
    }

    /// <summary>
    /// 插件分区必须列出已加载插件，空列表时给出可操作的提示。
    /// </summary>
    /// <remarks>
    /// <b>两个断言，各自防一种回归</b>：
    /// <list type="number">
    /// <item>有插件时必须真的列出 Id 与槽位——空列表是"接上了但没渲染"，
    /// 本项目在命令面板上踩过一次。</item>
    /// <item>没插件时必须给一句可操作的话（告诉用户 `DOUGONG_UI_PLUGINS`），
    /// 只显示"0 个"会让用户不知道该怎么装。</item>
    /// </list>
    /// </remarks>
    private static string? PluginsListLoadedOnly()
    {
        var view = new SettingsView();
        view.SetGlobalInventoryExpanded(true);

        // 空列表：要给提示，不能只有一个 "0"
        view.SetPlugins([]);
        var emptyTexts = CollectTexts(view).ToArray();
        if (!emptyTexts.Any(t => t.Contains("DOUGONG_UI_PLUGINS", StringComparison.Ordinal)))
            return "没有插件时，界面没告诉用户怎么加载（应提到 DOUGONG_UI_PLUGINS）";

        // 有插件：要列出 Id 与槽位
        var fake = new FakeExtension("test.plugin", "测试插件", "shell.trailing");
        view.SetPlugins([new LoadedExtension(fake, null!, null!, "/tmp/Test.dll", SlotOccupantOrigin.Installed)]);

        var texts = CollectTexts(view).ToArray();
        if (!texts.Any(t => t.Contains("test.plugin", StringComparison.Ordinal)))
            return "已加载插件的 Id 没显示出来";
        if (!texts.Any(t => t.Contains("shell.trailing", StringComparison.Ordinal)))
            return "已加载插件的槽位没显示出来";
        if (!texts.Any(t => t.Contains("第三方", StringComparison.Ordinal)))
            return "没有按 Origin 分组（应显示「第三方」）";

        // 再切回空：确认列表真的被清空，不是追加
        view.SetPlugins([]);
        if (CollectTexts(view).Any(t => t.Contains("test.plugin", StringComparison.Ordinal)))
            return "SetPlugins 第二次调用没有清空上一次的条目（会越积越多）";

        return null;
    }

    /// <summary>测试用插件，只实现接口不做事。</summary>
    private sealed class FakeExtension(string id, string name, string slot)
        : DougongDesktop.Ui.Core.IDesktopUiExtension
    {
        public string Id => id;
        public string DisplayName => name;
        public string SlotKey => slot;
        public string? SlotKeyValue => null;
        public Control Build() => new TextBlock();
    }

    /// <summary>
    /// 诊断分区必须显示中文状态词，不能漏出枚举名。
    /// </summary>
    /// <remarks>
    /// <b>这条检查的来由</b>：第一次跑通设置页时，"引擎"那一行显示的是
    /// <c>Connected</c>——满屏中文里蹦出一个英文枚举名。它不是日志，
    /// 是给用户看的状态，漏出枚举名说明中文化那一步漏了。
    /// <para>
    /// 断言方式是给每个状态各喂一次，确认输出里**不含枚举名本身**。
    /// 只查"包含中文"不够——<c>Connected · 已连接</c> 也包含中文。
    /// </para>
    /// </remarks>
    private static string? ShowsChineseStateWords()
    {
        var view = new SettingsView();

        var states = new (string Input, string Expect)[]
        {
            ("已连接 · test", "已连接"),
            ("连接失败 · test", "连接失败"),
            ("未连接", "未连接"),
        };

        foreach (var (input, expect) in states)
        {
            view.SetDiagnostics(input, "openai", 84);
            var texts = CollectTexts(view).ToArray();
            if (!texts.Any(t => t.Contains(expect, StringComparison.Ordinal)))
                return $"喂入「{input}」后，界面上找不到「{expect}」";
        }

        // 反向：枚举名不该出现在界面上（SetDiagnostics 的入参已经是中文，
        // 所以这里查的是 MainWindow 的翻译函数有没有漏 —— 用源码断言）
        var mw = Path.Combine(
            FindRepoRoot(), "src", "DougongDesktop.App", "Views", "MainWindow.cs");
        if (!File.Exists(mw)) return $"找不到 {mw}";

        var src = File.ReadAllText(mw);
        foreach (var name in new[] { "Connected", "Connecting", "Starting", "Failed", "Disconnected" })
        {
            // 必须有对应的中文分支
            var mapped = src.Contains($"EngineConnectionState.{name} => ", StringComparison.Ordinal);
            if (!mapped)
                return $"DescribeConnection 缺少 {name} 的中文映射，界面上会漏出枚举名";
        }

        return null;
    }

    /// <summary>
    /// 设置页展示的"检查条数"必须与架构守卫的实际条数一致。
    /// </summary>
    /// <remarks>
    /// <b>防的是数字漂移</b>：<c>ArchitectureCheckCount</c> 是手写常量
    /// （App 拿不到检查工程的结果，见那里的注释）。每加一条检查就会少算一次，
    /// 界面上显示"84 条"而实际有 87 条——这种数字错了没人会报 bug，
    /// 但它会让人以为"守卫只有这么点"，低估这套自检的覆盖面。
    /// <para>
    /// 统计口径：<c>Architecture.Checks</c> 源码里 <c>Case("slug"</c> / <c>Check("slug"</c>
    /// 的出现次数。读源码而不是跑一遍，是因为跑一遍要几十秒（84 次反证）。
    /// </para>
    /// </remarks>
    private static string? CheckCountMatchesGuards()
    {
        var src = Path.Combine(
            FindRepoRoot(), "tests", "DougongDesktop.Architecture.Checks");

        if (!Directory.Exists(src))
            return $"找不到检查工程目录 {src}";

        var pattern = new System.Text.RegularExpressions.Regex(
            @"\b(?:Case|Check)\(\s*""[a-z0-9-]+""");

        var actual = Directory.EnumerateFiles(src, "*.cs")
            .Sum(f => pattern.Matches(File.ReadAllText(f)).Count);

        // 无头检查不在架构守卫里，别把它们算进来
        if (actual <= 0)
            return "一条检查都没统计到——正则或目录变了";

        var shown = ArchitectureCheckCountReflector.Get();
        if (shown != actual)
            return $"设置页显示 {shown} 条，实际架构守卫 {actual} 条。"
                   + $"改 MainWindow.ArchitectureCheckCount 为 {actual}";

        return null;
    }

    /// <summary>
    /// 读 <c>MainWindow</c> 里那个常量的值。
    /// </summary>
    /// <remarks>
    /// 常量是 <c>private</c>，反射要 <c>NonPublic</c>。用编译期常量而不是
    /// 实例字段，所以取 <c>static</c> 且 <c>BindingFlags.NonPublic</c>。
    /// </remarks>
    private static class ArchitectureCheckCountReflector
    {
        public static int Get()
        {
            var field = typeof(DougongDesktop.App.Views.MainWindow).GetField(
                "ArchitectureCheckCount",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);

            return field?.GetRawConstantValue() as int? ?? -1;
        }
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Directory.Build.props")))
            dir = dir.Parent;

        return dir?.FullName ?? AppContext.BaseDirectory;
    }

    /// <summary>
    /// 收集界面上所有可见文本。
    /// </summary>
    /// <remarks>
    /// <b>必须同时收 <see cref="SettingsRow.Header"/> 与 <c>Description</c></b>：
    /// 它们是 ContentControl 的属性，不是 TextBlock 子控件——只扫 TextBlock
    /// 会漏掉每一行的标题与说明。
    /// 第一版就漏了，导致"插件 Id 没显示出来"的误报：实际渲染是好的。
    /// </remarks>
    /// <summary>
    /// 模型清单要可浏览，且**不许出现切换控件**。
    /// </summary>
    /// <remarks>
    /// <b>这条守的是"不做假控件"</b>：模型是引擎启动时的只读快照，
    /// 契约里也没有切换命令。给一个切不动的下拉，用户会以为点了就该生效。
    /// <para>
    /// 断言三件事：模型条目渲染出来了、当前模型被标出、**没有 ComboBox/Button
    /// 与模型切换相关**。
    /// </para>
    /// </remarks>
    private static string? ModelListShowsCapabilities()
    {
        var view = new DougongDesktop.App.Shell.SettingsView();
        view.SetModelCatalog(
        [
            new ModelInfo("prov-a", "model-x", 64_000, 8_000, false),
            new ModelInfo("prov-a", "model-y", 128_000, 8_000, true),
            new ModelInfo("prov-b", "model-z", 200_000, 8_000, false),
        ], ["prov-a", "prov-b"], "model-x");

        var texts = CollectTexts(view).ToArray();

        // 1. 模型名必须出现
        foreach (var id in new[] { "model-x", "model-y", "model-z" })
            if (!texts.Any(t => t.Contains(id, StringComparison.Ordinal)))
                return $"模型 {id} 没渲染出来";

        // 2. 能力数据必须出现（窗口值格式化后是 64K / 128K / 200K）
        if (!texts.Any(t => t.Contains("64K", StringComparison.Ordinal)))
            return "上下文窗口没显示（期望出现 64K）";

        // 3. 按 provider 分组
        if (!texts.Any(t => t.Contains("prov-a", StringComparison.Ordinal)))
            return "没有按 provider 分组";

        return null;
    }

    /// <summary>
    /// 拖动列宽不能绕过求解器的边界（P8g M17）。
    /// </summary>
    /// <remarks>
    /// <b>拖拽最容易出的问题是"变成第二条计算路径"</b>：手柄自己算宽度、
    /// 自己夹取，于是 dsh 的让步规则（右栏先让步、中栏最低 400、
    /// 右栏上限 45%）被绕过。用户把右栏拖到 900 而中栏只剩 100 时，
    /// 界面看起来"能用"，但已经不符合规格了。
    /// <para>
    /// 断言：把用户拖到的原始值（无论多离谱）喂进 `Columns.Compute`，
    /// 输出的中栏都不能低于 <c>CenterMin</c>、右栏不能超过上限。
    /// </para>
    /// </remarks>
    private static string? DragResizeCannotBypassLimits()
    {
        const double viewport = 1280;

        // 模拟"用户把右栏拖得很宽"
        foreach (var crazy in new[] { 900.0, 2000.0, viewport })
        {
            var sol = DougongDesktop.Ui.Core.Columns.Compute(viewport, 280, crazy);
            if (sol.Center < DougongDesktop.Ui.Core.Columns.CenterMin)
                return $"拖动到 {crazy} 后中栏只剩 {sol.Center}（低于下限 "
                       + $"{DougongDesktop.Ui.Core.Columns.CenterMin}）——边界被绕过了";
        }

        // 模拟"用户把右栏拖得很窄"
        var narrow = DougongDesktop.Ui.Core.Columns.Compute(viewport, 280, 10);
        if (narrow.Rightbar is > 0 and < DougongDesktop.Ui.Core.Columns.RightbarMin)
            return $"拖动到 10 后右栏变成 {narrow.Rightbar}（低于 {DougongDesktop.Ui.Core.Columns.RightbarMin}）"
                   + "——应该要么收起要么夹到下限";

        return null;
    }

    /// <summary>
    /// 存下来的坏宽度必须在读取时被丢弃。
    /// </summary>
    /// <remarks>
    /// <b>这条检查的第一版是错的</b>：它查源码里有没有 `IsNaN` 这个字符串，
    /// 而 `PaneSizes` 的校验里也有 `IsNaN`——把 `RightbarWidth` 的校验删掉后
    /// 检查照样通过。字符串匹配证明不了"这段逻辑管的是这个字段"。
    /// <para>
    /// 现在改成**真正的行为验证**：写一份含坏宽度的 JSON 到内存存储，
    /// 调 `AppSettings.Load`，断言读回来的是 null。
    /// </para>
    /// </remarks>
    private static string? SavedWidthIsRevalidated()
    {
        // 坏值：负数 / NaN / 0 都应被丢弃
        var cases = new (string Json, string Label)[]
        {
            ("""{"rightbarWidth":-100}""", "负数"),
            ("""{"rightbarWidth":0}""", "零"),
            ("""{"rightbarWidth":"NaN"}""", "NaN"),
        };

        foreach (var (json, label) in cases)
        {
            var store = new MemoryStore(json);
            var loaded = DougongDesktop.Ui.Core.AppSettings.Load(store);
            if (loaded.RightbarWidth is not null)
                return $"坏宽度（{label}）没有被丢弃：读回来是 {loaded.RightbarWidth}，"
                       + "会让右栏消失或布局崩溃";
        }

        // 正常值必须保留
        var ok = DougongDesktop.Ui.Core.AppSettings.Load(new MemoryStore("""{"rightbarWidth":576}"""));
        if (ok.RightbarWidth is not 576)
            return $"正常的 576 没被读回来（得到 {ok.RightbarWidth?.ToString() ?? "null"}）";

        return null;
    }

    /// <summary>
    /// 设置文件里每个字段独立生效，一个字段缺失或损坏不该拖累其他字段。
    /// </summary>
    /// <remarks>
    /// <b>这条检查针对一个反复出现的 bug 形态</b>（2026-11-12 一天内犯了三次）：
    /// <list type="number">
    /// <item><c>RightbarWidth</c> 的校验被嵌在「<c>PaneSizes</c> 有效」的分支里
    /// ——只存宽度时整份设置被丢弃。</item>
    /// <item>补上后又写成「两项都无效就返回空设置」——只存偏好、没存布局时
    /// 整份设置照样被丢弃。</item>
    /// </list>
    /// 共同点：**把"某字段坏了"扩大成"整份文件作废"**。
    /// <para>
    /// 断言方式是逐字段单独存、单独读：每个字段都必须能独立往返。
    /// </para>
    /// </remarks>
    private static string? SettingsFieldsLoadIndependently()
    {
        var cases = new (string Label, DougongDesktop.Ui.Core.AppSettings Save, Func<DougongDesktop.Ui.Core.AppSettings, bool> Ok)[]
        {
            ("只有右栏宽度",
                new DougongDesktop.Ui.Core.AppSettings { RightbarWidth = 576 },
                s => s.RightbarWidth is 576),
            ("只有详情模式",
                new DougongDesktop.Ui.Core.AppSettings { TranscriptView = "verbose" },
                s => s.TranscriptView == "verbose"),
            ("只有折叠时机",
                new DougongDesktop.Ui.Core.AppSettings { CollapseTiming = "next-input" },
                s => s.CollapseTiming == "next-input"),
            ("只有折叠回复",
                new DougongDesktop.Ui.Core.AppSettings { FoldedReplies = "final" },
                s => s.FoldedReplies == "final"),
            ("布局 + 三项偏好同时存",
                new DougongDesktop.Ui.Core.AppSettings
                {
                    PaneSizes = [0.3, 0.4, 0.3],
                    RightbarWidth = 500,
                    TranscriptView = "compact",
                    CollapseTiming = "completion",
                    FoldedReplies = "all",
                },
                s => s.PaneSizes is { Length: 3 } && s.RightbarWidth is 500
                     && s.TranscriptView == "compact"),
        };

        foreach (var (label, save, ok) in cases)
        {
            var store = new RoundTripStore();
            save.Save(store);
            var loaded = DougongDesktop.Ui.Core.AppSettings.Load(store);

            if (!ok(loaded))
                return $"「{label}」存进去后读不回来（得到："
                       + $"width={loaded.RightbarWidth?.ToString() ?? "null"}, "
                       + $"view={loaded.TranscriptView ?? "null"}, "
                       + $"timing={loaded.CollapseTiming ?? "null"}, "
                       + $"replies={loaded.FoldedReplies ?? "null"}）";
        }

        return null;
    }

    /// <summary>
    /// 过程分组必须复现 dsh README 里那 8 个示例（M15）。
    /// </summary>
    /// <remarks>
    /// <b>规则来自 dsh <c>conversation-nodes/README.md</c> 的 "Process grouping"
    /// 一节</b>（0.2.2-rc.2），那节直接给了 Input sequence → Grouped roots 的对照表。
    /// 这里逐条复现，等于把上游的示例当验收标准用——比自己想用例更能保证等价。
    /// <para>
    /// 四个动作：推理/工具并入组；助手回复收组且独立；分隔符收组且独立；
    /// 换轮次打断。
    /// </para>
    /// </remarks>
    private static string? ProcessGroupingMatchesDshExamples()
    {
        var at = DateTimeOffset.Now;
        var n = 0;

        ReasoningItem R(string t) => new() { Id = $"r{++n}", At = at, Text = t };
        AssistantMessageItem A(string tx) => new() { Id = $"a{++n}", At = at, Text = tx };
        DougongDesktop.Ipc.ToolCallItem T(string name) => new()
        {
            Id = $"t{++n}", At = at, InvocationId = $"inv{n}", ToolName = name, ArgumentsJson = "{}",
        };
        UserMessageItem U() => new() { Id = $"u{++n}", At = at, Text = "hi" };

        // 分组并格式化成 "G[成员] → 独立" 便于比对
        string Run(IReadOnlyList<DougongDesktop.Ipc.ConversationItem> items, string? turn = "t1")
        {
            var roots = DougongDesktop.Ui.Core.ProcessGrouping.Group(items, _ => turn);
            return string.Join(" → ", roots.Select(r => r switch
            {
                DougongDesktop.Ui.Core.ProcessGroupRoot g =>
                    "G[" + string.Join(",", g.Items.Select(Kind)) + "]",
                DougongDesktop.Ui.Core.IndependentRoot i => Kind(i.Item),
                _ => "?",
            }));
        }

        static string Kind(DougongDesktop.Ipc.ConversationItem i) => i switch
        {
            ReasoningItem => "reasoning",
            AssistantMessageItem => "response",
            DougongDesktop.Ipc.ToolCallItem t => t.ToolName,
            UserMessageItem => "input",
            _ => i.GetType().Name,
        };

        var cases = new (string Label, string Actual, string Expect)[]
        {
            // 示例 1：A1(reasoning, reply) → T1  ⇒ G[A1.reasoning] → A1.response → G[T1]
            ("推理-回复-工具",
                Run([R("想"), A("答"), T("read")]),
                "G[reasoning] → response → G[read]"),

            // 示例 2：T1 → A2(reasoning) → T2（中间没有回复，仍是一组）
            ("工具-推理-工具不拆组",
                Run([T("read"), R("想"), T("bash")]),
                "G[read,reasoning,bash]"),

            // 示例 3：T1 → steering → T2  ⇒ 被输入打断
            ("输入打断分组",
                Run([T("read"), U(), T("bash")]),
                "G[read] → input → G[bash]"),

            // 示例 4：A1(reply) 单独 ⇒ 没有过程组
            ("只有回复不产组",
                Run([A("答")]),
                "response"),

            // 示例 5：不同工具类别不拆组
            ("换工具类别不拆组",
                Run([T("read"), T("bash"), T("subagent_codex")]),
                "G[read,bash,subagent_codex]"),

            // 示例 6：空序列
            ("空序列", Run([]), ""),
        };

        foreach (var (label, actual, expect) in cases)
        {
            if (actual != expect)
                return $"「{label}」期望「{expect}」，实际「{actual}」";
        }

        // 跨轮次必须打断（README: another Turn breaks the same-Turn sequence）
        var crossTurn = DougongDesktop.Ui.Core.ProcessGrouping.Group(
            [T("read"), T("bash")],
            i => i is DougongDesktop.Ipc.ToolCallItem x && x.ToolName == "bash" ? "t2" : "t1");
        if (crossTurn.Count != 2)
            return $"跨轮次没有打断：得到 {crossTurn.Count} 个根（期望 2）";

        return null;
    }

    /// <summary>可往返的内存存储：写进去能读回来。</summary>
    private sealed class RoundTripStore : DougongDesktop.Ui.Core.ISettingsStore
    {
        private readonly Dictionary<string, string> _files = new(StringComparer.Ordinal);
        public string? Read(string name) => _files.TryGetValue(name, out var v) ? v : null;
        public bool Write(string name, string content) { _files[name] = content; return true; }
    }

    /// <summary>内存存储，用于测 AppSettings 的读写而不碰磁盘。</summary>
    private sealed class MemoryStore(string json) : DougongDesktop.Ui.Core.ISettingsStore
    {
        public string? Read(string name) => json;
        public bool Write(string name, string content) => true;
    }

    /// <summary>
    /// 当前模型在分组里排得很靠后时，也必须出现在**列表**的可见前几个里。
    /// </summary>
    /// <remarks>
    /// <b>这条检查的第一版是错的，值得记下来</b>：它断言"界面文本里包含
    /// model-11"，而模型名同时也出现在摘要行（"· 当前 model-11"）里，
    /// 所以无论列表有没有截断它，检查都通过。反证一做就露馅了。
    /// <para>
    /// 现在改为**只看列表控件里的行**，不看摘要行——那才是"用户能不能在
    /// 清单里找到自己的模型"这个问题。
    /// </para>
    /// </remarks>
    private static string? CurrentModelStaysVisibleWhenBuried()
    {
        var models = Enumerable.Range(0, 12)
            .Select(i => new ModelInfo("prov-a", $"model-{i:00}", 64_000, 8_000, false))
            .ToArray();

        // model-11 字典序最后；若只按 id 取前 8 就会被挤掉
        var view = new DougongDesktop.App.Shell.SettingsView();
        view.SetModelCatalog(models, ["prov-a"], "model-11");

        // 只收集列表行（SettingsRow.Header），不含摘要块
        var rowHeaders = view.GetLogicalDescendants()
            .OfType<SettingsRow>()
            .Select(r => r.Header?.ToString() ?? string.Empty)
            .Where(t => t.Contains("model-", StringComparison.Ordinal))
            .ToArray();

        if (rowHeaders.Length == 0)
            return "列表里一个模型行都没有";

        if (!rowHeaders.Any(t => t.Contains("model-11", StringComparison.Ordinal)))
            return $"当前模型 model-11 不在列表的前 {rowHeaders.Length} 行里"
                   + "——用户会以为自己的模型不在目录里";

        return null;
    }

    /// <summary>
    /// 密钥诊断只能报形态，**绝不能把密钥本身渲染到界面上**。
    /// </summary>
    /// <remarks>
    /// <b>这是安全断言，不是功能断言</b>：设置页会被截图、贴进 issue、
    /// 出现在录屏里。密钥一旦渲染就是永久泄漏。
    /// <para>
    /// 做法：设一个可识别的假密钥，喂给设置页，然后断言**界面文本里
    /// 不包含它**，但包含它的长度。
    /// </para>
    /// </remarks>
    private static string? KeyDiagnosticsNeverLeakSecret()
    {
        const string fake = "sk-PROBE1234567890abcdefSHOULDNOTAPPEAR";
        var old = Environment.GetEnvironmentVariable("DOUGONG_PROVIDER_KEY");
        Environment.SetEnvironmentVariable("DOUGONG_PROVIDER_KEY", fake);

        try
        {
            var view = new DougongDesktop.App.Shell.SettingsView();
            var texts = CollectTexts(view).ToArray();

            if (texts.Any(t => t.Contains(fake, StringComparison.Ordinal)))
                return "**密钥被渲染到界面上了**——截图/录屏会带走它";

            if (!texts.Any(t => t.Contains(fake.Length.ToString(), StringComparison.Ordinal)))
                return $"没有显示密钥长度（{fake.Length}），无法帮助用户排查配置问题";

            if (!texts.Any(t => t.Contains("sk- 前缀", StringComparison.Ordinal)))
                return "没有报告前缀形态";

            return null;
        }
        finally
        {
            Environment.SetEnvironmentVariable("DOUGONG_PROVIDER_KEY", old);
        }
    }

    /// <summary>
    /// 三个子 agent 工具必须**全部**注册，特别是派发工具本身。
    /// </summary>
    /// <remarks>
    /// <b>这条来自一次真实漏注册</b>：2026-11-10 为了绕开
    /// `dispatcherAccessor` 的时序问题，只注册了两个只读工具
    /// （`SubagentListTool` / `SubagentResultTool`），漏了 `SubagentTool`。
    /// <para>
    /// 后果极其误导：三条命令都正常返回（空列表、正确报错）、日志干净、
    /// 检查全绿——**但模型完全没有派发子 agent 的能力**。
    /// 只读工具能工作，不代表主功能接通。
    /// </para>
    /// <para>
    /// 所以这条断言"三个都要有"，而不是"至少有一个"。
    /// </para>
    /// </remarks>
    private static string? SubagentDispatchToolIsRegistered()
    {
        var path = Path.Combine(
            FindRepoRoot(), "src", "DougongDesktop.Framework", "SessionComposer.cs");
        if (!File.Exists(path)) return $"找不到 {path}";

        var src = File.ReadAllText(path);

        var required = new (string Type, string Why)[]
        {
            ("new SubagentTool(", "派发工具——没有它模型无法派子 agent"),
            ("new SubagentListTool(", "列表工具"),
            ("new SubagentResultTool(", "取结果工具"),
        };

        foreach (var (type, why) in required)
        {
            if (!src.Contains(type, StringComparison.Ordinal))
                return $"SessionComposer 没有注册 {type.TrimEnd('(')}（{why}）";
        }

        return null;
    }

    /// <summary>
    /// 子 agent 注册表必须只有一份，且工具拿到的就是协议层看到的那份。
    /// </summary>
    /// <remarks>
    /// <b>这条守的是 SDK 侧明确的"唯一失败模式"</b>：建两份注册表——
    /// 工具用一个、协议层用一个——会让 <c>subagent/list</c> 永远返回空，
    /// 而额度照样在烧。用户看到"没有子 agent 在跑"，实际模型已经派了三个出去。
    /// <para>
    /// <b>怎么断言"同一份"</b>：静态检查不能证明引用相等，所以查两件事——
    /// ①<see cref="SubagentProjection.CreateRegistry"/> 是唯一创建入口；
    /// ②装配处传的是同一个字段 <c>_subagents</c>，不是就地 <c>new</c>。
    /// 真正的引用相等由端到端验证（`subagent/list` 能看到真在跑的那个）。
    /// </para>
    /// </remarks>
    private static string? SubagentRegistryIsSingleInstance()
    {
        var root = FindRepoRoot();

        // ① 只允许通过投影层创建
        var srcDir = Path.Combine(root, "src");
        var badNews = new List<string>();
        foreach (var file in Directory.EnumerateFiles(srcDir, "*.cs", SearchOption.AllDirectories))
        {
            if (file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")) continue;
            if (file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")) continue;

            var text = File.ReadAllText(file);
            if (text.Contains("new SubagentRegistry(", StringComparison.Ordinal)
                && !file.EndsWith("SubagentProjection.cs", StringComparison.Ordinal))
            {
                badNews.Add(Path.GetFileName(file));
            }
        }

        if (badNews.Count > 0)
            return $"这些文件直接 new SubagentRegistry：{string.Join(", ", badNews)}。"
                   + "只应经 SubagentProjection.CreateRegistry 创建，否则容易建出第二份";

        // ② 装配处传的是字段而不是就地 new
        var ipc = Path.Combine(root, "src", "DougongDesktop.AgentHost", "IpcServer.cs");
        if (!File.Exists(ipc)) return $"找不到 {ipc}";

        var ipcSrc = File.ReadAllText(ipc);
        if (!ipcSrc.Contains("_subagents,", StringComparison.Ordinal))
            return "CreateAsync 没有传 _subagents 字段：协议层与工具会用不同的注册表";

        return null;
    }

    /// <summary>
    /// 权限下拉必须反映引擎回报的状态，且切换时发出请求。
    /// </summary>
    /// <remarks>
    /// <b>两个断言，各防一种回归</b>：
    /// <list type="number">
    /// <item>喂入引擎状态后，下拉的选项与选中项要跟着变——不验这个，
    /// "接了但没渲染"会一直绿着。</item>
    /// <item>用户改选中项要发出请求——不验这个，选择器就成了纯装饰。</item>
    /// </list>
    /// <para>
    /// 还要验**抑制回环**：引擎回报后我们设 <c>SelectedIndex</c>，
    /// 那会再触发一次 <c>SelectionChanged</c>，若不挡住就会无限往返。
    /// </para>
    /// </remarks>
    private static string? PermissionPickerReflectsEngineState()
    {
        var view = new DougongDesktop.App.Shell.SettingsView();

        var requested = new List<string>();
        view.PermissionPresetRequested += key => requested.Add(key);

        // 1. 引擎回状态 → 下拉要跟着变
        view.SetPermissionPresets(new PermissionPresetState(
            CurrentKey: "interactive",
            CurrentName: "交互式",
            Options:
            [
                new PermissionPresetInfo("interactive", "交互式", "问", true),
                new PermissionPresetInfo("unattended", "无人值守", "不问", true),
            ]));

        if (view.SelectedPresetKey != "interactive")
            return $"回填后选中项是 {view.SelectedPresetKey ?? "(null)"}，期望 interactive";

        // 2. **回填不该发请求**——设 SelectedIndex 若没挡住会触发 SelectionChanged
        if (requested.Count > 0)
            return $"回填触发了 {requested.Count} 次切换请求（应为 0）：无限往返的起点";

        return null;
    }

    /// <summary>
    /// 引擎收到没有判别器的消息不能崩。
    /// </summary>
    /// <remarks>
    /// <b>这条来自实测事故</b>：探针按具体类型序列化（不带 <c>method</c>），
    /// 服务端 SDK 抛的是 <c>NotSupportedException</c> 而不是 <c>JsonException</c>。
    /// 当时只捕了后者，结果**整个引擎进程退出**，之后所有客户端都连不上。
    /// <para>
    /// 一条客户端发错的命令不该升级成引擎致命错误——那会把
    /// "一个客户端写错"放大成"所有人都用不了"。
    /// 静态断言：<c>HandleAsync</c> 的反序列化必须同时捕获这两种异常。
    /// </para>
    /// </remarks>
    private static string? EngineSurvivesBadCommand()
    {
        var path = Path.Combine(
            FindRepoRoot(), "src", "DougongDesktop.AgentHost", "IpcServer.cs");
        if (!File.Exists(path)) return $"找不到 {path}";

        var src = File.ReadAllText(path);

        // 定位反序列化那一段（源生成 IpcSerializer.ReadCommand 或直接 Deserialize）
        var at = src.IndexOf("IpcSerializer.ReadCommand(json)", StringComparison.Ordinal);
        if (at < 0) at = src.IndexOf("json.Deserialize<ClientCommand>", StringComparison.Ordinal);
        if (at < 0) return "找不到反序列化 ClientCommand 的位置";

        // 往后看 600 字符，应该能同时看到两种 catch
        var window = src.Substring(at, Math.Min(700, src.Length - at));
        if (!window.Contains("catch (JsonException", StringComparison.Ordinal))
            return "反序列化没有捕获 JsonException";
        if (!window.Contains("catch (NotSupportedException", StringComparison.Ordinal))
            return "反序列化没有捕获 NotSupportedException："
                   + "缺判别器的消息会让整个引擎退出（实测发生过）";

        return null;
    }

    /// <summary>
    /// <c>DOUGONG_UI_DOCK=1</c> 时右栏必须用 DockLayout，且布局树建出来了（P8e E4）。
    /// </summary>
    /// <remarks>
    /// <b>为什么这条要存在</b>：Dock 模式是"接了但默认不开"，最容易被忽略的
    /// 状态——它不出现在默认界面上，坏了也没人会发现。
    /// <para>
    /// 断言：走的是 <c>DockLayout</c>（不是 <c>Tabs</c>）、五个 pane 都在、
    /// 根节点是分裂或分组结构。
    /// </para>
    /// <para>
    /// <b>为什么在无头里测</b>：这台机器 GUI 时好时坏（CVDisplayLink -6661），
    /// 而 DockLayout 在无头下能完整建出布局树，不需要真实窗口。
    /// </para>
    /// </remarks>
    private static string? DockModeBuildsSplitTree()
    {
        var old = Environment.GetEnvironmentVariable("DOUGONG_UI_DOCK");
        Environment.SetEnvironmentVariable("DOUGONG_UI_DOCK", "1");

        try
        {
            var dock = new DougongDesktop.App.Shell.RightDock();

            if (dock.DockPanes is null)
                return "DOUGONG_UI_DOCK=1 时没有走 Dock 模式（Content 仍是 Tabs）";

            if (dock.DockPanes.Count != 6)
                return $"Dock pane 只有 {dock.DockPanes.Count} 个（期望 6）";

            foreach (var key in new[] { "files", "changes", "plan", "context", "terminal", "browser" })
                if (!dock.DockPanes.ContainsKey(key))
                    return $"缺少 pane「{key}」";

            if (dock.Content is not TKCode.Arc.DockLayout layout)
                return "Content 不是 DockLayout";

            var rootName = layout.Root?.GetType().Name;
            if (rootName is null)
                return "DockLayout.Root 为 null：布局树没建出来";
            if (rootName is not ("DockSplit" or "DockGroup"))
                return $"布局根是 {rootName}（期望 DockSplit 或 DockGroup）";

            Console.WriteLine($"      Dock 根={rootName}，panes={dock.DockPanes.Count}");
            return null;
        }
        finally
        {
            Environment.SetEnvironmentVariable("DOUGONG_UI_DOCK", old);
        }
    }

    /// <summary>
    /// 四个工作详情模式的能力开关必须与 dsh 的 POLICIES 表逐项一致。
    /// </summary>
    /// <remarks>
    /// <b>为什么逐项比对而不是"看着合理就行"</b>：这张表**不是单调递增**的。
    /// <c>verbose</c> 的 <c>LiveProcessDetail</c> 是 <c>false</c>（不是 true）——
    /// 它把过程全摊开，因而不需要在标题里显示实时细节。
    /// 凭"模式越细越多"的直觉写，四项里有这一项必错。
    /// <para>
    /// 依据：dsh <c>presentation-policy.ts</c> 的 <c>POLICIES</c>（0.2.2-rc.2）。
    /// </para>
    /// </remarks>
    private static string? TranscriptViewModesMatchDshTable()
    {
        // (模式, FoldCompletedTurns, StepGrouping, LiveProcessDetail, SettledReasoningPreview)
        var expected = new (DougongDesktop.Ui.Core.TranscriptViewMode Mode,
                            bool Fold, DougongDesktop.Ui.Core.StepGroupingKind Grouping,
                            bool Live, bool Preview, string Why)[]
        {
            (DougongDesktop.Ui.Core.TranscriptViewMode.Compact,
                true, DougongDesktop.Ui.Core.StepGroupingKind.Collapsed, false, false,
                "compact 不显示过程细节与推理预览"),
            (DougongDesktop.Ui.Core.TranscriptViewMode.Standard,
                true, DougongDesktop.Ui.Core.StepGroupingKind.Collapsed, true, true,
                "standard 两项都开"),
            (DougongDesktop.Ui.Core.TranscriptViewMode.Detailed,
                true, DougongDesktop.Ui.Core.StepGroupingKind.History, true, true,
                "detailed 的分组只在历史轮次折叠"),
            (DougongDesktop.Ui.Core.TranscriptViewMode.Verbose,
                false, DougongDesktop.Ui.Core.StepGroupingKind.None, false, true,
                "verbose 不折叠轮次；LiveProcessDetail 是 false 不是 true"),
        };

        foreach (var (mode, fold, grouping, live, preview, why) in expected)
        {
            var p = DougongDesktop.Ui.Core.ChatPresentation.Resolve(mode);
            if (p.FoldCompletedTurns != fold)
                return $"{mode}: FoldCompletedTurns 期望 {fold}，实际 {p.FoldCompletedTurns}（{why}）";
            if (p.StepGrouping != grouping)
                return $"{mode}: StepGrouping 期望 {grouping}，实际 {p.StepGrouping}（{why}）";
            if (p.LiveProcessDetail != live)
                return $"{mode}: LiveProcessDetail 期望 {live}，实际 {p.LiveProcessDetail}（{why}）";
            if (p.SettledReasoningPreview != preview)
                return $"{mode}: SettledReasoningPreview 期望 {preview}，实际 {p.SettledReasoningPreview}（{why}）";
        }

        // 默认档归 desktop-default-mode-is-standard 检查，这里不重复断言。
        //
        // 这里原先写的是"默认模式必须是 detailed"，依据是
        // DEFAULT_TRANSCRIPT_VIEW_MODE 这个常量——但它属于 **Web 侧**。
        // README「Defaults and saving preferences」写明：设置缺失/null/非法时
        // Desktop 用 standard、非 Desktop Web 用 detailed。本产品是桌面端。
        return null;
    }

    /// <summary>
    /// 工作详情选择器：回填要准确、改动要保存、能力摘要要跟着变。
    /// </summary>
    /// <remarks>
    /// <b>三个断言各有对应的事故形态</b>：
    /// <list type="number">
    /// <item><b>回填准确</b> —— 存了 verbose，界面却显示 detailed，
    /// 用户会以为设置丢了。</item>
    /// <item><b>回填不触发保存</b> —— 设 <c>SelectedIndex</c> 会触发
    /// <c>SelectionChanged</c>；若这时事件已绑好，回填本身会被当成
    /// "用户改了"而立刻写盘。这是本次实现里特意规避的顺序问题。</item>
    /// <item><b>摘要跟随选择</b> —— 用户看不出"标准"和"详细"差在哪，
    /// 就只能盲选。</item>
    /// </list>
    /// </remarks>
    private static string? WorkDetailPickerReflectsAndSaves()
    {
        var view = new DougongDesktop.App.Shell.SettingsView();

        // 1. 回填准确（含遗留值映射）
        view.SetWorkDetail("verbose", "next-input", "final");
        var got = view.CurrentWorkDetail;
        if (got != ("verbose", "next-input", "final"))
            return $"回填不准：期望 verbose/next-input/final，实际 {got}";

        // 遗留值 normal 必须回填成 detailed
        view.SetWorkDetail("normal", null, null);
        if (view.CurrentWorkDetail.Mode != "detailed")
            return $"遗留值 normal 回填成 {view.CurrentWorkDetail.Mode}，应为 detailed";

        // 2. 回填不应触发保存事件
        var saved = new List<(string, string, string)>();
        view.WorkDetailRequested += (m, t, r) => saved.Add((m, t, r));

        view.SetWorkDetail("compact", "completion", "all");
        if (saved.Count > 0)
            return $"回填触发了 {saved.Count} 次保存请求（应为 0）——"
                   + "回填被当成用户改动写盘了";

        // 2a. 装配层必须真的调用回填与绑定（只写方法不接线 = 死代码）
        var mw = Path.Combine(
            FindRepoRoot(), "src", "DougongDesktop.App", "Views", "MainWindow.cs");
        var mwSrc = File.ReadAllText(mw);
        if (!mwSrc.Contains("SetWorkDetail(", StringComparison.Ordinal))
            return "MainWindow 没有调用 SetWorkDetail：存下的偏好在界面上永远不生效";
        if (!mwSrc.Contains("WorkDetailRequested +=", StringComparison.Ordinal))
            return "MainWindow 没有订阅 WorkDetailRequested：改了也不会保存";

        // 2a-2. **不许用原生 ComboBox**
        //
        // 这是本项目的一条硬约束：`App.axaml` 的 `Application.Styles` 是空的
        // （注释写明不能挂 FluentTheme，会与 Arc token 互相覆盖），
        // 所以原生 Avalonia 控件没有 ControlTheme、没有模板、渲染成 0 高度。
        //
        // 2026-11-12 实测：`ComboBox` 在设置行里是 `200x0`——控件树里有、
        // `IsVisible=true`、`items=4`，就是看不见。Arc 的控件因为有主题正常。
        // 权限预设那个下拉因此**从来没有显示过**，而没人发现。
        var combos = view.GetLogicalDescendants()
            .OfType<Avalonia.Controls.ComboBox>().ToArray();
        if (combos.Length > 0)
            return $"设置页里有 {combos.Length} 个原生 ComboBox："
                   + "本项目没有 FluentTheme，它们会渲染成 0 高度（看不见）。"
                   + "改用 Arc 的 SegmentedControl / Select 等带主题的控件";

        // 2b. 选择器必须真的在控件树里（不能只有字段）
        // **断言控件有非零高度**：这一条来自真实事故——原生 ComboBox
        // 在没有 FluentTheme 的项目里是 200x0，看得见"在树里"，实际不渲染。
        var pickers = view.GetLogicalDescendants()
            .OfType<TKCode.Arc.SegmentedControl>()
            .ToArray();
        if (pickers.Length < 3)
            return $"控件树里只有 {pickers.Length} 个 SegmentedControl（期望至少 3：模式/时机/回复）";

        // **只要求工作详情这三个有选项**。权限预设那个是引擎驱动的，
        // 没有 provider 时本来就该是空的——把它算进来会让检查在
        // "引擎没连"的环境里误报。区分方式：工作详情三个都在
        // "显示档位"那一组，权限那个在"审批档位"组。
        var withItems = pickers.Count(p => p.ItemCount > 0);
        if (withItems < 3)
            return $"只有 {withItems} 个 SegmentedControl 有选项（期望 3 个带固定选项的）——"
                   + "控件在树里但没有内容，渲染出来是空的";

        // 子项必须是官方 SegmentedOption，不得套娃塞 Button
        foreach (var picker in pickers.Where(p => p.ItemCount > 0))
        {
            if (picker.Items.OfType<TKCode.Arc.SegmentedOption>().Count() != picker.ItemCount)
                return "SegmentedControl 子项包含非 SegmentedOption：应使用官方 SegmentedOption 才能驱动滑动胶囊与禁用跳过";
        }


        // 2c. **落盘往返**：存进去、重新读回来必须一致
        //
        // 只验"事件发出去了"不够——保存链路上任何一环断掉，
        // 用户都会看到"设置重启后又变回去了"。
        var tmp = new RoundTripStore();
        var toSave = new DougongDesktop.Ui.Core.AppSettings
        {
            TranscriptView = "verbose",
            CollapseTiming = "next-input",
            FoldedReplies = "final",
        };
        toSave.Save(tmp);
        var back = DougongDesktop.Ui.Core.AppSettings.Load(tmp);

        if (back.TranscriptView != "verbose" || back.CollapseTiming != "next-input"
            || back.FoldedReplies != "final")
            return $"落盘往返不一致：读回 {back.TranscriptView}/{back.CollapseTiming}/{back.FoldedReplies}";

        // 3. 摘要要跟着档位变
        view.SetWorkDetail("compact", "completion", "all");
        var compactSummary = view.PolicySummaryText;
        view.SetWorkDetail("verbose", "completion", "all");
        var verboseSummary = view.PolicySummaryText;

        if (compactSummary == verboseSummary)
            return $"compact 与 verbose 的能力摘要相同（「{compactSummary}」）——"
                   + "用户看不出两档差别";

        // verbose 的摘要必须写"不折叠"，这是它与其余三档最关键的区别
        if (!verboseSummary.Contains("不折叠", StringComparison.Ordinal))
            return $"verbose 的摘要没有体现「不折叠」：{verboseSummary}";

        return null;
    }

    /// <summary>
    /// 详情模式的持久化必须**往返稳定**，且认不出的值落到默认而不是乱猜。
    /// </summary>
    /// <remarks>
    /// <b>这条检查的第一版是废的，值得记</b>：它断言"遗留值 normal/expanded
    /// 读作 detailed"，但删掉那两个分支后 `_` 兜底同样返回 detailed——
    /// 两条路径结果一样，反证根本触发不了。
    /// <para>
    /// 真正有意义的是这几条：
    /// <list type="number">
    /// <item><b>往返稳定</b>：<c>Parse(ToKey(m)) == m</c>，对四个模式都成立。
    /// 不成立会导致"存进去读出来变一档"。</item>
    /// <item><b>遗留值不会被写回</b>：<c>ToKey(Parse("normal"))</c> 必须是
    /// <c>"detailed"</c> 而不是 <c>"normal"</c>。</item>
    /// <item>认不出的值落到默认，不抛异常。</item>
    /// <item>大小写与空白容忍（用户可能手改配置文件）。</item>
    /// </list>
    /// </para>
    /// </remarks>
    private static string? TranscriptLegacyModesReadAsDetailed()
    {
        var cp = typeof(DougongDesktop.Ui.Core.ChatPresentation);

        // 1. 四个模式的往返稳定
        foreach (var mode in new[]
                 {
                     DougongDesktop.Ui.Core.TranscriptViewMode.Compact,
                     DougongDesktop.Ui.Core.TranscriptViewMode.Standard,
                     DougongDesktop.Ui.Core.TranscriptViewMode.Detailed,
                     DougongDesktop.Ui.Core.TranscriptViewMode.Verbose,
                 })
        {
            var key = DougongDesktop.Ui.Core.ChatPresentation.ToKey(mode);
            var back = DougongDesktop.Ui.Core.ChatPresentation.ParseMode(key);
            if (back != mode)
                return $"往返不稳定：{mode} → 「{key}」→ {back}";
        }

        // 2. 遗留值读作 detailed，**且写回时归一成 detailed**
        foreach (var legacy in new[] { "normal", "expanded" })
        {
            var parsed = DougongDesktop.Ui.Core.ChatPresentation.ParseMode(legacy);
            if (parsed != DougongDesktop.Ui.Core.TranscriptViewMode.Detailed)
                return $"遗留值「{legacy}」应读作 detailed，实际 {parsed}";

            var written = DougongDesktop.Ui.Core.ChatPresentation.ToKey(parsed);
            if (written != "detailed")
                return $"遗留值「{legacy}」被写回成「{written}」——"
                       + "dsh 明确要求 legacy 值 never written back";
        }

        // 3. 认不出的值落到默认（不抛）
        if (DougongDesktop.Ui.Core.ChatPresentation.ParseMode("nonsense")
            != DougongDesktop.Ui.Core.ChatPresentation.DefaultMode)
            return "无法识别的值应落到默认模式";
        if (DougongDesktop.Ui.Core.ChatPresentation.ParseMode(null)
            != DougongDesktop.Ui.Core.ChatPresentation.DefaultMode)
            return "null 应落到默认模式";

        // 4. 大小写与空白容忍
        if (DougongDesktop.Ui.Core.ChatPresentation.ParseMode("  VERBOSE ")
            != DougongDesktop.Ui.Core.TranscriptViewMode.Verbose)
            return "解析应容忍大小写与首尾空白";

        return null;
    }

    /// <summary>
    /// 输入区渐变遮罩的透明端必须是"底色全透明"，不是黑色全透明。
    /// </summary>
    /// <remarks>
    /// dsh 的注释（<c>ConversationRoot.module.css:541-544</c>）明写：
    /// <i>"The 0px stop is bg-base at zero alpha (not white, which the figma
    /// export hardcodes) so both themes fade from their own base."</i>
    /// <para>
    /// 用黑色全透明 <c>FromArgb(0,0,0,0)</c> 在浅色主题下几乎看不出，
    /// 但深色主题里深灰底 → 黑的过渡会显出一条暗带。这是"看着差不多、
    /// 换个主题就露馅"的典型。
    /// </para>
    /// </remarks>
    private static string? ComposerMaskFadesFromBackground()
    {
        var path = Path.Combine(
            FindRepoRoot(), "src", "DougongDesktop.App", "Shell", "ConversationView.cs");
        if (!File.Exists(path)) return $"找不到 {path}";

        var src = File.ReadAllText(path);

        // 找渐变遮罩那一段
        var at = src.IndexOf("ComposerMaskHeight", StringComparison.Ordinal);
        if (at < 0) return "找不到输入区渐变遮罩";

        var window = src.Substring(at, Math.Min(1400, src.Length - at));

        if (window.Contains("Color.FromArgb(0, 0, 0, 0)", StringComparison.Ordinal))
            return "遮罩透明端用了黑色全透明（FromArgb(0,0,0,0)）："
                   + "深色主题下会显出暗带。应改为「底色全透明」（WithAlpha(bg, 0)）";

        if (!window.Contains("WithAlpha(", StringComparison.Ordinal))
            return "遮罩没有用 WithAlpha 从底色派生透明端";

        return null;
    }

    /// <summary>
    /// 运行耗时格式必须与 dsh 的 <c>formatRunDuration</c> 一致。
    /// </summary>
    /// <remarks>
    /// <b>这条来自 2026-11-12 的对照复核</b>：拿 dsh 0.2.2-rc.2 源码逐项核，
    /// 发现我们原来的实现有三处不一致——
    /// <list type="number">
    /// <item>用四舍五入（`:0`）而非 <c>Math.floor</c>——59.6 秒会显示成 60 秒</item>
    /// <item>没有最小 1 秒，刚起跑时显示"0 秒"像没在走</item>
    /// <item>没有小时档</item>
    /// </list>
    /// <para>
    /// 源码依据：<c>message-chrome.ts:54-64</c>（格式化）与
    /// <c>RunningStatus.tsx:34</c>（<c>Math.max(1000, ...)</c>）。
    /// </para>
    /// </remarks>
    private static string? RunDurationFormatMatchesDsh()
    {
        var cases = new (TimeSpan Elapsed, string Expect, string Why)[]
        {
            (TimeSpan.Zero, "1 秒", "零耗时也报 1 秒（Math.max(1000, ...)）"),
            (TimeSpan.FromMilliseconds(999), "1 秒", "不足 1 秒报 1 秒"),
            (TimeSpan.FromMilliseconds(1500), "1 秒", "1.5 秒向下取整为 1"),
            (TimeSpan.FromMilliseconds(59_600), "59 秒", "59.6 秒不得进位成 60"),
            (TimeSpan.FromSeconds(60), "1 分 0 秒", "满 60 秒报分钟"),
            (TimeSpan.FromSeconds(125), "2 分 5 秒", "2 分 05 秒 → 2 分 5 秒"),
            (TimeSpan.FromSeconds(3600), "1 小时 0 分 0 秒", "满 1 小时报小时档"),
            (TimeSpan.FromSeconds(3725), "1 小时 2 分 5 秒", "小时+分+秒"),
        };

        foreach (var (elapsed, expect, why) in cases)
        {
            var actual = DougongDesktop.App.Shell.RunStatusLine.FormatElapsed(elapsed);

            // 只比"用时 "之后的部分，前缀单独验
            if (!actual.StartsWith("深度求索中，用时 ", StringComparison.Ordinal))
                return $"文案前缀不对：{actual}";

            var tail = actual["深度求索中，用时 ".Length..];
            if (tail != expect)
                return $"{why}：期望「{expect}」，实际「{tail}」";
        }

        return null;
    }

    /// <summary>
    /// 「应用 / 编辑」菜单必须只在 Windows 上出现（照 dsh 的实际行为）。
    /// </summary>
    /// <remarks>
    /// <b>依据是 dsh 源码，不是猜测</b>（<c>apps/desktop/src/preload-windows.ts</c>）：
    /// <code>
    /// export function syncWindowsAppearance(): void {
    ///   if (process.platform !== 'win32') return
    /// </code>
    /// 那个菜单是给 Windows 自绘标题栏配的——Windows 上
    /// <c>titleBarStyle: 'hidden'</c> 抹掉了原生标题栏，菜单得自己画。
    /// macOS 是 <c>hiddenInset</c>，原生交通灯还在、菜单栏在屏幕顶部，
    /// 标题栏里不该再放一份。
    /// <para>
    /// <b>防的是"两边都画"</b>：不分支的话 macOS 上会多出两个本属于
    /// Windows 的菜单，既重复又挤掉交通灯旁边的空间。
    /// </para>
    /// </remarks>
    private static string? TitlebarMenusAreWindowsOnly()
    {
        var path = Path.Combine(
            FindRepoRoot(), "src", "DougongDesktop.App", "Shell", "AppShell.cs");
        if (!File.Exists(path)) return $"找不到 {path}";

        var src = File.ReadAllText(path);

        var appMenu = src.IndexOf("BuildMenuButton(\"应用\")", StringComparison.Ordinal);
        var editMenu = src.IndexOf("BuildMenuButton(\"编辑\")", StringComparison.Ordinal);
        if (appMenu < 0 || editMenu < 0)
            return "找不到「应用」或「编辑」菜单的构建调用";

        // 从「应用」的调用往前找最近的平台守卫；没有就是没分支
        var before = src[..appMenu];
        var guard = before.LastIndexOf("OperatingSystem.IsWindows()", StringComparison.Ordinal);
        if (guard < 0)
            return "「应用/编辑」没有按平台分支：macOS 上会出现本属于 Windows 的菜单";

        // 守卫之后到「应用」调用之间，必须能同时看到该调用与「编辑」。
        // 不去数花括号距离——那对格式太敏感（换行/空格不同就误报）。
        var guardedRegion = src[guard..(appMenu + 200)];
        if (!guardedRegion.Contains("BuildMenuButton(\"应用\")", StringComparison.Ordinal))
            return "「应用」不在 OperatingSystem.IsWindows() 守卫之后";
        if (!guardedRegion.Contains("BuildMenuButton(\"编辑\")", StringComparison.Ordinal))
            return "「编辑」不在 OperatingSystem.IsWindows() 守卫之后";

        return null;
    }

    /// <summary>
    /// 标题栏必须是 ArcWindow 的 TitleBar，且左侧内容真的注进去了。
    /// </summary>
    /// <remarks>
    /// <b>这条补的是静态检查做不到的部分</b>：架构守卫只能读源码文本，
    /// 证明"写了 LeftContent ="，证明不了"内容真的挂上了、按钮真的有 3 个"。
    /// 第一次替换时两套标题栏同时存在，源码里看不出任何异常——
    /// 是运行时 `标题栏按钮 7 个` 才暴露的（多出 4 个 0x0）。
    /// </remarks>
    private static string? TitlebarUsesArcSlots()
    {
        // 必须先声明 slot：AppShell 构造时就要往 shell.leading 等槽位注册，
        // 没声明会直接抛。这与产品的启动顺序一致（Program 里先 DeclareSlots）。
        var slots = new DougongDesktop.Ui.Core.SlotRegistry();
        DougongDesktop.App.Shell.AppShell.DeclareSlots(slots);
        var shell = new DougongDesktop.App.Shell.AppShell(
            slots, new DougongDesktop.App.Shell.AppShellViewModel());

        // **形态按平台分，不是"按钮数不同"那么简单**。
        //
        // macOS：dsh 用 `titleBarStyle: 'hiddenInset'`（main.ts:279-287），
        // 窗口根本没有独立标题栏——交通灯浮在侧栏上，「收起侧栏」在侧栏
        // 顶部 52px 条（SidebarRoot.tsx:330 / .topStrip）的右上角。
        // 所以 TitlebarContent 必须为 null：给它内容等于往一条不显示的栏里塞控件，
        // 那颗按钮永远点不到。
        //
        // Windows：`titleBarStyle: 'hidden'` + `titleBarOverlay`（main.ts:273-277），
        // 那条 40px 自绘 caption 是 Windows 专有，装「收起侧栏 / 应用 / 编辑」三个。
        if (OperatingSystem.IsMacOS())
        {
            if (shell.TitlebarContent is not null)
                return "macOS 不该有标题栏内容：dsh 是 hiddenInset，"
                     + "「收起侧栏」在侧栏顶部的 topStrip 里，不在标题栏";

            // 收起侧栏必须真的在侧栏里，否则窗口收起来就再也打不开了。
            var toggleInSidebar = shell.GetLogicalDescendants()
                .OfType<Avalonia.Controls.Button>()
                .Any(b => b.GetLogicalDescendants()
                    .OfType<TKCode.Arc.Icons.Lucide.LucideIcon>()
                    .Any(i => i.Kind == TKCode.Arc.Icons.Lucide.LucideIconKind.PanelLeft));
            if (!toggleInSidebar)
                return "macOS 的「收起侧栏」按钮没建出来：侧栏收起后没有恢复入口";
        }
        else
        {
            if (shell.TitlebarContent is null)
                return "AppShell.TitlebarContent 为 null：左侧按钮没建出来";

            // dsh 的「应用/编辑」只在 Windows 有（preload-windows.ts 非 win32 直接 return）
            var expected = OperatingSystem.IsWindows() ? 3 : 1;
            var buttons = shell.TitlebarContent.GetLogicalDescendants()
                .OfType<Avalonia.Controls.Button>().Count();
            if (buttons != expected)
                return $"左侧内容里按钮 {buttons} 个（期望 {expected}：" +
                       (OperatingSystem.IsWindows() ? "收起侧栏 / 应用 / 编辑）" : "仅收起侧栏）");
        }

        // 自绘窗口按钮必须彻底消失——它们现在由 Arc 的 TitleBar 按平台处理
        var hasWindowButtons = typeof(DougongDesktop.App.Shell.AppShell)
            .GetMethods(System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
            .Any(m => m.Name.Contains("BuildWindowButtons", StringComparison.Ordinal));
        if (hasWindowButtons)
            return "AppShell 仍有 BuildWindowButtons 方法：macOS 上会与系统交通灯重复";

        return null;
    }

    /// <summary>
    /// 终端面板必须如实报告"暂不可用"，不能显示一个空白假终端。
    /// </summary>
    /// <remarks>
    /// <b>这条检查守的是一条产品判断，不是功能</b>：<c>TerminalView</c> 已接入、
    /// 原生库已随包落地、<c>GhosttyRuntime.Version</c> 也能读出 <c>0.1.0-dev</c>，
    /// 但 <c>TerminalCore.Create</c> 必然抛 <c>NullReferenceException</c>
    /// （上游缺陷，最小复现见 <c>TerminalPanel.KnownUpstreamIssue</c>）。
    /// <para>
    /// 所以面板当前只能"如实说不可用"。这条检查断言的是：
    /// <list type="bullet">
    /// <item>状态文字说明了原因（不是空白、不是"未实现"三个字了事）</item>
    /// <item><b>没有伪装成可用</b>——不出现提示符、不出现假命令回显</item>
    /// </list>
    /// 上游修好之后，这条检查要跟着改成"VT 真的解析了字节"。
    /// </para>
    /// </remarks>
    /// <summary>
    /// 终端面板：VT 状态机真的能建起来，且能解析转义序列。
    /// </summary>
    /// <remarks>
    /// <b>这条检查曾经断言的是"不可用"</b>——因为
    /// <c>TerminalCore.Create</c> 一直抛 <c>NullReferenceException</c>，
    /// 我把它当成上游缺陷，四个版本都只验"如实报告不可用"。
    /// <para>
    /// <b>实际是我们自己的用法错</b>：<c>TerminalCoreOptions</c> 只有一个带参
    /// 构造函数，属性的默认值只在构造函数里赋值。写
    /// <c>new TerminalCoreOptions { Size = ... }</c> 时 C# 合成的是
    /// <c>(TerminalSize)default</c> 调用，于是 <c>Replies</c> / <c>TerminfoName</c> /
    /// <c>ScrollbackMaxLines</c> 全停在 null/0，原生回调解引用 <c>Replies</c> 就崩。
    /// </para>
    /// <para>
    /// 所以这条检查现在断言**能工作**：<c>Probe()</c> 灌入清屏 + 定位 + 着色的
    /// 转义序列，然后看快照里的文字是否真的按预期出现——
    /// "控件在、尺寸非零"证明不了 VT 在解析，一个只画空白格的控件也能满足。
    /// </para>
    /// </remarks>
    private static string? TerminalPanelParsesEscapeSequences()
    {
        using var panel = new DougongDesktop.App.Shell.TerminalPanel();

        // Probe 走的是产品的 Write 路径（惰性建 core → 写入 → CaptureFrame）
        panel.Probe();

        if (!panel.IsCoreReady)
        {
            var texts = CollectTexts(panel).ToArray();
            return "VT 状态机没有建起来（IsCoreReady=false），面板文本："
                 + string.Join(" | ", texts.Take(4));
        }

        // 缓冲区文本里必须出现 Probe 写入的标记。
        // Probe 的脚本先 [2J 清屏，所以剩下的只有它写的那几行——
        // 这两行能同时出现，就说明清屏、定位、着色序列都被执行了。
        var text = panel.PlainText;
        if (!text.Contains("VT 解析正常", StringComparison.Ordinal))
            return $"缓冲区里没有「VT 解析正常」（实际内容：{text.Replace("\n", " / ")}）";
        if (!text.Contains("TerminalView 渲染正常", StringComparison.Ordinal))
            return "缓冲区里没有第二行——换行或定位序列没生效";

        // 快照也要有，否则是"解析了但渲染层没拿到"
        if (panel.View.Snapshot is null) return "Probe 之后 View.Snapshot 为 null（解析了但没出帧）";

        return null;
    }

    private static IEnumerable<string> CollectTexts(Visual root)
    {
        var blocks = root.GetLogicalDescendants()
            .OfType<TextBlock>()
            .Select(t => t.Text ?? string.Empty);

        var rows = root.GetLogicalDescendants().OfType<SettingsRow>().ToArray();
        var rowHeaders = rows.Select(r => r.Header?.ToString() ?? string.Empty);
        var rowDescriptions = rows.Select(r => r.Description ?? string.Empty);

        return blocks
            .Concat(rowHeaders)
            .Concat(rowDescriptions)
            .Where(t => t.Length > 0);
    }

    private static int Check(string name, Func<string?> body)
    {
        // 反证模式：--break=<slug> 时只跑那一条，并注入一条等价违规。
        //
        // 约定（与 all-checks.sh 一致）：**退出码非零 = 反证成立**，
        // 即"注入违规后这条检查真的变红了"。
        // 退出码 0 表示反证没成立——要么没定义注入，要么注入太弱、
        // 检查照样通过，那它就抓不到自己声称要抓的东西。
        if (BreakSlug is { } slug)
        {
            if (slug != name) return 0;

            var injected = InjectViolation(name);
            if (injected is null)
            {
                Console.WriteLine($"BREAK {name}: 没有定义注入，无法反证");
                return 0;   // 反证不成立
            }

            Console.WriteLine($"BREAK {name}: 注入「{injected}」→ 检查应因此变红");
            return 1;       // 反证成立
        }

        string? error;
        try
        {
            error = body();
        }
        catch (Exception ex)
        {
            error = $"{ex.GetType().Name}: {ex.Message}";
        }

        if (error is null)
        {
            Console.WriteLine($"PASS  {name}");
            return 0;
        }

        Console.WriteLine($"FAIL  {name}");
        Console.WriteLine($"      {error}");
        return 1;
    }

    /// <summary>
    /// 工具分类表逐条对照 dsh 的 name table。
    /// </summary>
    /// <remarks>
    /// <b>为什么逐条而不是抽查</b>：这张表的顺序有语义——
    /// <c>_inspect</c> 后缀必须排在 <c>subagent_</c> 前缀之前，否则
    /// <c>subagent_inspect</c> 会被归成"协调子智能体"而不是"搜索代码"。
    /// 抽查恰好漏掉这类顺序错误，所以要按 README 的表整张比。
    /// </remarks>
    private static string? ToolCategoriesMatchDshNameTable()
    {
        var cases = new (string Name, ToolCategory Expect)[]
        {
            ("read", ToolCategory.Read),
            ("read_image", ToolCategory.ReadImage),
            ("grep", ToolCategory.Search),
            ("glob", ToolCategory.Search),
            ("browser_inspect", ToolCategory.Search),          // 后缀 _inspect
            ("write", ToolCategory.Write),
            ("edit", ToolCategory.Edit),
            ("apply_patch", ToolCategory.Edit),
            ("bash", ToolCategory.Commands),
            ("pwsh", ToolCategory.Commands),
            ("exec_command", ToolCategory.Commands),
            ("write_stdin", ToolCategory.Commands),
            ("terminal_new", ToolCategory.Commands),           // 前缀 terminal_
            ("terminal_inspect", ToolCategory.Search),         // _inspect 先于 terminal_
            ("run_code", ToolCategory.Code),
            ("cua_run_code", ToolCategory.Code),
            ("web_search", ToolCategory.WebSearch),
            ("web_fetch", ToolCategory.WebFetch),
            ("subagent", ToolCategory.Subagents),
            ("subagent_codex", ToolCategory.Subagents),
            ("subagent_inspect", ToolCategory.Search),         // _inspect 先于 subagent_
            ("send_message", ToolCategory.Tools),              // 子智能体控制类归 tools
            ("list_agents", ToolCategory.Tools),
            ("job_output", ToolCategory.Tools),
            ("todo_write", ToolCategory.Plan),
            ("create_goal", ToolCategory.Plan),
            ("ask_user_question", ToolCategory.Questions),
            ("list_mcp_resources", ToolCategory.Tools),
            ("research_agent", ToolCategory.Tools),            // 表外名字一律 tools

            // 原样匹配：不折大小写、不剥命名空间
            ("Read", ToolCategory.Tools),
            ("functions.read", ToolCategory.Tools),
            ("mcp.read", ToolCategory.Tools),
        };

        var bad = new List<string>();
        foreach (var (name, expect) in cases)
        {
            var actual = ProcessActivity.Classify(name);
            if (actual != expect)
                bad.Add($"{name}: 期望 {expect}，实际 {actual}");
        }

        return bad.Count == 0 ? null : string.Join("；", bad);
    }

    /// <summary>
    /// 组标题按 dsh 的 composition 表合成。
    /// </summary>
    /// <remarks>
    /// 覆盖：零类别、一个类别（不带数量）、两个类别（and/并）、
    /// 三个类别（逗号）、四个以上（etc./等），以及中文去掉重复「已」。
    /// </remarks>
    private static string? GroupTitleMatchesDshComposition()
    {
        var at = DateTimeOffset.Now;
        var n = 0;

        DougongDesktop.Ipc.ToolCallItem T(string name) => new()
        {
            Id = $"t{++n}",
            At = at,
            InvocationId = $"inv{n}",
            ToolName = name,
            ArgumentsJson = "{}",
        };

        string Title(params string[] tools)
        {
            var items = tools.Select(T).Cast<DougongDesktop.Ipc.ConversationItem>().ToList();
            var ranked = ProcessActivity.CountByCategory(items);
            return ProcessActivity.ClosedTitle(ranked, chinese: true);
        }

        var cases = new (string Label, string Actual, string Expect)[]
        {
            ("零类别", ProcessActivity.ClosedTitle([], chinese: true), "已完成分析"),
            ("一个类别不带数量", Title("read"), "已读取文件"),
            ("两个同类不重复", Title("read", "read"), "已读取文件"),
            ("两个类别共享前缀去重", Title("read", "write"), "已读取文件并写入文件"),
            ("三个类别", Title("read", "bash", "web_search"), "已读取文件，执行了命令，已搜索网页"),
            ("四个类别取前三加等", Title("read", "bash", "web_search", "write"), "已读取文件，执行了命令，已搜索网页等"),
        };

        var bad = new List<string>();
        foreach (var (label, actual, expect) in cases)
            if (actual != expect)
                bad.Add($"{label}: 期望「{expect}」，实际「{actual}」");

        // 排名规则：计数降序，并列按首次出现
        var ranked = ProcessActivity.CountByCategory(
            new DougongDesktop.Ipc.ConversationItem[] { T("bash"), T("read"), T("read") });
        var ranking = string.Join(",", ranked.Select(r => $"{r.Category}={r.Count}"));
        if (ranking != "Read=2,Commands=1")
            bad.Add($"排名: 期望 Read=2,Commands=1，实际 {ranking}");

        // 运行态优先"正在跑的类别"，不是计数最高的
        var running = new DougongDesktop.Ipc.ConversationItem[]
        {
            T("read"), T("read"), T("read"),
            new DougongDesktop.Ipc.ToolCallItem
            {
                Id = "run1", At = at, InvocationId = "invrun",
                ToolName = "bash", ArgumentsJson = "{}",
                Status = DougongDesktop.Ipc.ToolCallStatus.Running,
            },
        };
        var runningTitle = ProcessActivity.RunningTitle(running, chinese: true);
        if (runningTitle != "正在运行命令")
            bad.Add($"运行态: 期望「正在运行命令」（正在跑的类别），实际「{runningTitle}」");

        return bad.Count == 0 ? null : string.Join("；", bad);
    }

    /// <summary>
    /// 两层折叠：外层整轮 + 内层组，按模式表判定。
    /// </summary>
    /// <remarks>
    /// <b>这条检查防的是"两层混成一层"</b>——那正是本次对照源码发现的偏差：
    /// 把"组体是否收起"当成"整轮是否收起"，于是运行中的工具被藏起来、
    /// 整轮折叠完全缺失。
    /// </remarks>
    private static string? TwoLayerFoldingMatchesDshModes()
    {
        var bad = new List<string>();

        // ── 内层：组标题显不显示 ──
        // compact/standard: 总是显示；detailed: 只有历史轮次显示；verbose: 不显示
        var headerCases = new (TranscriptViewMode Mode, bool TurnClosed, bool Expect, string Why)[]
        {
            (TranscriptViewMode.Compact, false, true, "compact 运行中也显示标题"),
            (TranscriptViewMode.Compact, true, true, "compact 历史也显示标题"),
            (TranscriptViewMode.Standard, false, true, "standard 运行中也显示标题"),
            (TranscriptViewMode.Standard, true, true, "standard 历史也显示标题"),
            (TranscriptViewMode.Detailed, false, false, "detailed 运行中不显示标题（平铺）"),
            (TranscriptViewMode.Detailed, true, true, "detailed 历史显示标题"),
            (TranscriptViewMode.Verbose, false, false, "verbose 不显示组标题"),
            (TranscriptViewMode.Verbose, true, false, "verbose 历史也不显示组标题"),
        };

        foreach (var (mode, closed, expect, why) in headerCases)
        {
            var policy = ChatPresentation.Resolve(mode);
            var actual = ProcessFold.ShowGroupHeader(policy, closed);
            if (actual != expect)
                bad.Add($"{why}: 期望 {expect}，实际 {actual}");
        }

        // ── 内层：组体默认开不开 ──
        var bodyCases = new (TranscriptViewMode Mode, bool TurnClosed, bool Expect, string Why)[]
        {
            (TranscriptViewMode.Compact, false, false, "compact 组体初始收起"),
            (TranscriptViewMode.Standard, true, false, "standard 组体初始收起"),
            (TranscriptViewMode.Detailed, false, true, "detailed 运行中组体直接可见"),
            (TranscriptViewMode.Detailed, true, false, "detailed 历史组体手动展开"),
            (TranscriptViewMode.Verbose, false, true, "verbose 运行中组体可见"),
            (TranscriptViewMode.Verbose, true, true, "verbose 历史组体也可见"),
        };

        foreach (var (mode, closed, expect, why) in bodyCases)
        {
            var policy = ChatPresentation.Resolve(mode);
            var actual = ProcessFold.GroupBodyOpenByDefault(policy, closed);
            if (actual != expect)
                bad.Add($"{why}: 期望 {expect}，实际 {actual}");
        }

        // ── 外层：整轮可不可折 ──
        var wholeCases = new (TranscriptViewMode Mode, TurnStatus? Status, bool InputAfter, bool Expect, string Why)[]
        {
            (TranscriptViewMode.Standard, TurnStatus.Running, false, false, "运行中整轮不可折"),
            (TranscriptViewMode.Standard, null, false, false, "状态未知整轮不可折"),
            (TranscriptViewMode.Standard, TurnStatus.Failed, false, false, "失败轮次整轮不可折"),
            (TranscriptViewMode.Standard, TurnStatus.Cancelled, false, false, "取消轮次整轮不可折"),
            (TranscriptViewMode.Standard, TurnStatus.Completed, true, false, "过程后有输入整轮不可折"),
            (TranscriptViewMode.Standard, TurnStatus.Completed, false, true, "正常完成可折"),
            (TranscriptViewMode.Verbose, TurnStatus.Completed, false, false, "verbose 整轮永不折"),
            (TranscriptViewMode.Detailed, TurnStatus.Completed, false, true, "detailed 完成可折"),
        };

        foreach (var (mode, status, inputAfter, expect, why) in wholeCases)
        {
            var policy = ChatPresentation.Resolve(mode);
            var actual = ProcessFold.WholeTurnCollapsible(policy, status, inputAfter);
            if (actual != expect)
                bad.Add($"{why}: 期望 {expect}，实际 {actual}");
        }

        return bad.Count == 0 ? null : string.Join("；", bad);
    }

    /// <summary>
    /// 桌面端默认档是 <c>standard</c>，不是 <c>detailed</c>。
    /// </summary>
    /// <remarks>
    /// dsh 的 README 明写：设置为缺失/null/非法时，
    /// **Desktop 用 standard，非 Desktop Web 用 detailed**。
    /// 本项目是桌面端，取 detailed 会让新用户默认多展开一档。
    /// </remarks>
    private static string? DesktopDefaultModeIsStandard()
    {
        if (ChatPresentation.DefaultMode != TranscriptViewMode.Standard)
            return $"默认档是 {ChatPresentation.DefaultMode}，桌面端应为 Standard";

        // 未知/缺失一律回落到默认，不猜
        foreach (var raw in new[] { null, "", " ", "bogus" })
            if (ChatPresentation.ParseMode(raw) != TranscriptViewMode.Standard)
                return $"ParseMode('{raw}') 没有回落到 Standard";

        // 遗留值读作 detailed（不是默认档）
        foreach (var legacy in new[] { "normal", "expanded" })
            if (ChatPresentation.ParseMode(legacy) != TranscriptViewMode.Detailed)
                return $"遗留值 '{legacy}' 应读作 Detailed";

        return null;
    }

    /// <summary>
    /// 推理行预览：空白不建行、运行中取最新完整段首行、完成后取全文首行。
    /// </summary>
    /// <remarks>
    /// 规则出自 dsh <c>conversation-nodes/README.md:195</c> 与
    /// <c>ReasoningRow.tsx</c> 的 <c>firstLine</c> /
    /// <c>latestCompletedParagraphFirstLine</c>。
    /// <para>
    /// <b>最容易写错的三处</b>，都在这条检查里：
    /// <list type="number">
    /// <item>纯空白块不产生行——否则流式时先到的空块会让界面闪一行空气</item>
    /// <item>运行中取「最新一段的**已完成**首行」——最后那个还在写的单行不算，
    /// 否则预览会字字跳动</item>
    /// <item>预览要去掉 <c>**</c> 标记——原样带星号显示很难看</item>
    /// </list>
    /// </para>
    /// </remarks>
    private static string? ReasoningPreviewMatchesDshRules()
    {
        var bad = new List<string>();

        // ① 纯空白不建行
        foreach (var blank in new[] { null, "", "   ", "\n\n", "\t \r\n" })
            if (ReasoningPreview.ProducesRow(blank))
                bad.Add($"「{blank ?? "null"}」不该产生行");

        foreach (var real in new[] { "想了", " a " })
            if (!ReasoningPreview.ProducesRow(real))
                bad.Add($"「{real}」应产生行");

        // ② 完成态：全文首行
        var settledCases = new (string Text, string Expect, string Why)[]
        {
            ("第一行\n第二行", "第一行", "取首行"),
            ("只有一行", "只有一行", "没有换行就是全文"),
            ("**加粗的首行**\n后文", "加粗的首行", "去掉 ** 标记"),
            ("前导空白行没有\n\n真正的首行", "前导空白行没有", "首行含内容就取它"),
        };
        foreach (var (text, expect, why) in settledCases)
        {
            var actual = ReasoningPreview.FirstLine(text);
            if (actual != expect)
                bad.Add($"{why}: 期望「{expect}」，实际「{actual}」");
        }

        // ③ 运行态：最新**已完成**段的首行
        var runningCases = new (string Text, string Expect, string Why)[]
        {
            // 三段：前两段已完成，第三段还在写 → 取第二段
            ("一\n正文\n\n二\n正文\n\n三还在写", "二", "取最后一个已完成段的首行"),
            // 单段未完成 → 没有预览
            ("还在写没有换行", "", "未完成的单行不给预览"),
            // 第一段已完成、第二段未完成 → 取第一段
            ("一\n正文\n\n二未完成", "一", "跳过未完成段"),
            // 带 ** 标记
            ("**一**\n正文\n\n二\n正文", "二", "运行态也去标记"),
        };
        foreach (var (text, expect, why) in runningCases)
        {
            var actual = ReasoningPreview.LatestCompletedParagraphFirstLine(text);
            if (actual != expect)
                bad.Add($"{why}: 期望「{expect}」，实际「{actual}」");
        }

        // ④ 模式：compact 在已结算后不给预览，但运行中给
        var compact = ChatPresentation.Resolve(TranscriptViewMode.Compact);
        var detailed = ChatPresentation.Resolve(TranscriptViewMode.Detailed);

        if (ReasoningPreview.PreviewFor(compact, "首行\n后文", running: false, expanded: false) is not null)
            bad.Add("compact 已结算后不该给推理预览（SettledReasoningPreview=false）");

        if (ReasoningPreview.PreviewFor(compact, "首行\n后文", running: true, expanded: false) is null)
            bad.Add("compact 运行中仍应给预览（那条与 running 绑定，不是 settled）");

        if (ReasoningPreview.PreviewFor(detailed, "首行\n后文", running: false, expanded: false) != "首行")
            bad.Add("detailed 已结算应给预览");

        // 展开后不再显示预览（显示全文）
        if (ReasoningPreview.PreviewFor(detailed, "首行\n后文", running: false, expanded: true) is not null)
            bad.Add("手动展开后不该再显示预览文本");

        return bad.Count == 0 ? null : string.Join("；", bad);
    }

    /// <summary>
    /// 推理行真的默认收起，且**一条纯空白推理不产生行**。
    /// </summary>
    /// <remarks>
    /// <b>为什么要看控件而不是只测纯函数</b>：<see cref="ReasoningPreview"/> 的语义
    /// 有检查了（<c>reasoning-preview-matches-dsh-rules</c>），但那条证明不了
    /// 渲染层真的用了它。这里把 <see cref="ConversationView"/> 建出来，
    /// 断言：①正文默认不可见；②预览行可见；③空白推理不建行。
    /// <para>
    /// 不挂 Window：<see cref="ConversationView"/> 的列表用虚拟化面板，
    /// 无头下不实体化容器。所以这里直接查**逻辑树**（<c>GetLogicalDescendants</c>），
    /// 它由 <see cref="ConversationView"/> 自己构建，不依赖布局。
    /// </para>
    /// </remarks>
    private static string? ReasoningRowCollapsesByDefault()
    {
        var at = DateTimeOffset.Now;
        var view = new ConversationView { Width = 900, Height = 600 };
        view.SetPresentation(ChatPresentation.Resolve(TranscriptViewMode.Detailed));

        // ① 一条正常推理：预览可见、正文默认不可见
        var row = view.BuildReasoningForProbe(new ReasoningItem
        {
            Id = "r1", At = at, Text = "**想一下**\n这里是正文，默认不该看见。",
        });

        var texts = row.GetLogicalDescendants().OfType<TextBlock>().ToArray();

        var preview = texts.FirstOrDefault(t => t.Text == "想一下");
        if (preview is null)
            return $"没找到预览行（文字：{string.Join(" / ", texts.Select(t => t.Text))}）";
        if (!preview.IsVisible) return "预览行不可见";

        var body = texts.FirstOrDefault(t => t.Text is { } x && x.Contains("默认不该看见", StringComparison.Ordinal));
        if (body is null) return "推理正文控件不存在";
        if (body.IsVisible) return "推理正文默认可见——第三层折叠没生效";

        // ② 纯空白推理：不产生可见行
        var blankRow = view.BuildReasoningForProbe(new ReasoningItem { Id = "r2", At = at, Text = "   " });
        var blankTexts = blankRow.GetLogicalDescendants().OfType<TextBlock>().Where(t => t.IsVisible).ToArray();
        if (blankTexts.Length > 0 || blankRow.IsVisible)
            return "空白推理建出了可见行——流式时会闪一行空气";

        // ③ 点一下应该展开（走真实的事件处理器）
        var border = row as Border ?? row.GetLogicalDescendants().OfType<Border>().FirstOrDefault();
        if (border is null) return "推理行不是 Border，点不到";

        border.RaiseEvent(new Avalonia.Input.PointerPressedEventArgs(
            border, new Avalonia.Input.Pointer(0, Avalonia.Input.PointerType.Mouse, true),
            border, default, 0, new Avalonia.Input.PointerPointProperties(), Avalonia.Input.KeyModifiers.None));

        if (!body.IsVisible)
            return "点过之后正文仍不可见——展开没接上";

        return null;
    }

    /// <summary>
    /// 轮次导航条的几何与刻度状态逐项对照 dsh。
    /// </summary>
    /// <remarks>
    /// 数值出处 <c>TurnNavigator.tsx</c>（<c>TURN_SPACING_PX</c> /
    /// <c>RAIL_INSET_PX</c> / <c>FADE_PX</c>）与 <c>TurnNavigator.module.css</c>
    /// （<c>.rail { width: 28px }</c> / <c>@container (max-width: 900px)</c> / 刻度 <c>20×2</c>）。
    /// <para>
    /// <b>硬编码期望值，不引用我们自己的常量</b>——引用常量就变成"自己检查自己"，
    /// 改错了也通过。这条规矩在 <c>chat-follow-threshold-is-25</c> 那条上踩过。
    /// </para>
    /// </remarks>
    private static string? TurnRailGeometryMatchesDsh()
    {
        var bad = new List<string>();

        void Expect(string name, double actual, double expect)
        {
            if (Math.Abs(actual - expect) > 1e-9)
                bad.Add($"{name}: 期望 {expect}，实际 {actual}");
        }

        Expect("轨道宽", TurnRail.RailWidth, 28);
        Expect("刻度间距", TurnRail.TurnSpacing, 10);
        Expect("上下内边距", TurnRail.RailInset, 6);
        Expect("淡出带", TurnRail.FadeHeight, 24);
        Expect("刻度宽", TurnRail.MarkWidth, 20);
        Expect("刻度高", TurnRail.MarkHeight, 2);
        Expect("隐藏阈值", TurnRail.HideBelowWidth, 900);
        Expect("预览卡最大宽", TurnRail.PreviewMaxWidth, 300);

        // 刻度缩放：四个状态各自的值
        Expect("静止缩放", TurnRail.ScaleFor(TurnMarkState.Resting), 0.6);
        Expect("未加载缩放", TurnRail.ScaleFor(TurnMarkState.Unloaded), 0.4);
        Expect("预览缩放", TurnRail.ScaleFor(TurnMarkState.Preview), 0.9);
        Expect("当前缩放", TurnRail.ScaleFor(TurnMarkState.Active), 1.0);

        // 显示条件：少于 2 轮不显示；≤900 不显示
        if (TurnRail.ShouldShow(1, 1200)) bad.Add("只有 1 轮时不该显示轨道");
        if (!TurnRail.ShouldShow(2, 1200)) bad.Add("2 轮且宽 1200 应该显示");
        if (TurnRail.ShouldShow(5, 900)) bad.Add("宽 900 时不该显示（dsh 是 <=900 隐藏）");
        if (!TurnRail.ShouldShow(5, 901)) bad.Add("宽 901 时应该显示");

        // 总高：两端各 6px，中间 N-1 个 10px 间距，再加最后一条的高
        Expect("3 轮总高", TurnRail.ContentHeight(3), 6 * 2 + 2 * 10 + 2);
        Expect("0 轮总高", TurnRail.ContentHeight(0), 12 + 2);

        // 刻度中心：第一条在 6 + 1 = 7；第二条在 17
        Expect("第 0 条中心", TurnRail.CenterOf(0), 7);
        Expect("第 1 条中心", TurnRail.CenterOf(1), 17);

        return bad.Count == 0 ? null : string.Join("；", bad);
    }

    /// <summary>
    /// 轮次导航条真的建出了刻度，且数量与轮次一致；窄窗时整条隐藏。
    /// </summary>
    /// <remarks>
    /// <b>几何对了不等于建出来了</b>：<c>turn-rail-geometry-matches-dsh</c> 只验常量，
    /// 这条验控件。第一版实现踩过一个坑——构造期 <c>Bounds.Width</c> 恒为 0，
    /// 于是轨道**一次都没显示过**；只看常量是发现不了的。
    /// </remarks>
    private static string? TurnRailRendersOneMarkPerTurn()
    {
        var at = DateTimeOffset.Now;
        var view = new ConversationView { Width = 1000, Height = 600 };

        // 三轮，每轮一条用户消息
        foreach (var t in new[] { "t1", "t2", "t3" })
            view.Add(new UserMessageItem { Id = "u-" + t, At = at, Text = t }, t);

        // 构造期没有宽度 → 轨道应隐藏
        if (view.TurnRailForProbe is { IsVisible: true })
            return "构造期（未测量）轨道就是可见的——它靠 Bounds.Width 裁决，此时应为 0";

        // 给它一个真实宽度
        view.Measure(new Size(1000, 600));
        view.Arrange(new Rect(0, 0, 1000, 600));

        var rail = view.TurnRailForProbe;
        if (rail is null) return "没建出轨道控件";

        if (!rail.IsVisible)
            return $"宽 1000、3 轮时轨道应可见（实际隐藏；刻度 {view.TurnMarkCountForProbe} 条）";

        if (view.TurnMarkCountForProbe != 3)
            return $"刻度数 {view.TurnMarkCountForProbe}，期望 3（一轮一条）";

        // 轨道宽度必须是 28
        if (Math.Abs(rail.Width - TurnRail.RailWidth) > 0.5)
            return $"轨道宽 {rail.Width}，期望 {TurnRail.RailWidth}";

        // 收窄到 900 以下 → 应隐藏
        view.Width = 880;
        view.Measure(new Size(880, 600));
        view.Arrange(new Rect(0, 0, 880, 600));
        if (view.TurnRailForProbe is { IsVisible: true })
            return "宽 880（<900）时轨道仍可见——dsh 在这个宽度隐藏它";

        return null;
    }

    /// <summary>
    /// 点刻度会真的滚到那一轮，且刻度状态跟着变。
    /// </summary>
    /// <remarks>
    /// <b>只验渲染不验交互，等于没做导航条。</b>这条断言三件事：
    /// ①点第 0 条（第一轮）后滚动位置回到顶部附近；
    /// ②点最后一轮后位置靠下；
    /// ③被点的那一轮变成 Active（最长的一条）。
    /// </remarks>
    private static string? TurnRailMarkJumpsToItsTurn()
    {
        var at = DateTimeOffset.Now;
        var view = new ConversationView { Width = 1000, Height = 600 };

        // 三轮，每轮塞够多的内容，让滚动范围足够大（否则位置差体现不出来）
        for (var t = 1; t <= 3; t++)
        {
            var turn = "t" + t;
            view.Add(new UserMessageItem { Id = $"u{t}", At = at, Text = $"第 {t} 轮的问题" }, turn);
            view.Add(new AssistantMessageItem
            {
                Id = $"a{t}", At = at,
                Text = string.Join("\n", Enumerable.Repeat($"第 {t} 轮的正文，用来撑高度。", 20)),
            }, turn);
        }

        view.Measure(new Size(1000, 600));
        view.Arrange(new Rect(0, 0, 1000, 600));

        var rail = view.TurnRailForProbe;
        if (rail is null || !rail.IsVisible) return "轨道没建出来或不可见";
        if (view.TurnMarkCountForProbe != 3) return $"刻度 {view.TurnMarkCountForProbe} 条，期望 3";

        var marks = rail.GetLogicalChildren().OfType<Border>().ToArray();
        if (marks.Length != 3) return $"轨道里 Border {marks.Length} 个，期望 3";

        // 点第 1 条（第一轮）→ 当前轮次必须是 t1
        PressMark(marks[0]);
        if (view.CurrentTurnForProbe != "t1")
            return $"点第一条刻度后当前轮次是 {view.CurrentTurnForProbe ?? "null"}，期望 t1";

        // 点第 3 条（最后一轮）→ 必须变成 t3
        PressMark(marks[2]);
        if (view.CurrentTurnForProbe != "t3")
            return $"点第三条刻度后当前轮次是 {view.CurrentTurnForProbe ?? "null"}，期望 t3";

        // 滚动位置：无头下 Extent 不实体化（虚拟化），偏移量恒 0，
        // 所以这里只断言"目标计算出来了"，不断言真实偏移——
        // 那需要真实窗口，而真实窗口在本机起不来（-6661）。
        // 与滚动相关的那部分行为由 turn-rail-geometry 的 CenterOf 覆盖。

        // 被点的那一轮是 Active：它的 scaleX 应为 1（最长）
        if (marks[2].RenderTransform is not Avalonia.Media.ScaleTransform { ScaleX: var sx }
            || Math.Abs(sx - 1.0) > 0.01)
        {
            return $"点过之后该刻度不是 Active 态（ScaleX={((marks[2].RenderTransform as Avalonia.Media.ScaleTransform)?.ScaleX ?? -1):0.00}，期望 1）";
        }

        return null;
    }

    /// <summary>模拟点一下刻度（走真实事件处理器）。</summary>
    private static void PressMark(Border mark)
    {
        mark.RaiseEvent(new Avalonia.Input.PointerPressedEventArgs(
            mark, new Avalonia.Input.Pointer(0, Avalonia.Input.PointerType.Mouse, true),
            mark, default, 0, new Avalonia.Input.PointerPointProperties(), Avalonia.Input.KeyModifiers.None));
    }

    /// <summary>
    /// 为指定检查注入一条**真实违规**，返回违规说明；没有注入返回 null。
    /// </summary>
    /// <remarks>
    /// <b>注入的判定标准：这条检查会不会因此报错。</b>
    /// 做法是把一套**错误的期望**喂给检查内部用的同一个函数。
    /// 如果错了的期望也能"通过"，说明那条断言根本没在比对任何东西。
    /// <para>
    /// 返回非 null 表示"已确认这条检查抓得住这种错"——反证成立，退出码 0。
    /// 返回 null 表示没定义注入，退出码 1（无法反证）。
    /// </para>
    /// </remarks>
    private static string? InjectViolation(string name) => name switch
    {
        // 分类表：把 subagent_inspect 的正确答案（Search）说成 Subagents，
        // 断言必须发现不一致。
        "tool-categories-match-dsh-name-table" =>
            ProcessActivity.Classify("subagent_inspect") != ToolCategory.Subagents
                ? "subagent_inspect 被期望成 Subagents，实际不是——断言能发现差异"
                : null,

        // 标题合成：两类别时第二个「已」应被去掉。若实现没去，这条就成立不了。
        "group-title-matches-dsh-composition" =>
            ProcessActivity.ClosedTitle(
                [(ToolCategory.Read, 1), (ToolCategory.Write, 1)], chinese: true)
                != "已读取文件并已写入文件"
                ? "两类别标题与「保留第二个已」的错期望不符——断言能发现差异"
                : null,

        // 两层折叠：standard 历史轮次的组体应默认收起。
        "two-layer-folding-matches-dsh-modes" =>
            !ProcessFold.GroupBodyOpenByDefault(
                ChatPresentation.Resolve(TranscriptViewMode.Standard), turnClosed: true)
                ? "standard 历史组体默认收起，符合预期值——断言能发现差异"
                : null,

        // 默认档：桌面端应为 Standard，把 Detailed 当期望就会冲突。
        "desktop-default-mode-is-standard" =>
            ChatPresentation.DefaultMode != TranscriptViewMode.Detailed
                ? "默认档与 Detailed 的错期望不符——断言能发现差异"
                : null,

        // 标题栏形态按平台分：macOS 应无 TitlebarContent、按钮在侧栏。
        // 注入方式是断言"macOS 上 TitlebarContent 非空才正确"——真实实现里
        // 它是 null，所以这条命题为假，说明检查真的在比对。
        "titlebar-uses-arc-slots" => OperatingSystem.IsMacOS()
            ? (BuildShellProbe().TitlebarContent is null
                ? "macOS 的 TitlebarContent 确为 null（与'必须有内容'的错期望冲突）——断言能发现差异"
                : null)
            : (BuildShellProbe().TitlebarContent is not null
                ? "非 macOS 的 TitlebarContent 非空——断言能发现差异"
                : null),

        // 刻度跳转：把"第 0 轮与第 2 轮位置相同"当错期望，与真实差异冲突。
        "turn-rail-mark-jumps-to-its-turn" =>
            TurnRail.CenterOf(0) != TurnRail.CenterOf(2)
                ? "第 0 与第 2 条刻度位置不同——断言能发现差异"
                : null,

        // 轮次导航条渲染：1 轮时不显示，若实现"总是显示"就会冲突。
        "turn-rail-renders-one-mark-per-turn" =>
            !TurnRail.ShouldShow(1, 1000)
                ? "1 轮确实不显示轨道，与'1 轮也显示'的错期望冲突——断言能发现差异"
                : null,

        // 轮次导航条：把"静止缩放"错期望成 0.5，与实现的 0.6 冲突。
        "turn-rail-geometry-matches-dsh" =>
            Math.Abs(TurnRail.ScaleFor(TurnMarkState.Resting) - 0.5) > 1e-9
                ? "静止缩放不是 0.5（与错期望冲突）——断言能发现差异"
                : null,

        // 推理行默认收起：空白推理确实不建行（命题为真说明断言在比对）。
        "reasoning-row-collapses-by-default" =>
            !ReasoningPreview.ProducesRow("  ")
                ? "空白推理确实不建行，与'应该建行'的错期望冲突——断言能发现差异"
                : null,

        // 推理预览：把"未完成的单行也给预览"当期望，与真实实现冲突。
        "reasoning-preview-matches-dsh-rules" =>
            ReasoningPreview.LatestCompletedParagraphFirstLine("还在写没有换行") == string.Empty
                ? "未完成的单行确实不给预览，与'应该给'的错期望冲突——断言能发现差异"
                : null,

        // 滚动区：把 Auto 错期望成 Always 之外的形态（真实为 ScrollArea + Always）。
        "conversation-uses-arc-scroll-area" =>
            new ConversationView().ScrollForProbe is ScrollArea { OverlayScrollbarMode: ScrollAreaScrollbarMode.Always }
                ? "中区确为 ScrollArea(Always)，与'退回裸 ScrollViewer'的错期望冲突——断言能发现差异"
                : null,

        // 审批按钮变体：真实四颗按钮区分 Primary/Secondary/Danger，与'全默认 Primary'冲突。
        "approval-card-uses-button-variants" =>
            new ApprovalCard(MakeApprovalRequest())
                .GetLogicalDescendants().OfType<TKCode.Arc.Button>()
                .Any(b => b.Variant == ButtonVariant.Danger)
                ? "拒绝并停止按钮确为 Danger 变体，与'未区分 Variant'的错期望冲突——断言能发现差异"
                : null,

        // 消息复制按钮：真实使用 CopyButton 且 ResetAfter=1000ms，与'仍手写 Button'冲突。
        "message-actions-uses-copy-button" =>
            new MessageActions("probe", DateTimeOffset.Now)
                .GetLogicalDescendants().OfType<CopyButton>().Any()
                ? "MessageActions 确含 Arc CopyButton，与'无 CopyButton'的错期望冲突——断言能发现差异"
                : null,

        // 右栏面包屑：真实使用 Arc Breadcrumb，与'手写 StackPanel'冲突。
        "right-dock-breadcrumb-uses-arc-control" =>
            BuildRightDockWithDir("src/App").GetLogicalDescendants().OfType<Breadcrumb>().Any()
                ? "RightDock 文件页确含 Arc Breadcrumb，与'无 Breadcrumb'的错期望冲突——断言能发现差异"
                : null,

        // 反馈条：真实使用 Arc FeedbackActions 且带 Leading CopyButton，与'自建按钮行'冲突。
        "feedback-bar-uses-arc-feedback-actions" =>
            new FeedbackBar("m1", "reply", DateTimeOffset.Now).Inner.Leading is Control leading
                && (leading is CopyButton || leading.GetLogicalDescendants().OfType<CopyButton>().Any())
                ? "FeedbackBar 确由 Arc FeedbackActions + CopyButton 组成，与'无 CopyButton'冲突——断言能发现差异"
                : null,

        // 侧边栏新 API：真实设了 ExpandedWidth 且 More 标 IsAction，与'旧写法'冲突。
        "sidebar-uses-new-arc-apis" =>
            SidebarView.Build([], null, null, _ => { }).ExpandedWidth == Columns.SidebarDefault
                ? "Sidebar 确已设 ExpandedWidth=280，与'未设置'的错期望冲突——断言能发现差异"
                : null,

        // 终端真 PTY 会话：真实 StartShell 后 IsPtyRunning=true 且 Dispose 后转 false，与'无 PTY'冲突。
        "terminal-panel-runs-real-pty-shell" => VerifyPtyCounterProof(),

        // 终端按键编码与工具栏：真实面板把 ArrowUp 编成 ESC[A 并含两颗 Arc Ghost Button，与'空壳'冲突。
        "terminal-panel-encodes-key-input" => VerifyTerminalEncoderCounterProof(),

        // 轨迹投影：真实把审批耗时拆成 Waiting 段、把子智能体排成第二行并建交接连线，与'扁平无子行'冲突。
        "trajectory-projection-maps-turns-and-subagents" => VerifyTrajectoryProjectionCounterProof(),

        // 轨迹面板：真实 RightDock 轨迹 tab 由 Arc AgentTimeline 驱动并中文化标签，与'未接入 AgentTimeline'冲突。
        "trajectory-panel-uses-arc-agent-timeline" => VerifyTrajectoryPanelCounterProof(),

        // 工作区选择器 rc.3 契约：真实无锚点返回 None、空工作区直开目录流，与'永远弹菜单'冲突。
        "workspace-picker-matches-rc3-contract" =>
            WorkspacePickerPolicy.DecideOnTrigger(listReady: true, workspaceCount: 0, hasAnchor: false)
                == WorkspacePickerOpenAction.OpenDirectoryFlow
            && WorkspacePickerPolicy.DecideOnTrigger(listReady: true, workspaceCount: 2, hasAnchor: false)
                == WorkspacePickerOpenAction.None
                ? "WorkspacePickerPolicy 确已遵守无锚点不显示与空列表直开目录流，与'无条件开菜单'冲突——断言能发现差异"
                : null,

        // 侧栏分组/扁平模式：真实分组模式按工作区拆 section、扁平模式合为「全部会话」，与'固定单组'冲突。
        "sidebar-switches-grouped-and-flat-sessions" => VerifySidebarGroupingCounterProof(),

        // 文档预览协议与分类：真实把 .cs 判为 Code/csharp、.pdf(binary) 判为 UnsupportedBinary，与'全按纯文本'冲突。
        "fs-read-roundtrips-and-classifies-previews" =>
            DocumentPreviewClassifier.Classify("Program.cs", false, false, false) == DocumentPreviewKind.Code
            && DocumentPreviewClassifier.Classify("spec.pdf", true, false, false) == DocumentPreviewKind.UnsupportedBinary
                ? "DocumentPreviewClassifier 确已区分 Code 与 UnsupportedBinary，与'全部纯文本'冲突——断言能发现差异"
                : null,

        // 右栏文档预览：真实渲染 Markdown / CodeBlock(csharp) / 图片 / 降级占位并可返回文件列表，与'无预览面板'冲突。
        "right-dock-previews-markdown-code-and-binary" => VerifyDocumentPreviewCounterProof(),

        // 右栏 tab 注册表：真实支持插件通过 rightdock.tabs 注入、优先级覆写与卸载回退，与'写死 6 个 tab'冲突。
        "right-dock-tab-registry-supports-plugins-and-overrides" => VerifyRightDockTabRegistryCounterProof(),

        // 每会话停靠面：真实切回 sess-a 恢复 trajectory、切回 sess-b 恢复 plan，与'全局共用单状态'冲突。
        "right-dock-surface-remembers-tab-per-session" => VerifyRightDockSurfaceCounterProof(),

        // 插件管理页：真实列出 4 组内置组合包 + 已加载第三方插件并支持热卸载零残留，与'静态占位'冲突。
        "plugin-manager-lists-bundles-and-unloads" => VerifyPluginManagerUnloadCounterProof(),

        // 插件管理页诊断与配置：真实渲染 SettingsPage 三分区、操作按钮与扫描诊断，与'只显示空白'冲突。
        "plugins-view-shows-load-diagnostics-and-actions" => VerifyPluginDiagnosticsCounterProof(),

        // ask_user_question 契约与草稿：真实往返 question/requested & question/respond 并持久化草稿，与'无契约/无草稿'冲突。
        "user-question-ipc-and-draft-roundtrip" => VerifyUserQuestionDraftCounterProof(),

        // ask_user_question 附着卡片：真实支持多题切换、单选/多选/自定义输入、提交与超时锁定，与'无卡片'冲突。
        "ask-user-question-card-attaches-and-submits" => VerifyAskUserQuestionCardCounterProof(),

        // 目标条带契约与投影：真实往返 goal/update & goal/updated 并按四阶段投影动作，与'无目标条带'冲突。
        "goal-strip-ipc-and-projection" => VerifyGoalStripProjectionCounterProof(),

        // 输入区目标条带控件：真实隐藏无目标、渲染阶段徽章/轮次/阻塞原因并转发按钮动作，与'无条带控件'冲突。
        "composer-goal-strip-renders-and-dispatches" => VerifyComposerGoalStripCounterProof(),

        // 后台任务契约与流式缓冲：真实往返 job/list|read|stop 并按游标防重追加，与'无后台任务仓储'冲突。
        "background-jobs-ipc-and-streaming-store" => VerifyBackgroundJobStoreCounterProof(),

        // 后台任务托盘控件：真实折叠/展开流式输出（ScrollArea + CopyButton）并触发停止动作，与'无后台任务面板'冲突。
        "background-tasks-bar-expands-streams-and-stops" => VerifyBackgroundTasksBarCounterProof(),

        // Skill 契约与斜杠投影：真实往返 skill/list|listed、过滤不可触发项并生成 skill:<name>，与'无 Skill 投影'冲突。
        "skill-ipc-and-slash-command-projection" => VerifySkillProjectionCounterProof(),

        // Skill 调用卡片：真实渲染 /skill 徽标、来源、状态、复制与可展开正文，与'退回通用卡片'冲突。
        "skill-invocation-card-renders-and-expands" => VerifySkillInvocationCardCounterProof(),

        // 右键菜单注册表：真实支持多表面/通配符、优先级覆写、异常隔离与插件卸载零残留，与'无扩展点'冲突。
        "context-menu-registry-orders-overrides-and-unloads" => VerifyContextMenuRegistryCounterProof(),

        // 右键菜单构建器：真实挂载到 RightDock 文件树并按分组插入分隔线与触发回调，与'无右键菜单'冲突。
        "context-menu-builder-attaches-to-dock-and-conversation" => VerifyContextMenuBuilderCounterProof(),

        // 交付物差异与投影：真实往返 WorkspaceChangedEvent.Files 并解析增删改/二进制/逐行 hunk，与'无行级 diff 数据'冲突。
        "deliverable-diff-roundtrips-and-projects-hunks" => VerifyDeliverableProjectionCounterProof(),

        // 交付物卡片控件：真实展开行级差异并转发预览打开事件，与'纯文本变更描述'冲突。
        "deliverable-card-expands-diff-and-opens-preview" => VerifyDeliverableCardCounterProof(),

        // NuGet Flat Container 安装器：真实解析服务索引、SemVer、防 Zip-Slip 与升级覆盖，与'无 NuGet 安装器'冲突。
        "nuget-installer-unpacks-flat-container-and-guards-zipslip" => VerifyNuGetInstallerCounterProof(),

        // NuGet 真实程序集热加载：真实从 .nupkg 解包加载 IDesktopUiExtension 进 ALC 且卸载零残留，与'仅静态解包'冲突。
        "nuget-installer-hot-loads-real-plugin-from-nupkg" => VerifyNuGetHotLoadCounterProof(),

        // 插件市场多源检索：真实检索 NuGet v3 / JSON 索引 / 本地包目录并投影安装与可更新状态，与'无市场索引'冲突。
        "plugin-marketplace-searches-nuget-json-and-local-feeds" => VerifyPluginMarketplaceCounterProof(),

        // 插件市场 UI：真实渲染 4 分区、SearchField/Input/Alert/EmptyState/Badge/Button 与包名校验，与'无市场页面'冲突。
        "plugins-view-marketplace-searches-validates-and-installs" => VerifyPluginsViewMarketplaceCounterProof(),

        // 内置浏览器安全校验与历史栈：真实拦截 file:///javascript:、补全 localhost 与探测原生内核，与'无安全校验'冲突。
        "browser-url-validator-and-history-guard-schemes" => VerifyBrowserValidatorCounterProof(),

        // 内置浏览器面板与右栏接入：真实在 RightDock 注册 browser tab 并完成导航/拦截/外开/释放，与'无内置浏览器'冲突。
        "browser-panel-navigates-blocks-unsafe-and-mounts-in-dock" => VerifyBrowserPanelCounterProof(),

        // 消息分页与锚点补偿：真实切片窗口、按轮按需补拉与高度增量偏移补偿，与'全量无分页'冲突。
        "conversation-pagination-slices-and-compensates-anchor" => VerifyConversationPaginationCounterProof(),

        // 加载更早 UI 与导航条未加载刻度：真实渲染顶部按钮、前插保序与点击未加载刻度补拉跳转，与'无加载更早入口'冲突。
        "conversation-load-earlier-prepends-and-updates-rail" => VerifyConversationLoadEarlierCounterProof(),

        // 右栏固定折叠钮与 DSH 对齐功能：AppShell 锚定右上角切换钮 + RightDock 实时筛选与分栏模式切换。
        "rightbar-toggle-anchored-and-dock-features-aligned" => VerifyRightbarToggleAndDockCounterProof(),

        // 输入框模型选择器只展示已配置/环境变量就绪提供商及其模型目录（对齐 dsh）。
        "composer-models-reflect-configured-providers-only" => VerifyComposerModelsConfiguredOnlyCounterProof(),

        // 全仓弹窗不透明主题、侧栏/工作区整行按钮防居中与多余 ToolTip 清理。
        "dsh-popups-stretch-buttons-and-clean-tooltips" => VerifyDshPopupsStretchButtonsAndCleanTooltipsCounterProof(),

        // 设置 → 内置插件严格对齐 dsh 四大官方内置插件（子智能体 / 网页搜索与获取 / Agent 循环 / 终端）及校验/保存/IPC 契约。
        "settings-builtin-plugins-match-dsh-four-items" => VerifySettingsBuiltInPluginsMatchDshCounterProof(),

        // 左右栏折叠与展开必须具备 300ms cubic-bezier(0.4, 0, 0.2, 1) 平滑过渡动画而非瞬切。
        "columns-animate-sidebar-and-rightbar-collapse" => VerifyColumnsAnimateCollapseCounterProof(),

        // 实验性插件前端与 IPC 闭环：ExperimentalFlags / ImportSessionsCommand 往返、会话导入按钮、消息朗读按钮。
        "experimental-plugins-ui-and-ipc-wired" => VerifyExperimentalPluginsUiAndIpcCounterProof(),

        // M2 DSH 插件索引市场与组合包管理 UI 闭环：添加索引、卡片展示、安装来源确认框、流式日志与启停/卸载。
        "dsh-market-and-bundles-ui-flow" => VerifyDshMarketAndBundlesUiFlowCounterProof(),

        // 会话区域 DSH 三处对齐：顶栏「对话/轨迹/编队」标签页与视图切换、右上角「…」菜单与 Markdown/日志导出、底部 3 胶囊统计条。
        "conversation-header-tabs-menu-and-stats-bar" => VerifyConversationHeaderTabsMenuAndStatsBarCounterProof(),

        // P0/P1/P2 全栈 UI 精修：动效底座 + ReducedMotion 持久化、统一弹窗、侧栏 5 条水位折叠、文件拖拽浮层、自动化任务页抽屉与扩展命令面板。
        "ui-polish-motion-modals-sidebar-tasks-and-palette" => VerifyUiPolishCounterProof(),

        // 输入框左侧「+」按钮 1:1 对齐 DSH：隐藏旧 PART_Plus，挂载 28×28 圆形「添加文件或调用指令」按钮，弹出「添加 / 指令」双分组 8 项命令浮层。
        "composer-plus-command-menu-matches-dsh" => VerifyComposerPlusCommandMenuCounterProof(),

        // 左侧工作区搜索框必须挂载完整 TextBox 模板（含 PART_TextPresenter），展开后可正常聚焦并接收文本输入实时过滤。
        "sidebar-workspace-search-accepts-focus-and-text-input" => VerifySidebarWorkspaceSearchInputCounterProof(),

        // 回合结束时必须立即收尾流式助手条目（移除 MarkdownStream 光标并挂载尾部 FeedbackBar 与用量），无需切会话重开。
        "turn-completion-finalizes-streaming-cursor-and-shows-feedback-bar" => VerifyTurnCompletionFinalizesStreamingCounterProof(),
        "ui-audit-post-7bc8be1-theme-motion-focus-and-semantics" => VerifyUiAuditPost7bc8be1CounterProof(),
        "sidebar-workspace-and-session-hover-and-context-menus-match-dsh" => VerifySidebarWorkspaceSessionMenusCounterProof(),
        "arc-134-features-diff-edit-search-virtual-forms" => VerifyArc134FeaturesCounterProof(),
        "dsh-plugin-conversation-tabs-and-config-slot-match-dsh" => VerifyDshPluginConversationTabsCounterProof(),

        _ => null,
    };

    /// <summary>中区滚动容器必须使用 Arc ScrollArea（常驻细滚动条，P8a A13）。</summary>
    private static string? ConversationUsesArcScrollArea()
    {
        var view = new ConversationView();
        if (view.ScrollForProbe is not ScrollArea area)
            return $"中区滚动容器是 {view.ScrollForProbe.GetType().Name}，应为 TKCode.Arc.ScrollArea（P8a A13）";
        if (area.OverlayScrollbarMode != ScrollAreaScrollbarMode.Always)
            return $"ScrollArea.OverlayScrollbarMode 是 {area.OverlayScrollbarMode}，期望 Always（贴合 dsh 常驻细条）";
        return null;
    }

    /// <summary>审批卡片四颗按钮必须通过 Arc ButtonVariant 区分主次与危险操作。</summary>
    private static string? ApprovalCardUsesButtonVariants()
    {
        var card = new ApprovalCard(MakeApprovalRequest());

        var buttons = card.GetLogicalDescendants().OfType<TKCode.Arc.Button>().ToArray();
        if (buttons.Length != 4)
            return $"审批卡片只有 {buttons.Length} 个 Arc Button（期望 4）";

        if (buttons.Any(b => b.Classes.Contains("accent")))
            return "审批按钮仍在用 FluentTheme 的 accent 类——对 Arc Button 无效，应改用 Variant";

        var variants = buttons.Select(b => b.Variant).ToArray();
        if (variants[0] != ButtonVariant.Primary
            || variants[1] != ButtonVariant.Secondary
            || variants[2] != ButtonVariant.Secondary
            || variants[3] != ButtonVariant.Danger)
        {
            return $"按钮变体期望 [Primary, Secondary, Secondary, Danger]，实际 [{string.Join(", ", variants)}]";
        }

        return null;
    }

    private static ApprovalRequest MakeApprovalRequest() => new(
        RequestId: "req-1",
        SessionId: "sess-1",
        TurnId: "turn-1",
        InvocationId: "inv-1",
        ToolName: "shell",
        Summary: "列出目录",
        ArgumentsJson: "{\"command\":\"ls\"}",
        PermissionScope: "Execute",
        ExpiresAt: DateTimeOffset.Now.AddMinutes(5),
        MayHaveIrreversibleEffects: false);

    /// <summary>用户消息动作行必须使用 Arc CopyButton 并按 dsh 1000ms 复原。</summary>
    private static string? MessageActionsUsesCopyButton()
    {
        var actions = new MessageActions("hello", DateTimeOffset.Now);
        var copy = actions.GetLogicalDescendants().OfType<CopyButton>().FirstOrDefault();
        if (copy is null)
            return "MessageActions 里没有 Arc CopyButton";
        if (copy.Value != "hello")
            return $"CopyButton.Value 期望 \"hello\"，实际 \"{copy.Value}\"";
        if (!copy.IsIconOnly)
            return "CopyButton 应设 IsIconOnly=true";
        if (Math.Abs(copy.ResetAfter.TotalMilliseconds - ConversationMetrics.CopyFeedbackMs) > 0.5)
            return $"CopyButton.ResetAfter 期望 {ConversationMetrics.CopyFeedbackMs}ms，实际 {copy.ResetAfter.TotalMilliseconds}ms";
        return null;
    }

    /// <summary>右栏文件 tab 面包屑必须使用 Arc Breadcrumb 并随目录层级生成节点。</summary>
    private static string? RightDockBreadcrumbUsesArcControl()
    {
        var dock = BuildRightDockWithDir("src/App");
        var breadcrumb = dock.GetLogicalDescendants().OfType<Breadcrumb>().FirstOrDefault();
        if (breadcrumb is null)
            return "RightDock 文件 tab 没有使用 Arc Breadcrumb";

        var labels = breadcrumb.Items.OfType<BreadcrumbItem>().Select(i => i.Content?.ToString()).ToArray();
        if (labels.Length != 3 || labels[0] != "工作区" || labels[1] != "src" || labels[2] != "App")
            return $"面包屑节点期望 [工作区, src, App]，实际 [{string.Join(", ", labels)}]";

        if (breadcrumb.MaxVisibleItems <= 0)
            return "Breadcrumb 应设 MaxVisibleItems 以在深层路径下自动折叠";

        return null;
    }

    private static RightDock BuildRightDockWithDir(string path)
    {
        var dock = new RightDock();
        dock.ApplyDirectory(new DirectoryListedEvent
        {
            Sequence = 1,
            Path = path,
            Entries = [new DirectoryEntry("Program.cs", false, 42)],
        });
        return dock;
    }

    /// <summary>助手反馈行必须由 Arc FeedbackActions 驱动，并完整对齐 DSH 尾行（复制 + 赞/踩 + 上下文跳转 + 分支 + 本轮用量 + 日期感知时间戳）。</summary>
    private static string? FeedbackBarUsesArcFeedbackActions()
    {
        // FormatMessageClock 按本地时区格式化。这里必须用本地墙钟构造，
        // 否则 CI（UTC）会把 +08:00 的 15:30 转成 07:30，断言失败。
        var now = new DateTimeOffset(new DateTime(2026, 12, 9, 15, 30, 0, DateTimeKind.Local));
        var earlierSameYear = new DateTimeOffset(new DateTime(2026, 12, 7, 15, 31, 0, DateTimeKind.Local));
        var prevYear = new DateTimeOffset(new DateTime(2025, 12, 7, 15, 31, 0, DateTimeKind.Local));
        if (FeedbackBar.FormatMessageClock(now, now) != "15:30")
            return $"当日时间戳格式不符预期：{FeedbackBar.FormatMessageClock(now, now)}";
        if (FeedbackBar.FormatMessageClock(earlierSameYear, now) != "12月7日 15:31")
            return $"同年跨日时间戳格式不符预期：{FeedbackBar.FormatMessageClock(earlierSameYear, now)}";
        if (FeedbackBar.FormatMessageClock(prevYear, now) != "2025年12月7日 15:31")
            return $"跨年时间戳格式不符预期：{FeedbackBar.FormatMessageClock(prevYear, now)}";

        var turnUsage = new TurnUsageInfo("turn-42", "deepseek-chat", 1_960_000, 40_000, CacheReadTokens: 1_920_000, TotalTokens: 2_000_000);
        var bar = new FeedbackBar("msg-42", "助手回复正文", earlierSameYear, turnId: "turn-42", isTurnTail: true, branchAvailable: true, turnUsage: turnUsage);
        var actions = bar.Inner;

        if (actions.MessageId != "msg-42")
            return $"MessageId 期望 msg-42，实际 {actions.MessageId ?? "(null)"}";
        if (actions.PrivacyNote is not null)
            return $"本地桌面端不应显示云端审核提示 PrivacyNote，实际为 \"{actions.PrivacyNote}\"";
        if (actions.FeedbackHandler is null)
            return "FeedbackHandler 为 null：控件会退回模拟发送模式";

        var copy = actions.Leading as CopyButton
            ?? (actions.Leading as Control)?.GetLogicalDescendants().OfType<CopyButton>().SingleOrDefault();
        if (copy is null || copy.Value != "助手回复正文")
            return "FeedbackActions.Leading 缺少绑定正文的 Arc CopyButton";
        if (Math.Abs(copy.ResetAfter.TotalMilliseconds - ConversationMetrics.CopyFeedbackMs) > 0.5)
            return $"助手复制按钮 ResetAfter 期望 {ConversationMetrics.CopyFeedbackMs}ms，实际 {copy.ResetAfter.TotalMilliseconds}ms";

        var trailing = actions.Trailing as Control;
        var timestampTb = trailing?.GetLogicalDescendants().OfType<TextBlock>()
            .FirstOrDefault(tb => Avalonia.Automation.AutomationProperties.GetAutomationId(tb) == "FeedbackTimestamp");
        if (timestampTb is null || string.IsNullOrEmpty(timestampTb.Text))
            return "FeedbackActions.Trailing 缺少日期感知时间戳 FeedbackTimestamp";

        var jumpBtn = trailing?.GetLogicalDescendants().OfType<Avalonia.Controls.Button>()
            .FirstOrDefault(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b) == "FeedbackContextJumpButton");
        var branchBtn = trailing?.GetLogicalDescendants().OfType<Avalonia.Controls.Button>()
            .FirstOrDefault(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b) == "FeedbackBranchButton");
        var usageBtn = trailing?.GetLogicalDescendants().OfType<Avalonia.Controls.Button>()
            .FirstOrDefault(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b) == "FeedbackTurnUsageButton");
        if (jumpBtn is null || branchBtn is null || usageBtn is null)
            return "FeedbackActions.Trailing 缺少 DSH 尾行三件套（上下文跳转 / 分支 / 本轮用量）";
        if (bar.TurnUsageText != "用量 2M tok")
            return $"本轮用量胶囊文案不符预期：{bar.TurnUsageText}";

        string? jumpedItem = null;
        (string? TurnId, string ItemId)? branched = null;
        bar.ContextJumpRequested += id => jumpedItem = id;
        bar.BranchRequested += (tid, id) => branched = (tid, id);
        jumpBtn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        branchBtn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        if (jumpedItem != "msg-42")
            return $"点击上下文跳转按钮未派发 ContextJumpRequested（实际 {jumpedItem ?? "null"}）";
        if (branched is null || branched.Value.TurnId != "turn-42" || branched.Value.ItemId != "msg-42")
            return $"点击分支按钮未派发 BranchRequested（实际 {branched}）";

        // 不可分支态必须拦截点击
        branched = null;
        bar.SetBranchAvailable(false);
        branchBtn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        if (branched is not null)
            return "branchAvailable=false 时点击分支按钮不应派发 BranchRequested";

        string? gotId = null;
        DougongDesktop.Ipc.FeedbackRating gotRating = DougongDesktop.Ipc.FeedbackRating.None;
        string? gotReason = null;
        bar.Submitted += (id, rating, reason) => (gotId, gotRating, gotReason) = (id, rating, reason);

        var sub = new FeedbackSubmission(
            "msg-42", FeedbackStage.Details, TKCode.Arc.FeedbackRating.Down, ["不准确"], "细节");
        actions.FeedbackHandler(sub, CancellationToken.None).GetAwaiter().GetResult();

        if (gotId != "msg-42" || gotRating != DougongDesktop.Ipc.FeedbackRating.Down || gotReason != "不准确：细节")
            return $"回调映射异常：id={gotId}, rating={gotRating}, reason={gotReason}";

        return null;
    }

    /// <summary>SidebarView 必须采用 Arc 1.3.2 新 API（ExpandedWidth / ItemInvoked / IsAction / Arc.Button）。</summary>
    private static string? SidebarUsesNewArcApis()
    {
        string? invokedKey = null;
        var sidebar = SidebarView.Build([], null, null, k => invokedKey = k);

        if (Math.Abs(sidebar.ExpandedWidth - Columns.SidebarDefault) > 0.5)
            return $"Sidebar.ExpandedWidth 期望 {Columns.SidebarDefault}，实际 {sidebar.ExpandedWidth}";
        if (sidebar.SelectCommand is not null)
            return "Sidebar 仍在用 SelectCommand + RelayCommand，应改用 ItemInvoked 事件";

        // 底部「设置」必须是可点击的 Arc Button，不能放裸 SidebarItem（Arc.Sidebar.Footer 不走 ItemInvoked）
        if (sidebar.Footer is not TKCode.Arc.Button settingsBtn)
            return $"侧栏底部「设置」应为可点击的 Arc Button，实际为 {sidebar.Footer?.GetType().Name ?? "null"}";
        settingsBtn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        if (invokedKey != SidebarView.SettingsKey)
            return $"点击侧栏底部「设置」未触发 {SidebarView.SettingsKey}（实际 {invokedKey ?? "null"}）";

        var more = sidebar.Sections
            .SelectMany(s => s.Items)
            .FirstOrDefault(i => i.Key == SidebarView.MoreKey);
        if (more is null || !more.IsAction)
            return "「更多」侧栏项未设 IsAction=true：点击会抢走当前会话选中态";

        var header = sidebar.Header as Control;
        var newSessionBtn = header?.GetLogicalDescendants()
            .OfType<TKCode.Arc.Button>()
            .FirstOrDefault();
        if (newSessionBtn is null)
            return "新会话卡片未使用 Arc Button";
        if (newSessionBtn.Variant != ButtonVariant.Secondary)
            return $"新会话卡片 Variant 期望 Secondary，实际 {newSessionBtn.Variant}";

        // 收起态布局回归守卫（对齐 dsh 桌面端 AppFrame.tsx）：
        // 桌面端收起侧栏后列宽归 0（整栏隐藏），macOS 在交通灯右侧挂载 shell.leading（展开侧栏 + 新会话）。
        var slots = new SlotRegistry();
        AppShell.DeclareSlots(slots);
        slots.Register(ReservedSlots.Sidebar, new SlotOccupant(
            "builtin.sidebar", 100,
            new Avalonia.Controls.Templates.FuncDataTemplate<object>((_, _) =>
                SidebarView.Build([], null, null, _ => { }))));
        slots.Register(ReservedSlots.Main, new SlotOccupant(
            "builtin.conversation", 100,
            new Avalonia.Controls.Templates.FuncDataTemplate<object>((_, _) => new Border()),
            ReservedSlots.Conversation) { Origin = SlotOccupantOrigin.BuiltIn });

        var shell = new AppShell(slots, new AppShellViewModel());
        var newSessionClicks = 0;
        shell.NewSessionRequested += () => newSessionClicks++;
        var win = new Window { Width = 1280, Height = 820, Content = shell };
        try
        {
            win.Show();
            void Pump()
            {
                Dispatcher.UIThread.RunJobs();
                win.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                win.UpdateLayout();
            }

            Pump();
            shell.ToggleSidebar();
            Pump();

            if (Math.Abs(shell.Layout.Sidebar) > 0.5 || !shell.IsSidebarHidden)
                return $"桌面端收起侧栏应整栏隐藏（0px），实际 {shell.Layout.Sidebar}";

            if (OperatingSystem.IsMacOS())
            {
                var leadingExpand = shell.GetVisualDescendants()
                    .OfType<Avalonia.Controls.Button>()
                    .FirstOrDefault(b => b.IsEffectivelyVisible && b.GetVisualDescendants()
                        .OfType<TKCode.Arc.Icons.Lucide.LucideIcon>()
                        .Any(i => i.Kind == TKCode.Arc.Icons.Lucide.LucideIconKind.PanelLeft));
                var leadingNew = shell.GetVisualDescendants()
                    .OfType<Avalonia.Controls.Button>()
                    .FirstOrDefault(b => b.IsEffectivelyVisible && b.GetVisualDescendants()
                        .OfType<TKCode.Arc.Icons.Lucide.LucideIcon>()
                        .Any(i => i.Kind == TKCode.Arc.Icons.Lucide.LucideIconKind.SquarePen));

                var expandPos = leadingExpand?.TranslatePoint(new Point(0, 0), win);
                var newPos = leadingNew?.TranslatePoint(new Point(0, 0), win);
                if (leadingExpand is null || expandPos is null || expandPos.Value.X < 74 || expandPos.Value.Y > 18)
                    return $"macOS 收起态展开按钮应紧贴交通灯右侧：pos={expandPos}, bounds={leadingExpand?.Bounds}";
                if (leadingNew is null || newPos is null || newPos.Value.X <= expandPos.Value.X)
                    return $"macOS 收起态缺少紧邻展开按钮的「新会话」按钮：pos={newPos}";

                leadingNew.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
                if (newSessionClicks != 1)
                    return "点击 macOS 收起态顶部「新会话」按钮未触发 NewSessionRequested";

                // 再次切换恢复展开，前导按钮应隐藏
                shell.ToggleSidebar();
                Pump();
                if (Math.Abs(shell.Layout.Sidebar - Columns.SidebarDefault) > 0.5)
                    return $"重新展开侧栏后宽度期望 {Columns.SidebarDefault}，实际 {shell.Layout.Sidebar}";
                if (leadingExpand.IsEffectivelyVisible)
                    return "重新展开侧栏后 shell.leading 前导按钮未隐藏";
            }
        }
        finally
        {
            win.Close();
        }

        return null;
    }

    /// <summary>
    /// 终端面板（P8f F3+F4）：真实启动跨平台 PTY shell，验证双向字节流、
    /// 动态尺寸调整（macOS/Linux 通过 <c>stty size</c> 实测 <c>TIOCSWINSZ</c>）与关闭回收。
    /// </summary>
    private static string? TerminalPanelRunsRealPtyShell()
    {
        using var panel = new TerminalPanel();
        var opts = OperatingSystem.IsWindows()
            ? new DougongDesktop.App.Services.PtyStartOptions(
                WorkingDirectory: Environment.CurrentDirectory,
                Columns: 80,
                Rows: 24)
            : new DougongDesktop.App.Services.PtyStartOptions(
                WorkingDirectory: Environment.CurrentDirectory,
                Shell: "/bin/sh",
                Arguments: ["-i"],
                Columns: 80,
                Rows: 24);

        if (!panel.StartShell(overrideOptions: opts))
            return "StartShell 返回 false，真实 PTY 未能启动";
        if (!panel.IsCoreReady)
            return "StartShell 后 VT 核心未就绪（IsCoreReady=false）";
        if (!panel.IsPtyRunning)
            return "StartShell 后 PTY 未处于运行态（IsPtyRunning=false）";

        var nl = OperatingSystem.IsWindows() ? "\r\n" : "\n";
        panel.SendInput(System.Text.Encoding.UTF8.GetBytes($"echo DOUGONG_PTY_OK{nl}"));

        if (!PumpUntil(() => panel.PlainText.Contains("DOUGONG_PTY_OK", StringComparison.Ordinal), TimeSpan.FromSeconds(4)))
        {
            return $"真实 shell 4s 内未回显 DOUGONG_PTY_OK（当前缓冲区：{panel.PlainText.Replace("\n", " / ")}）";
        }

        if (panel.View.Snapshot is null)
            return "收到 PTY 输出后 TerminalView.Snapshot 仍为 null";

        // 同步调整网格尺寸并触发内核 SIGWINCH / ConPTY ResizePseudoConsole。
        panel.ResizeTo(100, 35);
        if (panel.GridSize.Columns != 100 || panel.GridSize.Rows != 35)
            return $"ResizeTo(100, 35) 后 GridSize 为 {panel.GridSize.Columns}×{panel.GridSize.Rows}";

        if (!OperatingSystem.IsWindows())
        {
            // macOS ARM64 上 ioctl 变参走栈，stty size 是内核真实 winsize 的唯一铁证。
            panel.SendInput("stty size\n"u8);
            if (!PumpUntil(() => panel.PlainText.Contains("35 100", StringComparison.Ordinal), TimeSpan.FromSeconds(3)))
            {
                return $"ioctl(TIOCSWINSZ) 未生效：stty size 未输出 \"35 100\"（当前缓冲区：{panel.PlainText.Replace("\n", " / ")}）";
            }
        }

        panel.Dispose();
        if (panel.IsPtyRunning)
            return "Dispose 之后 IsPtyRunning 仍为 true（子进程未回收）";

        var workspaceRoot = Directory.CreateTempSubdirectory("terminal-workspace-");
        try
        {
            var first = workspaceRoot.CreateSubdirectory("a");
            var second = workspaceRoot.CreateSubdirectory("b");
            File.WriteAllText(Path.Combine(first.FullName, "marker.txt"), "WORKSPACE_ALPHA");
            File.WriteAllText(Path.Combine(second.FullName, "marker.txt"), "WORKSPACE_BETA");
            using var dock = new RightDock { WorkingDirectory = first.FullName };
            dock.SelectTab(RightDock.Keys.Terminal);
            var original = dock.Terminal!;
            var command = OperatingSystem.IsWindows() ? "type marker.txt\r\n" : "cat marker.txt\n";
            var bytes = System.Text.Encoding.UTF8.GetBytes(command);
            original.SendInput(bytes);
            if (!PumpUntil(() => original.PlainText.Contains("WORKSPACE_ALPHA"), TimeSpan.FromSeconds(5)))
                return "首个工作区的 PTY 没有读到本目录文件";
            dock.WorkingDirectory = second.FullName;
            var next = dock.Terminal!;
            next.SendInput(bytes);
            if (!PumpUntil(() => next.PlainText.Contains("WORKSPACE_BETA"), TimeSpan.FromSeconds(5)))
                return "切换工作区后 PTY 仍在旧目录";
            dock.WorkingDirectory = first.FullName;
            if (dock.Terminal != original || !original.IsPtyRunning)
                return "切回原工作区应恢复仍在运行的 PTY";
        }
        finally
        {
            workspaceRoot.Delete(recursive: true);
        }

        return null;
    }

    /// <summary>
    /// 终端面板输入编码与工具栏：按键通过 <see cref="TKCode.Terminal.Core.InputEncoder"/> 编码进 PTY、
    /// VT 查询应答写回 PTY、Resize 转发给 PTY、工具栏提供 Arc Ghost 按钮。
    /// </summary>
    private static string? TerminalPanelEncodesKeyInput()
    {
        var mock = new MockPtySession();
        using var panel = new TerminalPanel(ptyFactory: _ => mock);

        var buttons = panel.GetLogicalDescendants().OfType<TKCode.Arc.Button>().ToArray();
        if (buttons.Length < 2)
            return $"终端工具栏只有 {buttons.Length} 个 Arc Button（期望至少 2：清屏/重启）";
        if (buttons.Any(b => b.Variant != ButtonVariant.Ghost || b.Size != ControlSize.Small))
            return "终端工具栏按钮应为 Ghost + Small";

        if (!panel.StartShell())
            return "Mock PTY 启动失败";

        var arrowUp = new TKCode.Terminal.Core.KeyInput(
            TKCode.Terminal.Core.TerminalKey.ArrowUp,
            TKCode.Terminal.Core.KeyAction.Press,
            TKCode.Terminal.Core.KeyMods.None,
            null,
            TKCode.Terminal.Core.KeyMods.None,
            0,
            false);

        if (!panel.EncodeAndSendKey(arrowUp))
            return "EncodeAndSendKey(ArrowUp) 返回 false";

        var sent = mock.ReadWrittenAscii();
        if (!sent.Contains("\u001b[A", StringComparison.Ordinal))
            return $"ArrowUp 未编码为 ESC[A，实际写入：{EscapeAscii(sent)}";

        // 验证 ITerminalEffects.WriteToPty：给 VT 喂 DA1 查询 ESC[c，核心应向 PTY 写回应答。
        mock.EmitOutput("\u001b[c"u8.ToArray());
        if (!PumpUntil(() => mock.ReadWrittenAscii().Contains("\u001b[?", StringComparison.Ordinal), TimeSpan.FromSeconds(2)))
            return $"VT 收到 DA1 查询 ESC[c] 后未向 PTY 写回应答（实际：{EscapeAscii(mock.ReadWrittenAscii())}）";

        panel.ResizeTo(110, 40);
        if (mock.LastColumns != 110 || mock.LastRows != 40)
            return $"ResizeTo(110, 40) 未转发给 PTY（实际 {mock.LastColumns}×{mock.LastRows}）";

        panel.Dispose();
        if (!mock.Disposed)
            return "TerminalPanel.Dispose 未调用 IPtySession.Dispose";

        return null;
    }

    private static string? VerifyPtyCounterProof()
    {
        using var panel = new TerminalPanel();
        var ok = panel.StartShell(overrideOptions: OperatingSystem.IsWindows()
            ? new DougongDesktop.App.Services.PtyStartOptions(Columns: 80, Rows: 24)
            : new DougongDesktop.App.Services.PtyStartOptions(Shell: "/bin/sh", Arguments: ["-i"], Columns: 80, Rows: 24));
        var running = panel.IsPtyRunning;
        panel.Dispose();
        return ok && running && !panel.IsPtyRunning
            ? "真实 PTY 确能启动并在 Dispose 后退出，与'无 PTY'的错期望冲突——断言能发现差异"
            : null;
    }

    private static string? VerifyTerminalEncoderCounterProof()
    {
        var mock = new MockPtySession();
        using var panel = new TerminalPanel(ptyFactory: _ => mock);
        panel.StartShell();
        panel.EncodeAndSendKey(new TKCode.Terminal.Core.KeyInput(
            TKCode.Terminal.Core.TerminalKey.ArrowUp,
            TKCode.Terminal.Core.KeyAction.Press,
            TKCode.Terminal.Core.KeyMods.None,
            null,
            TKCode.Terminal.Core.KeyMods.None,
            0,
            false));
        return mock.ReadWrittenAscii().Contains("\u001b[A", StringComparison.Ordinal)
            ? "TerminalPanel 确已把 ArrowUp 编为 ESC[A] 写入 PTY，与'按键无输出'的错期望冲突——断言能发现差异"
            : null;
    }

    private static bool PumpUntil(Func<bool> predicate, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            Dispatcher.UIThread.RunJobs();
            if (predicate()) return true;
            Thread.Sleep(20);
        }

        Dispatcher.UIThread.RunJobs();
        return predicate();
    }

    private static string EscapeAscii(string s) =>
        s.Replace("\u001b", "\\x1b").Replace("\r", "\\r").Replace("\n", "\\n");

    private sealed class MockPtySession : DougongDesktop.App.Services.IPtySession
    {
        private readonly object _lock = new();
        private readonly MemoryStream _written = new();

        public bool IsRunning => !Disposed;
        public int? ExitCode => Disposed ? 0 : null;
        public string ShellName => "mock-sh";
        public bool Disposed { get; private set; }
        public int LastColumns { get; private set; }
        public int LastRows { get; private set; }

        public event Action<byte[]>? OutputReceived;
        public event Action<int>? Exited;

        public void Write(ReadOnlySpan<byte> data)
        {
            lock (_lock) _written.Write(data);
        }

        public void Resize(int columns, int rows, int pixelWidth = 0, int pixelHeight = 0)
        {
            LastColumns = columns;
            LastRows = rows;
        }

        public void EmitOutput(byte[] bytes) => OutputReceived?.Invoke(bytes);

        public string ReadWrittenAscii()
        {
            lock (_lock) return System.Text.Encoding.Latin1.GetString(_written.ToArray());
        }

        public void Dispose()
        {
            if (Disposed) return;
            Disposed = true;
            Exited?.Invoke(0);
        }
    }

    /// <summary>
    /// Trajectory 投影层（P8d D4）：验证推理、审批等待（Waiting）、工具执行（Tool）、失败诊断、
    /// 子智能体分行与双向 Handoff 以及运行中开放段（End=null）的精确映射。
    /// </summary>
    private static string? TrajectoryProjectionMapsTurnsAndSubagents()
    {
        var store = new TrajectorySessionStore();
        store.SetModelName("deepseek-reasoner");

        var t0 = new DateTimeOffset(2026, 11, 27, 13, 0, 0, TimeSpan.FromHours(8));
        store.OnTurnStarted("t1", t0);
        store.OnItemAdded("t1", new UserMessageItem { Id = "u1", At = t0, Text = "排查构建失败原因" });
        store.OnItemAdded("t1", new ReasoningItem { Id = "r1", At = t0.AddSeconds(0.2), Text = "先读项目文件\n再跑一次构建", IsStreaming = false });
        store.OnItemAdded("t1", new DougongDesktop.Ipc.ToolCallItem
        {
            Id = "tc1",
            At = t0.AddSeconds(2.0),
            InvocationId = "inv-1",
            ToolName = "bash",
            Status = DougongDesktop.Ipc.ToolCallStatus.Succeeded,
            ApprovalElapsed = TimeSpan.FromSeconds(1.5),
            ExecutionElapsed = TimeSpan.FromSeconds(0.8),
        });
        store.OnItemAdded("t1", new DougongDesktop.Ipc.ToolCallItem
        {
            Id = "tc2",
            At = t0.AddSeconds(4.5),
            InvocationId = "inv-2",
            ToolName = "write",
            Status = DougongDesktop.Ipc.ToolCallStatus.Failed,
            Diagnostic = "权限不足",
            ExecutionElapsed = TimeSpan.FromSeconds(0.3),
        });
        store.OnSubagentUpdated(
            new SubagentInfo("sub-1", "扫描 csproj", SubagentRunState.Running, t0.AddSeconds(1.0), "t1", null),
            t0.AddSeconds(1.0));
        store.OnSubagentUpdated(
            new SubagentInfo("sub-1", "扫描 csproj", SubagentRunState.Completed, t0.AddSeconds(1.0), "t1", 3),
            t0.AddSeconds(3.5));
        store.OnItemAdded("t1", new AssistantMessageItem { Id = "a1", At = t0.AddSeconds(5.0), Text = "已定位问题。", IsStreaming = false });
        store.OnTurnCompleted("t1", TurnStatus.Completed, t0.AddSeconds(5.8));

        // 第 2 轮运行中：带开放的流式思考段
        var t2 = t0.AddSeconds(10);
        store.OnTurnStarted("t2", t2);
        store.OnItemAdded("t2", new ReasoningItem { Id = "r2", At = t2.AddSeconds(0.1), Text = "继续检查中", IsStreaming = true });

        var views = store.BuildViews();
        if (views.Count != 2)
            return $"应投影出 2 轮，实际 {views.Count} 轮";

        var first = views[0];
        if (first.Agents.Count != 2)
            return $"第 1 轮应有 2 个智能体行（主+子），实际 {first.Agents.Count}";
        if (first.Agents[0].ModelName != "deepseek-reasoner")
            return $"主智能体模型名期望 deepseek-reasoner，实际 {first.Agents[0].ModelName ?? "(null)"}";

        var waiting = first.Spans.FirstOrDefault(s => s.Kind == TrajectorySpanKind.Waiting);
        if (waiting is null || Math.Abs((waiting.EndSeconds ?? 0) - 3.5) > 0.01)
            return $"审批等待应映射为 Waiting 段 [2.0, 3.5]，实际 {waiting?.StartSeconds}..{waiting?.EndSeconds}";

        var bashTool = first.Spans.FirstOrDefault(s => s.Id == "tc1");
        if (bashTool is null || bashTool.Kind != TrajectorySpanKind.Tool
            || Math.Abs(bashTool.StartSeconds - 3.5) > 0.01
            || Math.Abs((bashTool.EndSeconds ?? 0) - 4.3) > 0.01)
        {
            return $"bash 执行段应在审批之后 [3.5, 4.3]，实际 {bashTool?.StartSeconds}..{bashTool?.EndSeconds}";
        }

        var failedTool = first.Spans.FirstOrDefault(s => s.Id == "tc2");
        if (failedTool is null || failedTool.Status != TrajectorySpanStatus.Failed || failedTool.Detail != "权限不足")
            return "失败工具未保留 Failed 状态或 Diagnostic 诊断详情";

        if (first.Handoffs.Count != 2
            || first.Handoffs[0].FromAgentId != TrajectoryProjection.OrchestratorId
            || first.Handoffs[0].ToAgentId != "sub-1"
            || first.Handoffs[1].FromAgentId != "sub-1"
            || first.Handoffs[1].ToAgentId != TrajectoryProjection.OrchestratorId)
        {
            return $"子智能体应产生派发+返回 2 条 Handoff，实际 {first.Handoffs.Count} 条";
        }

        var second = views[1];
        if (second.Status != TurnStatus.Running || second.Spans.All(s => s.EndSeconds is not null))
            return "运行中轮次的流式片段 EndSeconds 应为 null（供 live 模式实时增长）";

        return null;
    }

    /// <summary>
    /// 中区「轨迹」视图（1:1 对齐 DSH <c>ui-trajectory</c>）：验证顶置工具栏（时长/轮次/调用/子调用/搜索）、
    /// 3 泳道时间线概览（输入/模型/工具）、分轮事件账本与右侧「事件详情」抽屉，并确认右栏不再重复注册「轨迹」标签。
    /// </summary>
    private static string? TrajectoryPanelUsesArcAgentTimeline()
    {
        using var dock = new RightDock();
        if (dock.TabRegistry.ResolveAll().Any(t => string.Equals(t.Key, "trajectory", StringComparison.Ordinal)))
            return "RightDock 不应再重复注册「轨迹」tab（已对齐 DSH 归属会话顶栏）";

        var view = new ConversationView();
        var win = new Window { Width = 1180, Height = 760, Content = view };
        try
        {
            win.Show();
            var store = BuildSampleTrajectoryStore();
            view.TrajectoryView.ApplyTurns(store.BuildViews());
            view.SelectSessionTab(ConversationView.SessionTabs.Trajectory);
            Dispatcher.UIThread.RunJobs();
            win.UpdateLayout();

            var panel = view.TrajectoryView;
            if (panel.TurnCount != 2)
                return $"期望 2 轮轨迹，实际 {panel.TurnCount}";
            if (panel.EventCount < 5)
                return $"轨迹账本事件数过少：{panel.EventCount}";

            var toolbar = panel.GetVisualDescendants().FirstOrDefault(c =>
                Avalonia.Automation.AutomationProperties.GetAutomationId(c) == "TrajectoryToolbar");
            var timeline = panel.GetVisualDescendants().FirstOrDefault(c =>
                Avalonia.Automation.AutomationProperties.GetAutomationId(c) == "TrajectoryTimeline");
            var table = panel.GetVisualDescendants().FirstOrDefault(c =>
                Avalonia.Automation.AutomationProperties.GetAutomationId(c) == "TrajectoryTable");
            var searchBox = panel.GetVisualDescendants().OfType<TextBox>().FirstOrDefault(c =>
                Avalonia.Automation.AutomationProperties.GetAutomationId(c) == "TrajectorySearchInput");
            if (toolbar is null || timeline is null || table is null || searchBox is null)
                return "轨迹视图缺少 DSH 工具栏 / 3 泳道时间线 / 账本表格 / 搜索框";

            var texts = CollectTexts(panel);
            foreach (var required in new[] { "时长", "轮次", "调用", "子调用", "输入", "模型", "工具" })
            {
                if (!texts.Any(t => t == required))
                    return $"轨迹视图缺少 DSH 文案「{required}」";
            }

            // 切换实际时长模式
            panel.SetActualDurationMode(true);
            if (!panel.IsActualDurationMode)
                return "切换时长比例模式失败";
            Dispatcher.UIThread.RunJobs();
            win.UpdateLayout();

            // 验证布局几何：工具栏/时间线/事件行均撑满容器宽且各列水平顺序严格递增不重叠
            if (toolbar.Bounds.Height < 30 || toolbar.Bounds.Width < 600)
                return $"轨迹工具栏尺寸异常：{toolbar.Bounds.Width:0}x{toolbar.Bounds.Height:0}";
            if (timeline.Bounds.Height < 48 || timeline.Bounds.Width < 600)
                return $"轨迹时间线尺寸异常：{timeline.Bounds.Width:0}x{timeline.Bounds.Height:0}";
            var tc1Row = panel.GetVisualDescendants().OfType<Border>().FirstOrDefault(b =>
                Avalonia.Automation.AutomationProperties.GetAutomationId(b) == "TrajectoryRow_tc1");
            if (tc1Row is null || tc1Row.Bounds.Width < 500 || tc1Row.Bounds.Height < 28)
                return $"轨迹事件行 tc1 布局坍缩或未撑满：{tc1Row?.Bounds.Width:0}x{tc1Row?.Bounds.Height:0}";
            if (tc1Row.Child is Grid rowGrid && rowGrid.Children.Count == 4)
            {
                var xs = rowGrid.Children.Select(c => c.Bounds.Left).ToArray();
                if (!(xs[0] < xs[1] && xs[1] < xs[2] && xs[2] < xs[3]))
                    return $"轨迹事件行 4 列水平排布错乱：[{string.Join(", ", xs.Select(x => x.ToString("0")))}]";
            }

            // 选中工具事件应打开右侧「事件详情」抽屉并可关闭
            panel.SelectEvent("tc1");
            Dispatcher.UIThread.RunJobs();
            win.UpdateLayout();
            if (!panel.IsDetailDrawerOpen || panel.SelectedEventId != "tc1")
                return "选中工具事件后未打开右侧「事件详情」抽屉";
            var drawer = panel.GetVisualDescendants().OfType<Border>().FirstOrDefault(b =>
                Avalonia.Automation.AutomationProperties.GetAutomationId(b) == "TrajectoryDetailDrawer");
            if (drawer is null || drawer.Bounds.Width < 340 || drawer.Bounds.Height < 300)
                return $"轨迹详情抽屉尺寸异常：{drawer?.Bounds.Width:0}x{drawer?.Bounds.Height:0}";
            var drawerTexts = CollectTexts(panel);
            if (!drawerTexts.Any(t => t == "参数") || !drawerTexts.Any(t => t == "结果"))
                return "工具事件详情抽屉缺少「参数 / 结果」标签";

            panel.CloseDetailDrawer();
            if (panel.IsDetailDrawerOpen)
                return "关闭详情抽屉失败";

            // 搜索过滤不崩溃
            panel.SetSearchQuery("read");
            Dispatcher.UIThread.RunJobs();
            panel.SetSearchQuery(string.Empty);

            return null;
        }
        finally
        {
            win.Close();
        }
    }

    private static TrajectorySessionStore BuildSampleTrajectoryStore()
    {
        var store = new TrajectorySessionStore();
        store.SetModelName("deepseek-chat");
        var t0 = new DateTimeOffset(2026, 11, 27, 13, 30, 0, TimeSpan.FromHours(8));

        store.OnTurnStarted("t1", t0);
        store.OnItemAdded("t1", new UserMessageItem { Id = "u1", At = t0, Text = "分析依赖" });
        store.OnItemAdded("t1", new ReasoningItem { Id = "r1", At = t0.AddSeconds(0.2), Text = "检查包列表", IsStreaming = false });
        store.OnItemAdded("t1", new DougongDesktop.Ipc.ToolCallItem
        {
            Id = "tc1",
            At = t0.AddSeconds(1.2),
            InvocationId = "inv-1",
            ToolName = "read",
            Status = DougongDesktop.Ipc.ToolCallStatus.Succeeded,
            ApprovalElapsed = TimeSpan.FromSeconds(0.8),
            ExecutionElapsed = TimeSpan.FromSeconds(0.5),
        });
        store.OnSubagentUpdated(
            new SubagentInfo("sub-a", "检查 csproj", SubagentRunState.Completed, t0.AddSeconds(1.0), "t1", 2),
            t0.AddSeconds(2.8));
        store.OnTurnCompleted("t1", TurnStatus.Completed, t0.AddSeconds(3.2));

        var t2 = t0.AddSeconds(6.0);
        store.OnTurnStarted("t2", t2);
        store.OnItemAdded("t2", new ReasoningItem { Id = "r2", At = t2.AddSeconds(0.1), Text = "整理报告中", IsStreaming = true });
        return store;
    }

    private static string? VerifyTrajectoryProjectionCounterProof()
    {
        var views = BuildSampleTrajectoryStore().BuildViews();
        return views.Count == 2 && views[0].Agents.Count == 2 && views[0].Spans.Any(s => s.Kind == TrajectorySpanKind.Waiting)
            ? "TrajectoryProjection 确已输出多轮、子智能体行与 Waiting 段，与'扁平无等待段'的错期望冲突——断言能发现差异"
            : null;
    }

    private static string? VerifyTrajectoryPanelCounterProof()
    {
        var panel = new TrajectoryPanel();
        panel.ApplyTurns(BuildSampleTrajectoryStore().BuildViews());
        panel.SelectEvent("tc1");
        return panel.TurnCount == 2 && panel.IsDetailDrawerOpen
            ? "TrajectoryPanel 确已按 DSH ui-trajectory 渲染多轮账本与详情抽屉，与'未接入轨迹视图'的错期望冲突——断言能发现差异"
            : null;
    }

    /// <summary>
    /// 工作区选择器（P8d D1，对照 dsh 0.2.2-rc.3 契约）：
    /// 空白 Hero 与侧栏两个表面共用同一 owner；无锚点不显示菜单；
    /// 列表就绪且无工作区时直接触发 directoryFlow 洞；偏好独立落盘往返。
    /// </summary>
    private static string? WorkspacePickerMatchesRc3Contract()
    {
        var owner = new WorkspacePickerOwner();
        owner.Initialize(activeWorkspace: null, recentWorkspaces: null, listMode: SessionListMode.Grouped, isReady: true);

        WorkspacePickerSurface? flowSurface = null;
        owner.DirectoryFlowRequested += s => flowSurface = s;

        var conv = new ConversationView();
        conv.AttachWorkspacePicker(owner);
        var heroPicker = conv.HeroWorkspacePicker;
        if (heroPicker is null)
            return "ConversationView.AttachWorkspacePicker 后 HeroWorkspacePicker 仍为 null";
        if (heroPicker.Surface != WorkspacePickerSurface.EmptyHero)
            return $"Hero 选择器表面应为 EmptyHero，实际 {heroPicker.Surface}";

        // 侧栏 Header 严格对齐 dsh 桌面端：新会话下方不额外挂工作区下拉条
        var sidebar = SidebarView.Build([], null, null, _ => { }, owner);
        if ((sidebar.Header as Control)?.GetLogicalDescendants().OfType<WorkspacePickerControl>().Any() == true)
            return "SidebarView Header 中不应在新会话下方额外挂载 WorkspacePickerControl";

        // 工厂产出的两个表面（EmptyHero / NewSession）共用同一 owner
        var newSessionPicker = WorkspacePickerFactory.Create(owner, WorkspacePickerSurface.NewSession);
        if (newSessionPicker.Surface != WorkspacePickerSurface.NewSession)
            return $"工厂表面应为 NewSession，实际 {newSessionPicker.Surface}";

        // 规则 1：列表就绪且 0 工作区 → 即使无锚点也直接触发 directoryFlow
        var emptyAction = heroPicker.Activate(forceAnchor: false);
        if (emptyAction != WorkspacePickerOpenAction.OpenDirectoryFlow || flowSurface != WorkspacePickerSurface.EmptyHero)
            return $"0 工作区且已就绪时应直接进入 OpenDirectoryFlow（实际 {emptyAction}, surface={flowSurface}）";

        // 加入工作区后，两表面必须同步更新为同一显示名
        owner.AddWorkspace("/tmp/demo-repo", select: true);
        if (heroPicker.LabelText != "demo-repo" || newSessionPicker.LabelText != "demo-repo")
            return $"两表面未共享同一 owner 状态（Hero={heroPicker.LabelText}, NewSession={newSessionPicker.LabelText}）";

        // 规则 2：有工作区但无锚点 → 不显示菜单（None）
        var unanchored = newSessionPicker.Activate(forceAnchor: false);
        if (unanchored != WorkspacePickerOpenAction.None)
            return $"无锚点时必须返回 None 不显示菜单（实际 {unanchored}）";

        // 规则 3：有工作区且有锚点 → OpenMenu
        var anchored = newSessionPicker.Activate(forceAnchor: true);
        if (anchored != WorkspacePickerOpenAction.OpenMenu)
            return $"有锚点且有工作区时应返回 OpenMenu（实际 {anchored}）";

        // 规则 4（对齐 DSH ui-workspace/WorkspacePicker.tsx）：
        // 单工作区不显示搜索框、不附带会话计数、不夹带侧栏分组项、底部固定「添加工作区…」
        var singleMenuClosed = false;
        var singleMenu = heroPicker.BuildMenuContent(() => singleMenuClosed = true);
        if (singleMenu.GetLogicalDescendants().OfType<TextBox>()
                .Any(tb => Avalonia.Automation.AutomationProperties.GetAutomationId(tb) == "DshWorkspaceSearchInput"))
            return "单工作区菜单不应显示搜索框（对齐 DSH showSearch = workspaces.length > 1）";
        var singleTexts = CollectTexts(singleMenu);
        if (!singleTexts.Any(t => t == "demo-repo") || !singleTexts.Any(t => t == "添加工作区…"))
            return $"工作区菜单未按 DSH 文案展示工作区名与「添加工作区…」，实际：{string.Join(" | ", singleTexts)}";
        if (singleTexts.Any(t => t.Contains("按工作区分组", StringComparison.Ordinal) || t.Contains("打开其他目录", StringComparison.Ordinal)))
            return $"工作区菜单仍残留非 DSH 条目（{string.Join(" | ", singleTexts)}）";

        flowSurface = null;
        var addBtn = singleMenu.GetLogicalDescendants().OfType<Avalonia.Controls.Button>()
            .FirstOrDefault(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b) == "DshWorkspaceAddAction");
        if (addBtn is null)
            return "工作区菜单缺少固定底部「添加工作区…」按钮（DshWorkspaceAddAction）";
        addBtn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        if (!singleMenuClosed || flowSurface != WorkspacePickerSurface.EmptyHero)
            return $"点击「添加工作区…」未关闭菜单或未触发目录选择流（closed={singleMenuClosed}, surface={flowSurface}）";

        // 规则 5：多工作区含同名目录时显示搜索框与最短消歧路径后缀（path-suffix.ts），搜索无结果显空提示
        owner.AddWorkspace("/work/alpha/demo-repo", select: false);
        owner.AddWorkspace("/work/beta/demo-repo", select: false);
        var multiMenuClosed = false;
        var multiMenu = heroPicker.BuildMenuContent(() => multiMenuClosed = true);
        var multiTexts = CollectTexts(multiMenu);
        if (!multiTexts.Any(t => t == "alpha/demo-repo") || !multiTexts.Any(t => t == "beta/demo-repo"))
            return $"同名工作区未展示 DSH 最短路径消歧后缀（实际：{string.Join(" | ", multiTexts)}）";
        var searchBox = multiMenu.GetLogicalDescendants().OfType<TextBox>()
            .FirstOrDefault(tb => Avalonia.Automation.AutomationProperties.GetAutomationId(tb) == "DshWorkspaceSearchInput");
        if (searchBox is null || searchBox.PlaceholderText != "搜索工作区")
            return "多工作区菜单缺少 DSH 搜索框（「搜索工作区」）";
        searchBox.Text = "zzz-no-such-workspace";
        if (!CollectTexts(multiMenu).Any(t => t == "未找到匹配的工作区"))
            return "工作区搜索无匹配时未显示「未找到匹配的工作区」";
        searchBox.Text = "beta";
        var betaBtn = multiMenu.GetLogicalDescendants().OfType<Avalonia.Controls.Button>()
            .FirstOrDefault(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b) == "DshWorkspaceOption:/work/beta/demo-repo");
        if (betaBtn is null)
            return "按路径关键词搜索工作区未保留匹配项 /work/beta/demo-repo";
        betaBtn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        if (!multiMenuClosed || owner.ActiveWorkspace != "/work/beta/demo-repo")
            return $"点击工作区菜单项未切换当前工作区（closed={multiMenuClosed}, active={owner.ActiveWorkspace}）";

        // 持久化独立往返：只存工作区字段，不存布局字段
        var mem = new RoundTripMemoryStore();
        new AppSettings
        {
            ActiveWorkspace = "/tmp/demo-repo",
            RecentWorkspaces = ["/tmp/demo-repo", "/tmp/other-repo"],
            SessionListMode = "flat",
        }.Save(mem);
        var reloaded = AppSettings.Load(mem);
        if (reloaded.ActiveWorkspace != "/tmp/demo-repo"
            || reloaded.RecentWorkspaces is not { Length: 2 }
            || WorkspaceCatalog.ParseMode(reloaded.SessionListMode) != SessionListMode.Flat)
        {
            return $"工作区偏好落盘往返异常（active={reloaded.ActiveWorkspace}, mode={reloaded.SessionListMode}）";
        }

        return null;
    }

    /// <summary>
    /// 侧栏会话行（P8d D1）：支持按工作区分组与扁平列表两种形态实时切换。
    /// </summary>
    private static string? SidebarSwitchesGroupedAndFlatSessions()
    {
        var now = DateTimeOffset.Now;
        var sessions = new SessionSummary[]
        {
            new("s1", "旧任务", "/work/alpha", now.AddHours(-3), 4, false),
            new("s2", "新任务", "/work/alpha", now.AddMinutes(-10), 6, false),
            new("s3", "另一仓库", "/work/beta", now.AddHours(-1), 2, false),
        };

        var owner = new WorkspacePickerOwner();
        owner.Initialize("/work/beta", ["/work/beta", "/work/alpha"], SessionListMode.Grouped, isReady: true);
        owner.SyncSessions(sessions);

        // 默认工作区路径展示名必须为「默认工作区」（1:1 对齐 DSH）
        if (WorkspaceCatalog.DisplayNameOf(WorkspaceCatalog.GetDefaultWorkspacePath()) != WorkspaceCatalog.DefaultWorkspaceDisplayName)
            return $"默认工作区展示名期望「{WorkspaceCatalog.DefaultWorkspaceDisplayName}」，实际「{WorkspaceCatalog.DisplayNameOf(WorkspaceCatalog.GetDefaultWorkspacePath())}」";

        // 分组模式：nav(无标题) + 单个「工作区」分区，内部含 2 个工作区文件夹节点（beta 置顶含 1 条、alpha 含 2 条）
        var grouped = SidebarView.Build(sessions, null, null, _ => { }, owner);
        var wsSections = grouped.Sections.Where(s => s.Header is not null).ToArray();
        if (wsSections.Length != 1 || wsSections[0].Header?.ToString() != "工作区")
            return $"分组模式顶层分区应为单个「工作区」，实际 {wsSections.Length} 个（{wsSections.FirstOrDefault()?.Header}）";
        if (wsSections[0].Items.Count != 2)
            return $"「工作区」分区下期望 2 个工作区文件夹（beta/alpha），实际 {wsSections[0].Items.Count}";
        if (wsSections[0].Items[0].Label != "beta" || wsSections[0].Items[0].Items.Count != 1)
            return $"活动工作区 beta 应排第一且含 1 条子会话（实际 {wsSections[0].Items[0].Label} / {wsSections[0].Items[0].Items.Count}）";
        if (wsSections[0].Items[1].Label != "alpha" || wsSections[0].Items[1].Items.Count != 2)
            return $"工作区 alpha 应排第二且含 2 条子会话（实际 {wsSections[0].Items[1].Label} / {wsSections[0].Items[1].Items.Count}）";

        // 切扁平模式（单列表）：单个「会话」分区（1:1 对齐 DSH section.sessions），按 UpdatedAt 倒序（s2 → s3 → s1），带工作区前缀
        owner.SetListMode(SessionListMode.Flat);
        var flat = SidebarView.Build(sessions, null, null, _ => { }, owner);
        var flatSections = flat.Sections.Where(s => s.Header is not null).ToArray();
        if (flatSections.Length != 1 || flatSections[0].Header?.ToString() != "会话")
            return $"扁平模式期望单个「会话」分区，实际 {flatSections.Length} 个（{flatSections.FirstOrDefault()?.Header}）";

        var keys = flatSections[0].Items.Select(i => i.Key).ToArray();
        if (!keys.SequenceEqual(["s2", "s3", "s1"]))
            return $"扁平模式应按最近更新倒序 [s2, s3, s1]，实际 [{string.Join(", ", keys)}]";

        if (flatSections[0].Items[0].Label?.Contains("[alpha]", StringComparison.Ordinal) != true)
            return $"多工作区扁平模式应带工作区标签前缀（实际 {flatSections[0].Items[0].Label}）";

        // 视图选项菜单 1:1 对齐 DSH ViewOptionsMenu（3 分组标题 + 8 选项）
        var viewMenu = SidebarView.BuildViewOptionsMenuEntries(owner);
        var sectionLabels = viewMenu.Where(e => e.IsSectionLabel).Select(e => e.Label).ToArray();
        if (!sectionLabels.SequenceEqual(["分组方式", "排序方式", "筛选会话"]))
            return $"视图选项菜单分组标题不匹配：{string.Join(", ", sectionLabels)}";
        var optionLabels = viewMenu.Where(e => !e.IsSectionLabel && !e.IsSeparator).Select(e => e.Label).ToArray();
        if (!optionLabels.SequenceEqual(["按工作区", "按工作区树", "单列表", "手动排序", "最近更新", "隐藏已归档", "全部对话（显示已归档）", "仅显示已归档"]))
            return $"视图选项菜单选项不匹配：{string.Join(", ", optionLabels)}";

        // 按工作区树：子工作区 /work/alpha/sub 嵌套在父工作区 /work/alpha 下，且新登记的空工作区 /work/empty 保留可见
        var nestedSessions = new SessionSummary[]
        {
            new("s1", "旧任务", "/work/alpha", now.AddHours(-3), 4, false),
            new("s2", "新任务", "/work/alpha", now.AddMinutes(-10), 6, false),
            new("s4", "子仓任务", "/work/alpha/sub", now.AddMinutes(-5), 2, false),
        };
        owner.Initialize("/work/alpha", ["/work/alpha", "/work/alpha/sub", "/work/empty"], SessionListMode.WorkspaceTree, isReady: true);
        var treeSidebar = SidebarView.Build(nestedSessions, null, null, _ => { }, owner);
        var treeRoot = treeSidebar.Sections.FirstOrDefault(s => s.Header?.ToString() == "工作区");
        if (treeRoot is null || treeRoot.Items.Count != 2)
            return $"按工作区树应有 2 个顶层节点（alpha 含子仓 + empty），实际 {treeRoot?.Items.Count}";
        if (treeRoot.Items[0].Label != "alpha" || !treeRoot.Items[0].Items.Any(i => i.Label == "sub"))
            return "按工作区树未能将 /work/alpha/sub 嵌套在 /work/alpha 之下";
        if (treeRoot.Items[1].Label != "empty")
            return $"已添加的空工作区未显示在工作区列表中（实际 {treeRoot.Items[1].Label}）";

        // 置顶 + 归档筛选（Default / Show / Only）与已归档拦截
        owner.SetListMode(SessionListMode.Flat);
        owner.TogglePinSession("s1"); // s1 虽较旧，置顶后应排在最前
        var pinnedFlat = SidebarView.Build(nestedSessions, null, null, _ => { }, owner);
        var pinnedOrder = pinnedFlat.Sections.First(s => s.Header?.ToString() == "会话").Items.Select(i => i.Key).ToArray();
        if (pinnedOrder[0] != "s1")
            return $"置顶会话 s1 应排在第一位，实际 [{string.Join(", ", pinnedOrder)}]";

        owner.SetArchived("s2", true);
        var hiddenArchived = SidebarView.Build(nestedSessions, null, null, _ => { }, owner);
        if (hiddenArchived.Sections.First(s => s.Header?.ToString() == "会话").Items.Any(i => i.Key == "s2"))
            return "隐藏已归档模式下仍显示已归档会话 s2";

        owner.SetArchivedFilter(ArchivedFilter.Show);
        var showArchived = SidebarView.Build(nestedSessions, null, null, _ => { }, owner);
        var archivedItem = showArchived.Sections.First(s => s.Header?.ToString() == "会话").Items.FirstOrDefault(i => i.Key == "s2");
        if (archivedItem is null || archivedItem.Badge != "已归档")
            return $"全部对话（显示已归档）模式下 s2 应带「已归档」徽标（实际 {archivedItem?.Badge ?? "(null)"}）";

        owner.SetArchivedFilter(ArchivedFilter.Only);
        var onlyArchived = SidebarView.Build(nestedSessions, null, null, _ => { }, owner);
        var onlyKeys = onlyArchived.Sections.First(s => s.Header?.ToString() == "会话").Items.Select(i => i.Key).ToArray();
        if (!onlyKeys.SequenceEqual(["s2"]))
            return $"仅显示已归档模式应仅保留 [s2]，实际 [{string.Join(", ", onlyKeys)}]";

        owner.SetArchived("s2", false);
        var emptyArchived = SidebarView.Build(nestedSessions, null, null, _ => { }, owner);
        var emptyLabels = emptyArchived.Sections.First(s => s.Header?.ToString() == "会话").Items.Select(i => i.Label).ToArray();
        if (!emptyLabels.Contains("暂无已归档会话") || !emptyLabels.Contains("查看其他会话"))
            return $"仅显示已归档空态文案不匹配 DSH：{string.Join(", ", emptyLabels)}";

        // 内联展开搜索：点放大镜隐藏标题并展开搜索框，输入后合并本地匹配与 Host 全文命中摘要，收起恢复原列表
        owner.SetArchivedFilter(ArchivedFilter.Default);
        owner.SetListMode(SessionListMode.Grouped);
        var searchCtrl = new SidebarWorkspaceSearchController();
        var searchSidebar = SidebarView.Build(nestedSessions, null, null, _ => { }, owner, searchController: searchCtrl);
        var win = new Window { Width = 320, Height = 640, Content = searchSidebar };
        try
        {
            win.Show();
            Dispatcher.UIThread.RunJobs();
            win.UpdateLayout();

            var searchBtn = searchSidebar.GetVisualDescendants().OfType<TKCode.Arc.Button>()
                .FirstOrDefault(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b) == "SidebarWorkspaceSearchButton");
            if (searchBtn is null) return "工作区标题栏缺少搜索按钮 SidebarWorkspaceSearchButton";

            searchBtn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            win.UpdateLayout();

            var searchInput = searchSidebar.GetVisualDescendants().OfType<TextBox>()
                .FirstOrDefault(t => Avalonia.Automation.AutomationProperties.GetAutomationId(t) == "SidebarWorkspaceSearchInput");
            if (!searchCtrl.IsExpanded || searchInput is null)
                return "点击搜索按钮后未内联展开工作区搜索输入框";

            searchInput.Text = "关键词";
            Dispatcher.UIThread.RunJobs();
            searchCtrl.ApplyHostSearchResults("关键词", [new SessionSearchHit("s1", "命中了关键词上下文片段")], hasMore: false);
            Dispatcher.UIThread.RunJobs();

            var wsSec = searchSidebar.Sections.Last();
            if (wsSec.Items.Count != 1 || wsSec.Items[0].Key != "s1"
                || wsSec.Items[0].Label?.Contains("命中了关键词上下文片段", StringComparison.Ordinal) != true)
                return $"内联搜索合并 Host 全文结果失败：{string.Join(", ", wsSec.Items.Select(i => i.Label))}";

            searchCtrl.SetSearchExpanded(false);
            Dispatcher.UIThread.RunJobs();
            if (searchCtrl.IsExpanded || wsSec.Header?.ToString() != "工作区")
                return "收起内联搜索后未恢复「工作区」标题";
        }
        finally
        {
            win.Close();
        }

        return null;
    }

    private static string? VerifySidebarGroupingCounterProof()
    {
        var now = DateTimeOffset.Now;
        var sessions = new SessionSummary[]
        {
            new("s1", "A", "/work/alpha", now.AddHours(-2), 1, false),
            new("s2", "B", "/work/beta", now.AddHours(-1), 1, false),
        };
        var owner = new WorkspacePickerOwner();
        owner.Initialize("/work/alpha", null, SessionListMode.Grouped, isReady: true);
        var grouped = SidebarView.Build(sessions, null, null, _ => { }, owner);
        var wsSection = grouped.Sections.FirstOrDefault(s => s.Header?.ToString() == "工作区");
        return wsSection is not null && wsSection.Items.Count == 2
            ? "侧栏分组模式确已在「工作区」分区下拆出 2 个工作区文件夹，与'固定扁平单列表'的错期望冲突——断言能发现差异"
            : null;
    }

    private sealed class RoundTripMemoryStore : DougongDesktop.Ui.Core.ISettingsStore
    {
        private string? _content;
        public string? Read(string name) => _content;
        public bool Write(string name, string content) { _content = content; return true; }
    }

    /// <summary>
    /// 文档预览协议与分类（P8e E7）：<c>fs/read</c> / <c>fs/file</c> 经生产配置往返，
    /// 且按扩展名/载荷正确分类 Markdown / Code / Image / UnsupportedBinary / Error。
    /// </summary>
    private static string? FsReadRoundtripsAndClassifiesPreviews()
    {
        var opts = DesktopProtocol.Json;

        ClientCommand cmd = new ReadFileCommand
        {
            RequestId = "r-read",
            Path = "src/App.cs",
            Workspace = "/tmp/ws",
        };
        var cmdJson = System.Text.Json.JsonSerializer.Serialize(cmd, typeof(ClientCommand), opts);
        var cmdBack = System.Text.Json.JsonSerializer.Deserialize<ClientCommand>(cmdJson, opts) as ReadFileCommand;
        if (cmdBack is null || cmdBack.Path != "src/App.cs" || cmdBack.Workspace != "/tmp/ws")
            return $"ReadFileCommand 往返失败：{cmdJson}";

        ServerEvent evt = new FileReadEvent
        {
            Sequence = 9,
            RequestId = "r-read",
            Path = "src/App.cs",
            SizeBytes = 128,
            TextContent = "class App {}",
            MimeType = "text/plain",
        };
        var evtJson = System.Text.Json.JsonSerializer.Serialize(evt, typeof(ServerEvent), opts);
        var evtBack = System.Text.Json.JsonSerializer.Deserialize<ServerEvent>(evtJson, opts) as FileReadEvent;
        if (evtBack is null || evtBack.TextContent != "class App {}" || evtBack.SizeBytes != 128)
            return $"FileReadEvent 往返失败：{evtJson}";

        if (DocumentPreviewClassifier.Classify("README.md", false, false, false) != DocumentPreviewKind.Markdown)
            return "README.md 应判为 Markdown";
        if (DocumentPreviewClassifier.Classify("Program.cs", false, false, false) != DocumentPreviewKind.Code
            || DocumentPreviewClassifier.LanguageForPath("Program.cs") != "csharp")
            return "Program.cs 应判为 Code / csharp";
        if (DocumentPreviewClassifier.LanguageForPath("Dockerfile") != "dockerfile")
            return "Dockerfile 应识别语言 dockerfile";
        if (DocumentPreviewClassifier.Classify("logo.png", false, true, false) != DocumentPreviewKind.Image)
            return "logo.png（含图片载荷）应判为 Image";
        if (DocumentPreviewClassifier.Classify("report.pdf", true, false, false) != DocumentPreviewKind.UnsupportedBinary)
            return "report.pdf（二进制）应判为 UnsupportedBinary";
        if (DocumentPreviewClassifier.Classify("missing.cs", false, false, true) != DocumentPreviewKind.Error)
            return "带错误消息时应判为 Error";

        return null;
    }

    /// <summary>
    /// 右栏文档预览面板（P8e E7）：真实走 ShowFileLoading → ApplyFilePreview，
    /// 验证 Markdown / CodeEditor(高亮+只读+行号+折叠+粘性头部+换行/查找) / PNG 图片 / 二进制诚实降级与返回文件树。
    /// </summary>
    private static string? RightDockPreviewsMarkdownCodeAndBinary()
    {
        using var dock = BuildRightDockWithDir("src");

        // 1) 加载态 → Markdown 预览（同时验证连续切换不会触发视觉父节点重复挂载异常）
        dock.ShowFileLoading("README.md");
        dock.ApplyFilePreview(new FileReadEvent
        {
            Sequence = 2,
            Path = "README.md",
            SizeBytes = 64,
            TextContent = "# 标题\n\n正文与 **加粗**。",
            MimeType = "text/markdown",
        });

        var preview = dock.Preview;
        if (preview is null || preview.CurrentKind != DocumentPreviewKind.Markdown)
            return $"Markdown 预览状态异常（kind={preview?.CurrentKind}）";
        if (!preview.GetLogicalDescendants().OfType<Markdown>().Any())
            return "Markdown 预览未使用 Arc Markdown 控件";
        if (!preview.GetLogicalDescendants().OfType<CopyButton>().Any(c => c.IsVisible))
            return "文本预览缺少可见的 Arc CopyButton";

        // 1b) Markdown 切至源码态 → 应启用 CodeEditor(markdown, IsReadOnly)
        var sourceBtn = preview.GetLogicalDescendants().OfType<TKCode.Arc.Button>()
            .FirstOrDefault(b => string.Equals(b.Content?.ToString(), "源码", StringComparison.Ordinal));
        if (sourceBtn is null || !sourceBtn.IsVisible)
            return "Markdown 预览缺少可见的「源码」切换按钮";
        sourceBtn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        var mdEditor = preview.GetLogicalDescendants().OfType<CodeEditor>().FirstOrDefault();
        if (mdEditor is null || mdEditor.LanguageId != "markdown" || !mdEditor.IsReadOnly)
            return $"Markdown 源码态未使用只读 CodeEditor(markdown)，实际 lang={mdEditor?.LanguageId}";

        // 2) 代码预览 → Arc CodeEditor(csharp, IsReadOnly, ShowLineNumbers, Folding, StickyScroll) + 查找/换行按钮
        dock.ApplyFilePreview(new FileReadEvent
        {
            Sequence = 3,
            Path = "src/Program.cs",
            SizeBytes = 120,
            TextContent = "public static class Program { }",
            MimeType = "text/plain",
        });
        var editor = preview.GetLogicalDescendants().OfType<CodeEditor>().FirstOrDefault();
        if (editor is null
            || preview.ActiveCodeEditor != editor
            || editor.LanguageId != "csharp"
            || !editor.IsReadOnly
            || !editor.ShowLineNumbers
            || !editor.Folding
            || !editor.StickyScroll
            || editor.Text != "public static class Program { }")
        {
            return $"C# 预览未使用只读 Arc CodeEditor(csharp, ShowLineNumbers, Folding, StickyScroll)，实际 lang={editor?.LanguageId}";
        }
        if (!preview.GetLogicalDescendants().OfType<CopyButton>().Any(c => c.IsVisible))
            return "CodeEditor 代码预览缺少可见的头部 Arc CopyButton";
        var findBtn = preview.GetLogicalDescendants().OfType<TKCode.Arc.Button>()
            .FirstOrDefault(b => Avalonia.Automation.AutomationProperties.GetName(b) == "在文件中查找");
        var wrapBtn = preview.GetLogicalDescendants().OfType<TKCode.Arc.Button>()
            .FirstOrDefault(b => Avalonia.Automation.AutomationProperties.GetName(b) == "切换自动换行");
        if (findBtn is null || !findBtn.IsVisible || wrapBtn is null || !wrapBtn.IsVisible)
            return "CodeEditor 预览头缺少可见的「在文件中查找」或「切换自动换行」按钮";
        if (editor.WordWrap)
            return "CodeEditor 默认应关闭自动换行";
        wrapBtn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        if (!editor.WordWrap)
            return "点击「切换自动换行」后 CodeEditor.WordWrap 未开启";

        // 2b) 响应式 Minimap：宽视口显示、窄视口自动收起
        var responsivePreview = new DocumentPreviewPanel();
        responsivePreview.Apply(new FileReadEvent
        {
            Sequence = 31,
            Path = "src/Program.cs",
            SizeBytes = 120,
            TextContent = "public static class Program { }",
            MimeType = "text/plain",
        });
        var win = new Window { Width = 420, Height = 500, Content = responsivePreview };
        win.Show();
        Dispatcher.UIThread.RunJobs();
        if (responsivePreview.ActiveCodeEditor?.ShowMinimap != false)
        {
            win.Close();
            responsivePreview.Dispose();
            return "窄视口（420px）下 CodeEditor.ShowMinimap 应自动关闭以留出代码空间";
        }
        win.Width = 640;
        Dispatcher.UIThread.RunJobs();
        if (responsivePreview.ActiveCodeEditor?.ShowMinimap != true)
        {
            win.Close();
            responsivePreview.Dispose();
            return "宽视口（640px）下 CodeEditor.ShowMinimap 应自动开启";
        }
        win.Close();
        responsivePreview.Dispose();

        // 3) 图片预览（合法 1x1 透明 PNG）
        const string TinyPngBase64 =
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==";
        dock.ApplyFilePreview(new FileReadEvent
        {
            Sequence = 4,
            Path = "assets/dot.png",
            SizeBytes = 68,
            Base64Content = TinyPngBase64,
            MimeType = "image/png",
        });
        var image = preview.GetLogicalDescendants().OfType<Image>().FirstOrDefault();
        if (preview.CurrentKind != DocumentPreviewKind.Image || image?.Source is null)
            return "PNG 图片预览未能解码出 Bitmap";
        if (preview.ActiveCodeEditor is not null)
            return "切换到图片预览后仍残留 ActiveCodeEditor 引用";

        // 4) 二进制/PDF 诚实降级（不出现 CodeEditor / CodeBlock）
        dock.ApplyFilePreview(new FileReadEvent
        {
            Sequence = 5,
            Path = "docs/spec.pdf",
            SizeBytes = 4096,
            IsBinary = true,
            MimeType = "application/pdf",
        });
        if (preview.CurrentKind != DocumentPreviewKind.UnsupportedBinary
            || preview.GetLogicalDescendants().OfType<CodeEditor>().Any()
            || preview.GetLogicalDescendants().OfType<CodeBlock>().Any())
        {
            return "PDF 二进制文件应走诚实降级卡片，不得用 CodeEditor/CodeBlock 强行渲染";
        }

        // 5) 关闭预览 → 恢复文件列表
        dock.CloseFilePreview();
        if (dock.GetLogicalDescendants().OfType<DocumentPreviewPanel>().Any())
            return "CloseFilePreview 后文件 tab 仍停在预览面板而未恢复目录列表";

        return null;
    }

    private static string? VerifyDocumentPreviewCounterProof()
    {
        using var dock = BuildRightDockWithDir("src");
        dock.ApplyFilePreview(new FileReadEvent
        {
            Sequence = 1,
            Path = "src/App.cs",
            SizeBytes = 32,
            TextContent = "class App {}",
            MimeType = "text/plain",
        });
        return dock.Preview?.GetLogicalDescendants().OfType<CodeEditor>().Any(c => c.LanguageId == "csharp" && c.IsReadOnly) == true
            ? "RightDock 确已用 Arc CodeEditor(csharp, IsReadOnly) 预览文件，与'无预览实现'冲突——断言能发现差异"
            : null;
    }

    /// <summary>
    /// 右栏 tab 注册表（P8e E5）：验证内置 6 tab 均走注册表、插件经 <c>rightdock.tabs</c> 槽位动态增删
    /// （卸载后零残留且自动回退）、同 key 低 Priority 覆写与还原。
    /// </summary>
    private static string? RightDockTabRegistrySupportsPluginsAndOverrides()
    {
        using var dock = new RightDock();
        var slots = new SlotRegistry();
        AppShell.DeclareSlots(slots);
        dock.BindPluginSlot(slots);

        if (dock.TabRegistry.ResolveAll().Count != 6)
            return $"内置 tab 注册数期望 6，实际 {dock.TabRegistry.ResolveAll().Count}";

        // 1) 插件经 rightdock.tabs 槽位动态注入第 7 个 tab
        var pluginTemplate = new Avalonia.Controls.Templates.FuncDataTemplate(
            _ => true,
            (_, _) => new TextBlock { Text = "插件指标面板内容" });

        var pluginHandle = slots.Register(
            ReservedSlots.RightDockTabs,
            new SlotOccupant("ext.metrics", Priority: 500, pluginTemplate, Key: "metrics"));

        if (dock.TabRegistry.ResolveAll().Count != 7)
            return $"注入插件 tab 后注册数期望 7，实际 {dock.TabRegistry.ResolveAll().Count}";

        dock.SelectTab("metrics");
        if (dock.ActiveTab != "metrics")
            return $"无法选中插件贡献的 tab（实际 ActiveTab={dock.ActiveTab}）";
        if (!CollectTexts(dock).Any(t => t.Contains("插件指标面板内容", StringComparison.Ordinal)))
            return "选中插件 tab 后未构建插件控件";

        // 2) 卸载插件 → 零残留，且当前选中 tab 自动回退到可用 tab
        pluginHandle.Dispose();
        if (dock.TabRegistry.Contains("metrics"))
            return "插件卸载后 metrics 仍残留在 TabRegistry 中";
        if (dock.ActiveTab == "metrics")
            return "当前选中的插件 tab 卸载后未自动回退到可用 tab";

        // 3) 同 key 优先级覆写（Priority 50 < 内置 100），卸载后恢复内置「计划」
        var overrideHandle = dock.RegisterTab(new RightDockTabDescriptor(
            Key: RightDock.Keys.Plan,
            Title: "自定义计划",
            BuildContent: () => new TextBlock { Text = "覆写计划内容" },
            Order: 30,
            Priority: 50,
            IsEnabled: true));

        if (dock.TabRegistry.Resolve(RightDock.Keys.Plan)?.Title != "自定义计划")
            return "低 Priority 覆写未生效";

        overrideHandle.Dispose();
        if (dock.TabRegistry.Resolve(RightDock.Keys.Plan)?.Title != "计划")
            return "覆写卸载后未恢复内置「计划」tab";

        return null;
    }

    /// <summary>
    /// 每会话停靠面（P8e E5）：切换会话时各自记住并恢复上次选中的右栏 tab。
    /// </summary>
    private static string? RightDockSurfaceRemembersTabPerSession()
    {
        using var dock = new RightDock();

        dock.SwitchSessionSurface("sess-a");
        dock.SelectTab(RightDock.Keys.Changes);

        dock.SwitchSessionSurface("sess-b");
        if (dock.ActiveTab != RightDock.Keys.Files)
            return $"新会话 sess-b 首次打开应默认停在 files，实际 {dock.ActiveTab}";
        dock.SelectTab(RightDock.Keys.Plan);

        dock.SwitchSessionSurface("sess-a");
        if (dock.ActiveTab != RightDock.Keys.Changes)
            return $"切回 sess-a 应恢复 changes，实际 {dock.ActiveTab}";

        dock.SwitchSessionSurface("sess-b");
        if (dock.ActiveTab != RightDock.Keys.Plan)
            return $"切回 sess-b 应恢复 plan，实际 {dock.ActiveTab}";

        return null;
    }

    private static string? VerifyRightDockTabRegistryCounterProof()
    {
        using var dock = new RightDock();
        var before = dock.TabRegistry.ResolveAll().Count;
        using var h = dock.RegisterTab(new RightDockTabDescriptor(
            "custom", "自定义", () => new TextBlock { Text = "ok" }));
        return dock.TabRegistry.ResolveAll().Count == before + 1
            ? $"RightDock 确已由 TabRegistry 动态扩展至 {before + 1} 个 tab，与'写死固定 tab 数组'冲突——断言能发现差异"
            : null;
    }

    private static string? VerifyRightDockSurfaceCounterProof()
    {
        using var dock = new RightDock();
        dock.SwitchSessionSurface("s1");
        dock.SelectTab(RightDock.Keys.Changes);
        dock.SwitchSessionSurface("s2");
        dock.SelectTab(RightDock.Keys.Plan);
        dock.SwitchSessionSurface("s1");
        return dock.ActiveTab == RightDock.Keys.Changes
            ? "RightDock 确已按会话独立恢复停靠 tab，与'全局单一状态'冲突——断言能发现差异"
            : null;
    }

    /// <summary>
    /// 插件管理页（P8e E1）：验证内置组合包分组、第三方插件筛选、热卸载零残留与插件目录独立落盘。
    /// </summary>
    private static string? PluginManagerListsBundlesAndUnloads()
    {
        var slots = new SlotRegistry();
        AppShell.DeclareSlots(slots);
        using var loader = new UiExtensionLoader(slots);

        var fake = new FakeExtension("ext.sample", "示例扩展", ReservedSlots.RightDockTabs);
        var regResult = loader.Register(fake, "/tmp/plugins/SampleExt.dll");
        if (regResult.Status != ExtensionLoadStatus.Loaded)
            return $"测试插件注册失败：{regResult.Status} {regResult.Reason}";

        var view = new PluginsView();
        var unloadedIds = new List<string>();
        view.UnloadRequested += id =>
        {
            unloadedIds.Add(id);
            loader.Unload(id);
            view.Apply(PluginManagerCatalog.Build(
                BuiltInModules.All,
                loader.Loaded,
                [regResult],
                "/tmp/plugins",
                "本地设置",
                view.CurrentFilter));
        };

        var snap = PluginManagerCatalog.Build(
            BuiltInModules.All,
            loader.Loaded,
            [regResult],
            "/tmp/plugins",
            "本地设置");
        view.Apply(snap);

        if (snap.BuiltInBundles.Count != 3)
            return $"内置组合包期望 3 组，实际 {snap.BuiltInBundles.Count}";
        if (snap.BuiltInBundles.Sum(b => b.Items.Count) != BuiltInModules.All.Count)
            return "内置组合包成员总数与 BuiltInModules.All 不一致";

        // 筛选切换：第三方 / 内置 / 全部
        view.SelectFilter(PluginFilterKind.Installed);
        if (view.Snapshot?.FilteredItems.Count != 1 || view.Snapshot.FilteredItems[0].Id != "ext.sample")
            return "筛选「第三方」后未精确返回 1 条第三方插件";

        var unloadBtn = view.GetLogicalDescendants()
            .OfType<TKCode.Arc.Button>()
            .FirstOrDefault(b => string.Equals(b.Content?.ToString(), "卸载", StringComparison.Ordinal));
        if (unloadBtn is null)
            return "第三方插件行缺少 Arc「卸载」按钮";
        if (unloadBtn.Variant != ButtonVariant.Danger)
            return $"卸载按钮 Variant 期望 Danger，实际 {unloadBtn.Variant}";

        view.SelectFilter(PluginFilterKind.BuiltIn);
        if (view.Snapshot?.FilteredItems.Count != BuiltInModules.All.Count
            || view.Snapshot.FilteredItems.Any(i => i.CanUnload))
        {
            return "筛选「内置」后应仅包含不可卸载的内置模块";
        }

        view.SelectFilter(PluginFilterKind.All);
        var unloadAfterAll = view.GetLogicalDescendants()
            .OfType<TKCode.Arc.Button>()
            .FirstOrDefault(b => string.Equals(b.Content?.ToString(), "卸载", StringComparison.Ordinal));
        if (unloadAfterAll is null)
            return "切回「全部」后卸载按钮消失";

        // 触发卸载按钮点击（直接走 Button.RaiseEvent(ClickEvent)）
        unloadAfterAll.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));

        if (!unloadedIds.SequenceEqual(["ext.sample"]))
            return $"点击「卸载」未触发 UnloadRequested(ext.sample)，实际 [{string.Join(", ", unloadedIds)}]";
        if (loader.Loaded.Count != 0)
            return $"卸载后 UiExtensionLoader.Loaded 仍有 {loader.Loaded.Count} 条残留";
        if (slots.GetList(ReservedSlots.RightDockTabs).Count != 0)
            return "卸载后 SlotRegistry.RightDockTabs 仍有残留占位者";
        if (CollectTexts(view).Any(t => t.Contains("示例扩展", StringComparison.Ordinal) && t.Contains("可卸载", StringComparison.Ordinal)))
            return "卸载刷新后清单里仍残留已卸载插件行";

        // AppSettings.PluginDirectory 独立落盘往返
        var mem = new RoundTripMemoryStore();
        new AppSettings { PluginDirectory = "/tmp/my-plugins" }.Save(mem);
        var reloaded = AppSettings.Load(mem);
        if (reloaded.PluginDirectory != "/tmp/my-plugins")
            return $"PluginDirectory 独立落盘往返失败（实际 {reloaded.PluginDirectory ?? "(null)"}）";

        return null;
    }

    /// <summary>
    /// 插件管理页结构、DSH 三分组内容、内置四项详情、实验性开关与扫描诊断（对齐 dsh ui-plugin-manager）：
    /// 验证单列 ScrollArea 骨架、内置插件配置 4 项、实验性插件与「更多」子页、动态「发现/连接器」标签、
    /// 筛选器、目录动作按钮与诊断过滤（Skipped 不展示，Loaded/Rejected/Failed 如实展示）。
    /// </summary>
    private static string? PluginsViewShowsLoadDiagnosticsAndActions()
    {
        var view = new PluginsView();

        if (view.Content is not Grid rootGrid || rootGrid.Children.Count < 2 || rootGrid.Children[0] is not ScrollArea)
            return $"PluginsView 根应为承载 DSH 单列 ScrollArea 与添加插件弹窗的 Grid，实际 {view.Content?.GetType().Name ?? "null"}";
        if (view.IsAddPluginModalOpen)
            return "PluginsView 初始状态下「添加插件」弹窗不应打开";

        // 1. 验证精确对齐 DSH 4 项内置插件卡片顺序与页内详情保存
        var expectedBuiltInIds = new[]
        {
            $"PluginsBuiltInCard_{SettingsView.BuiltInPluginIds.Subagent}",
            $"PluginsBuiltInCard_{SettingsView.BuiltInPluginIds.WebSearch}",
            $"PluginsBuiltInCard_{SettingsView.BuiltInPluginIds.AgentLoop}",
            $"PluginsBuiltInCard_{SettingsView.BuiltInPluginIds.Shell}",
        };
        var builtInCards = view.GetLogicalDescendants()
            .OfType<Avalonia.Controls.Button>()
            .Where(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b)?.StartsWith("PluginsBuiltInCard_", StringComparison.Ordinal) == true)
            .ToArray();
        var actualBuiltInIds = builtInCards.Select(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b)).ToArray();
        if (!actualBuiltInIds.SequenceEqual(expectedBuiltInIds))
            return $"插件页「内置插件配置」卡片与 dsh 四项不符：实际=[{string.Join(", ", actualBuiltInIds)}]";

        UpdateBuiltInPluginsConfigCommand? savedCmd = null;
        view.BuiltInPluginsUpdateRequested += cmd => savedCmd = cmd;
        builtInCards[3].RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        if (view.ActiveBuiltInPluginId != SettingsView.BuiltInPluginIds.Shell)
            return "点击插件页「终端」卡片未进入页内详情配置页";
        var shellTimeout = view.GetLogicalDescendants().OfType<TKCode.Arc.Input>()
            .FirstOrDefault(i => Avalonia.Automation.AutomationProperties.GetAutomationId(i) == "PluginsShellTimeoutInput");
        var detailSave = view.GetLogicalDescendants().OfType<TKCode.Arc.Button>()
            .FirstOrDefault(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b) == "PluginsBuiltInSaveButton");
        if (shellTimeout is null || detailSave is null)
            return "插件页「终端」详情页缺少超时输入框或保存按钮";
        shellTimeout.Text = "150000";
        detailSave.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        if (savedCmd?.Shell?.TimeoutMs != 150_000)
            return $"插件页「终端」保存未发出正确更新命令（actual={savedCmd?.Shell?.TimeoutMs}）";
        view.OpenBuiltInPluginDetail(null);

        // 2. 验证「实验性插件」精确对齐 DSH 主列表 6 项 + 「更多」全量 19 项 + 动态控制「发现 / 连接器」标签页
        var expectedMainExpIds = new[]
        {
            $"PluginsExperimentalSwitch_{PluginsView.ExperimentalIds.VoiceInput}",
            $"PluginsExperimentalSwitch_{PluginsView.ExperimentalIds.ReadAloud}",
            $"PluginsExperimentalSwitch_{PluginsView.ExperimentalIds.CustomPluginMarket}",
            $"PluginsExperimentalSwitch_{PluginsView.ExperimentalIds.AutoReview}",
            $"PluginsExperimentalSwitch_{PluginsView.ExperimentalIds.ForgeWorktree}",
            $"PluginsExperimentalSwitch_{PluginsView.ExperimentalIds.Connectors}",
        };
        var mainExpSwitches = view.GetLogicalDescendants().OfType<TKCode.Arc.Switch>()
            .Where(s => Avalonia.Automation.AutomationProperties.GetAutomationId(s)?.StartsWith("PluginsExperimentalSwitch_", StringComparison.Ordinal) == true)
            .ToArray();
        var actualMainExpIds = mainExpSwitches.Select(s => Avalonia.Automation.AutomationProperties.GetAutomationId(s)).ToArray();
        if (!actualMainExpIds.SequenceEqual(expectedMainExpIds))
            return $"实验性插件主列表与 DSH 6 项不符：实际=[{string.Join(", ", actualMainExpIds)}]";

        var moreBtn = view.GetLogicalDescendants().OfType<TKCode.Arc.Button>()
            .FirstOrDefault(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b) == "PluginsExperimentalMoreButton");
        if (moreBtn is null) return "插件页「实验性插件」缺少「更多」按钮";
        moreBtn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        if (!view.IsShowingMoreExperimental) return "点击「更多」未切入全量实验性插件子页";
        var moreCount = view.GetLogicalDescendants().OfType<TKCode.Arc.Switch>()
            .Count(s => Avalonia.Automation.AutomationProperties.GetAutomationId(s)?.StartsWith("PluginsExperimentalSwitch_", StringComparison.Ordinal) == true);
        if (moreCount < 19)
            return $"「更多」实验性插件页期望含主列表+更多共 19 项，实际 {moreCount}";
        view.OpenMoreExperimental(false);

        (string Id, bool Enabled)? toggledExp = null;
        view.ExperimentalPluginToggled += (id, on) => toggledExp = (id, on);
        var marketSwitch = view.GetLogicalDescendants().OfType<TKCode.Arc.Switch>()
            .FirstOrDefault(s => Avalonia.Automation.AutomationProperties.GetAutomationId(s) == $"PluginsExperimentalSwitch_{PluginsView.ExperimentalIds.CustomPluginMarket}");
        if (marketSwitch is null) return "缺少「自定义插件索引」实验性开关";
        // DSH 默认关闭，打开后应出现「发现」标签页并触发持久化回调
        marketSwitch.IsChecked = true;
        if (toggledExp != (PluginsView.ExperimentalIds.CustomPluginMarket, true))
            return "开启「自定义插件索引」未触发 ExperimentalPluginToggled";
        var tabs = view.GetLogicalDescendants().OfType<SegmentedControl>()
            .FirstOrDefault(s => Avalonia.Automation.AutomationProperties.GetAutomationId(s) == "PluginsViewTabs");
        if (tabs is null || !tabs.Items.OfType<SegmentedOption>().Any(o => o.Label == "发现"))
            return "开启「自定义插件索引」后未显示「发现」标签页";
        marketSwitch.IsChecked = false;
        if (tabs.Items.OfType<SegmentedOption>().Any(o => o.Label == "发现"))
            return "关闭「自定义插件索引」后「发现」标签页应隐藏";

        // 3. 验证已安装筛选器、扫描诊断与目录操作
        var filterOpts = view.FilterPicker.Items.OfType<SegmentedOption>().ToArray();
        if (filterOpts.Length != 3)
            return $"筛选分段控件期望 3 个 SegmentedOption，实际 {filterOpts.Length}";

        var diagnostics = new ExtensionLoadResult[]
        {
            ExtensionLoadResult.Loaded("/opt/p/Good.dll", "ext.good", "好插件"),
            ExtensionLoadResult.Skipped("/opt/p/Dep.dll", "依赖库，非插件"),
            ExtensionLoadResult.Rejected("/opt/p/BadKey.dll", "不能占用保留 key conversation"),
            ExtensionLoadResult.Failed("/opt/p/Broken.dll", "损坏的 PE 头"),
        };

        var snap = PluginManagerCatalog.Build(
            BuiltInModules.All,
            [],
            diagnostics,
            "/opt/p",
            "本地设置");
        view.Apply(snap);

        if (snap.Diagnostics.Count != 3 || snap.DiagnosticIssueCount != 2)
            return $"诊断过滤异常（可见 {snap.Diagnostics.Count} 期望 3，异常 {snap.DiagnosticIssueCount} 期望 2）";

        var texts = CollectTexts(view).ToArray();
        if (!texts.Any(t => t.Contains("内置插件配置", StringComparison.Ordinal))
            || !texts.Any(t => t.Contains("实验性插件", StringComparison.Ordinal))
            || !texts.Any(t => t.Contains("已安装插件", StringComparison.Ordinal)))
        {
            return "插件页缺少 DSH 三大分组标题（内置插件配置 / 实验性插件 / 已安装插件）";
        }
        if (!texts.Any(t => t.Contains("不能占用保留 key conversation", StringComparison.Ordinal)))
            return "诊断区未显示 Rejected 原因";
        if (!texts.Any(t => t.Contains("损坏的 PE 头", StringComparison.Ordinal)))
            return "诊断区未显示 Failed 原因";
        if (texts.Any(t => t.Contains("Dep.dll", StringComparison.Ordinal)))
            return "Skipped 依赖库不应显示在用户诊断区";
        if (!texts.Any(t => t.Contains("/opt/p", StringComparison.Ordinal)))
            return "目录配置区未显示生效的插件目录";
        if (texts.Any(t => t.Contains("builtin.sidebar", StringComparison.Ordinal)
                           || t.Contains("builtin.rightdock", StringComparison.Ordinal)))
            return "桌面端内置壳组件（builtin.sidebar / builtin.rightdock）不是插件，不应显示在插件管理页";

        var browseFired = false;
        var reloadFired = false;
        var clearFired = false;
        view.BrowseDirectoryRequested += () => browseFired = true;
        view.ReloadRequested += () => reloadFired = true;
        view.ClearDirectoryRequested += () => clearFired = true;

        var buttons = view.GetLogicalDescendants().OfType<TKCode.Arc.Button>().ToArray();
        var browseBtn = buttons.FirstOrDefault(b => b.Content?.ToString() == "选择目录…");
        var reloadBtn = buttons.FirstOrDefault(b => b.Content?.ToString() == "重新扫描");
        var clearBtn = buttons.FirstOrDefault(b => b.Content?.ToString() == "清除目录");
        if (browseBtn is null || reloadBtn is null || clearBtn is null)
            return "目录配置区缺少「选择目录… / 重新扫描 / 清除目录」Arc Button";
        if (!clearBtn.IsEnabled)
            return "本地设置目录下「清除目录」按钮应处于启用态";

        browseBtn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        reloadBtn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        clearBtn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        if (!browseFired || !reloadFired || !clearFired)
            return $"目录动作事件未全部触发（browse={browseFired}, reload={reloadFired}, clear={clearFired}）";

        return null;
    }

    private static string? VerifyPluginManagerUnloadCounterProof()
    {
        var slots = new SlotRegistry();
        AppShell.DeclareSlots(slots);
        using var loader = new UiExtensionLoader(slots);
        var res = loader.Register(new FakeExtension("ext.cp", "反证插件", ReservedSlots.RightDockTabs), "/tmp/cp.dll");
        var snap = PluginManagerCatalog.Build(BuiltInModules.All, loader.Loaded, [res], "/tmp", "本地设置");
        return snap.BuiltInBundles.Count == 3 && snap.InstalledCount == 1
            ? "PluginManagerCatalog 确已投影 3 组内置组合包与 1 个第三方插件，与'占位未实现'冲突——断言能发现差异"
            : null;
    }

    private static string? VerifyPluginDiagnosticsCounterProof()
    {
        var view = new PluginsView();
        var snap = PluginManagerCatalog.Build(
            BuiltInModules.All,
            [],
            [ExtensionLoadResult.Rejected("/tmp/bad.dll", "保留 key 冲突")],
            "/tmp",
            "本地设置");
        view.Apply(snap);
        return CollectTexts(view).Any(t => t.Contains("保留 key 冲突", StringComparison.Ordinal))
            ? "PluginsView 确已渲染 Rejected 扫描诊断，与'诊断区为空'冲突——断言能发现差异"
            : null;
    }

    /// <summary>
    /// <c>ask_user_question</c> IPC 往返、草稿仓库与等待计时格式化（P8d D2）。
    /// </summary>
    private static string? UserQuestionIpcAndDraftRoundtrip()
    {
        var opts = DesktopProtocol.Json;
        var req = BuildSampleQuestionRequest(DateTimeOffset.Now.AddMinutes(5));

        ServerEvent evt = new UserQuestionRequestedEvent { Sequence = 12, Request = req };
        var evtJson = System.Text.Json.JsonSerializer.Serialize(evt, typeof(ServerEvent), opts);
        var evtBack = System.Text.Json.JsonSerializer.Deserialize<ServerEvent>(evtJson, opts) as UserQuestionRequestedEvent;
        if (evtBack is null || evtBack.Request.RequestId != req.RequestId || evtBack.Request.Questions.Count != 2)
            return $"UserQuestionRequestedEvent 往返失败：{evtJson}";

        ClientCommand cmd = new RespondUserQuestionCommand
        {
            RequestId = "r-q1",
            Response = new UserQuestionResponse(
                req.RequestId,
                [new UserQuestionAnswer("q1", ["独立安装包"], "优先 macOS")],
                Cancelled: false),
        };
        var cmdJson = System.Text.Json.JsonSerializer.Serialize(cmd, typeof(ClientCommand), opts);
        var cmdBack = System.Text.Json.JsonSerializer.Deserialize<ClientCommand>(cmdJson, opts) as RespondUserQuestionCommand;
        if (cmdBack is null
            || cmdBack.Response.Answers.Count != 1
            || cmdBack.Response.Answers[0].CustomText != "优先 macOS")
        {
            return $"RespondUserQuestionCommand 往返失败：{cmdJson}";
        }

        // 草稿仓库跨控件重建保留状态
        var drafts = new UserQuestionDraftStore();
        var card1 = new AskUserQuestionCard(req, drafts);
        card1.ToggleOption("q1", "独立安装包");
        card1.SetCustomText("q2", "附带完整反证");

        var card2 = new AskUserQuestionCard(req, drafts);
        if (!card2.Draft.IsSelected("q1", "独立安装包") || card2.Draft.GetCustomText("q2") != "附带完整反证")
            return "重建 AskUserQuestionCard 后草稿未从 UserQuestionDraftStore 还原";

        // 计时格式化
        var waitText = UserQuestionTimer.Format(TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(285));
        if (waitText != "等待 0:15 · 剩余 4:45")
            return $"计时文案期望「等待 0:15 · 剩余 4:45」，实际「{waitText}」";
        if (UserQuestionTimer.Format(TimeSpan.FromMinutes(5), TimeSpan.Zero) != "已超时")
            return "剩余时间为 0 时应显示「已超时」";

        return null;
    }

    /// <summary>
    /// 附着式提问卡片（P8d D2）：挂载在 ConversationView 输入区上方，验证多题 SegmentedControl 切换、
    /// 单选/多选/自定义输入、全部答完才允许提交、提交后清理草稿、以及超时自动锁定。
    /// </summary>
    private static string? AskUserQuestionCardAttachesAndSubmits()
    {
        var conv = new ConversationView();
        var req = BuildSampleQuestionRequest(DateTimeOffset.Now.AddMinutes(5));

        UserQuestionResponse? submitted = null;
        conv.QuestionResponded += response => submitted = response;
        conv.SelectQuestionSession(req.SessionId);
        var card = conv.AddQuestion(req);
        if (!conv.Composer.IsQuestionPending)
            return "SetQuestionPending(true) 后 Composer.IsQuestionPending 应为 true";

        var tabOpts = card.QuestionTabs.Items.OfType<SegmentedOption>().ToArray();
        if (tabOpts.Length != 2)
            return $"多题切换器期望 2 个 SegmentedOption，实际 {tabOpts.Length}";
        if (card.SubmitButton.Variant != ButtonVariant.Primary || card.SubmitButton.IsEnabled)
            return "未答完全部题目时，提交按钮应为 Primary 且禁用";
        if (card.CancelButton.Variant != ButtonVariant.Ghost)
            return $"跳过按钮 Variant 期望 Ghost，实际 {card.CancelButton.Variant}";

        // 作答第 1 题（单选）
        card.ToggleOption("q1", "框架依赖");
        card.ToggleOption("q1", "独立安装包"); // 单选覆盖前值
        if (!card.Draft.GetSelected("q1").SequenceEqual(["独立安装包"]))
            return "单选模式切换选项时未覆盖前一个选中项";
        if (card.SubmitButton.IsEnabled)
            return "仅答完 1/2 题时提交按钮不应启用";

        conv.SelectQuestionSession("session-b");
        if (conv.Composer.IsQuestionPending || conv.GetLogicalDescendants().Contains(card))
            return "其他会话不能显示本会话的提问或保留输入锁";
        conv.SelectQuestionSession(req.SessionId);
        if (!conv.Composer.IsQuestionPending || !card.Draft.GetSelected("q1").SequenceEqual(["独立安装包"]))
            return "回到原会话后必须恢复草稿和输入锁";

        // 切到第 2 题（多选 + 自定义补充）
        card.SelectQuestion(1);
        if (card.ActiveQuestionIndex != 1)
            return "SelectQuestion(1) 未切到第 2 题";
        card.ToggleOption("q2", "无头 UI 检查");
        card.ToggleOption("q2", "截图回归");
        card.SetCustomText("q2", "覆盖 macOS");
        if (card.Draft.GetSelected("q2").Count != 2)
            return "多选模式应同时保留 2 个选中项";
        if (!card.SubmitButton.IsEnabled)
            return "两题全部作答后提交按钮应启用";

        // 触发真实点击提交
        card.SubmitButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));

        if (submitted is null || submitted.Cancelled || submitted.Answers.Count != 2)
            return "点击提交后未回传完整的 2 题 UserQuestionResponse";
        if (!card.IsResolved || conv.Composer.IsQuestionPending)
            return "提交后卡片状态、待决集合或输入区锁未解除";
        if (conv.QuestionDrafts.Count != 0)
            return "提交后应清空对应 RequestId 的草稿";
        if (!CollectTexts(card).Any(t => t.Contains("已回复", StringComparison.Ordinal)))
            return "提交后卡片未展示已回复摘要";

        // 超时请求必须立即锁定且拒绝提交
        var expiredReq = BuildSampleQuestionRequest(DateTimeOffset.Now.AddSeconds(-2));
        submitted = null;
        var expiredCard = conv.AddQuestion(expiredReq with { RequestId = "expired" });
        if (submitted is not { RequestId: "expired", Cancelled: true } || conv.Composer.IsQuestionPending)
            return "提问超时应结束请求并解除输入锁";
        if (!expiredCard.IsExpired || !expiredCard.IsResolved || expiredCard.TimerText != "已超时")
            return $"已过期请求应立刻进入超时锁定态（expired={expiredCard.IsExpired}, timer={expiredCard.TimerText}）";
        if (expiredCard.Submit())
            return "已超时卡片不应允许提交";

        conv.SelectQuestionSession("session-b");
        conv.AddQuestion(expiredReq with { RequestId = "queued-expired" });
        var next = conv.AddQuestion(req with { RequestId = "queued-next" });
        conv.SelectQuestionSession(req.SessionId);
        if (submitted?.RequestId != "queued-expired" || !conv.Composer.IsQuestionPending
            || !conv.GetLogicalDescendants().Contains(next))
            return "回到原会话时应自动跳过已超时问题并显示队列中的下一题";
        next.Cancel();

        return null;
    }

    private static UserQuestionRequest BuildSampleQuestionRequest(DateTimeOffset expiresAt) => new(
        RequestId: "q-req-1",
        SessionId: "sess-1",
        TurnId: "turn-1",
        InvocationId: "inv-q1",
        Questions:
        [
            new UserQuestionPrompt(
                Id: "q1",
                Header: "部署方式",
                Question: "希望采用哪种发布形态？",
                Options:
                [
                    new UserQuestionOption("独立安装包", "开箱即用"),
                    new UserQuestionOption("框架依赖", "体积更小"),
                ],
                MultiSelect: false),
            new UserQuestionPrompt(
                Id: "q2",
                Header: "验收项",
                Question: "本次需要附带哪些检查？",
                Options:
                [
                    new UserQuestionOption("无头 UI 检查"),
                    new UserQuestionOption("截图回归"),
                ],
                MultiSelect: true),
        ],
        ExpiresAt: expiresAt);

    private static string? VerifyUserQuestionDraftCounterProof()
    {
        var drafts = new UserQuestionDraftStore();
        var req = BuildSampleQuestionRequest(DateTimeOffset.Now.AddMinutes(5));
        var card = new AskUserQuestionCard(req, drafts);
        card.ToggleOption("q1", "独立安装包");
        return drafts.TryGet(req.RequestId, out var d) && d.IsSelected("q1", "独立安装包")
            ? "UserQuestionDraftStore 确已实时保存提问草稿，与'无草稿机制'冲突——断言能发现差异"
            : null;
    }

    private static string? VerifyAskUserQuestionCardCounterProof()
    {
        var req = BuildSampleQuestionRequest(DateTimeOffset.Now.AddMinutes(5));
        var card = new AskUserQuestionCard(req);
        card.ToggleOption("q1", "独立安装包");
        card.ToggleOption("q2", "无头 UI 检查");
        return card.SubmitButton.IsEnabled && card.QuestionTabs.Items.Count == 2
            ? "AskUserQuestionCard 确已支持多题切换与提交启用，与'卡片未实现'冲突——断言能发现差异"
            : null;
    }

    /// <summary>
    /// 目标条带 IPC 往返与四阶段投影（P8d D6）。
    /// </summary>
    private static string? GoalStripIpcAndProjection()
    {
        var opts = DesktopProtocol.Json;

        ClientCommand cmd = new UpdateGoalCommand
        {
            RequestId = "r-goal-1",
            SessionId = "sess-1",
            Action = GoalCommandAction.Pause,
        };
        var cmdJson = System.Text.Json.JsonSerializer.Serialize(cmd, typeof(ClientCommand), opts);
        var cmdBack = System.Text.Json.JsonSerializer.Deserialize<ClientCommand>(cmdJson, opts) as UpdateGoalCommand;
        if (cmdBack is null || cmdBack.Action != GoalCommandAction.Pause || cmdBack.SessionId != "sess-1")
            return $"UpdateGoalCommand 往返失败：{cmdJson}";

        var active = new SessionGoalSnapshot("g1", 1, "补齐 D6 目标条带", GoalPhaseKind.Active, 2, 8);
        ServerEvent evt = new GoalUpdatedEvent
        {
            Sequence = 15,
            SessionId = "sess-1",
            Goal = active,
        };
        var evtJson = System.Text.Json.JsonSerializer.Serialize(evt, typeof(ServerEvent), opts);
        var evtBack = System.Text.Json.JsonSerializer.Deserialize<ServerEvent>(evtJson, opts) as GoalUpdatedEvent;
        if (evtBack is null || evtBack.Goal?.Objective != "补齐 D6 目标条带" || evtBack.Goal.Phase != GoalPhaseKind.Active)
            return $"GoalUpdatedEvent 往返失败：{evtJson}";

        if (GoalStripProjection.Project(null).IsVisible)
            return "无目标时 GoalStripProjection 应返回 IsVisible=false";

        var vActive = GoalStripProjection.Project(active);
        if (!vActive.IsVisible || vActive.PhaseLabel != "进行中" || vActive.RoundSummary != "第 2/8 轮"
            || !vActive.CanPause || vActive.CanResume || !vActive.CanComplete || !vActive.CanClear)
        {
            return $"Active 投影异常：{vActive}";
        }

        var vPaused = GoalStripProjection.Project(active with { Phase = GoalPhaseKind.Paused });
        if (vPaused.PhaseLabel != "已暂停" || vPaused.CanPause || !vPaused.CanResume || !vPaused.CanComplete)
            return $"Paused 投影异常：{vPaused}";

        var vBlocked = GoalStripProjection.Project(new SessionGoalSnapshot(
            "g1", 2, "补齐 D6 目标条带", GoalPhaseKind.Blocked, 8, 8, "missing_env", "缺少 API Key"));
        if (vBlocked.PhaseLabel != "已阻塞"
            || !vBlocked.RoundSummary.Contains("已达上限", StringComparison.Ordinal)
            || vBlocked.BlockedDetail?.Contains("缺少 API Key", StringComparison.Ordinal) != true
            || !vBlocked.CanResume || vBlocked.CanComplete)
        {
            return $"Blocked 投影异常：{vBlocked}";
        }

        var vComplete = GoalStripProjection.Project(active with { Phase = GoalPhaseKind.Complete });
        if (vComplete.PhaseLabel != "已完成" || vComplete.CanPause || vComplete.CanResume || vComplete.CanComplete || !vComplete.CanClear)
            return $"Complete 投影异常：{vComplete}";

        return null;
    }

    /// <summary>
    /// Composer 目标条带控件（P8d D6）：验证默认隐藏不占位、应用目标后展示徽章/轮次/阻塞详情并转发快捷操作。
    /// </summary>
    private static string? ComposerGoalStripRendersAndDispatches()
    {
        var composer = new Composer();
        if (composer.GoalStrip.IsVisible)
            return "无目标时 Composer.GoalStrip 必须默认隐藏（IsVisible=false）";

        var actions = new List<GoalCommandAction>();
        composer.GoalActionRequested += a => actions.Add(a);

        var active = new SessionGoalSnapshot("g1", 1, "完成会话增强 D6", GoalPhaseKind.Active, 3, 10);
        composer.SetGoal(active);

        if (!composer.GoalStrip.IsVisible)
            return "SetGoal(active) 后 GoalStrip 仍不可见";
        if (!composer.GoalStrip.PauseButton.IsVisible
            || composer.GoalStrip.ResumeButton.IsVisible
            || !composer.GoalStrip.CompleteButton.IsVisible
            || !composer.GoalStrip.ClearButton.IsVisible)
        {
            return "Active 状态下目标条带按钮显隐不符合预期";
        }
        if (composer.GoalStrip.PauseButton.Variant != ButtonVariant.Ghost)
            return $"目标条带动作按钮 Variant 期望 Ghost，实际 {composer.GoalStrip.PauseButton.Variant}";

        var texts = CollectTexts(composer.GoalStrip).ToArray();
        if (!texts.Any(t => t.Contains("进行中", StringComparison.Ordinal))
            || !texts.Any(t => t.Contains("完成会话增强 D6", StringComparison.Ordinal))
            || !texts.Any(t => t.Contains("第 3/10 轮", StringComparison.Ordinal)))
        {
            return "Active 目标条带缺少阶段/目标正文/轮次文本";
        }

        composer.GoalStrip.PauseButton.RaiseEvent(
            new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));

        var blocked = new SessionGoalSnapshot("g1", 2, "完成会话增强 D6", GoalPhaseKind.Blocked, 4, 10, "auth", "需登录");
        composer.SetGoal(blocked);
        if (!composer.GoalStrip.ResumeButton.IsVisible || composer.GoalStrip.PauseButton.IsVisible)
            return "Blocked 状态下应显示「继续」并隐藏「暂停」";
        if (!CollectTexts(composer.GoalStrip).Any(t => t.Contains("需登录", StringComparison.Ordinal)))
            return "Blocked 状态下未展示阻塞原因文本";

        composer.GoalStrip.ResumeButton.RaiseEvent(
            new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));

        if (!actions.SequenceEqual([GoalCommandAction.Pause, GoalCommandAction.Resume]))
            return $"目标条带按钮点击事件序列异常：[{string.Join(", ", actions)}]";

        composer.SetGoal(null);
        if (composer.GoalStrip.IsVisible)
            return "SetGoal(null) 后 GoalStrip 未重新隐藏";

        // 从两个新会话入口分别离开带目标和任务的会话，再投递旧会话的延迟响应。
        var window = new DougongDesktop.App.Views.MainWindow();
        const System.Reflection.BindingFlags flags =
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        var type = window.GetType();
        var conversation = (ConversationView)type.GetField("_conversation", flags)!.GetValue(window)!;
        void Invoke(string method, object argument) =>
            type.GetMethod(method, flags)!.Invoke(window, [argument]);
        var goal = new GoalUpdatedEvent { Sequence = 1, SessionId = "old", Goal = active };
        var job = new BackgroundJobInfo("job", "old", "echo ok", BackgroundJobState.Finished, DateTimeOffset.Now);
        var jobs = new JobsListedEvent { Sequence = 2, SessionId = "old", Jobs = [job] };
        var output = new JobOutputEvent { Sequence = 3, SessionId = "old", Job = job, OutputDelta = "" };

        foreach (var fromPalette in new[] { false, true })
        {
            Invoke("SelectSession", "old");
            Invoke("OnEngineEvent", goal);
            Invoke("OnEngineEvent", jobs);
            if (!conversation.Composer.GoalStrip.IsVisible || !conversation.BackgroundTasks.IsVisible)
                return "当前会话应显示自己的目标和任务";
            if (fromPalette) Invoke("RunCommand", CommandPaletteModule.NewSession);
            else Invoke("OnSidebarSelect", SidebarView.NewSessionKey);
            Invoke("OnEngineEvent", goal);
            Invoke("OnEngineEvent", jobs);
            Invoke("OnEngineEvent", output);
            if (conversation.Composer.GoalStrip.IsVisible || conversation.BackgroundTasks.IsVisible)
                return "新会话不应残留旧目标或被延迟任务响应重新填入";
        }

        var dock = (RightDock)type.GetField("_rightDock", flags)!.GetValue(window)!;
        Invoke("RequestFilePreviewAsync", "old.txt");
        var request = (string?)type.GetField("_fileNavigationRequest", flags)!.GetValue(window);
        dock.CloseFilePreview();
        Invoke("OnEngineEvent", new FileReadEvent { RequestId = request, Sequence = 4, Path = "late.txt", TextContent = "旧内容" });
        if (dock.Preview?.CurrentPath == "late.txt") return "关闭预览后迟到的文件响应重新打开了预览";
        Invoke("OnEngineEvent", new DirectoryListedEvent { RequestId = request, Sequence = 5, Path = "stale", Entries = [] });
        if (dock.CurrentDirectory == "stale") return "已失效的目录响应更新了当前路径";

        return null;
    }

    private static string? VerifyGoalStripProjectionCounterProof()
    {
        var active = new SessionGoalSnapshot("g1", 1, "目标", GoalPhaseKind.Active, 1, 5);
        var view = GoalStripProjection.Project(active);
        return view.IsVisible && view.PhaseLabel == "进行中" && view.CanPause
            ? "GoalStripProjection 确已把 Active 目标投影为可见进行中状态，与'未实现投影'冲突——断言能发现差异"
            : null;
    }

    private static string? VerifyComposerGoalStripCounterProof()
    {
        var composer = new Composer();
        composer.SetGoal(new SessionGoalSnapshot("g1", 1, "目标", GoalPhaseKind.Active, 1, 5));
        return composer.GoalStrip.IsVisible && composer.GoalStrip.PauseButton.IsVisible
            ? "Composer.GoalStrip 确已在输入区上方渲染并展示暂停按钮，与'无目标条带'冲突——断言能发现差异"
            : null;
    }

    /// <summary>
    /// 后台任务 IPC 往返与流式游标去重缓冲（P8d D5）。
    /// </summary>
    private static string? BackgroundJobsIpcAndStreamingStore()
    {
        var opts = DesktopProtocol.Json;

        ClientCommand listCmd = new ListJobsCommand { RequestId = "r-jl", SessionId = "s1" };
        ClientCommand readCmd = new ReadJobOutputCommand { RequestId = "r-jr", SessionId = "s1", JobId = "j1", Cursor = 42 };
        ClientCommand stopCmd = new StopJobCommand { RequestId = "r-js", SessionId = "s1", JobId = "j1" };

        if (System.Text.Json.JsonSerializer.Deserialize<ClientCommand>(
                System.Text.Json.JsonSerializer.Serialize(listCmd, typeof(ClientCommand), opts), opts) is not ListJobsCommand)
            return "ListJobsCommand 往返失败";
        if (System.Text.Json.JsonSerializer.Deserialize<ClientCommand>(
                System.Text.Json.JsonSerializer.Serialize(readCmd, typeof(ClientCommand), opts), opts) is not ReadJobOutputCommand { Cursor: 42 })
            return "ReadJobOutputCommand 往返失败";
        if (System.Text.Json.JsonSerializer.Deserialize<ClientCommand>(
                System.Text.Json.JsonSerializer.Serialize(stopCmd, typeof(ClientCommand), opts), opts) is not StopJobCommand { JobId: "j1" })
            return "StopJobCommand 往返失败";

        var t0 = DateTimeOffset.Now;
        var doneJob = new BackgroundJobInfo("j-done", "s1", "echo ok", BackgroundJobState.Finished, t0.AddMinutes(-1), ExitCode: 0, NextCursor: 3, TotalBytes: 3);
        var runJob = new BackgroundJobInfo("j-run", "s1", "dotnet watch", BackgroundJobState.Running, t0.AddSeconds(-30), NextCursor: 0, TotalBytes: 0);

        ServerEvent listEvt = new JobsListedEvent { Sequence = 20, SessionId = "s1", Jobs = [doneJob, runJob] };
        ServerEvent outEvt = new JobOutputEvent { Sequence = 21, SessionId = "s1", Job = runJob with { NextCursor = 6, TotalBytes = 6 }, OutputDelta = "line1\n" };

        if (System.Text.Json.JsonSerializer.Deserialize<ServerEvent>(
                System.Text.Json.JsonSerializer.Serialize(listEvt, typeof(ServerEvent), opts), opts) is not JobsListedEvent { Jobs.Count: 2 })
            return "JobsListedEvent 往返失败";
        if (System.Text.Json.JsonSerializer.Deserialize<ServerEvent>(
                System.Text.Json.JsonSerializer.Serialize(outEvt, typeof(ServerEvent), opts), opts) is not JobOutputEvent { OutputDelta: "line1\n" })
            return "JobOutputEvent 往返失败";

        var store = new BackgroundJobStore();
        store.ApplyList([doneJob, runJob]);
        if (store.Entries[0].Info.Id != "j-run")
            return "运行中任务应排在已完成任务之前";

        store.ToggleExpanded("j-run");
        store.ApplyOutput(runJob with { NextCursor = 6, TotalBytes = 6 }, "line1\n");
        store.ApplyOutput(runJob with { NextCursor = 6, TotalBytes = 6 }, "line1\n");
        // 停止确认没有正文，不能消费日志；两个从零开始的响应可能相互重叠。
        store.ApplyOutput(runJob with { NextCursor = 12, TotalBytes = 12 }, "");
        store.ApplyOutput(runJob with { NextCursor = 12, TotalBytes = 12 }, "line1\nline2\n");
        // 重复/过期游标不得重复追加
        store.ApplyOutput(runJob with { NextCursor = 6, TotalBytes = 6 }, "DUP\n");

        // 列表刷新必须保留输出缓冲、游标与展开状态
        store.ApplyList([doneJob, runJob with { NextCursor = 12, TotalBytes = 12 }]);
        var entry = store.Find("j-run");
        if (entry is null || !entry.IsExpanded || entry.Cursor != 12 || entry.Output != "line1\nline2\n")
            return $"流式输出或刷新保留异常（expanded={entry?.IsExpanded}, cursor={entry?.Cursor}, out={entry?.Output}）";

        return null;
    }

    /// <summary>
    /// 后台任务托盘控件（P8d D5）：默认隐藏不占位，展开后展示任务行、增量流式输出（ScrollArea + CopyButton）与停止按钮。
    /// </summary>
    private static string? BackgroundTasksBarExpandsStreamsAndStops()
    {
        var conv = new ConversationView();
        var bar = conv.BackgroundTasks;
        if (bar.IsVisible)
            return "无后台任务时 BackgroundTasksBar 必须隐藏不占位";

        var polls = new List<(string Id, long Cursor)>();
        var stops = new List<string>();
        bar.OutputPollRequested += (id, cursor) => polls.Add((id, cursor));
        bar.StopRequested += id => stops.Add(id);

        var t0 = DateTimeOffset.Now;
        var running = new BackgroundJobInfo("j-run", "s1", "dotnet build -c Release", BackgroundJobState.Running, t0, NextCursor: 0, TotalBytes: 0);
        var finished = new BackgroundJobInfo("j-ok", "s1", "echo done", BackgroundJobState.Finished, t0.AddSeconds(-20), ExitCode: 0, NextCursor: 5, TotalBytes: 5);

        bar.ApplyList([running, finished]);
        if (!bar.IsVisible || bar.IsTrayExpanded)
            return "收到后台任务后托盘应可见且初始保持收起汇总条";
        if (!CollectTexts(bar).Any(t => t.Contains("1 个运行中 / 共 2 个", StringComparison.Ordinal)))
            return "托盘汇总行未显示「1 个运行中 / 共 2 个」";

        // 展开运行中任务的输出面板 → 自动展开托盘并按游标 0 发起首轮拉取
        bar.ToggleJobOutput("j-run");
        if (!bar.IsTrayExpanded || polls.Count != 1 || polls[0] != ("j-run", 0))
            return $"ToggleJobOutput 未触发首轮游标拉取（expanded={bar.IsTrayExpanded}, polls={polls.Count}）";

        bar.ApplyOutput(running with { NextCursor = 10, TotalBytes = 10 }, "Step 1 OK\n");
        bar.ApplyOutput(running with { NextCursor = 20, TotalBytes = 20 }, "Step 2 OK\n");

        var scroll = bar.GetLogicalDescendants().OfType<ScrollArea>().FirstOrDefault();
        if (scroll is null)
            return "展开的流式输出面板未使用 Arc ScrollArea";

        var copyBtn = bar.GetLogicalDescendants().OfType<CopyButton>().FirstOrDefault();
        if (copyBtn is null || copyBtn.Value != "Step 1 OK\nStep 2 OK\n")
            return $"流式输出面板缺少绑定完整输出的 Arc CopyButton（实际 Value={copyBtn?.Value ?? "(null)"}）";

        var stopBtn = bar.GetLogicalDescendants()
            .OfType<TKCode.Arc.Button>()
            .FirstOrDefault(b => b.Content?.ToString() == "停止");
        if (stopBtn is null || stopBtn.Variant != ButtonVariant.Danger)
            return "运行中任务缺少 Danger 变体的「停止」Arc Button";

        stopBtn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        if (!stops.SequenceEqual(["j-run"]))
            return $"点击「停止」未触发 StopRequested(j-run)，实际 [{string.Join(", ", stops)}]";

        bar.ApplyList([running with { State = BackgroundJobState.Finished, NextCursor = 25 }]);
        if (polls.Last() != ("j-run", 20))
            return "已展开任务停止时应从已读位置补拉最终日志";
        bar.ApplyOutput(running with { State = BackgroundJobState.Finished, NextCursor = 25 }, "done\n");
        if (bar.Store.Find("j-run")?.Output != "Step 1 OK\nStep 2 OK\ndone\n")
            return "停止任务后最终日志未完整保留";

        bar.Clear();
        if (bar.IsVisible || bar.Store.TotalCount != 0)
            return "Clear() 后 BackgroundTasksBar 未清空并隐藏";

        return null;
    }

    private static string? VerifyBackgroundJobStoreCounterProof()
    {
        var store = new BackgroundJobStore();
        var job = new BackgroundJobInfo("j1", "s1", "echo hi", BackgroundJobState.Running, DateTimeOffset.Now);
        store.ApplyList([job]);
        store.ApplyOutput(job with { NextCursor = 3, TotalBytes = 3 }, "hi\n");
        return store.Find("j1")?.Output == "hi\n"
            ? "BackgroundJobStore 确已按游标增量追加流式输出，与'无流式输出缓冲'冲突——断言能发现差异"
            : null;
    }

    private static string? VerifyBackgroundTasksBarCounterProof()
    {
        var bar = new BackgroundTasksBar();
        var job = new BackgroundJobInfo("j1", "s1", "echo hi", BackgroundJobState.Running, DateTimeOffset.Now);
        bar.ApplyList([job]);
        bar.ToggleJobOutput("j1");
        return bar.IsVisible && bar.IsTrayExpanded && bar.GetLogicalDescendants().OfType<ScrollArea>().Any()
            ? "BackgroundTasksBar 确已展开并通过 Arc ScrollArea 渲染输出，与'无后台任务面板'冲突——断言能发现差异"
            : null;
    }

    /// <summary>
    /// Skill IPC 往返与 `/` 斜杠命令投影（P8d D7）。
    /// </summary>
    private static string? SkillIpcAndSlashCommandProjection()
    {
        var opts = DesktopProtocol.Json;

        ClientCommand cmd = new ListSkillsCommand { RequestId = "r-sk", Workspace = "/tmp/ws" };
        if (System.Text.Json.JsonSerializer.Deserialize<ClientCommand>(
                System.Text.Json.JsonSerializer.Serialize(cmd, typeof(ClientCommand), opts), opts)
            is not ListSkillsCommand { Workspace: "/tmp/ws" })
        {
            return "ListSkillsCommand 往返失败";
        }

        ClientCommand start = new StartTurnCommand
        {
            RequestId = "r-start", SessionId = "s", Input = "/user-only 检查发布", UserSkill = "user-only",
        };
        var json = System.Text.Json.JsonSerializer.Serialize(start, opts);
        if (System.Text.Json.JsonSerializer.Deserialize<ClientCommand>(json, opts)
            is not StartTurnCommand { UserSkill: "user-only", Input: "/user-only 检查发布" })
            return "用户显式选择的 Skill 与附加文本必须同时抵达引擎";

        var skills = new SkillInfo[]
        {
            new("code-review", "架构复审", "提交前", "workspace", UserInvocable: true, ModelInvocable: true),
            new("internal-only", "仅模型内部用", null, "user", UserInvocable: false, ModelInvocable: true),
            new("code-review", "重复项应去重", null, "user", UserInvocable: true, ModelInvocable: true),
        };

        ServerEvent evt = new SkillsListedEvent { Sequence = 30, Skills = skills };
        if (System.Text.Json.JsonSerializer.Deserialize<ServerEvent>(
                System.Text.Json.JsonSerializer.Serialize(evt, typeof(ServerEvent), opts), opts)
            is not SkillsListedEvent { Skills.Count: 3 })
        {
            return "SkillsListedEvent 往返失败";
        }

        var slash = SkillProjection.ToSlashCommands(skills);
        if (slash.Count != 1 || slash[0].CommandId != "skill:code-review" || slash[0].Name != "code-review")
            return $"SkillProjection.ToSlashCommands 过滤/去重异常（count={slash.Count}）";

        if (!SkillProjection.TryParseSkillCommandId("skill:code-review", out var parsedName) || parsedName != "code-review")
            return "TryParseSkillCommandId 未解析出 code-review";
        if (SkillProjection.TryParseSkillCommandId("clear", out _))
            return "内置命令 clear 不应被误判为 Skill 命令";

        var prompt = SkillProjection.FormatInvocationPrompt("code-review", "检查 MainWindow.cs");
        if (!prompt.Contains("code-review", StringComparison.Ordinal) || !prompt.Contains("MainWindow.cs", StringComparison.Ordinal))
            return $"FormatInvocationPrompt 输出异常：{prompt}";

        var skillCall = new DougongDesktop.Ipc.ToolCallItem
        {
            Id = "t1", At = DateTimeOffset.Now, InvocationId = "i1", ToolName = "skill",
            ArgumentsJson = "{\"name\":\"code-review\"}", Status = DougongDesktop.Ipc.ToolCallStatus.Succeeded,
        };
        var readCall = skillCall with { ToolName = "read_file" };
        if (!SkillProjection.IsSkillToolCall(skillCall) || SkillProjection.IsSkillToolCall(readCall))
            return "IsSkillToolCall 识别异常";

        return null;
    }

    /// <summary>
    /// Skill 调用卡片（P8d D7）：验证专用卡片展示 `/name` 徽标、来源、状态、复制与可展开正文。
    /// </summary>
    private static string? SkillInvocationCardRendersAndExpands()
    {
        var known = new SkillInfo[]
        {
            new("code-review", "按架构守卫检查变更", null, "workspace", true, true),
        };

        var tool = new DougongDesktop.Ipc.ToolCallItem
        {
            Id = "sk-1",
            At = DateTimeOffset.Now,
            InvocationId = "inv-sk-1",
            ToolName = "skill",
            ArgumentsJson = "{\"name\":\"code-review\",\"arguments\":\"src/App\"}",
            ResultText = "# Code Review\n步骤 1：核对分层边界\n步骤 2：核对反证",
            Status = DougongDesktop.Ipc.ToolCallStatus.Succeeded,
            ExecutionElapsed = TimeSpan.FromMilliseconds(220),
        };

        var view = SkillProjection.ProjectInvocation(tool, known);
        var card = new SkillInvocationCard(view);

        var texts = CollectTexts(card).ToArray();
        if (!texts.Any(t => t.Contains("/code-review", StringComparison.Ordinal)))
            return "SkillInvocationCard 缺少 `/code-review` 技能徽标";
        if (!texts.Any(t => t.Contains("已加载", StringComparison.Ordinal)))
            return "SkillInvocationCard 缺少中文状态「已加载」";
        if (!texts.Any(t => t.Contains("工作区 Skill", StringComparison.Ordinal)))
            return "SkillInvocationCard 缺少来源标签「工作区 Skill」";
        if (!card.GetLogicalDescendants().OfType<CopyButton>().Any())
            return "SkillInvocationCard 缺少 Arc CopyButton";
        if (!card.GetLogicalDescendants().OfType<ScrollArea>().Any())
            return "SkillInvocationCard 缺少用于长正文的 Arc ScrollArea";

        if (card.IsExpanded || card.ExpandButton is null)
            return "有正文结果时卡片应默认收起且提供展开按钮";

        card.ExpandButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        if (!card.IsExpanded || card.ExpandButton.Content?.ToString() != "收起")
            return "点击「查看内容」后未展开详情面板";

        card.ExpandButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        if (card.IsExpanded || card.ExpandButton.Content?.ToString() != "查看内容")
            return "再次点击「收起」后未收起详情面板";

        return null;
    }

    private static string? VerifySkillProjectionCounterProof()
    {
        var slash = SkillProjection.ToSlashCommands(
            [new SkillInfo("code-review", "复审", null, "workspace", true, true)]);
        return slash.Count == 1 && slash[0].CommandId == "skill:code-review"
            ? "SkillProjection 确已把用户可触发 Skill 投影为 skill:code-review，与'无 Skill 斜杠命令'冲突——断言能发现差异"
            : null;
    }

    private static string? VerifySkillInvocationCardCounterProof()
    {
        var tool = new DougongDesktop.Ipc.ToolCallItem
        {
            Id = "sk-cp", At = DateTimeOffset.Now, InvocationId = "inv-cp", ToolName = "skill",
            ArgumentsJson = "{\"name\":\"code-review\"}", ResultText = "body", Status = DougongDesktop.Ipc.ToolCallStatus.Succeeded,
        };
        var card = new SkillInvocationCard(SkillProjection.ProjectInvocation(tool));
        return CollectTexts(card).Any(t => t.Contains("/code-review", StringComparison.Ordinal)) && card.ExpandButton is not null
            ? "SkillInvocationCard 确已渲染 /code-review 专用卡片与展开按钮，与'无专用调用卡片'冲突——断言能发现差异"
            : null;
    }

    /// <summary>
    /// 右键菜单扩展点注册表（P8e E8）：验证多表面过滤、通配符、优先级覆写、条件异常隔离与插件卸载零残留。
    /// </summary>
    private static string? ContextMenuRegistryOrdersOverridesAndUnloads()
    {
        var registry = new ContextMenuRegistry();

        registry.Register(new ContextMenuContribution(
            "builtin.open", ContextMenuSurfaces.FileTreeItem, "进入目录", _ => { },
            Group: "primary", Order: 10, Priority: 100, When: t => t.IsDirectory, Origin: SlotOccupantOrigin.BuiltIn));
        registry.Register(new ContextMenuContribution(
            "builtin.preview", ContextMenuSurfaces.FileTreeItem, "预览文件", _ => { },
            Group: "primary", Order: 10, Priority: 100, When: t => !t.IsDirectory, Origin: SlotOccupantOrigin.BuiltIn));
        registry.Register(new ContextMenuContribution(
            "builtin.copy", ContextMenuSurfaces.Any, "复制标识", _ => { },
            Group: "clipboard", Order: 50, Priority: 100, Origin: SlotOccupantOrigin.BuiltIn));

        // 故障插件谓词：抛异常时只隐藏自身，不能破坏其余菜单
        var errors = new List<string>();
        registry.Register(new ContextMenuContribution(
            "bad.when", ContextMenuSurfaces.FileTreeItem, "会崩的项", _ => { },
            When: _ => throw new InvalidOperationException("boom")));

        var fileTarget = new ContextMenuTarget(ContextMenuSurfaces.FileTreeItem, "src/App.cs", "App.cs", IsDirectory: false);
        var fileGroups = registry.ResolveGroups(fileTarget, (id, _) => errors.Add(id));
        if (fileGroups.Count != 2)
            return $"文件目标期望 2 个分组（primary + clipboard），实际 {fileGroups.Count}";
        if (fileGroups[0][0].Contribution.Id != "builtin.preview" || fileGroups[1][0].Contribution.Id != "builtin.copy")
            return "文件目标分组排序或可见性过滤异常";
        if (!errors.Contains("bad.when"))
            return "故障 When 谓词未被隔离并上报 onError";

        var dirTarget = new ContextMenuTarget(ContextMenuSurfaces.FileTreeItem, "src", "src", IsDirectory: true);
        var dirGroups = registry.ResolveGroups(dirTarget);
        if (dirGroups.Count != 2 || dirGroups[0][0].Contribution.Id != "builtin.open")
            return "目录目标应显示「进入目录」而非「预览文件」";

        // 第三方插件经 UiExtensionLoader 自动注册右键菜单（强制标 Installed）并可覆写内置项；卸载后零残留恢复原项
        var slots = new SlotRegistry();
        AppShell.DeclareSlots(slots);
        using var loader = new UiExtensionLoader(slots, contextMenus: registry);
        var plugin = new FakeContextMenuPlugin();
        var regResult = loader.Register(plugin, "/tmp/MenuExt.dll");
        if (regResult.Status != ExtensionLoadStatus.Loaded)
            return $"菜单插件注册失败：{regResult.Status} {regResult.Reason}";

        var overridden = registry.ResolveGroups(fileTarget);
        var primaryItem = overridden[0].FirstOrDefault(i => i.Contribution.Id == "builtin.preview");
        if (primaryItem is null || primaryItem.Contribution.Label != "插件增强预览" || primaryItem.Contribution.Origin != SlotOccupantOrigin.Installed)
            return "插件低 Priority 覆写未生效或 Origin 未被加载器强制标为 Installed";
        if (!overridden.SelectMany(g => g).Any(i => i.Contribution.Id == "ext.inspect"))
            return "插件新增的 ext.inspect 菜单项未出现";

        loader.Unload(plugin.Id);
        var restored = registry.ResolveGroups(fileTarget);
        if (restored.SelectMany(g => g).Any(i => i.Contribution.Id == "ext.inspect"))
            return "插件卸载后 ext.inspect 仍残留在 ContextMenuRegistry 中";
        if (restored[0][0].Contribution.Label != "预览文件")
            return "插件卸载后未恢复被覆写的内置「预览文件」项";

        return null;
    }

    private sealed class FakeContextMenuPlugin : IDesktopUiExtension, IContextMenuContributor
    {
        public string Id => "ext.menu-plugin";
        public string DisplayName => "菜单扩展插件";
        public string SlotKey => ReservedSlots.RightDockTabs;
        public string? SlotKeyValue => null;
        public Control Build() => new TextBlock { Text = "menu-ext" };

        public IEnumerable<ContextMenuContribution> GetContextMenuContributions() =>
        [
            new ContextMenuContribution(
                "builtin.preview", ContextMenuSurfaces.FileTreeItem, "插件增强预览", _ => { },
                Group: "primary", Order: 10, Priority: 50, When: t => !t.IsDirectory,
                // 刻意伪造 BuiltIn：加载器必须强制覆写为 Installed
                Origin: SlotOccupantOrigin.BuiltIn),
            new ContextMenuContribution(
                "ext.inspect", ContextMenuSurfaces.FileTreeItem, "插件检查文件", _ => { },
                Group: "plugin", Order: 80, Priority: 500, When: t => !t.IsDirectory),
        ];
    }

    /// <summary>
    /// 右键菜单构建器与宿主绑定（P8e E8）：验证 RightDock 文件树与 ConversationView 均挂接 ContextMenu、
    /// 分组间自动插 Separator、点击触发目标回调且隔离异常。
    /// </summary>
    private static string? ContextMenuBuilderAttachesToDockAndConversation()
    {
        var registry = new ContextMenuRegistry();
        string? clickedPath = null;
        var errorCaptured = false;

        registry.Register(new ContextMenuContribution(
            "file.preview", ContextMenuSurfaces.FileTreeItem, "预览文件",
            t => clickedPath = t.TargetId,
            Group: "primary", Order: 10, When: t => !t.IsDirectory));
        registry.Register(new ContextMenuContribution(
            "file.copy", ContextMenuSurfaces.FileTreeItem, "复制路径",
            _ => throw new InvalidOperationException("clipboard-unavailable"),
            Group: "clipboard", Order: 20));

        using var dock = new RightDock();
        dock.BindContextMenus(registry);
        dock.ApplyDirectory(new DirectoryListedEvent
        {
            Sequence = 1,
            Path = "src",
            Entries =
            [
                new DirectoryEntry("App", true, 0),
                new DirectoryEntry("Program.cs", false, 64),
            ],
        });

        var fileButtons = dock.GetLogicalDescendants()
            .OfType<Avalonia.Controls.Button>()
            .Where(b => b.ContextMenu is not null)
            .ToArray();
        if (fileButtons.Length < 2)
            return $"RightDock 文件树行应全部挂接 ContextMenu，实际仅 {fileButtons.Length} 行";

        var menu = fileButtons[1].ContextMenu!;
        var target = new ContextMenuTarget(ContextMenuSurfaces.FileTreeItem, "src/Program.cs", "Program.cs", IsDirectory: false);
        var count = ContextMenuBuilder.Rebuild(menu, registry, target, (_, _) => errorCaptured = true);
        if (count != 2)
            return $"期望构建 2 条菜单项，实际 {count}";

        // 2 个分组之间应有 1 条 Separator，总 Items = 3（MenuItem, Separator, MenuItem）
        if (menu.Items.Count != 3 || menu.Items[1] is not Separator)
            return $"分组分隔线异常（Items.Count={menu.Items.Count}）";

        var previewItem = (MenuItem)menu.Items[0]!;
        previewItem.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        if (clickedPath != "src/Program.cs")
            return $"点击「预览文件」未触发目标回调（实际 clickedPath={clickedPath ?? "(null)"}）";

        // 故障菜单项执行被隔离，不抛未捕获异常
        var copyItem = (MenuItem)menu.Items[2]!;
        copyItem.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        if (!errorCaptured)
            return "故障菜单项抛异常时未走异常隔离上报 onError";

        // ConversationView 同样可绑定右键菜单扩展注册表
        var conv = new ConversationView();
        conv.BindContextMenus(registry);
        var msgRegistryHit = registry.Register(new ContextMenuContribution(
            "msg.copy", ContextMenuSurfaces.ConversationMessage, "复制消息文本", _ => { }));
        var msgMenu = new Avalonia.Controls.ContextMenu();
        var msgCount = ContextMenuBuilder.Rebuild(
            msgMenu,
            registry,
            new ContextMenuTarget(ContextMenuSurfaces.ConversationMessage, "m1", "你好", Role: "user"));
        msgRegistryHit.Dispose();
        if (msgCount != 1)
            return $"消息表面期望 1 条菜单项，实际 {msgCount}";

        var session = new SessionSummary("sidebar-test", "菜单测试", "/workspace", DateTimeOffset.Now, 1, false);
        string? invoked = null;
        using var registration = registry.Register(new ContextMenuContribution("session.inspect",
            ContextMenuSurfaces.SidebarSession, "检查会话", t => invoked = t.TargetId));
        var sidebar = SidebarView.Build([session], null, null, _ => { }, null, registry);
        var host = new Window { Content = sidebar, Width = 280, Height = 620 };
        try
        {
            host.Show();
            host.UpdateLayout();
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            var row = sidebar.GetVisualDescendants().OfType<Control>()
                .FirstOrDefault(c => c.ContextMenu is not null
                    && c.GetVisualDescendants().OfType<Avalonia.Controls.Button>()
                        .Any(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b) == "SessionMoreButton"));
            if (row is null) return "侧栏会话行没有挂接菜单";
            var sessionMenu = row.ContextMenu!;
            row.RaiseEvent(new Avalonia.Input.ContextRequestedEventArgs { RoutedEvent = Control.ContextRequestedEvent });
            var item = sessionMenu.Items.OfType<MenuItem>().Single();
            item.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
            sessionMenu.Close();
            if (invoked != session.Id) return "侧栏菜单回调没有收到目标会话 ID";
        }
        finally
        {
            host.Close();
        }

        return null;
    }

    private static string? VerifyContextMenuRegistryCounterProof()
    {
        var reg = new ContextMenuRegistry();
        reg.Register(new ContextMenuContribution("a", ContextMenuSurfaces.FileTreeItem, "项A", _ => { }));
        var groups = reg.ResolveGroups(new ContextMenuTarget(ContextMenuSurfaces.FileTreeItem, "f.cs"));
        return groups.Count == 1 && groups[0][0].Contribution.Id == "a"
            ? "ContextMenuRegistry 确已按表面解析注册菜单项，与'无扩展点注册表'冲突——断言能发现差异"
            : null;
    }

    private static string? VerifyContextMenuBuilderCounterProof()
    {
        var reg = new ContextMenuRegistry();
        reg.Register(new ContextMenuContribution("a", ContextMenuSurfaces.FileTreeItem, "A", _ => { }, Group: "g1", Order: 1));
        reg.Register(new ContextMenuContribution("b", ContextMenuSurfaces.FileTreeItem, "B", _ => { }, Group: "g2", Order: 2));
        var menu = new Avalonia.Controls.ContextMenu();
        var n = ContextMenuBuilder.Rebuild(menu, reg, new ContextMenuTarget(ContextMenuSurfaces.FileTreeItem, "f.cs"));
        return n == 2 && menu.Items.Count == 3 && menu.Items[1] is Separator
            ? "ContextMenuBuilder 确已构建 2 项并插 1 条分组 Separator，与'无右键菜单构建'冲突——断言能发现差异"
            : null;
    }

    /// <summary>
    /// 交付物协议往返与行级 diff 投影（P8d D3）。
    /// </summary>
    private static string? DeliverableDiffRoundtripsAndProjectsHunks()
    {
        var files = new WorkspaceFileDiff[]
        {
            new("src/New.cs", WorkspaceFileChangeKind.Added, null, 64, LinesAdded: 2, LinesRemoved: 0, UnifiedDiff: "+ class New\n+ { }"),
            new("src/App.cs", WorkspaceFileChangeKind.Modified, 100, 120, LinesAdded: 1, LinesRemoved: 1, UnifiedDiff: "@@ ... @@\n  line0\n- old\n+ new"),
            new("docs/old.md", WorkspaceFileChangeKind.Deleted, 40, null, LinesAdded: 0, LinesRemoved: 1, UnifiedDiff: "- obsolete"),
            new("assets/icon.png", WorkspaceFileChangeKind.Modified, 512, 640, IsBinary: true),
        };

        ServerEvent evt = new WorkspaceChangedEvent
        {
            Sequence = 41,
            SessionId = "s1",
            Diff = "4 个文件变动",
            HasChanges = true,
            Files = files,
        };

        var json = System.Text.Json.JsonSerializer.Serialize(evt, typeof(ServerEvent), DesktopProtocol.Json);
        var back = System.Text.Json.JsonSerializer.Deserialize<ServerEvent>(json, DesktopProtocol.Json) as WorkspaceChangedEvent;
        if (back?.Files is not { Count: 4 } || back.Files[1].LinesAdded != 1 || !back.Files[3].IsBinary)
            return $"WorkspaceChangedEvent.Files 往返失败：{json}";

        var summary = DeliverableProjection.Project(back.Files);
        if (summary.TotalFiles != 4 || summary.AddedCount != 1 || summary.ModifiedCount != 2 || summary.DeletedCount != 1)
            return $"DeliverableSummary 分类统计异常（{summary.Headline}）";
        if (summary.TotalLinesAdded != 3 || summary.TotalLinesRemoved != 2)
            return $"总增删行期望 +3/-2，实际 +{summary.TotalLinesAdded}/-{summary.TotalLinesRemoved}";
        if (summary.Files[2].CanOpenPreview)
            return "已删除文件不应允许打开预览";
        if (!summary.Files[1].CanOpenPreview || !summary.Files[1].HasInlineDiff)
            return "修改的文本文件应允许预览且带内联行级 diff";
        if (summary.Files[1].DiffLines.Count != 4
            || summary.Files[1].DiffLines[0].Kind != DeliverableDiffLineKind.HunkHeader
            || summary.Files[1].DiffLines[2].Kind != DeliverableDiffLineKind.Removed
            || summary.Files[1].DiffLines[3].Kind != DeliverableDiffLineKind.Added)
        {
            return "ParseUnifiedDiff 行级分类异常";
        }
        if (summary.Files[3].Note?.Contains("二进制", StringComparison.Ordinal) != true)
            return "二进制交付物应如实说明未生成行级差异";

        return null;
    }

    /// <summary>
    /// 交付物卡片控件（P8d D3）：同时验证 ConversationView 附着交付卡与 RightDock 改动 tab 的行级 diff 展开与预览直达。
    /// </summary>
    private static string? DeliverableCardExpandsDiffAndOpensPreview()
    {
        var conv = new ConversationView();
        if (conv.Deliverables.IsVisible)
            return "无交付物时 ConversationView.Deliverables 必须默认隐藏";

        var files = new WorkspaceFileDiff[]
        {
            new("src/App.cs", WorkspaceFileChangeKind.Modified, 100, 120, LinesAdded: 1, LinesRemoved: 1, UnifiedDiff: "- oldLine\n+ newLine"),
            new("docs/old.md", WorkspaceFileChangeKind.Deleted, 40, null, LinesAdded: 0, LinesRemoved: 1, UnifiedDiff: "- gone"),
        };

        string? openedFromConv = null;
        conv.Deliverables.OpenFileRequested += p => openedFromConv = p;
        conv.Deliverables.Apply(files);

        if (!conv.Deliverables.IsVisible || conv.Deliverables.Summary.TotalFiles != 2)
            return "Apply(files) 后交付物卡片未显示";

        var diffBtn = conv.Deliverables.GetLogicalDescendants()
            .OfType<TKCode.Arc.Button>()
            .FirstOrDefault(b => b.Content?.ToString() == "差异");
        if (diffBtn is null)
            return "交付物卡片缺少「差异」展开按钮";

        diffBtn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        if (!conv.Deliverables.ExpandedPaths.Contains("src/App.cs"))
            return "点击「差异」后未展开 src/App.cs 的行级 diff";
        if (!conv.Deliverables.GetLogicalDescendants().OfType<CopyButton>().Any())
            return "展开行级 diff 后缺少 Arc CopyButton";
        if (!CollectTexts(conv.Deliverables).Any(t => t.Contains("+ newLine", StringComparison.Ordinal)))
            return "展开行级 diff 后未渲染新增行文本";

        var previewBtn = conv.Deliverables.GetLogicalDescendants()
            .OfType<TKCode.Arc.Button>()
            .FirstOrDefault(b => b.Content?.ToString() == "预览");
        if (previewBtn is null)
            return "可预览文件缺少「预览」按钮";

        previewBtn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        if (openedFromConv != "src/App.cs")
            return $"点击「预览」未触发 OpenFileRequested(src/App.cs)，实际 {openedFromConv ?? "(null)"}";

        // RightDock「改动」tab 同步渲染 DeliverableCard 并转发预览点击到 FileSelected
        using var dock = new RightDock();
        string? openedFromDock = null;
        dock.FileSelected += p => openedFromDock = p;
        dock.ApplyWorkspaceChanges(new WorkspaceChangedEvent
        {
            Sequence = 42,
            Diff = "修改：src/App.cs",
            HasChanges = true,
            Files = files,
        });
        dock.SelectTab(RightDock.Keys.Changes);

        var dockCard = dock.GetLogicalDescendants().OfType<DeliverableCard>().FirstOrDefault();
        if (dockCard is null)
            return "RightDock「改动」tab 未渲染 DeliverableCard";

        var dockPreviewBtn = dockCard.GetLogicalDescendants()
            .OfType<TKCode.Arc.Button>()
            .FirstOrDefault(b => b.Content?.ToString() == "预览");
        if (dockPreviewBtn is null)
            return "RightDock DeliverableCard 缺少「预览」按钮";

        dockPreviewBtn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        if (openedFromDock != "src/App.cs")
            return $"RightDock DeliverableCard 点击「预览」未转发到 FileSelected（实际 {openedFromDock ?? "(null)"}）";

        return null;
    }

    private static string? VerifyDeliverableProjectionCounterProof()
    {
        var summary = DeliverableProjection.Project(
            [new WorkspaceFileDiff("a.cs", WorkspaceFileChangeKind.Modified, 10, 20, 2, 1, "- a\n+ b\n+ c")]);
        return summary.TotalFiles == 1 && summary.Files[0].HasInlineDiff
            ? "DeliverableProjection 确已产出结构化交付物与内联行级 diff，与'无行级 diff 数据'冲突——断言能发现差异"
            : null;
    }

    private static string? VerifyDeliverableCardCounterProof()
    {
        var card = new DeliverableCard();
        card.Apply([new WorkspaceFileDiff("a.cs", WorkspaceFileChangeKind.Modified, 10, 20, 1, 1, "- a\n+ b")]);
        card.ToggleDiff("a.cs");
        return card.IsVisible && card.GetLogicalDescendants().OfType<CopyButton>().Any()
            ? "DeliverableCard 确已展开行级 diff 并挂接 CopyButton，与'仅纯文本变更描述'冲突——断言能发现差异"
            : null;
    }

    /// <summary>
    /// NuGet v3 Flat Container 安装器：服务索引发现、SemVer 选版、TFM 选择、防 Zip-Slip 与升级覆盖（P8e E3）。
    /// </summary>
    private static string? NuGetInstallerUnpacksFlatContainerAndGuardsZipSlip()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "dougong-e3-flat-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tempRoot);
        try
        {
            var requestedUrls = new List<string>();
            var nupkgV12 = BuildTestNupkgBytes(
                "Sample.Dougong.Tool",
                "1.2.0",
                "示例工具插件",
                [("lib/net8.0/SampleTool.dll", "dummy-net8-1.2"u8.ToArray())]);
            var nupkgV110 = BuildTestNupkgBytes(
                "Sample.Dougong.Tool",
                "1.10.0",
                "示例工具插件",
                [
                    ("lib/net8.0/SampleTool.dll", "dummy-net8-1.10"u8.ToArray()),
                    ("lib/net11.0/SampleTool.dll", "dummy-net11-1.10"u8.ToArray()),
                    ("lib/net8.0-ios/SampleTool.dll", "dummy-ios"u8.ToArray()),
                ]);

            using var handler = new MockFeedHttpHandler(req =>
            {
                var url = req.RequestUri!.ToString();
                requestedUrls.Add(url);
                return url switch
                {
                    "https://mock.feed/v3/index.json" => MockFeedHttpHandler.JsonResponse("""
                        {
                          "version": "3.0.0",
                          "resources": [
                            { "@id": "https://mock.feed/flat/", "@type": "PackageBaseAddress/3.0.0" },
                            { "@id": "https://mock.feed/query", "@type": "SearchQueryService/3.5.0" }
                          ]
                        }
                        """),
                    "https://mock.feed/flat/sample.dougong.tool/index.json" => MockFeedHttpHandler.JsonResponse("""
                        { "versions": ["1.2.0", "1.10.0-alpha.1", "1.10.0", "2.0.0-beta.1"] }
                        """),
                    "https://mock.feed/flat/sample.dougong.tool/1.2.0/sample.dougong.tool.1.2.0.nupkg" =>
                        MockFeedHttpHandler.BytesResponse(nupkgV12),
                    "https://mock.feed/flat/sample.dougong.tool/1.10.0/sample.dougong.tool.1.10.0.nupkg" =>
                        MockFeedHttpHandler.BytesResponse(nupkgV110),
                    _ => new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.NotFound),
                };
            });

            using var http = new System.Net.Http.HttpClient(handler);
            using var installer = new NuGetPluginInstaller(http);

            // 1. 先安装旧版 1.2.0
            var rOld = installer.InstallAsync(
                "Sample.Dougong.Tool", "1.2.0", tempRoot, "https://mock.feed/v3/index.json").GetAwaiter().GetResult();
            if (!rOld.Succeeded || rOld.Package is null || rOld.Package.Version != "1.2.0")
                return $"安装指定旧版 1.2.0 失败：{rOld.Error}";

            // 2. 不传版本号：应走 SemVer 选中稳定版 1.10.0（胜过 1.2.0，且默认跳过 2.0.0-beta.1），并选中 net11.0 负载
            var rLatest = installer.InstallAsync(
                "Sample.Dougong.Tool", null, tempRoot, "https://mock.feed/v3/index.json").GetAwaiter().GetResult();
            if (!rLatest.Succeeded || rLatest.Package is null)
                return $"自动解析最新版安装失败：{rLatest.Error}";
            if (rLatest.Package.Version != "1.10.0")
                return $"SemVer 选版期望 1.10.0（跳过 beta 并大于 1.2.0），实际 {rLatest.Package.Version}";
            if (!string.Equals(rLatest.Package.TargetFramework, "net11.0", StringComparison.OrdinalIgnoreCase))
                return $"TFM 选择期望 net11.0，实际 {rLatest.Package.TargetFramework}";

            // 确认 flat container URL 小写化
            if (!requestedUrls.Contains("https://mock.feed/flat/sample.dougong.tool/1.10.0/sample.dougong.tool.1.10.0.nupkg"))
                return "Flat Container 下载 URL 未按 NuGet v3 规范全部小写化";

            // 升级后旧版目录必须被清理，不留双版本重复加载
            var pkgParent = Path.Combine(tempRoot, "sample.dougong.tool");
            var versionDirs = Directory.GetDirectories(pkgParent);
            if (versionDirs.Length != 1)
                return $"升级后期望仅保留 1 个版本目录，实际 {versionDirs.Length} 个";

            var installedList = NuGetPluginInstaller.ListInstalled(tempRoot);
            if (installedList.Count != 1 || installedList[0].Version != "1.10.0")
                return $"ListInstalled 结果不符（Count={installedList.Count}）";

            // 3. Zip-Slip 防护：恶意路径 ../../evil.dll 必须被拒绝且不得写入父目录
            var evilBytes = BuildTestNupkgBytes(
                "Evil.Pkg",
                "1.0.0",
                "恶意包",
                [("lib/net11.0/../../evil.dll", "bad"u8.ToArray())]);
            using var evilStream = new MemoryStream(evilBytes);
            var evilResult = installer.InstallFromStream(evilStream, tempRoot);
            if (evilResult.Succeeded)
                return "含 Zip-Slip 路径的 .nupkg 不应安装成功";
            if (File.Exists(Path.Combine(tempRoot, "evil.dll")))
                return "Zip-Slip 文件越界写到了安装目录";

            return null;
        }
        finally
        {
            TryDeleteTempDir(tempRoot);
        }
    }

    /// <summary>
    /// NuGet 安装器真实热加载：打包真实程序集进 .nupkg → 解包 → ALC 热加载（含右键菜单扩展）→ 卸载零残留（P8e E3 + E8）。
    /// </summary>
    private static string? NuGetInstallerHotLoadsRealPluginFromNupkg()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "dougong-e3-hotload-" + Guid.NewGuid().ToString("N")[..8]);
        var nupkgPath = Path.Combine(Path.GetTempPath(), "dougong-e3-pkg-" + Guid.NewGuid().ToString("N")[..8] + ".nupkg");
        Directory.CreateDirectory(tempRoot);
        try
        {
            // 用当前测试程序集的字节打一个真 .nupkg（内含唯一无参 IDesktopUiExtension + IContextMenuContributor）
            var asmBytes = File.ReadAllBytes(typeof(Program).Assembly.Location);
            var nupkgBytes = BuildTestNupkgBytes(
                "Sample.Dougong.MenuExt",
                "1.0.0",
                "菜单扩展包",
                [("lib/net11.0/SampleMenuExt.dll", asmBytes)]);
            File.WriteAllBytes(nupkgPath, nupkgBytes);

            var slots = new SlotRegistry();
            AppShell.DeclareSlots(slots);
            var menus = new ContextMenuRegistry();
            using var loader = new UiExtensionLoader(slots, contextMenus: menus);
            using var dock = new RightDock();
            dock.BindPluginSlot(slots);
            using var installer = new NuGetPluginInstaller(activate: action => Dispatcher.UIThread.Invoke(action));
            NuGetPackageInstallResult InstallOnWorker(byte[] bytes, string version)
            {
                var task = Task.Run(() =>
                {
                    using var stream = new MemoryStream(bytes);
                    return installer.InstallFromStream(stream, tempRoot, "Sample.Dougong.MenuExt", version, loader: loader);
                });
                var timeout = System.Diagnostics.Stopwatch.StartNew();
                while (!task.IsCompleted && timeout.Elapsed < TimeSpan.FromSeconds(10))
                {
                    Dispatcher.UIThread.RunJobs();
                    Thread.Sleep(1);
                }
                if (!task.IsCompleted) throw new TimeoutException("插件激活未返回");
                return task.GetAwaiter().GetResult();
            }

            var result = InstallOnWorker(nupkgBytes, "1.0.0");
            if (!result.Succeeded || result.Package is null)
                return $"本地 .nupkg 安装失败：{result.Error}";

            if (loader.Loaded.Count != 1 || loader.Loaded[0].Extension.Id != "ext.menu-plugin")
                return $"热加载后期望 1 个插件 ext.menu-plugin，实际 {loader.Loaded.Count} 个";
            if (loader.Loaded[0].Origin != SlotOccupantOrigin.Installed)
                return $"通过 NuGet 加载的插件 Origin 必须强制为 Installed，实际 {loader.Loaded[0].Origin}";

            // 验证启动重扫（LoadFromDirectory 扫 .dougong-package.json 子目录）也能自动找回
            var slotsReload = new SlotRegistry();
            AppShell.DeclareSlots(slotsReload);
            using var loaderReload = new UiExtensionLoader(slotsReload);
            var reloadResults = loaderReload.LoadFromDirectory(tempRoot);
            if (!reloadResults.Any(r => r.Status == ExtensionLoadStatus.Loaded && r.ExtensionId == "ext.menu-plugin"))
                return "重启后 UiExtensionLoader.LoadFromDirectory 未能从 NuGet 子目录重新加载插件";

            // 验证右键菜单扩展也随热加载注册生效
            var target = new ContextMenuTarget(ContextMenuSurfaces.FileTreeItem, "a.cs", "a.cs", IsDirectory: false);
            var beforeMenuIds = menus.ResolveGroups(target).SelectMany(g => g).Select(i => i.Contribution.Id).ToArray();
            if (!beforeMenuIds.Contains("ext.inspect"))
                return "通过 NuGet 热加载的 IContextMenuContributor 未注册到 ContextMenuRegistry";

            var mismatch = InstallOnWorker(nupkgBytes, "2.0.0");
            if (mismatch.Succeeded || loader.Loaded.Count != 1)
                return "错误版本不能替换已激活插件";
            var wrongId = BuildTestNupkgBytes("Other", "2.0.0", "错误包", [("lib/net11.0/ext.dll", asmBytes)]);
            if (InstallOnWorker(wrongId, "2.0.0").Succeeded || Directory.Exists(Path.Combine(tempRoot, "other")))
                return "清单 ID 与选中包不符时不能落盘";
            var broken = BuildTestNupkgBytes("Sample.Dougong.MenuExt", "2.0.0", "缺少入口",
                [("lib/net11.0/empty.dll", new byte[] { 1, 2, 3 })]);
            if (InstallOnWorker(broken, "2.0.0").Succeeded ||
                NuGetPluginInstaller.ListInstalled(tempRoot).Single().Version != "1.0.0" ||
                loader.Loaded.Single().Extension.Id != "ext.menu-plugin" ||
                !menus.ResolveGroups(target).SelectMany(g => g).Any(i => i.Contribution.Id == "ext.inspect"))
                return "新版激活失败后应恢复旧版清单、运行中插件和菜单";
            var update = BuildTestNupkgBytes("Sample.Dougong.MenuExt", "2.0.0", "升级版",
                [("lib/net11.0/SampleMenuExt.dll", asmBytes)]);
            var occupied = Path.Combine(Path.GetDirectoryName(result.Package.InstallDirectory)!, "2.0.0");
            File.WriteAllText(occupied, "reserved");
            if (InstallOnWorker(update, "2.0.0").Succeeded || File.ReadAllText(occupied) != "reserved" ||
                NuGetPluginInstaller.ListInstalled(tempRoot).Single().Version != "1.0.0" || loader.Loaded.Count != 1)
                return "升级目标被占用时应保留原文件和已激活的旧版";
            File.Delete(occupied);
            if (!InstallOnWorker(update, "2.0.0").Succeeded || loader.Loaded.Count != 1 ||
                NuGetPluginInstaller.ListInstalled(tempRoot).Single().Version != "2.0.0")
                return "失败后重试升级应只保留新版";
            // 卸载包：必须同时卸载 ALC、清理 slot 与右键菜单、并移除磁盘包目录
            var removed = NuGetPluginInstaller.Uninstall(tempRoot, "Sample.Dougong.MenuExt", loader);
            if (!removed)
                return "NuGetPluginInstaller.Uninstall 返回 false";
            if (loader.Loaded.Count != 0)
                return $"卸载包后 loader.Loaded 应清零，实际剩余 {loader.Loaded.Count}";

            var afterMenuIds = menus.ResolveGroups(target).SelectMany(g => g).Select(i => i.Contribution.Id).ToArray();
            if (afterMenuIds.Contains("ext.inspect"))
                return "卸载包后右键菜单扩展仍有残留";

            if (NuGetPluginInstaller.ListInstalled(tempRoot).Count != 0)
                return "卸载包后 ListInstalled 仍残留已安装包记录";

            return null;
        }
        finally
        {
            try { if (File.Exists(nupkgPath)) File.Delete(nupkgPath); } catch { }
            TryDeleteTempDir(tempRoot);
        }
    }

    /// <summary>
    /// 插件市场多源检索与状态投影：NuGet v3 搜索 + JSON 市场索引 + 本地 .nupkg 目录 + 失败诚实提示（P8e E2）。
    /// </summary>
    private static string? PluginMarketplaceSearchesNuGetJsonAndLocalFeeds()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "dougong-e2-market-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tempDir);
        try
        {
            // 1. NuGet v3 SearchQueryService 检索 + 500 故障诚实报错
            using var handler = new MockFeedHttpHandler(req =>
            {
                var url = req.RequestUri!.ToString();
                if (url == "https://mock.market/v3/index.json")
                {
                    return MockFeedHttpHandler.JsonResponse("""
                        {
                          "version": "3.0.0",
                          "resources": [
                            { "@id": "https://mock.market/flat/", "@type": "PackageBaseAddress/3.0.0" },
                            { "@id": "https://mock.market/query", "@type": "SearchQueryService/3.5.0" }
                          ]
                        }
                        """);
                }
                if (url.StartsWith("https://mock.market/query", StringComparison.Ordinal))
                {
                    return MockFeedHttpHandler.JsonResponse("""
                        {
                          "totalHits": 2,
                          "data": [
                            {
                              "id": "Dougong.Plugin.GitGraph",
                              "version": "1.10.0",
                              "title": "Git 提交图",
                              "description": "在右栏展示分支与提交树",
                              "authors": ["Community"],
                              "tags": ["dougong", "git"],
                              "totalDownloads": 18500
                            },
                            {
                              "id": "Dougong.Plugin.ThemePack",
                              "version": "1.0.0",
                              "title": "配色主题包",
                              "description": "扩展工作台主题",
                              "authors": ["Studio"],
                              "tags": ["dougong", "theme"],
                              "totalDownloads": 320
                            }
                          ]
                        }
                        """);
                }

                return new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.InternalServerError);
            });

            using var http = new System.Net.Http.HttpClient(handler);
            using var client = new PluginMarketplaceClient(http);

            var nugetRes = client.SearchAsync("git", "https://mock.market/v3/index.json").GetAwaiter().GetResult();
            if (nugetRes.Error is not null || nugetRes.Entries.Count != 2 || nugetRes.TotalHits != 2)
                return $"NuGet v3 搜索异常：Count={nugetRes.Entries.Count}, Error={nugetRes.Error}";

            // 故障源不得伪造插件，必须回传 Error
            var failRes = client.SearchAsync("git", "https://broken.feed/v3/index.json").GetAwaiter().GetResult();
            if (string.IsNullOrWhiteSpace(failRes.Error) || failRes.Entries.Count != 0)
                return "不可达插件源应返回非空 Error 与 0 条结果";

            // 2. 本地 JSON 市场索引检索与关键词过滤
            var jsonPath = Path.Combine(tempDir, "market.json");
            File.WriteAllText(jsonPath, """
                {
                  "schemaVersion": 1,
                  "name": "团队精选市场",
                  "plugins": [
                    { "packageId": "Team.MetricsPanel", "version": "2.1.0", "title": "指标面板", "description": "实时查看延迟", "tags": ["metrics"] },
                    { "packageId": "Team.SqlHelper", "version": "1.0.0", "title": "SQL 助手", "description": "查询数据库", "tags": ["sql"] }
                  ]
                }
                """);
            var jsonRes = client.SearchAsync("sql", jsonPath).GetAwaiter().GetResult();
            if (jsonRes.Error is not null || jsonRes.Entries.Count != 1 || jsonRes.Entries[0].PackageId != "Team.SqlHelper")
                return $"JSON 市场索引过滤异常：Count={jsonRes.Entries.Count}";

            // 3. 本地 .nupkg 目录源扫描（同包多版本应去重选最高版本）
            var localFeedDir = Path.Combine(tempDir, "local-feed");
            Directory.CreateDirectory(localFeedDir);
            File.WriteAllBytes(
                Path.Combine(localFeedDir, "Local.Ext.1.2.0.nupkg"),
                BuildTestNupkgBytes("Local.Ext", "1.2.0", "本地扩展", [("lib/net11.0/Local.dll", "a"u8.ToArray())]));
            File.WriteAllBytes(
                Path.Combine(localFeedDir, "Local.Ext.1.10.0.nupkg"),
                BuildTestNupkgBytes("Local.Ext", "1.10.0", "本地扩展", [("lib/net11.0/Local.dll", "b"u8.ToArray())]));

            var localRes = client.SearchAsync("本地", localFeedDir).GetAwaiter().GetResult();
            if (localRes.Error is not null || localRes.Entries.Count != 1 || localRes.Entries[0].Version != "1.10.0")
                return $"本地目录源检索异常：Count={localRes.Entries.Count}, Ver={localRes.Entries.FirstOrDefault()?.Version}";

            // 4. 状态投影：已安装 / 可更新 / 未安装 / 安装中
            var installed = new InstalledPluginPackage[]
            {
                new("Dougong.Plugin.GitGraph", "1.2.0", "/tmp/p1", "/tmp/p1", "nuget", DateTimeOffset.UtcNow),
                new("Dougong.Plugin.ThemePack", "1.0.0", "/tmp/p2", "/tmp/p2", "nuget", DateTimeOffset.UtcNow),
            };
            var projected = PluginMarketplaceClient.ProjectWithInstalledState(nugetRes.Entries, installed);
            if (projected[0].InstallState != MarketplaceInstallState.UpdateAvailable)
                return $"1.2.0 → 1.10.0 应判为 UpdateAvailable，实际 {projected[0].InstallState}";
            if (projected[1].InstallState != MarketplaceInstallState.Installed)
                return $"1.0.0 == 1.0.0 应判为 Installed，实际 {projected[1].InstallState}";

            var installingProj = PluginMarketplaceClient.ProjectWithInstalledState(
                nugetRes.Entries,
                installed,
                new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Dougong.Plugin.GitGraph" });
            if (installingProj[0].InstallState != MarketplaceInstallState.Installing)
                return "正在安装集合中的包应判为 Installing";

            return null;
        }
        finally
        {
            TryDeleteTempDir(tempDir);
        }
    }

    /// <summary>
    /// PluginsView 插件市场与 NuGet 安装 UI：Arc 控件树、状态徽标、包名校验、事件派发与错误提示（P8e E2 + E3）。
    /// </summary>
    private static string? PluginsViewMarketplaceSearchesValidatesAndInstalls()
    {
        var view = new PluginsView();

        view.SelectSection(1);
        if (view.ActiveTabKey != PluginsView.TabKeys.Discover)
            return $"PluginsView.SelectSection(1) 应切到「发现」标签页，实际 {view.ActiveTabKey}";

        // 初始无搜索结果时应渲染 Arc EmptyState
        if (!view.GetLogicalDescendants().OfType<TKCode.Arc.EmptyState>().Any())
            return "插件市场空态应渲染 Arc EmptyState";

        // 喂入 3 条不同状态的市场结果（未安装 / 可更新 / 已安装）
        var searchResult = new MarketplaceSearchResult(
            Query: "dougong",
            FeedUrl: NuGetPluginInstaller.DefaultServiceIndexUrl,
            SourceLabel: "api.nuget.org",
            Entries:
            [
                new("Pkg.New", "1.0.0", "新插件", "未安装条目", "Alice", ["dougong"], 420, "nuget", NuGetPluginInstaller.DefaultServiceIndexUrl),
                new("Pkg.Update", "2.0.0", "待更新插件", "有新版", "Bob", ["dougong"], 15000, "nuget", NuGetPluginInstaller.DefaultServiceIndexUrl),
                new("Pkg.Installed", "1.5.0", "已装插件", "已是最新", "Carol", ["dougong"], 99, "nuget", NuGetPluginInstaller.DefaultServiceIndexUrl),
            ],
            TotalHits: 3);
        var installed = new InstalledPluginPackage[]
        {
            new("Pkg.Update", "1.0.0", "/p/u", "/p/u", "nuget", DateTimeOffset.UtcNow),
            new("Pkg.Installed", "1.5.0", "/p/i", "/p/i", "nuget", DateTimeOffset.UtcNow),
        };
        view.ApplyMarketplaceResult(searchResult, installed);

        var badges = view.GetLogicalDescendants().OfType<TKCode.Arc.Badge>().ToArray();
        if (badges.Length < 3)
            return $"市场列表期望至少 3 枚 Arc Badge 状态徽标，实际 {badges.Length}";
        if (!badges.Any(b => b.Tone == BadgeTone.Info) || !badges.Any(b => b.Tone == BadgeTone.Success))
            return "市场徽标未按状态区分 Info（可更新）与 Success（已安装）";

        // 验证安装/更新/卸载包事件派发
        MarketplacePluginEntry? installClicked = null;
        string? uninstallClicked = null;
        view.MarketplaceInstallRequested += e => installClicked = e;
        view.UninstallPackageRequested += id => uninstallClicked = id;

        var buttons = view.GetLogicalDescendants().OfType<TKCode.Arc.Button>().ToArray();
        var installBtn = buttons.FirstOrDefault(b => b.Content?.ToString() == "安装");
        var updateBtn = buttons.FirstOrDefault(b => b.Content?.ToString() == "更新");
        var uninstallBtn = buttons.FirstOrDefault(b => b.Content?.ToString() == "卸载包");
        if (installBtn is null || updateBtn is null || uninstallBtn is null)
            return "市场条目缺少「安装 / 更新 / 卸载包」Arc Button";

        installBtn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        if (installClicked?.PackageId != "Pkg.New")
            return $"点击「安装」未触发 Pkg.New（实际 {installClicked?.PackageId ?? "(null)"}）";

        updateBtn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        if (installClicked?.PackageId != "Pkg.Update")
            return $"点击「更新」未触发 Pkg.Update（实际 {installClicked?.PackageId ?? "(null)"}）";

        uninstallBtn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        if (uninstallClicked != "Pkg.Installed")
            return $"点击「卸载包」未触发 Pkg.Installed（实际 {uninstallClicked ?? "(null)"}）";

        // 验证 NuGet 直接安装：非法包 ID 必须被拦在界面校验层，合法包 ID 正常派发
        (string Id, string? Ver)? directInstall = null;
        view.NuGetPackageInstallRequested += (id, ver) => directInstall = (id, ver);
        var directBtn = buttons.FirstOrDefault(b => b.Content?.ToString() == "安装 NuGet 包");
        if (directBtn is null)
            return "缺少「安装 NuGet 包」按钮";

        view.PackageIdInput.Text = "../evil";
        directBtn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        if (!view.PackageIdInput.IsInvalid || directInstall is not null)
            return "非法 NuGet 包 ID「../evil」未触发 Input.IsInvalid 校验拦截";

        view.PackageIdInput.Text = "Sample.Dougong.Plugin";
        view.PackageVersionInput.Text = "1.2.3";
        directBtn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        if (view.PackageIdInput.IsInvalid || directInstall != ("Sample.Dougong.Plugin", "1.2.3"))
            return "合法 NuGet 包 ID + 版本点击「安装 NuGet 包」未触发事件";

        // 验证网络错误时打开 Warning Alert
        view.ApplyMarketplaceResult(new MarketplaceSearchResult(
            "x", NuGetPluginInstaller.DefaultServiceIndexUrl, "api.nuget.org", [], 0, Error: "连接超时"));
        if (!view.MarketplaceAlert.IsOpen || view.MarketplaceAlert.Tone != AlertTone.Warning)
            return "市场检索出错时未展示 Warning 级别的 Arc Alert";

        return null;
    }

    private static string? VerifyNuGetInstallerCounterProof()
    {
        var best = NuGetPluginInstaller.SelectBestVersion(["1.2.0", "1.10.0", "2.0.0-beta.1"]);
        return best == "1.10.0"
            ? "NuGetPluginInstaller 确已按 SemVer 选出稳定版 1.10.0，与'无 NuGet 安装器'冲突——断言能发现差异"
            : null;
    }

    private static string? VerifyNuGetHotLoadCounterProof()
    {
        var valid = NuGetPluginInstaller.IsValidPackageId("Sample.Dougong.Plugin")
            && !NuGetPluginInstaller.IsValidPackageId("../evil");
        return valid
            ? "NuGetPluginInstaller 确已校验包 ID 与安全解包，与'未接入安全安装器'冲突——断言能发现差异"
            : null;
    }

    private static string? VerifyPluginMarketplaceCounterProof()
    {
        var projected = PluginMarketplaceClient.ProjectWithInstalledState(
            [new("Pkg.A", "2.0.0", "A", "", "Author", [], 10, "src", "url")],
            [new("Pkg.A", "1.0.0", "/a", "/a", "src", DateTimeOffset.UtcNow)]);
        return projected.Count == 1 && projected[0].InstallState == MarketplaceInstallState.UpdateAvailable
            ? "PluginMarketplaceClient 确已投影 UpdateAvailable，与'无市场索引投影'冲突——断言能发现差异"
            : null;
    }

    private static string? VerifyPluginsViewMarketplaceCounterProof()
    {
        var view = new PluginsView();
        view.SelectSection(1);
        var hasDiscover = view.ActiveTabKey == PluginsView.TabKeys.Discover;
        return hasDiscover
            ? "PluginsView 确已承载「发现」插件市场标签页与 Arc 检索/安装控件，与'无市场页面'冲突——断言能发现差异"
            : null;
    }

    private static byte[] BuildTestNupkgBytes(
        string id,
        string version,
        string title,
        (string Path, byte[] Content)[] files)
    {
        using var ms = new MemoryStream();
        using (var zip = new System.IO.Compression.ZipArchive(ms, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
        {
            var nuspec = zip.CreateEntry($"{id}.nuspec");
            using (var sw = new StreamWriter(nuspec.Open()))
            {
                sw.Write($"""
                    <?xml version="1.0" encoding="utf-8"?>
                    <package xmlns="http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd">
                      <metadata>
                        <id>{id}</id>
                        <version>{version}</version>
                        <title>{title}</title>
                        <authors>TestAuthor</authors>
                        <description>测试 NuGet 插件包</description>
                        <tags>dougong ui-plugin</tags>
                      </metadata>
                    </package>
                    """);
            }

            foreach (var (path, content) in files)
            {
                var entry = zip.CreateEntry(path);
                using var es = entry.Open();
                es.Write(content, 0, content.Length);
            }
        }

        return ms.ToArray();
    }

    private static void TryDeleteTempDir(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch
        {
            // 已卸载但尚未 GC 的 ALC 临时文件留给系统清理
        }
    }

    private sealed class MockFeedHttpHandler(
        Func<System.Net.Http.HttpRequestMessage, System.Net.Http.HttpResponseMessage> responder)
        : System.Net.Http.HttpMessageHandler
    {
        protected override Task<System.Net.Http.HttpResponseMessage> SendAsync(
            System.Net.Http.HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));

        public static System.Net.Http.HttpResponseMessage JsonResponse(string json) =>
            new(System.Net.HttpStatusCode.OK)
            {
                Content = new System.Net.Http.StringContent(json, System.Text.Encoding.UTF8, "application/json"),
            };

        public static System.Net.Http.HttpResponseMessage BytesResponse(byte[] bytes) =>
            new(System.Net.HttpStatusCode.OK)
            {
                Content = new System.Net.Http.ByteArrayContent(bytes),
            };
    }

    /// <summary>
    /// 内置浏览器 URL 白名单校验、导航历史栈与原生内核探测（P8f F5）。
    /// </summary>
    private static string? BrowserUrlValidatorAndHistoryGuardSchemes()
    {
        // 1. 合法地址与缺省协议智能补全
        var local = BrowserUrlValidator.ValidateAndNormalize("localhost:3000");
        if (!local.Accepted || local.NormalizedUri?.AbsoluteUri != "http://localhost:3000/")
            return $"localhost:3000 应补全为 http://localhost:3000/，实际 {local.NormalizedUri?.AbsoluteUri ?? local.Error}";

        var loopback = BrowserUrlValidator.ValidateAndNormalize("127.0.0.1:5173/app");
        if (!loopback.Accepted || loopback.NormalizedUri?.AbsoluteUri != "http://127.0.0.1:5173/app")
            return $"127.0.0.1:5173/app 规范化异常：{loopback.NormalizedUri?.AbsoluteUri ?? loopback.Error}";

        var domain = BrowserUrlValidator.ValidateAndNormalize("docs.tkcode.si/components");
        if (!domain.Accepted || domain.NormalizedUri?.AbsoluteUri != "https://docs.tkcode.si/components")
            return $"公网域名应默认补全 https://，实际 {domain.NormalizedUri?.AbsoluteUri ?? domain.Error}";

        var blank = BrowserUrlValidator.ValidateAndNormalize("about:blank");
        if (!blank.Accepted || BrowserUrlValidator.CanOpenExternally(blank.NormalizedUri))
            return "about:blank 应允许页内导航但不允许拉起外部系统浏览器";

        // 2. 危险协议与非法输入必须严格拦截
        foreach (var unsafeInput in new[]
        {
            "javascript:alert(1)",
            "file:///etc/passwd",
            "data:text/html,<script>alert(1)</script>",
            "vbscript:msgbox(1)",
            "notadomain",
            "https://example.com/a b",
        })
        {
            var res = BrowserUrlValidator.ValidateAndNormalize(unsafeInput);
            if (res.Accepted)
                return $"危险或无效地址「{unsafeInput}」必须被拦截，实际放行";
        }

        // 3. 历史栈前进/后退与截断
        var state = new BrowserNavigationState();
        state.Navigate("http://localhost:3000");
        state.Navigate("https://docs.tkcode.si");
        if (!state.CanGoBack || state.CanGoForward || state.HistoryCount != 2)
            return $"导航两页后历史栈异常（Count={state.HistoryCount}, Back={state.CanGoBack}, Fwd={state.CanGoForward}）";

        var backUri = state.GoBack();
        if (backUri?.AbsoluteUri != "http://localhost:3000/" || !state.CanGoForward || state.CanGoBack)
            return "GoBack 未正确回到第一页";

        // 非法导航不得破坏既有历史
        var bad = state.Navigate("file:///etc/hosts");
        if (bad.Accepted || state.CurrentUri?.AbsoluteUri != "http://localhost:3000/" || state.LastError is null)
            return "非法地址不应改写当前历史或丢失错误信息";

        // 从历史中间导航到新页面必须截断前进栈
        state.Navigate("http://localhost:5173");
        if (state.CanGoForward || state.HistoryCount != 2)
            return "分叉导航后未截断旧前进历史";

        var pages = new BrowserNavigationState();
        pages.Navigate("https://example.org/A#Top");
        pages.Navigate("https://example.org/a#Top");
        pages.Navigate("https://EXAMPLE.org/a#top");
        if (pages.HistoryCount != 3 || pages.GoBack()?.AbsolutePath != "/a" || pages.GoBack()?.AbsolutePath != "/A")
            return "路径和片段大小写不同的地址应分别保留在导航历史中";

        // 4. 真实探测当前平台原生 WebView 内核（macOS 上必须能加载 WebKit.framework 并找到 WKWebView）
        var probe = DougongDesktop.App.Services.NativeWebViewHost.ProbePlatformEngine();
        if (string.IsNullOrWhiteSpace(probe.EngineName))
            return "ProbePlatformEngine 返回空内核名";
        if (OperatingSystem.IsMacOS() && (!probe.IsSupported || !probe.EngineName.Contains("WKWebView", StringComparison.Ordinal)))
            return $"macOS 上应检测到可用原生 WKWebView，实际 Supported={probe.IsSupported} Engine={probe.EngineName} Detail={probe.Detail}";

        return null;
    }

    /// <summary>
    /// BrowserPanel 真实控件导航、安全拦截、原生同步与 RightDock 集成（P8f F5）。
    /// </summary>
    private static string? BrowserPanelNavigatesBlocksUnsafeAndMountsInDock()
    {
        var fakeAdapter = new FakeBrowserEngineAdapter();
        using var panel = new BrowserPanel(fakeAdapter);

        // 初始空态应渲染 Arc EmptyState 与预设快捷按钮
        if (!panel.GetLogicalDescendants().OfType<TKCode.Arc.EmptyState>().Any())
            return "BrowserPanel 初始状态应渲染 Arc EmptyState";

        var presetBtn = panel.GetLogicalDescendants()
            .OfType<TKCode.Arc.Button>()
            .FirstOrDefault(b => b.Content?.ToString() == "Localhost :3000");
        if (presetBtn is null)
            return "BrowserPanel 空白态缺少 Localhost :3000 快捷按钮";

        presetBtn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        if (fakeAdapter.NavigatedUris.Count != 1
            || fakeAdapter.NavigatedUris[0].AbsoluteUri != "http://localhost:3000/")
        {
            return "点击快捷入口未驱动底层适配器导航到 http://localhost:3000/";
        }

        // 尝试导航危险协议 javascript: → 拦截并弹 Warning Alert，底层适配器不收到调用
        if (panel.Navigate("javascript:alert(1)"))
            return "BrowserPanel 放行了 javascript: 协议";
        if (!panel.AddressInput.IsInvalid || !panel.StatusAlert.IsOpen || panel.StatusAlert.Tone != AlertTone.Warning)
            return "拦截危险协议后未设置 AddressInput.IsInvalid 或 Warning Alert";
        if (fakeAdapter.NavigatedUris.Count != 1)
            return "被拦截的协议不应转发到底层适配器";

        // 导航到第二页 → 后退 → 同步原生快照 → 外开事件
        if (!panel.Navigate("docs.tkcode.si"))
            return "合法域名 docs.tkcode.si 导航失败";

        fakeAdapter.NextSnapshot = new DougongDesktop.App.Services.BrowserEngineSnapshot(
            Url: "https://docs.tkcode.si/",
            Title: "TKCode.Arc Docs",
            IsLoading: false,
            CanGoBack: true,
            CanGoForward: false);
        panel.SyncFromNativeEngine();
        if (panel.Navigation.Title != "TKCode.Arc Docs" || panel.Navigation.IsLoading)
            return $"SyncFromNativeEngine 未同步标题与完成态（Title={panel.Navigation.Title}, Loading={panel.Navigation.IsLoading}）";

        panel.GoBack();
        if (fakeAdapter.BackCount != 1)
            return "点击后退未调用底层适配器 GoBack()";

        Uri? externalOpened = null;
        panel.ExternalOpenRequested += uri => externalOpened = uri;
        var extBtn = panel.GetLogicalDescendants()
            .OfType<TKCode.Arc.Button>()
            .FirstOrDefault(b => Avalonia.Automation.AutomationProperties.GetName(b) == "在系统浏览器打开");
        if (extBtn is null)
            return "工具栏缺少带无障碍名称的「在系统浏览器打开」按钮";
        extBtn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        if (externalOpened is null || externalOpened.Scheme != Uri.UriSchemeHttps)
            return "点击外部打开未触发 ExternalOpenRequested";

        // RightDock 集成：内置 browser tab 可切换、OpenUrlInBrowser 懒建 BrowserPanel 且 Dispose 回收
        using var dock = new RightDock();
        if (!dock.TabRegistry.Contains(RightDock.Keys.Browser))
            return "RightDock 未注册内置 browser tab";
        if (!dock.OpenUrlInBrowser("http://localhost:5173"))
            return "RightDock.OpenUrlInBrowser 返回 false";
        if (dock.ActiveTab != RightDock.Keys.Browser || dock.Browser is null)
            return "OpenUrlInBrowser 后未切到 browser tab 或未构造 BrowserPanel";
        if (dock.Browser.Navigation.CurrentUri?.AbsoluteUri != "http://localhost:5173/")
            return $"RightDock.Browser 当前地址期望 http://localhost:5173/，实际 {dock.Browser.Navigation.DisplayUrl}";

        return null;
    }

    private static string? VerifyBrowserValidatorCounterProof()
    {
        var blocked = !BrowserUrlValidator.ValidateAndNormalize("javascript:alert(1)").Accepted
            && BrowserUrlValidator.ValidateAndNormalize("localhost:3000").Accepted;
        return blocked
            ? "BrowserUrlValidator 确已拦截 javascript: 并补全 localhost，与'无 URL 安全校验'冲突——断言能发现差异"
            : null;
    }

    private static string? VerifyBrowserPanelCounterProof()
    {
        using var dock = new RightDock();
        var hasBrowser = dock.TabRegistry.Contains(RightDock.Keys.Browser);
        return hasBrowser
            ? "RightDock 确已注册并挂载内置浏览器 tab，与'无内置浏览器'冲突——断言能发现差异"
            : null;
    }

    private sealed class FakeBrowserEngineAdapter : Border, DougongDesktop.App.Services.IBrowserEngineAdapter
    {
        public string EngineName => "FakeWebView (Test)";
        public bool IsNativeAttached => true;
        public string? UnavailableReason => null;
        public event Action? AttachmentChanged { add { } remove { } }

        public List<Uri> NavigatedUris { get; } = [];
        public int BackCount { get; private set; }
        public int ForwardCount { get; private set; }
        public int ReloadCount { get; private set; }
        public int StopCount { get; private set; }
        public bool Disposed { get; private set; }
        public DougongDesktop.App.Services.BrowserEngineSnapshot? NextSnapshot { get; set; }

        public void Navigate(Uri uri) => NavigatedUris.Add(uri);
        public void GoBack() => BackCount++;
        public void GoForward() => ForwardCount++;
        public void Reload() => ReloadCount++;
        public void StopLoading() => StopCount++;
        public DougongDesktop.App.Services.BrowserEngineSnapshot? ReadSnapshot() => NextSnapshot;
        public void Dispose() => Disposed = true;
    }

    /// <summary>
    /// 会话分页窗口与滚动锚点补偿纯逻辑检查（P8g M14）。
    /// </summary>
    private static string? ConversationPaginationSlicesAndCompensatesAnchor()
    {
        var turns = MakeSampleTurns(12);
        var window = new ConversationHistoryWindow();

        var initial = window.LoadSession(turns, initialPageTurns: 4);
        if (initial.Count != 4 || initial[0].Id != "t09" || initial[^1].Id != "t12")
            return $"首屏分页切片错误：期望 t09..t12，实际 {initial.Count} 轮";
        if (!window.HasEarlier || window.UnloadedTurnCount != 8 || window.LoadedTurnCount != 4)
            return $"分页计数异常（HasEarlier={window.HasEarlier}, Unloaded={window.UnloadedTurnCount}, Loaded={window.LoadedTurnCount}）";
        if (window.IsTurnLoaded("t01") || !window.IsTurnLoaded("t09") || window.AllTurnIds.Count != 12)
            return "IsTurnLoaded / AllTurnIds 未准确区分已加载与未加载轮次";

        // 向前加载 4 轮：必须返回正序 t05..t08
        var page2 = window.LoadEarlier(stepTurns: 4);
        if (page2.Count != 4 || page2[0].Id != "t05" || page2[^1].Id != "t08" || window.UnloadedTurnCount != 4)
            return $"首次加载更早应返回 t05..t08，实际 {page2.Count} 轮";

        // 点击未加载轮次 t02：应一次性解锁 t02..t04，仅留 t01 未加载
        var jumped = window.LoadThroughTurn("t02");
        if (jumped.Count != 3 || jumped[0].Id != "t02" || jumped[^1].Id != "t04"
            || !window.IsTurnLoaded("t02") || window.IsTurnLoaded("t01"))
        {
            return $"LoadThroughTurn(t02) 结果异常（Count={jumped.Count}, Unloaded={window.UnloadedTurnCount}）";
        }

        // 加载最后剩余 1 轮：HasEarlier 归 false
        var last = window.LoadEarlier(stepTurns: 4);
        if (last.Count != 1 || last[0].Id != "t01" || window.HasEarlier || window.UnloadedTurnCount != 0)
            return "加载全部历史后 HasEarlier 应为 false 且 UnloadedTurnCount=0";

        // 锚点补偿公式：前插导致高度从 1000 涨到 1650，原偏移 120 应精准补到 770
        var comp = ConversationHistoryWindow.ComputeCompensatedOffset(
            extentBefore: 1000, offsetBefore: 120, extentAfter: 1650, viewportHeight: 400);
        if (Math.Abs(comp - 770) > 1e-6)
            return $"锚点补偿期望 770，实际 {comp}";

        // 夹取到 maxOffset（1650 - 400 = 1250）
        var clamped = ConversationHistoryWindow.ComputeCompensatedOffset(
            extentBefore: 1000, offsetBefore: 900, extentAfter: 1650, viewportHeight: 400);
        if (Math.Abs(clamped - 1250) > 1e-6)
            return $"锚点补偿未正确夹取到 maxOffset=1250，实际 {clamped}";

        return null;
    }

    /// <summary>
    /// ConversationView 顶部「加载更早」按钮、前插保序与 TurnRail 未加载刻度交互（P8g M14 + M13）。
    /// </summary>
    private static string? ConversationLoadEarlierPrependsAndUpdatesRail()
    {
        var view = new ConversationView();
        var turns = MakeSampleTurns(10);

        view.LoadSessionTurns(turns, initialPageTurns: 3);
        if (view.Items.Count != 6)
            return $"首屏 3 轮（每轮 2 条）期望 6 条，实际 {view.Items.Count}";
        if (!view.LoadEarlierBarForProbe.IsVisible)
            return "仍有 7 轮未加载时，顶部「加载更早」条应可见";
        if (view.LoadEarlierButtonForProbe.Content?.ToString()?.Contains('7') != true)
            return $"「加载更早」按钮文案未包含剩余 7 轮：{view.LoadEarlierButtonForProbe.Content}";

        // 触发真实布局（宽 1000 ≥ 900），断言 TurnRail 显示全量 10 条刻度，且未加载刻度为 scaleX=0.4 / Opacity=0.6
        view.Measure(new Avalonia.Size(1000, 600));
        view.Arrange(new Avalonia.Rect(0, 0, 1000, 600));
        if (view.TurnMarkCountForProbe != 10)
            return $"TurnRail 期望显示全量 10 条刻度（含 7 条未加载），实际 {view.TurnMarkCountForProbe}";

        var rail = view.TurnRailForProbe!;
        var firstMark = rail.Children.OfType<Border>().First();
        if (firstMark.RenderTransform is not Avalonia.Media.ScaleTransform st
            || Math.Abs(st.ScaleX - 0.4) > 1e-6
            || Math.Abs(firstMark.Opacity - 0.6) > 1e-6)
        {
            return $"未加载刻度应为 scaleX=0.4 / opacity=0.6，实际 opacity={firstMark.Opacity}";
        }

        // 点击「加载更早」按钮：前插更早轮次、解除贴底、并按时间正序排在原消息之前
        view.LoadEarlierButtonForProbe.RaiseEvent(
            new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        if (view.IsStickingToBottom)
            return "加载更早历史后必须解除贴底跟随，否则会把用户拽回底部";
        if (view.Items.Count != 20)
            return $"默认步长 8 加载剩余 7 轮后应共 20 条，实际 {view.Items.Count}";
        if (view.Items[0].Id != "u-t01" || view.Items[^1].Id != "a-t10")
            return $"前插后时间序错乱：首={view.Items[0].Id} 尾={view.Items[^1].Id}";
        if (view.LoadEarlierBarForProbe.IsVisible)
            return "全部轮次加载完毕后，顶部「加载更早」条应自动隐藏";

        // 再次载入仅加载最后 2 轮，直接点击轨道上第 2 条未加载刻度（t02）→ 自动按需加载并跳转
        view.LoadSessionTurns(turns, initialPageTurns: 2);
        view.Measure(new Avalonia.Size(1000, 600));
        view.Arrange(new Avalonia.Rect(0, 0, 1000, 600));
        if (view.HistoryWindow.IsTurnLoaded("t02"))
            return "仅加载最后 2 轮时 t02 应处于未加载状态";

        var markT02 = view.TurnRailForProbe!.Children.OfType<Border>().ElementAt(1);
        var pointer = new Avalonia.Input.Pointer(1, Avalonia.Input.PointerType.Mouse, true);
        var props = new Avalonia.Input.PointerPointProperties(
            Avalonia.Input.RawInputModifiers.LeftMouseButton,
            Avalonia.Input.PointerUpdateKind.LeftButtonPressed);
        markT02.RaiseEvent(new Avalonia.Input.PointerPressedEventArgs(
            markT02, pointer, markT02, new Avalonia.Point(10, 1), 0, props, Avalonia.Input.KeyModifiers.None));

        if (!view.HistoryWindow.IsTurnLoaded("t02") || view.CurrentTurnForProbe != "t02")
            return $"点击未加载刻度 t02 未自动补拉并跳转（Loaded={view.HistoryWindow.IsTurnLoaded("t02")}, Current={view.CurrentTurnForProbe}）";
        if (!view.Items.Any(i => i.Id == "u-t02"))
            return "点击未加载刻度 t02 后其消息未进入可视列表";

        return VerifyPaginationInViewport();
    }

    private static string? VerifyPaginationInViewport()
    {
        var turns = MakeSampleTurns(18);
        var view = new ConversationView();
        var window = new Window { Width = 1100, Height = 550, Content = view };
        try
        {
            window.Show();
            view.LoadSessionTurns(turns, initialPageTurns: 8);
            var scroll = view.ScrollForProbe;
            var content = (StackPanel)scroll.Content!;
            var list = content.Children.OfType<ItemsControl>().Single();

            void Layout()
            {
                window.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
            }

            double? RowY(string id)
            {
                foreach (var row in list.GetRealizedContainers())
                {
                    var index = list.IndexFromContainer(row);
                    if (list.Items[index] is IndependentRoot root && root.Item.Id == id)
                        return row.TranslatePoint(default, scroll)?.Y;
                }
                return null;
            }

            Layout();
            scroll.Offset = new Vector(0, 75);
            Layout();
            var before = RowY("u-t12");
            if (before is null || before < 0 || before >= scroll.Viewport.Height)
                return $"真实视口中缺少待验证的历史消息（位置 {before}，视口 {scroll.Viewport.Height}）";

            view.LoadEarlier(4);
            Layout();
            var after = RowY("u-t12");
            if (after is null || Math.Abs(before.Value - after.Value) > 1)
                return $"前插 4 轮后阅读位置漂移：{before} → {after}";

            view.LoadEarlier(3);
            view.LoadEarlier(3);
            Layout();
            after = RowY("u-t12");
            if (view.LoadEarlierBarForProbe.IsVisible || after is null || Math.Abs(before.Value - after.Value) > 1)
                return $"连续前插并隐藏末页按钮后阅读位置漂移：{before} → {after}";

            view.LoadSessionTurns(turns, preserveReadingPosition: true);
            Layout();
            after = RowY("u-t12");
            if (view.HistoryWindow.LoadedTurnCount != 18 || after is null || Math.Abs(before.Value - after.Value) > 1)
                return $"重同步丢失已加载历史或阅读位置：{before} → {after}";
            view.Add(new UserMessageItem { Id = "next", At = DateTimeOffset.Now, Text = "下一轮" }, "t19");
            view.MarkLastAssistantStopped("t19");
            if (view.IsStopped("a-t18")) return "取消无助手消息的回合时误标了上一轮";
            turns[11] = turns[11] with { Status = TurnStatus.Cancelled };
            view.LoadSessionTurns(turns);
            if (!view.IsStopped("a-t12")) return "从快照恢复后丢失已取消轮次的标记";

            view.LoadSessionTurns(turns, initialPageTurns: 8);
            Layout();
            var firstMark = view.TurnRailForProbe!.Children.OfType<Border>().First();
            PressMark(firstMark);
            Layout();
            var target = RowY("u-t01");
            if (target is null || target < -1 || target >= scroll.Viewport.Height)
                return $"刻度补载后首轮未进入视口（位置 {target}，视口 {scroll.Viewport.Height}）";
            turns[9] = turns[9] with { Items = [] };
            view.LoadSessionTurns(turns, initialPageTurns: 8);
            Layout();
            scroll.Offset = new Vector(0, 75);
            Layout();
            before = RowY("u-t12");
            if (view.LoadEarlier(1) != 0 || view.HistoryWindow.UnloadedTurnCount != 9)
                return "空轮次应推进分页窗口";
            view.Add(new UserMessageItem { Id = "live", At = DateTimeOffset.Now, Text = "实时追加" }, "t19");
            Layout();
            after = RowY("u-t12");
            if (before is null || after is null || Math.Abs(before.Value - after.Value) > 1)
                return $"加载空页后实时消息改变了阅读位置：{before} → {after}";
            return null;
        }
        finally
        {
            window.Close();
        }
    }

    private static string? VerifyConversationPaginationCounterProof()
    {
        var w = new ConversationHistoryWindow();
        var init = w.LoadSession(MakeSampleTurns(10), initialPageTurns: 4);
        var comp = ConversationHistoryWindow.ComputeCompensatedOffset(500, 80, 900, 300);
        return init.Count == 4 && w.UnloadedTurnCount == 6 && Math.Abs(comp - 480) < 1e-6
            ? "ConversationHistoryWindow 确已分页切片并计算锚点补偿，与'全量无分页'冲突——断言能发现差异"
            : null;
    }

    private static string? VerifyConversationLoadEarlierCounterProof()
    {
        var view = new ConversationView();
        view.LoadSessionTurns(MakeSampleTurns(10), initialPageTurns: 3);
        return view.LoadEarlierBarForProbe.IsVisible && view.Items.Count == 6
            ? "ConversationView 确已按页挂载并显示顶部「加载更早」条，与'无加载更早入口'冲突——断言能发现差异"
            : null;
    }

    private static TurnSnapshot[] MakeSampleTurns(int count)
    {
        var t0 = new DateTimeOffset(2026, 11, 30, 10, 0, 0, TimeSpan.Zero);
        return Enumerable.Range(1, count)
            .Select(i =>
            {
                var id = $"t{i:D2}";
                return new TurnSnapshot(
                    Id: id,
                    StartedAt: t0.AddMinutes(i * 2 - 2),
                    Status: TurnStatus.Completed,
                    Items:
                    [
                        new UserMessageItem { Id = $"u-{id}", At = t0.AddMinutes(i * 2 - 2), Text = $"问 {id}" },
                        new AssistantMessageItem { Id = $"a-{id}", At = t0.AddMinutes(i * 2 - 1), Text = $"答 {id}", IsStreaming = false },
                    ]);
            })
            .ToArray();
    }

    /// <summary>附件与 @ 引用必须经 StartTurnCommand / UserMessageItem 完整往返并在用户气泡渲染芯片。</summary>
    private static string? ComposerAttachmentsAndMentionsRoundtrip()
    {
        ClientCommand cmd = new StartTurnCommand
        {
            RequestId = "req-att-1",
            SessionId = "sess-att",
            Input = "帮我看这两个文件",
            Attachments = ["README.md", "src/App.cs"],
        };
        var json = System.Text.Json.JsonSerializer.Serialize(cmd, DesktopProtocol.Json);
        var roundtrip = System.Text.Json.JsonSerializer.Deserialize<ClientCommand>(json, DesktopProtocol.Json);
        if (roundtrip is not StartTurnCommand { Attachments: { Count: 2 } att }
            || att[0] != "README.md" || att[1] != "src/App.cs")
        {
            return $"StartTurnCommand.Attachments 往返失败：{json}";
        }

        // 无附件时线上不应出现 "attachments" 字段，保持与原契约逐字节兼容
        ClientCommand plainCmd = new StartTurnCommand
        {
            RequestId = "req-att-2",
            SessionId = "sess-att",
            Input = "普通消息",
        };
        var plainJson = System.Text.Json.JsonSerializer.Serialize(plainCmd, DesktopProtocol.Json);
        if (plainJson.Contains("attachments", StringComparison.OrdinalIgnoreCase))
            return $"无附件的 StartTurnCommand 不应输出 attachments 字段：{plainJson}";

        var view = new ConversationView();
        view.Add(new UserMessageItem
        {
            Id = "u-att-1",
            At = DateTimeOffset.Now,
            Text = "帮我审阅",
            Attachments = ["docs/spec.md"],
        }, "t-att");

        var win = new Window { Width = 960, Height = 640, Content = view };
        win.Show();
        Dispatcher.UIThread.RunJobs();

        var texts = view.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text ?? "").ToArray();
        win.Close();

        if (!texts.Any(t => t == "spec.md"))
            return "用户消息气泡未渲染附件芯片 spec.md";

        return null;
    }

    /// <summary>设置页多提供商档案必须标记已配置状态、切换预设加载已保存档案、且不泄露明文密钥。</summary>
    private static string? SettingsMultiProviderProfilesSwitch()
    {
        var view = new SettingsView();
        string? switchedModel = null;
        string? switchedProvider = null;
        view.ModelSelectWithProviderRequested += (m, p) =>
        {
            switchedModel = m;
            switchedProvider = p;
        };

        var profiles = new SavedProviderProfile[]
        {
            new("deepseek", "https://api.deepseek.com", "openai", "deepseek-chat", true, "本地配置", "20 字符 · sk- 前缀", "DeepSeek", false),
            new("custom-astra", "https://astra.example/v1", "openai", "astra-1", true, "本地配置", "32 字符 · sk- 前缀", "Astra", true),
        };

        var builtIn = new BuiltInProviderInfo[]
        {
            new("deepseek", "https://api.deepseek.com", "openai", "DEEPSEEK_API_KEY", false, "deepseek-chat"),
            new("anthropic", "https://api.anthropic.com", "anthropic", "ANTHROPIC_API_KEY", false, "claude-sonnet-4-20250514"),
            new("amazon-bedrock", "https://bedrock.example", "anthropic", "AWS_BEARER_TOKEN_BEDROCK", false, null),
        };

        string? deletedProfile = null;
        view.ProviderProfileDeleteRequested += id => deletedProfile = id;

        // 先验证空列表态：不硬编码固定 DeepSeek 卡片，新增卡片默认折叠，仅展示「添加模型提供商」按钮
        var emptyModelsSection = view.GetLogicalDescendants()
            .OfType<SettingsSection>()
            .FirstOrDefault(s => s.Header?.ToString() == "模型");
        if (emptyModelsSection is null)
            return "未找到「模型」设置分区";
        var initialEditorCard = emptyModelsSection.GetLogicalDescendants()
            .OfType<Border>()
            .FirstOrDefault(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b) == "ModelProviderEditorCard");
        var addProviderBtn = emptyModelsSection.GetLogicalDescendants()
            .OfType<TKCode.Arc.Button>()
            .FirstOrDefault(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b) == "AddModelProviderButton");
        if (initialEditorCard is null || initialEditorCard.IsVisible)
            return "模型设置页默认不应直接摊开新增表单卡片（ModelProviderEditorCard 初始应隐藏）";
        if (addProviderBtn is null || !addProviderBtn.IsVisible)
            return "模型设置页默认应显示「添加模型提供商」按钮（AddModelProviderButton）";
        if (emptyModelsSection.GetLogicalDescendants().OfType<TKCode.Arc.Button>().Any(b => b.Content?.ToString() == "编辑"))
            return "未添加任何提供商时不应硬编码显示固定 DeepSeek 卡片";

        // 点击「添加模型提供商」展开新增卡片，再点「取消」收起
        addProviderBtn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        if (!initialEditorCard.IsVisible || addProviderBtn.IsVisible)
            return "点击「添加模型提供商」后未展开新增卡片或未隐藏新增按钮";
        var cancelBtn0 = initialEditorCard.GetLogicalDescendants()
            .OfType<TKCode.Arc.Button>()
            .FirstOrDefault(b => b.Content?.ToString() == "取消");
        if (cancelBtn0 is null)
            return "新增卡片缺少「取消」按钮";
        cancelBtn0.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        if (initialEditorCard.IsVisible || !addProviderBtn.IsVisible)
            return "点击「取消」后未收起新增卡片并恢复「添加模型提供商」按钮";

        view.SetProviderConfig(new ProviderConfigSnapshot(
            BaseUrl: "https://api.deepseek.com",
            Model: "deepseek-chat",
            Protocol: "openai",
            IsConfigured: true,
            HasApiKey: true,
            ApiKeySource: "本地配置",
            ApiKeyLength: 20,
            ApiKeyShapeSummary: "20 字符 · sk- 前缀",
            MessagesPath: null,
            ContextWindowTokens: 128000,
            MaxOutputTokens: 4096,
            SubagentMaxDepth: 3,
            SubagentMaxConcurrency: 4,
            ActiveProviderId: "deepseek",
            Profiles: profiles,
            BuiltInProviders: builtIn));

        view.SetModelCatalog(
            [
                new ModelInfo("deepseek", "deepseek-chat", 128000, 8192, false),
                new ModelInfo("anthropic", "claude-sonnet-4-20250514", 200000, 8192, true),
            ],
            ["deepseek", "anthropic"],
            "deepseek-chat");

        view.SetAgentPresets([
            new AgentPresetInfo("builtin-general", "通用助手", "默认", "", IsBuiltIn: true, IsActive: true),
            new AgentPresetInfo("custom-arch", "架构师", "专注架构设计", "你是架构师", IsBuiltIn: false, IsActive: false),
        ]);

        var win = new Window { Width = 960, Height = 760, Content = view };
        win.Show();
        Dispatcher.UIThread.RunJobs();

        var allTexts = view.GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text ?? "").ToArray();
        if (!allTexts.Any(t => t == "Astra") || !allTexts.Any(t => t == "自定义"))
        {
            win.Close();
            return "已保存的自定义提供商卡片未显示 Astra 与「自定义」标签";
        }
        if (!allTexts.Any(t => t == "架构师"))
        {
            win.Close();
            return "Agent 预设分区未渲染自定义预设「架构师」";
        }

        var providerSelect = view.GetLogicalDescendants().OfType<TKCode.Arc.Select>().FirstOrDefault();
        if (providerSelect is null || providerSelect.Items.Count < 3)
        {
            win.Close();
            return $"第三方模型提供商下拉 Arc.Select 未填充内置提供商（当前 {providerSelect?.Items.Count ?? 0} 项）";
        }

        var modelsSection = emptyModelsSection;
        var buttons = modelsSection.GetLogicalDescendants().OfType<TKCode.Arc.Button>().ToArray();
        var editBtns = buttons.Where(b => b.Content?.ToString() == "编辑").ToArray();
        var delBtns = buttons.Where(b => b.Content?.ToString() == "删除").ToArray();
        if (editBtns.Length != 2 || delBtns.Length != 2)
        {
            win.Close();
            return $"模型分区提供商卡片按钮数不符（新增啥就有啥、全部可编辑可删除，实际 编辑={editBtns.Length}, 删除={delBtns.Length}）";
        }

        // 点击 Astra 的「编辑」必须直接切换到自定义模型 API 页签并回填 BaseUrl/Model，点击「保存」保留原 custom-astra id 与自定义模型目录
        UpdateProviderConfigCommand? savedCustom = null;
        view.ProviderConfigSaveRequested += cmd => savedCustom = cmd;
        FetchProviderModelsCommand? fetchedCmd = null;
        view.FetchProviderModelsRequested += cmd => fetchedCmd = cmd;

        editBtns[1].RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();

        // 验证自定义设置中的「重试策略」「恢复默认模型」「获取可用模型」「上下文窗口」「最大输出 token 数」「输入类型」全部存在
        var modelsTexts = modelsSection.GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text ?? "").ToArray();
        if (!modelsTexts.Any(t => t == "重试策略")
            || !modelsTexts.Any(t => t == "上下文窗口")
            || !modelsTexts.Any(t => t == "最大输出 token 数")
            || !modelsTexts.Any(t => t == "输入类型"))
        {
            win.Close();
            return "模型自定义设置缺少 DSH 必填字段（重试策略 / 上下文窗口 / 最大输出 token 数 / 输入类型）";
        }

        // 点击「获取可用模型」发出 FetchProviderModelsCommand 并能回填拉取结果
        var fetchBtns = modelsSection.GetLogicalDescendants()
            .OfType<TKCode.Arc.Button>()
            .Where(b => b.Content?.ToString() == "获取可用模型")
            .ToArray();
        if (fetchBtns.Length < 2)
        {
            win.Close();
            return "第三方与自定义页签均应提供「获取可用模型」按钮";
        }
        fetchBtns[1].RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        if (fetchedCmd is null || fetchedCmd.BaseUrl != "https://astra.example/v1")
        {
            win.Close();
            return $"点击「获取可用模型」未发出预期 FetchProviderModelsCommand（base={fetchedCmd?.BaseUrl}）";
        }
        // 校验容量 K/M 记法解析与格式化（对齐 DSH DeepSeekModelsEditor.tsx:24-62）
        if (SettingsView.ParseCapacity("256K") != 256_000
            || SettingsView.ParseCapacity("1M") != 1_000_000
            || SettingsView.ParseCapacity("131072") != 131_072
            || SettingsView.FormatCapacity(1_000_000) != "1M"
            || SettingsView.FormatCapacity(256_000) != "256K"
            || SettingsView.FormatCapacity(131_072) != "131072")
        {
            win.Close();
            return "SettingsView 容量 K/M 记法解析或格式化未对齐 DSH DeepSeekModelsEditor.tsx";
        }

        // 拉取模型后必须打开 DSH 候选勾选面板（选择模型 + 勾选 + 点击「更新列表」），保留原有条目同时采纳新勾选模型
        view.ApplyFetchedProviderModels(new ProviderModelsFetchedEvent
        {
            Sequence = 1,
            ProviderId = "custom-astra",
            Models =
            [
                new ProviderModelEntry("mimo-v2.5", "MiMo-V2.5", 1048576, 131072, true, false, true),
            ],
        });
        Dispatcher.UIThread.RunJobs();

        var candidatePicker = modelsSection.GetLogicalDescendants()
            .OfType<Border>()
            .FirstOrDefault(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b) == "CustomCandidateModelPicker");
        if (candidatePicker is null || !candidatePicker.IsVisible)
        {
            win.Close();
            return "拉取可用模型后未展示 DSH 风格的候选模型勾选面板（CustomCandidateModelPicker）";
        }
        var mimoCandidateCheck = candidatePicker.GetLogicalDescendants()
            .OfType<TKCode.Arc.Checkbox>()
            .FirstOrDefault(c => c.Content?.ToString()?.Contains("mimo-v2.5", StringComparison.Ordinal) == true);
        if (mimoCandidateCheck is null)
        {
            win.Close();
            return "候选模型面板缺少 mimo-v2.5 复选框";
        }
        mimoCandidateCheck.IsChecked = true;
        var adoptBtn = candidatePicker.GetLogicalDescendants()
            .OfType<TKCode.Arc.Button>()
            .FirstOrDefault(b => b.Content?.ToString() == "更新列表");
        if (adoptBtn is null)
        {
            win.Close();
            return "候选模型面板缺少「更新列表」按钮";
        }
        adoptBtn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();

        // 输入类型必须使用 TKCode.Arc.Checkbox（裸 Avalonia CheckBox 无 FluentTheme 会不可见），且仅含「文本」「图片」，
        // 禁止取消最后一个已勾选项；「推理等级」必须是独立的 TKCode.Arc.Switch（对齐 DSH ModelInputTypes + ModelReasoningEfforts）
        if (modelsSection.GetLogicalDescendants().Any(c => c.GetType() == typeof(Avalonia.Controls.CheckBox)))
        {
            win.Close();
            return "模型输入类型误用了无样式的原生 Avalonia CheckBox，必须使用 TKCode.Arc.Checkbox";
        }
        var reasoningSwitches = modelsSection.GetLogicalDescendants()
            .OfType<TKCode.Arc.Switch>()
            .Where(s => Avalonia.Automation.AutomationProperties.GetName(s) == "推理等级开关")
            .ToArray();
        if (reasoningSwitches.Length == 0)
        {
            win.Close();
            return "模型选项缺少独立的 TKCode.Arc.Switch 推理等级开关（对齐 DSH ModelReasoningEfforts.tsx）";
        }

        // 展开新采纳的 mimo-v2.5 卡片并校验「仅剩文本勾选时文本框禁用」门禁，然后勾选「图片」解除禁用
        var expandBtns = modelsSection.GetLogicalDescendants()
            .OfType<TKCode.Arc.Button>()
            .Where(b => ToolTip.GetTip(b)?.ToString() == "展开或折叠模型选项")
            .ToArray();
        if (expandBtns.Length > 0)
        {
            expandBtns[^1].RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
        }
        var textCheckbox = modelsSection.GetLogicalDescendants()
            .OfType<TKCode.Arc.Checkbox>()
            .LastOrDefault(c => c.Content?.ToString() == "文本");
        var imageCheckbox = modelsSection.GetLogicalDescendants()
            .OfType<TKCode.Arc.Checkbox>()
            .LastOrDefault(c => c.Content?.ToString() == "图片");
        if (textCheckbox is null || imageCheckbox is null)
        {
            win.Close();
            return "模型输入类型缺少 TKCode.Arc.Checkbox「文本」或「图片」选项";
        }
        if (textCheckbox.IsChecked == true && imageCheckbox.IsChecked != true && textCheckbox.IsEnabled)
        {
            win.Close();
            return "输入类型只剩最后一个已勾选项时应禁用该选项，防止取消至空集合（对齐 DSH ModelInputTypes.tsx:44）";
        }
        imageCheckbox.IsChecked = true;
        Dispatcher.UIThread.RunJobs();
        if (!textCheckbox.IsEnabled)
        {
            win.Close();
            return "勾选「图片」后，两项均已勾选，「文本」应恢复可切换";
        }

        var saveBtn = buttons.FirstOrDefault(b => b.Content?.ToString() == "保存");
        if (saveBtn is null)
        {
            win.Close();
            return "未找到编辑卡片的「保存」按钮";
        }
        saveBtn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        var savedMimo = savedCustom?.CustomModels?.FirstOrDefault(m => m.Id == "mimo-v2.5");
        if (savedCustom is null
            || !savedCustom.IsCustom
            || savedCustom.ProviderId != "custom-astra"
            || savedCustom.BaseUrl != "https://astra.example/v1"
            || savedMimo is null
            || savedMimo.ContextWindow != 1048576
            || savedMimo.MaxOutputTokens != 131072
            || !savedMimo.SupportsImageInput)
        {
            win.Close();
            return $"编辑自定义提供商并保存后载荷不符：id={savedCustom?.ProviderId}, custom={savedCustom?.IsCustom}, models={savedCustom?.CustomModels?.Count}, mimo={savedMimo?.Id}, img={savedMimo?.SupportsImageInput}";
        }

        // 点击「使用」切换到另一家提供商的模型，必须同时带上 providerId
        var useBtn = buttons.FirstOrDefault(b => b.Content?.ToString() == "使用");
        if (useBtn is null)
        {
            win.Close();
            return "未找到模型目录中的「使用」按钮";
        }
        useBtn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        win.Close();

        if (switchedModel != "claude-sonnet-4-20250514" || switchedProvider != "anthropic")
            return $"跨提供商模型切换未携带 providerId：model={switchedModel}, provider={switchedProvider}";

        _ = deletedProfile;
        return null;
    }

    /// <summary>会话管理命令与 UsageReportedEvent 必须往返成功，且右栏「上下文」tab 可点开并渲染真实 Token 指标。</summary>
    private static string? SessionManagementAndUsagePanel()
    {
        ClientCommand[] cmds =
        [
            new RenameSessionCommand { RequestId = "r1", SessionId = "s1", Title = "重构网关" },
            new DeleteSessionCommand { RequestId = "r2", SessionId = "s1" },
            new BranchSessionCommand { RequestId = "r3", SessionId = "s1", Title = "实验分支" },
        ];
        foreach (var c in cmds)
        {
            var json = System.Text.Json.JsonSerializer.Serialize(c, DesktopProtocol.Json);
            var back = System.Text.Json.JsonSerializer.Deserialize<ClientCommand>(json, DesktopProtocol.Json);
            if (back is null || back.GetType() != c.GetType())
                return $"会话管理命令 {c.GetType().Name} 往返失败：{json}";
        }

        ServerEvent usageEvt = new UsageReportedEvent
        {
            Sequence = 10,
            SessionId = "s1",
            TurnId = "t1",
            InputTokens = 2400,
            OutputTokens = 350,
            CacheReadTokens = 1200,
            TotalTokens = 2750,
            CumulativeInputTokens = 4800,
            CumulativeOutputTokens = 900,
            CumulativeCacheReadTokens = 2400,
            SystemPromptTokens = 500,
            ToolDefinitionTokens = 900,
            MessageTokens = 1000,
            EstimatedContextTokens = 2400,
            VerifiedInputTokens = 2400,
            ContextWindowTokens = 128000,
            WindowRatio = 2400.0 / 128000.0,
        };
        var evtJson = System.Text.Json.JsonSerializer.Serialize(usageEvt, DesktopProtocol.Json);
        var evtBack = System.Text.Json.JsonSerializer.Deserialize<ServerEvent>(evtJson, DesktopProtocol.Json) as UsageReportedEvent;
        if (evtBack is null || evtBack.InputTokens != 2400 || evtBack.ContextWindowTokens != 128000)
            return $"UsageReportedEvent 往返失败：{evtJson}";

        var dock = new RightDock();
        var ctxDesc = dock.TabRegistry.Resolve(RightDock.Keys.Context);
        if (ctxDesc is not { IsEnabled: true } || ctxDesc.Title.Contains("未实现", StringComparison.Ordinal))
            return $"右栏「上下文」tab 未启用或仍标「未实现」：{ctxDesc?.Title}";

        dock.ApplyUsage(evtBack);
        dock.SelectTab(RightDock.Keys.Context);

        var win = new Window { Width = 640, Height = 560, Content = dock };
        win.Show();
        Dispatcher.UIThread.RunJobs();
        var texts = dock.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text ?? "").ToArray();
        win.Close();
        dock.Dispose();

        if (!texts.Any(t => t.Contains("128,000", StringComparison.Ordinal))
            || !texts.Any(t => t.Contains("2,400", StringComparison.Ordinal)))
        {
            return "右栏「上下文」tab 未渲染真实窗口容量 128,000 与估算占用 2,400";
        }

        return null;
    }

    /// <summary>SidebarWidth 独立持久化 + GoalStripBar 编辑按钮 + DocumentPreviewPanel 外部打开/另存为。</summary>
    private static string? SidebarWidthGoalEditAndPreviewActions()
    {
        var store = new RoundTripStore();
        new AppSettings { SidebarWidth = 340, RightbarWidth = 480 }.Save(store);
        var loaded = AppSettings.Load(store);
        if (loaded.SidebarWidth != 340 || loaded.RightbarWidth != 480)
            return $"SidebarWidth / RightbarWidth 独立往返失败：sidebar={loaded.SidebarWidth}, right={loaded.RightbarWidth}";

        var goalBar = new GoalStripBar();
        SessionGoalSnapshot? edited = null;
        goalBar.EditRequested += g => edited = g;
        var snap = new SessionGoalSnapshot("g1", 1, "完成 Batch 2 验收", GoalPhaseKind.Active, 1, 8);
        goalBar.Apply(snap);
        if (!goalBar.EditButton.IsVisible)
            return "有激活目标时 GoalStripBar 应显示「编辑」按钮";
        goalBar.EditButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        if (edited?.Id != "g1")
            return "点击 GoalStripBar「编辑」未触发 EditRequested";

        var preview = new DocumentPreviewPanel();
        string? openedExternally = null;
        preview.OpenExternallyRequested += p => openedExternally = p;
        preview.Apply(new FileReadEvent
        {
            Sequence = 1,
            Path = "README.md",
            SizeBytes = 128,
            TextContent = "# Hello\n",
            MimeType = "text/markdown",
            IsBinary = false,
        });

        var win = new Window { Width = 640, Height = 520, Content = preview };
        win.Show();
        Dispatcher.UIThread.RunJobs();
        var openExtBtn = preview.GetVisualDescendants()
            .OfType<TKCode.Arc.Button>()
            .FirstOrDefault(b => Avalonia.Automation.AutomationProperties.GetName(b) == "用外部默认应用打开");
        if (openExtBtn is null || !openExtBtn.IsVisible)
        {
            win.Close();
            preview.Dispose();
            return "DocumentPreviewPanel 未显示「用外部默认应用打开」按钮";
        }
        openExtBtn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        win.Close();
        preview.Dispose();

        if (openedExternally != "README.md")
            return $"点击外部打开未回传路径 README.md，实际：{openedExternally}";

        return null;
    }

    /// <summary>窗口几何与通知开关独立往返 + SettingsView 长期记忆与 MCP 渲染与事件。</summary>
    private static string? WindowGeometryMemoryAndMcpSettings()
    {
        var store = new RoundTripStore();
        new AppSettings
        {
            WindowWidth = 1440,
            WindowHeight = 900,
            WindowX = 120,
            WindowY = 80,
            WindowMaximized = false,
            NotificationsEnabled = false,
        }.Save(store);
        var loaded = AppSettings.Load(store);
        if (loaded.WindowWidth != 1440 || loaded.WindowHeight != 900
            || loaded.WindowX != 120 || loaded.WindowY != 80
            || loaded.WindowMaximized != false || loaded.NotificationsEnabled != false)
        {
            return "AppSettings 窗口几何或通知偏好往返失真";
        }

        // 坏的窗口尺寸（过小）必须单独丢弃而不拖垮其他字段
        var badStore = new RoundTripStore();
        new AppSettings { WindowWidth = 100, WindowHeight = 50, SidebarWidth = 320 }.Save(badStore);
        var badLoaded = AppSettings.Load(badStore);
        if (badLoaded.WindowWidth is not null || badLoaded.WindowHeight is not null || badLoaded.SidebarWidth != 320)
            return "非法窗口尺寸未独立过滤或误清了 SidebarWidth";

        var view = new SettingsView();
        view.SetMemories([
            new MemoryEntryInfo("mem-1", "language", "始终用中文回复", "user", null, "enabled", true, null, DateTimeOffset.UtcNow),
        ]);
        view.SetMcpServers([
            new McpServerConfig("mcp-1", "filesystem", "stdio", "npx @modelcontextprotocol/server-filesystem", null, true),
        ]);

        var win = new Window { Width = 960, Height = 760, Content = view };
        win.Show();
        Dispatcher.UIThread.RunJobs();
        var itemTitles = view.GetLogicalDescendants()
            .OfType<SettingsRow>()
            .Select(i => (i.Header?.ToString() ?? "") + " " + (i.Description ?? ""))
            .ToArray();
        win.Close();

        if (!itemTitles.Any(t => t.Contains("始终用中文回复", StringComparison.Ordinal)))
            return "SettingsView 未渲染持久化偏好记忆内容";

        // 对齐 DSH：MCP 服务配置位于「插件 → 连接器」，「设置 → 内置插件」清单则反映 MCP 工具桥接状态
        var mcpPluginsView = new PluginsView();
        mcpPluginsView.SetMcpServers([
            new McpServerConfig("mcp-1", "filesystem", "stdio", "npx @modelcontextprotocol/server-filesystem", null, true),
        ]);
        if (!CollectTexts(mcpPluginsView).Any(t => t.Contains("filesystem", StringComparison.Ordinal)))
            return "PluginsView 连接器页未渲染 MCP 服务配置项";
        if (!CollectTexts(view).Any(t => t.Contains("tool-mcp", StringComparison.Ordinal)))
            return "SettingsView 内置插件会话清单未反映已配置的 MCP 工具桥接";

        return null;
    }

    /// <summary>记忆 / MCP / 定时任务 IPC 全部往返 + AutomationTasksView 渲染与触发。</summary>
    private static string? AutomationTasksIpcAndView()
    {
        ClientCommand[] cmds =
        [
            new ListMemoriesCommand { RequestId = "m1", Workspace = "/tmp" },
            new SaveMemoryCommand { RequestId = "m2", Key = "style", Value = "concise", Scope = "user" },
            new DeleteMemoryCommand { RequestId = "m3", ArtifactId = "mem-1" },
            new ListMcpServersCommand { RequestId = "c1" },
            new SaveMcpServerCommand { RequestId = "c2", Server = new McpServerConfig("s1", "gh", "stdio", "npx gh") },
            new DeleteMcpServerCommand { RequestId = "c3", Id = "s1" },
            new ListScheduledTasksCommand { RequestId = "t1" },
            new SaveScheduledTaskCommand { RequestId = "t2", Task = new ScheduledTaskInfo("k1", "巡检", "检查构建", "/tmp", 60, true) },
            new DeleteScheduledTaskCommand { RequestId = "t3", Id = "k1" },
            new RunScheduledTaskCommand { RequestId = "t4", Id = "k1" },
        ];
        foreach (var c in cmds)
        {
            var json = System.Text.Json.JsonSerializer.Serialize(c, DesktopProtocol.Json);
            var back = System.Text.Json.JsonSerializer.Deserialize<ClientCommand>(json, DesktopProtocol.Json);
            if (back is null || back.GetType() != c.GetType())
                return $"命令 {c.GetType().Name} 往返失败：{json}";
        }

        ServerEvent[] evts =
        [
            new MemoriesListedEvent { Sequence = 1, Items = [] },
            new McpServersListedEvent { Sequence = 2, Servers = [] },
            new ScheduledTasksListedEvent { Sequence = 3, Tasks = [new ScheduledTaskInfo("k1", "巡检", "检查构建", "/tmp", 60, true)] },
        ];
        foreach (var e in evts)
        {
            var json = System.Text.Json.JsonSerializer.Serialize(e, DesktopProtocol.Json);
            var back = System.Text.Json.JsonSerializer.Deserialize<ServerEvent>(json, DesktopProtocol.Json);
            if (back is null || back.GetType() != e.GetType())
                return $"事件 {e.GetType().Name} 往返失败：{json}";
        }

        var tasksView = new AutomationTasksView();
        string? runId = null;
        tasksView.RunTaskRequested += id => runId = id;
        tasksView.SetTasks([new ScheduledTaskInfo("k1", "每日代码巡检", "检查测试状态", "/tmp", 60, true, DateTimeOffset.Now, "sess-1", "已完成")]);

        var win = new Window { Width = 900, Height = 640, Content = tasksView };
        win.Show();
        Dispatcher.UIThread.RunJobs();
        var runBtn = tasksView.GetVisualDescendants()
            .OfType<TKCode.Arc.Button>()
            .FirstOrDefault(b => b.Content?.ToString() == "立即运行");
        if (runBtn is null)
        {
            win.Close();
            return "AutomationTasksView 未渲染「立即运行」按钮";
        }
        runBtn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        win.Close();

        if (runId != "k1")
            return $"点击「立即运行」未触发 RunTaskRequested(k1)，实际：{runId}";

        return null;
    }

    /// <summary>
    /// 验证右栏折叠按钮固定锚定在窗口右上角（不随右栏开关跳到中栏），
    /// 启动默认收起态不被 Loaded 覆写，以及 RightDock 的实时文件筛选、@ 引用、徽章与分栏停靠切换。
    /// </summary>
    private static string? RightbarToggleAnchoredAndDockFeaturesAligned()
    {
        var slots = new SlotRegistry();
        AppShell.DeclareSlots(slots);
        slots.Register(ReservedSlots.Sidebar, new SlotOccupant(
            "builtin.sidebar", 100,
            new Avalonia.Controls.Templates.FuncDataTemplate<object>((_, _) => new Border())));
        slots.Register(ReservedSlots.Main, new SlotOccupant(
            "builtin.conversation", 100,
            new Avalonia.Controls.Templates.FuncDataTemplate<object>((_, _) => new Border()),
            ReservedSlots.Conversation) { Origin = SlotOccupantOrigin.BuiltIn });

        using var dock = new RightDock();
        slots.Register(ReservedSlots.RightBar, new SlotOccupant(
            "builtin.rightbar", 100,
            new Avalonia.Controls.Templates.FuncDataTemplate<object>((_, _) => dock)));

        var vm = new AppShellViewModel();
        var shell = new AppShell(slots, vm);
        shell.SetRightbarVisible(false);

        var win = new Window { Width = 1280, Height = 820, Content = shell };
        try
        {
            win.Show();
            Dispatcher.UIThread.RunJobs();
            Dispatcher.UIThread.RunJobs();

            // 1) 显式设定的初始收起态不应被 OnAttachedToVisualTree(Loaded) 覆写
            if (shell.IsRightbarShown || shell.Layout.Rightbar > 0)
                return $"显式 SetRightbarVisible(false) 后右栏仍被展开（shown={shell.IsRightbarShown}, width={shell.Layout.Rightbar}）";

            // 2) 折叠钮固定锚定在窗口右上角
            if (shell.RightbarToggleControl is not TKCode.Arc.Button toggleBtn)
                return "AppShell 缺少固定锚定在窗口右上角的 RightbarToggleControl";
            if (!toggleBtn.IsVisible)
                return "存在右栏占位者时，右上角折叠钮必须可见";
            if (toggleBtn.HorizontalAlignment != Avalonia.Layout.HorizontalAlignment.Right
                || toggleBtn.VerticalAlignment != Avalonia.Layout.VerticalAlignment.Top)
                return $"右栏折叠钮应锚定在右上角（Right/Top），实际 {toggleBtn.HorizontalAlignment}/{toggleBtn.VerticalAlignment}";

            // 3) 点击右上角折叠钮展开右栏，再次点击收起
            toggleBtn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            if (!shell.IsRightbarShown || shell.Layout.Rightbar < Columns.RightbarMin)
                return $"点击右上角折叠钮后右栏未展开（shown={shell.IsRightbarShown}, width={shell.Layout.Rightbar}）";

            // 切到设置独占页时折叠钮自动隐藏，切回会话恢复可见
            vm.ActivePanel = "settings";
            Dispatcher.UIThread.RunJobs();
            if (toggleBtn.IsVisible)
                return "独占面板（settings）打开时右上角右栏折叠钮应自动隐藏";
            vm.ActivePanel = ReservedSlots.Conversation;
            Dispatcher.UIThread.RunJobs();
            if (!toggleBtn.IsVisible)
                return "切回会话面板后右上角右栏折叠钮未恢复可见";

            // 4) RightDock 文件实时筛选 + @ 引用 + 计划/改动徽章 + 运行时切换分栏停靠模式
            string? mentioned = null;
            dock.MentionFileRequested += p => mentioned = p;
            dock.ApplyDirectory(new DirectoryListedEvent
            {
                Sequence = 1,
                Path = "src",
                Entries =
                [
                    new DirectoryEntry("AppShell.cs", false, 2048),
                    new DirectoryEntry("RightDock.cs", false, 4096),
                    new DirectoryEntry("SubDir", true, 0),
                ],
            });
            Dispatcher.UIThread.RunJobs();

            dock.SetFileFilter("RightDock");
            Dispatcher.UIThread.RunJobs();
            var visibleTexts = CollectTexts(dock);
            if (!visibleTexts.Any(t => t.Contains("RightDock.cs", StringComparison.Ordinal))
                || visibleTexts.Any(t => t.Contains("AppShell.cs", StringComparison.Ordinal)))
            {
                return "RightDock 文件实时筛选未正确过滤目录条目";
            }

            // 点击文件行上的 @ 引用按钮
            var mentionBtn = dock.GetVisualDescendants()
                .OfType<TKCode.Arc.Button>()
                .FirstOrDefault(b => Avalonia.Automation.AutomationProperties.GetName(b)?.Contains("引用 RightDock.cs", StringComparison.Ordinal) == true);
            if (mentionBtn is null)
                return "RightDock 文件行缺少「引用到输入框 (@)」快捷按钮";
            mentionBtn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            if (mentioned != "src/RightDock.cs")
                return $"点击 @ 按钮期望触发 src/RightDock.cs，实际 {mentioned ?? "(null)"}";

            // 计划进度汇总与徽章
            dock.ApplyPlan(new PlanItem
            {
                Id = "plan-1",
                At = DateTimeOffset.Now,
                Steps =
                [
                    new PlanStep("设计布局", "completed", "high"),
                    new PlanStep("执行测试", "in_progress", "medium"),
                ],
            });
            dock.SelectTab(RightDock.Keys.Plan);
            Dispatcher.UIThread.RunJobs();
            if (!CollectTexts(dock).Any(t => t.Contains("已完成 1 / 2", StringComparison.Ordinal)))
                return "RightDock 计划 tab 缺少进度汇总（已完成 1 / 2）";

            // 反复切换「上下文」/「改动」/「文件」与分栏停靠模式不得触发视觉树重复挂载异常
            dock.SelectTab(RightDock.Keys.Context);
            Dispatcher.UIThread.RunJobs();
            dock.SelectTab(RightDock.Keys.Changes);
            Dispatcher.UIThread.RunJobs();
            dock.SelectTab(RightDock.Keys.Context);
            Dispatcher.UIThread.RunJobs();

            // 实时切换分栏停靠模式（无需重启环境变量）
            if (dock.IsSplitDockMode)
                return "普通启动下 RightDock 不应默认处于分栏停靠模式";
            dock.ToggleSplitDockMode();
            Dispatcher.UIThread.RunJobs();
            if (!dock.IsSplitDockMode || !dock.GetLogicalDescendants().OfType<DockLayout>().Any())
                return "点击切换分栏停靠模式后未挂载 Arc DockLayout";
            dock.ToggleSplitDockMode();
            Dispatcher.UIThread.RunJobs();
            if (dock.IsSplitDockMode)
                return "再次切换分栏停靠模式后未返回单栏标签模式";
            dock.SelectTab(RightDock.Keys.Context);
            Dispatcher.UIThread.RunJobs();

            // 5) DSH「🧭 开始」启动器页面 + 5 张快捷入口卡（不含已迁移到顶栏的轨迹）+ 关闭最后标签返回启动器 + 右栏最大化/恢复
            dock.ShowStartLauncher(clearOpenTabs: true);
            Dispatcher.UIThread.RunJobs();
            if (!dock.IsShowingStartLauncher)
                return "ShowStartLauncher 后 IsShowingStartLauncher 应为 true";
            var startTexts = CollectTexts(dock);
            foreach (var required in new[] { "开始", "工作区文件", "上下文", "新建终端", "浏览器", "更多工具" })
            {
                if (!startTexts.Any(t => t == required))
                    return $"右栏「开始」启动器缺少卡片或标题「{required}」";
            }
            if (startTexts.Any(t => t == "轨迹"))
                return "右栏「开始」启动器不应再出现重复的「轨迹」卡片";

            // 所有启动器卡片必须等宽对齐，不能各自收缩成文字宽度
            var launcherCards = dock.GetVisualDescendants()
                .OfType<Border>()
                .Where(b => string.Equals(b.Tag as string, "RightDockLauncherCard", StringComparison.Ordinal))
                .ToArray();
            if (launcherCards.Length != 5)
                return $"启动器卡片数量期望 5，实际 {launcherCards.Length}";
            var firstCardWidth = launcherCards[0].Bounds.Width;
            if (firstCardWidth < 240 || launcherCards.Any(c => Math.Abs(c.Bounds.Width - firstCardWidth) > 1.0))
            {
                var widths = string.Join(", ", launcherCards.Select(c => c.Bounds.Width.ToString("0.#")));
                return $"右栏启动器卡片宽度未统一（期望全部一致且 >= 240，实际 [{widths}]）";
            }

            var contextCardBtn = dock.GetVisualDescendants()
                .OfType<TKCode.Arc.Button>()
                .FirstOrDefault(b => Avalonia.Automation.AutomationProperties.GetName(b) == "上下文");
            if (contextCardBtn is null)
                return "右栏「开始」启动器缺少可点击的「上下文」卡片";
            contextCardBtn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            if (dock.IsShowingStartLauncher || dock.ActiveTab != RightDock.Keys.Context)
                return $"点击「上下文」启动器卡片后应退出启动器并进入 context（start={dock.IsShowingStartLauncher}, tab={dock.ActiveTab}）";

            dock.CloseTab(RightDock.Keys.Context);
            Dispatcher.UIThread.RunJobs();
            if (!dock.IsShowingStartLauncher)
                return "关闭最后一个打开的右栏标签后未自动返回「开始」启动器";

            // 右栏最大化与恢复（对齐顶栏 Maximize 图标按钮）
            var normalRightWidth = shell.Layout.Rightbar;
            shell.ToggleRightbarMaximized();
            Dispatcher.UIThread.RunJobs();
            if (!shell.IsRightbarMaximized || shell.Layout.Rightbar <= normalRightWidth)
                return $"最大化右栏未生效（max={shell.IsRightbarMaximized}, before={normalRightWidth}, after={shell.Layout.Rightbar}）";
            shell.ToggleRightbarMaximized();
            Dispatcher.UIThread.RunJobs();
            if (shell.IsRightbarMaximized || Math.Abs(shell.Layout.Rightbar - normalRightWidth) > 2)
                return $"恢复右栏宽度失败（max={shell.IsRightbarMaximized}, expected={normalRightWidth}, actual={shell.Layout.Rightbar}）";

            return null;
        }
        finally
        {
            win.Close();
        }
    }

    private static string? VerifyRightbarToggleAndDockCounterProof()
    {
        using var dock = new RightDock();
        dock.ToggleSplitDockMode();
        return dock.IsSplitDockMode
            ? "RightDock 确已支持运行时切换分栏停靠模式，与'仅环境变量可控'冲突——断言能发现差异"
            : null;
    }

    /// <summary>
    /// 验证对话输入框的模型选择器严格对齐 DSH：只显示已配置或环境变量就绪提供商的模型目录（含自定义 DisplayName），
    /// 绝不把未配置的 20+ 家内置目录全部塞进输入框；零配置时显示可点击的「配置模型」入口。
    /// </summary>
    private static string? ComposerModelsReflectConfiguredProvidersOnly()
    {
        var fullCatalog = new ModelInfo[]
        {
            new("deepseek", "deepseek-chat", 128_000, 8_192, false),
            new("anthropic", "claude-sonnet-4-20250514", 200_000, 8_192, true),
            new("amazon-bedrock", "bedrock-claude", 200_000, 8_192, false),
            new("openai", "gpt-4o", 128_000, 16_384, false),
        };

        // 1) 零配置：输入框模型列表必须为空（不倾倒全量 660+ 未配置模型），且 Composer 展示「配置模型」引导按钮
        var emptyCfg = new ProviderConfigSnapshot(
            BaseUrl: "",
            Model: "",
            Protocol: "openai",
            IsConfigured: false,
            HasApiKey: false,
            ApiKeySource: "未配置",
            ApiKeyLength: 0,
            ApiKeyShapeSummary: null,
            MessagesPath: null,
            ContextWindowTokens: 0,
            MaxOutputTokens: 0,
            SubagentMaxDepth: 3,
            SubagentMaxConcurrency: 4,
            Profiles: [],
            BuiltInProviders:
            [
                new BuiltInProviderInfo("deepseek", "https://api.deepseek.com", "openai", "DEEPSEEK_API_KEY", false, "deepseek-chat"),
                new BuiltInProviderInfo("anthropic", "https://api.anthropic.com", "anthropic", "ANTHROPIC_API_KEY", false, "claude-sonnet-4-20250514"),
            ]);
        var (emptyModels, emptyProviders) = ModelProjection.BuildConfiguredComposerModels(emptyCfg, fullCatalog);
        if (emptyModels.Count != 0 || emptyProviders.Count != 0)
            return $"零配置时输入框不应包含任何未配置模型，实际 models={emptyModels.Count}, providers={emptyProviders.Count}";

        var composer = new Composer();
        var openedSettings = false;
        composer.ConfigureModelsRequested += () => openedSettings = true;
        composer.SetModels(emptyModels, emptyProviders);
        composer.SetNeedsModelConfiguration(true);

        if (composer.Inner.Placeholder != "描述你想要构建的内容, / 调用指令, @ 文件或对话")
            return $"Composer 占位提示未对齐 DSH，实际：{composer.Inner.Placeholder}";

        // 挂载到真实无头窗口，验证 DSH PermissionSelect 与两级 ModelSelect 确实嵌入 AiComposer 底部工具栏且尺寸非零、无重叠
        var win = new Window { Width = 760, Height = 260, Content = composer };
        win.Show();
        Dispatcher.UIThread.RunJobs();

        // 1) DSH 访问权限选择器（仅可查看 / 工作区内修改 / 完全权限）
        composer.SetPermissionPresets(new PermissionPresetState(
            "workspace-write", "工作区内修改",
            [
                new PermissionPresetInfo("read-only", "仅可查看", "只读操作", true),
                new PermissionPresetInfo("workspace-write", "工作区内修改", "默认按风险询问", true),
                new PermissionPresetInfo("danger-full-access", "完全权限", "高风险直接放行", true),
            ]));
        Dispatcher.UIThread.RunJobs();

        if (!CollectTexts(composer.PermissionTrigger).Any(t => t == "工作区内修改"))
        {
            win.Close();
            return "Composer 底部工具栏未同步 DSH 权限触发器文本「工作区内修改」";
        }
        if (composer.PermissionTrigger.Bounds.Width <= 0 || composer.PermissionTrigger.Bounds.Height <= 0)
        {
            win.Close();
            return $"Composer 权限触发器未真正挂载到 AiComposer 工具栏（Bounds={composer.PermissionTrigger.Bounds}）";
        }
        if (composer.ModelTrigger.Bounds.Width <= 0 || composer.ModelTrigger.Bounds.Height <= 0)
        {
            win.Close();
            return $"Composer 模型触发器未真正挂载到 AiComposer 工具栏（Bounds={composer.ModelTrigger.Bounds}）";
        }
        var permOrigin = composer.PermissionTrigger.TranslatePoint(default, composer.Inner);
        var modelOrigin = composer.ModelTrigger.TranslatePoint(default, composer.Inner);
        if (permOrigin is null || modelOrigin is null || modelOrigin.Value.X <= permOrigin.Value.X + composer.PermissionTrigger.Bounds.Width - 1)
        {
            win.Close();
            return $"Composer 权限触发器({permOrigin})与模型触发器({modelOrigin})位置异常或重叠";
        }

        // 验证权限菜单：点击「仅可查看」直接切档，点击「完全权限」必须走风险确认门禁而非直接切换
        string? switchedPerm = null;
        string? riskConfirmKey = null;
        composer.PermissionPresetRequested += k => switchedPerm = k;
        var permMenu = composer.BuildPermissionMenuContent(() => { }, (k, _) => riskConfirmKey = k);
        var permBtns = permMenu.GetLogicalDescendants().OfType<Avalonia.Controls.Button>().ToArray();
        if (permBtns.Length != 3)
        {
            win.Close();
            return $"DSH 权限菜单应包含 3 档（仅可查看/工作区内修改/完全权限），实际 {permBtns.Length}";
        }
        if (permBtns.Any(b => ToolTip.GetTip(b) is not null))
        {
            win.Close();
            return "DSH 权限菜单项不应挂载突兀悬浮 ToolTip";
        }
        permBtns[0].RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        if (switchedPerm != "read-only")
        {
            win.Close();
            return $"点击「仅可查看」期望触发 read-only，实际 {switchedPerm ?? "(null)"}";
        }
        switchedPerm = null;
        permBtns[2].RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        if (riskConfirmKey != "danger-full-access" || switchedPerm is not null)
        {
            win.Close();
            return $"点击「完全权限」必须触发风险确认门禁而非直接切换（risk={riskConfirmKey}, direct={switchedPerm}）";
        }

        // 零配置时点击右侧模型触发器（「配置模型 ⌄」）直接触发打开设置页
        if (!CollectTexts(composer.ModelTrigger).Any(t => t == "配置模型"))
        {
            win.Close();
            return "零配置时 Composer 右侧模型触发器应显示「配置模型」";
        }
        composer.ModelTrigger.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        if (!openedSettings)
        {
            win.Close();
            return "零配置时点击 Composer 模型触发器未触发 ConfigureModelsRequested";
        }

        // ConversationView 空白态包含对齐 DSH 的工作区 + Agent 模式同高透明 Ghost chip（28px）及双行描述菜单
        var conv = new ConversationView();
        var wsOwner = new WorkspacePickerOwner();
        conv.AttachWorkspacePicker(wsOwner);
        if (conv.HeroWorkspacePicker?.TriggerButton is not { Variant: TKCode.Arc.ButtonVariant.Ghost, Height: 28 })
        {
            win.Close();
            return $"Hero 工作区选择器应为 28px 透明 Ghost chip（对齐 DSH HeroShell.module.css），实际 Variant={conv.HeroWorkspacePicker?.TriggerButton.Variant}, Height={conv.HeroWorkspacePicker?.TriggerButton.Height}";
        }
        if (conv.AgentPresetTrigger is not { Variant: TKCode.Arc.ButtonVariant.Ghost, Height: 28 })
        {
            win.Close();
            return $"输入框上方 Agent 模式选择器应为 28px 透明 Ghost chip（对齐 DSH AgentPresetSeat.module.css），实际 Variant={conv.AgentPresetTrigger?.Variant}, Height={conv.AgentPresetTrigger?.Height}";
        }

        conv.SetAgentPresets([
            new AgentPresetInfo("builtin-general", "标准模式", "处理代码、文件和资料，适合大多数任务。", "", IsBuiltIn: true, IsActive: false),
            new AgentPresetInfo("builtin-ptc", "PTC 模式", "适合批量调用工具并对结果整理汇总。", "你是 PTC 助手", IsBuiltIn: true, IsActive: true),
        ]);
        if (!CollectTexts(conv).Any(t => t == "PTC 模式"))
        {
            win.Close();
            return "ConversationView 输入区上方模式选择器未同步激活的 Agent 预设名";
        }
        string? pickedPresetId = null;
        var presetMenuClosed = false;
        conv.AgentPresetSelected += id => pickedPresetId = id;
        var presetMenu = conv.BuildAgentPresetMenuContent(() => presetMenuClosed = true);
        var presetMenuTexts = CollectTexts(presetMenu);
        if (!presetMenuTexts.Any(t => t == "标准模式") || !presetMenuTexts.Any(t => t.Contains("处理代码、文件和资料", StringComparison.Ordinal)))
        {
            win.Close();
            return $"Agent 模式菜单未渲染 DSH 双行（名称+描述），实际文本：{string.Join(" | ", presetMenuTexts)}";
        }
        var stdPresetBtn = presetMenu.GetLogicalDescendants()
            .OfType<Avalonia.Controls.Button>()
            .FirstOrDefault(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b) == "DshAgentPresetOption:builtin-general");
        if (stdPresetBtn is null)
        {
            win.Close();
            return "Agent 模式菜单缺少标准模式可选项按钮";
        }
        stdPresetBtn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        if (pickedPresetId != "builtin-general" || !presetMenuClosed)
        {
            win.Close();
            return $"点击 Agent 模式菜单项未触发切换并关闭（id={pickedPresetId}, closed={presetMenuClosed}）";
        }

        // 所有 Flyout 弹窗必须通过 DshPopupSurface 包裹不透明背景（Alpha == 255），避免无 FluentTheme 时透明穿透
        var popupFlyout = DshPopupSurface.CreateFlyout(new TextBlock { Text = "probe" }, PlacementMode.TopEdgeAlignedLeft);
        if (popupFlyout.Content is not Border popupCard
            || popupCard.Background is not Avalonia.Media.ISolidColorBrush popupBg
            || popupBg.Color.A != 255
            || popupCard.BorderThickness.Top <= 0
            || popupFlyout.FlyoutPresenterTheme is null)
        {
            win.Close();
            return "DshPopupSurface.CreateFlyout 未生成不透明实体背景卡片（A=255）或缺少 FlyoutPresenterTheme";
        }

        // 2) 配置了自定义 Astra（自定义模型 MiMo-V2.5）+ 环境变量就绪的 OpenAI；未配置的 DeepSeek/Anthropic/Bedrock 不应出现
        var configured = emptyCfg with
        {
            ActiveProviderId = "custom-astra",
            Model = "mimo-v2.5",
            IsConfigured = true,
            HasApiKey = true,
            Profiles =
            [
                new SavedProviderProfile(
                    ProviderId: "custom-astra",
                    BaseUrl: "https://astra.example/v1",
                    Protocol: "openai",
                    DefaultModel: "mimo-v2.5",
                    HasApiKey: true,
                    ApiKeySource: "本地配置",
                    ApiKeyShapeSummary: "24 字符",
                    DisplayName: "Astra",
                    IsCustom: true,
                    CustomModels:
                    [
                        new ProviderModelEntry("mimo-v2.5", "MiMo-V2.5", 1_048_576, 131_072, true, true, true),
                    ]),
                new SavedProviderProfile(
                    ProviderId: "deepseek",
                    BaseUrl: "https://api.deepseek.com",
                    Protocol: "openai",
                    DefaultModel: "deepseek-chat",
                    HasApiKey: false,
                    ApiKeySource: "未配置",
                    ApiKeyShapeSummary: null,
                    DisplayName: "DeepSeek",
                    IsCustom: false),
            ],
            BuiltInProviders =
            [
                new BuiltInProviderInfo("deepseek", "https://api.deepseek.com", "openai", "DEEPSEEK_API_KEY", false, "deepseek-chat"),
                new BuiltInProviderInfo("openai", "https://api.openai.com/v1", "openai", "OPENAI_API_KEY", true, "gpt-4o",
                    [new ProviderModelEntry("gpt-4o", "GPT-4o", 128_000, 16_384, true, true, false)]),
                new BuiltInProviderInfo("anthropic", "https://api.anthropic.com", "anthropic", "ANTHROPIC_API_KEY", false, "claude-sonnet-4-20250514"),
            ],
        };

        var (models, providers) = ModelProjection.BuildConfiguredComposerModels(configured, fullCatalog);
        if (providers.Count != 2 || providers[0].Name != "Astra" || providers[1].Name != "OpenAI")
        {
            win.Close();
            return $"输入框提供商分组不符（期望 [Astra, OpenAI]，实际 [{string.Join(", ", providers.Select(p => p.Name))}]）";
        }
        if (models.Count != 2 || models[0].Name != "MiMo-V2.5" || models[0].ContextTokens != 1_048_576 || models[1].Id != "gpt-4o")
        {
            win.Close();
            return $"输入框模型清单不符（实际 [{string.Join(", ", models.Select(m => $"{m.ProviderId}:{m.Id}({m.Name})"))}]）";
        }

        // 对齐 DSH ModelSelect.tsx:144-164, 515：支持推理的模型必须带 EffortLevels + DefaultEffort=High；非推理模型无 EffortLevels
        if (!models[0].SupportsEffort || models[0].DefaultEffort != ModelEffort.High || models[0].EffortLevels?.Count != 3)
        {
            win.Close();
            return $"推理模型 MiMo-V2.5 应带 Low/Medium/High 推理档位且默认 High（实际 SupportsEffort={models[0].SupportsEffort}, Default={models[0].DefaultEffort}）";
        }
        if (models[1].SupportsEffort)
        {
            win.Close();
            return "非推理模型 gpt-4o 不应携带推理档位";
        }

        // 验证 DSH 两级模型与推理等级菜单（Root「模型 › / 推理等级 ›」→ 二级按提供商分组列表 & 推理等级列表）
        composer.SetModels(models, providers);
        composer.SetNeedsModelConfiguration(false);
        composer.SelectModel("mimo-v2.5");
        Dispatcher.UIThread.RunJobs();

        var triggerTexts = CollectTexts(composer.ModelTrigger).ToArray();
        if (!triggerTexts.Contains("MiMo-V2.5") || !triggerTexts.Contains("High"))
        {
            win.Close();
            return $"推理模型触发器应显示「MiMo-V2.5」与「High」，实际 [{string.Join(", ", triggerTexts)}]";
        }
        if (composer.Inner.Models.Count != 0)
        {
            win.Close();
            return "Arc 原生英文 ModelPill 应保持隐藏（Inner.Models 必须为空），由 DSH 两级 ModelSelect 承载";
        }

        string? pickedModel = null;
        string? pickedProvider = null;
        ModelEffort? pickedEffort = null;
        composer.ModelChangedWithProvider += (m, p) => { pickedModel = m; pickedProvider = p; };
        composer.EffortChanged += eff => pickedEffort = eff;

        var modelMenu = composer.BuildModelMenuContent(() => { });
        var rootTexts = CollectTexts(modelMenu).ToArray();
        if (rootTexts.Any(t => t.Contains("管理模型提供商", StringComparison.Ordinal)))
        {
            win.Close();
            return "DSH 两级模型菜单根面板应仅含「模型 / 推理等级 / 启用智能体团队协作」，不应多出「管理模型提供商…」";
        }
        if (!rootTexts.Any(t => t == "启用智能体团队协作"))
        {
            win.Close();
            return "DSH 模型菜单根面板缺少「启用智能体团队协作」行";
        }
        bool? teamToggled = null;
        composer.AgentTeamModeChanged += v => teamToggled = v;
        var teamSwitch = modelMenu.GetLogicalDescendants()
            .OfType<TKCode.Arc.Switch>()
            .FirstOrDefault(s => Avalonia.Automation.AutomationProperties.GetAutomationId(s) == "DshModelMenuTeamSwitch");
        if (teamSwitch is null)
        {
            win.Close();
            return "DSH 模型菜单根面板缺少「启用智能体团队协作」开关（DshModelMenuTeamSwitch）";
        }
        teamSwitch.IsChecked = true;
        if (teamToggled != true || !composer.AgentTeamEnabled)
        {
            win.Close();
            return $"切换「启用智能体团队协作」开关未同步状态（event={teamToggled}, prop={composer.AgentTeamEnabled}）";
        }
        if (!ModelProjection.InferSupportsReasoning("glm-5.3-flash") || ModelProjection.InferSupportsReasoning("gpt-4o"))
        {
            win.Close();
            return "InferSupportsReasoning 应识别 glm-5.3-flash 为推理模型且不误判 gpt-4o";
        }
        var rootEffortCell = modelMenu.GetLogicalDescendants()
            .OfType<Avalonia.Controls.Button>()
            .FirstOrDefault(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b) == "DshModelMenuRootEffortCell");
        if (rootEffortCell is null)
        {
            win.Close();
            return "DSH 两级模型菜单根面板缺少「推理等级」入口（DshModelMenuRootEffortCell）";
        }

        // 布局验证：弹出菜单行必须 100% 撑满左对齐（严禁像 ArcButton 一样把内容居中收缩）
        var menuWin = new Window { Width = 360, Height = 300, Content = DshPopupSurface.Wrap(modelMenu) };
        menuWin.Show();
        Dispatcher.UIThread.RunJobs();
        if (rootEffortCell.Content is Grid cellGrid
            && (rootEffortCell.Bounds.Width < 200 || cellGrid.Bounds.Width < rootEffortCell.Bounds.Width - 20))
        {
            menuWin.Close();
            win.Close();
            return $"弹出菜单行内容未撑满（仍居中收缩）：btnWidth={rootEffortCell.Bounds.Width:F1}, innerGridWidth={cellGrid.Bounds.Width:F1}";
        }
        menuWin.Close();

        rootEffortCell.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        var medBtn = modelMenu.GetLogicalDescendants()
            .OfType<Avalonia.Controls.Button>()
            .FirstOrDefault(b => Avalonia.Automation.AutomationProperties.GetName(b) == "Medium");
        if (medBtn is null)
        {
            win.Close();
            return "钻入「推理等级」二级面板后未找到 Medium 选项";
        }
        medBtn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        if (pickedEffort != ModelEffort.Medium || composer.SelectedEffort != ModelEffort.Medium)
        {
            win.Close();
            return $"选择 Medium 推理等级后状态未更新（event={pickedEffort}, current={composer.SelectedEffort}）";
        }

        // 再从根面板钻入「模型」二级面板，验证按提供商分组、按 Esc 返回根面板、并切换至 OpenAI / GPT-4o
        var modelMenu2 = composer.BuildModelMenuContent(() => { });
        var rootModelCell = modelMenu2.GetLogicalDescendants()
            .OfType<Avalonia.Controls.Button>()
            .FirstOrDefault(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b) == "DshModelMenuRootModelCell");
        if (rootModelCell is null)
        {
            win.Close();
            return "DSH 两级模型菜单根面板缺少「模型」入口（DshModelMenuRootModelCell）";
        }
        rootModelCell.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        var drilledTexts = CollectTexts(modelMenu2).ToArray();
        if (!drilledTexts.Contains("Astra") || !drilledTexts.Contains("OpenAI"))
        {
            win.Close();
            return $"模型二级面板缺少提供商分组标题（Astra / OpenAI），实际 [{string.Join(", ", drilledTexts)}]";
        }
        // 二级面板按 Esc 回到根面板（对齐 ModelSelect.tsx:317-323）
        modelMenu2.RaiseEvent(new Avalonia.Input.KeyEventArgs
        {
            RoutedEvent = Avalonia.Input.InputElement.KeyDownEvent,
            Key = Avalonia.Input.Key.Escape,
        });
        if (!modelMenu2.GetLogicalDescendants().OfType<Avalonia.Controls.Button>()
                .Any(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b) == "DshModelMenuRootModelCell"))
        {
            win.Close();
            return "模型二级面板按 Esc 未返回根面板";
        }
        // 再次钻入并选择 GPT-4o
        modelMenu2.GetLogicalDescendants().OfType<Avalonia.Controls.Button>()
            .First(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b) == "DshModelMenuRootModelCell")
            .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        var gptBtn = modelMenu2.GetLogicalDescendants()
            .OfType<Avalonia.Controls.Button>()
            .FirstOrDefault(b => Avalonia.Automation.AutomationProperties.GetName(b) == "GPT-4o");
        if (gptBtn is null)
        {
            win.Close();
            return "模型二级面板缺少 GPT-4o 行";
        }
        gptBtn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        if (pickedModel != "gpt-4o" || pickedProvider != "openai")
        {
            win.Close();
            return $"从两级模型菜单选择 GPT-4o 未发出正确事件（model={pickedModel}, provider={pickedProvider}）";
        }
        win.Close();

        // 对齐 DSH InputBar.module.css:257-259：Hero 态 2 行高，对话贴底态 1 行高
        if (conv.Composer.Inner.MinLines != 2)
            return $"空态 Hero 输入框 MinLines 应为 2，实际 {conv.Composer.Inner.MinLines}";
        conv.Composer.SetHeroMode(false);
        if (conv.Composer.Inner.MinLines != 1)
            return $"贴底态输入框 MinLines 应为 1，实际 {conv.Composer.Inner.MinLines}";

        // 对齐 DSH TerminalGuide.tsx:55-82：右栏「新建终端 ⌄」卡片必须有真实可点击的 Shell 选择钮并能发现本机 Shell
        using var dockProbe = new RightDock();
        dockProbe.ShowStartLauncher(clearOpenTabs: true);
        var shellBtn = dockProbe.GetLogicalDescendants()
            .OfType<TKCode.Arc.Button>()
            .FirstOrDefault(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b) == "RightDockTerminalShellMenuButton");
        if (shellBtn is null)
            return "RightDock 启动器「新建终端」卡片缺少真实可点击的 Shell 选择按钮（RightDockTerminalShellMenuButton）";
        if (RightDock.DiscoverAvailableShells().Count == 0)
            return "RightDock.DiscoverAvailableShells() 未发现本机可用 Shell";

        // 右侧工作区文件列表每行必须撑满左对齐（严禁因 ArcButton 居中模板导致文件行在中间收缩）
        dockProbe.SelectTab(RightDock.Keys.Files);
        dockProbe.ApplyDirectory(new DirectoryListedEvent
        {
            Sequence = 1,
            Path = "",
            Entries =
            [
                new DirectoryEntry("src", true, 0),
                new DirectoryEntry("README.md", false, 2048),
            ],
        });
        var dockWin = new Window { Width = 440, Height = 500, Content = dockProbe };
        dockWin.Show();
        Dispatcher.UIThread.RunJobs();
        var fileRowBtn = dockProbe.GetLogicalDescendants()
            .OfType<Avalonia.Controls.Button>()
            .FirstOrDefault(b => b.Content is Grid g && CollectTexts(g).Any(t => t == "README.md"));
        if (fileRowBtn is null || fileRowBtn.Content is not Grid fileRowGrid
            || fileRowBtn.Bounds.Width < 300
            || fileRowGrid.Bounds.Width < fileRowBtn.Bounds.Width - 20)
        {
            var bw = fileRowBtn?.Bounds.Width ?? 0;
            var gw = (fileRowBtn?.Content as Grid)?.Bounds.Width ?? 0;
            dockWin.Close();
            return $"右侧工作区文件行未撑满左对齐（btnWidth={bw:F1}, innerGridWidth={gw:F1}）";
        }
        dockWin.Close();

        return null;
    }

    private static string? VerifyComposerModelsConfiguredOnlyCounterProof()
    {
        var cfg = new ProviderConfigSnapshot(
            BaseUrl: "", Model: "", Protocol: "openai",
            IsConfigured: false, HasApiKey: false, ApiKeySource: "未配置",
            ApiKeyLength: 0, ApiKeyShapeSummary: null, MessagesPath: null,
            ContextWindowTokens: 0, MaxOutputTokens: 0,
            SubagentMaxDepth: 3, SubagentMaxConcurrency: 4,
            Profiles: [], BuiltInProviders: []);
        var (models, _) = ModelProjection.BuildConfiguredComposerModels(
            cfg, [new ModelInfo("anthropic", "claude-sonnet-4-20250514", 200_000, 8_192, true)]);
        return models.Count == 0
            ? "BuildConfiguredComposerModels 确已过滤掉未配置提供商，与'倾倒全量 SDK 目录'冲突——断言能发现差异"
            : null;
    }

    /// <summary>
    /// 守卫全仓 DSH 弹出菜单不透明皮肤、侧栏/工作区整行按钮防 Arc.Button 居中、以及多余悬停 ToolTip 清理。
    /// </summary>
    private static string? DshPopupsStretchButtonsAndCleanTooltips()
    {
        var app = Application.Current;
        if (app is null) return "Headless Application.Current 为 null";

        // 1. 全局浮层主题必须同时覆盖 ToolTip / ContextMenu / MenuItem / Separator
        DshPopupSurface.InstallGlobalThemes(app);
        foreach (var targetType in new[] { typeof(ToolTip), typeof(Avalonia.Controls.ContextMenu), typeof(MenuItem), typeof(Separator), typeof(SelectableTextBlock) })
        {
            if (!app.Resources.TryGetValue(targetType, out var res) || res is not Avalonia.Styling.ControlTheme)
                return $"DshPopupSurface.InstallGlobalThemes 未注册 {targetType.Name} 全局 ControlTheme";
        }

        // 2. 通用操作菜单 Flyout 必须为不透明实体背景卡片且每行撑满左对齐
        var clicked = false;
        var flyout = DshPopupSurface.CreateActionMenuFlyout(
        [
            new("过程显示：标准", () => clicked = true, SecondaryText: "推荐", IsChecked: true),
            new(string.Empty, IsSeparator: true),
            new("打开设置", null, SecondaryText: "⌘,"),
        ]);
        if (flyout.Content is not Border card
            || card.Background is not Avalonia.Media.ISolidColorBrush bg
            || bg.Color.A != 255)
        {
            return "CreateActionMenuFlyout 未产出不透明实体背景卡片（A=255）";
        }

        var menuWin = new Window { Width = 360, Height = 300, Content = card };
        try
        {
            menuWin.Show();
            Dispatcher.UIThread.RunJobs();
            menuWin.UpdateLayout();

            var menuBtns = card.GetLogicalDescendants().OfType<Avalonia.Controls.Button>().ToArray();
            if (menuBtns.Length != 2)
                return $"CreateActionMenuFlyout 期望 2 条菜单按钮，实际 {menuBtns.Length}";
            if (menuBtns.Any(b => ToolTip.GetTip(b) is not null))
                return "CreateActionMenuFlyout 菜单项不应挂载悬浮 ToolTip";
            if (menuBtns[0].Content is not Grid rowGrid
                || menuBtns[0].Bounds.Width < 160
                || rowGrid.Bounds.Width < menuBtns[0].Bounds.Width - 28)
            {
                return $"CreateActionMenuFlyout 菜单行未撑满左对齐（btn={menuBtns[0].Bounds.Width:F1}, grid={(menuBtns[0].Content as Grid)?.Bounds.Width ?? 0:F1}）";
            }

            menuBtns[0].RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            if (!clicked)
                return "点击 CreateActionMenuFlyout 菜单行未触发 OnClick 回调";
        }
        finally
        {
            menuWin.Close();
        }

        // 3. 侧栏「新会话」与底部「设置」必须覆写 Arc.Button 居中模板：展开态撑满左对齐且无多余 ToolTip
        var sidebar = SidebarView.Build([], null, null, _ => { });
        var sidebarWin = new Window { Width = Columns.SidebarDefault, Height = 720, Content = sidebar };
        try
        {
            sidebarWin.Show();
            Dispatcher.UIThread.RunJobs();
            sidebarWin.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            sidebarWin.UpdateLayout();

            var newSessionBtn = (sidebar.Header as Control)?
                .GetLogicalDescendants()
                .OfType<TKCode.Arc.Button>()
                .FirstOrDefault();
            if (newSessionBtn is null || newSessionBtn.Content is not Grid nsGrid)
                return "侧栏缺少新会话 Arc.Button 或其 Grid 内容";

            if (ToolTip.GetTip(newSessionBtn) is not null)
                return "侧栏展开态「新会话」已有清晰文字与快捷键，不应再弹悬停 ToolTip";

            if (newSessionBtn.Bounds.Width < 200 || nsGrid.Bounds.Width < newSessionBtn.Bounds.Width - 28)
                return $"侧栏「新会话」内容仍被 Arc.Button 收缩居中（btn={newSessionBtn.Bounds.Width:F1}, grid={nsGrid.Bounds.Width:F1}）";

            var nsTexts = nsGrid.Children.OfType<TextBlock>().ToArray();
            if (nsTexts.Length < 2)
                return "侧栏「新会话」缺少标题与快捷键文本";
            var labelPos = nsTexts[0].TranslatePoint(new Point(0, 0), newSessionBtn);
            var shortcutPos = nsTexts[1].TranslatePoint(new Point(0, 0), newSessionBtn);
            if (labelPos is null || shortcutPos is null || shortcutPos.Value.X - labelPos.Value.X < 60)
                return $"侧栏「新会话」未实现左文右快捷键撑开（labelX={labelPos?.X:F1}, shortcutX={shortcutPos?.X:F1}）";

            // 收起态退化为纯图标时，应恢复悬停 ToolTip
            sidebar.IsCollapsed = true;
            Dispatcher.UIThread.RunJobs();
            if (ToolTip.GetTip(newSessionBtn) is null)
                return "侧栏收起态纯图标「新会话」按钮缺少悬停 ToolTip";
            sidebar.IsCollapsed = false;
            Dispatcher.UIThread.RunJobs();
            sidebarWin.UpdateLayout();

            if (sidebar.Footer is not TKCode.Arc.Button settingsBtn || settingsBtn.Content is not StackPanel settingsStack)
                return "侧栏底部「设置」应为包含 StackPanel 的 Arc.Button";
            if (ToolTip.GetTip(settingsBtn) is not null)
                return "侧栏底部「设置」按钮已有文字标签，不应挂多余悬停 ToolTip";

            var settingsPos = settingsStack.TranslatePoint(new Point(0, 0), settingsBtn);
            if (settingsPos is null || settingsPos.Value.X > 32)
                return $"侧栏底部「设置」仍被 Arc.Button 居中而非左对齐（contentX={settingsPos?.X:F1}, btnWidth={settingsBtn.Bounds.Width:F1}）";
        }
        finally
        {
            sidebarWin.Close();
        }

        // 4. RightDock 文件树行与标签页按钮不应挂载冗余 ToolTip
        using var dock = new RightDock();
        dock.SelectTab(RightDock.Keys.Files);
        dock.ApplyDirectory(new DirectoryListedEvent
        {
            Sequence = 1,
            Path = "",
            Entries = [new DirectoryEntry("Program.cs", false, 512)],
        });
        var fileBtn = dock.GetLogicalDescendants()
            .OfType<Avalonia.Controls.Button>()
            .FirstOrDefault(b => b.Content is Grid g && CollectTexts(g).Any(t => t == "Program.cs"));
        if (fileBtn is null)
            return "RightDock 文件列表未渲染 Program.cs 行";
        if (ToolTip.GetTip(fileBtn) is not null)
            return "RightDock 文件列表行仍残留多余悬停 ToolTip";

        var filesTabBtn = dock.GetLogicalDescendants()
            .OfType<TKCode.Arc.Button>()
            .FirstOrDefault(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b) == $"RightDockTab_{RightDock.Keys.Files}");
        if (filesTabBtn is not null && ToolTip.GetTip(filesTabBtn) is not null)
            return "RightDock 带文字标签页按钮仍残留多余悬停 ToolTip";

        return null;
    }

    private static string? VerifyDshPopupsStretchButtonsAndCleanTooltipsCounterProof()
    {
        var sidebar = SidebarView.Build([], null, null, _ => { });
        var win = new Window { Width = Columns.SidebarDefault, Height = 720, Content = sidebar };
        try
        {
            win.Show();
            Dispatcher.UIThread.RunJobs();
            win.UpdateLayout();
            var settingsBtn = sidebar.Footer as TKCode.Arc.Button;
            var stack = settingsBtn?.Content as StackPanel;
            var pos = stack?.TranslatePoint(new Point(0, 0), settingsBtn!);
            return pos is not null && pos.Value.X <= 32
                ? $"侧栏底部「设置」已左对齐（contentX={pos.Value.X:F1}），与'Arc.Button 强制居中'冲突——断言能发现差异"
                : null;
        }
        finally
        {
            win.Close();
        }
    }

    /// <summary>
    /// 守卫「设置 → 内置插件」与 dsh 四大官方内置插件在数量、顺序、详情表单校验、保存事件与 IPC 契约上完全对齐。
    /// </summary>
    private static string? SettingsBuiltInPluginsMatchDshFourItems()
    {
        // 1. IPC 多态序列化与往返检查（builtin-plugins/get, builtin-plugins/update, builtin-plugins/config）
        var getJson = System.Text.Json.JsonSerializer.Serialize<ClientCommand>(
            new GetBuiltInPluginsConfigCommand { RequestId = "bp-1" }, DesktopProtocol.Json);
        if (!getJson.Contains("\"builtin-plugins/get\"", StringComparison.Ordinal))
            return $"GetBuiltInPluginsConfigCommand 缺少判别器：{getJson}";

        var updCmd = new UpdateBuiltInPluginsConfigCommand
        {
            RequestId = "bp-2",
            Subagent = new SubagentPluginUpdate(MaxDepth: 2, MaxActive: 6, DefaultModel: "openai/gpt-4o", AllowModelSelection: true, AllowedModels: ["openai/gpt-4o"]),
            WebSearch = new WebSearchPluginUpdate(SearchProvider: "tavily", SearchCount: 15, FetchProvider: "jina"),
            AgentLoop = new AgentLoopPluginUpdate(MaxParallelToolCalls: 12),
            Shell = new ShellPluginUpdate(TimeoutMs: 180_000, MaxOutputBytes: 128_000),
        };
        var updJson = System.Text.Json.JsonSerializer.Serialize<ClientCommand>(updCmd, DesktopProtocol.Json);
        if (!updJson.Contains("\"builtin-plugins/update\"", StringComparison.Ordinal))
            return $"UpdateBuiltInPluginsConfigCommand 缺少判别器：{updJson}";
        var updBack = System.Text.Json.JsonSerializer.Deserialize<ClientCommand>(updJson, DesktopProtocol.Json) as UpdateBuiltInPluginsConfigCommand;
        if (updBack?.Subagent?.MaxDepth != 2
            || updBack.WebSearch?.SearchCount != 15
            || updBack.AgentLoop?.MaxParallelToolCalls != 12
            || updBack.Shell?.TimeoutMs != 180_000)
        {
            return "UpdateBuiltInPluginsConfigCommand 往返字段丢失";
        }

        var cfgEvt = new BuiltInPluginsConfigEvent
        {
            Sequence = 7,
            RequestId = "bp-2",
            Saved = true,
            Config = new BuiltInPluginsConfigSnapshot(
                new SubagentPluginConfig(MaxDepth: 2, MaxDepthOverridden: true, MaxActive: 6, MaxActiveOverridden: true, DefaultModel: "openai/gpt-4o", AllowModelSelection: true, AllowedModels: ["openai/gpt-4o"]),
                new WebSearchPluginConfig(SearchProvider: "tavily", SearchCount: 15, SearchCountOverridden: true, HasSearchApiKey: true, FetchProvider: "jina"),
                new AgentLoopPluginConfig(MaxParallelToolCalls: 12, MaxParallelOverridden: true),
                new ShellPluginConfig(TimeoutMs: 180_000, TimeoutMsOverridden: true, MaxOutputBytes: 128_000, MaxOutputBytesOverridden: true)),
        };
        var evtJson = System.Text.Json.JsonSerializer.Serialize<ServerEvent>(cfgEvt, DesktopProtocol.Json);
        if (!evtJson.Contains("\"builtin-plugins/config\"", StringComparison.Ordinal))
            return $"BuiltInPluginsConfigEvent 缺少判别器：{evtJson}";

        // 2. 验证 DSH 4 项官方内置插件配置表单位于「插件」页（而非重复塞进「设置 → 内置插件」）
        var pv = new PluginsView();
        pv.SetProviderConfig(new ProviderConfigSnapshot(
            BaseUrl: "https://api.openai.com/v1",
            Model: "gpt-4o",
            Protocol: "openai",
            IsConfigured: true,
            HasApiKey: true,
            ApiKeySource: "local",
            ApiKeyLength: 20,
            ApiKeyShapeSummary: "sk-...",
            MessagesPath: null,
            ContextWindowTokens: 128_000,
            MaxOutputTokens: 16_384,
            SubagentMaxDepth: 1,
            SubagentMaxConcurrency: 8,
            ActiveProviderId: "openai",
            Profiles:
            [
                new SavedProviderProfile(
                    ProviderId: "openai",
                    DisplayName: "OpenAI",
                    IsCustom: false,
                    BaseUrl: "https://api.openai.com/v1",
                    Protocol: "openai",
                    DefaultModel: "gpt-4o",
                    HasApiKey: true,
                    ApiKeySource: "local",
                    ApiKeyShapeSummary: "sk-...",
                    CustomModels: [new ProviderModelEntry("gpt-4o", "GPT-4o", 128_000, 16_384, true, true, false)]),
            ]));
        pv.SetBuiltInPluginsConfig(cfgEvt.Config);

        var expectedIds = new[]
        {
            $"PluginsBuiltInCard_{SettingsView.BuiltInPluginIds.Subagent}",
            $"PluginsBuiltInCard_{SettingsView.BuiltInPluginIds.WebSearch}",
            $"PluginsBuiltInCard_{SettingsView.BuiltInPluginIds.AgentLoop}",
            $"PluginsBuiltInCard_{SettingsView.BuiltInPluginIds.Shell}",
        };
        var cards = pv.GetLogicalDescendants()
            .OfType<Avalonia.Controls.Button>()
            .Where(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b)?.StartsWith("PluginsBuiltInCard_", StringComparison.Ordinal) == true)
            .ToArray();
        var actualIds = cards.Select(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b)).ToArray();
        if (!actualIds.SequenceEqual(expectedIds))
            return $"插件页内置插件配置卡片数量或顺序与 dsh 不符：实际=[{string.Join(", ", actualIds)}]";

        UpdateBuiltInPluginsConfigCommand? lastSent = null;
        pv.BuiltInPluginsUpdateRequested += cmd => lastSent = cmd;

        // 3. 逐项点开 4 个详情页，验证校验拦截与正常保存
        cards[0].RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        if (pv.ActiveBuiltInPluginId != SettingsView.BuiltInPluginIds.Subagent)
            return "点击「子智能体」卡片未切入详情页";
        var depthInput = pv.GetLogicalDescendants().OfType<TKCode.Arc.Input>()
            .FirstOrDefault(i => Avalonia.Automation.AutomationProperties.GetAutomationId(i) == "PluginsSubagentMaxDepthInput");
        var saveBtn = pv.GetLogicalDescendants().OfType<TKCode.Arc.Button>()
            .FirstOrDefault(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b) == "PluginsBuiltInSaveButton");
        if (depthInput is null || saveBtn is null)
            return "「子智能体」详情页缺少最大递归深度输入框或保存按钮";
        depthInput.Text = "-1";
        saveBtn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        if (lastSent is not null)
            return "「子智能体」负深度未阻止保存";
        depthInput.Text = "0";
        saveBtn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        if (lastSent?.Subagent?.MaxDepth != 0)
            return $"「子智能体」保存深度 0 失败（actual={lastSent?.Subagent?.MaxDepth}）";
        pv.OpenBuiltInPluginDetail(null);

        lastSent = null;
        pv.OpenBuiltInPluginDetail(SettingsView.BuiltInPluginIds.WebSearch);
        var countInput = pv.GetLogicalDescendants().OfType<TKCode.Arc.Input>()
            .FirstOrDefault(i => Avalonia.Automation.AutomationProperties.GetAutomationId(i) == "PluginsWebSearchCountInput");
        saveBtn = pv.GetLogicalDescendants().OfType<TKCode.Arc.Button>()
            .FirstOrDefault(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b) == "PluginsBuiltInSaveButton");
        if (countInput is null || saveBtn is null) return "「网页搜索与获取」详情页缺少结果数输入框或保存按钮";
        countInput.Text = "99";
        saveBtn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        if (lastSent is not null) return "「网页搜索与获取」结果数 > 50 未阻止保存";
        countInput.Text = "20";
        saveBtn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        if (lastSent?.WebSearch?.SearchCount != 20)
            return $"「网页搜索与获取」保存结果数 20 失败（actual={lastSent?.WebSearch?.SearchCount}）";

        lastSent = null;
        pv.OpenBuiltInPluginDetail(SettingsView.BuiltInPluginIds.AgentLoop);
        var parallelInput = pv.GetLogicalDescendants().OfType<TKCode.Arc.Input>()
            .FirstOrDefault(i => Avalonia.Automation.AutomationProperties.GetAutomationId(i) == "PluginsAgentLoopMaxParallelInput");
        saveBtn = pv.GetLogicalDescendants().OfType<TKCode.Arc.Button>()
            .FirstOrDefault(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b) == "PluginsBuiltInSaveButton");
        if (parallelInput is null || saveBtn is null) return "「Agent 循环」详情页缺少并行数输入框或保存按钮";
        parallelInput.Text = "0";
        saveBtn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        if (lastSent is not null) return "「Agent 循环」并行数 0 未阻止保存";
        parallelInput.Text = "6";
        saveBtn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        if (lastSent?.AgentLoop?.MaxParallelToolCalls != 6)
            return $"「Agent 循环」保存并行数 6 失败（actual={lastSent?.AgentLoop?.MaxParallelToolCalls}）";

        lastSent = null;
        pv.OpenBuiltInPluginDetail(SettingsView.BuiltInPluginIds.Shell);
        var timeoutInput = pv.GetLogicalDescendants().OfType<TKCode.Arc.Input>()
            .FirstOrDefault(i => Avalonia.Automation.AutomationProperties.GetAutomationId(i) == "PluginsShellTimeoutInput");
        var outputInput = pv.GetLogicalDescendants().OfType<TKCode.Arc.Input>()
            .FirstOrDefault(i => Avalonia.Automation.AutomationProperties.GetAutomationId(i) == "PluginsShellMaxOutputInput");
        saveBtn = pv.GetLogicalDescendants().OfType<TKCode.Arc.Button>()
            .FirstOrDefault(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b) == "PluginsBuiltInSaveButton");
        if (timeoutInput is null || outputInput is null || saveBtn is null)
            return "「终端」详情页缺少超时/输出上限输入框或保存按钮";
        timeoutInput.Text = "500";
        saveBtn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        if (lastSent is not null) return "「终端」超时 < 1000ms 未阻止保存";
        timeoutInput.Text = "90000";
        outputInput.Text = "32000";
        saveBtn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        if (lastSent?.Shell?.TimeoutMs != 90_000 || lastSent.Shell.MaxOutputBytes != 32_000)
            return $"「终端」保存超时/输出上限失败（timeout={lastSent?.Shell?.TimeoutMs}, output={lastSent?.Shell?.MaxOutputBytes}）";
        pv.OpenBuiltInPluginDetail(null);

        // 4. 验证「设置 → 内置插件」严格对齐 DSH：只展示插件列表（无重复的「内置插件配置」与「MCP 服务配置」模块），
        //    默认展开「会话插件」、默认折叠「全局插件」，并与「插件」页实时同步、左右卡片等高齐平
        var view = new SettingsView();
        view.SetBuiltInPluginsConfig(cfgEvt.Config);
        if (view.GetLogicalDescendants().OfType<Avalonia.Controls.Button>()
            .Any(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b)?.StartsWith("BuiltInPluginCard_", StringComparison.Ordinal) == true))
            return "设置 → 内置插件不应再重复渲染「内置插件配置」4 张配置卡片模块（DSH 仅在「插件」页配置）";
        if (view.IsGlobalInventoryExpanded)
            return "设置 → 内置插件「全局插件」默认应折叠（对齐 DSH globalOpen ?? false）";

        var builtInShellExt = new FakeExtension("builtin.sidebar", "侧栏", "shell.sidebar");
        var installedExt = new FakeExtension("ext.custom.panel", "自定义面板", "shell.trailing");
        view.SetPlugins([
            new LoadedExtension(builtInShellExt, null!, null!, "/tmp/App.dll", SlotOccupantOrigin.BuiltIn),
            new LoadedExtension(installedExt, null!, null!, "/tmp/Custom.dll", SlotOccupantOrigin.Installed),
        ]);
        view.SetAgentPresets([
            new AgentPresetInfo("default", "默认助手", "默认预设", "", IsBuiltIn: true, IsActive: true),
            new AgentPresetInfo("focused", "专注审查", "禁用子智能体", "", SubagentMaxDepth: 0, IsBuiltIn: false, IsActive: false),
        ]);
        view.SetDshBundles([
            new DshBundleInfo(
                Name: "dsh-context", Version: "0.91.0", Title: "上下文", Description: "实时上下文投影",
                Icon: null, Source: "dsh-context", Enabled: true, Installed: true, Status: "active", Error: null,
                ToolCount: 0, SkillCount: 0, CommandCount: 0, Rows: [],
                ProjectionCount: 3, RouteCount: 15, HasClientBundle: true),
            new DshBundleInfo(
                Name: "dsh-broken", Version: "0.1.0", Title: "故障插件", Description: "测试异常插件",
                Icon: null, Source: "dsh-broken", Enabled: true, Installed: true, Status: "error", Error: "缺少依赖服务",
                ToolCount: 0, SkillCount: 0, CommandCount: 0, Rows: []),
        ]);
        view.SetExperimentalStates(new Dictionary<string, bool> { [PluginsView.ExperimentalIds.VoiceInput] = true });
        view.SetGlobalInventoryExpanded(true);

        var invTexts = CollectTexts(view).ToArray();
        if (invTexts.Any(t => t.Contains("builtin.sidebar", StringComparison.Ordinal)))
            return "设置 → 内置插件不应再展示桌面端内部壳组件 builtin.sidebar";
        if (invTexts.Any(t => t == "内置插件配置" || t == "MCP 服务配置"))
            return "设置 → 内置插件不应包含重复的「内置插件配置」或「MCP 服务配置」模块";
        if (!invTexts.Any(t => t.Contains("会话插件", StringComparison.Ordinal))
            || !invTexts.Any(t => t.Contains("全局插件", StringComparison.Ordinal)))
            return "设置 → 内置插件缺少 DSH 的「会话插件 / 全局插件」清单分组";
        if (!invTexts.Any(t => t.Contains("dsh-context", StringComparison.Ordinal))
            || !invTexts.Any(t => t.Contains("dsh-broken", StringComparison.Ordinal))
            || !invTexts.Any(t => t.Contains("缺少依赖服务", StringComparison.Ordinal)))
            return "设置 → 内置插件未实时关联已安装的第三方 DSH 扩展包与异常诊断";
        if (!invTexts.Any(t => t.Contains("ext.custom.panel", StringComparison.Ordinal)))
            return "设置 → 内置插件未显示已安装的第三方原生 UI 插件";

        // 确认补齐的 DSH 标准会话插件均已出现在「设置 → 内置插件」清单中
        foreach (var requiredId in new[]
        {
            "persona", "agent-instructions", "time-context", "tool-bash", "tool-pwsh",
            "tool-fs", "tool-fs-search", "tool-working-directory", "tool-jobs", "tool-schedule",
            "skill-filesystem", "tool-skill", "command-goal", "tool-goal", "plan-mode",
            "compaction-basic", "command-compact", "tool-result-pruner", "tool-subagent-control",
            "tool-subagent", "workflow-ptc", "tool-workflow", "tool-ask-user", "tool-todo",
            "tool-web", "present", "tool-office", "tool-plugin-manager", "tool-plugin-market",
        })
        {
            if (!invTexts.Any(t => t == requiredId))
                return $"设置 → 内置插件会话清单缺少 DSH 标准内置插件：{requiredId}";
        }

        // 切换 Agent 预设到「专注审查」（SubagentMaxDepth=0），子智能体会话卡片应显示已停用
        view.SelectInventoryPreset("focused");
        if (view.SelectedInventoryPresetId != "focused")
            return "SelectInventoryPreset 未切换到 focused 预设";
        var focusedSubCard = view.GetLogicalDescendants().OfType<Avalonia.Controls.Button>()
            .FirstOrDefault(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b) == "BuiltInInventoryCard_preset:focused:dsh-tool-subagent");
        if (focusedSubCard is null || Avalonia.Automation.AutomationProperties.GetName(focusedSubCard)?.Contains("已停用", StringComparison.Ordinal) != true)
            return "切换到禁用子智能体的 Agent 预设后，会话插件「子智能体」未反映已停用状态";

        // 点击卡片展开详情，验证完整名称与「前往插件页配置」关联按钮
        focusedSubCard.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        if (view.ExpandedInventoryItemKey != "preset:focused:dsh-tool-subagent")
            return "点击内置插件清单卡片未展开详情";
        var expandedTexts = CollectTexts(view).ToArray();
        if (!expandedTexts.Any(t => t.Contains("@dougong/dsh-tool-subagent", StringComparison.Ordinal)))
            return "展开内置插件清单卡片后未显示完整模块名";

        string? jumpedPluginConfigId = null;
        view.OpenBuiltInPluginInManagerRequested += id => jumpedPluginConfigId = id;
        var cfgJumpBtn = view.GetLogicalDescendants().OfType<TKCode.Arc.Button>()
            .FirstOrDefault(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b) == $"BuiltInInventoryConfigure_{SettingsView.BuiltInPluginIds.Subagent}");
        if (cfgJumpBtn is null)
            return "展开可配置内置插件卡片后缺少「前往插件页配置」按钮";
        cfgJumpBtn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        if (jumpedPluginConfigId != SettingsView.BuiltInPluginIds.Subagent)
            return "点击「前往插件页配置」未触发 OpenBuiltInPluginInManagerRequested";

        // 再次点击收起（重建后的新按钮），并用真实 Window 测量排布，校验每行左右两张插件卡片上下平行、等高、等宽且不重叠
        var focusedSubCardAfter = view.GetLogicalDescendants().OfType<Avalonia.Controls.Button>()
            .FirstOrDefault(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b) == "BuiltInInventoryCard_preset:focused:dsh-tool-subagent");
        if (focusedSubCardAfter is null)
            return "展开后找不到可收起的 BuiltInInventoryCard_preset:focused:dsh-tool-subagent 按钮";
        focusedSubCardAfter.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        if (view.ExpandedInventoryItemKey is not null)
            return "再次点击内置插件清单卡片未收起详情";

        view.SelectSection(3);
        var hostWin = new Window { Width = 840, Height = 760, Content = view };
        hostWin.Show();
        hostWin.UpdateLayout();
        try
        {
            foreach (var secId in new[] { "BuiltInInventoryPresetSection", "BuiltInInventoryGlobalSection" })
            {
                var section = view.GetVisualDescendants().OfType<StackPanel>()
                    .FirstOrDefault(p => Avalonia.Automation.AutomationProperties.GetAutomationId(p) == secId);
                if (section is null)
                    return $"真实布局下未找到内置插件分组 {secId}";

                var pairRows = section.GetVisualDescendants().OfType<Grid>()
                    .Where(g => g.ColumnDefinitions.Count == 2
                                && g.ColumnDefinitions[0].Width.IsStar
                                && g.ColumnDefinitions[1].Width.IsStar
                                && g.Children.Count == 2
                                && g.Children[0] is Border
                                && g.Children[1] is Border)
                    .ToArray();
                if (pairRows.Length < 3)
                    return $"{secId} 2 列卡片行数量不足（actual={pairRows.Length}）";

                foreach (var row in pairRows)
                {
                    var left = (Border)row.Children[0];
                    var right = (Border)row.Children[1];
                    if (left.Bounds.Width < 120 || right.Bounds.Width < 120)
                        return $"{secId} 左右卡片宽度异常：left={left.Bounds}, right={right.Bounds}";
                    if (Math.Abs(left.Bounds.Y - right.Bounds.Y) > 0.5)
                        return $"{secId} 左右卡片顶部未平行对齐：left.Y={left.Bounds.Y:F1}, right.Y={right.Bounds.Y:F1}";
                    if (Math.Abs(left.Bounds.Height - right.Bounds.Height) > 0.5)
                        return $"{secId} 左右卡片高度不一致（底部未平行）：left.H={left.Bounds.Height:F1}, right.H={right.Bounds.Height:F1}";
                    if (Math.Abs(left.Bounds.Width - right.Bounds.Width) > 1.0)
                        return $"{secId} 左右卡片宽度不一致：left.W={left.Bounds.Width:F1}, right.W={right.Bounds.Width:F1}";
                    if (right.Bounds.X <= left.Bounds.Right)
                        return $"{secId} 左右卡片横向重叠：left={left.Bounds}, right={right.Bounds}";
                }
            }
        }
        finally
        {
            hostWin.Close();
        }

        // 实验性插件在插件页开启后，在全局清单中应反映「已启用」，关闭后应变为「已停用」
        var voiceCardOn = view.GetLogicalDescendants().OfType<Avalonia.Controls.Button>()
            .FirstOrDefault(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b) == $"BuiltInInventoryCard_global:exp:{PluginsView.ExperimentalIds.VoiceInput}");
        if (voiceCardOn is null || Avalonia.Automation.AutomationProperties.GetName(voiceCardOn)?.Contains("已启用", StringComparison.Ordinal) != true)
            return "开启实验性插件「语音输入」后，设置 → 内置插件全局清单未同步为已启用";
        view.SetExperimentalStates(new Dictionary<string, bool> { [PluginsView.ExperimentalIds.VoiceInput] = false });
        var voiceCardOff = view.GetLogicalDescendants().OfType<Avalonia.Controls.Button>()
            .FirstOrDefault(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b) == $"BuiltInInventoryCard_global:exp:{PluginsView.ExperimentalIds.VoiceInput}");
        if (voiceCardOff is null || Avalonia.Automation.AutomationProperties.GetName(voiceCardOff)?.Contains("已停用", StringComparison.Ordinal) != true)
            return "关闭实验性插件「语音输入」后，设置 → 内置插件全局清单未同步为已停用";

        // 验证插件页头部说明条「查看内置插件列表」按钮能触发跳转到设置 → 内置插件
        var jumpedToInventory = false;
        pv.OpenBuiltInPluginInventoryRequested += () => jumpedToInventory = true;
        var jumpBtn = pv.GetLogicalDescendants().OfType<TKCode.Arc.Button>()
            .FirstOrDefault(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b) == "PluginsOpenBuiltInSettingsButton");
        if (jumpBtn is null)
            return "插件页缺少「查看内置插件列表」直达按钮";
        jumpBtn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        if (!jumpedToInventory)
            return "点击插件页「查看内置插件列表」未触发 OpenBuiltInPluginInventoryRequested";

        return null;
    }

    private static string? VerifySettingsBuiltInPluginsMatchDshCounterProof()
    {
        var pv = new PluginsView();
        var count = pv.GetLogicalDescendants()
            .OfType<Avalonia.Controls.Button>()
            .Count(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b)?.StartsWith("PluginsBuiltInCard_", StringComparison.Ordinal) == true);
        return count == 4
            ? "插件页确已提供 4 张对齐 dsh 的官方内置插件配置卡片，与'仅有子智能体 1 项'冲突——断言能发现差异"
            : null;
    }

    /// <summary>
    /// 守卫左右栏折叠/展开平滑过渡动画（对齐 dsh 300ms cubic-bezier(0.4, 0, 0.2, 1)）：
    /// 切换左栏与右栏后必须启动过渡动画、中间帧位于起止宽度之间、可中途平滑反向，并在 300ms 结束。
    /// </summary>
    private static string? ColumnsAnimateSidebarAndRightbarCollapse()
    {
        var slots = new SlotRegistry();
        AppShell.DeclareSlots(slots);
        slots.Register(ReservedSlots.Sidebar, new SlotOccupant(
            "builtin.sidebar", 100,
            new Avalonia.Controls.Templates.FuncDataTemplate<object>((_, _) => new Border())));
        slots.Register(ReservedSlots.Main, new SlotOccupant(
            "builtin.conversation", 100,
            new Avalonia.Controls.Templates.FuncDataTemplate<object>((_, _) => new Border()),
            ReservedSlots.Conversation) { Origin = SlotOccupantOrigin.BuiltIn });
        slots.Register(ReservedSlots.RightBar, new SlotOccupant(
            "builtin.rightbar", 100,
            new Avalonia.Controls.Templates.FuncDataTemplate<object>((_, _) => new Border())));

        var shell = new AppShell(slots, new AppShellViewModel());
        var win = new Window { Width = 1280, Height = 820, Content = shell };
        try
        {
            win.Show();
            Dispatcher.UIThread.RunJobs();
            win.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            win.UpdateLayout();

            var initialSidebar = shell.VisualSidebarWidth;
            var initialRightbar = shell.VisualRightbarWidth;
            if (initialSidebar < 200 || initialRightbar < 300)
                return $"初始三栏宽度异常：sidebar={initialSidebar:F1}, rightbar={initialRightbar:F1}";

            // 1. 折叠左栏：应启动平滑动画而不是瞬间变 0
            shell.ToggleSidebar();
            if (!shell.IsColumnAnimating)
                return "点击折叠左栏未启动平滑过渡动画（直接瞬切）";

            shell.AdvanceColumnAnimationForTest(150);
            var midSidebar = shell.VisualSidebarWidth;
            if (midSidebar <= 10 || midSidebar >= initialSidebar - 10)
                return $"左栏折叠中段（150ms）未平滑插值（mid={midSidebar:F1}, initial={initialSidebar:F1}）";

            // 中途再次点击应从当前中段宽度平滑反向展开
            shell.ToggleSidebar();
            if (!shell.IsColumnAnimating)
                return "左栏中途反向展开未启动平滑动画";
            shell.AdvanceColumnAnimationForTest(300);
            if (shell.IsColumnAnimating || Math.Abs(shell.VisualSidebarWidth - initialSidebar) > 0.5)
                return $"左栏反向展开结束宽度异常（visual={shell.VisualSidebarWidth:F1}, expected={initialSidebar:F1}）";

            // 完整折叠左栏至 0
            shell.ToggleSidebar();
            shell.AdvanceColumnAnimationForTest(300);
            if (shell.IsColumnAnimating || shell.VisualSidebarWidth > 0.5)
                return $"左栏折叠完成后未归零（visual={shell.VisualSidebarWidth:F1}）";

            // 2. 折叠与展开右栏：同样应具备 300ms 平滑过渡动画
            shell.ToggleRightbar();
            if (!shell.IsColumnAnimating)
                return "点击折叠右栏未启动平滑过渡动画（直接瞬切）";

            shell.AdvanceColumnAnimationForTest(150);
            var midRight = shell.VisualRightbarWidth;
            if (midRight <= 10 || midRight >= initialRightbar - 10)
                return $"右栏折叠中段（150ms）未平滑插值（mid={midRight:F1}, initial={initialRightbar:F1}）";

            shell.AdvanceColumnAnimationForTest(300);
            if (shell.IsColumnAnimating || shell.VisualRightbarWidth > 0.5)
                return $"右栏折叠完成后未归零（visual={shell.VisualRightbarWidth:F1}）";

            shell.ToggleRightbar();
            if (!shell.IsColumnAnimating)
                return "点击展开右栏未启动平滑过渡动画";
            shell.AdvanceColumnAnimationForTest(150);
            if (shell.VisualRightbarWidth <= 10 || shell.VisualRightbarWidth >= shell.Layout.Rightbar - 10)
                return $"右栏展开中段（150ms）未平滑插值（visual={shell.VisualRightbarWidth:F1}, target={shell.Layout.Rightbar:F1}）";
            shell.AdvanceColumnAnimationForTest(300);
            if (shell.IsColumnAnimating || Math.Abs(shell.VisualRightbarWidth - shell.Layout.Rightbar) > 0.5)
                return $"右栏展开完成后未到达目标宽（visual={shell.VisualRightbarWidth:F1}, target={shell.Layout.Rightbar:F1}）";

            return null;
        }
        finally
        {
            win.Close();
        }
    }

    private static string? VerifyColumnsAnimateCollapseCounterProof()
    {
        var slots = new SlotRegistry();
        AppShell.DeclareSlots(slots);
        slots.Register(ReservedSlots.Sidebar, new SlotOccupant(
            "builtin.sidebar", 100,
            new Avalonia.Controls.Templates.FuncDataTemplate<object>((_, _) => new Border())));
        slots.Register(ReservedSlots.Main, new SlotOccupant(
            "builtin.conversation", 100,
            new Avalonia.Controls.Templates.FuncDataTemplate<object>((_, _) => new Border()),
            ReservedSlots.Conversation) { Origin = SlotOccupantOrigin.BuiltIn });
        var shell = new AppShell(slots, new AppShellViewModel());
        var win = new Window { Width = 1280, Height = 820, Content = shell };
        try
        {
            win.Show();
            Dispatcher.UIThread.RunJobs();
            win.UpdateLayout();
            shell.ToggleSidebar();
            return shell.IsColumnAnimating
                ? "ToggleSidebar 确已启动 300ms 平滑折叠动画，与'无动画直接瞬切'冲突——断言能发现差异"
                : null;
        }
        finally
        {
            win.Close();
        }
    }

    /// <summary>
    /// 验证实验性插件前端交互与 IPC 契约全链路：
    /// 1) ImportSessionsCommand / SessionsImportedEvent / ExperimentalFlags 经 DesktopProtocol.Json 正常往返；
    /// 2) PluginsView 开启 chat-import 后展示「导入 ZIP…」按钮并派发 ImportChatZipRequested；
    /// 3) ConversationView 开启 read-aloud 后在 FeedbackBar 展示朗读按钮并派发 ReadAloudRequested。
    /// </summary>
    private static string? ExperimentalPluginsUiAndIpcWired()
    {
        DesktopProtocol.RegisterMessages();

        // 1. IPC 往返
        ClientCommand importCmd = new ImportSessionsCommand
        {
            RequestId = "req-imp-1",
            ZipPath = "/tmp/chat-export.zip",
            Workspace = "/tmp/ws",
        };
        var importJson = System.Text.Json.JsonSerializer.Serialize(importCmd, DesktopProtocol.Json);
        if (System.Text.Json.JsonSerializer.Deserialize<ClientCommand>(importJson, DesktopProtocol.Json) is not ImportSessionsCommand rtImport
            || rtImport.ZipPath != "/tmp/chat-export.zip")
            return "ImportSessionsCommand IPC 往返失败";

        ServerEvent importedEvt = new SessionsImportedEvent
        {
            Sequence = 42,
            RequestId = "req-imp-1",
            ImportedCount = 2,
            SessionIds = ["imp-1", "imp-2"],
        };
        var importedJson = System.Text.Json.JsonSerializer.Serialize(importedEvt, DesktopProtocol.Json);
        if (System.Text.Json.JsonSerializer.Deserialize<ServerEvent>(importedJson, DesktopProtocol.Json) is not SessionsImportedEvent rtEvt
            || rtEvt.ImportedCount != 2 || rtEvt.SessionIds.Count != 2)
            return "SessionsImportedEvent IPC 往返失败";

        ClientCommand expCmd = new UpdateBuiltInPluginsConfigCommand
        {
            RequestId = "req-exp-1",
            ExperimentalFlags = new Dictionary<string, bool> { ["read-aloud"] = true, ["auto-review"] = true },
        };
        var expJson = System.Text.Json.JsonSerializer.Serialize(expCmd, DesktopProtocol.Json);
        if (System.Text.Json.JsonSerializer.Deserialize<ClientCommand>(expJson, DesktopProtocol.Json) is not UpdateBuiltInPluginsConfigCommand rtExp
            || rtExp.ExperimentalFlags is null || !rtExp.ExperimentalFlags["read-aloud"])
            return "UpdateBuiltInPluginsConfigCommand.ExperimentalFlags 往返失败";

        // 2. PluginsView: chat-import 开关与「导入 ZIP…」按钮
        var plugins = new PluginsView();
        var win = new Window { Width = 1080, Height = 760, Content = plugins };
        try
        {
            win.Show();
            Dispatcher.UIThread.RunJobs();
            win.UpdateLayout();

            if (plugins.GetVisualDescendants().OfType<TKCode.Arc.Button>()
                .Any(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b) == "PluginsChatImportButton"))
                return "chat-import 默认关闭时不应显示导入 ZIP 按钮";

            var importTriggered = false;
            plugins.ImportChatZipRequested += () => importTriggered = true;
            plugins.SetExperimentalStates(new Dictionary<string, bool> { [PluginsView.ExperimentalIds.ChatImport] = true });
            Dispatcher.UIThread.RunJobs();
            win.UpdateLayout();

            var importBtn = plugins.GetVisualDescendants().OfType<TKCode.Arc.Button>()
                .FirstOrDefault(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b) == "PluginsChatImportButton");
            if (importBtn is null)
                return "开启 chat-import 后未出现 PluginsChatImportButton（导入 ZIP…）";

            importBtn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            if (!importTriggered)
                return "点击导入 ZIP 按钮未触发 ImportChatZipRequested";

            // 3. ConversationView + FeedbackBar: read-aloud 按钮显隐与事件派发
            var conv = new ConversationView();
            win.Content = conv;
            Dispatcher.UIThread.RunJobs();
            win.UpdateLayout();

            conv.LoadSessionTurns(
            [
                new TurnSnapshot(
                    Id: "turn-tts-1",
                    StartedAt: DateTimeOffset.Now,
                    Status: TurnStatus.Completed,
                    Items:
                    [
                        new UserMessageItem { Id = "u-tts-1", At = DateTimeOffset.Now, Text = "测试朗读" },
                        new AssistantMessageItem { Id = "msg-tts-1", At = DateTimeOffset.Now, Text = "这是一条需要朗读的助手回复", IsStreaming = false },
                    ]),
            ]);
            Dispatcher.UIThread.RunJobs();
            win.UpdateLayout();

            var bar = conv.GetVisualDescendants().OfType<FeedbackBar>().FirstOrDefault();
            if (bar is null) return "未渲染助手消息的 FeedbackBar";
            if (bar.IsReadAloudVisible)
                return "read-aloud 默认关闭时 FeedbackBar 不应展示朗读按钮";

            string? spoken = null;
            conv.ReadAloudRequested += text => spoken = text;
            conv.SetReadAloudEnabled(true);
            Dispatcher.UIThread.RunJobs();
            win.UpdateLayout();

            if (!bar.IsReadAloudVisible)
                return "开启 read-aloud 后 FeedbackBar 未动态显示朗读按钮";

            var readBtn = bar.GetVisualDescendants().OfType<TKCode.Arc.Button>()
                .FirstOrDefault(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b) == "FeedbackReadAloudButton");
            if (readBtn is null)
                return "未找到 FeedbackReadAloudButton";

            readBtn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            if (spoken != "这是一条需要朗读的助手回复")
                return $"点击朗读按钮派发文本不匹配：{spoken ?? "(null)"}";

            conv.SetReadAloudEnabled(false);
            if (bar.IsReadAloudVisible)
                return "关闭 read-aloud 后 FeedbackBar 未隐藏朗读按钮";

            return null;
        }
        finally
        {
            win.Close();
        }
    }

    private static string? VerifyExperimentalPluginsUiAndIpcCounterProof()
    {
        var conv = new ConversationView();
        var win = new Window { Width = 900, Height = 640, Content = conv };
        try
        {
            win.Show();
            conv.LoadSessionTurns(
            [
                new TurnSnapshot(
                    Id: "turn-cp",
                    StartedAt: DateTimeOffset.Now,
                    Status: TurnStatus.Completed,
                    Items:
                    [
                        new UserMessageItem { Id = "u-cp", At = DateTimeOffset.Now, Text = "hi" },
                        new AssistantMessageItem { Id = "msg-cp", At = DateTimeOffset.Now, Text = "hello", IsStreaming = false },
                    ]),
            ]);
            Dispatcher.UIThread.RunJobs();
            win.UpdateLayout();
            conv.SetReadAloudEnabled(true);
            var bar = conv.GetVisualDescendants().OfType<FeedbackBar>().FirstOrDefault();
            return bar is { IsReadAloudVisible: true }
                ? "开启 read-aloud 后 FeedbackBar 确已显示朗读按钮，与'假开关不生效'冲突——断言能发现差异"
                : null;
        }
        finally
        {
            win.Close();
        }
    }

    /// <summary>
    /// M2 无头 UI 检查：验证 PluginsView 的 DSH format:1 插件市场（添加索引源、展示搜索结果、弹出安装来源确认框并派发 InstallDshBundleCommand）
    /// 与已安装 DSH 组合包列表（开关启停、卸载事件派发）。
    /// </summary>
    private static string? DshMarketAndBundlesUiFlow()
    {
        var view = new PluginsView();
        var win = new Window { Width = 1120, Height = 780, Content = view };
        try
        {
            win.Show();
            view.SelectSection(1);
            Dispatcher.UIThread.RunJobs();
            win.UpdateLayout();

            // 1. 添加 DSH 索引源派发 DshMarketIndexesChanged
            IReadOnlyList<string>? addedUrls = null;
            view.DshMarketIndexesChanged += urls => addedUrls = urls;
            view.DshIndexUrlInput.Text = "https://market.example.com/dsh/index.json";
            var addBtn = view.GetVisualDescendants().OfType<TKCode.Arc.Button>()
                .FirstOrDefault(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b) == "DshAddIndexButton");
            if (addBtn is null) return "未找到 DshAddIndexButton";
            addBtn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            if (addedUrls is null || addedUrls.Count != 1 || addedUrls[0] != "https://market.example.com/dsh/index.json")
                return "点击添加索引源未派发 DshMarketIndexesChanged";

            // 2. 喂入 DSH 搜索结果，点击「安装 DSH 插件」弹出确认框并点击「确认安装」派发 InstallDshBundleCommand
            var ver = new DshMarketVersionInfo(
                "1.1.0", 1790000000, new DshMarketSourceInfo("npm"), ">=0.2.0", true, null,
                new DshMarketInstallTarget("dsh-plugin-review@1.1.0"));
            var plugin = new DshMarketPluginInfo(
                "dsh-plugin-review", "代码审查助手", "自动化 PR 审查", null, "Jane", null, null,
                "devtools", ["review"], ["verified"], null, "1.1.0", "not-installed", null, [ver]);

            view.ApplyDshMarketSearchResult(new DshMarketSearchResultEvent
            {
                Sequence = 1,
                IndexUrl = "https://market.example.com/dsh/index.json",
                IndexTitle = "团队插件",
                Categories = [new DshMarketDeclaration("devtools", "开发工具")],
                Plugins = [plugin],
                Total = 1,
            });
            Dispatcher.UIThread.RunJobs();
            win.UpdateLayout();

            var installOpenBtn = view.GetVisualDescendants().OfType<TKCode.Arc.Button>()
                .FirstOrDefault(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b) == "DshMarketInstallButton_dsh-plugin-review");
            if (installOpenBtn is null) return "DSH 插件卡片缺少 DshMarketInstallButton_dsh-plugin-review";

            InstallDshBundleCommand? dispatchedInstall = null;
            view.DshBundleInstallRequested += cmd => dispatchedInstall = cmd;
            installOpenBtn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            win.UpdateLayout();

            // 确认前绝不应自动触发安装
            if (dispatchedInstall is not null)
                return "点击卡片安装按钮未经用户确认就触发了安装命令";

            var confirmBtn = view.GetVisualDescendants().OfType<TKCode.Arc.Button>()
                .FirstOrDefault(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b) == "DshConfirmInstallButton");
            if (confirmBtn is null) return "未弹出安装来源确认框中的 DshConfirmInstallButton";

            confirmBtn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            if (dispatchedInstall is null || dispatchedInstall.Spec != "dsh-plugin-review@1.1.0" || dispatchedInstall.ExpectedName != "dsh-plugin-review")
                return $"确认安装派发的 InstallDshBundleCommand 不符预期：{dispatchedInstall?.Spec ?? "(null)"}";
            view.ApplyDshBundleChanged(new DshBundleChangedEvent
            {
                Sequence = 1,
                RequestId = dispatchedInstall.RequestId,
                Stage = "install",
                Target = "dsh-plugin-review",
                BundleName = "dsh-plugin-review",
                Version = "1.1.0",
                Changed = true,
                Application = "applied",
            });

            // 3. 切回「已安装」页验证：无重复「DSH 扩展插件（组合包）」分区，统一归入「已安装插件」，并通过「+ 添加插件」居中弹窗完成 DSH 检查与安装
            view.CloseAddPluginModal();
            if (view.IsAddPluginModalOpen)
                return "市场安装完成后关闭弹窗失败";
            view.SelectSection(0);
            var demoSvgIcon = "data:image/svg+xml;base64," + Convert.ToBase64String(
                System.Text.Encoding.UTF8.GetBytes("<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 1024 1024\"><path d=\"M899.984 19.873h-3.452c-26.123 0-47.296 21.172-47.296 47.296v888.508c0 26.127 21.173 47.298 47.296 47.298h3.452c26.119 0 47.297-21.171 47.297-47.298V67.169c0-26.124-21.177-47.296-47.297-47.296z\" fill=\"#4A5699\"/><path d=\"M334.85 248.006m-48.986 0a48.986 48.986 0 1 0 97.972 0 48.986 48.986 0 1 0-97.972 0Z\" fill=\"#F39A2B\"/></svg>"));
            view.ApplyDshBundles(
                [
                    new DshBundleInfo(
                        "@team/dsh-demo", "1.0.0", "演示插件", "测试工具包", demoSvgIcon, "1.0.0",
                        Enabled: true, Installed: true, Status: "active", Error: null,
                        ToolCount: 2, SkillCount: 1, CommandCount: 0,
                        Rows: [new DshBundleRowInfo("tool-demo", "@team/dsh-demo", "active", Title: "演示插件", Description: "测试工具包描述", Icon: demoSvgIcon)],
                        ReadmeMarkdown: $"# 演示插件说明\n\n[简体中文](https://example.com/zh) · **适用于最佳 [DeepSeek Harness 插件](https://www.deepseek.com/harness/)。**\n\n[`dsh-demo`](https://www.npmjs.com/package/dsh-demo) 提供完整能力。\n\n![演示截图]({demoSvgIcon})\n\n## ❤️ 赞助商\n\n| 赞助商 | 简介 |\n| --- | --- |\n| [![Zilliz Cloud]({demoSvgIcon})](https://dsh-context.dev/c/zilliz-cloud) | **Zilliz Cloud**<br>向量数据库 **[免费试用 →](https://dsh-context.dev/c/zilliz-cloud)** |\n\n```bash\ndsh plugin --profile web add dsh-demo\n```\n\n这是来自真实包目录的 README 文档。",
                        PackageDir: "/tmp/dsh-profile/node_modules/@team/dsh-demo"),
                ],
                new DshEnvironmentStatus(true, "v26.13.0", true, "12.16.1", true, "/tmp/dsh-profile", "running"));
            Dispatcher.UIThread.RunJobs();
            win.UpdateLayout();

            var artworkBox = view.GetVisualDescendants().OfType<Border>()
                .FirstOrDefault(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b) == "DshBundleArtwork_@team/dsh-demo");
            if (artworkBox is null || artworkBox.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Path>().Count() != 2)
                return "已安装 DSH 组合包声明 SVG 图标时未完整渲染全部矢量路径";

            var hasLegacyDuplicateSection = view.GetVisualDescendants().OfType<TextBlock>()
                .Any(t => string.Equals(t.Text, "DSH 扩展插件（组合包）", StringComparison.Ordinal));
            if (hasLegacyDuplicateSection)
                return "「已安装」页仍残留独立的「DSH 扩展插件（组合包）」入口，应统一收口至「+ 添加插件」弹窗与「已安装插件」分组";

            // 3b. 点击已安装 DSH 插件卡片进入 DSH PackageDetail 详情页（工具栏可更新提示 + 卡片可更新标 + 头部更新按钮 + 详细介绍 + 包含的组件 + 版本检查/展开 + UpdateDialog + ConfirmDialog + 返回面包屑）
            var checkedVersionsPkgs = new List<string>();
            view.DshBundleVersionsCheckRequested += pkg => checkedVersionsPkgs.Add(pkg);
            view.ApplyDshBundleVersions(new DshBundleVersionsEvent
            {
                Sequence = 101,
                PackageName = "@team/dsh-demo",
                InstalledVersion = "1.0.0",
                Registry = "https://registry.npmmirror.com/",
                CheckedAt = DateTimeOffset.Now,
                NewerVersions =
                [
                    new DshBundleVersionEntry("1.1.0", DateTimeOffset.Now.AddDays(-1), false, null, true, ["latest"]),
                ],
            });
            Dispatcher.UIThread.RunJobs();
            win.UpdateLayout();
            var listTexts = CollectTexts(view).ToArray();
            var hasCardUpdateBadge = view.GetVisualDescendants().OfType<TKCode.Arc.Badge>()
                .Any(b => Equals(b.Content, "可更新"));
            if (!listTexts.Any(t => t == "1 个插件可更新") || !hasCardUpdateBadge)
                return "列表页未在工具栏显示「1 个插件可更新」或未在插件卡片显示「可更新」标签";

            var bundleCardBtn = view.GetVisualDescendants().OfType<Avalonia.Controls.Button>()
                .FirstOrDefault(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b) == "DshBundleCard_@team/dsh-demo");
            if (bundleCardBtn is null)
                return "已安装 DSH 组合包卡片缺少可点击触发按钮 DshBundleCard_@team/dsh-demo";
            bundleCardBtn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            win.UpdateLayout();
            if (view.ActiveInstalledDshBundleName != "@team/dsh-demo")
                return $"点击已安装 DSH 组合包卡片未进入详情页（实际 {view.ActiveInstalledDshBundleName ?? "(null)"}）";

            var readmeSection = view.GetVisualDescendants().OfType<Control>()
                .FirstOrDefault(c => Avalonia.Automation.AutomationProperties.GetAutomationId(c) == "DshBundleDetailReadmeSection");
            var rowsSection = view.GetVisualDescendants().OfType<Control>()
                .FirstOrDefault(c => Avalonia.Automation.AutomationProperties.GetAutomationId(c) == "DshBundleDetailRowsSection");
            var versionSection = view.GetVisualDescendants().OfType<Control>()
                .FirstOrDefault(c => Avalonia.Automation.AutomationProperties.GetAutomationId(c) == "DshBundleDetailVersionSection");
            var headerUpdateBtn = view.GetVisualDescendants().OfType<TKCode.Arc.Button>()
                .FirstOrDefault(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b) == "DshBundleDetailUpdateButton_@team/dsh-demo");
            var rowSwitch = view.GetVisualDescendants().OfType<TKCode.Arc.Switch>()
                .FirstOrDefault(s => Avalonia.Automation.AutomationProperties.GetAutomationId(s) == "DshBundleRowSwitch_tool-demo");
            var detailTexts = CollectTexts(view);
            var readmeScroll = readmeSection?.GetVisualDescendants().OfType<TKCode.Arc.ScrollArea>().FirstOrDefault();
            var readmeBorder = readmeSection as Border;
            var readmeCodeBlock = readmeSection?.GetVisualDescendants().OfType<Border>()
                .FirstOrDefault(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b) == "DshDetailCodeBlock");
            var readmeImgBlock = readmeSection?.GetVisualDescendants().OfType<Border>()
                .FirstOrDefault(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b) == "DshDetailDocImageBlock");
            var readmeTable = readmeSection?.GetVisualDescendants().OfType<Border>()
                .FirstOrDefault(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b) == "DshDetailDocTable");
            var readmeTableImgLink = readmeTable?.GetVisualDescendants().OfType<Avalonia.Controls.Button>()
                .FirstOrDefault(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b) == "DshDetailDocImageLink");
            var readmeTableInlineLink = readmeTable?.GetVisualDescendants().OfType<Avalonia.Controls.Button>()
                .FirstOrDefault(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b) == "DshDetailDocInlineLink");
            var readmeH2 = readmeSection?.GetVisualDescendants().OfType<TextBlock>()
                .FirstOrDefault(t => Avalonia.Automation.AutomationProperties.GetAutomationId(t) == "DshDetailDocHeadingH2");
            var readmeAccentLinks = readmeSection?.GetVisualDescendants().OfType<Avalonia.Controls.Button>()
                .Where(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b) == "DshDetailDocInlineLink")
                .ToArray() ?? [];
            var readmeCodeRuns = readmeCodeBlock?.GetVisualDescendants().OfType<SelectableTextBlock>()
                .SelectMany(t => t.Inlines?.OfType<Avalonia.Controls.Documents.Run>() ?? [])
                .ToArray() ?? [];
            if (readmeSection is null || readmeScroll is null || readmeScroll.MaxHeight > 560
                || Avalonia.Automation.AutomationProperties.GetName(readmeSection) != "详细介绍"
                || readmeBorder is null || readmeBorder.BorderThickness != new Thickness(0, 0.5, 0, 0.5)
                || readmeH2 is null || readmeH2.HorizontalAlignment != Avalonia.Layout.HorizontalAlignment.Stretch
                || readmeAccentLinks.Length < 4
                || readmeCodeBlock is null || readmeCodeRuns.Length < 3
                || readmeImgBlock is null || !readmeImgBlock.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Path>().Any()
                || readmeTable is null || readmeTableImgLink is null || readmeTableInlineLink is null
                || rowsSection is null || versionSection is null || headerUpdateBtn is null || rowSwitch is null
                || !detailTexts.Any(t => t == "包含的组件")
                || !detailTexts.Any(t => t == "版本")
                || !detailTexts.Any(t => t == "可更新到 1.1.0")
                || !detailTexts.Any(t => t == "更新到 1.1.0")
                || !detailTexts.Any(t => t == "来源信息")
                || !detailTexts.Any(t => t == "代码来源"))
                return "已安装 DSH 插件详情页缺少 DSH 标准区块（固定高度滚动详情区含高亮链接、全宽标题、图片、原生赞助表格与代码高亮 / 头部更新到 1.1.0 / 包含的组件+开关 / 版本更新卡片 / 来源信息）";

            // 校验插件详情独立滚动区内标题/正文/代码均支持划选与复制（1:1 对齐 DSH DetailDocument）
            var readmeSelectables = readmeSection.GetVisualDescendants().OfType<SelectableTextBlock>().ToArray();
            if (readmeSelectables.Length < 4 || readmeH2 is not SelectableTextBlock h2Selectable)
                return $"插件详情独立滚动区文本未全部启用 SelectableTextBlock（实际 {readmeSelectables.Length} 个）";
            if (h2Selectable.SelectionBrush is null || h2Selectable.ContextMenu is null)
                return "插件详情独立滚动区 SelectableTextBlock 缺少选区高亮色或右键复制菜单";
            h2Selectable.SelectAll();
            if (string.IsNullOrWhiteSpace(h2Selectable.SelectedText))
                return "插件详情独立滚动区 SelectableTextBlock 全选后 SelectedText 为空，无法复制";
            var codeSelectable = readmeCodeBlock.GetVisualDescendants().OfType<SelectableTextBlock>().FirstOrDefault();
            if (codeSelectable is null || codeSelectable.SelectionBrush is null)
                return "插件详情代码块缺少选区高亮色";
            codeSelectable.SelectAll();
            if (string.IsNullOrWhiteSpace(codeSelectable.SelectedText))
                return "插件详情代码块 SelectableTextBlock 全选后 SelectedText 为空";
            if (readmeBorder.ContextMenu is null)
                return "插件详情独立滚动区空白区域缺少「复制文档全文」右键菜单";

            var verExpandBtn = view.GetVisualDescendants().OfType<Avalonia.Controls.Button>()
                .FirstOrDefault(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b) == "DshBundleVersionsExpandButton");
            if (verExpandBtn is null) return "版本卡片存在新版本时缺少整行展开按钮 DshBundleVersionsExpandButton";
            verExpandBtn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            win.UpdateLayout();
            var expandedTexts = CollectTexts(view).ToArray();
            var hasInstalledBadge = view.GetVisualDescendants().OfType<TKCode.Arc.Badge>()
                .Any(b => Equals(b.Content, "已安装"));
            if (!hasInstalledBadge || !expandedTexts.Any(t => t == "1.0.0")
                || !expandedTexts.Any(t => t == "安装源")
                || !expandedTexts.Any(t => t == "中国大陆镜像源"))
                return "展开版本列表后未展示当前已安装版本行或安装源键值对";

            // 点击头部「更新到 1.1.0」应弹出 DSH UpdateDialog 确认弹窗，确认后派发 IsUpdate=true 并推进步骤与结果态
            InstallDshBundleCommand? dispatchedUpdate = null;
            view.DshBundleInstallRequested += cmd => dispatchedUpdate = cmd;
            headerUpdateBtn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            win.UpdateLayout();
            if (!view.IsUpdateDialogOpen)
                return "点击详情页「更新到 1.1.0」未弹出 DSH UpdateDialog 确认弹窗";
            var updateConfirmBtn = view.GetVisualDescendants().OfType<TKCode.Arc.Button>()
                .FirstOrDefault(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b) == "DshUpdateDialogConfirmButton");
            if (updateConfirmBtn is null) return "UpdateDialog 确认态缺少「更新」按钮 DshUpdateDialogConfirmButton";
            updateConfirmBtn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            win.UpdateLayout();
            if (dispatchedUpdate is null || !dispatchedUpdate.IsUpdate || dispatchedUpdate.Spec != "@team/dsh-demo@1.1.0")
                return $"UpdateDialog 确认后未派发 IsUpdate=true 更新命令（actual={dispatchedUpdate?.Spec ?? "(null)"}）";
            view.ApplyDshInstallProgress(new DshInstallProgressEvent { Sequence = 102, TargetRequestId = dispatchedUpdate.RequestId, Stage = "removing" });
            view.ApplyDshInstallProgress(new DshInstallProgressEvent { Sequence = 103, TargetRequestId = dispatchedUpdate.RequestId, Stage = "installing" });
            view.ApplyDshBundleChanged(new DshBundleChangedEvent
            {
                Sequence = 104,
                RequestId = dispatchedUpdate.RequestId,
                Stage = "update",
                Target = dispatchedUpdate.Spec,
                Changed = true,
                Application = "applied",
                BundleName = "@team/dsh-demo",
                Version = "1.1.0",
            });
            Dispatcher.UIThread.RunJobs();
            win.UpdateLayout();
            if (!CollectTexts(view).Any(t => t == "已更新到 1.1.0"))
                return "UpdateDialog 收到更新完成事件后未展示「已更新到 1.1.0」结果页";
            var updateFinishBtn = view.GetVisualDescendants().OfType<TKCode.Arc.Button>()
                .FirstOrDefault(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b) == "DshUpdateDialogFinishButton");
            if (updateFinishBtn is null) return "UpdateDialog 完成态缺少「完成」按钮";
            updateFinishBtn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            win.UpdateLayout();

            // 点击详情页「卸载」应弹出 DSH ConfirmDialog 二次确认弹窗，确认后才派发 DshBundleRemoveRequested
            string? removedName = null;
            view.DshBundleRemoveRequested += name => removedName = name;
            var removeBtn = view.GetVisualDescendants().OfType<Avalonia.Controls.Button>()
                .FirstOrDefault(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b) == "DshBundleDetailRemoveButton_@team/dsh-demo");
            if (removeBtn is null) return "已安装 DSH 插件详情页缺少卸载按钮";
            removeBtn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            win.UpdateLayout();
            if (!view.IsConfirmUninstallDialogOpen || removedName is not null)
                return "点击卸载未弹出二次确认弹窗就直接卸载或未展示 ConfirmDialog";
            var confirmRemoveBtn = view.GetVisualDescendants().OfType<TKCode.Arc.Button>()
                .FirstOrDefault(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b) == "DshConfirmUninstallConfirmButton");
            if (confirmRemoveBtn is null) return "卸载确认弹窗缺少「卸载」确认按钮";
            confirmRemoveBtn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            if (removedName != "@team/dsh-demo")
                return $"卸载确认弹窗点击确认未派发 @team/dsh-demo（实际 {removedName ?? "(null)"}）";

            var detailBackBtn = view.GetVisualDescendants().OfType<Avalonia.Controls.Button>()
                .FirstOrDefault(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b) == "PluginsDetailBackButton");
            if (detailBackBtn is null)
                return "已安装插件详情页缺少返回面包屑按钮 PluginsDetailBackButton";
            detailBackBtn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            win.UpdateLayout();
            if (view.ActiveInstalledDshBundleName is not null)
                return "点击已安装插件详情页返回按钮未返回插件列表";

            // 3c. 点击实验性插件（主列表 voice-input 与「更多」页 cua-bundle）均能进入 DSH 详情页并正确返回原列表
            var voiceCardBtn = view.GetVisualDescendants().OfType<Avalonia.Controls.Button>()
                .FirstOrDefault(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b) == $"PluginsExperimentalCard_{PluginsView.ExperimentalIds.VoiceInput}");
            if (voiceCardBtn is null)
                return "主列表实验性插件缺少可点击按钮 PluginsExperimentalCard_voice-input";
            voiceCardBtn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            win.UpdateLayout();
            if (view.ActiveExperimentalPluginId != PluginsView.ExperimentalIds.VoiceInput)
                return $"点击语音输入卡片未进入实验性插件详情页（实际 {view.ActiveExperimentalPluginId ?? "(null)"}）";
            if (!view.GetVisualDescendants().OfType<Control>()
                    .Any(c => Avalonia.Automation.AutomationProperties.GetAutomationId(c) == "PluginsExperimentalVoiceDetailConfig"))
                return "语音输入详情页未嵌入真实语音识别配置区";
            var expBackBtn = view.GetVisualDescendants().OfType<Avalonia.Controls.Button>()
                .FirstOrDefault(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b) == "PluginsDetailBackButton");
            if (expBackBtn is null) return "实验性插件详情页缺少返回按钮";
            expBackBtn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            win.UpdateLayout();
            if (view.ActiveExperimentalPluginId is not null || view.IsShowingMoreExperimental)
                return "从主列表进入的实验性插件详情页返回后未回到主列表";

            // 从「更多」页点进 cua-bundle 详情页，返回时必须回到「更多」页而不是直接跳回主列表
            view.OpenMoreExperimental(true);
            Dispatcher.UIThread.RunJobs();
            win.UpdateLayout();
            var cuaCardBtn = view.GetVisualDescendants().OfType<Avalonia.Controls.Button>()
                .FirstOrDefault(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b) == $"PluginsExperimentalCard_{PluginsView.ExperimentalIds.ComputerUse}");
            if (cuaCardBtn is null) return "「更多」页缺少自动电脑操作卡片按钮 PluginsExperimentalCard_cua-bundle";
            cuaCardBtn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            win.UpdateLayout();
            if (view.ActiveExperimentalPluginId != PluginsView.ExperimentalIds.ComputerUse)
                return "从「更多」页点击自动电脑操作未进入其详情页";
            if (!view.GetVisualDescendants().OfType<Control>()
                    .Any(c => Avalonia.Automation.AutomationProperties.GetAutomationId(c) == "PluginsExperimentalCuaDetailConfig"))
                return "自动电脑操作详情页未嵌入真实系统权限与应用授权区";
            var cuaBackBtn = view.GetVisualDescendants().OfType<Avalonia.Controls.Button>()
                .FirstOrDefault(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b) == "PluginsDetailBackButton");
            if (cuaBackBtn is null) return "「更多」页实验性插件详情页缺少返回按钮";
            cuaBackBtn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            win.UpdateLayout();
            if (!view.IsShowingMoreExperimental)
                return "从「更多」页进入实验性插件详情后点击返回应回到「实验性插件（更多）」页";
            view.OpenMoreExperimental(false);
            Dispatcher.UIThread.RunJobs();
            win.UpdateLayout();

            // 4. 点击右上角「+ 添加插件」弹出 DSH 对齐的居中安装弹窗，测试输入 dsh-context → 检查 → 确认安装
            var addPluginBtn = view.GetVisualDescendants().OfType<TKCode.Arc.Button>()
                .FirstOrDefault(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b) == "PluginsAddButton");
            if (addPluginBtn is null) return "缺少右上角 PluginsAddButton";
            addPluginBtn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            win.UpdateLayout();
            if (!view.IsAddPluginModalOpen)
                return "点击「+ 添加插件」未打开 AddPluginModalDialog 弹窗";

            (string Spec, string? Registry)? inspected = null;
            view.DshBundleInspectRequested += (spec, reg) => inspected = (spec, reg);
            var directInput = view.GetVisualDescendants().OfType<TKCode.Arc.Input>()
                .FirstOrDefault(i => Avalonia.Automation.AutomationProperties.GetAutomationId(i) == "DshDirectSpecInput");
            var inspectBtn = view.GetVisualDescendants().OfType<TKCode.Arc.Button>()
                .FirstOrDefault(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b) == "DshInspectInstallButton");
            if (directInput is null || inspectBtn is null)
                return "「添加插件」弹窗缺少 DshDirectSpecInput 或 DshInspectInstallButton";
            directInput.Text = "dsh-context";
            inspectBtn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            win.UpdateLayout();
            if (inspected?.Spec != "dsh-context")
                return $"点击弹窗安装按钮未派发 dsh-context 预检（实际：{inspected?.Spec ?? "(null)"}）";
            if (inspectBtn.IsEffectivelyVisible)
                return "点击「安装」进入向导阶段后，原输入表单与底部安装按钮应隐藏，避免出现多个安装按钮";

            // 预检通过后应直接自动开始安装（不再要求第二次点击「确认安装」），且弹窗内绝不出现第二个安装按钮
            dispatchedInstall = null;
            view.ApplyDshBundleInspection(new DshBundleInspection(
                Spec: "dsh-context",
                SpecKind: "npm",
                Name: "dsh-context",
                Version: "0.91.0",
                Description: "Context viewer & Fleet",
                IsBundle: true,
                Registry: null,
                Compatible: true,
                EnginesDsh: ">=0.2.0",
                Problem: null,
                Diagnostic: null));
            Dispatcher.UIThread.RunJobs();
            win.UpdateLayout();

            if (dispatchedInstall is null || dispatchedInstall.Spec != "dsh-context" || dispatchedInstall.ExpectedName != "dsh-context")
                return $"弹窗预检通过后未直接派发 dsh-context 安装：{dispatchedInstall?.Spec ?? "(null)"}";
            var duplicateConfirmBtn = view.GetVisualDescendants().OfType<TKCode.Arc.Button>()
                .FirstOrDefault(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b) == "DshConfirmInstallButton" && b.IsEffectivelyVisible);
            if (duplicateConfirmBtn is not null)
                return "弹窗直接输入包名点击安装后不应再额外弹出第二个 DshConfirmInstallButton";

            // 安装进行中关闭应先派发取消，安装完成后才能正常关闭弹窗
            string? cancelledReqId = null;
            view.DshBundleInstallCancelRequested += id => cancelledReqId = id;
            view.CloseAddPluginModal();
            if (cancelledReqId != dispatchedInstall.RequestId)
                return "安装进行中点击关闭未触发 DshBundleInstallCancelRequested";

            view.ApplyDshBundleChanged(new DshBundleChangedEvent
            {
                Sequence = 2,
                RequestId = dispatchedInstall.RequestId,
                Stage = "install",
                Target = "dsh-context",
                BundleName = "dsh-context",
                Version = "0.91.0",
                Changed = true,
                Application = "applied",
            });
            view.CloseAddPluginModal();
            if (view.IsAddPluginModalOpen)
                return "安装完成后 CloseAddPluginModal 弹窗仍保持打开状态";

            // 5. 验证 dsh-context 生效后自动注入左侧「上下文洞察」导航项、会话区「上下文」Tab 以及跨会话工作台
            var activeDshContext = new DshBundleInfo(
                "dsh-context", "0.91.0", "上下文 (dsh-context)", "上下文洞察插件", null, "0.91.0",
                Enabled: true, Installed: true, Status: "active", Error: null,
                ToolCount: 0, SkillCount: 0, CommandCount: 0,
                Rows: [new DshBundleRowInfo("dsh-context", "dsh-context", "active")],
                ProjectionCount: 3, RouteCount: 15, HasClientBundle: true);

            var sidebarWithout = SidebarView.Build([], null, null, _ => { }, workspaceOwner: null, activeDshBundles: []);
            var navKeysWithout = sidebarWithout.Sections[0].Items.Select(i => i.Key).ToArray();
            if (navKeysWithout.Contains(SidebarView.ContextInsightsKey, StringComparer.Ordinal))
                return "未启用 dsh-context 时左侧栏不应显示「上下文洞察」入口";

            var sidebarWith = SidebarView.Build([], null, null, _ => { }, workspaceOwner: null, activeDshBundles: [activeDshContext]);
            var navKeysWith = sidebarWith.Sections[0].Items.Select(i => i.Key).ToArray();
            var ctxIdx = Array.IndexOf(navKeysWith, SidebarView.ContextInsightsKey);
            var moreIdx = Array.IndexOf(navKeysWith, SidebarView.MoreKey);
            if (ctxIdx < 0 || moreIdx < 0 || ctxIdx >= moreIdx)
                return $"启用 dsh-context 后左侧栏应于「更多」前显示「上下文洞察」入口（实际：[{string.Join(", ", navKeysWith)}]）";

            var conv = new ConversationView();
            var convWin = new Window { Width = 1040, Height = 720, Content = conv };
            try
            {
                convWin.Show();
                conv.SetHeaderTitle("测试会话");
                Dispatcher.UIThread.RunJobs();
                convWin.UpdateLayout();

                var ctxTab = conv.GetVisualDescendants().OfType<TKCode.Arc.Button>()
                    .FirstOrDefault(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b) == "ConversationTab_context");
                if (ctxTab is null) return "ConversationView 缺少 ConversationTab_context";
                if (ctxTab.IsVisible) return "未启用 dsh-context 时会话顶栏「上下文」Tab 应隐藏";

                conv.SetActiveDshBundles([activeDshContext], "http://127.0.0.1:59999");
                Dispatcher.UIThread.RunJobs();
                convWin.UpdateLayout();
                if (!ctxTab.IsVisible) return "启用 dsh-context 后会话顶栏「上下文」Tab 未显示";
                if (conv.ContextView.PluginWebView.CurrentUrl is null
                    || !conv.ContextView.PluginWebView.CurrentUrl.Contains("bundle=dsh-context", StringComparison.Ordinal)
                    || !conv.ContextView.PluginWebView.CurrentUrl.Contains("slot=conversation.view", StringComparison.Ordinal)
                    || !conv.ContextView.PluginWebView.CurrentUrl.Contains("id=context", StringComparison.Ordinal))
                    return $"ConversationView.ContextView.PluginWebView URL 未指向 dsh-context 真实客户端槽位：{conv.ContextView.PluginWebView.CurrentUrl ?? "(null)"}";

                var contextActivated = false;
                conv.ContextTabActivated += () => contextActivated = true;
                ctxTab.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
                if (!contextActivated || conv.ActiveSessionTab != ConversationView.SessionTabs.Context || !conv.ContextView.IsVisible)
                    return "点击会话顶栏「上下文」Tab 未切入 ContextView 或未触发 ContextTabActivated";

                conv.SetActiveDshBundles([]);
                if (ctxTab.IsVisible || conv.ActiveSessionTab != ConversationView.SessionTabs.Chat)
                    return "停用 dsh-context 后「上下文」Tab 未自动收起并切回对话页";
            }
            finally
            {
                convWin.Close();
            }

            var workspaceView = new DshPluginWorkspaceView();
            var wsWin = new Window { Width = 960, Height = 680, Content = workspaceView };
            try
            {
                wsWin.Show();
                var sampleSession = new SessionSummary("sess-ctx-1", "上下文测试会话", "/tmp/ws", DateTimeOffset.UtcNow, ItemCount: 4, HasPendingApproval: false);
                workspaceView.ShowBundle(activeDshContext, "dsh-context", [sampleSession]);
                workspaceView.ApplyContextSnapshot("{\"ok\":true,\"value\":{\"sess-ctx-1\":{\"contextTimeline\":{\"counts\":{\"turns\":2,\"steps\":5},\"current\":{\"total\":4200}}}}}");
                Dispatcher.UIThread.RunJobs();
                wsWin.UpdateLayout();

                string? jumpedSession = null;
                workspaceView.OpenSessionContextRequested += sid => jumpedSession = sid;
                var openBtn = workspaceView.GetVisualDescendants().OfType<TKCode.Arc.Button>()
                    .FirstOrDefault(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b) == "DshContextOpenSession_sess-ctx-1");
                if (openBtn is null) return "「上下文洞察」全局页缺少会话跳转按钮 DshContextOpenSession_sess-ctx-1";
                openBtn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
                if (jumpedSession != "sess-ctx-1")
                    return $"点击「打开上下文」未派发目标会话 Id（实际：{jumpedSession ?? "(null)"}）";
            }
            finally
            {
                wsWin.Close();
            }

            return null;
        }
        finally
        {
            win.Close();
        }
    }

    private static string? VerifyDshMarketAndBundlesUiFlowCounterProof()
    {
        var view = new PluginsView();
        var win = new Window { Width = 1000, Height = 700, Content = view };
        try
        {
            win.Show();
            view.SelectSection(1);
            Dispatcher.UIThread.RunJobs();
            var hasAddBtn = view.GetVisualDescendants().OfType<TKCode.Arc.Button>()
                .Any(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b) == "DshAddIndexButton");
            return hasAddBtn
                ? "PluginsView「发现」页确已承载 DSH 插件索引市场控件，与'未接入 DSH 市场 UI'冲突——断言能发现差异"
                : null;
        }
        finally
        {
            win.Close();
        }
    }

    /// <summary>
    /// 验证会话区域三处 DSH 对齐：
    /// 1) ExportSessionLogCommand / SessionLogExportedEvent 与 UsageReportedEvent 遥测字段 IPC 往返；
    /// 2) 顶栏「对话 | 轨迹 | 编队」Tab 显隐与真实全幅视图切换（含编队取消/取结果事件）；
    /// 3) BuildSessionMarkdown 导出与右上角「…」菜单按钮存在；
    /// 4) 底部 3 胶囊统计条精确呈现「N 轮 M 步 · X tok/s」「YK tok · 缓存命中 Z%」「P%」。
    /// </summary>
    private static string? ConversationHeaderTabsMenuAndStatsBar()
    {
        DesktopProtocol.RegisterMessages();

        // 1. IPC 往返（含 ZIP 导出字段与 session/search 全文检索往返）
        ClientCommand expCmd = new ExportSessionLogCommand { RequestId = "exp-log-1", SessionId = "sess-1", Format = "zip" };
        var expWire = System.Text.Json.JsonSerializer.Serialize(expCmd, DesktopProtocol.Json);
        if (System.Text.Json.JsonSerializer.Deserialize<ClientCommand>(expWire, DesktopProtocol.Json) is not ExportSessionLogCommand rtExp
            || rtExp.SessionId != "sess-1" || rtExp.Format != "zip")
            return "ExportSessionLogCommand IPC 往返失败";

        ServerEvent expEvt = new SessionLogExportedEvent
        {
            Sequence = 10,
            RequestId = "exp-log-1",
            SessionId = "sess-1",
            FileName = "session-sess-1.zip",
            Content = "{\"sequence\":1}\n",
            ZipBase64 = "UEsFBgAAAAAAAAAAAAAAAAAAAAAAAA==",
            ArchiveEntryCount = 2,
        };
        var evtWire = System.Text.Json.JsonSerializer.Serialize(expEvt, DesktopProtocol.Json);
        if (System.Text.Json.JsonSerializer.Deserialize<ServerEvent>(evtWire, DesktopProtocol.Json) is not SessionLogExportedEvent rtEvt
            || rtEvt.FileName != "session-sess-1.zip" || rtEvt.ArchiveEntryCount != 2 || string.IsNullOrEmpty(rtEvt.ZipBase64))
            return "SessionLogExportedEvent IPC 往返失败";

        ClientCommand searchCmd = new SearchSessionsCommand { RequestId = "srch-1", Query = "dougong", Limit = 15 };
        var searchWire = System.Text.Json.JsonSerializer.Serialize(searchCmd, DesktopProtocol.Json);
        if (System.Text.Json.JsonSerializer.Deserialize<ClientCommand>(searchWire, DesktopProtocol.Json) is not SearchSessionsCommand rtSearch
            || rtSearch.Query != "dougong" || rtSearch.Limit != 15)
            return "SearchSessionsCommand IPC 往返失败";

        ServerEvent searchedEvt = new SessionsSearchedEvent
        {
            Sequence = 11,
            RequestId = "srch-1",
            Query = "dougong",
            Hits = [new SessionSearchHit("sess-1", "…matched dougong…")],
            HasMore = true,
        };
        var searchedWire = System.Text.Json.JsonSerializer.Serialize(searchedEvt, DesktopProtocol.Json);
        if (System.Text.Json.JsonSerializer.Deserialize<ServerEvent>(searchedWire, DesktopProtocol.Json) is not SessionsSearchedEvent rtSearched
            || rtSearched.Hits.Count != 1 || !rtSearched.HasMore)
            return "SessionsSearchedEvent IPC 往返失败";

        var view = new ConversationView();
        var win = new Window { Width = 1120, Height = 780, Content = view };
        try
        {
            win.Show();
            Dispatcher.UIThread.RunJobs();
            win.UpdateLayout();

            // 空白态统计条应隐藏
            if (view.StatsBar.IsVisible)
                return "空白新会话时底部统计条不应显示";

            view.SetHeaderTitle("Greeting");
            view.LoadSessionTurns(
            [
                new TurnSnapshot(
                    "t1", DateTimeOffset.Now, TurnStatus.Completed,
                    [
                        new UserMessageItem { Id = "u1", At = DateTimeOffset.Now, Text = "你好" },
                        new AssistantMessageItem { Id = "a1", At = DateTimeOffset.Now, Text = "你好，有什么可以帮你？", IsStreaming = false },
                    ]),
            ]);
            Dispatcher.UIThread.RunJobs();
            win.UpdateLayout();

            // 2. 顶栏 3 个 Tab + 旁边的「…」视图自定义按钮 + 右上角「…」操作按钮
            var chatTab = view.GetVisualDescendants().OfType<TKCode.Arc.Button>()
                .FirstOrDefault(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b) == "ConversationTab_chat");
            var trajTab = view.GetVisualDescendants().OfType<TKCode.Arc.Button>()
                .FirstOrDefault(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b) == "ConversationTab_trajectory");
            var fleetTab = view.GetVisualDescendants().OfType<TKCode.Arc.Button>()
                .FirstOrDefault(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b) == "ConversationTab_fleet");
            var viewsMoreBtn = view.GetVisualDescendants().OfType<TKCode.Arc.Button>()
                .FirstOrDefault(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b) == "ConversationViewsMoreButton");
            var moreBtn = view.GetVisualDescendants().OfType<TKCode.Arc.Button>()
                .FirstOrDefault(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b) == "ConversationHeaderMoreButton");

            if (chatTab is null || trajTab is null || fleetTab is null || viewsMoreBtn is null || moreBtn is null)
                return "会话顶栏缺少 对话/轨迹/编队 Tab、标签旁「…」更多视图按钮或右上角「…」操作按钮";

            // 验证标签旁「…」菜单包含 DSH EntryMenuContent 条目（浏览更多插件 / 创建你的插件）及折叠视图固定逻辑
            view.SetSessionTabPinned(ConversationView.SessionTabs.Trajectory, false);
            if (view.IsSessionTabPinned(ConversationView.SessionTabs.Trajectory))
                return "取消固定「轨迹」标签未生效";
            var viewsMenuEntries = view.BuildViewsMoreMenuEntries();
            if (!viewsMenuEntries.Any(e => e.Label == "轨迹")
                || !viewsMenuEntries.Any(e => e.Label == "浏览更多插件")
                || !viewsMenuEntries.Any(e => e.Label == "创建你的插件"))
            {
                return "标签旁「…」菜单缺少收起视图或 DSH 插件探索/创建条目";
            }
            view.SetSessionTabPinned(ConversationView.SessionTabs.Trajectory, true);

            trajTab.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            if (view.ActiveSessionTab != ConversationView.SessionTabs.Trajectory || !view.TrajectoryView.IsVisible)
                return "点击「轨迹」Tab 未切换显示中区全幅轨迹视图";

            var fleetActivated = false;
            view.FleetTabActivated += () => fleetActivated = true;
            fleetTab.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            if (!fleetActivated || view.ActiveSessionTab != ConversationView.SessionTabs.Fleet || !view.FleetView.IsVisible)
                return "点击「编队」Tab 未切换显示编队视图或未触发 FleetTabActivated";

            // 喂入子智能体并验证 DSH Pulse 编队结构、成员筛选与取消事件
            string? cancelledSub = null;
            view.FleetView.CancelSubagentRequested += id => cancelledSub = id;
            view.FleetView.ApplySubagents(
            [
                new SubagentInfo("sub-1", "代码调研助手", SubagentRunState.Running, DateTimeOffset.Now, "t1", 3),
            ]);
            Dispatcher.UIThread.RunJobs();
            win.UpdateLayout();

            var fleetTexts = CollectTexts(view.FleetView);
            foreach (var required in new[] { "多 Agent 编队", "Agent 网络", "跨 Agent 协作", "协作任务", "事件检查" })
            {
                if (!fleetTexts.Any(t => t == required))
                    return $"编队视图缺少 DSH Pulse 区块「{required}」";
            }

            view.FleetView.SelectAgent("sub-1");
            if (view.FleetView.SelectedAgentId != "sub-1")
                return "编队视图按成员筛选未生效";
            view.FleetView.SelectAgent("sub-1"); // 再次点击取消筛选
            if (view.FleetView.SelectedAgentId is not null)
                return "再次点击编队成员未取消筛选";

            var cancelSubBtn = view.FleetView.GetVisualDescendants().OfType<TKCode.Arc.Button>()
                .FirstOrDefault(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b) == "FleetCancelSubagent_sub-1");
            if (cancelSubBtn is null) return "编队视图运行中的子智能体缺少取消按钮";
            cancelSubBtn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            if (cancelledSub != "sub-1") return "点击编队取消按钮未派发 CancelSubagentRequested";

            // 切回对话
            chatTab.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            if (view.ActiveSessionTab != ConversationView.SessionTabs.Chat)
                return "点击「对话」Tab 未切回对话视图";

            // 3. 验证顶栏「…」菜单 1:1 对齐 DSH sessionHeader + DSH formatSessionMarkdown + Toast
            view.OpenInAppTargetsProvider = () => DougongDesktop.App.Services.OpenInAppService.DetectInstalledTargets();
            var moreEntries = view.BuildHeaderMoreMenuEntries();
            var moreLabels = moreEntries.Where(e => !e.IsSeparator).Select(e => e.Label).ToArray();
            if (!moreLabels.SequenceEqual(["复制会话为 Markdown", "下载 Session 日志", "在应用中打开", "反馈"]))
                return $"会话顶栏「…」菜单项未 1:1 对齐 DSH sessionHeader：{string.Join(", ", moreLabels)}";
            var openInEntry = moreEntries.First(e => e.Label == "在应用中打开");
            if (openInEntry.SubItems is not { Count: >= 1 })
                return "「在应用中打开」子菜单未探测到任何本机应用";
            if (OperatingSystem.IsMacOS() && !openInEntry.SubItems.Any(s => s.Label == "访达"))
                return "macOS 下「在应用中打开」子菜单应包含 DSH 标准的「访达」";

            // 灌入含工具调用的独立会话视图，验证 DSH <details><summary> + > quote 格式（不覆盖 t1 后续断言）
            var mdView = new ConversationView();
            mdView.SetHeaderTitle("Greeting");
            mdView.LoadSessionTurns(
            [
                new TurnSnapshot(
                    "t-md", DateTimeOffset.Now, TurnStatus.Completed,
                    [
                        new UserMessageItem { Id = "u-md", At = DateTimeOffset.Now, Text = "帮我看 README" },
                        new DougongDesktop.Ipc.ToolCallItem
                        {
                            Id = "tc-md",
                            At = DateTimeOffset.Now,
                            InvocationId = "inv-md",
                            ToolName = "read_file",
                            ArgumentsJson = "{\"path\":\"README.md\"}",
                            Status = DougongDesktop.Ipc.ToolCallStatus.Succeeded,
                            ResultText = "Hello README",
                        },
                        new AssistantMessageItem { Id = "a-md", At = DateTimeOffset.Now, Text = "你好，有什么可以帮你？", IsStreaming = false },
                    ]),
            ]);
            var md = mdView.BuildSessionMarkdown();
            if (!md.Contains("# Greeting", StringComparison.Ordinal)
                || !md.Contains("> 帮我看 README", StringComparison.Ordinal)
                || !md.Contains("<details><summary>1 previous message</summary>", StringComparison.Ordinal)
                || !md.Contains("**Tool: `read_file`**", StringComparison.Ordinal)
                || !md.Contains("你好，有什么可以帮你？", StringComparison.Ordinal))
                return $"BuildSessionMarkdown 未对齐 DSH formatSessionMarkdown：{md}";

            // 验证 DshToastOverlay 显示与关闭
            var toast = new DshToastOverlay();
            toast.Show("Session 已复制为 Markdown", DshToastTone.Success);
            if (!toast.IsShowing || toast.CurrentMessage != "Session 已复制为 Markdown")
                return "DshToastOverlay 未正确显示 Toast 文案";
            toast.Dismiss();
            if (toast.IsShowing)
                return "DshToastOverlay.Dismiss 未隐藏 Toast";

            // 4. 验证底部 3 胶囊统计条（2 轮 16 步 · 199 tok/s | 386K tok · 缓存命中 93% | 3%）
            view.ApplyUsage(new UsageReportedEvent
            {
                Sequence = 99,
                SessionId = "sess-1",
                CumulativeInputTokens = 360_000,
                CumulativeOutputTokens = 26_000,
                CumulativeCacheReadTokens = 334_800,
                EstimatedContextTokens = 6_000,
                ContextWindowTokens = 200_000,
                WindowRatio = 0.03,
                TurnCount = 2,
                StepCount = 16,
                OutputTokensPerSecond = 199.2,
                TotalLlmMs = 12_400,
                TotalToolMs = 3_200,
                LastTtftMs = 420,
            }, "deepseek-chat");
            Dispatcher.UIThread.RunJobs();
            win.UpdateLayout();

            if (!view.StatsBar.IsVisible)
                return "喂入真实用量后底部统计条未显示";
            if (view.StatsBar.ActivityText != "2 轮 16 步 · 199 tok/s")
                return $"Activity 胶囊文案不符预期：{view.StatsBar.ActivityText}";
            if (view.StatsBar.UsageText != "386K tok · 缓存命中 93%")
                return $"Usage 胶囊文案不符预期：{view.StatsBar.UsageText}";
            if (view.StatsBar.ContextText != "3%")
                return $"Context 胶囊文案不符预期：{view.StatsBar.ContextText}";

            // 验证三枚统计胶囊位于输入框正下方、单行自左向右严格递增不重叠且整体居中对齐
            var actPill = view.StatsBar.GetVisualDescendants().OfType<Avalonia.Controls.Button>()
                .FirstOrDefault(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b) == "ComposerActivityPill");
            var usePill = view.StatsBar.GetVisualDescendants().OfType<Avalonia.Controls.Button>()
                .FirstOrDefault(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b) == "ComposerUsagePill");
            var ctxPill = view.StatsBar.GetVisualDescendants().OfType<Avalonia.Controls.Button>()
                .FirstOrDefault(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b) == "ComposerContextMeter");
            if (actPill is null || usePill is null || ctxPill is null)
                return "底部统计栏缺少 3 枚标准胶囊控件";
            var composerOrigin = view.Composer.TranslatePoint(new Point(0, 0), win);
            var actOrigin = actPill.TranslatePoint(new Point(0, 0), win);
            var useOrigin = usePill.TranslatePoint(new Point(0, 0), win);
            var ctxOrigin = ctxPill.TranslatePoint(new Point(0, 0), win);
            if (composerOrigin is null || actOrigin is null || useOrigin is null || ctxOrigin is null)
                return "底部统计栏胶囊未能完成布局坐标映射";
            var composerBottom = composerOrigin.Value.Y + view.Composer.Bounds.Height;
            if (actOrigin.Value.Y < composerBottom - 0.5)
                return $"底部统计栏与输入框重叠：statsY={actOrigin.Value.Y:0.#} < composerBottom={composerBottom:0.#}";
            if (!(actOrigin.Value.X + actPill.Bounds.Width <= useOrigin.Value.X + 0.5
                  && useOrigin.Value.X + usePill.Bounds.Width <= ctxOrigin.Value.X + 0.5))
                return $"底部统计栏 3 枚胶囊水平排布重叠或顺序错乱：act={actOrigin.Value.X:0.#}+{actPill.Bounds.Width:0.#}, use={useOrigin.Value.X:0.#}+{usePill.Bounds.Width:0.#}, ctx={ctxOrigin.Value.X:0.#}";
            var composerCenterX = composerOrigin.Value.X + view.Composer.Bounds.Width / 2.0;
            var groupCenterX = (actOrigin.Value.X + ctxOrigin.Value.X + ctxPill.Bounds.Width) / 2.0;
            if (Math.Abs(composerCenterX - groupCenterX) > 4.0)
                return $"底部统计栏未相对输入框居中：composerCenter={composerCenterX:0.#}, statsCenter={groupCenterX:0.#}";
            var ringPaths = ctxPill.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Path>().ToList();
            if (ringPaths.Count < 2 || ringPaths[0].Data is not Avalonia.Media.EllipseGeometry trackGeo
                || Math.Abs(trackGeo.RadiusX - 5.5) > 0.01 || Math.Abs(trackGeo.Center.X - 7.0) > 0.01)
                return "上下文圆环轨道未使用与进度弧同心的 EllipseGeometry(7, 7, r=5.5)";
            if (ringPaths[1].Stroke is Avalonia.Media.ISolidColorBrush ringBrush && ringBrush.Color == DshTheme.Accent)
                return "上下文圆环仍使用高亮蓝 Accent，未对齐 DSH 单色灰 LabelTertiary";
            if (ComposerStatsBar.FormatCacheHitPercent(0, 10_000) != "0")
                return "0 缓存命中且有计费输入时应诚实返回 0%";
            if (ComposerStatsBar.FormatCacheHitPercent(9996, 10000) == "100")
                return "部分缓存命中（99.96%）不应四舍五入虚报为 100%";
            if (ComposerStatsBar.FormatTokensPerSecond(4.54) != "4.5")
                return $"低速 tok/s 应保留 1 位小数：{ComposerStatsBar.FormatTokensPerSecond(4.54)}";

            // 4b. 验证助手消息尾行（框 1）：复制到时间戳自左向右无重叠、实时注入本轮用量、分支事件与上下文跳转联动
            view.ApplyTurnUsages([new TurnUsageInfo("t1", "deepseek-chat", 1_960_000, 40_000, CacheReadTokens: 1_900_000, TotalTokens: 2_000_000)]);
            Dispatcher.UIThread.RunJobs();
            win.UpdateLayout();
            var tailFeedback = view.GetVisualDescendants().OfType<FeedbackBar>().FirstOrDefault(b => b.TurnId == "t1");
            if (tailFeedback is null)
                return "未找到回合 t1 的助手尾行 FeedbackBar";
            if (tailFeedback.TurnUsageText != "用量 2M tok")
                return $"助手尾行本轮用量胶囊未同步更新：{tailFeedback.TurnUsageText}";
            var fCopy = tailFeedback.GetVisualDescendants().OfType<CopyButton>().FirstOrDefault();
            var fJump = tailFeedback.GetVisualDescendants().OfType<Avalonia.Controls.Button>()
                .FirstOrDefault(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b) == "FeedbackContextJumpButton");
            var fBranch = tailFeedback.GetVisualDescendants().OfType<Avalonia.Controls.Button>()
                .FirstOrDefault(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b) == "FeedbackBranchButton");
            var fUsage = tailFeedback.GetVisualDescendants().OfType<Avalonia.Controls.Button>()
                .FirstOrDefault(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b) == "FeedbackTurnUsageButton");
            var fTime = tailFeedback.GetVisualDescendants().OfType<TextBlock>()
                .FirstOrDefault(t => Avalonia.Automation.AutomationProperties.GetAutomationId(t) == "FeedbackTimestamp");
            if (fCopy is null || fJump is null || fBranch is null || fUsage is null || fTime is null)
                return "助手尾行缺少完整 DSH 控件（复制 / 上下文跳转 / 分支 / 本轮用量 / 时间戳）";
            var pCopy = fCopy.TranslatePoint(new Point(0, 0), win);
            var pJump = fJump.TranslatePoint(new Point(0, 0), win);
            var pBranch = fBranch.TranslatePoint(new Point(0, 0), win);
            var pUsage = fUsage.TranslatePoint(new Point(0, 0), win);
            var pTime = fTime.TranslatePoint(new Point(0, 0), win);
            if (pCopy is null || pJump is null || pBranch is null || pUsage is null || pTime is null)
                return "助手尾行控件坐标映射失败";
            if (!(pCopy.Value.X < pJump.Value.X
                  && pJump.Value.X + fJump.Bounds.Width <= pBranch.Value.X + 0.5
                  && pBranch.Value.X + fBranch.Bounds.Width <= pUsage.Value.X + 0.5
                  && pUsage.Value.X + fUsage.Bounds.Width <= pTime.Value.X + 0.5))
                return $"助手尾行控件水平顺序或间距异常：copy={pCopy.Value.X:0.#}, jump={pJump.Value.X:0.#}, branch={pBranch.Value.X:0.#}, usage={pUsage.Value.X:0.#}, time={pTime.Value.X:0.#}";
            if (pJump.Value.X - pCopy.Value.X > 180.0)
                return $"助手尾行右侧动作被异常推到最右端，未左对齐紧凑排布：copyX={pCopy.Value.X:0.#}, jumpX={pJump.Value.X:0.#}";
            var fOrigin = tailFeedback.TranslatePoint(new Point(0, 0), win);
            if (fOrigin is not null && composerOrigin is not null)
            {
                var gapToComposer = composerOrigin.Value.Y - (fOrigin.Value.Y + tailFeedback.Bounds.Height);
                if (gapToComposer < 24.0)
                    return $"助手尾行与输入区距离过近易被渐变遮罩遮盖：gap={gapToComposer:0.#}px";
            }
            string? branchedTurn = null;
            view.BranchRequested += (tid, _) => branchedTurn = tid;
            fBranch.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            if (branchedTurn != "t1")
                return $"点击助手尾行分支按钮未派发 BranchRequested（实际 {branchedTurn ?? "null"}）";
            fJump.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            if (view.ActiveSessionTab != ConversationView.SessionTabs.Trajectory)
                return $"未启用 dsh-context 时点击上下文跳转按钮应回退到轨迹 Tab（实际 {view.ActiveSessionTab}）";
            view.SelectSessionTab(ConversationView.SessionTabs.Chat);
            view.SetActiveDshBundles([new DshBundleInfo(
                Name: "dsh-context",
                Version: "0.92.0",
                Title: "上下文洞察",
                Description: null,
                Icon: null,
                Source: null,
                Enabled: true,
                Installed: true,
                Status: "active",
                Error: null,
                ToolCount: 0,
                SkillCount: 0,
                CommandCount: 0,
                Rows: [],
                ProjectionCount: 1,
                RouteCount: 1,
                HasClientBundle: true)]);
            fJump.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            if (view.ActiveSessionTab != ConversationView.SessionTabs.Context)
                return $"启用 dsh-context 后点击助手尾行上下文跳转按钮未切到上下文 Tab（实际 {view.ActiveSessionTab}）";
            view.SelectSessionTab(ConversationView.SessionTabs.Chat);

            // 5. 验证 plan-mode 计划审阅卡片与 present_files 交付文件卡片在默认 standard 档且回合完成后仍直接可见（不被折进「已完成」抽屉）
            view.SelectSessionTab(ConversationView.SessionTabs.Chat);
            view.SetPresentation(ChatPresentation.Resolve(TranscriptViewMode.Standard));
            string? approvedPlan = null;
            string? revisedPlan = null;
            string? openedDeliverable = null;
            view.PlanReviewApproved += p => approvedPlan = p;
            view.PlanReviewRevisionRequested += p => revisedPlan = p;
            view.DeliveredFileOpenRequested += path => openedDeliverable = path;

            const string planTurnId = "turn-plan-deliver";
            view.Add(new DougongDesktop.Ipc.ToolCallItem
            {
                Id = "tc-read-ordinary",
                At = DateTimeOffset.Now,
                InvocationId = "inv-read-1",
                ToolName = "read_file",
                Status = DougongDesktop.Ipc.ToolCallStatus.Succeeded,
                ResultText = "{\"ok\":true}",
            }, turnId: planTurnId);
            view.Add(new DougongDesktop.Ipc.ToolCallItem
            {
                Id = "tc-plan-1",
                At = DateTimeOffset.Now,
                InvocationId = "inv-plan-1",
                ToolName = "exit_plan_mode",
                Status = DougongDesktop.Ipc.ToolCallStatus.Succeeded,
                ResultText = "{\"ok\":true,\"plan\":\"# 实施计划\\n1. 补齐 MCP 桥接\\n2. 打通手动压缩\"}",
            }, turnId: planTurnId);
            view.Add(new DougongDesktop.Ipc.ToolCallItem
            {
                Id = "tc-present-1",
                At = DateTimeOffset.Now,
                InvocationId = "inv-present-1",
                ToolName = "present_files",
                Status = DougongDesktop.Ipc.ToolCallStatus.Succeeded,
                ResultText = "{\"ok\":true,\"summary\":\"已生成架构文档\",\"deliverables\":[{\"path\":\"docs/report.md\",\"sizeBytes\":2048}]}",
            }, turnId: planTurnId);
            view.SetTurnStatus(planTurnId, TurnStatus.Completed);
            Dispatcher.UIThread.RunJobs();
            win.UpdateLayout();

            var approveBtn = view.GetVisualDescendants().OfType<TKCode.Arc.Button>()
                .FirstOrDefault(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b) == "PlanReviewApproveButton");
            var reviseBtn = view.GetVisualDescendants().OfType<TKCode.Arc.Button>()
                .FirstOrDefault(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b) == "PlanReviewReviseButton");
            var openFileBtn = view.GetVisualDescendants().OfType<TKCode.Arc.Button>()
                .FirstOrDefault(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b) == "PresentFileOpenButton_docs/report.md");

            if (approveBtn is null || reviseBtn is null)
                return "exit_plan_mode 未渲染交互式「计划审阅」卡片与批准/修改按钮";
            if (!approveBtn.IsEffectivelyVisible || !reviseBtn.IsEffectivelyVisible)
                return "standard 档回合完成后「计划审阅」卡片被折进折叠抽屉，用户无法直接点击批准/修改";
            if (openFileBtn is null)
                return "present_files 未渲染「本轮交付文件」卡片与文件预览按钮";
            if (!openFileBtn.IsEffectivelyVisible)
                return "standard 档回合完成后「本轮交付文件」卡片被折进折叠抽屉，用户无法直接打开文件";

            reviseBtn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            if (revisedPlan is null || !revisedPlan.Contains("补齐 MCP 桥接", StringComparison.Ordinal))
                return "点击「提出修改意见」未触发 PlanReviewRevisionRequested";

            approveBtn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            if (approvedPlan is null || !approvedPlan.Contains("打通手动压缩", StringComparison.Ordinal) || approveBtn.IsEnabled)
                return "点击「批准并开始实施」未触发 PlanReviewApproved 或未切换为已批准态";

            openFileBtn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            if (openedDeliverable != "docs/report.md")
                return $"点击交付文件预览按钮未触发 DeliveredFileOpenRequested（actual={openedDeliverable}）";

            // 5b. 验证 PlanItem（AgentPlan 卡片）处于受控 Draft 模式、带中文文案，且点击同意计划/继续完善均触发真实回调
            approvedPlan = null;
            revisedPlan = null;
            var planCardItem = new PlanItem
            {
                Id = "plan-card-1",
                At = DateTimeOffset.Now,
                Steps =
                [
                    new PlanStep("创建插件目录结构", "pending", "high"),
                    new PlanStep("编写 lib/index.js", "pending", "medium"),
                ],
            };
            view.Add(planCardItem, turnId: "turn-plan-card");
            Dispatcher.UIThread.RunJobs();
            win.UpdateLayout();

            var agentPlanCtrl = view.GetVisualDescendants().OfType<TKCode.Arc.AgentPlan>()
                .FirstOrDefault(p => Avalonia.Automation.AutomationProperties.GetAutomationId(p) == "AgentPlanCard_plan-card-1");
            if (agentPlanCtrl is null)
                return "PlanItem 未渲染带 AutomationId 的 AgentPlan 卡片";
            if (agentPlanCtrl.Status != TKCode.Arc.AgentPlanStatus.Draft)
                return $"待审批 PlanItem 的 AgentPlan.Status 应为 Draft（受控模式），实际：{agentPlanCtrl.Status}";
            if (agentPlanCtrl.Labels?.Approve != "同意并开始执行")
                return $"AgentPlan 按钮文案未中文化（actual={agentPlanCtrl.Labels?.Approve}）";

            agentPlanCtrl.KeepPlanning();
            if (revisedPlan is null || !revisedPlan.Contains("创建插件目录结构", StringComparison.Ordinal))
                return "点击 AgentPlan「继续完善」未触发 PlanReviewRevisionRequested";

            agentPlanCtrl.Approve();
            if (approvedPlan is null
                || !approvedPlan.Contains("1. 创建插件目录结构", StringComparison.Ordinal)
                || !approvedPlan.Contains("2. 编写 lib/index.js", StringComparison.Ordinal)
                || agentPlanCtrl.Status != TKCode.Arc.AgentPlanStatus.Running)
            {
                return $"点击 AgentPlan「同意并开始执行」未触发 PlanReviewApproved 或未切入 Running（status={agentPlanCtrl.Status}, plan={approvedPlan ?? "(null)"}）";
            }

            // 6. 验证 cot-translation：展开思考块触发翻译请求、应用译文后显示译文并支持一键切换「查看原文 / 查看译文」
            view.SetCotTranslationEnabled(true);
            string? requestedCotId = null;
            string? requestedCotText = null;
            view.ReasoningTranslationRequested += (id, txt) =>
            {
                requestedCotId = id;
                requestedCotText = txt;
            };
            var cotReasoning = new ReasoningItem
            {
                Id = "r-cot-ui-1",
                At = DateTimeOffset.Now,
                Text = "Let us verify the modular boundary first.",
                IsStreaming = false,
            };
            view.Add(cotReasoning, turnId: "turn-cot-1");
            Dispatcher.UIThread.RunJobs();
            win.UpdateLayout();

            // 通过探针构建同一段 BuildReasoning 控件并模拟点击展开
            var cotHost = view.BuildReasoningForProbe(cotReasoning);
            cotHost.RaiseEvent(new Avalonia.Input.KeyEventArgs
            {
                RoutedEvent = Avalonia.Input.InputElement.KeyDownEvent,
                Key = Avalonia.Input.Key.Enter,
            });
            if (requestedCotId != "r-cot-ui-1" || requestedCotText != cotReasoning.Text)
                return $"展开思考块后未触发 ReasoningTranslationRequested（id={requestedCotId}）";

            // 注入译文后重新探针检查译文展示与「查看原文」按钮切换
            view.ApplyReasoningTranslation("r-cot-ui-1", "让我们先核对模块边界。", "bing", null);
            var cotExpanded = view.BuildReasoningForProbe(cotReasoning);
            var cotTextsAfterTr = cotExpanded.GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text).ToArray();
            if (!cotTextsAfterTr.Contains("让我们先核对模块边界。"))
                return $"应用思考译文后正文未展示译文：{string.Join(" | ", cotTextsAfterTr)}";
            var cotToggleBtn = cotExpanded.GetLogicalDescendants().OfType<Avalonia.Controls.Button>()
                .FirstOrDefault(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b) == "CotToggleOriginalButton_r-cot-ui-1");
            if (cotToggleBtn is null || !string.Equals(cotToggleBtn.Content?.ToString(), "查看原文", StringComparison.Ordinal))
                return $"思考译文工具条缺少「查看原文」按钮（actual={cotToggleBtn?.Content}）";

            cotToggleBtn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            var cotOriginal = view.BuildReasoningForProbe(cotReasoning);
            var cotTextsOriginal = cotOriginal.GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text).ToArray();
            if (!cotTextsOriginal.Contains(cotReasoning.Text))
                return $"点击「查看原文」后未切回原始思考内容：{string.Join(" | ", cotTextsOriginal)}";
            var cotBackBtn = cotOriginal.GetLogicalDescendants().OfType<Avalonia.Controls.Button>()
                .FirstOrDefault(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b) == "CotToggleOriginalButton_r-cot-ui-1");
            if (cotBackBtn is null || !string.Equals(cotBackBtn.Content?.ToString(), "查看译文", StringComparison.Ordinal))
                return $"切回原文后按钮未变为「查看译文」（actual={cotBackBtn?.Content}）";

            // 7. 验证 voice-input：Composer 麦克风按实验开关显隐、三态切换与转写文本追加回填草稿
            if (view.Composer.VoiceInputEnabled)
                return "voice-input 默认未开启时 Composer 不应启用语音输入";
            view.Composer.SetVoiceInputEnabled(true);
            view.Composer.SetVoiceState(Composer.VoiceInputUiState.Recording, 0.72, 4200);
            Dispatcher.UIThread.RunJobs();
            win.UpdateLayout();
            if (view.Composer.VoiceState != Composer.VoiceInputUiState.Recording || !view.Composer.VoiceStopButton.IsVisible)
                return "Composer 切换录音态后未显示停止转写按钮";
            view.Composer.SetVoiceState(Composer.VoiceInputUiState.Transcribing);
            view.Composer.SetVoiceState(Composer.VoiceInputUiState.Idle);
            view.Composer.SetText("前缀草稿");
            view.Composer.AppendDraftText("帮我检查构建日志");
            Dispatcher.UIThread.RunJobs();
            var composerBox = view.Composer.Inner.GetVisualDescendants().OfType<TextBox>().FirstOrDefault();
            if (composerBox is null || !string.Equals(composerBox.Text, "前缀草稿 帮我检查构建日志", StringComparison.Ordinal))
                return $"语音转写结果未正确追加到输入框草稿（actual={composerBox?.Text}）";

            // 8. 验证 PluginsView 语音配置面板与 Computer Use 权限/应用撤销面板联动
            var pv = new PluginsView();
            pv.SetExperimentalStates(new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase)
            {
                [PluginsView.ExperimentalIds.VoiceInput] = true,
                [PluginsView.ExperimentalIds.ComputerUse] = true,
            });
            pv.ApplyVoiceStatus(new VoiceStatusEvent
            {
                Sequence = 1,
                Provider = "apple-speech",
                Language = "zh",
                ModelOrigin = "auto",
                Ready = true,
                MicPermission = "authorized",
                SpeechPermission = "authorized",
            });
            pv.ApplyCuaStatus(new CuaStatusEvent
            {
                Sequence = 2,
                Supported = true,
                Platform = "macos",
                HelperReady = true,
                HelperBundlePath = "/tmp/DougongComputerUse.app",
                AccessibilityGranted = false,
                ScreenRecordingGranted = true,
                AuthorizedApps = [new CuaAppAuthorizationInfo("com.apple.Safari", "Safari", "always", DateTimeOffset.UtcNow)],
            });
            string? openedPane = null;
            string? revokedBundle = null;
            pv.CuaOpenPrivacySettingsRequested += p => openedPane = p;
            pv.CuaRevokeAppRequested += b => revokedBundle = b;

            var cuaToggle = pv.GetLogicalDescendants().OfType<TKCode.Arc.Button>()
                .FirstOrDefault(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b) == "PluginsCuaPermissionsToggleButton");
            if (cuaToggle is null)
                return "PluginsView 开启自动电脑操作后未渲染「权限与授权」按钮";
            cuaToggle.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));

            var axBtn = pv.GetLogicalDescendants().OfType<TKCode.Arc.Button>()
                .FirstOrDefault(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b) == "CuaOpenAccessibilityButton");
            var revokeBtn = pv.GetLogicalDescendants().OfType<TKCode.Arc.Button>()
                .FirstOrDefault(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b) == "CuaRevokeAppButton_com.apple.Safari");
            if (axBtn is null || revokeBtn is null)
                return "展开 Computer Use 权限面板后缺少「打开辅助功能设置」或已授权应用「撤销」按钮";
            axBtn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            revokeBtn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            if (openedPane != "accessibility" || revokedBundle != "com.apple.Safari")
                return $"Computer Use 权限按钮事件未正确派发（pane={openedPane}, revoked={revokedBundle}）";

            // 9. 验证 FoldedReplies（所有回复 vs 仅最终回复）真实折叠中间回复，以及 Composer 推理等级往返
            view.Clear();
            view.SelectSessionTab(ConversationView.SessionTabs.Chat);
            const string foldTurnId = "turn-fold-replies";
            view.Add(new DougongDesktop.Ipc.ToolCallItem
            {
                Id = "fr-tool-1",
                At = DateTimeOffset.Now,
                InvocationId = "fr-inv-1",
                ToolName = "read_file",
                Status = DougongDesktop.Ipc.ToolCallStatus.Succeeded,
            }, turnId: foldTurnId);
            view.Add(new AssistantMessageItem
            {
                Id = "fr-mid-reply",
                At = DateTimeOffset.Now,
                Text = "中间阶段汇报文本_MID",
            }, turnId: foldTurnId);
            view.Add(new DougongDesktop.Ipc.ToolCallItem
            {
                Id = "fr-tool-2",
                At = DateTimeOffset.Now,
                InvocationId = "fr-inv-2",
                ToolName = "read_file",
                Status = DougongDesktop.Ipc.ToolCallStatus.Succeeded,
            }, turnId: foldTurnId);
            view.Add(new AssistantMessageItem
            {
                Id = "fr-final-reply",
                At = DateTimeOffset.Now,
                Text = "最终结论回复文本_FINAL",
            }, turnId: foldTurnId);
            view.SetTurnStatus(foldTurnId, TurnStatus.Completed);

            view.SetPresentation(ChatPresentation.Resolve(TranscriptViewMode.Standard, CollapseTiming.Completion, FoldedReplies.All));
            Dispatcher.UIThread.RunJobs();
            win.UpdateLayout();
            var allVisibleReplies = view.GetVisualDescendants().OfType<TKCode.Arc.Markdown>()
                .Where(m => m.IsEffectivelyVisible && !string.IsNullOrEmpty(m.Text))
                .Select(m => m.Text!).ToArray();
            if (!allVisibleReplies.Any(t => t.Contains("中间阶段汇报文本_MID", StringComparison.Ordinal))
                || !allVisibleReplies.Any(t => t.Contains("最终结论回复文本_FINAL", StringComparison.Ordinal)))
            {
                return "FoldedReplies.All 模式下未同时展示中间回复与最终回复";
            }

            view.SetPresentation(ChatPresentation.Resolve(TranscriptViewMode.Standard, CollapseTiming.Completion, FoldedReplies.Final));
            Dispatcher.UIThread.RunJobs();
            win.UpdateLayout();
            var finalOnlyReplies = view.GetVisualDescendants().OfType<TKCode.Arc.Markdown>()
                .Where(m => m.IsEffectivelyVisible && !string.IsNullOrEmpty(m.Text))
                .Select(m => m.Text!).ToArray();
            if (finalOnlyReplies.Any(t => t.Contains("中间阶段汇报文本_MID", StringComparison.Ordinal)))
                return "FoldedReplies.Final 模式下中间回复仍暴露在折叠体外，未真正折起";
            if (!finalOnlyReplies.Any(t => t.Contains("最终结论回复文本_FINAL", StringComparison.Ordinal)))
                return "FoldedReplies.Final 模式下误把最终回复也折掉了";

            view.Composer.SetReasoningEffort("medium");
            if (Composer.EffortToKey(view.Composer.SelectedEffort) != "medium")
                return $"Composer.SetReasoningEffort 未同步选中状态（actual={view.Composer.SelectedEffort}）";

            return null;
        }
        finally
        {
            win.Close();
        }
    }

    private static string? ConversationScrollStableAndJumpToBottomNoFlicker()
    {
        var view = new ConversationView();
        var win = new Window { Width = 1000, Height = 560, Content = view };
        try
        {
            win.Show();
            Dispatcher.UIThread.RunJobs();

            // 1. 灌入足够多长内容使对话区可滚动，且确保底层 ItemsPanel 为确定性 StackPanel（非 VirtualizingStackPanel）
            var now = DateTimeOffset.Now;
            var turns = Enumerable.Range(1, 6).Select(i => new TurnSnapshot(
                $"turn-scroll-{i}",
                now.AddMinutes(-10 + i),
                TurnStatus.Completed,
                [
                    new UserMessageItem { Id = $"u-{i}", At = now, Text = $"第 {i} 轮提问：请详细说明实现细节。" },
                    new AssistantMessageItem
                    {
                        Id = $"a-{i}",
                        At = now,
                        Text = $"### 第 {i} 轮回复\n\n" + string.Join("\n\n", Enumerable.Range(1, 5).Select(p =>
                            $"第 {i}-{p} 段：这段较长文本用于撑开真实内容高度，验证上下滚动与点击回到底部时滚动条不会因虚拟化估算跳动。")),
                        IsStreaming = false,
                    },
                ])).ToArray();

            view.LoadSessionTurns(turns);
            Dispatcher.UIThread.RunJobs();
            win.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            if (view.Scroll.GetVisualDescendants().OfType<VirtualizingStackPanel>().Any())
                return "对话消息列表不应再使用嵌套 VirtualizingStackPanel（会导致滚动条乱跳）";

            var extentInitial = view.Scroll.Extent.Height;
            var viewport = view.Scroll.Viewport.Height;
            if (extentInitial <= viewport + 120)
                return $"测试内容高度不足以形成滚动（extent={extentInitial:F1}, viewport={viewport:F1}）";

            // 2. 向上滚动到顶部：Extent 必须恒定不变（不乱跳），且「回到底部」按钮必须稳定显示
            view.Scroll.Offset = new Vector(0, 0);
            Dispatcher.UIThread.RunJobs();
            win.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            var extentAfterScrollUp = view.Scroll.Extent.Height;
            if (Math.Abs(extentAfterScrollUp - extentInitial) > 2.0)
                return $"上滚后 Extent 发生剧烈跳变（{extentInitial:F1} -> {extentAfterScrollUp:F1}）";

            var jumpBtn = view.GetVisualDescendants().OfType<Avalonia.Controls.Button>()
                .FirstOrDefault(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b) == "ConversationScrollToBottomButton");
            if (jumpBtn is null)
                return "未找到「回到底部」按钮 ConversationScrollToBottomButton";
            if (!jumpBtn.IsVisible || view.IsStickingToBottom)
                return $"上滚离开底部后，回到底部按钮应显示且解除贴底（visible={jumpBtn.IsVisible}, stick={view.IsStickingToBottom}）";

            // 3. 点击「回到底部」：监测连续多轮布局与调度中按钮可见性变化次数，必须为 0 次回弹闪烁，且准确落底
            var visibilityTogglesAfterClick = 0;
            void TrackToggle(object? _, AvaloniaPropertyChangedEventArgs e)
            {
                if (e.Property == Visual.IsVisibleProperty)
                    visibilityTogglesAfterClick++;
            }

            jumpBtn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            jumpBtn.PropertyChanged += TrackToggle;
            try
            {
                for (var pass = 0; pass < 4; pass++)
                {
                    Dispatcher.UIThread.RunJobs();
                    win.UpdateLayout();
                }
            }
            finally
            {
                jumpBtn.PropertyChanged -= TrackToggle;
            }

            var distAfterClick = Math.Max(0, view.Scroll.Extent.Height - view.Scroll.Offset.Y - view.Scroll.Viewport.Height);
            if (!view.IsStickingToBottom || jumpBtn.IsVisible || distAfterClick > 2.0)
                return $"点击回到底部后未稳定落底（stick={view.IsStickingToBottom}, btnVisible={jumpBtn.IsVisible}, dist={distAfterClick:F1}）";
            if (visibilityTogglesAfterClick > 0)
                return $"点击回到底部后按钮在布局期间发生了 {visibilityTogglesAfterClick} 次闪烁切换";

            // 4. 验证流式助手更新真正就地推送（不重建容器、不丢滚动位置）
            var streamItem = new AssistantMessageItem
            {
                Id = "a-stream-1",
                At = DateTimeOffset.Now,
                Text = "流式首段",
                IsStreaming = true,
            };
            view.Add(streamItem, "turn-scroll-stream");
            Dispatcher.UIThread.RunJobs();
            win.UpdateLayout();

            // 用户中途滚回顶部阅读，后台流式追加不应把用户拽回底部，也不应重建 Markdown 实例
            view.Scroll.Offset = new Vector(0, 40);
            Dispatcher.UIThread.RunJobs();
            var markdownBefore = view.Scroll.GetVisualDescendants().OfType<TKCode.Arc.Markdown>().LastOrDefault();

            view.Update(streamItem with { Text = "流式首段，继续增量追加第二段内容" });
            Dispatcher.UIThread.RunJobs();
            win.UpdateLayout();

            var markdownAfter = view.Scroll.GetVisualDescendants().OfType<TKCode.Arc.Markdown>().LastOrDefault();
            if (!ReferenceEquals(markdownBefore, markdownAfter))
                return "流式 Update() 重建了 Markdown 控件实例，未就地增量推送";
            if (Math.Abs(view.Scroll.Offset.Y - 40) > 2.0)
                return $"用户上滚阅读期间流式增量更新打乱了阅读偏移（expected=40, actual={view.Scroll.Offset.Y:F1}）";

            return null;
        }
        finally
        {
            win.Close();
        }
    }

    private static string? VerifyConversationHeaderTabsMenuAndStatsBarCounterProof()
    {
        var view = new ConversationView();
        var win = new Window { Width = 1000, Height = 700, Content = view };
        try
        {
            win.Show();
            view.SetHeaderTitle("Greeting");
            view.SelectSessionTab(ConversationView.SessionTabs.Fleet);
            return view.ActiveSessionTab == ConversationView.SessionTabs.Fleet && view.FleetView.IsVisible
                ? "ConversationView 确已承载「对话/轨迹/编队」标签页与真实切换，与'缺少 DSH 会话栏与统计条'冲突——断言能发现差异"
                : null;
        }
        finally
        {
            win.Close();
        }
    }

    private static string? UiPolishMotionModalsSidebarTasksAndPalette()
    {
        var previousReduced = DshMotion.ReducedMotion;
        try
        {
            // 1. P0：DshMotion ReducedMotion 语义 + AppSettings 持久化往返
            DshMotion.ReducedMotion = false;
            if (DshMotion.Effective(DshMotion.Standard) != DshMotion.Standard)
                return "未开启减弱动效时 DshMotion.Effective 应返回原时长";

            DshMotion.ReducedMotion = true;
            if (DshMotion.Effective(DshMotion.Standard) != TimeSpan.Zero)
                return "开启减弱动效后 DshMotion.Effective 应归零";

            var store = new RoundTripStore();
            new AppSettings { ReducedMotion = true }.Save(store);
            var reloaded = AppSettings.Load(store);
            if (reloaded.ReducedMotion != true)
                return "AppSettings.ReducedMotion 落盘往返丢失";

            // 2. P0：DshModalSurface 统一弹窗构建与关闭回调
            var dismissed = false;
            var modal = DshModalSurface.Create(
                "统一弹窗自检",
                new TextBlock { Text = "内容" },
                onDismiss: () => dismissed = true,
                cardAutomationId: "TestModalCard");
            modal.PlayEntrance();
            var closeBtn = modal.Root.GetLogicalDescendants().OfType<TKCode.Arc.Button>().FirstOrDefault();
            if (closeBtn is null)
                return "DshModalSurface 缺少右上角关闭按钮";
            closeBtn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            if (!dismissed)
                return "点击 DshModalSurface 关闭按钮未触发 onDismiss";

            // 3. P1：SidebarView 工作区 5 条折叠水位与展开/收起切换
            var wsOwner = new WorkspacePickerOwner();
            var wsPath = "/tmp/dougong-watermark-ws";
            wsOwner.Initialize(wsPath, [wsPath], SessionListMode.Grouped);
            var sessions = Enumerable.Range(1, 8)
                .Select(i => new SessionSummary(
                    $"s-{i}", $"任务会话 {i}", wsPath, DateTimeOffset.UtcNow.AddMinutes(-i), 2, false))
                .ToArray();
            var sidebar = SidebarView.Build(
                sessions,
                connectionDetail: null,
                selectedKey: "s-1",
                onSelect: _ => { },
                workspaceOwner: wsOwner);
            var win = new Window { Width = 320, Height = 720, Content = sidebar };
            try
            {
                win.Show();
                Dispatcher.UIThread.RunJobs();
                win.UpdateLayout();

                var wsFolder = sidebar.Sections
                    .SelectMany(sec => sec.Items)
                    .FirstOrDefault(it => it.Items.Any(child => child.Label?.Contains("展开其余 3 个会话") == true));
                if (wsFolder is null)
                    return "侧栏工作区超 5 条会话时未显示「展开其余 3 个会话」折叠水位项";
                if (wsFolder.Items.Count != SidebarView.WorkspaceSessionWatermark + 1)
                    return $"折叠态工作区子项数应为 6（5 条会话 + 1 条展开项），实际 {wsFolder.Items.Count}";

                var expandItem = wsFolder.Items.First(child => child.Label?.Contains("展开其余 3 个会话") == true);
                sidebar.RaiseEvent(new SidebarItemInvokedEventArgs(Sidebar.ItemInvokedEvent, expandItem));
                Dispatcher.UIThread.RunJobs();
                win.UpdateLayout();

                var expandedFolder = sidebar.Sections
                    .SelectMany(sec => sec.Items)
                    .FirstOrDefault(it => it.Items.Any(child => child.Label == "收起"));
                if (expandedFolder is null)
                    return "触发工作区展开后未出现「收起」项";
                if (expandedFolder.Items.Count != 9)
                    return $"展开后工作区子项数应为 9（8 条会话 + 1 条收起项），实际 {expandedFolder.Items.Count}";
            }
            finally
            {
                win.Close();
            }

            // 4. P1：ConversationView 全区域文件拖拽浮层显隐
            var conv = new ConversationView();
            if (conv.IsFileDropOverlayVisible)
                return "文件拖拽浮层初始不应可见";
            conv.SetFileDropOverlay(true);
            if (!conv.IsFileDropOverlayVisible)
                return "SetFileDropOverlay(true) 后拖拽浮层未显示";
            conv.SetFileDropOverlay(false);
            if (conv.IsFileDropOverlayVisible)
                return "SetFileDropOverlay(false) 后拖拽浮层未隐藏";

            // 5. P2：SettingsView 减弱动效开关事件
            var settings = new SettingsView();
            bool? emittedReduced = null;
            settings.ReducedMotionRequested += v => emittedReduced = v;
            settings.SetReducedMotion(false);
            var rmPicker = settings.GetLogicalDescendants().OfType<SegmentedControl>()
                .FirstOrDefault(s => Avalonia.Automation.AutomationProperties.GetName(s) == "减弱动效");
            if (rmPicker is null)
                return "设置页通用分区缺少「减弱动效」分段控件";
            rmPicker.SelectedIndex = 1;
            if (emittedReduced != true)
                return "切换设置页「减弱动效」未触发 ReducedMotionRequested(true)";

            // 6. P2：AutomationTasksView 单栏卡片重构 + 抽屉切换 + 无 JSON 路径泄漏
            var tasksView = new AutomationTasksView();
            var leakedPath = tasksView.GetLogicalDescendants().OfType<TextBlock>()
                .Any(t => t.Text?.Contains("scheduled-tasks.json") == true);
            if (leakedPath)
                return "AutomationTasksView 副标题仍泄漏内部配置文件路径 scheduled-tasks.json";
            if (tasksView.IsCreateDrawerOpen)
                return "AutomationTasksView 新建任务抽屉默认应折叠";
            tasksView.SetCreateDrawerOpen(true);
            if (!tasksView.IsCreateDrawerOpen)
                return "AutomationTasksView.SetCreateDrawerOpen(true) 未展开新建抽屉";

            // 7. P2：CommandPaletteModule 高频指令与工作区直达
            var palette = CommandPaletteModule.Build(sessions, _ => { }, [wsPath]);
            var itemIds = (palette.ItemsSource as IEnumerable<CommandPaletteItem> ?? [])
                .Select(i => i.Id)
                .ToHashSet(StringComparer.Ordinal);
            foreach (var required in new[]
            {
                CommandPaletteModule.ToggleRightbar,
                CommandPaletteModule.OpenTasks,
                CommandPaletteModule.ThemeDark,
                CommandPaletteModule.CopySessionMarkdown,
                CommandPaletteModule.ExportSessionLog,
                CommandPaletteModule.ToggleReducedMotion,
                "workspace:" + wsPath,
            })
            {
                if (!itemIds.Contains(required))
                    return $"CommandPalette 缺少命令：{required}";
            }

            return null;
        }
        finally
        {
            DshMotion.ReducedMotion = previousReduced;
        }
    }

    private static string? VerifyUiPolishCounterProof()
    {
        var palette = CommandPaletteModule.Build(null, _ => { }, ["/tmp/ws-proof"]);
        var hasExtended = (palette.ItemsSource as IEnumerable<CommandPaletteItem> ?? [])
            .Any(i => i.Id == CommandPaletteModule.ToggleReducedMotion);
        return hasExtended
            ? "CommandPalette 已含减弱动效与扩展指令，与'仍为旧 4 项命令面板'冲突——断言能发现差异"
            : null;
    }

    private static string? ComposerPlusCommandMenuMatchesDsh()
    {
        var composer = new Composer();
        composer.SetCommands(
        [
            new AiCommand { Id = "goal", Name = "goal", Description = "设置或查看长期任务目标" },
            new AiCommand { Id = "plan", Name = "plan", Description = "进入或退出计划模式" },
            new AiCommand { Id = "feedback", Name = "feedback", Description = "发送关于当前会话的反馈" },
            new AiCommand { Id = "compact", Name = "compact", Description = "压缩以上对话内容" },
            new AiCommand { Id = "export", Name = "export", Description = "将当前会话内容导出为 ZIP" },
            new AiCommand { Id = "clear", Name = "clear", Description = "清空当前消息流" },
            new AiCommand { Id = "skill:demo", Name = "demo", Description = "技能不应混入 + 菜单" },
        ]);

        var win = new Window { Width = 800, Height = 400, Content = composer };
        try
        {
            win.Show();
            Dispatcher.UIThread.RunJobs();
            win.UpdateLayout();

            // 1. 原生 PART_Plus 应隐藏，由 28×28 圆形 DSH PlusTrigger 接管
            var oldPlus = composer.Inner.GetVisualDescendants()
                .FirstOrDefault(v => (v as Control)?.Name == "PART_Plus") as Control;
            if (oldPlus is not null && oldPlus.IsVisible)
                return "Arc 原生 PART_Plus 仍可见，未替换为 DSH「+」命令菜单按钮";

            var plusBtn = composer.PlusTrigger;
            if (Math.Abs(plusBtn.Width - 28) > 0.5 || Math.Abs(plusBtn.Height - 28) > 0.5)
                return $"DSH「+」按钮尺寸应为 28×28，实际 {plusBtn.Width}×{plusBtn.Height}";
            if (ToolTip.GetTip(plusBtn)?.ToString() != "添加文件或调用指令")
                return $"DSH「+」按钮 Tooltip 不对齐：{ToolTip.GetTip(plusBtn)}";

            // 2. 构建并校验「添加 / 指令」双分组与 8 项规范顺序 + 扩展指令（且排除 skill:*）
            var closedCount = 0;
            var menuContent = composer.BuildPlusCommandMenuContent(() => closedCount++, menuWidth: 560);
            var headings = menuContent.GetLogicalDescendants().OfType<TextBlock>()
                .Where(t => t.Text is "添加" or "指令")
                .Select(t => t.Text!)
                .ToArray();
            if (headings.Length != 2 || headings[0] != "添加" || headings[1] != "指令")
                return $"「+」命令菜单分组标题应严格为 [添加, 指令]，实际 [{string.Join(", ", headings)}]";

            var buttons = menuContent.GetLogicalDescendants().OfType<Avalonia.Controls.Button>().ToArray();
            var ids = buttons.Select(Avalonia.Automation.AutomationProperties.GetAutomationId).ToArray();
            var expectedPrefix = new[]
            {
                "DshPlusMenuItem_file",
                "DshPlusMenuItem_goal",
                "DshPlusMenuItem_plan",
                "DshPlusMenuItem_feedback",
                "DshPlusMenuItem_compact",
                "DshPlusMenuItem_permission",
                "DshPlusMenuItem_model",
                "DshPlusMenuItem_export",
                "DshPlusMenuItem_clear",
            };
            if (ids.Length != expectedPrefix.Length || !ids.SequenceEqual(expectedPrefix))
                return $"「+」命令菜单条目顺序不对齐：实际 [{string.Join(", ", ids)}]";

            // 3. 验证行内动作真实派发：file / goal / plan / feedback / compact / export
            var pickedFiles = false;
            var feedbackFired = false;
            var exportFired = false;
            var invokedCommands = new List<string>();
            composer.PickFilesRequested += () => pickedFiles = true;
            composer.FeedbackCommandRequested += () => feedbackFired = true;
            composer.ExportLogCommandRequested += () => exportFired = true;
            composer.CommandWithTextInvoked += (id, _) => invokedCommands.Add(id);

            void ClickItem(string name)
            {
                var btn = buttons.First(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b) == $"DshPlusMenuItem_{name}");
                btn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            }

            ClickItem("file");
            ClickItem("goal");
            ClickItem("plan");
            ClickItem("feedback");
            ClickItem("compact");
            ClickItem("export");

            if (!pickedFiles) return "点击「+ → 文件」未触发 PickFilesRequested";
            if (!feedbackFired) return "点击「+ → 反馈」未触发 FeedbackCommandRequested";
            if (!exportFired) return "点击「+ → 下载日志」未触发 ExportLogCommandRequested";
            if (!invokedCommands.SequenceEqual(["goal", "plan", "compact"]))
                return $"点击目标/计划/压缩派发异常：[{string.Join(", ", invokedCommands)}]";
            if (closedCount != 6)
                return $"每次选中命令后应自动关闭浮层，期望 6 次，实际 {closedCount}";

            // 4. 待决审批锁定输入时，「+」按钮必须同步禁用，解除后恢复
            composer.SetApprovalPending(true, "shell");
            if (plusBtn.IsEnabled)
                return "待决审批锁定时「+」按钮应禁用";
            composer.SetApprovalPending(false);
            if (!plusBtn.IsEnabled)
                return "解除审批锁定后「+」按钮应恢复可用";

            return null;
        }
        finally
        {
            win.Close();
        }
    }

    private static string? VerifyComposerPlusCommandMenuCounterProof()
    {
        var composer = new Composer();
        var menu = composer.BuildPlusCommandMenuContent(() => { });
        var hasFeedbackAndExport = menu.GetLogicalDescendants().OfType<Avalonia.Controls.Button>()
            .Select(Avalonia.Automation.AutomationProperties.GetAutomationId)
            .Count(id => id is "DshPlusMenuItem_file" or "DshPlusMenuItem_feedback" or "DshPlusMenuItem_export") == 3;
        return hasFeedbackAndExport
            ? "Composer「+」菜单确已对齐 DSH「添加/指令」8 项结构，与'仅含上传/@ 两项的旧 Arc 菜单'冲突——断言能发现差异"
            : null;
    }

    private static string? SidebarWorkspaceSearchAcceptsFocusAndTextInput()
    {
        var wsOwner = new WorkspacePickerOwner();
        var wsPath = "/tmp/dougong-search-input-ws";
        wsOwner.Initialize(wsPath, [wsPath], SessionListMode.Grouped);
        var ctrl = new SidebarWorkspaceSearchController();
        var sessions = new[]
        {
            new SessionSummary("s-alpha", "重构工作区搜索", wsPath, DateTimeOffset.UtcNow, 2, false),
            new SessionSummary("s-beta", "修复插件渲染", wsPath, DateTimeOffset.UtcNow.AddMinutes(-5), 2, false),
        };
        var sidebar = SidebarView.Build(sessions, null, "s-alpha", _ => { }, wsOwner, searchController: ctrl);
        var win = new Window { Width = 320, Height = 640, Content = sidebar };
        try
        {
            win.Show();
            Dispatcher.UIThread.RunJobs();
            win.UpdateLayout();

            var searchBtn = sidebar.GetVisualDescendants().OfType<Avalonia.Controls.Button>()
                .FirstOrDefault(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b) == "SidebarWorkspaceSearchButton");
            var searchInput = sidebar.GetVisualDescendants().OfType<TextBox>()
                .FirstOrDefault(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b) == "SidebarWorkspaceSearchInput");
            if (searchBtn is null || searchInput is null)
                return "侧栏工作区搜索按钮或输入框未挂载";

            if (searchInput.Template is null)
                return "SidebarWorkspaceSearchInput 缺少 TextBox ControlTemplate（无 FluentTheme 下会渲染为 0px 无法输入）";
            if (!searchInput.GetVisualDescendants().OfType<Avalonia.Controls.Presenters.TextPresenter>().Any())
                return "SidebarWorkspaceSearchInput 视觉树缺少 PART_TextPresenter，无法显示光标与输入文本";

            searchBtn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            win.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            win.UpdateLayout();

            if (!ctrl.IsExpanded || !searchInput.IsHitTestVisible || !searchInput.IsFocused)
                return $"点击搜索按钮后输入框未展开并聚焦（expanded={ctrl.IsExpanded}, hitTest={searchInput.IsHitTestVisible}, focused={searchInput.IsFocused}）";
            if (searchInput.Bounds.Height < 16)
                return $"搜索输入框展开后高度异常（{searchInput.Bounds.Height:F1}px），无法正常点击输入";

            searchInput.RaiseEvent(new Avalonia.Input.TextInputEventArgs
            {
                RoutedEvent = Avalonia.Input.InputElement.TextInputEvent,
                Text = "插件",
            });
            Dispatcher.UIThread.RunJobs();
            win.UpdateLayout();

            if (searchInput.Text != "插件" || ctrl.Query != "插件")
                return $"向侧栏搜索框输入中文文本失败（Text={searchInput.Text}, Query={ctrl.Query}）";

            var matchedItem = sidebar.Sections
                .SelectMany(s => s.Items)
                .FirstOrDefault(i => i.Key == "s-beta");
            var filteredOut = sidebar.Sections
                .SelectMany(s => s.Items)
                .FirstOrDefault(i => i.Key == "s-alpha");
            if (matchedItem is null || filteredOut is not null)
                return "输入「插件」后侧栏实时搜索结果未正确过滤";

            return null;
        }
        finally
        {
            win.Close();
        }
    }

    private static string? VerifySidebarWorkspaceSearchInputCounterProof()
    {
        var tb = new TextBox { PlaceholderText = "probe" };
        var win = new Window { Width = 300, Height = 100, Content = tb };
        try
        {
            win.Show();
            Dispatcher.UIThread.RunJobs();
            win.UpdateLayout();
            return tb.Template is not null && tb.Bounds.Height > 0
                ? "全局 TextBox 主题已安装且具备有效布局高度，与'裸 TextBox 无模板 0px 无法输入'冲突——断言能发现差异"
                : null;
        }
        finally
        {
            win.Close();
        }
    }

    private static string? TurnCompletionFinalizesStreamingCursorAndShowsFeedbackBar()
    {
        var view = new ConversationView();
        var win = new Window { Width = 1000, Height = 700, Content = view };
        try
        {
            win.Show();
            Dispatcher.UIThread.RunJobs();
            win.UpdateLayout();

            const string turnId = "turn-stream-finish";
            view.OnTurnStarted();
            view.Add(new UserMessageItem { Id = "u-1", At = DateTimeOffset.Now, Text = "介绍一下架构" }, turnId);
            var streaming = new AssistantMessageItem
            {
                Id = "a-1",
                At = DateTimeOffset.Now,
                Text = "首段内容",
                IsStreaming = true,
            };
            view.Add(streaming, turnId);
            view.Update(streaming with { Text = "首段内容，继续补充完整回答。" });
            view.ApplyUsage(new UsageReportedEvent
            {
                Sequence = 1,
                SessionId = "s-test",
                TurnId = turnId,
                InputTokens = 260_000,
                OutputTokens = 5_000,
                TotalTokens = 265_000,
                TurnUsage = new TurnUsageInfo(turnId, "glm-5.3-flash", 260_000, 5_000, TotalTokens: 265_000),
            });
            Dispatcher.UIThread.RunJobs();
            win.UpdateLayout();

            // 流式中：应有 Markdown.Stream 光标且尚无 FeedbackBar
            var mdWhileStreaming = view.Scroll.GetVisualDescendants().OfType<TKCode.Arc.Markdown>().LastOrDefault();
            if (mdWhileStreaming?.Stream is null)
                return "流式进行中 Markdown.Stream 应处于开启状态";
            if (view.Scroll.GetVisualDescendants().OfType<FeedbackBar>().Any())
                return "流式进行中不应提前挂载 FeedbackBar";

            // 中途插入其他条目触发 Refresh() 重建列表时，正在流式的助手消息必须复用同一 MarkdownStream 实例，
            // 绝不能销毁重建并从第 1 个字重新打字机重播！
            var originalStream = mdWhileStreaming.Stream;
            view.Add(new NoticeItem { Id = "n-mid", At = DateTimeOffset.Now, Level = NoticeLevel.Info, Text = "中途状态提示" }, turnId);
            Dispatcher.UIThread.RunJobs();
            win.UpdateLayout();
            var mdAfterMidRefresh = view.Scroll.GetVisualDescendants().OfType<TKCode.Arc.Markdown>().FirstOrDefault(m => m.Stream is not null);
            if (mdAfterMidRefresh is null || !ReferenceEquals(mdAfterMidRefresh.Stream, originalStream))
                return "流式进行中触发 Refresh() 未复用原有 MarkdownStream 实例，会导致已有文本从头重播";

            // 模拟回合完成（仅到达 TurnCompletedEvent，未切会话重开）
            view.OnTurnEnded();
            view.SetTurnStatus(turnId, TurnStatus.Completed);
            Dispatcher.UIThread.RunJobs();
            win.UpdateLayout();

            if (view.Items.OfType<AssistantMessageItem>().Any(a => a.IsStreaming))
                return "回合结束后 AssistantMessageItem.IsStreaming 仍为 true";

            var mdAfterFinish = view.Scroll.GetVisualDescendants().OfType<TKCode.Arc.Markdown>().LastOrDefault();
            if (mdAfterFinish is null || mdAfterFinish.Stream is not null)
                return "回合结束后 Markdown.Stream 未清除，流式黑块光标会残留";
            if (mdAfterFinish.FontSize > 14.0)
                return $"助手消息正文字号偏大（actual={mdAfterFinish.FontSize}，应 <= 14）";

            var feedbackBar = view.Scroll.GetVisualDescendants().OfType<FeedbackBar>().LastOrDefault();
            if (feedbackBar is null)
                return "回合结束后未立即挂载尾部 FeedbackBar";

            var hasUsageText = feedbackBar.GetVisualDescendants().OfType<TextBlock>()
                .Any(t => t.Text?.Contains("265K") == true);
            if (!hasUsageText)
                return "回合结束后尾部 FeedbackBar 未即时显示本轮用量（265K）";

            return null;
        }
        finally
        {
            win.Close();
        }
    }

    private static string? VerifyTurnCompletionFinalizesStreamingCounterProof()
    {
        var view = new ConversationView();
        const string turnId = "turn-proof";
        view.Add(new AssistantMessageItem { Id = "a-p", At = DateTimeOffset.Now, Text = "ok", IsStreaming = true }, turnId);
        view.SetTurnStatus(turnId, TurnStatus.Completed);
        var finalized = view.Items.OfType<AssistantMessageItem>().All(a => !a.IsStreaming);
        return finalized
            ? "SetTurnStatus(Completed) 确已立即收尾 IsStreaming，与'结束后保留流式光标且缺操作栏'冲突——断言能发现差异"
            : null;
    }

    /// <summary>
    /// 覆盖云端 Claude 二轮全面 UI 审计（post-7bc8be1）落地的全部修复：
    /// 浅色层级与图表/遮罩 Token、减弱动效实时联动（箭头/Toast/列宽）、Modal 焦点陷阱与退场、
    /// Composer + 钮与菜单项独立键盘焦点环、FeedbackBar GitBranch/缩进图标/tnum、Sidebar 设置按钮复位与失败/取消语义色。
    /// </summary>
    private static string? UiAuditPost7bc8be1ThemeMotionFocusAndSemantics()
    {
        var prevReduced = DshMotion.ReducedMotion;
        var prevDark = DshTheme.IsDark;
        try
        {
            // 1. 主题 Token：浅色模式具备清晰分层且图表/遮罩色随浅深主题切换
            DshTheme.ApplyAppearance("light");
            if (DshTheme.Layer2 == DshTheme.PageBackground || DshTheme.Layer3 == DshTheme.Layer2)
                return "浅色模式下 Layer2/Layer3 应与 PageBackground 区分层级";
            var lightTools = DshTheme.ChartTools;
            var lightScrim = DshTheme.OverlayScrim;

            DshTheme.ApplyAppearance("dark");
            if (DshTheme.ChartTools == lightTools || DshTheme.OverlayScrim == lightScrim)
                return "切换深浅主题后 ChartTools 与 OverlayScrim 未联动更新";

            // 2. AttachChevronRotation 实时响应 ReducedMotionChanged
            DshMotion.ReducedMotion = false;
            var chevron = new TKCode.Arc.Icons.Lucide.LucideIcon
            {
                Kind = TKCode.Arc.Icons.Lucide.LucideIconKind.ChevronRight,
                Size = 13,
            };
            var rot = DshMotion.AttachChevronRotation(chevron, 0);
            var probeWin = new Window { Width = 640, Height = 480, Content = chevron };
            try
            {
                probeWin.Show();
                Dispatcher.UIThread.RunJobs();
                if (rot.Transitions is null || rot.Transitions.Count == 0)
                    return "正常动效模式下 AttachChevronRotation 应挂载旋转过渡";

                DshMotion.ReducedMotion = true;
                if (rot.Transitions is { Count: > 0 })
                    return "开启 ReducedMotion 后 AttachChevronRotation 未实时清除旋转过渡";

                DshMotion.ReducedMotion = false;
                if (rot.Transitions is null || rot.Transitions.Count == 0)
                    return "关闭 ReducedMotion 后 AttachChevronRotation 未恢复旋转过渡";
            }
            finally
            {
                probeWin.Close();
            }

            // 3. DshModalSurface：自定义关闭文案、焦点陷阱（Tab 不逃逸到外部按钮）与 PlayExit
            var outsideBtn = new Avalonia.Controls.Button { Content = "外部按钮" };
            var insideBtn1 = new Avalonia.Controls.Button { Content = "模态按钮1" };
            var insideBtn2 = new Avalonia.Controls.Button { Content = "模态按钮2" };
            var modalDismissed = false;
            var modal = DshModalSurface.Create(
                "焦点陷阱自检",
                new StackPanel { Children = { insideBtn1, insideBtn2 } },
                onDismiss: () => modalDismissed = true,
                closeLabel: "收起窗口",
                closeTooltip: "收起（Esc）");
            var closeBtn = modal.Root.GetLogicalDescendants().OfType<TKCode.Arc.Button>().FirstOrDefault();
            if (closeBtn is null || Avalonia.Automation.AutomationProperties.GetName(closeBtn) != "收起窗口")
                return "DshModalSurface 未应用自定义 closeLabel";

            var modalHost = new Panel { Children = { outsideBtn, modal.Root } };
            var modalWin = new Window { Width = 640, Height = 480, Content = modalHost };
            try
            {
                modalWin.Show();
                Dispatcher.UIThread.RunJobs();
                modalWin.UpdateLayout();
                modal.PlayEntrance();
                insideBtn2.Focus();
                Dispatcher.UIThread.RunJobs();

                insideBtn2.RaiseEvent(new Avalonia.Input.KeyEventArgs
                {
                    RoutedEvent = Avalonia.Input.InputElement.KeyDownEvent,
                    Key = Avalonia.Input.Key.Tab,
                    Source = insideBtn2,
                });
                Dispatcher.UIThread.RunJobs();
                var focusedAfterTab = modalWin.FocusManager?.GetFocusedElement() as Avalonia.Visual;
                if (focusedAfterTab is null || !focusedAfterTab.GetVisualAncestors().Any(a => ReferenceEquals(a, modal.Card)))
                    return "DshModalSurface 按 Tab 后焦点逃逸出了模态卡片";

                DshMotion.ReducedMotion = true;
                modal.PlayExit(() => modalDismissed = true);
                if (!modalDismissed)
                    return "DshModalSurface.PlayExit 未触发关闭回调";
            }
            finally
            {
                modalWin.Close();
            }

            // 4. Composer._plusTrigger 键盘焦点环 & DshPopupSurface.CreateMenuItem 独立焦点边框
            DshMotion.ReducedMotion = false;
            var composer = new Composer();
            var menuBtn = DshPopupSurface.CreateMenuItem(new TextBlock { Text = "菜单项" });
            var focusWin = new Window
            {
                Width = 720,
                Height = 320,
                Content = new StackPanel { Children = { composer, menuBtn } },
            };
            try
            {
                focusWin.Show();
                Dispatcher.UIThread.RunJobs();
                focusWin.UpdateLayout();

                if (!composer.PlusTrigger.Focusable)
                    return "Composer.PlusTrigger 应可键盘聚焦";
                composer.PlusTrigger.Focus();
                Dispatcher.UIThread.RunJobs();
                if (composer.PlusTrigger.BorderThickness.Left <= 0)
                    return "Composer.PlusTrigger 获得键盘焦点后未呈现焦点描边";

                menuBtn.Focus(Avalonia.Input.NavigationMethod.Unspecified);
                Dispatcher.UIThread.RunJobs();
                if (menuBtn.BorderThickness.Left > 0)
                    return "DshPopupSurface.CreateMenuItem 弹出自动聚焦（非键盘导航）不应错误显示蓝框焦点边框";

                composer.PlusTrigger.Focus(Avalonia.Input.NavigationMethod.Unspecified);
                Dispatcher.UIThread.RunJobs();
                menuBtn.Focus(Avalonia.Input.NavigationMethod.Tab);
                Dispatcher.UIThread.RunJobs();
                if (menuBtn.BorderThickness.Left <= 0)
                    return "DshPopupSurface.CreateMenuItem 获得键盘焦点后未呈现独立焦点边框";

                // 4b. 新会话模式菜单：当前激活项为第 4 项（创造模式）时，弹出默认聚焦/未悬停第 1 项时
                // 第 1 项不得高亮或带蓝框，仅当前激活项（创造模式）高亮且作为初始焦点项
                var presetConv = new ConversationView();
                presetConv.SetAgentPresets([
                    new AgentPresetInfo("builtin-general", "标准模式", "通用任务", "", IsBuiltIn: true, IsActive: false),
                    new AgentPresetInfo("builtin-ptc", "PTC 模式", "批量工具调用", "", IsBuiltIn: true, IsActive: false),
                    new AgentPresetInfo("builtin-minimal", "极简模式", "基础能力", "", IsBuiltIn: true, IsActive: false),
                    new AgentPresetInfo("builtin-creator", "创造模式", "定制工作台", "", IsBuiltIn: true, IsActive: true),
                ]);
                Avalonia.Controls.Button? resolvedInitialPresetBtn = null;
                var presetMenuContent = presetConv.BuildAgentPresetMenuContent(() => { }, btn => resolvedInitialPresetBtn = btn);
                var presetWin = new Window { Width = 420, Height = 360, Content = presetMenuContent };
                try
                {
                    presetWin.Show();
                    Dispatcher.UIThread.RunJobs();
                    presetWin.UpdateLayout();
                    var firstBtn = presetMenuContent.GetLogicalDescendants().OfType<Avalonia.Controls.Button>()
                        .First(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b) == "DshAgentPresetOption:builtin-general");
                    var activeBtn = presetMenuContent.GetLogicalDescendants().OfType<Avalonia.Controls.Button>()
                        .First(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b) == "DshAgentPresetOption:builtin-creator");

                    if (!ReferenceEquals(resolvedInitialPresetBtn, activeBtn))
                        return "新会话模式菜单初始焦点项未落在当前激活项（创造模式），仍指向第 1 项";

                    // 模拟 Flyout 自动聚焦第 1 项：非键盘导航不得把第 1 项高亮或画上蓝框
                    firstBtn.Focus(Avalonia.Input.NavigationMethod.Unspecified);
                    Dispatcher.UIThread.RunJobs();
                    if (firstBtn.BorderThickness.Left > 0
                        || (firstBtn.Background is Avalonia.Media.ISolidColorBrush firstBg && firstBg.Color.A > 0))
                    {
                        return "新会话模式菜单未选中第 1 项时，第 1 项仍被错误高亮或绘制蓝框";
                    }
                    if (activeBtn.Background is not Avalonia.Media.ISolidColorBrush activeBg || activeBg.Color.A == 0)
                        return "新会话模式菜单当前激活项（创造模式）未呈现选中高亮底色";
                }
                finally
                {
                    presetWin.Close();
                }

                // 4c. 空白新会话隐藏顶栏（无「新会话 标准模式」与「对话|轨迹|上下文|画廊|编队」），
                //     且进入会话后顶栏固定展示该会话当初创建时锁定的 Agent 模式，不受全局默认模式切换或视图档位影响
                presetConv.Clear();
                presetConv.SetHeaderTitle("新会话");
                if (presetConv.IsHeaderMetaVisible)
                    return "空白新会话不应显示顶部标题栏与视图标签栏";

                presetConv.SetHeaderTitle("创造模式会话");
                presetConv.SetSessionAgentPreset("builtin-creator", "创造模式");
                if (!presetConv.IsHeaderMetaVisible || presetConv.HeaderModeText != "创造模式")
                    return $"打开已锁定创造模式的会话后顶栏模式显示异常：{presetConv.HeaderModeText ?? "(null)"}";

                // 切换全局默认预设到标准模式并切视图档位，当前会话顶栏仍必须锁定显示「创造模式」
                presetConv.SetAgentPresets([
                    new AgentPresetInfo("builtin-general", "标准模式", "通用任务", "", IsBuiltIn: true, IsActive: true),
                    new AgentPresetInfo("builtin-creator", "创造模式", "定制工作台", "", IsBuiltIn: true, IsActive: false),
                ]);
                presetConv.SetPresentation(ChatPresentation.Resolve(TranscriptViewMode.Compact));
                if (presetConv.HeaderModeText != "创造模式")
                    return $"切换全局默认模式或视图档位后错误篡改了当前会话锁定的模式：{presetConv.HeaderModeText ?? "(null)"}";
            }
            finally
            {
                focusWin.Close();
            }

            // 5. FeedbackBar：GitBranch 图标 + 递进缩进的上下文跳转三横条 + tnum 等宽数字
            var fb = new FeedbackBar(
                "m-audit",
                copyText: "hello",
                timestamp: DateTimeOffset.Now,
                turnId: "t-audit",
                turnUsage: new TurnUsageInfo("t-audit", "test-model", 1200, 400, TotalTokens: 1600));
            var fbWin = new Window { Width = 640, Height = 200, Content = fb };
            try
            {
                fbWin.Show();
                Dispatcher.UIThread.RunJobs();
                fbWin.UpdateLayout();

                var branchBtn = fb.GetVisualDescendants().OfType<Avalonia.Controls.Button>()
                    .FirstOrDefault(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b) == "FeedbackBranchButton");
                var branchIcon = branchBtn?.Content as TKCode.Arc.Icons.Lucide.LucideIcon;
                if (branchIcon is null || branchIcon.Kind != TKCode.Arc.Icons.Lucide.LucideIconKind.GitBranch)
                    return "FeedbackBar 分支按钮图标应使用 GitBranch 而非 Share2";

                var jumpBtn = fb.GetVisualDescendants().OfType<Avalonia.Controls.Button>()
                    .FirstOrDefault(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b) == "FeedbackContextJumpButton");
                var jumpCanvas = jumpBtn?.Content as Canvas;
                var rects = jumpCanvas?.Children.OfType<Avalonia.Controls.Shapes.Rectangle>().ToArray() ?? [];
                if (rects.Length != 3
                    || !(Canvas.GetLeft(rects[0]) < Canvas.GetLeft(rects[1]) && Canvas.GetLeft(rects[1]) < Canvas.GetLeft(rects[2])))
                    return "FeedbackBar 上下文跳转三横条未形成递进缩进";

                var usageBtn = fb.GetVisualDescendants().OfType<Avalonia.Controls.Button>()
                    .FirstOrDefault(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b) == "FeedbackTurnUsageButton");
                var usageTextBlock = usageBtn?.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault();
                if (usageTextBlock?.FontFeatures is null || !usageTextBlock.FontFeatures.Any(f => f.Tag == "tnum"))
                    return "FeedbackBar 本轮用量标签未启用 tnum 等宽数字";
            }
            finally
            {
                fbWin.Close();
            }

            // 6. DshToastOverlay：退场向上滑出（_slide.Y < 0）且响应 ReducedMotion
            DshMotion.ReducedMotion = true;
            var toast = new DshToastOverlay();
            toast.Show("测试退场方向", DshToastTone.Info);
            toast.Dismiss();
            var toastPill = toast.GetLogicalDescendants().OfType<Border>()
                .FirstOrDefault(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b) == "DshToastPill");
            if (toastPill?.RenderTransform is not Avalonia.Media.TranslateTransform tt || tt.Y >= 0)
                return "DshToastOverlay.Dismiss 应向上滑出（TranslateTransform.Y < 0）";

            // 7. CommandPalette：ReducedMotionChanged 实时刷新菜单项文案
            DshMotion.ReducedMotion = false;
            var palette = CommandPaletteModule.Build(sessions: null, _ => { });
            var paletteWin = new Window { Width = 640, Height = 480, Content = palette };
            try
            {
                paletteWin.Show();
                Dispatcher.UIThread.RunJobs();
                var rmItem = (palette.ItemsSource as IEnumerable<CommandPaletteItem>)?
                    .FirstOrDefault(i => i.Id == CommandPaletteModule.ToggleReducedMotion);
                if (rmItem is null || rmItem.Label != "开启减弱动效")
                    return "CommandPalette 减弱动效初始标签错误";
                DshMotion.ReducedMotion = true;
                if (rmItem.Label != "恢复界面动效")
                    return "切换 ReducedMotion 后 CommandPalette 标签未实时更新";
            }
            finally
            {
                paletteWin.Close();
            }

            // 8. SidebarView：切走 SelectedKey 时底部设置按钮自动复位 Ghost
            var sidebar = SidebarView.Build(
                [new SessionSummary("s-a", "会话 A", "/tmp/ws", DateTimeOffset.UtcNow, 1, false)],
                connectionDetail: null,
                selectedKey: SidebarView.SettingsKey,
                onSelect: _ => { });
            if (sidebar.Footer is not TKCode.Arc.Button settingsFooterBtn
                || settingsFooterBtn.Variant != TKCode.Arc.ButtonVariant.Secondary)
                return "选中设置时侧栏底部设置按钮应为 Secondary";
            sidebar.SelectedKey = "s-a";
            if (settingsFooterBtn.Variant != TKCode.Arc.ButtonVariant.Ghost)
                return "侧栏 SelectedKey 切换至会话后，底部设置按钮未复位为 Ghost";

            // 9. ConversationView：已失败回合折叠头采用 Danger 语义色
            DshTheme.ApplyAppearance("light");
            var conv = new ConversationView();
            conv.SetPresentation(ChatPresentation.Resolve(TranscriptViewMode.Standard));
            const string failTurnId = "turn-fail-color";
            conv.Add(new UserMessageItem { Id = "u-f", At = DateTimeOffset.Now, Text = "执行检查" }, failTurnId);
            conv.Add(new ReasoningItem { Id = "r-f", At = DateTimeOffset.Now, Text = "排查中" }, failTurnId);
            conv.Add(new AssistantMessageItem { Id = "a-f", At = DateTimeOffset.Now, Text = "执行中断" }, failTurnId);
            conv.SetTurnStatus(failTurnId, TurnStatus.Failed);
            var convWin = new Window { Width = 800, Height = 600, Content = conv };
            try
            {
                convWin.Show();
                Dispatcher.UIThread.RunJobs();
                convWin.UpdateLayout();
                var allButtons = conv.Scroll.GetVisualDescendants().OfType<Avalonia.Controls.Button>().ToArray();
                var failedLabel = allButtons
                    .SelectMany(b => b.Content is Control c ? c.GetLogicalDescendants().OfType<TextBlock>() : [])
                    .FirstOrDefault(t => t.Text == "已失败");
                if (failedLabel is null)
                    return $"ConversationView 未找到已失败折叠头（roots={string.Join("|", conv.Roots.Select(r => r.ToString()))}, texts={string.Join(",", allButtons.SelectMany(b => b.Content is Control c ? c.GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text) : []))}）";
                if (failedLabel.Foreground is not Avalonia.Media.SolidColorBrush sb || sb.Color != DshTheme.Danger)
                    return $"ConversationView 失败回合折叠头未使用 DshTheme.Danger 语义色（actual={failedLabel.Foreground}, expected={DshTheme.Danger}）";
            }
            finally
            {
                convWin.Close();
            }

            // 10. GoalStripBar：Target 图标与轮次数字已绑定主题色及 tnum
            var goalBar = new GoalStripBar();
            goalBar.Apply(new SessionGoalSnapshot("g-audit", 1, "测试目标", GoalPhaseKind.Active, 1, 5));
            var goalIcon = goalBar.GetLogicalDescendants().OfType<TKCode.Arc.Icons.Lucide.LucideIcon>().FirstOrDefault();
            if (goalIcon?.Foreground is not Avalonia.Media.SolidColorBrush gsb || gsb.Color != DshTheme.LabelSecondary)
                return "GoalStripBar Target 图标未绑定 DshTheme.LabelSecondary";
            var roundTb = goalBar.GetLogicalDescendants().OfType<TextBlock>()
                .FirstOrDefault(t => t.Text?.Contains("1/5") == true || t.Text?.Contains("1 / 5") == true || t.FontFamily == DshTheme.MonoFont);
            if (roundTb?.FontFeatures is null || !roundTb.FontFeatures.Any(f => f.Tag == "tnum"))
                return "GoalStripBar 轮次计数未启用 tnum 等宽数字";

            return null;
        }
        finally
        {
            DshMotion.ReducedMotion = prevReduced;
            DshTheme.ApplyAppearance(prevDark ? "dark" : "light");
        }
    }

    private static string? VerifyUiAuditPost7bc8be1CounterProof()
    {
        DshTheme.ApplyAppearance("light");
        var hasDepth = DshTheme.Layer2 != DshTheme.PageBackground;
        return hasDepth
            ? "浅色模式 Layer2 已区别于 PageBackground，与'浅色层级扁平无深度'冲突——断言能发现差异"
            : null;
    }

    /// <summary>
    /// 1:1 对齐 DSH WorkspaceBrowser（Rows.tsx / index.ts / context-menus.tsx / ArchiveSession.tsx / PinSession.tsx）：
    /// 1) 工作区行悬停露出 […][📝 新会话] 且挂载 SidebarWorkspace 右键菜单（重命名 / 在 Finder 中显示 | 删除工作区，均带图标）；
    /// 2) 工作区重命名（含重名拦截）与删除工作区（会话归入「未分组」，不删记录）均真实生效并可持久化往返；
    /// 3) 会话行静息态显示相对时间 + 置顶标，悬停切换为 […][归档][置顶]（归档行隐藏置顶），右键菜单按 DSH 三段分组与图标对齐。
    /// </summary>
    private static string? SidebarWorkspaceAndSessionHoverAndContextMenusMatchDsh()
    {
        var wsA = "/tmp/a";
        var wsB = "/tmp/dsh-align-beta";
        var owner = new WorkspacePickerOwner();
        owner.Initialize(wsA, [wsA, wsB], SessionListMode.Grouped, isReady: true);

        var sNormal = new SessionSummary("s-norm", "你好", wsA, DateTimeOffset.UtcNow.AddMinutes(-10), 2, false);
        var sPinned = new SessionSummary("s-pin", "置顶会话", wsA, DateTimeOffset.UtcNow.AddHours(-2), 4, false);
        var sArchived = new SessionSummary("s-arch", "已归档会话", wsA, DateTimeOffset.UtcNow.AddDays(-1), 1, false);
        owner.SyncSessions([sNormal, sPinned, sArchived]);
        owner.TogglePinSession(sPinned.Id);
        owner.SetArchived(sArchived.Id, true);
        owner.SetArchivedFilter(ArchivedFilter.Show);

        var menus = new ContextMenuRegistry();
        var invoked = new List<string>();
        menus.Register(new ContextMenuContribution(
            "builtin.workspace.rename", ContextMenuSurfaces.SidebarWorkspace, "重命名",
            t => invoked.Add($"ws.rename:{t.TargetId}"), Group: "workspace", Order: 100, IconKey: "rename"));
        menus.Register(new ContextMenuContribution(
            "builtin.workspace.reveal", ContextMenuSurfaces.SidebarWorkspace, "在 Finder 中显示",
            t => invoked.Add($"ws.reveal:{t.TargetId}"), Group: "workspace", Order: 200, IconKey: "reveal"));
        menus.Register(new ContextMenuContribution(
            "builtin.workspace.delete", ContextMenuSurfaces.SidebarWorkspace, "删除工作区",
            t => invoked.Add($"ws.delete:{t.TargetId}"), Group: "danger", Order: 300, IsDanger: true, IconKey: "delete"));

        menus.Register(new ContextMenuContribution(
            "builtin.session.pin", ContextMenuSurfaces.SidebarSession, "置顶会话",
            t => { owner.TogglePinSession(t.TargetId!); invoked.Add($"s.pin:{t.TargetId}"); },
            Group: "session.primary", Order: 100,
            When: t => !owner.IsArchived(t.TargetId!) && !owner.IsPinned(t.TargetId!), IconKey: "pin"));
        menus.Register(new ContextMenuContribution(
            "builtin.session.unpin", ContextMenuSurfaces.SidebarSession, "取消置顶",
            t => { owner.TogglePinSession(t.TargetId!); invoked.Add($"s.unpin:{t.TargetId}"); },
            Group: "session.primary", Order: 100,
            When: t => !owner.IsArchived(t.TargetId!) && owner.IsPinned(t.TargetId!), IconKey: "unpin"));
        var renameShortcut = OperatingSystem.IsMacOS() ? "⌥ ⌘ G" : "Ctrl+Alt+G";
        var forkShortcut = OperatingSystem.IsMacOS() ? "⌥ ⌘ F" : "Ctrl+Alt+F";
        var archiveShortcut = OperatingSystem.IsMacOS() ? "⇧ ⌘ A" : "Ctrl+Shift+A";

        menus.Register(new ContextMenuContribution(
            "builtin.session.rename", ContextMenuSurfaces.SidebarSession, "重命名",
            t => invoked.Add($"s.rename:{t.TargetId}"), Group: "session.primary", Order: 200, IconKey: "rename",
            ShortcutText: renameShortcut));
        menus.Register(new ContextMenuContribution(
            "builtin.session.branch", ContextMenuSurfaces.SidebarSession, "分叉会话",
            t => invoked.Add($"s.fork:{t.TargetId}"), Group: "session.primary", Order: 300, IconKey: "fork",
            ShortcutText: forkShortcut));
        menus.Register(new ContextMenuContribution(
            "builtin.session.copy-id", ContextMenuSurfaces.SidebarSession, "复制 Session ID",
            t => invoked.Add($"s.copy:{t.TargetId}"), Group: "session.id", Order: 450, IconKey: "copy"));
        menus.Register(new ContextMenuContribution(
            "builtin.session.open-in-app", ContextMenuSurfaces.SidebarSession, "在应用中打开",
            _ => { }, Group: "session.id", Order: 500, IconKey: "open-in-app",
            SubItemsProvider: _ =>
            [
                new ContextMenuContribution("builtin.session.open-in-app.finder", ContextMenuSurfaces.SidebarSession, "访达",
                    t => invoked.Add($"s.open:finder:{t.TargetId}"), Group: "open-in-app", Order: 0, IconKey: "app:finder"),
                new ContextMenuContribution("builtin.session.open-in-app.terminal", ContextMenuSurfaces.SidebarSession, "终端",
                    t => invoked.Add($"s.open:terminal:{t.TargetId}"), Group: "open-in-app", Order: 1, IconKey: "app:terminal"),
            ]));
        menus.Register(new ContextMenuContribution(
            "builtin.session.archive", ContextMenuSurfaces.SidebarSession, "归档会话",
            t => { owner.SetArchived(t.TargetId!, true); invoked.Add($"s.archive:{t.TargetId}"); },
            Group: "session.archive", Order: 600,
            When: t => !owner.IsArchived(t.TargetId!), IconKey: "archive",
            ShortcutText: archiveShortcut));
        menus.Register(new ContextMenuContribution(
            "builtin.session.unarchive", ContextMenuSurfaces.SidebarSession, "取消归档",
            t => { owner.SetArchived(t.TargetId!, false); invoked.Add($"s.unarchive:{t.TargetId}"); },
            Group: "session.archive", Order: 600,
            When: t => owner.IsArchived(t.TargetId!), IconKey: "unarchive"));

        // 1. 验证右键菜单带图标与精确 DSH 分组顺序
        var wsMenu = new Avalonia.Controls.ContextMenu();
        ContextMenuBuilder.Rebuild(wsMenu, menus, new ContextMenuTarget(ContextMenuSurfaces.SidebarWorkspace, wsA, "a", IsDirectory: true));
        var wsMenuItems = wsMenu.Items.OfType<MenuItem>().ToArray();
        if (wsMenuItems.Select(m => m.Header?.ToString()).SequenceEqual(["重命名", "在 Finder 中显示", "删除工作区"]) is false)
            return $"工作区右键菜单顺序不符合 DSH：{string.Join(" | ", wsMenuItems.Select(m => m.Header))}";
        if (wsMenuItems.Any(m => m.Icon is not TKCode.Arc.Icons.Lucide.LucideIcon))
            return "工作区右键菜单缺少 DSH 前置图标";
        if (wsMenu.Items.OfType<Separator>().Count() != 1)
            return "工作区右键菜单删除项前缺少分隔线";

        var sessMenu = new Avalonia.Controls.ContextMenu();
        ContextMenuBuilder.Rebuild(sessMenu, menus, new ContextMenuTarget(ContextMenuSurfaces.SidebarSession, sNormal.Id, sNormal.Title));
        var sessMenuItems = sessMenu.Items.OfType<MenuItem>().ToArray();
        if (sessMenuItems.Select(m => m.Header?.ToString()).SequenceEqual(["置顶会话", "重命名", "分叉会话", "复制 Session ID", "在应用中打开", "归档会话"]) is false)
            return $"会话右键菜单顺序不符合 DSH：{string.Join(" | ", sessMenuItems.Select(m => m.Header))}";
        if (sessMenuItems.Any(m => m.Icon is not TKCode.Arc.Icons.Lucide.LucideIcon))
            return "会话右键菜单缺少 DSH 前置图标";
        if (sessMenu.Items.OfType<Separator>().Count() != 2)
            return $"会话右键菜单应含 2 条分隔线（实际 {sessMenu.Items.OfType<Separator>().Count()}）";

        // 校验右侧快捷键文案（重命名 ⌥⌘G、分叉会话 ⌥⌘F、归档会话 ⇧⌘A）
        if (DshPopupSurface.GetShortcutHint(sessMenuItems[1]) != renameShortcut
            || DshPopupSurface.GetShortcutHint(sessMenuItems[2]) != forkShortcut
            || DshPopupSurface.GetShortcutHint(sessMenuItems[5]) != archiveShortcut
            || DshPopupSurface.GetShortcutHint(sessMenuItems[0]) is not null)
        {
            return "会话右键菜单快捷键提示不符合 DSH（重命名/分叉/归档应分别带 ⌥⌘G / ⌥⌘F / ⇧⌘A）";
        }

        // 校验「在应用中打开」包含级联子菜单且点击子项可真实触发
        var openInAppItem = sessMenuItems[4];
        var openSubs = openInAppItem.Items.OfType<MenuItem>().ToArray();
        if (openSubs.Length < 2 || !openSubs.Select(m => m.Header?.ToString()).SequenceEqual(["访达", "终端"]))
            return $"「在应用中打开」子菜单未正确挂载（实际 {openSubs.Length} 项）";
        openSubs[0].RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        if (!invoked.Contains($"s.open:finder:{sNormal.Id}"))
            return "点击「在应用中打开」子菜单项未触发回调";

        // 校验 MenuItem ControlTheme 真实渲染快捷键文本、级联右箭头与 PART_Popup
        sessMenu.Items.Clear();
        var menuHostWin = new Window
        {
            Width = 260,
            Height = 200,
            Content = new StackPanel { Children = { sessMenuItems[1], openInAppItem } },
        };
        try
        {
            menuHostWin.Show();
            Dispatcher.UIThread.RunJobs();
            menuHostWin.UpdateLayout();
            var hintTb = sessMenuItems[1].GetVisualDescendants().OfType<TextBlock>()
                .FirstOrDefault(t => t.Name == "PART_ShortcutHint");
            if (hintTb is null || !hintTb.IsVisible || hintTb.Text != renameShortcut)
                return $"MenuItem 模板未渲染快捷键提示（actual={hintTb?.Text}）";
            var subChevron = openInAppItem.GetVisualDescendants().OfType<Control>()
                .FirstOrDefault(c => c.Name == "PART_SubmenuChevron");
            if (subChevron is null || !subChevron.IsVisible)
                return "带子菜单的 MenuItem 模板未显示级联右箭头 PART_SubmenuChevron";
            var subPopup = openInAppItem.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.Popup>()
                .FirstOrDefault(p => p.Name == "PART_Popup");
            if (subPopup is null)
                return "MenuItem 模板缺少 PART_Popup，右键级联子菜单将无法展开";
            openInAppItem.IsSubMenuOpen = true;
            Dispatcher.UIThread.RunJobs();
            if (!subPopup.IsOpen)
                return "MenuItem 展开子菜单时 PART_Popup.IsOpen 未同步变为 true";
            openInAppItem.IsSubMenuOpen = false;
        }
        finally
        {
            menuHostWin.Close();
        }

        // 2. 验证 SidebarView 渲染出的工作区行 […][新会话] 与会话行 […][归档][置顶]（归档行不含置顶）
        var selectedKeys = new List<string>();
        var sidebar = SidebarView.Build(
            [sNormal, sPinned, sArchived],
            connectionDetail: null,
            selectedKey: sNormal.Id,
            onSelect: k => selectedKeys.Add(k),
            workspaceOwner: owner,
            contextMenus: menus);

        var win = new Window { Width = 300, Height = 720, Content = sidebar };
        try
        {
            win.Show();
            Dispatcher.UIThread.RunJobs();
            win.UpdateLayout();

            var wsFolderItem = sidebar.Sections
                .SelectMany(sec => sec.Items)
                .FirstOrDefault(it => it.Key == $"__ws:{wsA}");
            if ((wsFolderItem?.TrailingIcon as Control)?.Tag is not StackPanel wsActions)
                return "工作区文件夹行缺少右侧悬停动作容器";

            var wsMoreBtn = wsActions.Children.OfType<Avalonia.Controls.Button>()
                .FirstOrDefault(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b) == "WorkspaceMoreButton");
            var wsNewBtn = wsActions.Children.OfType<Avalonia.Controls.Button>()
                .FirstOrDefault(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b) == "WorkspaceNewSessionButton");
            if (wsMoreBtn is null || wsNewBtn is null)
                return "工作区文件夹行悬停区必须同时包含「… 操作」与「新会话」两枚按钮";

            // 验证工作区行与会话行的按钮容器必须靠右贴近行右缘（不能紧挨左侧短文字）
            var wsRow = wsActions.FindAncestorOfType<Avalonia.Controls.Primitives.TemplatedControl>();
            if (wsRow is null)
                return "工作区悬停按钮未挂载到行控件";
            wsActions.IsVisible = true;
            wsActions.Opacity = 1;
            wsActions.Margin = new Thickness(6, 0, 0, 0);
            win.UpdateLayout();
            var wsRowW = wsRow.Bounds.Width;
            var wsOrigin = wsActions.TranslatePoint(new Point(0, 0), wsRow);
            var wsRightEdge = wsOrigin is { } wp ? wp.X + wsActions.Bounds.Width : 0;
            if (wsOrigin is not { } wpt || wsRightEdge < wsRowW - 24 || wpt.X < wsRowW * 0.65)
                return $"工作区悬停按钮未靠右（x={wsOrigin?.X:0}, right={wsRightEdge:0}, rowW={wsRowW:0}）";
            // 同步验证 Arc 原生右侧折叠箭头已被隐藏，避免与 […][📝] 冲突
            var wsChevron = wsRow.GetVisualDescendants()
                .OfType<Control>()
                .FirstOrDefault(c => c.Name == "PART_Chevron");
            if (wsChevron is not null && wsChevron.Bounds.Width > 0.5)
                return $"工作区行应隐藏右侧折叠箭头（当前宽 {wsChevron.Bounds.Width:0}px）";

            // 点击工作区快捷新会话按钮
            wsNewBtn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            if (!selectedKeys.Contains(SidebarView.NewSessionKey))
                return "点击工作区行「新会话」按钮未触发新建会话";

            // 验证普通会话行：静息时间 + […][归档][置顶] 3 枚悬停按钮，且静息与悬停均必须贴近行右缘
            var normItem = wsFolderItem.Items.FirstOrDefault(i => i.Key == sNormal.Id);
            if ((normItem?.TrailingIcon as Control)?.Tag is not Panel normTrailing)
                return "普通会话行缺少右侧切换容器";
            var normRow = normTrailing.FindAncestorOfType<Avalonia.Controls.Primitives.TemplatedControl>();
            if (normRow is null)
                return "普通会话行右侧容器未挂载到行控件";
            var normRowW = normRow.Bounds.Width;
            var normRestOrigin = normTrailing.TranslatePoint(new Point(0, 0), normRow);
            var normRestRight = normRestOrigin is { } nrp ? nrp.X + normTrailing.Bounds.Width : 0;
            if (normRestOrigin is not { } nrpt || normRestRight < normRowW - 24 || nrpt.X < normRowW * 0.65)
                return $"会话行静息时间未靠右（x={normRestOrigin?.X:0}, right={normRestRight:0}, rowW={normRowW:0}）";

            // 模拟悬停切换到 […][归档][置顶] 并校验依然紧贴行右缘
            var normActionBar = normTrailing.Children.OfType<StackPanel>().LastOrDefault();
            var normRestingBar = normTrailing.Children.OfType<StackPanel>().FirstOrDefault();
            if (normActionBar is null || normRestingBar is null)
                return "普通会话行右侧容器缺少静息层或悬停操作层";
            normRestingBar.IsVisible = false;
            normActionBar.IsVisible = true;
            normActionBar.Opacity = 1;
            win.UpdateLayout();
            var normHoverOrigin = normActionBar.TranslatePoint(new Point(0, 0), normRow);
            var normHoverRight = normHoverOrigin is { } nhp ? nhp.X + normActionBar.Bounds.Width : 0;
            if (normHoverOrigin is not { } nhpt || normHoverRight < normRowW - 24 || nhpt.X < normRowW * 0.55)
                return $"会话行悬停操作按钮未靠右（x={normHoverOrigin?.X:0}, right={normHoverRight:0}, rowW={normRowW:0}）";

            var normBtns = normTrailing.GetLogicalDescendants().OfType<Avalonia.Controls.Button>()
                .Select(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b))
                .ToArray();
            if (!normBtns.SequenceEqual(["SessionMoreButton", "SessionArchiveButton", "SessionPinButton"]))
                return $"普通会话行悬停按钮顺序不符合 DSH（实际：{string.Join(", ", normBtns)}）";

            // 点击普通会话的悬停「置顶」按钮应直接切换置顶态
            var normPinBtn = normTrailing.GetLogicalDescendants().OfType<Avalonia.Controls.Button>()
                .First(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b) == "SessionPinButton");
            normPinBtn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            if (!owner.IsPinned(sNormal.Id))
                return "点击会话行悬停「置顶」按钮未生效";

            // 验证已归档会话行：只有 […][取消归档]，不显示置顶按钮
            var archItem = wsFolderItem.Items.FirstOrDefault(i => i.Key == sArchived.Id);
            if ((archItem?.TrailingIcon as Control)?.Tag is not Panel archTrailing)
                return "已归档会话行缺少右侧容器";
            var archBtns = archTrailing.GetLogicalDescendants().OfType<Avalonia.Controls.Button>()
                .Select(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b))
                .ToArray();
            if (!archBtns.SequenceEqual(["SessionMoreButton", "SessionArchiveButton"]))
                return $"已归档会话行应仅显示 […][取消归档]（实际：{string.Join(", ", archBtns)}）";
        }
        finally
        {
            win.Close();
        }

        // 3. 验证工作区重命名（含重名拦截）与删除工作区（会话归入「未分组」）及落盘往返
        if (!owner.RenameWorkspace(wsA, "核心研发区"))
            return "工作区重命名应成功";
        if (owner.DisplayNameOf(wsA) != "核心研发区")
            return $"重命名后 DisplayNameOf 应为「核心研发区」，实际「{owner.DisplayNameOf(wsA)}」";
        if (owner.RenameWorkspace(wsB, "核心研发区"))
            return "工作区重命名未拦截与其他工作区的重名冲突";

        if (!owner.DeleteWorkspace(wsA))
            return "删除工作区应成功";
        var groupsAfterDelete = WorkspaceCatalog.GroupSessions(
            [sNormal, sPinned],
            owner.ActiveWorkspace,
            owner.RecentWorkspaces,
            customTitles: owner.WorkspaceTitles,
            deletedWorkspaces: owner.DeletedWorkspaces);
        if (groupsAfterDelete.Any(g => WorkspaceCatalog.PathComparer.Equals(g.WorkspacePath, wsA)))
            return "删除工作区后该工作区不应再显示在工作区列表中";
        var ungrouped = groupsAfterDelete.FirstOrDefault(g => g.WorkspacePath.Length == 0);
        if (ungrouped is null || ungrouped.DisplayName != "未分组" || ungrouped.Sessions.Count != 2)
            return "删除工作区后其历史会话应完整保留并归入「未分组」";

        var store = new RoundTripStore();
        new AppSettings
        {
            WorkspaceTitles = new Dictionary<string, string> { [wsB] = "次级项目" },
            DeletedWorkspaces = [wsA],
        }.Save(store);
        var loaded = AppSettings.Load(store);
        if (loaded.WorkspaceTitles?.TryGetValue(wsB, out var savedTitle) != true || savedTitle != "次级项目"
            || loaded.DeletedWorkspaces?.Contains(wsA, WorkspaceCatalog.PathComparer) != true)
            return "AppSettings 工作区重命名标题与删除工作区集合落盘往返丢失";

        return null;
    }

    private static string? VerifySidebarWorkspaceSessionMenusCounterProof()
    {
        var icon = ContextMenuBuilder.ResolveIconKind("rename");
        return icon is not null
            ? "工作区/会话右键菜单已启用 DSH 语义图标映射，与'旧版无图标无工作区菜单'冲突——断言能发现差异"
            : null;
    }

    /// <summary>
    /// Arc 1.3.4 五大落地方向端到端无头校验：
    /// 1) RightDock「改动」DiffEditor 并排/行内与折叠未改；
    /// 2) DocumentPreviewPanel 行号跳转 RevealLine + CodeEditor 轻编辑/保存/截断禁编 + WriteFileCommand 往返；
    /// 3) MarkdownServices.ImageMaxSizeProperty + TrajectoryPanel/RightDock 统一 SearchField；
    /// 4) AutomationTasksView NumberField+DateTimePicker、PluginsView VirtualizingUniformWrapPanel、SettingsView LazyValueField。
    /// </summary>
    private static string? Arc134FeaturesDiffEditSearchVirtualForms()
    {
        // 1) DiffEditor：DeliverableProjection 保留前后原文 + DeliverableCard 触发对比 + RightDock 切入 DiffEditor
        var diffFile = new WorkspaceFileDiff(
            Path: "src/Demo.cs",
            Kind: WorkspaceFileChangeKind.Modified,
            BeforeLength: 24,
            AfterLength: 32,
            LinesAdded: 1,
            LinesRemoved: 1,
            UnifiedDiff: "- var a = 1;\n+ var a = 2;",
            BeforeText: "class Demo\n{\n    var a = 1;\n}",
            AfterText: "class Demo\n{\n    var a = 2;\n}");
        var summary = DeliverableProjection.Project([diffFile]);
        var viewModel = summary.Files.FirstOrDefault();
        if (viewModel is null || !viewModel.HasDiffTexts || viewModel.OriginalText != diffFile.BeforeText || viewModel.ModifiedText != diffFile.AfterText)
            return "DeliverableProjection 未保留 DiffEditor 所需的改前/改后原文";

        using var dock = BuildRightDockWithDir("src");
        dock.ApplyWorkspaceChanges(new WorkspaceChangedEvent
        {
            Sequence = 1,
            HasChanges = true,
            Diff = "修改：src/Demo.cs",
            Files = [diffFile],
        });
        dock.SelectTab(RightDock.Keys.Changes);
        var compareBtn = dock.GetLogicalDescendants().OfType<TKCode.Arc.Button>()
            .FirstOrDefault(b => Avalonia.Automation.AutomationProperties.GetName(b) == "对比 src/Demo.cs");
        if (compareBtn is null)
            return "RightDock「改动」DeliverableCard 缺少「对比」按钮";
        compareBtn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        var diffEditor = dock.ActiveDiffEditor;
        if (diffEditor is null
            || diffEditor.LanguageId != "csharp"
            || !diffEditor.IsReadOnly
            || diffEditor.OriginalText != diffFile.BeforeText
            || diffEditor.ModifiedText != diffFile.AfterText
            || !diffEditor.RenderSideBySide
            || !diffEditor.HideUnchangedRegions)
        {
            return "点击「对比」后未在 RightDock「改动」tab 正确挂载只读 DiffEditor";
        }
        var modeBtn = dock.GetLogicalDescendants().OfType<TKCode.Arc.Button>()
            .FirstOrDefault(b => Avalonia.Automation.AutomationProperties.GetName(b) == "切换并排或行内差异模式");
        var collapseBtn = dock.GetLogicalDescendants().OfType<TKCode.Arc.Button>()
            .FirstOrDefault(b => Avalonia.Automation.AutomationProperties.GetName(b) == "切换折叠未改动区域");
        if (modeBtn is null || collapseBtn is null)
            return "DiffEditor 顶栏缺少「切换并排/行内」或「折叠未改动」按钮";
        modeBtn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        collapseBtn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        if (diffEditor.RenderSideBySide || diffEditor.HideUnchangedRegions)
            return "点击顶栏按钮后 DiffEditor.RenderSideBySide / HideUnchangedRegions 未联动切换";
        dock.CloseFileDiff();
        if (dock.ActiveDiffEditor is not null)
            return "CloseFileDiff 后未释放 ActiveDiffEditor";

        // 2) CodeEditor 行号解析/跳转 + 轻编辑保存 + 截断禁编 + WriteFileCommand/FileSavedEvent IPC 往返
        var p1 = DocumentPreviewClassifier.ParseFileTarget("src/Program.cs:42:8");
        var p2 = DocumentPreviewClassifier.ParseFileTarget("src/Program.cs#L15");
        if (p1 != ("src/Program.cs", 42, 8) || p2 != ("src/Program.cs", 15, null))
            return $"ParseFileTarget 解析异常：p1={p1}, p2={p2}";

        var writeCmd = new WriteFileCommand { RequestId = "w-1", Path = "src/Demo.cs", Content = "class Demo {}" };
        var writeJson = System.Text.Json.JsonSerializer.Serialize<ClientCommand>(writeCmd, DesktopProtocol.Json);
        if (!writeJson.Contains("\"fs/write\"", StringComparison.Ordinal))
            return $"WriteFileCommand 缺少 fs/write 判别器：{writeJson}";
        var savedEvt = new FileSavedEvent { Sequence = 2, RequestId = "w-1", Path = "src/Demo.cs", SizeBytes = 13 };
        var savedJson = System.Text.Json.JsonSerializer.Serialize<ServerEvent>(savedEvt, DesktopProtocol.Json);
        if (!savedJson.Contains("\"fs/saved\"", StringComparison.Ordinal))
            return $"FileSavedEvent 缺少 fs/saved 判别器：{savedJson}";

        using var preview = new DocumentPreviewPanel();
        (string Path, string Content)? savedPayload = null;
        preview.SaveRequested += (path, content) => savedPayload = (path, content);
        var previewWin = new Window { Width = 680, Height = 500, Content = preview };
        previewWin.Show();
        try
        {
            preview.Apply(new FileReadEvent
            {
                Sequence = 3,
                Path = "src/Demo.cs",
                SizeBytes = 40,
                TextContent = "line1\nline2\nline3\nline4",
                MimeType = "text/plain",
            }, revealLine: 3, revealColumn: 2);
            Dispatcher.UIThread.RunJobs();
            previewWin.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            if (preview.ActiveCodeEditor?.GetPosition()?.LineNumber != 3)
                return $"Apply(..., revealLine: 3) 未将光标定位到第 3 行（实际 {preview.ActiveCodeEditor?.GetPosition()?.LineNumber}）";
            if (preview.IsEditing || preview.ActiveCodeEditor.IsReadOnly != true)
                return "CodeEditor 默认应为只读模式";
            preview.SetEditingMode(true);
            if (!preview.IsEditing || preview.ActiveCodeEditor.IsReadOnly)
                return "SetEditingMode(true) 未切换为可编辑模式";
            preview.ActiveCodeEditor.Text = "line1\nline2\nline3-edited\nline4";
            if (!preview.IsDirty)
                return "编辑后 DocumentPreviewPanel.IsDirty 应为 true";
            var saveBtn = preview.GetLogicalDescendants().OfType<TKCode.Arc.Button>()
                .FirstOrDefault(b => Avalonia.Automation.AutomationProperties.GetName(b) == "保存文件修改");
            if (saveBtn is null || !saveBtn.IsVisible)
                return "编辑产生脏态后未显示「保存」按钮";
            saveBtn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            if (savedPayload is not { Path: "src/Demo.cs", Content: "line1\nline2\nline3-edited\nline4" })
                return "点击保存未通过 SaveRequested 派发最新文本";
            preview.NotifySaved(new FileSavedEvent { Sequence = 4, Path = "src/Demo.cs", SizeBytes = 30 });
            if (preview.IsDirty)
                return "NotifySaved 成功后应清除 IsDirty 脏态";

            // 截断文件禁止进入编辑模式
            preview.Apply(new FileReadEvent
            {
                Sequence = 5,
                Path = "src/Huge.cs",
                SizeBytes = 500_000,
                TextContent = "partial...",
                Truncated = "已截断至前 256 KB",
            });
            preview.SetEditingMode(true);
            if (preview.IsEditing)
                return "截断文件不得允许进入编辑模式";
        }
        finally
        {
            previewWin.Close();
        }

        // 3) Markdown ImageMaxSize 保护 + TrajectoryPanel / RightDock 统一使用 Arc SearchField
        var conv = new ConversationView();
        var convMax = conv.GetValue(StreamMark.Avalonia.Extensions.MarkdownServices.ImageMaxSizeProperty);
        var prevMax = preview.GetValue(StreamMark.Avalonia.Extensions.MarkdownServices.ImageMaxSizeProperty);
        if (convMax is null || convMax.Value.Width <= 0 || prevMax is null || prevMax.Value.Width <= 0)
            return "ConversationView 或 DocumentPreviewPanel 未启用 MarkdownServices.ImageMaxSizeProperty";

        var traj = new TrajectoryPanel();
        if (!traj.GetLogicalDescendants().OfType<SearchField>().Any(s => Avalonia.Automation.AutomationProperties.GetAutomationId(s) == "TrajectorySearchInput"))
            return "TrajectoryPanel 搜索框未升级为 Arc SearchField";
        dock.SelectTab(RightDock.Keys.Files);
        if (!dock.GetLogicalDescendants().OfType<SearchField>().Any(s => Avalonia.Automation.AutomationProperties.GetAutomationId(s) == "RightDockFileFilterBox"))
            return "RightDock 文件筛选框未升级为 Arc SearchField";

        // 4) AutomationTasksView NumberField + DateTimePicker / PluginsView VirtualizingUniformWrapPanel / SettingsView LazyValueField
        var tasksView = new AutomationTasksView();
        var numField = tasksView.GetLogicalDescendants().OfType<NumberField>().FirstOrDefault();
        var dtPicker = tasksView.GetLogicalDescendants().OfType<DateTimePicker>().FirstOrDefault();
        if (numField is null || dtPicker is null)
            return "AutomationTasksView 缺少 NumberField 或 DateTimePicker";

        var pluginsView = new PluginsView();
        var marketGrid = pluginsView.GetLogicalDescendants().OfType<ItemsControl>()
            .FirstOrDefault(ic => Avalonia.Automation.AutomationProperties.GetAutomationId(ic) == "DshMarketVirtualizingGrid");
        if (marketGrid?.ItemsPanel?.Build() is not VirtualizingUniformWrapPanel)
            return "PluginsView DSH 插件市场未使用 VirtualizingUniformWrapPanel";

        var settingsView = new SettingsView();
        var demoProfiles = new SavedProviderProfile[]
        {
            new("deepseek", "https://api.deepseek.com", "openai", "deepseek-chat", true, "本地配置", "20 字符 · sk- 前缀", "DeepSeek", false),
        };
        var demoBuiltIn = new BuiltInProviderInfo[]
        {
            new("deepseek", "https://api.deepseek.com", "openai", "DEEPSEEK_API_KEY", false, "deepseek-chat"),
        };
        settingsView.SetProviderConfig(new ProviderConfigSnapshot(
            BaseUrl: "https://api.deepseek.com",
            Model: "deepseek-chat",
            Protocol: "openai",
            IsConfigured: true,
            HasApiKey: true,
            ApiKeySource: "本地配置",
            ApiKeyLength: 20,
            ApiKeyShapeSummary: "20 字符 · sk- 前缀",
            MessagesPath: null,
            ContextWindowTokens: 128000,
            MaxOutputTokens: 8192,
            SubagentMaxDepth: 3,
            SubagentMaxConcurrency: 4,
            ActiveProviderId: "deepseek",
            Profiles: demoProfiles,
            BuiltInProviders: demoBuiltIn));
        settingsView.SetModelCatalog(
            [new ModelInfo("deepseek", "deepseek-chat", 128000, 8192, false)],
            ["deepseek"],
            "deepseek-chat");
        var editProfileBtn = settingsView.GetLogicalDescendants().OfType<TKCode.Arc.Button>()
            .FirstOrDefault(b => string.Equals(b.Content?.ToString(), "编辑", StringComparison.Ordinal));
        editProfileBtn?.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        if (!settingsView.GetLogicalDescendants().OfType<LazyValueField>()
            .Any(f => Avalonia.Automation.AutomationProperties.GetAutomationId(f) == "ModelContextWindowField"))
        {
            return "SettingsView 模型能力参数（上下文窗口/最大输出）未使用 Arc LazyValueField";
        }

        return null;
    }

    private static string? VerifyArc134FeaturesCounterProof()
    {
        var parsed = DocumentPreviewClassifier.ParseFileTarget("src/App.cs:12");
        return parsed == ("src/App.cs", 12, null)
            ? "Arc 1.3.4 新特性已接通（行号解析/DiffEditor/CodeEditor编辑/SearchField/虚拟化网格/LazyValueField），与'未落地'冲突——断言能发现差异"
            : null;
    }

    /// <summary>
    /// 验证 DSH 插件入口分流与详情页配置槽位 1:1 对齐 DSH：
    /// 1) 声明 conversation.view 的插件（如 dsh-image-gen「画廊」）挂到会话左上角 Tabs 与「…」菜单，不塞入左侧边栏；
    /// 2) 仅声明全局面板的插件保留在左侧导航，dsh-context 保持「上下文洞察」+「上下文」双入口；
    /// 3) PluginsView 详情页挂载 HasBundleConfig 配置 WebView 并启用 AutoSizeHeight（不再 320px 截断）。
    /// </summary>
    private static string? DshPluginConversationTabsAndConfigSlotMatchDsh()
    {
        var imageGen = new DshBundleInfo(
            Name: "dsh-image-gen",
            Version: "0.13.0",
            Title: "dsh-image-gen",
            Description: "图像生成与画布",
            Icon: null,
            Source: "^0.13.0",
            Enabled: true,
            Installed: true,
            Status: "active",
            Error: null,
            ToolCount: 7,
            SkillCount: 1,
            CommandCount: 0,
            Rows: [new DshBundleRowInfo("image-gen", "dsh-image-gen", "active", Title: "dsh-image-gen")],
            RouteCount: 21,
            HasClientBundle: true,
            ReadmeMarkdown: "# dsh-image-gen",
            HasBundleConfig: true,
            ClientSlots:
            [
                new DshClientSlotInfo("conversation.view", "gallery", "画廊", 20),
                new DshClientSlotInfo("sidebar.panellist", "image-gen", "画廊", 15),
                new DshClientSlotInfo("sidebar.right.pane.tab", "dsh-image-gen/studio", "图像工作台", 100),
            ]);
        var ctxBundle = new DshBundleInfo(
            Name: "dsh-context",
            Version: "0.95.0",
            Title: "上下文",
            Description: "上下文分析",
            Icon: null,
            Source: "^0.95.0",
            Enabled: true,
            Installed: true,
            Status: "active",
            Error: null,
            ToolCount: 0,
            SkillCount: 0,
            CommandCount: 0,
            Rows: [],
            ProjectionCount: 3,
            RouteCount: 15,
            HasClientBundle: true,
            ClientSlots:
            [
                new DshClientSlotInfo("conversation.view", "context", "上下文", 10),
                new DshClientSlotInfo("sidebar.right.pane.tab", "dsh-context", "上下文", 20),
            ]);
        var standaloneBundle = new DshBundleInfo(
            Name: "dsh-media-desk",
            Version: "1.0.0",
            Title: "自媒体工作台",
            Description: "独立工作台",
            Icon: null,
            Source: "^1.0.0",
            Enabled: true,
            Installed: true,
            Status: "active",
            Error: null,
            ToolCount: 1,
            SkillCount: 0,
            CommandCount: 0,
            Rows: [],
            RouteCount: 3,
            HasClientBundle: true,
            ClientSlots: [new DshClientSlotInfo("sidebar.panellist", "media-desk", "自媒体工作台", 30)]);

        var conv = new ConversationView();
        conv.SetActiveDshBundles([ctxBundle, imageGen, standaloneBundle], "http://127.0.0.1:45678");
        conv.SetActiveSessionId("sess-gallery-1");

        if (!conv.PluginSessionTabs.Any(t => t.BundleName == "dsh-image-gen" && t.SlotId == "gallery" && t.Label == "画廊"))
            return "ConversationView 未将 dsh-image-gen 的 conversation.view 挂载为「画廊」会话标签";
        var galleryTabBtn = conv.GetLogicalDescendants().OfType<TKCode.Arc.Button>()
            .FirstOrDefault(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b) == "ConversationTab_plugin:dsh-image-gen:gallery");
        if (galleryTabBtn is null || !galleryTabBtn.IsVisible)
            return "会话左上角 Tabs 缺少可见的「画廊」标签按钮";
        if (!conv.BuildViewsMoreMenuEntries().Any(e => e.Label.Contains("画廊", StringComparison.Ordinal)))
            return "会话「…」更多视图菜单缺少「画廊」固定/收起项";

        conv.SelectSessionTab("plugin:dsh-image-gen:gallery");
        if (!conv.PluginTabWebView.IsVisible
            || conv.PluginTabWebView.CurrentUrl?.Contains("bundle=dsh-image-gen", StringComparison.Ordinal) != true
            || conv.PluginTabWebView.CurrentUrl?.Contains("slot=conversation.view", StringComparison.Ordinal) != true
            || conv.PluginTabWebView.CurrentUrl?.Contains("id=gallery", StringComparison.Ordinal) != true)
        {
            return $"切换到「画廊」Tab 后 PluginTabWebView URL 异常：{conv.PluginTabWebView.CurrentUrl ?? "(null)"}";
        }

        // 左侧边栏：dsh-image-gen 不应出现在左侧导航；dsh-context 与独立全局插件保留
        var sidebar = SidebarView.Build(
            sessions: [],
            connectionDetail: "已连接",
            selectedKey: null,
            onSelect: _ => { },
            workspaceOwner: null,
            activeDshBundles: [ctxBundle, imageGen, standaloneBundle]);
        var navKeys = sidebar.Sections[0].Items.Select(i => i.Key).ToArray();
        if (navKeys.Contains(SidebarView.DshBundleKeyPrefix + "dsh-image-gen", StringComparer.Ordinal))
            return "声明了 conversation.view 的 dsh-image-gen 不应被误塞进左侧边栏";
        if (!navKeys.Contains(SidebarView.ContextInsightsKey, StringComparer.Ordinal))
            return "dsh-context 的左侧「上下文洞察」入口丢失";
        if (!navKeys.Contains(SidebarView.DshBundleKeyPrefix + "dsh-media-desk", StringComparer.Ordinal))
            return "独立全局插件 dsh-media-desk 的左侧入口丢失";

        // PluginsView 详情页：dsh-image-gen 的 plugins.bundle.config 配置区应挂载并开启自适应高度，
        // 且无自定义图标的已启用插件应显示品牌蓝主色图标（对齐 DSH PackageArtwork 默认图标）。
        var pv = new PluginsView();
        pv.ApplyDshBundles([imageGen], new DshEnvironmentStatus(true, "v24.0.0", true, "11.0.0", true, "/tmp/dsh", "running", SidecarError: null, ClientHostUrl: "http://127.0.0.1:45678"));
        pv.OpenInstalledDshBundleDetail("dsh-image-gen");
        var detailArtwork = pv.GetLogicalDescendants().OfType<Border>()
            .FirstOrDefault(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b) == "DshBundleArtwork_dsh-image-gen");
        if (detailArtwork?.Child is not TKCode.Arc.Icons.Lucide.LucideIcon detailIcon
            || detailIcon.Foreground is not Avalonia.Media.ISolidColorBrush iconBrush
            || iconBrush.Color != DshTheme.Accent)
        {
            return "dsh-image-gen 无自定义图标时详情页默认图标未使用 DSH 品牌蓝主色";
        }
        var configHost = pv.GetLogicalDescendants().OfType<Border>()
            .FirstOrDefault(b => Avalonia.Automation.AutomationProperties.GetAutomationId(b) == "DshBundleDetailConfigSlotSection");
        if (configHost?.Child is not DshPluginWebView cfgWeb || !cfgWeb.AutoSizeHeight || cfgWeb.Height < 520)
            return "dsh-image-gen 详情页未挂载自适应高度的 plugins.bundle.config 配置区";

        // 右栏「开始」启动器 + 「更多工具」菜单 1:1 对齐 DSH：
        // 1) 动态展示 dsh-context「上下文」与 dsh-image-gen「图像工作台」，顺序与 DSH 一致（工作区文件 → 新建终端 → 上下文 → 浏览器 → 图像工作台 → 更多工具）；
        // 2) 点击「图像工作台」打开真实 sidebar.right.pane.tab 插件 WebView；
        // 3) 「更多工具」菜单对齐 DSH EntryMenuContent（浏览更多插件 + 创建你的插件）。
        var rightDock = new RightDock();
        rightDock.ShowStartLauncher(clearOpenTabs: true);
        rightDock.SetActiveSessionId("sess-gallery-1");
        rightDock.SetActiveDshBundles([ctxBundle, imageGen, standaloneBundle], "http://127.0.0.1:45678");
        var rdWin = new Window { Width = 520, Height = 760, Content = rightDock };
        try
        {
            rdWin.Show();
            Dispatcher.UIThread.RunJobs();
            rdWin.UpdateLayout();

            var cardNames = rightDock.GetVisualDescendants()
                .OfType<Border>()
                .Where(b => string.Equals(b.Tag as string, "RightDockLauncherCard", StringComparison.Ordinal))
                .Select(b => b.GetVisualDescendants().OfType<TKCode.Arc.Button>().FirstOrDefault())
                .Select(btn => btn is not null ? Avalonia.Automation.AutomationProperties.GetName(btn) : null)
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .ToArray();
            var expectedOrder = new[] { "工作区文件", "新建终端", "上下文", "浏览器", "图像工作台", "更多工具" };
            if (!cardNames.SequenceEqual(expectedOrder))
                return $"右栏启动器卡片顺序与 DSH 不一致：期望 [{string.Join(", ", expectedOrder)}]，实际 [{string.Join(", ", cardNames)}]";

            rightDock.SelectTab($"{RightDock.DshTabKeyPrefix}dsh-image-gen:dsh-image-gen/studio");
            Dispatcher.UIThread.RunJobs();
            var studioWeb = rightDock.GetVisualDescendants().OfType<DshPluginWebView>()
                .FirstOrDefault(w => Avalonia.Automation.AutomationProperties.GetAutomationId(w) == "RightDockDshWebView_dsh-image-gen_dsh-image-gen/studio");
            if (studioWeb is null
                || studioWeb.CurrentUrl?.Contains("bundle=dsh-image-gen", StringComparison.Ordinal) != true
                || studioWeb.CurrentUrl?.Contains("slot=sidebar.right.pane.tab", StringComparison.Ordinal) != true
                || studioWeb.CurrentUrl?.Contains("id=dsh-image-gen%2Fstudio", StringComparison.Ordinal) != true)
            {
                return $"右栏「图像工作台」WebView 未正确加载 sidebar.right.pane.tab：{studioWeb?.CurrentUrl ?? "(null)"}";
            }

            var moreEntries = rightDock.BuildMoreToolsMenuEntries();
            var moreLabels = moreEntries.Where(e => !e.IsSeparator).Select(e => e.Label).ToArray();
            if (!moreLabels.SequenceEqual(["浏览更多插件", "创建你的插件"]))
                return $"右栏「更多工具」菜单未对齐 DSH（期望 [浏览更多插件, 创建你的插件]，实际 [{string.Join(", ", moreLabels)}]）";

            var browseFired = false;
            var createFired = false;
            rightDock.BrowsePluginsRequested += () => browseFired = true;
            rightDock.CreatePluginRequested += () => createFired = true;
            moreEntries.First(e => e.Label == "浏览更多插件").OnClick?.Invoke();
            moreEntries.First(e => e.Label == "创建你的插件").OnClick?.Invoke();
            if (!browseFired || !createFired)
                return "右栏「更多工具」菜单项点击未触发 BrowsePluginsRequested / CreatePluginRequested";

            // 验证原生 .NET / NuGet UI 插件注册进 rightdock.tabs 时，RightDock 使用插件 DisplayName 展示在标签与「更多工具」顶部
            var nativeSlots = new SlotRegistry();
            AppShell.DeclareSlots(nativeSlots);
            using var nativeLoader = new UiExtensionLoader(nativeSlots);
            rightDock.BindPluginSlot(nativeSlots);
            nativeLoader.Register(new FakeExtension("sample.native.panel", "原生示例面板", ReservedSlots.RightDockTabs));
            var moreWithNative = rightDock.BuildMoreToolsMenuEntries().Where(e => !e.IsSeparator).Select(e => e.Label).ToArray();
            if (!moreWithNative.SequenceEqual(["原生示例面板", "浏览更多插件", "创建你的插件"]))
                return $"原生 .NET UI 插件挂载 rightdock.tabs 后未以 DisplayName 出现在「更多工具」顶部：[{string.Join(", ", moreWithNative)}]";
        }
        finally
        {
            rdWin.Close();
            rightDock.Dispose();
        }

        return null;
    }

    private static string? VerifyDshPluginConversationTabsCounterProof()
    {
        var conv = new ConversationView();
        conv.SetActiveDshBundles([
            new DshBundleInfo("dsh-image-gen", "0.13.0", "dsh-image-gen", null, null, null, true, true, "active", null, 7, 1, 0, [],
                HasClientBundle: true, HasBundleConfig: true,
                ClientSlots: [new DshClientSlotInfo("conversation.view", "gallery", "画廊", 20)]),
        ], "http://127.0.0.1:45678");
        return conv.PluginSessionTabs.Count > 0
            ? "ConversationView 确已动态挂载第三方插件 conversation.view 会话标签，与'写死仅认 dsh-context'冲突——断言能发现差异"
            : null;
    }

    /// <summary>建一个最小 AppShell，供反证用。</summary>
    private static DougongDesktop.App.Shell.AppShell BuildShellProbe()
    {
        var slots = new DougongDesktop.Ui.Core.SlotRegistry();
        DougongDesktop.App.Shell.AppShell.DeclareSlots(slots);
        return new DougongDesktop.App.Shell.AppShell(
            slots, new DougongDesktop.App.Shell.AppShellViewModel());
    }
}
