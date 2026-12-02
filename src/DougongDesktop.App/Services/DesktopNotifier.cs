using System.Diagnostics;

namespace DougongDesktop.App.Services;

/// <summary>
/// 跨平台系统桌面通知（窗口处于后台时提醒回合完成、审批待决或提问到达）。
/// 全部参数经由 <see cref="ProcessStartInfo.ArgumentList"/> 传递，杜绝命令注入，且失败静默不打断主流程。
/// </summary>
public static class DesktopNotifier
{
    public static void Notify(string title, string message, bool enabled = true)
    {
        if (!enabled || string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(message))
            return;

        var safeTitle = TrimSingleLine(title, 64);
        var safeBody = TrimSingleLine(message, 160);

        _ = Task.Run(() =>
        {
            try
            {
                if (OperatingSystem.IsMacOS())
                {
                    var psi = new ProcessStartInfo("osascript")
                    {
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                    };
                    psi.ArgumentList.Add("-e");
                    psi.ArgumentList.Add("on run argv\n  display notification (item 2 of argv) with title (item 1 of argv)\nend run");
                    psi.ArgumentList.Add("--");
                    psi.ArgumentList.Add(safeTitle);
                    psi.ArgumentList.Add(safeBody);
                    using var p = Process.Start(psi);
                    p?.WaitForExit(3000);
                }
                else if (OperatingSystem.IsLinux())
                {
                    var psi = new ProcessStartInfo("notify-send")
                    {
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                    };
                    psi.ArgumentList.Add("--app-name=Dougong Desktop");
                    psi.ArgumentList.Add("--");
                    psi.ArgumentList.Add(safeTitle);
                    psi.ArgumentList.Add(safeBody);
                    using var p = Process.Start(psi);
                    p?.WaitForExit(3000);
                }
                else if (OperatingSystem.IsWindows())
                {
                    // Windows 轻量提醒：使用 BurntToast 或 WinRT 通知若不可用则静默跳过
                    var script =
                        "param([string]$t,[string]$b) " +
                        "[Windows.UI.Notifications.ToastNotificationManager, Windows.UI.Notifications, ContentType = WindowsRuntime] | Out-Null; " +
                        "$xml = [Windows.UI.Notifications.ToastNotificationManager]::GetTemplateContent([Windows.UI.Notifications.ToastTemplateType]::ToastText02); " +
                        "$nodes = $xml.GetElementsByTagName('text'); $nodes.Item(0).AppendChild($xml.CreateTextNode($t)) | Out-Null; " +
                        "$nodes.Item(1).AppendChild($xml.CreateTextNode($b)) | Out-Null; " +
                        "$toast = [Windows.UI.Notifications.ToastNotification]::new($xml); " +
                        "[Windows.UI.Notifications.ToastNotificationManager]::CreateToastNotifier('Dougong Desktop').Show($toast);";
                    var psi = new ProcessStartInfo("powershell.exe")
                    {
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                    };
                    psi.ArgumentList.Add("-NoProfile");
                    psi.ArgumentList.Add("-NonInteractive");
                    psi.ArgumentList.Add("-Command");
                    psi.ArgumentList.Add(script);
                    psi.ArgumentList.Add("-t");
                    psi.ArgumentList.Add(safeTitle);
                    psi.ArgumentList.Add("-b");
                    psi.ArgumentList.Add(safeBody);
                    using var p = Process.Start(psi);
                    p?.WaitForExit(3000);
                }
            }
            catch
            {
                // 系统通知服务不可用（无头环境 / 未授权通知）时静默忽略
            }
        });
    }

    private static string TrimSingleLine(string text, int maxLen)
    {
        var single = text.Replace("\r", " ").Replace("\n", " ").Trim();
        return single.Length <= maxLen ? single : single[..maxLen] + "…";
    }
}
