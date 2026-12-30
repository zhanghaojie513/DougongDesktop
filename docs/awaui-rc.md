# Dougong Desktop 0.1.0-rc.3 安装与验收

本轮 Windows 和 Linux 使用[临时验收提交 a38170b](https://github.com/zhanghaojie513/DougongDesktop/commit/a38170b2fd58aaafc907cb5b6410660a16e63a98)，macOS 使用同版本应用源码在本地构建。安装包位于仓库的 `artifacts/rc3/`，桌面 UI 编译为 NativeAOT 可执行文件，独立的 `engine` 目录包含自包含 JIT AgentHost、.NET 11 运行时和 DSH sidecar 脚本。无需安装 .NET SDK。首次启动若未指定 `DOUGONG_WORKSPACE`，安装版使用用户主目录下的 `Dougong` 作为初始工作区。进入设置配置模型后即可对话。

## 安装

| 目标 | 安装方法 | 注意事项 |
| --- | --- | --- |
| Windows x64 | 运行 `DougongDesktop-0.1.0-rc.3-win-x64.exe`，从开始菜单打开。通过系统已安装的应用卸载 | 按用户安装，未做 Authenticode 签名。内嵌网页依赖 WebView2 Runtime |
| Ubuntu 24.04 amd64 | 在安装包目录运行 `sudo apt install ./DougongDesktop-0.1.0-rc.3-linux-x64.deb`，从应用菜单打开。卸载用 `sudo apt remove dougong-desktop` | 由 APT 安装 WebKitGTK 等依赖。仅测试了 X11 图形环境 |
| macOS Apple Silicon | 打开 `DougongDesktop-0.1.0-rc.3-osx-arm64.dmg`，将应用拖入 Applications 后打开 | 使用临时签名，未做 Developer ID 签名或公证。下载后可能被 Gatekeeper 拦截 |

使用 DSH 插件需要可用的 Node.js 20+。若系统图形会话没有配置 Node 路径，可为应用设置 `DOUGONG_NODE_PATH`。安装包未捆绑 Node、模型、密钥或第三方插件。建议用单独的系统测试账户验收，安装版会使用已有的 `~/.dougong-desktop` 配置。

### 安装前校验

将三个安装包和 `SHA256SUMS.txt` 放在同一目录后，可在 macOS 上运行 `shasum -a 256 -c SHA256SUMS.txt`，Linux 上运行 `sha256sum -c SHA256SUMS.txt`。只有一个包时，可在 Windows 上用 `Get-FileHash -Algorithm SHA256 .\DougongDesktop-0.1.0-rc.3-win-x64.exe` 或在 macOS / Linux 上用 `shasum -a 256 文件名` 核对对应行。校验值只用于核对文件完整性。

## 插件兼容性

| 插件类型 | RC3 行为 | 验收方法 |
|---|---|---|
| DSH 网页插件 | 由 Node sidecar 和原生 WebView 提供 | 使用测试插件检查主区、右栏、配置页、主题、会话切换和卸载 |
| 预编译 AwAUI 扩展 | 宿主直接引用扩展类型并调用 `ArcExtensionHost.RegisterCompiled` | NativeAOT 测试程序链接 SampleAwAPlugin，验证面板、右键菜单回调、重载和卸载。安装包不包含此示例 |
| 运行时安装的托管 UI DLL | NativeAOT 进程跳过并给出提示。需要动态加载时使用 JIT 开发宿主 | 测试程序读取单独复制的外部 DLL，断言跳过原因，再注册预编译示例 |
| 后端 `IDesktopAgentExtension` | AgentHost 继续动态加载 .NET DLL | 安装后针对随包 Framework 编译独立插件，窗口关闭后通过 `skill/list` 检查引擎响应及插件记录的 PID |

同一 NuGet 包可同时包含界面和后端代码。包安装成功不代表其托管 UI DLL 已启用。依赖动态 UI 的用户应先确认扩展有 DSH 或预编译版本。由 RC1 升级时建议先卸载旧版应用并备份配置，避免旧运行时文件残留。

## 复验

在对应平台的仓库根目录运行 `python3 scripts/rc/package.py`，Windows 可使用 `python`。构建依赖 .NET SDK 11.0.100、Python 3.9+ 及平台工具。Windows 使用 Visual Studio C++ 工具链和 Inno Setup 6，Linux 使用 clang、zlib1g-dev 和 dpkg-deb，macOS 使用 Apple 编译工具链、iconutil、codesign 和 hdiutil。更改版本时一并核对 macOS 构建号。

- [Windows 和 Linux 安装验收日志](https://github.com/zhanghaojie513/DougongDesktop/actions/runs/52652881951)覆盖了打包、安装、从安装目录启动、原生窗口、随包引擎的 TCP 连接、关闭与卸载。Windows 使用 GitHub 托管的 Windows Server 2025，Linux 使用 Ubuntu 24.04、Xvfb 和 Openbox。安装验收脚本仅用于一次性 CI 环境。
- macOS arm64 本机图形会话运行 `bash scripts/rc/macos-smoke.sh`。脚本挂载只读镜像，将应用复制到独立目录，卸载镜像后校验签名，使用临时用户目录两次启动。每次均核对窗口、随包引擎路径和活动 IPC 连接，再正常关闭。另运行 `DOUGONG_AOT_CHECK=1 bash scripts/check-awaui-webview-macos.sh` 验证原生扩展、右键菜单、浏览器和窗口尺寸恢复。
- 三端均通过 `dotnet run -c Release --project tests/DougongDesktop.AwA.Headless.Checks`。无头检查使用 JIT 测试项目。安装后的窗口测试和 NativeAOT WebView 测试单独运行。

### Windows 工作区边界

初版在 1024 × 768 的 Windows 桌面上将客户区设为整个工作区大小，窗口标题栏和边框把底部设置入口挤到任务栏后。RC3 通过 Win32 读取窗口外框与客户区尺寸，按当前 DPI 换算差值后修正窗口大小和位置。安装检查使用 `GetWindowRect` 与显示器 `WorkingArea` 比较，覆盖初次启动时的窗口边界。

### 安装后截图

设置 `DOUGONG_RC_SCREENSHOTS` 后，安装验收脚本将窗口截图保存到指定目录。macOS 需要允许终端截取测试窗口。Windows 使用 Pillow，Linux 使用 ImageMagick。此功能只在安装验收脚本中启用，应用本身不会自动截图。安装后启动、引擎通信和后端 DLL 激活由安装版直接验证。前端示例、DSH 槽位和网页正文由单独的 NativeAOT 检查程序验证。

## 正式发布前

仍需在 Windows 客户端和 Linux 实体桌面上验证安装体验，在 Wayland 上确认窗口、WebView 与拖放。在三端检查输入法、文件选择和另存为、跨屏缩放、通知授权、实体麦克风与语音播放、真实模型会话和升级保留用户设置。签名及公证完成后应从实际分发渠道下载再做首次启动测试。
