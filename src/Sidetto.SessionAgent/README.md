# Sidetto.SessionAgent

我们在主桌面上点一下某个应用，它一般就开在主桌面。那如果想让它直接开在子会话里呢？

Sidetto 会先在指定的子会话里运行 `Sidetto.SessionAgent.exe`，再由它打开这个应用。这样您在主桌面就可以知道，刚刚打开的程序在哪个会话里，进程号是多少。

## 具体是怎么做的？

1. 主桌面这边，[WindowsChildSessionProcessLauncher](../Sidetto.Windows/Processes/WindowsChildSessionProcessLauncher.cs) 会先检查目标子会话的状态，再通过 [Windows 任务计划程序](../Sidetto.Windows/Processes/WindowsTaskSchedulerChildSessionProcessStarter.cs) 启动代理。
2. 子会话这边，[Program.cs](./Program.cs) 会核对自己所在的会话编号，打开应用，把进程号和会话编号一起发回来。两边传递的信息写在 [SessionAgentProtocol.cs](../Sidetto.Core/Processes/SessionAgentProtocol.cs) 里。
3. 主桌面确认接手以后，就可以通过 [WindowsManagedChildProcess](../Sidetto.Windows/Processes/WindowsManagedChildProcess.cs) 查询刚刚打开的程序了。如果程序已经打开，主桌面那边一直没确认，代理会结束本次启动的程序。

除了打开应用，子会话里的[快捷键](./ChildShortcutWindow.cs)和[输入检查](./DesktopInputProbe.cs)也在这里处理。

独立账户的快捷键和游戏鼠标都使用这份代理，分别以这个账户的普通权限运行。代理会核对[子会话判定](../Sidetto.App/Features/Accounts/ChildSessionProof.cs)和输入请求是否来自同一个主程序。快捷键模式只注册设置、观看、游戏鼠标的组合键，鼠标模式只传位移和指针状态。两种模式不能混用，也不接受启动应用、截图或输入检查。撤销订阅、关闭开关、断开连接或退出主程序时，对应管道关闭，代理随之退出。

## Q&A

**Q：我自己引用了库，发布的时候需要带上这个 exe 吗？**\
**A：** 用到了上面这些功能就需要。平时直接编译 [Sidetto.Windows](../Sidetto.Windows/Sidetto.Windows.csproj) 会一起编译代理。我们自己[打安装包](../../packaging/windows/README.md)的时候会单独发布一份代理，放到 `Sidetto.exe` 旁边。

[返回源码目录](../README.md) · [进程相关测试](../../tests/Sidetto.Core.Tests/Processes/)
