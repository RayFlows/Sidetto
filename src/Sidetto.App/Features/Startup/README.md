# 子会话启动项

举个例子，您希望某个软件在开机登录主桌面的时候正常启动，但是登录子会话的时候又不希望它再开一遍。在首页选择主桌面账户，打开「启动项」，关掉的就是后面这一次。

主桌面账户和独立账户都提供以下操作：

- **全部打开**：列表里可以开关的应用，下次新建子会话时都按 Windows 的设置启动。
- **全部关闭**：下次新建子会话时跳过列表里可以开关的应用。单独登录 Windows 不受影响。
- **恢复原样**：检查当前账户由 Sidetto 管理的实际启动入口，把启动命令和快捷方式还原。即使列表为空、扫描失败或某一项后来变成了只读，也可以恢复。Windows 中原本禁用的启动项仍保持禁用。

三种操作都会先让您确认，也都不会启动或关闭正在使用的应用。

## 如果用的是独立账户呢？

1. 在主桌面打开安装版 Sidetto，选好独立账户，点「账户设置 → 启动项 → 加载启动项」。保存过这个账户的密码就不用再填。加载成功后，可以开启「打开此页时用已保存的密码自动加载」。想临时换一个密码，可以点「本次手动输入密码」。这个步骤不连接子会话。新账户要等首次登录、Windows 创建个人配置之后才有清单。如果已经连进去了，也可以点助手里的「子会话启动项」，那里不用输入密码。
2. 关掉某一项，下次新建子会话时会跳过它。断开连接再重新连接，原来已经打开的应用还在。单独登录 Windows 时，这些程序照常启动。
3. 要恢复启动项，打开对应的开关，或者点「恢复原样」。主桌面不可用时，在独立账户里运行安装目录下的 `Sidetto.exe --startup-apps` 也可以还原之前的选择。

两个入口都用[个人启动项编辑器](./IndependentStartupTool.cs)的规则。个人 Run、启动文件夹里的快捷方式，以及这个账户自己有权修改的普通登录任务，都可以单独开关。原命令、快捷方式和任务动作备份在该账户的 `%LOCALAPPDATA%\Sidetto\IndependentStartupGate`。

为什么独立账户的清单可能比较短？比如您在主桌面设置了某个应用开机启动，它只写进了主桌面账户的个人 Run，独立账户就没有这一项。两个账户安装的应用包和 Windows 允许看到的计划任务也可能不同。两边都可以在「查看只读项目」里看全机登录项、公共启动文件夹、一次性和策略登记，以及应用包声明的启动项。

主桌面账户还能修改一部分需要管理员权限才能写入的个人任务。独立账户用自己的普通权限操作，只能改本人登录时执行单个本机程序的任务。需要提权、涉及其他账户、有多个动作或触发器的任务只显示状态和原因。任务或应用包有一部分读不到时，独立账户仍会列出能读到的项目，您可以点「立即扫描」重试。

[主桌面页面](./IndependentStartupPage.cs)在点「加载启动项」时让 Windows 用[独立账户的身份](./StartupProfileAccess.cs)打开已有个人配置。两端[核验进程和账户](./StartupProfilePipe.cs)后，主桌面只收到[显示信息和本次清单编号](./StartupProfileCommands.cs)，不接收启动命令或目标路径。每次修改后重新读取。离开此页会关闭通道。

列表在显示某一行时，才用当前清单版本和原始行号读取[图标](./StartupIcon.cs)。由独立账户自己提取图标，主桌面只接收固定为 48 × 48 的像素，重新扫描后旧编号作废。额外只读项不进入个人规则的写入或恢复范围。

自动加载默认关闭，按账户单独设置。开启后，下次点「启动项」就会加载一次。返回上一页、重建页面或已开始手填密码时不会自动验证。保存项读不到或验证失败时关闭自动加载；上次验证还没结束就切走，回来需要手动加载一次。扫描失败时仍可点「恢复原样」。

## 卸载或者删除账户时怎么办？

卸载时会恢复当前 Windows 账户的启动项，包括它在独立账户工具里设置过的规则。一项恢复失败，其余项目仍会继续；处理完错误后可以重试卸载。

其他账户的代理和备份留在它们自己的目录里，不会随安装目录删除。Sidetto 退出后，代理会照常启动原应用。所以不需要逐个登录这些账户才能卸载。要把登记也还原成原来的命令和快捷方式，可以在对应账户里用「运行」打开下面这一行。它会先确认，恢复时不会启动应用。

```text
"%LOCALAPPDATA%\Sidetto\IndependentStartupGate\Sidetto.StartupGate.exe" --restore
```

这个[恢复入口](./StartupGate/PersonalRestore.cs)使用 Windows 自带的 .NET Framework，不依赖已卸载的主程序。只处理当前账户中仍指向该代理的个人入口；应用自己改过的启动项保留原样，原始备份也会留下。[个人登录任务](./StartupGate/PersonalTaskRestore.cs)只还原原来的动作，保留 Windows 的启用状态、触发器和权限。备份缺失或冲突时，失败项目保留在原处，原因写到同目录的 `restore-errors.txt`。

