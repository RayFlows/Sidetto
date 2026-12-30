# Sidetto 的设置存在哪儿？

在「通用设置 → 语言 / Language」里选好语言，可以点「立即重启」或「稍后」。立即重启会断开连接，保留子会话。重新打开 Sidetto 后，点「重新连接」就能回到原来的子会话。选「稍后」的话，当前连接会保留，下次打开 Sidetto 时再切换语言。

主窗口、子会话助手和独立修复工具共用 [DisplayLanguage.cs](../../Shared/DisplayLanguage.cs)。`DisplayLanguage` 的三个取值是 `system`、`zh-CN` 和 `en-US`。新用户首次打开时沿用安装向导的语言，直接运行源码时默认跟随 Windows。已有旧版设置的用户沿用中文。选过语言后，更新、修复和重装都会保留这个选择。

如果您把窗口拉大，改了分辨率，又把子会话静音了，关掉 Sidetto 再打开，这几个设置还会保留。它们都存在当前 Windows 账户的注册表里，位置是 `HKEY_CURRENT_USER\Software\Sidetto`。

画面、声音、共享剪贴板和游戏鼠标现在分别记在每个登录账户下。切换账户时会恢复那个账户的选择，有子会话保留时则读取原账户。新账户会复制创建时的通用默认值，后来修改默认值，已有账户保留各自的设置。默认窗口和 `--classic` 旧窗口使用同一份主桌面账户设置。

从 SideStage 升级过来的话，第一次打开主窗口时，[UserDataMigration.cs](./UserDataMigration.cs) 会把原来存在 `HKEY_CURRENT_USER\Software\SideStage` 的设置逐项搬过来。假如两个位置都存了窗口大小，且大小不同，就用 Sidetto 里存的那一份，原来那份也会保留。

## 具体是哪一项？

1. **画面、声音和输入。** [AccountPreviewPreferences.cs](./AccountPreviewPreferences.cs) 在 `AccountPreviewPreferences` 值中记录通用默认值，以及按 SID 区分的连接设置。[ConnectionProfile.cs](./ConnectionProfile.cs) 包含分辨率、缩放、宽高比、静音、共享剪贴板、游戏鼠标和自定义尺寸历史。比如先填了 1728 × 972，后来又切到 1080p，下次打开还是 1080p，选回「自定义」就能看到上次填的 1728 × 972。首次升级时从旧配置复制已有账户的选择，保留旧值。已有独立账户的剪贴板和游戏鼠标沿用各自的旧选择，没有记录时保持关闭。
2. **窗口大小。** [WindowSizeMemory.cs](./WindowSizeMemory.cs) 负责记住窗口大小，独立连接窗口用 `SessionWindowSize`，旧版窗口用 `ClassicWindowSize`。

   「关闭连接窗口时」使用独立的 `SessionWindowClose` 值，所有子会话账户共用。默认每次询问，未勾选「记住这次选择」时只执行当次操作。保存后可在通用设置改回「每次询问」。退出首页仍单独确认。
3. **远程断开后接回主桌面。** [RecoveryPreferences.cs](./RecoveryPreferences.cs) 记录您上次选了什么。这次打开应用有没有管理员权限，由[主窗口](../UI/MainWindow/ParchmentPreviewForm.Recovery.cs)另外检查。
4. **检查更新。** [UpdatePreferences.cs](./UpdatePreferences.cs) 分别记录启动时检查更新、接收测试版、跳过的版本和下载来源。比如您选了 GitHub，这次下载时网络中断，Sidetto 自动换到 CNB 继续下载。下次打开更新窗口，依然会选中 GitHub。
5. **窗口快捷键。** 首页只处理打开设置的组合。预览与其设置侧栏在前台时处理三组按键，切到其他程序时不占用主桌面的按键。 `OpenSettingsHotkey`、`WatchModeHotkey` 和 `GameMouseHotkey` 分别对应高级设置、观看模式和游戏鼠标。升级时优先沿用您保存的组合。比如旧版已经用 `Ctrl + Alt + W` 打开高级设置，升级后仍然可以用它打开设置，观看模式的快捷键会显示「未设置」。
6. **UU 远程。** [RemoteControlPreferences.cs](./RemoteControlPreferences.cs) 用 `UuMainDesktop` 记录两个开关。`0` 是关闭，`1` 是运行期间先询问，`2` 是运行期间自动恢复。关闭「保持 UU 远程连接主桌面」后再打开，运行期间会先询问。
7. **ToDesk。** [ToDeskPreferences](./RemoteControlPreferences.cs) 单独用 `ToDeskMainDesktop` 保存「运行期间自动恢复（实验版）」。默认关闭，确认开启后写入 `1`。这个开关和 UU 的两个开关互相独立，都只在主桌面账户下使用。
8. **项目公告。** 点「我知道了」后，[UpdatePreferences.cs](./UpdatePreferences.cs) 会把这条公告的发布时间记在 `AcknowledgedProjectNotice` 里。点右上角关闭或按 Esc，下次打开应用时还能看到这条公告。公告过期后就不会再提醒您了。
9. **子会话助手。** 主桌面账户沿用 [AssistantPreferences.cs](./AssistantPreferences.cs) 记录连接时要不要打开助手、允不允许在助手里恢复主桌面控制。独立账户用 `ConnectionProfile.AutomaticAssistant` 按 SID 单独保存自动打开的选择，默认开启，不共享主桌面的远控授权。
10. **首页装扮。** 在「通用设置 → 首页装扮」里选择「羊皮纸」或切回「默认」，首页会立即换装。当前 Windows 用户的选择由 [PreviewPreferences.cs](./PreviewPreferences.cs) 记在 `HomeTheme`，切换登录账户时沿用。首次打开和从旧版升级时保留默认外观。

