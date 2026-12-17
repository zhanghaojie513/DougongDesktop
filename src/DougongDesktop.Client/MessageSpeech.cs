using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace DougongDesktop.App.Services;

public static class MessageSpeech
{
    public static string Clean(string text)
    {
        const RegexOptions options = RegexOptions.NonBacktracking;
        text = Regex.Replace(text, @"```[\s\S]*?```", " 代码片段。 ", options);
        text = Regex.Replace(text, @"\[([^\]]+)\]\([^)]+\)", "$1", options);
        text = Regex.Replace(text.Replace("`", "").Replace("#", "").Replace("*", ""), @"\s+", " ").Trim();
        return text.Length <= 4000 ? text : text[..(char.IsHighSurrogate(text[3999]) ? 3999 : 4000)];
    }

    public static async Task SpeakAsync(string text, CancellationToken token)
    {
        // Keep message content out of command lines, including text starting with a switch.
        var info = new ProcessStartInfo
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
            StandardInputEncoding = new UTF8Encoding(false)
        };
        if (OperatingSystem.IsWindows())
        {
            info.FileName = "powershell.exe";
            info.ArgumentList.Add("-NoProfile");
            info.ArgumentList.Add("-NonInteractive");
            info.ArgumentList.Add("-Command");
            info.ArgumentList.Add("$ErrorActionPreference='Stop'; [Console]::InputEncoding=[Text.Encoding]::UTF8; Add-Type -AssemblyName System.Speech; (New-Object System.Speech.Synthesis.SpeechSynthesizer).Speak([Console]::In.ReadToEnd())");
        }
        else if (OperatingSystem.IsMacOS()) info.FileName = "/usr/bin/say";
        else
        {
            info.FileName = "espeak-ng";
            info.ArgumentList.Add("--stdin");
        }

        token.ThrowIfCancellationRequested();
        using var process = Process.Start(info) ?? throw new IOException("无法启动系统朗读");
        try
        {
            await process.StandardInput.WriteAsync(text.AsMemory(), token).ConfigureAwait(false);
            process.StandardInput.Close();
            await process.WaitForExitAsync(token).ConfigureAwait(false);
            if (process.ExitCode != 0) throw new IOException("系统朗读失败");
        }
        finally
        {
            if (!process.HasExited) process.Kill();
        }
    }
}
