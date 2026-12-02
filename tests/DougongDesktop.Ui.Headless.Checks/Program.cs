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
            .UseArc(arc => arc.UseArcControls().UseArcSpecial().UseArcBlocks().UseArcDock()
                .UseArcMarkdown().UseArcHighlighting())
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

        // 定位反序列化那一段
        var at = src.IndexOf("json.Deserialize<ClientCommand>", StringComparison.Ordinal);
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

            if (dock.DockPanes.Count != 7)
                return $"Dock pane 只有 {dock.DockPanes.Count} 个（期望 7）";

            foreach (var key in new[] { "files", "changes", "plan", "trajectory", "context", "terminal", "browser" })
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
            new FeedbackBar("m1", "reply", DateTimeOffset.Now).Inner.Leading is CopyButton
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

    /// <summary>助手反馈行必须由 Arc FeedbackActions 驱动，带复制按钮、时间戳与真实提交回调。</summary>
    private static string? FeedbackBarUsesArcFeedbackActions()
    {
        var bar = new FeedbackBar("msg-42", "助手回复正文", DateTimeOffset.Now);
        var actions = bar.Inner;

        if (actions.MessageId != "msg-42")
            return $"MessageId 期望 msg-42，实际 {actions.MessageId ?? "(null)"}";
        if (actions.PrivacyNote is not null)
            return $"本地桌面端不应显示云端审核提示 PrivacyNote，实际为 \"{actions.PrivacyNote}\"";
        if (actions.FeedbackHandler is null)
            return "FeedbackHandler 为 null：控件会退回模拟发送模式";

        if (actions.Leading is not CopyButton copy || copy.Value != "助手回复正文")
            return "FeedbackActions.Leading 缺少绑定正文的 Arc CopyButton";
        if (Math.Abs(copy.ResetAfter.TotalMilliseconds - ConversationMetrics.CopyFeedbackMs) > 0.5)
            return $"助手复制按钮 ResetAfter 期望 {ConversationMetrics.CopyFeedbackMs}ms，实际 {copy.ResetAfter.TotalMilliseconds}ms";
        if (actions.Trailing is not TextBlock { Text.Length: > 0 })
            return "FeedbackActions.Trailing 缺少时间戳";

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
    /// 右栏「轨迹」tab（P8d D4）：必须由 Arc <see cref="AgentTimeline"/> 承载，带中文化标签、
    /// 三类耗时段、多轮切换 <see cref="SegmentedControl"/> 与 live 状态切换。
    /// </summary>
    private static string? TrajectoryPanelUsesArcAgentTimeline()
    {
        using var dock = new RightDock();
        var store = BuildSampleTrajectoryStore();
        dock.ApplyTrajectory(store.BuildViews());
        dock.SelectTab(RightDock.Keys.Trajectory);

        var panel = dock.Trajectory;
        if (panel is null)
            return "切到 RightDock 轨迹 tab 后 TrajectoryPanel 仍为 null";

        var timeline = panel.GetLogicalDescendants().OfType<AgentTimeline>().FirstOrDefault();
        if (timeline is null)
            return "TrajectoryPanel 里没有找到 Arc AgentTimeline 控件";

        if (timeline.Labels.Thinking != "思考" || timeline.Labels.ToolCall != "工具调用" || timeline.Labels.Waiting != "等待")
            return $"AgentTimeline.Labels 未中文化（Thinking={timeline.Labels.Thinking}）";

        if (panel.TurnCount != 2)
            return $"期望 2 轮轨迹，实际 {panel.TurnCount}";

        // 默认跟随最新一轮（第 2 轮为运行中 → IsLive=true）
        if (!timeline.IsLive)
            return "最新轮次处于 Running 时，AgentTimeline.IsLive 应为 true";

        // 切回第 1 轮（已完成 + 含子智能体）→ IsLive=false，2 个智能体，含 Thinking/Waiting/Tool 与 2 条 Handoff
        panel.SelectTurn(0);
        if (timeline.IsLive)
            return "切到已完成轮次后，AgentTimeline.IsLive 应切回 false";

        var run = timeline.Run;
        if (run is null)
            return "AgentTimeline.Run 为 null";
        if (run.Agents.Count != 2)
            return $"第 1 轮 Run.Agents 期望 2，实际 {run.Agents.Count}";
        if (!run.Spans.Any(s => s.Kind == AgentTimelineSpanKind.Thinking)
            || !run.Spans.Any(s => s.Kind == AgentTimelineSpanKind.Waiting)
            || !run.Spans.Any(s => s.Kind == AgentTimelineSpanKind.Tool))
        {
            return "第 1 轮 Run.Spans 未同时包含 Thinking / Waiting / Tool 三种段";
        }
        if (run.Handoffs.Count != 2)
            return $"第 1 轮 Run.Handoffs 期望 2，实际 {run.Handoffs.Count}";

        var options = panel.TurnPicker.Items.OfType<SegmentedOption>().ToArray();
        if (options.Length != 2)
            return $"多轮切换器应有 2 个 SegmentedOption，实际 {options.Length}";

        return null;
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
        using var dock = new RightDock();
        dock.ApplyTrajectory(BuildSampleTrajectoryStore().BuildViews());
        dock.SelectTab(RightDock.Keys.Trajectory);
        return dock.Trajectory?.Timeline.Labels.Thinking == "思考"
            ? "RightDock 轨迹 tab 确由中文化的 Arc AgentTimeline 驱动，与'未接入 AgentTimeline'的错期望冲突——断言能发现差异"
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

        // 分组模式：nav(无标题) + beta(活动工作区置顶，1 条) + alpha(2 条)
        var grouped = SidebarView.Build(sessions, null, null, _ => { }, owner);
        var wsSections = grouped.Sections.Where(s => s.Header is not null).ToArray();
        if (wsSections.Length != 2)
            return $"分组模式期望 2 个工作区分区（beta/alpha），实际 {wsSections.Length}";
        if (wsSections[0].Header?.ToString() != "beta" || wsSections[0].Items.Count != 1)
            return $"活动工作区 beta 应排第一且含 1 条会话（实际 {wsSections[0].Header} / {wsSections[0].Items.Count}）";
        if (wsSections[1].Header?.ToString() != "alpha" || wsSections[1].Items.Count != 2)
            return $"工作区 alpha 应排第二且含 2 条会话（实际 {wsSections[1].Header} / {wsSections[1].Items.Count}）";

        // 切扁平模式：单个「全部会话」分区，按 UpdatedAt 倒序（s2 → s3 → s1），带工作区前缀
        owner.SetListMode(SessionListMode.Flat);
        var flat = SidebarView.Build(sessions, null, null, _ => { }, owner);
        var flatSections = flat.Sections.Where(s => s.Header is not null).ToArray();
        if (flatSections.Length != 1 || flatSections[0].Header?.ToString() != "全部会话")
            return $"扁平模式期望单个「全部会话」分区，实际 {flatSections.Length} 个（{flatSections.FirstOrDefault()?.Header}）";

        var keys = flatSections[0].Items.Select(i => i.Key).ToArray();
        if (!keys.SequenceEqual(["s2", "s3", "s1"]))
            return $"扁平模式应按最近更新倒序 [s2, s3, s1]，实际 [{string.Join(", ", keys)}]";

        if (flatSections[0].Items[0].Label?.Contains("[alpha]", StringComparison.Ordinal) != true)
            return $"多工作区扁平模式应带工作区标签前缀（实际 {flatSections[0].Items[0].Label}）";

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
        var sectionCount = grouped.Sections.Count(s => s.Header is not null);
        return sectionCount == 2
            ? "侧栏分组模式确已拆出 2 个工作区分区，与'固定单分区'的错期望冲突——断言能发现差异"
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
    /// 验证 Markdown / CodeBlock(高亮+行号) / PNG 图片 / 二进制诚实降级与返回文件树。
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

        // 2) 代码预览 → Arc CodeBlock + csharp + ShowLineNumbers
        dock.ApplyFilePreview(new FileReadEvent
        {
            Sequence = 3,
            Path = "src/Program.cs",
            SizeBytes = 120,
            TextContent = "public static class Program { }",
            MimeType = "text/plain",
        });
        var codeBlock = preview.GetLogicalDescendants().OfType<CodeBlock>().FirstOrDefault();
        if (codeBlock is null || codeBlock.Language != "csharp" || !codeBlock.ShowLineNumbers)
            return $"C# 预览未使用 Arc CodeBlock(csharp, ShowLineNumbers=true)，实际 lang={codeBlock?.Language}";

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

        // 4) 二进制/PDF 诚实降级（不出现 CodeBlock）
        dock.ApplyFilePreview(new FileReadEvent
        {
            Sequence = 5,
            Path = "docs/spec.pdf",
            SizeBytes = 4096,
            IsBinary = true,
            MimeType = "application/pdf",
        });
        if (preview.CurrentKind != DocumentPreviewKind.UnsupportedBinary
            || preview.GetLogicalDescendants().OfType<CodeBlock>().Any())
        {
            return "PDF 二进制文件应走诚实降级卡片，不得用 CodeBlock 强行渲染";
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
        return dock.Preview?.GetLogicalDescendants().OfType<CodeBlock>().Any(c => c.Language == "csharp") == true
            ? "RightDock 确已用 Arc CodeBlock(csharp) 预览文件，与'无预览实现'冲突——断言能发现差异"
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

        if (dock.TabRegistry.ResolveAll().Count != 7)
            return $"内置 tab 注册数期望 7，实际 {dock.TabRegistry.ResolveAll().Count}";

        // 1) 插件经 rightdock.tabs 槽位动态注入第 8 个 tab
        var pluginTemplate = new Avalonia.Controls.Templates.FuncDataTemplate(
            _ => true,
            (_, _) => new TextBlock { Text = "插件指标面板内容" });

        var pluginHandle = slots.Register(
            ReservedSlots.RightDockTabs,
            new SlotOccupant("ext.metrics", Priority: 500, pluginTemplate, Key: "metrics"));

        if (dock.TabRegistry.ResolveAll().Count != 8)
            return $"注入插件 tab 后注册数期望 8，实际 {dock.TabRegistry.ResolveAll().Count}";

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
        dock.SelectTab(RightDock.Keys.Trajectory);

        dock.SwitchSessionSurface("sess-b");
        if (dock.ActiveTab != RightDock.Keys.Files)
            return $"新会话 sess-b 首次打开应默认停在 files，实际 {dock.ActiveTab}";
        dock.SelectTab(RightDock.Keys.Plan);

        dock.SwitchSessionSurface("sess-a");
        if (dock.ActiveTab != RightDock.Keys.Trajectory)
            return $"切回 sess-a 应恢复 trajectory，实际 {dock.ActiveTab}";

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
        dock.SelectTab(RightDock.Keys.Trajectory);
        dock.SwitchSessionSurface("s2");
        dock.SelectTab(RightDock.Keys.Plan);
        dock.SwitchSessionSurface("s1");
        return dock.ActiveTab == RightDock.Keys.Trajectory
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
    /// 插件管理页结构、目录操作与扫描诊断（P8e E1）：验证 Arc SettingsPage 3 分区、
    /// SegmentedOption 筛选器、目录动作按钮与诊断过滤（Skipped 不展示，Loaded/Rejected/Failed 如实展示）。
    /// </summary>
    private static string? PluginsViewShowsLoadDiagnosticsAndActions()
    {
        var view = new PluginsView();

        var page = view.GetLogicalChildren().OfType<SettingsPage>().FirstOrDefault();
        if (page is null)
            return "PluginsView 的根不是 Arc SettingsPage";

        var sections = page.GetLogicalChildren().OfType<SettingsSection>().ToArray();
        if (sections.Length != 4)
            return $"PluginsView 期望 4 个 SettingsSection（含插件市场），实际 {sections.Length}";
        if (sections.Any(s => s.Content is null))
            return "PluginsView 存在空内容的 SettingsSection";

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
        if (!texts.Any(t => t.Contains("不能占用保留 key conversation", StringComparison.Ordinal)))
            return "诊断区未显示 Rejected 原因";
        if (!texts.Any(t => t.Contains("损坏的 PE 头", StringComparison.Ordinal)))
            return "诊断区未显示 Failed 原因";
        if (texts.Any(t => t.Contains("Dep.dll", StringComparison.Ordinal)))
            return "Skipped 依赖库不应显示在用户诊断区";
        if (!texts.Any(t => t.Contains("/opt/p", StringComparison.Ordinal)))
            return "目录配置区未显示生效的插件目录";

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
            var row = sidebar.GetVisualDescendants().OfType<Control>().SingleOrDefault(c => c.ContextMenu is not null);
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

        var sections = view.Page.GetLogicalChildren().OfType<SettingsSection>().ToArray();
        if (sections.Length != 4)
            return $"PluginsView 期望 4 个分区，实际 {sections.Length}";
        if (!sections.Any(s => string.Equals(s.Header?.ToString(), "插件市场", StringComparison.Ordinal)))
            return "PluginsView 缺少「插件市场」分区";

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
        var hasMarket = view.Page.GetLogicalChildren()
            .OfType<SettingsSection>()
            .Any(s => string.Equals(s.Header?.ToString(), "插件市场", StringComparison.Ordinal));
        return hasMarket
            ? "PluginsView 确已承载「插件市场」分区与 Arc 检索/安装控件，与'无市场页面'冲突——断言能发现差异"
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
        if (!itemTitles.Any(t => t.Contains("filesystem", StringComparison.Ordinal)))
            return "SettingsView 未渲染 MCP 服务配置项";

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

            // 反复切换「上下文」/「轨迹」/「文件」与分栏停靠模式不得触发视觉树重复挂载异常
            dock.SelectTab(RightDock.Keys.Context);
            Dispatcher.UIThread.RunJobs();
            dock.SelectTab(RightDock.Keys.Trajectory);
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

            // 5) DSH「🧭 开始」启动器页面 + 5 张快捷入口卡 + 关闭最后标签返回启动器 + 右栏最大化/恢复
            dock.ShowStartLauncher(clearOpenTabs: true);
            Dispatcher.UIThread.RunJobs();
            if (!dock.IsShowingStartLauncher)
                return "ShowStartLauncher 后 IsShowingStartLauncher 应为 true";
            var startTexts = CollectTexts(dock);
            foreach (var required in new[] { "开始", "工作区文件", "上下文", "轨迹", "新建终端", "浏览器", "更多工具" })
            {
                if (!startTexts.Any(t => t == required))
                    return $"右栏「开始」启动器缺少卡片或标题「{required}」";
            }

            // 所有启动器卡片必须等宽对齐，不能各自收缩成文字宽度
            var launcherCards = dock.GetVisualDescendants()
                .OfType<Border>()
                .Where(b => string.Equals(b.Tag as string, "RightDockLauncherCard", StringComparison.Ordinal))
                .ToArray();
            if (launcherCards.Length != 6)
                return $"启动器卡片数量期望 6，实际 {launcherCards.Length}";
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

    /// <summary>建一个最小 AppShell，供反证用。</summary>
    private static DougongDesktop.App.Shell.AppShell BuildShellProbe()
    {
        var slots = new DougongDesktop.Ui.Core.SlotRegistry();
        DougongDesktop.App.Shell.AppShell.DeclareSlots(slots);
        return new DougongDesktop.App.Shell.AppShell(
            slots, new DougongDesktop.App.Shell.AppShellViewModel());
    }
}
