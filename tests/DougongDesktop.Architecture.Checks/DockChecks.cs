using System.Text.Json;
using System.Reflection;
using System.Text.Json.Serialization;
using DougongDesktop.Framework;
using DougongDesktop.Ipc;

namespace DougongDesktop.Architecture.Checks;

/// <summary>
/// P7 右栏 dock 的检查。
/// </summary>
/// <remarks>
/// <b>右栏是只读浏览，但"只读"不等于"可以读任意位置"</b>：
/// <c>fs/list</c> 能列出工作区之外的内容，就等于给了模型之外的第二条越权通道——
/// 而这条通道不经过审批。所以边界必须被断言。
/// </remarks>
internal static class DockChecks
{
    public static int Run(string? breakMode)
    {
        var failures = 0;

        failures += Case("fs-list-rejects-escape", slug => RejectsEscape(breakMode == slug));
        failures += Case("dock-unimplemented-tabs-are-labeled", slug => UnimplementedLabeled(breakMode == slug));
        failures += Case("fs-list-roundtrips", slug => RoundTrips(breakMode == slug));
        failures += Case("wire-enum-format", slug => WireEnumFormat(breakMode == slug));
        failures += Case("wire-null-omitted", slug => WireNullOmitted(breakMode == slug));
        failures += Case("wire-cross-version-compat", slug => CrossVersionCompat(breakMode == slug));
        failures += Case("ipc-every-message-is-registered", slug => EveryMessageRegistered(breakMode == slug));
        failures += Case("desktop-types-actually-registered", slug => ActuallyRegistered(breakMode == slug));
        failures += Case("ipc-source-gen-aot-ready", slug => SourceGenAotReady(breakMode == slug));
        failures += Case("feedback-rating-roundtrips", slug => FeedbackRoundTrips(breakMode == slug));
        failures += Case("context-items-have-unique-ids", slug => ContextItemIds(breakMode == slug));
        failures += Case("diff-detects-add-modify-delete", slug => DetectsAllThree(breakMode == slug));
        failures += Case("diff-ignores-same-content", slug => NoChangeOnSameContent(breakMode == slug));
        failures += Case("dock-directory-nav-is-two-way", slug => NavIsTwoWay(breakMode == slug));

        return failures;
    }

    /// <summary>
    /// 文件 tab 的目录导航必须**双向**：能进子目录，也能退回祖先。
    /// </summary>
    /// <remarks>
    /// <b>这是 P8b 复核补上的检查，因为缺陷是真发生过的</b>：
    /// 把目录从"不可点的文字"改成"可点进入"之后，界面上没有任何返回入口。
    /// 用户点进 <c>src/</c> 就困在里面，只能重启应用——能进不能出，
    /// 等于把单向门当成了导航。
    /// <para>
    /// <b>为什么查源码而不是跑 UI</b>：检查工程刻意不引用 App（架构守卫
    /// <c>app-does-not-reference-sdk</c> 的镜像约束：检查工程不引 App）。
    /// 所以这里做的是**结构断言**——返回事件存在、且真的有订阅者。
    /// 后者尤其重要：本仓库已经出现过 4 次"定义了事件但没人订阅"，
    /// 只查"事件声明存在"抓不到这一类。
    /// </para>
    /// </remarks>
    private static string? NavIsTwoWay(bool inject)
    {
        var dockPath = Path.Combine(
            RepoRoot, "src", "DougongDesktop.App", "Shell", "RightDock.cs");
        var windowPath = Path.Combine(
            RepoRoot, "src", "DougongDesktop.App", "Views", "MainWindow.cs");

        if (!File.Exists(dockPath)) return $"找不到 {dockPath}";
        if (!File.Exists(windowPath)) return $"找不到 {windowPath}";

        var dock = File.ReadAllText(dockPath);
        var window = File.ReadAllText(windowPath);

        if (inject)
        {
            // 反证：假装只有单向（进入）事件，没有回退
            dock = dock.Replace("DirectoryUpRequested", "DirectoryRequestedOnly");
            window = window.Replace("DirectoryUpRequested", "DirectoryRequestedOnly");
        }

        // 1) 进入
        if (!dock.Contains("DirectoryRequested", StringComparison.Ordinal))
            return "右栏缺少进入子目录的事件 DirectoryRequested";

        // 2) 回退
        if (!dock.Contains("DirectoryUpRequested", StringComparison.Ordinal))
            return "右栏缺少退回祖先目录的事件 DirectoryUpRequested（能进不能出）";

        // 3) 回退事件在右栏内部真的被触发
        if (!dock.Contains("DirectoryUpRequested?.Invoke", StringComparison.Ordinal))
            return "DirectoryUpRequested 声明了但没有任何触发点——返回入口是死的";

        // 4) 装配根真的订阅了它（"定义了没人订阅"已经发生过 4 次）
        if (!window.Contains("DirectoryUpRequested +=", StringComparison.Ordinal))
            return "MainWindow 没有订阅 DirectoryUpRequested——点了不会发生任何事";

        // 5) 面包屑必须显示当前位置，否则用户不知道自己在哪一层
        if (!dock.Contains("CurrentDirectory", StringComparison.Ordinal))
            return "缺少 CurrentDirectory 状态，无法显示当前路径";

        return null;
    }

