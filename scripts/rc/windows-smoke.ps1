$ErrorActionPreference = "Stop"
$setup = (Get-Item artifacts/rc5/*.exe).FullName
$dir = Join-Path $env:LOCALAPPDATA 'Programs\Dougong Desktop'
$endpoint = Join-Path $HOME '.dougong-desktop\endpoint.json'
if ((Test-Path $dir) -or (Test-Path $endpoint)) { throw "Requires a clean runner" }
function Invoke-Installer([string]$file) {
    $result = Start-Process $file -ArgumentList '/VERYSILENT /NORESTART /SUPPRESSMSGBOXES' -Wait -PassThru
    if ($result.ExitCode -ne 0) { throw "Setup error $($result.ExitCode)" }
}
Invoke-Installer $setup
$exe = Join-Path $dir 'DougongDesktop.AwA.Desktop.exe'
$env:DOUGONG_UI_PLUGINS = Join-Path $env:RUNNER_TEMP 'probe-plugins'
python scripts/rc/agent-probe.py build "$dir\engine" $env:DOUGONG_UI_PLUGINS
if ($LASTEXITCODE -ne 0) { throw "Plugin compilation failed" }
$app = Start-Process $exe -WorkingDirectory $dir -PassThru
try {
    for ($i=0; $i -lt 50; $i++) {
        Start-Sleep -Seconds 1
        $app.Refresh()
        if ($app.HasExited) { throw "Window exited $($app.ExitCode)" }
        if ($app.MainWindowHandle -ne 0 -and (Test-Path $endpoint)) {
            $ep = Get-Content $endpoint -Raw | ConvertFrom-Json
            $engine = Get-Process -Id $ep.pid
            if ($engine.Path -ne "$dir\engine\DougongDesktop.AgentHost.exe") { throw "Unexpected engine" }
            $socket = Get-NetTCPConnection -OwningProcess $app.Id -RemotePort $ep.port -State Established -ErrorAction SilentlyContinue
            if ($socket -and $app.Responding) { break }
        }
    }
    if (!$socket -or !$app.Responding -or !$app.MainWindowTitle.Contains('Dougong')) { throw "No responsive workspace with IPC" }
    Write-Host "PASS installed window $($app.MainWindowTitle) and bundled AgentHost IPC"
    # Check the full system frame, not only the client rectangle. A maximally
    # sized client can otherwise hide Settings under the taskbar on small screens.
    Add-Type -AssemblyName System.Windows.Forms
    Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class WindowProbe {
    [StructLayout(LayoutKind.Sequential)]
    public struct Rect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")]
    public static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);
}
'@
    $frame = New-Object WindowProbe+Rect
    if (![WindowProbe]::GetWindowRect($app.MainWindowHandle, [ref]$frame)) { throw "Cannot read window bounds" }
    $work = [System.Windows.Forms.Screen]::FromHandle($app.MainWindowHandle).WorkingArea
    Write-Host "Window $($frame.Left),$($frame.Top) through $($frame.Right),$($frame.Bottom) in $work"
    if ($frame.Left -lt $work.Left -or $frame.Top -lt $work.Top -or $frame.Right -gt $work.Right -or $frame.Bottom -gt $work.Bottom) {
        throw "Installed window extends outside the work area"
    }
    if ($env:DOUGONG_RC_SCREENSHOTS) {
        Start-Sleep -Seconds 2
        $shots = New-Item -ItemType Directory -Force -Path $env:DOUGONG_RC_SCREENSHOTS
        python -c "import sys; from PIL import ImageGrab; ImageGrab.grab(window=int(sys.argv[1])).save(sys.argv[2])" $app.MainWindowHandle.ToInt64() (Join-Path $shots.FullName 'windows-home.png')
        if ($LASTEXITCODE -ne 0) { throw "Window capture failed" }
    }
    if (!$app.CloseMainWindow() -or !$app.WaitForExit(15000) -or $app.ExitCode -ne 0) { throw "Close failed" }
    python scripts/rc/agent-probe.py verify $endpoint $env:DOUGONG_UI_PLUGINS
    if ($LASTEXITCODE -ne 0) { throw "Plugin activation failed" }
} finally {
    if (!$app.HasExited) { $app.Kill() }
    if ($engine -and !$engine.HasExited -and $engine.Path -eq "$dir\engine\DougongDesktop.AgentHost.exe") { $engine.Kill(); $engine.WaitForExit() }
}
Invoke-Installer "$dir\unins000.exe"
if (Test-Path $exe) { throw "Uninstall failed" }
Write-Host "PASS uninstall"
