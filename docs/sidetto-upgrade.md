# 从 SideStage 升级到 Sidetto

这份记录留给后续维护安装包和更新器的人。准备改仓库名或安装包名时，可以先看下面的旧版测试结果。`v0.3.0` 正式版开始支持[在线兼容规则](../packaging/feed/README.md#有些用户需要先升一个过渡版本怎么办)，之前发布的版本仍按各自原来的方式检查更新。

## 为什么两个旧仓库都留到 v0.3.0？

2026 年 12 月 19 日，我们在 GitHub 重新建了 [RayFlows/SideStage](https://github.com/RayFlows/SideStage)，保留原来的 23 个标签、22 个发行版和 65 个附件。[旧 CNB](https://cnb.cool/fouramstage/SideStage) 上还有一版 `v0.2.0-beta.4`，共 23 个发行版、68 个附件。两个仓库的最后一个正式版都是 `v0.3.0`。

假如您用的是 `v0.3.0-beta.5`，旧 CNB 查到了 `v0.3.0`，GitHub 原地址却跳到了已经发布 `v0.3.1` 的 Sidetto，两个来源的最新版对不上，应用就会显示「未发现可用的新版本」。两个旧仓库都保留到 `v0.3.0` 后，这个版本就能正常显示了。假如之前点了「跳过此版本」，可以手动点击「立即检查更新」。

装好 `v0.3.0` 再检查更新时，应用会先看签名清单。假如清单暂时打不开，旧仓库里也没有更新的版本，应用就会继续查 [GitHub](https://github.com/RayFlows/Sidetto) 和 [CNB](https://cnb.cool/fouramstage/Sidetto) 上的 Sidetto。我们用 23 个标签里的更新代码做了 160 组离线检查，模拟两个旧仓库都保留到 `v0.3.0` 时，过渡版从两个新地址找到了 `Sidetto-0.3.1-Setup-x64.exe`。

重建仓库后又跑了下面的 18 次线上检查。用 `v0.2.1` 的下载代码分别从两个旧仓库下载了 `SideStage-0.3.0-Setup-x64.exe`，两份安装包都通过了签名和 SHA-256 校验。原来的 Issue 和 PR 可以到 Sidetto 查看。以前克隆过 SideStage 的用户可以运行 `git remote set-url origin https://github.com/RayFlows/Sidetto.git` 更新仓库地址。

## 已经叫 Sidetto 了，为什么 v0.3.0 的安装包还叫 SideStage？

假如您装了 `v0.3.0-beta.2`，又关掉了「接受测试版更新推送」，现在能检查到哪个版本？

这个版本的更新器只认 `SideStage-版本号-Setup-x64.exe`。如果直接发布 `Sidetto-0.3.0-Setup-x64.exe`，它会跳过这个安装包。旧的正式版 `v0.2.2` 比您正在用的测试版还低，`v0.3.0-beta.5` 又在您关掉的测试版推送里，最后看到的就是「未发现可用的新版本」。

从 `v0.3.0-beta.6` 开始，窗口、安装向导和快捷方式都叫 Sidetto。`v0.3.0` 正式版的安装包和程序文件也沿用了 SideStage 的名字。这样关掉测试版推送的用户也可以直接更新到正式版。

## GitHub 改名之后，旧版还能更新吗？

2026 年 12 月 19 日，GitHub 仓库从 `RayFlows/SideStage` 改成了 [RayFlows/Sidetto](https://github.com/RayFlows/Sidetto)。下面两项测试是在重新创建旧仓库之前做的。

1. 改名后，GitHub 原来的发行列表接口返回 HTTP 301。我们用 `v0.2.0`、`v0.2.1`、`v0.2.2` 和 `v0.3.0-beta.1` 到 `v0.3.0-beta.6` 的更新代码分别查了一次线上发行版。打开和关闭「接受测试版更新推送」各测了一遍，18 次都找到了 `v0.3.0`。
2. 用 `v0.2.1` 的下载代码，从原来的 GitHub 和 CNB 地址分别下载了 `SideStage-0.3.0-Setup-x64.exe`。两次都通过了签名和 SHA-256 校验。再用[双源检查脚本](../packaging/windows/Sync-CnbRelease.ps1)核对 GitHub 新地址和 CNB 原地址，安装包、校验清单和签名都一致。

`v0.2.1` 会先查 CNB 的发行列表，下载附件时还能跟随 GitHub 的跳转。后续调整国内源时，记得把这种情况也测一遍。

## 国内下载地址改到哪里了？

同一天，我们在 CNB 单独建了 [fouramstage/Sidetto](https://cnb.cool/fouramstage/Sidetto)。[fouramstage/SideStage](https://cnb.cool/fouramstage/SideStage) 保留了旧版检查更新和下载用的地址。两个仓库的 ID 分别是 `2134271933743484928` 和 `2125118443866820608`。后续发布时，[安装包只同步到 Sidetto](../packaging/windows/README.md#为什么在-cnb-有两个仓库)。

迁移时有一版比较特殊。`v0.2.0-beta.4` 在 GitHub 上保留了标签，发行附件只在旧 CNB 上。我们比对了两个仓库的标签提交，又用本机留存的安装包、校验清单和签名核对了这三个附件。这个版本按原样保留在 CNB。

## 旧版实际会选哪个包？

2026 年 12 月 18 日，用 7 个已发布标签里的 `ReleaseUpdateFeed.cs` 做了 42 组离线检查。模拟的 GitHub 和 CNB 都保留了 `SideStage v0.2.2` 和 `SideStage v0.3.0-beta.5`，再分别放入下面三种组合。每组都测了接受和关闭测试版推送两种情况。表里的名字指安装包的文件名前缀，版本组合仅用于测试。

| 现在用的版本 | 直接发布 Sidetto 0.3.0 | 先发布 SideStage 0.3.0 | 保留 SideStage 0.3.0，再发布 Sidetto 0.3.1 |
| --- | --- | --- | --- |
| 0.2.1 | 开启时收到 beta.5，关闭时收到 0.2.2 | SideStage 0.3.0 | SideStage 0.3.0 |
| 0.2.2 | Sidetto 0.3.0 | SideStage 0.3.0 | Sidetto 0.3.1 |
| 0.3.0-beta.1、beta.2 | 开启时收到 beta.5，关闭时没有更新 | SideStage 0.3.0 | SideStage 0.3.0 |
| 0.3.0-beta.3 至 beta.5 | Sidetto 0.3.0 | SideStage 0.3.0 | Sidetto 0.3.1 |

这里测的是两个旧仓库地址都可用时，检查更新这一步选中了哪一版。

## 如果把 CNB 的仓库直接改名呢？

**旧版还能从 CNB 下载吗？** 2026 年 12 月 19 日，我们把 `fouramstage/SideStage` 临时改成了 `fouramstage/Sidetto`。CNB 在确认时提示「原地址失效」。我们按旧版检查更新的方式，关掉自动跳转，匿名访问原来的发行列表，直接收到了 HTTP 200。列表里的附件地址已经变成了 `Sidetto`，我们又把下载地址里的仓库名换回 `SideStage`，试了一下还能不能下载。

| 检查项 | 原地址 `SideStage` | 新地址 `Sidetto` |
| --- | --- | --- |
| 仓库信息 | 返回 `fouramstage/Sidetto` | 返回 `fouramstage/Sidetto` |
| Git 的 `main` 分支 | `ce2f41eb` | `ce2f41eb` |
| `v0.2.2` 安装包、校验清单和签名 | 3 个文件都下载成功，SHA-256 一致 | 3 个文件都下载成功，SHA-256 一致 |
| `v0.3.0-beta.6` 安装包、校验清单和签名 | 3 个文件都下载成功，SHA-256 一致 | 3 个文件都下载成功，SHA-256 一致 |

两边的附件都通过 HTTP 302 跳转到 `asset.cnb.cool`，和改名前一样。每个文件都和本地对应的发行文件比对过。改回 `SideStage` 后，原地址的 6 个文件也全部通过了复查。此时再访问 `Sidetto`，返回的仓库名也变回了 `SideStage`。整个过程中，仓库 ID 一直是 `2125118443866820608`。

这次测的是改名后立即检查更新和下载已有的发行包。旧地址能用多久、改名后发布的新版能否从旧地址下载，还需要后续验证。两个地址指向同一个仓库时，只往当前仓库名发布一次，再用[只读检查命令](../packaging/windows/README.md#发了新版以后cnb-怎么同步)从旧地址核对新版。

## 假如 CNB 的旧地址失效了呢？

假如您用的是 `v0.2.1`，CNB 的旧地址已经打不开了，GitHub 还在原来的地址。点「检查更新」能看到新版，选 CNB 下载却会失败。这个版本从 GitHub 查到了更新，两个下载源用的依然是打包时写进去的地址。此时选 GitHub 还能下载。

2026 年 12 月 19 日，用 9 个已发布标签里的更新代码做了 162 组离线检查。模拟的正式版安装包叫 `SideStage-0.3.0-Setup-x64.exe`，分别开、关测试版推送。下表假设改名后旧地址的发行列表返回 301 或 404，新地址有完整的发行版。表里写的是更新器选中的仓库名。

| 正在用的版本 | 只改 CNB 的名字 | 两边同时改名 |
| --- | --- | --- |
| 0.2.0、0.2.1、0.3.0-beta.1 和 beta.2 | 从 GitHub 查到更新，两个下载地址都用 SideStage | 检查失败 |
| 0.2.2、0.3.0-beta.3 和 beta.4 | 从新 CNB 查到更新，两个下载地址都用 Sidetto。这时 GitHub 还叫 SideStage | 两边都用 Sidetto |
| 0.3.0-beta.5 和 beta.6 | CNB 用 Sidetto，GitHub 用 SideStage | 两边都用 Sidetto |

`beta.6` 这一行测的是[签名清单](../packaging/feed/README.md)没有可用新版时的情况。有符合订阅条件的新版时，两个下载地址分别取自签名清单。

另一个例子见 [CNB 反馈 #4661](https://cnb.cool/cnb/feedback/-/issues/4661)。那次改动的是上级组织路径，新旧路径也返回了同一个仓库 ID。两边的发行列表都返回 HTTP 200，列表里没有附件可供验证。

## 更名后哪些地方还保留了 SideStage？

1. **应用内更新。** [主程序](../src/Sidetto.App/Features/Updates/DesktopRestart.cs)会核对安装路径和文件名，[更新器](../src/Sidetto.Updater/Program.cs)兼容 `SideStage.exe` 和 `Sidetto.exe`。启动新版时使用安装包对应的程序名。
2. **覆盖安装。** 保留 [Inno Setup 的 AppId](../packaging/windows/Sidetto.iss)、用户原来的安装目录和更新签名公钥。用实际的新旧安装包检查开始菜单、桌面快捷方式、程序列表和卸载入口，确认没有启动残留的旧程序。
3. **原来的设置。** 新版会检查 SideStage 原来的设置和启动项。假如您从 `v0.2.2` 直接升级，之前关掉了「启动时请求管理员权限」，第一次打开 Sidetto 时就会沿用这个选择。
4. **两个下载源。** `v0.3.0` 沿用了 `SideStage-` 开头的安装包。后续[打包](../packaging/windows/Build-Installer.ps1)使用 `Sidetto-`，安装目录下的三个入口是 `Sidetto.exe`、`Sidetto.SessionAgent.exe` 和 `Sidetto.Updater.exe`。[镜像附件](../packaging/windows/Sync-CnbRelease.ps1)和[国内首页](../packaging/windows/Sync-CnbHome.ps1)根据各自标签下实际发布的文件生成下载地址。
5. **老版本的入口。** 用仍只认原仓库地址的客户端确认可以拿到过渡版，再验证过渡版能从两个源找到更名后的安装包。一个标签留一份安装包、一份对应的校验清单和签名。
6. **更新后重新打开应用。** `v0.3.0` 的更新器会传入 `/SIDESTAGEUPDATE=1`，新版使用 `/SIDETTOUPDATE=1`。[安装入口](../packaging/windows/SetupEntry.cs)和安装向导都认识这两个参数。新版只写 `SidettoPendingDesktopRestart`。假如旧标记也在，主程序会一起清理，只重新打开一次。
7. **登录时启动。** 有些用户已经在 SideStage 里设置过子会话启动项，Windows 登录时还会运行原来的入口。新旧入口共用的管道和互斥量保留原名。具体迁移过程见[子会话启动项](../src/Sidetto.App/Features/Startup/README.md#之前在-sidestage-里关掉的启动项呢)。
8. **打包和同步。** 打包和生成签名清单时优先读取 `SIDETTO_UPDATE_SIGNER`。之前配过 `SIDESTAGE_UPDATE_SIGNER` 的电脑可以继续用。同步 CNB 首页时，脚本能识别 `SideStage-Release` 开头的历史提交。下次更新首页时，新提交会用 `Sidetto-Release`。

## 第一次打开 Sidetto 时，之前的设置去哪儿了？

举个例子，您之前用的是 `v0.3.0-beta.6`，关掉了「接受测试版更新推送」，还在子会话里关掉了几个启动项。升级到 `v0.3.0` 后，这几个开关都会沿用上次的选择。第一次打开启动项页面时可能会重新扫描一次，具体原因见[子会话启动项](../src/Sidetto.App/Features/Startup/README.md)。

| 项目 | 旧版位置 | 新版位置 |
| --- | --- | --- |
| [窗口、快捷键和更新等设置](../src/Sidetto.App/Settings/README.md) | `HKCU\Software\SideStage` | `HKCU\Software\Sidetto` |
| [Windows 凭据管理器里的保存项](../src/Sidetto.Windows/Platform/Windows/WindowsChildSessionCredentialStore.cs) | `WinChildDesk.ChildSession.AutoLogon.v1` | `Sidetto.ChildSession.AutoLogon.v1` |
| 启动项清单和扫描偏好 | `%LOCALAPPDATA%\SideStage\StartupInventory` | `%LOCALAPPDATA%\Sidetto\StartupInventory` |
| 活动日志 | `%LOCALAPPDATA%\WinChildDesk\Logs` | `%LOCALAPPDATA%\Sidetto\Logs` |
| 更新缓存 | `%LOCALAPPDATA%\SideStage\Updates` | `%LOCALAPPDATA%\Sidetto\Updates` |

[迁移设置](../src/Sidetto.App/Settings/UserDataMigration.cs)时会逐项核对。假如您已经在 Sidetto 里改过快捷键，旧版记录和现在用的不同，就保留两份，用现在这一份。登录凭据也一样。您主动清除登录凭据时，新旧两处的保存项都会清除。

假如更新器还在运行，这次更新用到的安装包和日志会留在原来的位置，下次启动再处理。自己放进去的文件和无法确认用途的备份会留在原处。旧版目录里还有东西时，建议先看一下具体是什么，尤其是 `StartupGate` 里的启动项备份。

## 已经试过哪些升级？

2026 年 12 月 20 日，用 `v0.2.2` 和 `v0.3.0` 两个发行包里的程序，分别在独立目录升级到 `v0.3.1-alpha.39` 离线试装包。两次都检查了开始菜单、桌面快捷方式、代理握手、重装和卸载时恢复启动项。原版 `Licenses/SideStage-LICENSE.txt` 通过 SHA-256 核对后清理，新文件叫 `Licenses/Sidetto-LICENSE.txt`，保留了原来的版权声明。单独试过文件被占用和用户修改同名文件的情况，原文件都保留了。

这次还用了 `v0.3.0` 正式版里的 `SideStage.Updater.exe` 和对应版本的[测试程序](../tests/UpdaterFixture/)跑了一遍应用内更新。另两次用新版更新器，分别从 `SideStage.exe` 和 `Sidetto.exe` 开始。三次都测了文件占用、取消后重试和安装进度，完成后都按测试设置以普通权限打开了 `Sidetto.exe`。管理员授权这一步核对了请求路径和程序的 Windows 文件信息，实际授权弹窗还要单独验收。

2026 年 12 月 19 日，用 `v0.2.2` 和 `v0.3.0` 两个发行包里的程序，分别升级到 `v0.3.1` 的离线试装包。两个版本的安装目录、快捷方式、代理握手、同版重装和卸载时恢复启动项都通过了检查。更新交接测试分别从 `SideStage.exe` 和 `Sidetto.exe` 开始，安装后都打开了 `Sidetto.exe`。

下面是发布 `v0.3.0` 之前做的测试。

1. [隔离安装测试](../packaging/windows/Test-Installer.ps1)用实际发行包里的程序测了 `v0.3.0-beta.4` 升到 `v0.3.0-beta.5`。另外从 `v0.2.2` 和 `v0.3.0-beta.5` 分别升到 `v0.3.0` 的离线试装包，安装器都识别为更新。三次测试都通过了首次安装、重装、覆盖升级和卸载时恢复测试启动项的检查。
2. 早期方案也试过让安装包和主程序一起改名。从 `SideStage v0.2.2` 发行包和 `SideStage v0.3.0` 离线试装包分别升级到 `Sidetto v0.3.1` 离线试装包，都能打开 `Sidetto.exe`。上表里有几版用户查不到这种文件名的更新，所以这次保留了原来的文件名。
3. [Test-UpdateHandoff.ps1](../packaging/windows/Test-UpdateHandoff.ps1) 用测试宿主分别模拟从 SideStage 升级到 Sidetto 和从 Sidetto 继续升级。两次都通过了文件占用、取消安装和重启检查，安装完成后都打开了 `SideStage.exe`。
4. 2026 年 12 月 19 日，分别用 `v0.2.2` 和 `v0.3.0-beta.5` 发行包里的程序做了隔离升级测试。升到 `v0.3.0-beta.6` 后，开始菜单和桌面上的 Sidetto 都指向原目录里的 `SideStage.exe`。首次安装、首页启动、代理握手、同版重装和卸载时恢复测试启动项的检查都通过了。重装时还单独检查了用户后来创建的 `SideStage.lnk`，这个快捷方式会保留。
5. 同一天，分别用 `v0.2.2` 和 `v0.3.0-beta.6` 的发行包升级到 `v0.3.0` 离线试装包。两次都识别为更新，快捷方式、代理握手、重装和卸载时恢复测试启动项的检查都通过了。首页由同一份源码编译的验收程序打开，试装过程中没有迁移日常使用的 Windows 账户数据。
6. [设置迁移](../tests/Sidetto.App.Tests/UserDataMigrationTests.cs)、[登录凭据](../tests/Sidetto.Core.Tests/Platform/Windows/WindowsChildSessionCredentialStoreTests.cs)和[启动项](../tests/Sidetto.App.Tests/StartupRuleTests.cs)分别用临时配置、虚构凭据和测试登记验证。试过写好备份时退出、切换入口后退出、启动命令被应用改写、旧更新器还在占用文件，以及升级后没打开主窗口就直接卸载的情况。凭据测试只读写本次创建的条目，没有尝试登录。