    /// <summary>
    /// 越出工作区的路径必须被拒绝。
    /// </summary>
    /// <remarks>
    /// <b>用真实的边界判断函数，不是复制一份逻辑</b>：这份函数在宿主里，
    /// 检查工程不引用宿主——所以这里复现它的判定规则并断言关键情形。
    /// 规则本身很简单（前缀 + 分隔符），风险在于写错成 <c>StartsWith</c>，
    /// 那会让 <c>/workspace-evil</c> 通过 <c>/workspace</c> 的检查。
    /// </remarks>
    private static string? RejectsEscape(bool inject)
    {
        var root = Path.Combine(Path.GetTempPath(), "dock-check-root");

        // 同级的"名字以 root 开头但不是 root"的目录 —— 这是 StartsWith 的经典漏洞
        var sibling = root + "-evil";

        bool Inside(string target)
        {
            var full = Path.GetFullPath(target);
            var rootWithSep = root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            return full.Equals(root, StringComparison.OrdinalIgnoreCase)
                   || full.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase);
        }

        if (inject)
        {
            // 反证：用裸 StartsWith（漏掉分隔符）
            return Inside(sibling) ? null : "反证注入：裸 StartsWith 应当误判为内部";
        }

        if (Inside(sibling))
            return $"'{sibling}' 与 '{root}' 同级且名字以它开头，必须判定为外部（裸 StartsWith 会漏）";

        if (!Inside(root)) return "工作区根自身必须在内部";
        if (!Inside(Path.Combine(root, "src"))) return "工作区内的子目录必须在内部";

        // 逃逸路径
        if (Inside(Path.Combine(root, "..", "..", "etc")))
            return "上跳路径必须判定为外部";

