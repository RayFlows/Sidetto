# 我想改一下界面，具体改哪里？

1. **改账户首页。** [首页](./MainWindow/ParchmentPreviewForm.AccountHome.cs)固定为 1100 × 740 逻辑像素，放不下时按工作区收小。侧栏的「登录账户」可以收起，「工具」下的[远程桌面](../Features/RemoteRdp/RemoteRdpPage.cs)、共享工作区和活动日志始终可见。[环境检查](./MainWindow/ParchmentPreviewForm.Environment.cs)的图标和文字始终跟随检查结果。[桌面卡片](./Controls/SessionTile.cs)按账户保留[壁纸](../Features/Preview/SessionWallpaper.cs)，重开时凭已连接标记重新读该账户的 Windows 主题缓存。连接时，[HomeSession.cs](./MainWindow/ParchmentPreviewForm.HomeSession.cs) 显示[可缩放的独立预览窗口](./MainWindow/PreviewHostWindow.cs)，原生控件从准备到断开都在这个窗口里。点 × 后由[关闭选择框](./Dialogs/SessionWindowDialog.cs)询问隐藏、断开连接或注销。隐藏后从首页再次进入。
2. **改账户设置、通用设置或预览窗口的抽屉。** 先看 [HomeOptions.cs](./MainWindow/ParchmentPreviewForm.HomeOptions.cs)。`BuildHomeOptions` 排列连接设置、登录与账户、启动项和助手。`BuildLiveOptions` 排列抽屉。两个窗口各自持有控件，共用[画面和输入设置](./MainWindow/ParchmentPreviewForm.Display.cs)的定义、校验和保存逻辑。`BuildGeneralSettings` 把使用偏好、快捷键、首页装扮与设置按钮样式、账户默认设置和更新排在同一页。`HomeDefaultsEditor` 单独编辑[默认值](../Settings/README.md)，已有账户保留各自的选择。
3. **改开关、下拉框或者提示气泡。** [Controls](./Controls/) 里有现成的[设置行和开关](./Controls/SettingsList.cs)、[下拉框和说明文字](./Controls/PaperSettingsFields.cs)、[带圈的 i 和权限提示](./Controls/PaperInfoButton.cs)。比如想把几个权限提示的样式一起改掉，在 `PaperInfoButton` 里改一次就行。
4. **改弹窗。** 通用的确认框和提示框在 [PaperDialog.cs](./Dialogs/PaperDialog.cs)。登录提醒和更新窗口有各自的内容，分别在 [Credentials](../Features/Credentials/) 和 [Updates](../Features/Updates/README.md)。
5. **改字体和窗口外面那圈铜框。** [Theme](./Theme/) 里有[字体](./Theme/TheatreTypography.cs)、[边框](./Theme/BronzeWindowFrame.cs)和[四个圆角](./Theme/BronzeCornerEdges.cs)。拖动时才出现的问题，可以接着看 [Frame.cs](./MainWindow/ParchmentPreviewForm.Frame.cs) 和 [BorderDrag.cs](./MainWindow/ParchmentPreviewForm.BorderDrag.cs)。

## 「首页装扮」在哪里切换？

在「通用设置 → 首页装扮」里点选「默认」或「羊皮纸」，切换后立即生效。`BuildAppearanceOptions` 将[首页装扮](./Controls/HomeThemeOption.cs)和[设置按钮样式](./Controls/SettingsStyleOption.cs)并排显示，两组各自记住选择。装扮对同一主桌面用户的所有账户生效。连接窗口和助手保留原来的样式。

[首页容器](./MainWindow/ParchmentPreviewForm.AccountHome.cs)负责切换整页装扮。[ParchmentArtwork](./Theme/ParchmentArtwork.cs) 从[内嵌素材](../Artwork/Parchment/)加载纸张、皮纹、织纹和图标，使用与默认首页一致的铜框内沿裁切。导航图集分两列，左列放普通状态，右列放选中状态；图标顺序见 `PaintIcon`。切回默认时释放这套资源。

## 滚动条在哪里改？

活动日志、长公告和较长的错误信息都用 [PaperTextFrame](./Controls/PaperTextFrame.cs) 和 [PaperTextView](./Controls/PaperTextView.cs)，用户可以直接选中、复制正文。设置页和更新说明里还有按钮和其他控件，这类页面用 [PaperScrollPage](./Controls/PaperScrollPage.cs)。两者共用这个文件里的 `PaperScrollThumb`，滑块的宽度、颜色和圆角在这里改一次就行。

## 怎么这么多文件都叫 ParchmentPreviewForm？

举个例子，您打开 [ParchmentPreviewForm.Hotkey.cs](./MainWindow/ParchmentPreviewForm.Hotkey.cs)，会发现里面写的是 `partial class ParchmentPreviewForm`，打开 [ParchmentPreviewForm.cs](./MainWindow/ParchmentPreviewForm.cs) 也是一样的。

这里的 `partial` 就是把同一个类分到几个文件里写。编译完之后还是同一个窗口，所以在前一个文件里写的 `AddSettingsHotkey`，后一个文件里的 `BuildSettingsDrawer` 可以直接调用。

例如 [Login.cs](./MainWindow/ParchmentPreviewForm.Login.cs) 负责输入和错误提示，取哪份凭据由 [ConnectionLogin](../Features/Credentials/ConnectionLogin.cs) 决定。[Presentation.cs](./MainWindow/ParchmentPreviewForm.Presentation.cs) 显示标题、按钮和重连状态；[SessionWindowPresenter](../Features/Connection/SessionWindowPresenter.cs) 独立判断隐藏、再次进入和解锁时要不要显示画面。连接和归属核验都在 [ConnectionCoordinator](../Features/Connection/ConnectionCoordinator.cs)，可以直接用模拟事件测试。

我们把这些窗口文件都放在 [MainWindow](./MainWindow/) 里面了。比如您选中主桌面账户，点「账户设置 → 助手」，[RemoteSettings.cs](./MainWindow/ParchmentPreviewForm.RemoteSettings.cs) 会按顺序放上 [Windows 远程桌面](./MainWindow/ParchmentPreviewForm.Recovery.cs)、[UU 远程](./MainWindow/ParchmentPreviewForm.RemoteControl.cs)和 [ToDesk](./MainWindow/ParchmentPreviewForm.ToDesk.cs) 的开关，再显示向日葵的连接说明。独立账户不提供远控恢复。每一项的用法可以看[这里](../../../docs/remote-desktop.md)。

Windows 远程桌面的[图标](./Controls/RemoteAppIcon.cs)取自系统，UU 远程、ToDesk 和向日葵的图标放在 [RemoteApps](../Artwork/RemoteApps/) 里。标题右边的「已安装」和「未安装」由 [RemoteAppInstallations.cs](../Features/RemoteControl/RemoteAppInstallations.cs) 根据本机的安装记录和程序文件判断。启动 Sidetto 和打开这一页时都会检查一次。

（PS：改排版的话建议把窗口缩到最小再看一下，尤其是开着侧栏、Windows 字号调大之后。之前就遇到过首页显示正常，右边的设置已经挤成省略号的情况。）

[返回桌面应用](../README.md) · [怎么跑窗口测试](../../../tests/Sidetto.App.FrameCheck/README.md)