设置按钮样式、快捷键和观看时的「不再提示」由 [PreviewPreferences.cs](./PreviewPreferences.cs) 记录。观看还是操作只取决于[本次选择](../Features/Connection/SessionConnection.cs)，同一次连接自动恢复时保留。主窗口必须以当前账户的管理员权限运行，旧版关闭启动授权或忽略普通权限提醒的设置不再生效。

## 新页面怎样接这些设置？

主窗口先调用 `Initialize(desktopSid, registeredSids)`，一次性接收升级前已登记的账户。账户页通过 `ForAccount(sid)` 取得编辑对象，通用设置页通过 `EditDefaults()` 取得默认值的编辑对象。它们使用相同的保存方法，每次只合并本窗口改过的字段，所以一个窗口改分辨率时，另一个窗口改静音也能保留。

新账户创建成功后立即调用 `ForAccount(created.Sid)`，复制那一刻的默认值。用户明确选择恢复时，可以调用 `RestoreDefaults(sid)`，成功后重新读取账户设置并回填控件。连接期间仍沿用现有的分辨率限制，调用方不能借恢复操作改变已连接的远端尺寸。`RemoveAccount(sid)` 只清理已经删除身份的连接偏好，同名新账户会拥有不同 SID。

「通用设置 → 账户默认设置」和账户页的恢复操作都在 [HomeOptions.cs](../UI/MainWindow/ParchmentPreviewForm.HomeOptions.cs)。切换账户时由[账户设置绑定](../UI/MainWindow/ParchmentPreviewForm.AccountPreferences.cs)回填两个窗口。文档末尾的自动测试都使用随机注册表键。

## 从「装饰」返回时，页面位置也会存到注册表里吗？

滚动位置只在[当前窗口](../UI/MainWindow/ParchmentPreviewForm.Settings.cs)里保留。返回高级设置、收起再展开侧栏，或者在内外侧栏之间切换，都能接着看原来的位置。如果在子页里缩小了窗口，返回时会让刚才的入口留在可见区域。关闭窗口后，这些位置就清空了。

## 那登录凭据和启动项呢？

Windows 账户密码保存在本机的 [Windows 凭据管理器](../../Sidetto.Windows/Platform/Windows/WindowsChildSessionCredentialStore.cs)。注册表里的 `CredentialConnectionGuide` 只记录[下次点连接时还要不要提醒您配置凭据](../Features/Credentials/CredentialConnectionGuide.cs)。

主桌面账户的扫描结果和「启动时自动扫描」存在 `%LOCALAPPDATA%\Sidetto\StartupInventory`。升级后会保留您选的开关。第一次打开启动项页面时，如果只有旧版的扫描结果，就重新扫一遍。

独立账户的「打开此页时用已保存的密码自动加载」存在 `ConnectionProfile.LoadStartupOnOpen`，按 SID 单独保存，默认关闭，也不会从通用设置继承。开启后，只有用户点「启动项」时才用这个账户已保存的密码加载清单。启动 Sidetto、切换账户或返回上一页都不会触发。如何恢复原来的启动命令，见[子会话启动项](../Features/Startup/README.md)。

（PS：如果您准备加一个选项，可以参考 [AccountPreviewPreferencesTests.cs](../../../tests/Sidetto.App.Tests/AccountPreviewPreferencesTests.cs)、[离屏账户切换测试](../../../tests/Sidetto.App.Tests/AccountPreferencesBindingTests.cs)和 [PreviewPreferencesTests.cs](../../../tests/Sidetto.App.Tests/PreviewPreferencesTests.cs)。测试时传入单独的注册表路径，这样自己平时用的配置就不会被改掉了。）

[返回桌面应用](../README.md) · [功能目录](../Features/README.md)
