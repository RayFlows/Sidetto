# 共享工作区

共享工作区是主桌面和子会话里都能访问的工作目录。比如您希望子会话里的 AI 工具处理一个项目，就在主程序的「共享工作区」里选择对应目录，再让 AI 工具打开这个路径。剪贴板仍然负责两个桌面之间的复制粘贴。

[SharedWorkspaceService.cs](./SharedWorkspaceService.cs)协调目录选择、文件迁移、拖拽导入和权限检查。入口在[工作区页面](../../UI/MainWindow/ParchmentPreviewForm.Workspace.cs)。配置保存在公共目录的 `.sidetto` 文件夹中，实际工作目录可以另选。

## 拖进来的项目还在原位置吗？

「导入方式」默认每次询问。您可以选「复制」保留原件，或选「移动」把项目移到工作区。勾选「记住这次选择」后，导入成功才会记住；也可以随时在页面上修改。这个设置只影响当前主桌面用户，不改变其他人的选择，也不改变迁移工作区时的选项。

从资源管理器向管理员窗口拖入时，Sidetto 会在操作前列出来源和目标，请核对后确认。如果拖不进来，可以点「选择文件」或「选择文件夹」，这几个[导入入口](../../UI/Workspace/WorkspaceImportControls.cs)共用同一套设置和文件检查。

## 哪些操作会改权限？

打开页面、刷新状态、创建账户都只检查访问权限。缺少权限时，点「授予访问权限」，窗口会列出目录和账户，并说明允许读取、新建、修改和删除文件，继承这些权限的子目录也会受到影响。只有确认后才写入。独立账户单独登录 Windows 时同样能使用这些权限。

[WorkspaceAccessService.cs](./WorkspaceAccessService.cs)在写入前重新核对账户和缺少的权限，只处理确认时列出的范围。账户变化或授权范围扩大后，需要重新确认。程序不会自动修改上级目录，也不会给整个磁盘或配置目录授权。

## 文件迁移失败了怎么办？

[WorkspaceTransfer.cs](./WorkspaceTransfer.cs)记录本次操作，处理文件冲突、占用、取消和失败回滚。[预检](./WorkspaceTransferPlanning.cs)会把同一批导入的来源放在一起比较。[重名规则](./WorkspaceConflict.cs)区分来源互相重名和目标已有文件：前者可以跳过或自动重命名，不能覆盖。已确认的目标后来有变化，需要重新选择。目标和源目录不能互相包含。选择保留原文件时使用复制，移动失败时根据记录恢复已移动的文件。仍有文件没能恢复时，界面会给出残留路径。

如果在迁移过程中关掉了应用，下次打开工作区时，[WorkspaceRecovery.cs](./WorkspaceRecovery.cs) 会核对记录里的事务编号、两边的路径和文件内容。配置还没切换就尝试回滚，已经切换就检查能否清理。遇到编辑过的副本、陌生文件或无法核对的记录，会留下备份和记录，原因见活动日志。管理员操作的记录保存在公共配置区。旧开发版用普通权限导入时留在 `%LOCALAPPDATA%\Sidetto\WorkspaceTransactions` 的记录需要单独核对，管理员进程不会执行这些记录。

开发验证见 [WorkspaceTransferTests](../../../../tests/Sidetto.App.Tests/WorkspaceTransferTests.cs)、[中断恢复测试](../../../../tests/Sidetto.App.Tests/WorkspaceRecoveryTests.cs)、[WorkspaceAccessTests](../../../../tests/Sidetto.App.Tests/WorkspaceAccessTests.cs)和[工作区窗口测试](../../../../tests/Sidetto.App.Tests/WorkspaceLayoutTests.cs)。这些测试使用临时目录、模拟账户和离屏窗口，真实跨账户访问仍需单独验收。

[返回功能目录](../README.md)
