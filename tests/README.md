# 改完之后怎么测？

先在仓库根目录运行下面两条命令。提交到 `develop` 和 `main` 的 PR 也会在 Windows 上[跑一遍这两条命令](../.github/workflows/windows-pr-check.yml)。

```powershell
dotnet build Sidetto.slnx -c Release
dotnet test --solution Sidetto.slnx -c Release --no-build
```

改了界面上的文字，可以在同一台电脑上把英文和中文各测一次。下面的选项只对这次测试生效，您自己用的 Sidetto 还是原来的语言。

```powershell
dotnet test --solution Sidetto.slnx -c Release --no-build -e SIDETTO_TEST_LANGUAGE=en-US
dotnet test --solution Sidetto.slnx -c Release --no-build -e SIDETTO_TEST_LANGUAGE=zh-CN
```

如果正在用这台电脑办公，编译好 Release 后可以先在 PowerShell 里运行 `& ./tests/Test-Beta2Offline.ps1`。它会用中文和英文各跑一遍[离屏用例](./Test-Beta2Offline.ps1)。比如切换登录账户、模拟登录失败、读回本机 RDP 控件的设置、用临时目录中断和恢复工作区迁移。只想测其中一组，可以加上 `-Suite App -Language zh-CN`。

这组用例不展示窗口、不发起登录。真实窗口、全局快捷键注册、Windows 凭据库、访问权限和启动任务等用例另测。脚本按测试类或方法选择用例，往已有类里加测试时，请先核对它能否在后台运行。

要检查首页和连接窗口拖动时的重画、侧栏和四角位置，可以单独运行 `dotnet test --project tests/Sidetto.App.Tests/Sidetto.App.Tests.csproj -c Release --no-build --filter "TestCategory=OffscreenWindow"`。这些用例在所有显示器之外显示测试窗口，不激活窗口，也不连接子会话。新增同类测试时记得标上 `[TestCategory("OffscreenWindow")]`。

## 怎么测出站远程桌面？

运行 `dotnet test --solution Sidetto.slnx -c Release --no-build --filter "FullyQualifiedName~RemoteRdp"`。离屏用例会核对真实 ActiveX 的目标、端口、安全和输入属性，通过模拟窗口验证登录、断开、超时和重连，不会发起网络登录。

有可用的第二台 Windows 电脑时，按[操作说明](../docs/remote-desktop.md#连接另一台-windows-电脑)做以下检查。

1. 保持本机子会话运行，用获准的测试账户连接远程电脑，确认窗口中显示的是远程桌面。切页、最小化、恢复窗口和重新连接各试一次。
2. 在两端分别复制无敏感信息的文本，开关剪贴板并重连后各测两个方向。有受限测试主机时再检查禁用重定向的提示。相对鼠标也要在支持相对输入的应用里分别测开和关。
3. 分别用「断开连接」和窗口的 × 结束远程连接。确认远程密码已清除，本机预览仍能操作，也没有注销或触发恢复操作。
4. 在受控环境下分别核对不可达端口、凭据拒绝、NLA 协商失败和证书警告。记录提示和代码，避免在截图或日志中包含真实凭据。

## 我的测试写在哪里？

1. **改了子会话库。** [Sidetto.Core.Tests](./Sidetto.Core.Tests/) 里同时有 `Sidetto.Core` 和 `Sidetto.Windows` 的测试。比如自适应缩放算出来的画面大小对不对，见 [PreviewViewportTests.cs](./Sidetto.Core.Tests/RemoteDesktop/PreviewViewportTests.cs)。
2. **改了 Sidetto 自己的功能。** 看 [Sidetto.App.Tests](./Sidetto.App.Tests/)。比如改过一次快捷键，之前那组按键的消息晚了一点才到，会不会又把侧栏打开？这个例子在 [PreviewInputLifecycleTests.cs](./Sidetto.App.Tests/PreviewInputLifecycleTests.cs) 里。
3. **改了界面，想实际点一下看看。** [Sidetto.App.FrameCheck](./Sidetto.App.FrameCheck/README.md) 会把窗口打开，检查文字有没有被挡住、鼠标能不能点到、拖动之后画面有没有问题。这部分需要您单独运行。
4. **改了安装包或者更新器。** [UpdaterFixture](./UpdaterFixture/) 是专门用来测更新的小程序。具体怎么用它来测升级、取消和重启，见[打包和安装测试](../packaging/windows/README.md)。

## Q&A

**Q：怎么有几项跳过了？**\
**A：** [ProcessTransportTests.cs](./Sidetto.Core.Tests/Processes/ProcessTransportTests.cs) 里有两项会在本机创建临时计划任务。您想一起测的话，在已解锁的 Windows 桌面上新开一个 PowerShell 窗口，编译完之后在仓库根目录运行：

```powershell
$env:SIDETTO_TEST_TRANSPORT = '1'
dotnet test --solution Sidetto.slnx -c Release --no-build
```

关掉这个 PowerShell 窗口后，下次打开就不用专门去关这个选项了。

**Q：我想测的其实是在子会话里打开应用，断开再连回来，原来那个应用还在不在。**\
**A：** [ChildSessionCheck](../tools/README.md) 里正好有这个例子。它会用到真实的子会话，建议在专门用来测试的电脑上跑。

[返回源码目录](../src/README.md) · [怎么交 PR](../CONTRIBUTING.md)