删除独立账户仍只删除 Windows 账户，保留用户文件和启动项备份，不会为了清理启动项而要求重新登录这个账户。

## 具体是怎么关的？

1. **先看这个应用是怎么启动的。** [登记读取器](./StartupRegistrations.Inventory.cs)读取注册表里的启动命令和启动文件夹里的快捷方式，[StartupInventory.ps1](./StartupInventory.ps1) 查登录时触发的计划任务和应用包里声明的启动项。[主桌面账户](./StartupInventory.cs)保留最近一次完整扫描结果。[独立账户](./IndependentStartupInventory.cs)只在当前页面记住任务位置和应用包，切换开关后重新读任务定义。点扫描会重新查一遍。
2. **您关掉某个启动项之后，原来的启动方式怎么处理？** `StartupRegistrations` 会重新读一次这条启动项。如果应用自己改过启动命令，Sidetto 会提示重新扫描。确认还是原来那一条后，才会备份原来的内容，把启动入口换成 `Sidetto.StartupGate.exe`。
3. **下次登录时，Windows 会先运行这个小程序。** [Dispatcher.cs](./StartupGate/Dispatcher.cs) 会向主桌面上的 [StartupSessionBroker.cs](./StartupSessionBroker.cs) 查询这次启动发生在哪个会话。确认在当前子会话里就跳过，主桌面照常运行原来的命令。查不到结果时也会照常运行。
4. **重新打开开关或者卸载 Sidetto 时，把之前的启动方式还原。** 单独还原一项看 `SetAllowed`，卸载时一起还原看 `RestoreAll`。计划任务的原动作怎么恢复可以看 [StartupTaskRules.cs](./StartupTaskRules.cs)。

## 之前在 SideStage 里关掉的启动项呢？

举个例子，您在旧版里关掉了某个应用的子会话启动项。升级后，[StartupRegistrations.Migration.cs](./StartupRegistrations.Migration.cs) 会先找出您原来的启动命令，核对备份，再把登录入口从 `SideStage.StartupGate.exe` 换到 `Sidetto.StartupGate.exe`。这个开关还是关着的。需要管理员权限的计划任务，等您以管理员身份打开 Sidetto 时再处理。

假如这个应用更新时自己改了启动命令，就保留它新写的命令。遇到备份缺失、同名备份内容不同的情况，会保留原来的登记，等下次启动时再试。安装完一次都没打开就卸载，卸载程序也会检查旧版的入口。

## Q&A

1. **Q：我在任务管理器里关掉的启动项，Sidetto 扫出来是什么状态？**\
   **A：** 看 `StartupEntry.WindowsEnabled`。`false` 表示 Windows 里已经禁用，`null` 表示这次没能读到状态。您在 Sidetto 里单独关掉的那一项看 `Blocked`，关闭之后这个值是 `true`。

2. **Q：都已经用管理员权限打开了，怎么还有只读的？**\
   **A：** 比如有的计划任务设置了 `StopExisting`，再次触发的时候 Windows 会先结束原来的任务，再去执行新动作。等我们的启动入口开始运行，前面那一步已经做完了。所以这种任务现在只显示状态。其他情况可以看 `ReadOnlyReason`。

3. **Q：为什么 Sidetto 无法识别子会话时，之前关掉的应用又启动了？**\
   **A：** 只有主桌面确认了会话身份，登录代理才会跳过应用。如果主桌面的 Sidetto 已退出，或者暂时核实不了当前会话，应用会按 Windows 的设置照常启动。之前保存的规则还在。

4. **Q：关掉了应用的启动项，为什么登录子会话时它还是会打开？**\
   **A：** 一个应用可能有多个启动入口。比如个人启动文件夹里有个快捷方式指向 `Startup.cmd`，脚本会依次打开两个应用。要跳过这次启动，需要关掉列表里对应的快捷方式。Sidetto 支持指向本机 `.cmd` 和 `.bat` 文件的个人快捷方式，关闭后会跳过整段脚本。主桌面仍按原快捷方式运行。

5. **Q：我只是想改「全部打开」「全部关闭」的处理呢？**\
   **A：** 按钮和确认共用 [StartupBulkActions.cs](./StartupBulkActions.cs)，批量写入看 [StartupRuleBatch.cs](./StartupRuleBatch.cs)。两种账户和助手共用 [StartupAppList.cs](./StartupAppList.cs)，可修改和可恢复的项排在前面，只读项按需展开。主桌面账户的单项和批量操作共用 [IStartupInventory.ApplyAsync](./StartupInventory.cs)，后台写入并回读后只更新一次缓存。首页的扫描进度看 [ParchmentPreviewForm.StartupInventory.cs](../../UI/MainWindow/ParchmentPreviewForm.StartupInventory.cs)，助手内的清单看 [IndependentStartupEditor.cs](../../UI/Dialogs/IndependentStartupEditor.cs)。

[返回功能目录](../README.md) · [扫描测试](../../../../tests/Sidetto.App.Tests/StartupInventoryTests.cs) · [开关和恢复测试](../../../../tests/Sidetto.App.Tests/StartupRuleTests.cs) · [独立账户恢复测试](../../../../tests/Sidetto.App.Tests/IndependentStartupRestoreTests.cs)