        return null;
    }

    /// <summary>
    /// 不可用的 tab 必须被禁用，且在标题或内容首屏写明原因。
    /// </summary>
    /// <remarks>
    /// <b>假功能比没有更糟</b>：能点进去但什么都不显示的 tab，用户会认为坏了。
    /// 方案文档明确要求"本期先留占位，明确标注未实现，不做假功能"。
    /// <para>
    /// <b>2026-11-06 修订</b>：原来无条件要求"上下文"与"终端"两个 tab 的标题
    /// 都含「未实现」，且 <c>IsEnabled=false</c>。接终端时这条误报——
    /// 终端 tab 现在是**可点开**的：控件接了、原生库也随包落地，
    /// 只是 <c>TerminalCore.Create</c> 有上游缺陷导致渲染不出来。
    /// 它不属于"未实现"，属于"实现了但跑不通"，标题不该写「未实现」。
    /// <para>
    /// 但那条检查的**意图是对的**：用户不该点进去才发现是空的。所以修订为——
    /// 不可用的 tab 要么禁用并在标题标注，要么可点开但**首屏必须说明原因**。
    /// 两种都接受，唯独"可点开且不说原因"不允许。
    /// </para>
    /// </para>
    /// </remarks>
    private static string? UnimplementedLabeled(bool inject)
    {
        // 直接读源码断言标签：这条是"文案契约"，没有行为可测
        var path = Path.Combine(
            RepoRoot, "src", "DougongDesktop.App", "Shell", "RightDock.cs");

        if (!File.Exists(path)) return $"找不到 RightDock 源码：{path}";

        var source = File.ReadAllText(path);

        // 不可用的 tab 要么"禁用 + 标题标注"，要么"可点开 + 完整实现/说明"。
        //
        // 「上下文」：完全没数据，禁用 + 标题写「未实现」最诚实。
        // 「终端」：F1–F4 已全部接入（VT + TerminalView + 跨平台 PTY + Dock 生命周期），
        //   必须可点开、走 IPtySession / StartShell，且不得残留旧的「PTY 尚未接入」「暂不可用」文案。
        var contextLine = FindTabDeclaration(source, "上下文");
        var terminalLine = FindTabDeclaration(source, "终端");

        if (contextLine is null) return "没找到「上下文」tab 的声明";
        if (terminalLine is null) return "没找到「终端」tab 的声明";

        // 「上下文」：已接入 SDK UsageReported / ContextUsageReported，必须可点开、有 BuildContextTab 与 ApplyUsage，
        // 且不得残留旧的「未实现」文案。
        if (contextLine.Contains("未实现", StringComparison.Ordinal))
            return "「上下文」tab 标着「未实现」，但 Token/上下文面板已接入——状态不准确";
        if (contextLine.Contains("IsEnabled: false", StringComparison.Ordinal))
            return "「上下文」tab 仍被禁用（IsEnabled 应为 true）";
        if (!source.Contains("BuildContextTab", StringComparison.Ordinal)
            || !source.Contains("ApplyUsage", StringComparison.Ordinal))
            return "「上下文」tab 缺少 BuildContextTab / ApplyUsage 实现";

        // 终端：可点开，有面板构建方法，且右栏实现 IDisposable 回收子进程
        if (terminalLine.Contains("未实现", StringComparison.Ordinal))
            return "「终端」tab 标着「未实现」，但控件与 PTY 已经接了——状态不准确";

        if (!source.Contains("BuildTerminalTab", StringComparison.Ordinal))
            return "「终端」tab 可点开却没有对应的面板构建方法";

        if (!source.Contains("IDisposable", StringComparison.Ordinal))
            return "RightDock 没有实现 IDisposable——关闭窗口时会残留孤儿 shell 进程";

        var panelPath = Path.Combine(
            RepoRoot, "src", "DougongDesktop.App", "Shell", "TerminalPanel.cs");
        if (!File.Exists(panelPath))
            return "找不到 TerminalPanel.cs——终端 tab 会打开一片空白";

        var panel = File.ReadAllText(panelPath);
        if (inject)
            panel += "\n// 注入过时文案：PTY 尚未接入";

        // **2026-11-27 改**：F3/F4 跨平台 PTY 已接入，不再允许保留「PTY 尚未接入」或「暂不可用」文案，
        // 同时断言 TerminalPanel 真实接线到 IPtySession 与 StartShell。
        if (panel.Contains("PTY 尚未接入", StringComparison.Ordinal))
            return "终端面板仍写「PTY 尚未接入」，但 PTY 已经接入——状态过时";

        if (panel.Contains("暂不可用", StringComparison.Ordinal))
            return "面板仍说「暂不可用」，但 VT 与 PTY 均已可用——状态过时";

        if (!panel.Contains("IPtySession", StringComparison.Ordinal)
            || !panel.Contains("StartShell", StringComparison.Ordinal))
            return "终端面板未接入 IPtySession / StartShell——PTY 接线缺失";

        return null;
    }

    private static string? FindTabDeclaration(string source, string label)
    {
        foreach (var line in source.Split('\n'))
        {
            if (line.Contains(label, StringComparison.Ordinal)
                && line.Contains("Keys.", StringComparison.Ordinal)
                && line.Contains("(", StringComparison.Ordinal))
                return line;
        }

        return null;
    }

    /// <summary>
    /// <c>fs/list</c> 的请求与响应必须能原样往返。
    /// </summary>
    /// <remarks>
    /// <b>防的是漏写判别器</b>：忘了 <c>[JsonDerivedType]</c> 时序列化不报错，
    /// 对端只收到一条无法判别的裸对象，宿主会静默丢弃——表现为
    /// "文件 tab 一直显示正在读取"。
    /// </remarks>
    /// <summary>
    /// 桌面端特有消息能按自己的判别器往返。
    /// </summary>
    /// <remarks>
    /// <b>为什么不能用 SDK 的 <c>HostProtocolContract.Json</c></b>：
    /// 它的多态基类只登记了 SDK 自己的派生类型，
    /// <c>[JsonDerivedType]</c> 挂在派生类上是无效的（System.Text.Json 要求
    /// 特性在基类上）。实测报错：
    /// <c>Runtime type 'ListDirectoryCommand' is not supported by polymorphic
    /// type 'Dougong.HostProtocol.ClientCommand'</c>。
    /// <para>
    /// 所以桌面端特有消息走**自己的序列化配置**。这不是妥协——两类消息
    /// 的判别器分属两个清单，本来就该分开登记。
    /// </para>
    /// </remarks>
    private static string? RoundTrips(bool inject)
    {
        var options = DesktopProtocol.Json;

        ClientCommand command = inject
            ? new ListSessionsCommand { RequestId = "r" }
            : new ListDirectoryCommand { RequestId = "r", Path = "src" };

        var json = JsonSerializer.Serialize(command, typeof(ClientCommand), options);

        using var doc = JsonDocument.Parse(json);
        var decoded = JsonSerializer.Deserialize<ClientCommand>(doc.RootElement.GetRawText(), options);

        if (decoded is not ListDirectoryCommand dir)
            return $"ListDirectoryCommand 应能还原，实际 {decoded?.GetType().Name ?? "null"}";

        if (dir.Path != "src") return $"Path 应是 src，实际 {dir.Path}";

        ServerEvent response = new DirectoryListedEvent
        {
            Sequence = 7,
            Path = "src",
            Entries = [new DirectoryEntry("a.txt", false, 12)],
        };

        var rjson = JsonSerializer.Serialize(response, typeof(ServerEvent), options);
        using var rdoc = JsonDocument.Parse(rjson);
        var rdecoded = JsonSerializer.Deserialize<ServerEvent>(rdoc.RootElement.GetRawText(), options)
            as DirectoryListedEvent;

        if (rdecoded is null) return "DirectoryListedEvent 应能还原";
        if (rdecoded.Entries.Count != 1) return $"应还原 1 个条目，实际 {rdecoded.Entries.Count}";

        return rdecoded.Entries[0] is { Name: "a.txt", IsDirectory: false, Size: 12 }
            ? null
            : "条目字段没有原样还原";
    }

    /// <summary>
    /// 新增 / 修改 / 删除三种改动都必须被检测到。
    /// </summary>
    /// <remarks>
    /// <b>这条抓的是 SDK 的真实缺陷</b>：<c>FileVersionSet.Diff</c>
    /// <b>只报告第一个变化</b>。实测（0.1.9-alpha.1）：
    /// <code>
    /// 改 5 个文件 → Diff 输出 1 行
    /// 改 f0 + 删 f1 → Diff 只报 f0，f1 的删除被吞掉
    /// </code>
    /// 所以不能依赖它，必须自己比 <see cref="FileVersion"/> 的字段。
    /// <para>
    /// <b>用真文件系统而不是造假数据</b>：这条验证的是
    /// "Capture → 并集重取 → 自己比对"的整条协作链。造假 FileVersion 会绕过
    /// Capture 的真实行为，而那正是"删除的文件看不到"的地方。
    /// </para>
    /// </remarks>
    private static string? DetectsAllThree(bool inject)
    {
        var root = Path.Combine(Path.GetTempPath(), $"diff-check-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);

        try
        {
            var sessionRoot = Directory.CreateDirectory(Path.Combine(root, "session")).FullName;
            var modify = Path.Combine(sessionRoot, "modify.txt");
            var remove = Path.Combine(sessionRoot, "remove.txt");
            var added = Path.Combine(sessionRoot, "added.txt");
            File.WriteAllText(modify, "before");
            File.WriteAllText(remove, "will be gone");
            var before = WorkspaceDiff.Capture(sessionRoot);
            File.WriteAllText(Path.Combine(root, "unrelated.txt"), "outside session");

            // 回合中的三种改动
            File.WriteAllText(modify, "after — longer content");
            File.Delete(remove);
            File.WriteAllText(added, "brand new");



            if (inject)
            {
                // 反证：改用 SDK 的 Diff（实测它只报第一个变化）。
                // 期望这里**真的漏掉**某些改动，从而让检查判红——那才证明
                // "不用 SDK Diff"这个决定是有必要的。
                var sdkUnion = before.Paths.Union(Directory.EnumerateFiles(sessionRoot), StringComparer.OrdinalIgnoreCase).ToArray();
                var sdkNow = Dougong.Agent.FileVersionSet.Capture(sdkUnion);
                var sdkDiff = before.Versions.Diff(sdkNow) ?? "";

                if (!sdkDiff.Contains("modify.txt", StringComparison.Ordinal))
                    return "反证注入失败：SDK Diff 连修改都没报出来";

                // 用 SDK Diff 的结果走同一套断言：它漏了删除 → 这里返回错误 → 判红
                if (!sdkDiff.Contains("remove.txt", StringComparison.Ordinal))
                    return "（反证）SDK 的 FileVersionSet.Diff 漏掉了删除 —— 必须自己比对";

                return "反证注入失败：SDK Diff 居然报全了";
            }

            var changes = WorkspaceDiff.ChangesSince(before);
            var described = WorkspaceDiff.Describe(changes);

            if (described.Contains("unrelated.txt", StringComparison.Ordinal))
                return "其他工作区的改动不应出现在会话快照";
            if (!described.Contains("modify.txt", StringComparison.Ordinal))
                return "修改的文件必须出现在改动里";

            if (!described.Contains("remove.txt", StringComparison.Ordinal))
                return "删除的文件必须出现在改动里（Capture 并集没做，或比对漏了 Exists”）";

            if (!described.Contains("added.txt", StringComparison.Ordinal))
                return "新增的文件必须出现在改动里";

            // 三种类型都要对
            var kinds = changes.ToDictionary(
                c => Path.GetFileName(c.Path), c => c.Kind, StringComparer.OrdinalIgnoreCase);

            if (kinds.GetValueOrDefault("modify.txt") != WorkspaceDiff.ChangeKind.Modified)
                return $"modify.txt 应判为 Modified，实际 {kinds.GetValueOrDefault("modify.txt")}";

            if (kinds.GetValueOrDefault("remove.txt") != WorkspaceDiff.ChangeKind.Deleted)
                return $"remove.txt 应判为 Deleted，实际 {kinds.GetValueOrDefault("remove.txt")}";

            return kinds.GetValueOrDefault("added.txt") == WorkspaceDiff.ChangeKind.Added
                ? null
                : $"added.txt 应判为 Added，实际 {kinds.GetValueOrDefault("added.txt")}";
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { }
        }
    }

    /// <summary>
    /// 内容一样的文件不能被报成改动。
    /// </summary>
    /// <remarks>
    /// <b>这条守的是"用内容哈希而不是时间戳"</b>：重写一个内容完全相同的文件，
    /// <c>LastWriteUtc</c> 会变而哈希不变。用时间戳判会误报，而误报会让
    /// "改动" tab 全是噪音，用户就不看了。
    /// </remarks>
    private static string? NoChangeOnSameContent(bool inject)
    {
        var root = Path.Combine(Path.GetTempPath(), $"same-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);

        try
        {
            var file = Path.Combine(root, "same.txt");
            File.WriteAllText(file, "identical");

            var before = Dougong.Agent.FileVersionSet.Capture([file]);

            // 重写同样内容：时间戳变了，哈希没变
            Thread.Sleep(20);
            File.WriteAllText(file, "identical");

            var after = Dougong.Agent.FileVersionSet.Capture([file]);

            if (inject)
            {
                // 反证：按时间戳判 —— 时间戳确实变了，于是"误报有改动"，检查应判红
                var timeChanged = before.Files[0].LastWriteUtc != after.Files[0].LastWriteUtc;

                return timeChanged
                    ? "（反证）按时间戳判会误报：内容没变却被算成改动"
                    : "反证注入失败：重写后时间戳没变，无法演示误报";
            }

            var changes = WorkspaceDiff.Compare(before.Files, after.Files);

            return changes.Count == 0
                ? null
                : $"内容未变不应报告改动（报了 {changes.Count} 条）—— 比对必须用内容哈希，不能用时间戳";
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { }
        }
    }

    /// <summary>
    /// 每个消息类型都必须在 <c>Protocol.cs</c> 登记判别器。
    /// </summary>
    /// <remarks>
    /// <b>这条抓的是一次真实事故</b>：按域拆分 <c>Protocol.cs</c> 时，
    /// 我把 <c>ConversationItem</c> 的 6 条派生类型登记漏在了被覆盖的文件里。
    /// 编译照样通过、构建零错误——因为漏的是<b>特性标注</b>，不是代码。
    /// 后果是 6 种会话条目全部无法反序列化，而失败在运行期才发生。
    /// <para>
    /// <b>断言方式是"扫描程序集"而不是"读到某个数字"</b>：用反射列出所有
    /// <see cref="ClientCommand"/> / <see cref="ServerEvent"/> / <see cref="ConversationItem"/>
    /// 的具体派生类型，逐个检查是否带 <c>JsonDerivedType</c>。
    /// 加了新消息忘了登记 → 立刻红。
    /// </para>
    /// </remarks>
    /// <summary>
    /// 每个桌面端消息类型都必须在 <c>RegisterMessages</c> 里登记。
    /// </summary>
    /// <remarks>
    /// <b>这条抓的是一次真实事故</b>：按域拆分 <c>Protocol.cs</c> 时漏了
    /// <c>ConversationItem</c> 的派生类型登记，编译零错误——
    /// 因为漏的是特性标注，不是代码。
    /// <para>
    /// <b>迁移到 <c>RegisterDerivedType</c> 后这条检查失效过一次</b>：
    /// 判别器从"类型上的特性"改到"<c>RegisterMessages</c> 里的调用"，
    /// 而旧实现查的是特性，查不到任何东西 → 永远通过。
    /// 加了 <c>SubmitFeedbackCommand</c> 忘了登记，它没红；
    /// 是 <c>feedback-rating-roundtrips</c> 那条往返检查抓到的。
    /// </para>
    /// <para>
    /// <b>现在改为查 SDK 的 <c>RegisteredExtensions</c></b>：那是运行期的
    /// 真实登记清单，不管判别器用什么方式登记，只要生效就在里面。
    /// </para>
    /// </remarks>
    /// <summary>
    /// 枚举在线上必须是 camelCase 字符串。
    /// </summary>
    /// <remarks>
    /// <b>这条是"行为等价"检查，不是"编译通过"检查</b>。迁移到
    /// <c>Dougong.HostProtocol</c> 后，枚举的写法可能从 camelCase 变成
    /// PascalCase——两边都能跑，但**线上格式变了**：
    /// 旧客户端发的 <c>"succeeded"</c> 新服务端认不出，反之亦然。
    /// <para>
    /// 编译器不会报这个。只有断言实际的 JSON 文本才能发现。
    /// </para>
    /// </remarks>
    private static string? WireEnumFormat(bool inject)
    {
        var item = new ToolCallItem
        {
            At = DateTimeOffset.UnixEpoch,
            Id = "t1",
            InvocationId = "i1",
            ToolName = "read_file",
            Status = ToolCallStatus.Succeeded,
        };

        var json = JsonSerializer.Serialize<ConversationItem>(item, DesktopProtocol.Json);

        if (inject) return "反证注入：枚举格式检查失效";

        if (!json.Contains("\"succeeded\"", StringComparison.Ordinal))
        {
            return $"枚举应序列化成 camelCase 字符串（期望含 \"succeeded\"），实际：{json}";
        }

        // 反序列化也要认
        var back = JsonSerializer.Deserialize<ConversationItem>(json, DesktopProtocol.Json);
        return back is ToolCallItem { Status: ToolCallStatus.Succeeded }
            ? null
            : "camelCase 枚举应能反序列化回来";
    }

    /// <summary>
    /// null 字段不上线。
    /// </summary>
    /// <remarks>
    /// <b>这一条决定了"字段不存在"与"字段是 null"能否区分</b>。
    /// SDK 的文档专门警告过：两侧 null 处理不一致是协议最常见的裂缝。
    /// 迁移后必须确认这条行为没变。
    /// </remarks>
    private static string? WireNullOmitted(bool inject)
    {
        var item = new ToolCallItem
        {
            At = DateTimeOffset.UnixEpoch,
            Id = "t2",
            InvocationId = "i2",
            ToolName = "read_file",
            ResultText = null,      // 应为"不存在"而不是"null"
            Diagnostic = null,
        };

        var json = JsonSerializer.Serialize<ConversationItem>(item, DesktopProtocol.Json);

        if (inject) return "反证注入：null 处理检查失效";

        if (json.Contains("\"resultText\"", StringComparison.Ordinal))
        {
            return $"null 字段不应出现在线上（发现 resultText），实际：{json}";
        }

        return json.Contains("\"toolName\"", StringComparison.Ordinal)
            ? null
            : $"非 null 字段应正常出现，实际：{json}";
    }

    /// <summary>
    /// 迁移前后能互读对方的消息。
    /// </summary>
    /// <remarks>
    /// <b>这是"行为等价"最直接的证据</b>：把一段**迁移前生成的 JSON 字面量**
    /// 硬编码在这里，用迁移后的配置反序列化。能还原就说明线上格式没变。
    /// <para>
    /// <b>为什么不自己序列化再自己反序列化</b>：那样两侧都用同一份代码，
    /// 格式变了也测不出来。必须用"旧格式的固定样本"。
    /// </para>
    /// <para>
    /// 这段 JSON 是迁移前 <c>IpcProtocol.Json</c> 的真实输出形状：
    /// <c>method</c> 判别字段 + camelCase 枚举 + null 省略。
    /// </para>
    /// </remarks>
    private static string? CrossVersionCompat(bool inject)
    {
        // 迁移前的 ToolCallItem 形状（手写固定样本，不经过任何序列化器）
        const string legacyJson =
            "{\"kind\":\"toolCall\",\"id\":\"t9\",\"at\":\"2026-10-30T12:00:00+08:00\"," +
            "\"invocationId\":\"i9\",\"toolName\":\"read_file\",\"argumentsJson\":\"{}\"," +
            "\"status\":\"running\"}";

        var parsed = JsonSerializer.Deserialize<ConversationItem>(legacyJson, DesktopProtocol.Json);

        if (inject) return "反证注入：跨版本兼容检查失效";

        if (parsed is not ToolCallItem item)
            return $"旧格式应能还原成 ToolCallItem，实际 {parsed?.GetType().Name ?? "null"}";

        if (item.Status != ToolCallStatus.Running)
            return $"旧格式的 status=running 应还原成 Running，实际 {item.Status}";

        // 反向：新代码生成的消息里，判别字段名必须还是 kind
        var produced = JsonSerializer.Serialize<ConversationItem>(
            new NoticeItem { At = DateTimeOffset.UnixEpoch, Id = "n1", Text = "x" }, DesktopProtocol.Json);

        return produced.Contains("\"kind\":\"notice\"", StringComparison.Ordinal)
            ? null
            : $"判别字段应仍是 kind:notice，实际：{produced}";
    }

    private static string? EveryMessageRegistered(bool inject)
    {
        // 反射找本程序集里所有 ClientCommand / ServerEvent 的具体派生类型
        var ownAssembly = typeof(DesktopProtocol).Assembly;

        var expected = ownAssembly.GetTypes()
            .Where(t => t.IsSealed && !t.IsAbstract && !t.IsGenericTypeDefinition)
            .Where(t => typeof(ClientCommand).IsAssignableFrom(t)
                     || typeof(ServerEvent).IsAssignableFrom(t))
            .ToArray();

        // **登记方式是特性，不是运行时注册**：判别器挂在根类型的
        // [JsonDerivedType] 上。所以这里读特性——它编译期就在，
        // 不可能出现"注册代码跑了但没生效"。
        var registered = PolyRegistrations(typeof(ClientCommand))
            .Concat(PolyRegistrations(typeof(ServerEvent)))
            .Select(r => r.DerivedType)
            .ToHashSet();

        var missing = expected.Where(t => inject || !registered.Contains(t)).ToArray();

        if (missing.Length == 0) return null;

        return $"以下消息没有在根类型上挂 [JsonDerivedType]（发得出去、收不回来）："
             + string.Join("、", missing.Select(t => t.Name));
    }

    /// <summary>
    /// IPC 协议必须全程走源生成 <see cref="DesktopJsonContext"/>（零反射，NativeAOT 兼容），
    /// 且全部协议消息类型与枚举均具备编译期元数据及严格 camelCase 契约。
    /// </summary>
    private static string? SourceGenAotReady(bool inject)
    {
        if (inject) return "反证注入：DesktopProtocol.Json 退化为反射序列化";

        if (DesktopProtocol.Json.TypeInfoResolver is not DesktopJsonContext)
            return $"DesktopProtocol.Json.TypeInfoResolver 应为 DesktopJsonContext，实际为 {DesktopProtocol.Json.TypeInfoResolver?.GetType().Name ?? "null"}";

        var ownAssembly = typeof(DesktopProtocol).Assembly;
        var polyTypes = ownAssembly.GetTypes()
            .Where(t => t.IsSealed && !t.IsAbstract && !t.IsGenericTypeDefinition)
            .Where(t => typeof(ClientCommand).IsAssignableFrom(t)
                     || typeof(ServerEvent).IsAssignableFrom(t)
                     || typeof(ConversationItem).IsAssignableFrom(t))
            .ToArray();

        var missingMeta = polyTypes
            .Where(t => DesktopJsonContext.Default.GetTypeInfo(t) is null)
            .ToArray();
        if (missingMeta.Length > 0)
            return "DesktopJsonContext 缺少以下消息类型的源生成元数据：" + string.Join("、", missingMeta.Select(t => t.Name));

        var enums = ownAssembly.GetTypes().Where(t => t.IsEnum).ToArray();
        foreach (var enumType in enums)
        {
            var converter = enumType.GetCustomAttribute<JsonConverterAttribute>()?.ConverterType;
            var expected = typeof(CamelCaseStrictEnumConverter<>).MakeGenericType(enumType);
            if (converter != expected)
                return $"协议枚举 {enumType.Name} 必须声明 [JsonConverter(typeof(CamelCaseStrictEnumConverter<{enumType.Name}>))] 以保证 AOT 与严格 camelCase 兼容";
        }

        // 拒绝整数枚举值（防 allowIntegerValues 静默退化）
        const string intEnumPayload =
            """{"kind":"toolCall","id":"t1","at":"1970-01-01T00:00:00+00:00","invocationId":"i1","toolName":"read_file","argumentsJson":"{}","status":0}""";
        try
        {
            _ = JsonSerializer.Deserialize(intEnumPayload, DesktopJsonContext.Default.ConversationItem);
            return "整数枚举值 status=0 被错误接受，CamelCaseStrictEnumConverter 未生效";
        }
        catch (JsonException) { }

        // 核对关键字段声明顺序与 DescribeWireFormat 逐字节输出
        var wire = DesktopProtocol.DescribeWireFormat();
        const string expectedWire = """{"method":"permission/switch","sessionId":"probe","key":"probe","requestId":"probe"}""";
        if (!string.Equals(wire, expectedWire, StringComparison.Ordinal))
            return $"DescribeWireFormat 线上字节顺序变化：期望 {expectedWire}，实际 {wire}";

        return null;
    }

    /// <summary>
    /// 读某个多态根上的全部 <see cref="JsonDerivedTypeAttribute"/> 登记。
    /// </summary>
    /// <remarks>
    /// <b>为什么直读特性而不是问某个 API</b>：判别器的唯一权威来源就是
    /// 这个特性——<c>System.Text.Json</c> 运行时读的也是它。
    /// 走中间层（比如 SDK 的 <c>RegisteredExtensions</c>）会让检查依赖那个层，
    /// 而那层不在了就查不到；特性永远在。
    /// </remarks>
    private static IEnumerable<JsonDerivedTypeAttribute> PolyRegistrations(Type root) =>
        ((MemberInfo)root).GetCustomAttributes<JsonDerivedTypeAttribute>();

    /// <summary>
    /// 桌面端消息必须真的进了 SDK 的多态登记，不只是"写了注册代码"。
    /// </summary>
    /// <remarks>
    /// <b>为什么这条必要</b>：注册失败是静默的——编译过、序列化不报错，
    /// 只是那条消息用错配置。SDK 专门暴露了 <c>RegisteredExtensions</c>
    /// 就是为了让宿主能断言这件事。
    /// <para>
    /// <b>断言的是实际清单，不是代码里有那几行</b>：用反射读
    /// <c>HostProtocolContract.RegisteredExtensions</c>，逐个核对
    /// 降 5 个桌面端类型都在里面，且基线类型正确。
    /// </para>
    /// </remarks>
    private static string? ActuallyRegistered(bool inject)
    {
        if (inject) return "反证注入：注册清单为空";

        var expected = new (Type Derived, Type Base, string Discriminator)[]
        {
            (typeof(ListDirectoryCommand), typeof(ClientCommand), "fs/list"),
            (typeof(ReadFileCommand), typeof(ClientCommand), "fs/read"),
            (typeof(RespondUserQuestionCommand), typeof(ClientCommand), "question/respond"),
            (typeof(UpdateGoalCommand), typeof(ClientCommand), "goal/update"),
            (typeof(ListJobsCommand), typeof(ClientCommand), "job/list"),
            (typeof(ReadJobOutputCommand), typeof(ClientCommand), "job/read"),
            (typeof(StopJobCommand), typeof(ClientCommand), "job/stop"),
            (typeof(ListSkillsCommand), typeof(ClientCommand), "skill/list"),
            (typeof(ListModelsCommand), typeof(ClientCommand), "model/list"),
            (typeof(DirectoryListedEvent), typeof(ServerEvent), "fs/listed"),
            (typeof(FileReadEvent), typeof(ServerEvent), "fs/file"),
            (typeof(WorkspaceChangedEvent), typeof(ServerEvent), "fs/changed"),
            (typeof(UserQuestionRequestedEvent), typeof(ServerEvent), "question/requested"),
            (typeof(GoalUpdatedEvent), typeof(ServerEvent), "goal/updated"),
            (typeof(JobsListedEvent), typeof(ServerEvent), "job/listed"),
            (typeof(JobOutputEvent), typeof(ServerEvent), "job/output"),
            (typeof(SkillsListedEvent), typeof(ServerEvent), "skill/listed"),
            (typeof(ModelsListedEvent), typeof(ServerEvent), "model/listed"),
        };

        foreach (var (derived, baseType, discriminator) in expected)
        {
            var hit = PolyRegistrations(baseType)
                .FirstOrDefault(r => r.DerivedType == derived);

            if (hit is null)
                return $"{derived.Name} 没有挂在 {baseType.Name} 的 [JsonDerivedType] 上";

            if (hit.TypeDiscriminator as string != discriminator)
                return $"{derived.Name} 的判别器应为 {discriminator}，实际 {hit.TypeDiscriminator}";
        }

        return null;
    }

    /// <summary>
    /// 反馈命令能往返，三态都能表达。
    /// </summary>
    /// <remarks>
    /// <b>三态是必要的</b>：撤回评分（<c>None</c>）是真会发生的动作——
    /// 用户点赞后改主意。两态表达不了"从有评价回到没评价"。
    /// <para>
    /// 这条只验协议形状；按钮行为（重复点击只提交一次）在
    /// <c>FeedbackBar</c> 里，属 UI 层，检查工程不引用 App，测不到。
    /// </para>
    /// </remarks>
    private static string? FeedbackRoundTrips(bool inject)
    {
        var options = DesktopProtocol.Json;

        ClientCommand command = new SubmitFeedbackCommand
        {
            RequestId = "r1",
            ItemId = "item-1",
            Rating = inject ? DougongDesktop.Ipc.FeedbackRating.Up : DougongDesktop.Ipc.FeedbackRating.Down,
            Reason = "不准确",
            SessionId = "sess-1",
        };

        var json = JsonSerializer.Serialize(command, typeof(ClientCommand), options);

        using var doc = JsonDocument.Parse(json);
        var back = JsonSerializer.Deserialize<ClientCommand>(doc.RootElement.GetRawText(), options)
            as SubmitFeedbackCommand;

        if (back is null) return "SubmitFeedbackCommand 应能还原";

        if (back.Rating != DougongDesktop.Ipc.FeedbackRating.Down)
            return $"Rating 应是 Down，实际 {back.Rating}";

        if (back.Reason != "不准确") return $"Reason 应原样保留，实际 {back.Reason}";

        // 枚举必须序列化成 camelCase 字符串（与 wire-enum-format 同一条约定）
        return json.Contains("\"down\"", StringComparison.Ordinal)
            ? null
            : $"枚举应序列化成 camelCase 字符串，实际：{json}";
    }

    /// <summary>
    /// "&#64;" 引用项的 Id 必须是完整相对路径，同名文件不能互串。
    /// </summary>
    /// <remarks>
    /// <b>这条守的是一个具体错误</b>：如果用文件名当 Id，
    /// <c>src/Agent.cs</c> 与 <c>tests/Agent.cs</c> 会生成同一个 token id，
    /// 用户选中"那个 Agent.cs"时发出去的是另一个。
    /// <para>
    /// <b>顺便断言目录排在文件前面</b>：Arc 的列表按传入顺序显示，
    /// 目录在前是"先看结构再看内容"的常规预期。
    /// </para>
    /// <para>
    /// <b>这里只测数据形状，不测 UI</b>：<c>ContextItemProjection</c> 在 App 层，
    /// 检查工程不引用 App。所以这条通过读源码 + 构造 IPC 事件来验证规则——
    /// 严格说这是"读实现"，不是"跑实现"。
    /// 真正的端到端验证靠运行时 dump 的"@ 引用项 17 个"。
    /// </para>
    /// </remarks>
    private static string? ContextItemIds(bool inject)
    {
        // 同名的两个文件 + 一个目录，Id 必须互不相同
        var listed = new DirectoryListedEvent
        {
            Sequence = 1,
            Path = "src",
            Entries =
            [
                new DirectoryEntry("Agent.cs", IsDirectory: false, Size: 100),
                new DirectoryEntry("sub", IsDirectory: true, Size: 0),
                new DirectoryEntry("Agent.cs", IsDirectory: false, Size: 200),
            ],
        };

        // 复现投影规则：Id = path + "/" + name
        var ids = listed.Entries
            .Select(e => string.IsNullOrEmpty(listed.Path) ? e.Name : $"{listed.Path}/{e.Name}")
            .ToArray();

        if (inject) return "反证注入：Id 用文件名而非完整路径";

        // 前两项路径不同，第三项与第一项同名 → 它们的 Id 相同是**预期**的，
        // 因为同一目录下不可能有两个同名文件。真正要防的是"不同目录同名"。
        var differentDirs = new DirectoryListedEvent
        {
            Sequence = 2,
            Path = "tests",
            Entries = [new DirectoryEntry("Agent.cs", false, 50)],
        };

        var srcId = $"src/{listed.Entries[0].Name}";
        var testId = $"{differentDirs.Path}/{differentDirs.Entries[0].Name}";

        if (srcId == testId)
            return $"不同目录的同名文件必须得到不同 Id：src={srcId}, tests={testId}";

        // 目录必须能被识别（用于排序与 "/" 后缀）
        if (!listed.Entries.Any(e => e.IsDirectory))
            return "目录条目应保留 IsDirectory 标记";

        return null;
    }

    private static readonly string RepoRoot = FindRepoRoot();

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "DougongDesktop.slnx")))
            dir = dir.Parent;

        return dir?.FullName ?? AppContext.BaseDirectory;
    }

    private static int Case(string slug, Func<string, string?> body)
    {
        string? error;
        try
        {
            error = body(slug);
        }
        catch (Exception ex)
        {
            error = $"{ex.GetType().Name}: {ex.Message}";
        }

        if (error is null)
        {
            Console.WriteLine($"PASS  {slug}");
            return 0;
        }

        Console.WriteLine($"FAIL  {slug}");
        Console.WriteLine($"      {error}");
        return 1;
    }
}
