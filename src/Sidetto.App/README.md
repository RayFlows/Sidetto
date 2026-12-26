# Sidetto.App

我们平时打开的 Sidetto 就是这个项目。想改窗口长什么样子，可以看 [UI](./UI/README.md)。想改某个按钮点了之后具体做什么，可以看 [Features](./Features/README.md)。

## 从打开 Sidetto 到连进子会话，中间发生了什么？

1. [Program.cs](./Program.cs) 先读一下您有没有开「启动时请求管理员权限」，再打开主窗口。我们平时看到的这个窗口叫 [ParchmentPreviewForm](./UI/MainWindow/ParchmentPreviewForm.cs)。
2. [首页](./UI/MainWindow/ParchmentPreviewForm.AccountHome.cs)左上角是「环境检查」，点开可以看每一项的结果。首次使用默认选择主桌面账户。想用另一个 Windows 账户，在「登录账户」下点「添加独立账户」。每个主桌面账户可登记一个管理员、一个标准用户，按本机实际组成员核对名额。
3. 选中账户后，在「账户设置 → 登录与账户」里管理该账户的[登录凭据](./Features/Accounts/AccountVault.cs)。独立账户的域固定为本机，主桌面账户保留域选项。创建时可关闭「记住登录密码」，以后连接时再输入。「保存凭据」保留主桌面账户的旧目标，独立账户按 SID 单独保存。「仅本次连接」只用新输入的密码，不覆盖已保存的凭据。切换账户时清空本页输入。
4. 点桌面图片发起连接。[独立预览窗口](./UI/MainWindow/PreviewHostWindow.cs)用 [Sidetto.Windows](../Sidetto.Windows/README.md) 的 RDP 控件显示登录界面或子会话桌面。登录成功后，关掉预览窗口仍保留连接，点首页的桌面图片就能再次进入。窗口切换逻辑见 [HomeSession.cs](./UI/MainWindow/ParchmentPreviewForm.HomeSession.cs)。
5. 断开连接后，[账户模型](./Features/Accounts/SessionAccounts.cs)会核对原会话的身份，「重新连接」仍然回到原账户。要换账户，请先保存工作，再从该账户的桌面页点「注销子会话」并确认。

## 独立账户有哪些边界？

[创建和变更类型](./Features/Accounts/AccountEditor.cs)都需要确认，且要求以主桌面原账户通过 Windows UAC 运行 Sidetto。[Windows 本机操作](./Features/Accounts/WindowsLocalAccounts.cs)只给本次创建并登记的 SID 设置组，不接管同名用户，不改远程桌面用户组或登录策略。普通用户第一次登录成功，不代表重连后能解锁；遇到 `0xC000015B` 时请管理员核对远程桌面登录策略。

「登录凭据」里的「删除已保存的凭据」只清除密码。要更改类型或删除独立账户，请在同一页下方找到「[账户管理](./UI/MainWindow/ParchmentPreviewForm.HomeOptions.cs)」。「删除独立账户」需要主桌面原账户的管理员权限和单独确认。先保存工作并注销子会话，断开连接仍会保留会话。删除前请备份重要文件，特别是加密文件。Sidetto 保留用户文件夹，同名新账户的 Windows 身份会不同。删除成功后清除该账户的凭据、切回主桌面账户，空出对应的类型名额。

独立账户暂不使用助手、游戏鼠标、启动项管理、远控恢复和剪贴板共享。画面与声音按账户保存，静音作用于本窗口，切回原账户会恢复它的选择。通用默认值、账户配置与升级兼容见[设置说明](./Settings/README.md)。内存和离屏用例见 [SessionAccountsTests](../../tests/Sidetto.App.Tests/SessionAccountsTests.cs)、[AccountLayoutTests](../../tests/Sidetto.App.Tests/AccountLayoutTests.cs) 和 [AccountPreferencesBindingTests](../../tests/Sidetto.App.Tests/AccountPreferencesBindingTests.cs)。

## 已经打开了 Sidetto，再点一次快捷方式呢？

同一个账户在同一个 Windows 会话里打开同一份 Sidetto，[DesktopInstance.cs](./Features/Startup/DesktopInstance.cs) 会把原来的主窗口叫回来。假如您已经把预览窗口最小化了，点首页的桌面图片就能回到刚才的画面。安装版和您从源码跑起来的 Sidetto 放在不同目录里，可以同时打开。

开了「启动时请求管理员权限」的话，您可能会在任务管理器里短暂看到两个 `Sidetto.exe`。等管理员窗口接手，[普通权限的启动器](./Features/Startup/StartupElevation.cs)就会退出。

连进子会话后，任务管理器里还有一个 `Sidetto.Assistant.exe`，这个就是[子会话助手](../Sidetto.Assistant/Program.cs)。主窗口通过 [AssistantLink.cs](./Features/Assistant/AssistantLink.cs) 把当前的连接状态发给助手。关掉主程序，助手也会跟着退出。源码运行时先编译一次 `Sidetto.slnx`，两个入口就都在主程序的输出目录里了。

（PS：如果您看到的是 `Sidetto.StartupGate.exe`，这个是[子会话启动项](./Features/Startup/README.md)用的。遇到计划任务时，它会等任务启动的程序退出，再把退出码交给 Windows。）

## 配置和图片放在哪里？

1. **用户的设置。** [Settings](./Settings/README.md) 里可以看到分辨率、静音、快捷键、窗口大小和更新偏好分别存在哪里。
2. **应用的素材。** 侧栏的齿轮、首页内框、字体和下载源图标在 [Artwork](./Artwork/) 里面。窗口左上角和安装包用的图标在 [assets/branding](../../assets/branding/)。换了文件名的话记得看一下[项目文件](./Sidetto.App.csproj)里对应的路径。

（PS：您可能还会看到一个 [ClassicPreviewForm.cs](./UI/MainWindow/ClassicPreviewForm.cs)。这是用 `--classic` 打开的旧版窗口。两个窗口共用了一部分设置，窗口大小是分开记的。）

[返回源码目录](../README.md) · [怎么加功能](../../docs/architecture.md) · [窗口测试](../../tests/Sidetto.App.FrameCheck/README.md)
