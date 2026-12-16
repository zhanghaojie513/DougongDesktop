# Dougong 目标查看器

在仓库根目录运行 `dotnet pack samples/SampleAwAPlugin -c Release`。在工作台的「插件管理 → NuGet 原生包 → 选择本地 .nupkg」中打开 `samples/SampleAwAPlugin/bin/Release` 下的包。确认安装后，右键点击文件、消息、工作区或会话，选择「在查看器中标记」。底栏和右栏的「查看器」将显示目标，也可从左侧打开主面板或浮层。

扩展使用宿主提供的 AwAUI、AwA.Arc、DougongDesktop.AwA.Extensions 和 DougongDesktop.Packages。每个插件程序集提供一个公开、可无参构造的 `IAwAUiExtension` 实现。面板和菜单工厂在界面线程运行。需要释放订阅时实现 `IDisposable`。插件作为本机代码运行，只安装可信来源的包。
