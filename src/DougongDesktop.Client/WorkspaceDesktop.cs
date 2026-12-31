using System.Diagnostics;

namespace DougongDesktop.App.Services;

/// <summary>Local desktop actions only accept paths relative to an explicitly selected workspace.</summary>
public sealed class WorkspaceDesktop
{
    public Func<string> MonitorSummary { get; init; } = DesktopMonitorStatus.Summary;
    public Func<IReadOnlyList<DesktopAppTarget>> Applications { get; init; } = () => DesktopApplications.DetectInstalledTargets();
    public Func<string, string, (bool Ok, string? ErrorMessage)> OpenWorkspace { get; init; } = DesktopApplications.Launch;
    public Func<IReadOnlyList<DesktopAppTarget>> Editors { get; init; } = DesktopApplications.Editors;
    public Func<PtyStartOptions, IPtySession> StartTerminal { get; init; } = PtySessionFactory.Start;
    public Func<string, CancellationToken, Task> Speak { get; init; } = MessageSpeech.SpeakAsync;
    public Func<ProcessStartInfo, Task> Launch { get; init; } = StartAsync;

    public static string Resolve(string workspace, string relative, bool directory)
    {
        if (!Path.IsPathFullyQualified(workspace) || !Directory.Exists(workspace))
            throw new IOException("工作区目录不可用");
        if (Path.IsPathRooted(relative) || relative.IndexOfAny(['\0', '\r', '\n']) >= 0)
            throw new IOException("路径必须位于工作区内");
        var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(workspace));
        foreach (var part in relative.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
                     StringSplitOptions.RemoveEmptyEntries))
        {
            if (part == ".") continue;
            if (part == ".." || (OperatingSystem.IsWindows() && (part.Contains(':') || part.EndsWith(' ') || part.EndsWith('.'))))
                throw new IOException("路径必须位于工作区内");
            path = Path.Combine(path, part);
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("请直接选择实际目录，不能通过链接打开");
        }
        if (!(directory ? Directory.Exists(path) : File.Exists(path))) throw new IOException("文件或目录不可用");
        return path;
    }

    public Task OpenProviderConfig(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (!File.Exists(path))
        {
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using var file = new FileStream(path, options);
            file.Write("{}\n"u8);
        }
        return OpenDefault(path);
    }

    public Task OpenDocument(string workspace, string relative)
    {
        var path = Resolve(workspace, relative, false);
        // A shell open verb may execute a program, shortcut or script directly.
        if (Path.GetExtension(path).ToLowerInvariant() is ".exe" or ".com" or ".bat" or ".cmd" or ".msi"
            or ".lnk" or ".url" or ".scr" or ".pif" or ".hta" or ".vbs" or ".js" or ".jse" or ".wsf"
            or ".ps1" or ".reg" or ".cpl" or ".desktop" or ".command" or ".appref-ms" or ".webloc"
            || (!OperatingSystem.IsWindows() && (File.GetUnixFileMode(path) &
                (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) != 0))
            throw new IOException("可执行文件或快捷方式请在编辑器中查看");
        return OpenDefault(path);
    }

    public static Uri? WebAddress(string input)
    {
        if (input.Any(c => char.IsControl(c) || char.IsWhiteSpace(c) || c == '\\') ||
            !Uri.TryCreate(input, UriKind.Absolute, out var parsed) ||
            parsed.Scheme is not ("http" or "https") || parsed.Host.Length == 0 || parsed.UserInfo.Length != 0)
            return null;
        return parsed;
    }

    public Task OpenWeb(string address) => WebAddress(address) is { } uri
        ? OpenDefault(uri.AbsoluteUri) : throw new IOException("仅支持无凭据的 HTTP 或 HTTPS 地址");

    private Task OpenDefault(string path)
    {
        if (OperatingSystem.IsMacOS()) return Run("/usr/bin/open", path);
        if (OperatingSystem.IsLinux()) return Run("xdg-open", path);
        return Launch(new ProcessStartInfo(path) { UseShellExecute = true });
    }

    public Task OpenEditor(DesktopAppTarget editor, string path)
    {
        if (editor.BundleOrExecutablePath is not { Length: > 0 } executable || !Path.IsPathFullyQualified(executable))
            throw new IOException("编辑器路径不可用");
        return OperatingSystem.IsMacOS() ? Run("/usr/bin/open", "-a", executable, path) : Run(executable, path);
    }

    public async Task Reveal(string path, bool directory)
    {
        if (OperatingSystem.IsMacOS())
            await (directory ? Run("/usr/bin/open", path) : Run("/usr/bin/open", "-R", path));
        else if (OperatingSystem.IsWindows())
        {
            var explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
            await (directory ? Run(explorer, path) : Run(explorer, "/select,", path));
        }
        else
        {
            if (!directory)
            {
                try
                {
                    await Run("dbus-send", "--session", "--print-reply", "--reply-timeout=3000",
                        "--dest=org.freedesktop.FileManager1", "/org/freedesktop/FileManager1",
                        "org.freedesktop.FileManager1.ShowItems", "array:string:" + new Uri(path).AbsoluteUri.Replace(",", "%2C"), "string:");
                    return;
                }
                catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException) { }
            }
            await Run("xdg-open", directory ? path : Path.GetDirectoryName(path)!);
        }
    }

    private Task Run(string executable, params string[] arguments)
    {
        var info = DesktopApplications.CreateScrubbedStartInfo(executable);
        foreach (var arg in arguments) info.ArgumentList.Add(arg);
        return Launch(info);
    }

    private static async Task StartAsync(ProcessStartInfo info)
    {
        using var process = Process.Start(info);
        if (process == null)
        {
            if (info.UseShellExecute) return; // The shell can reuse an existing application.
            throw new IOException("应用未启动");
        }
        // Editors may stay alive until the user closes them. Only wait for short launcher commands.
        if (info.FileName is "/usr/bin/open" or "dbus-send" or "xdg-open")
        {
            await process.WaitForExitAsync().ConfigureAwait(false);
            if (process.ExitCode != 0) throw new IOException($"无法打开目标（{process.ExitCode}）");
        }
    }
}
