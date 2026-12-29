# Dougong Desktop 0.1.0-rc.1 安装与验收

本轮打包源码为 `47c8aea`。安装包位于仓库的 `artifacts/rc/`，包含 .NET 11 运行时、桌面应用、单独的 `engine` 目录和 DSH sidecar 脚本。无需安装 .NET SDK。首次启动若未指定 `DOUGONG_WORKSPACE`，安装版使用用户主目录下的 `Dougong` 作为初始工作区。进入设置配置模型后即可对话。

## 安装

| 目标 | 安装方法 | 注意事项 |
| --- | --- | --- |
| Windows x64 | 运行 `DougongDesktop-0.1.0-rc.1-win-x64.exe`，从开始菜单打开。通过系统已安装的应用卸载 | 按用户安装，未做 Authenticode 签名。内嵌网页依赖 WebView2 Runtime |
| Ubuntu 24.04 amd64 | 在安装包目录运行 `sudo apt install ./DougongDesktop-0.1.0-rc.1-linux-x64.deb`，从应用菜单打开。卸载用 `sudo apt remove dougong-desktop` | 由 APT 安装 WebKitGTK 等依赖。仅测试了 X11 图形环境 |
| macOS Apple Silicon | 打开 `DougongDesktop-0.1.0-rc.1-osx-arm64.dmg`，将应用拖入 Applications 后打开 | 使用临时签名，未做 Developer ID 签名或公证。下载后可能被 Gatekeeper 拦截 |

使用 DSH 插件需要可用的 Node.js 20+。若系统图形会话没有配置 Node 路径，可为应用设置 `DOUGONG_NODE_PATH`。安装包未捆绑 Node、模型、密钥或第三方插件。建议用单独的系统测试账户验收，安装版会使用已有的 `~/.dougong-desktop` 配置。

## 复验

在对应平台的仓库根目录运行 `python3 scripts/rc/package.py`，Windows 可使用 `python`。构建依赖 .NET SDK 11.0.100、Python 3.9+ 及平台工具。Windows 使用 Inno Setup 6，Linux 使用 dpkg-deb，macOS 使用 iconutil、codesign 和 hdiutil。更改版本时一并核对 macOS 构建号。

- [Windows 和 Linux 安装验收日志](https://github.com/zhanghaojie513/DougongDesktop/actions/runs/52466941837)覆盖了打包、安装、从安装目录启动、原生窗口、随包引擎的 TCP 连接、关闭与卸载。Windows 使用 GitHub 托管的 Windows Server 2025，Linux 使用 Ubuntu 24.04、Xvfb 和 Openbox。安装验收脚本仅用于一次性 CI 环境。
- macOS arm64 本机图形会话运行 `bash scripts/rc/macos-smoke.sh`。脚本挂载只读镜像，将应用复制到独立目录，卸载镜像后校验签名，使用临时用户目录两次启动。每次均核对窗口、随包引擎路径和活动 IPC 连接，再正常关闭。另运行 `bash scripts/check-awaui-webview-macos.sh` 验证原生扩展、右键菜单、浏览器和窗口尺寸恢复。
- 三端均通过 `dotnet run -c Release --project tests/DougongDesktop.AwA.Headless.Checks`。无头检查使用测试项目，安装后的窗口测试单独运行。

## 正式发布前

仍需在 Windows 客户端和 Linux 实体桌面上验证安装体验，在 Wayland 上确认窗口、WebView 与拖放。在三端检查输入法、文件选择和另存为、跨屏缩放、通知授权、实体麦克风与语音播放、真实模型会话和升级保留用户设置。签名及公证完成后应从实际分发渠道下载再做首次启动测试。
