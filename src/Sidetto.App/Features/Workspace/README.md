# 共享工作区

共享工作区是主桌面和子会话里都能访问的工作目录。比如您希望子会话里的 AI 工具处理一个项目，就在主程序的「共享工作区」里选择对应目录，再让 AI 工具打开这个路径。剪贴板仍然负责两个桌面之间的复制粘贴。

[SharedWorkspaceService.cs](./SharedWorkspaceService.cs)协调目录选择、文件迁移、拖拽导入和权限检查。入口在[工作区页面](../../UI/MainWindow/ParchmentPreviewForm.Workspace.cs)。配置保存在公共目录的 `.sidetto` 文件夹中，实际工作目录可以另选。

## 哪些操作会改权限？

打开页面、刷新状态、创建账户都只检查访问权限。缺少权限时，点「授予访问权限」，窗口会列出目录和账户，并说明允许读取、新建、修改和删除文件，继承这些权限的子目录也会受到影响。只有确认后才写入。独立账户单独登录 Windows 时同样能使用这些权限。

[WorkspaceAccessService.cs](./WorkspaceAccessService.cs)在写入前重新核对账户和缺少的权限，只处理确认时列出的范围。账户变化或授权范围扩大后，需要重新确认。程序不会自动修改上级目录，也不会给整个磁盘或配置目录授权。

## 文件迁移失败了怎么办？

[WorkspaceTransfer.cs](./WorkspaceTransfer.cs)记录本次操作，处理文件冲突、占用、取消和失败回滚。目标和源目录不能互相包含。选择保留原文件时使用复制，移动失败时根据记录恢复已移动的文件。仍有文件没能恢复时，界面会给出残留路径。

开发验证见 [WorkspaceTransferTests](../../../../tests/Sidetto.App.Tests/WorkspaceTransferTests.cs)、[WorkspaceAccessTests](../../../../tests/Sidetto.App.Tests/WorkspaceAccessTests.cs)和[工作区窗口测试](../../../../tests/Sidetto.App.Tests/WorkspaceLayoutTests.cs)。这些测试使用临时目录、模拟账户和离屏窗口，真实跨账户访问仍需单独验收。

[返回功能目录](../README.md)
