# 怎么打一个 Sidetto 安装包？

如果您只是想在自己的电脑上试装一下，装好 .NET 10 SDK 和 Inno Setup 6（6.5 及以上的 6.x 版本），在仓库根目录用 PowerShell 7.4 或更高版本运行下面这条命令。

```powershell
./packaging/windows/Build-Installer.ps1 -Version 0.0.1-alpha.1 -Iscc 'C:\Program Files (x86)\Inno Setup 6\ISCC.exe'
```

这里的版本号是举例用的，`-Iscc` 换成您自己电脑上 `ISCC.exe` 的位置。第一次打包时脚本会下载并校验安装向导用的简体中文语言文件。

如果语言文件和所有 NuGet 依赖都已缓存，可以加 `-CachedTrial -KeepTrialClient`。这时只用本机缓存，试装包和同一份 `client/` 放在 `artifacts/trials/installers/<版本>/<构建编号>/`，方便保留几份相同版本的程序做对照。

打完之后在 `artifacts/trials/installers/0.0.1-alpha.1/` 下面可以找到安装包。上面这条命令只打包，不安装，也不会上传。

**注意：** 试装包和正式版使用同一个安装标识。如果您电脑上本来就装了 SideStage 或 Sidetto，想测覆盖安装的话，建议用下面提到的隔离升级测试。

## 安装到哪里？

Sidetto 默认安装在 `C:\Program Files\Sidetto`，电脑上的其他账户也能打开。如果您把软件都放在另一个盘里，双击安装包，在「选择目标位置」这一步改成您习惯的位置就好，比如 `D:\Apps\Sidetto`。

假如其他账户可以重命名 `D:\Apps`，或是能改它的权限，安装向导会问您是否「继续使用这个位置」。选了继续，安装程序会给新建的 `Sidetto` 文件夹单独设置权限，原来 `D:\Apps` 的权限不会变。如果其他账户只是能在旁边新建文件夹，就不会有这条提示。

[目录检查](./DirectoryGuard.cs)还会检查 Sidetto 文件夹和里面的程序。假如有账户打不开 Sidetto，或者普通账户能直接改写程序文件，就需要换个位置。个人文件夹和目录链接也不能用作安装位置。

从旧个人版第一次在应用里更新时，您可以保留默认位置，也可以另选一个文件夹。确认更新前能看到新旧两个位置，这时取消会保留原安装。以后在应用里更新或修复时，会沿用已登记的全机目录。安装位置和相关上级文件夹的权限没变，就不用再确认。假如需要重新确认，直接双击安装包即可。

[安装入口](./SetupEntry.cs)会先核对个人安装记录、旧程序和卸载器，之后再请求管理员权限。请用原账户双击安装包，按提示授权。换目录后，[迁移程序](./PersonalMigration.cs)会对照安装包里的清单核对新文件，再清理旧程序、对应的卸载文件和内容一致的资源。用户另放的文件会保留。迁移不运行旧卸载器，避免把子会话启动项规则也还原。旧更新器只会在原位置重启，所以那种情况下会留下一个转到全机版的[兼容入口](./MigrationLink.cs)。

在下面的 `Test-InstallManifest.ps1` 命令末尾加上 `-CheckMigration`，会用解包后的文件和临时登记[模拟个人版换目录](./Test-PersonalMigration.ps1)。隔离测试不验证真实全机授权。在干净的测试机上还需要确认授权后的安装目录、快捷方式、自动重启，以及两个账户下的启动与卸载。

## 具体改哪里？

1. **改安装向导、默认安装位置、覆盖升级和卸载。** 看 [Sidetto.iss](./Sidetto.iss)。双击安装包时请求管理员权限的地方在 [SetupEntry.cs](./SetupEntry.cs)。
2. **改安装完之后文件夹里的东西。** [Build-Installer.ps1](./Build-Installer.ps1) 会分别打包主程序、子会话助手、会话代理和更新器。[Test-PublishLayout.ps1](./Test-PublishLayout.ps1) 会检查打完之后的文件。字体和授权文件也会一起带上。
3. **改应用里的下载源和更新窗口。** 看[检查更新](../../src/Sidetto.App/Features/Updates/README.md)。只想试一下新窗口的话，跑[窗口测试](../../tests/Sidetto.App.FrameCheck/README.md)就可以了。

## 怎么测安装和更新？

隔离安装、更新交接和修复使用[临时向导](./Get-TestWizard.ps1)，每轮单独生成安装标识、目录和快捷方式。都可以加 `-Language en-US` 测英文，默认测中文。隔离安装的首页从安装记录读取语言，再换另一种语言重装，检查用户偏好和开始菜单入口。更新交接加上 `-Language en-US -NextLanguage zh-CN` 可以检查英文窗口中刚选完中文就点更新的情况，安装进度用英文，重启后用中文。

1. [Test-UpgradeModes.ps1](./Test-UpgradeModes.ps1) 会用单独的安装标识和目录，测试全新安装、升级、重装、文件占用和降级。它还会模拟选目录时的提示，检查什么时候能沿用原来的确认、什么时候要停下来。不同的 Windows 权限组合见[目录测试](../../tests/Sidetto.App.Tests/InstallationDirectoryTests.cs)。只有另加 `-VerifyInteractiveElevation` 才会请求一次 Windows 授权，由隔离向导核对权限。
2. [Test-UpdateHandoff.ps1](./Test-UpdateHandoff.ps1) 会用一个[测试程序](../../tests/UpdaterFixture/) 代替正在使用的 Sidetto，测试取消更新、安装和重新打开应用。更新后测试程序会请求管理员权限。用 `-AllowRestartPrompt` 模拟旧版关闭启动授权，或用 `-RequestAdministratorOnRestart` 模拟旧版开启授权；想测拒绝授权后不出现普通窗口，改用 `-VerifyRestartConsent`。这三个参数都不传时，脚本会在构建前停止。当前更新器还会分别测试只读锁与文件映射，确认缓存中的旧副本释放后能继续交接。加上 `-RenameToSidetto` 可以模拟从 `SideStage.exe` 升级到 `Sidetto.exe`。想用 `v0.3.0` 的更新器实际跑一遍，可以用 `-BridgeUpdater` 指定从该版安装包解出的 `SideStage.Updater.exe`。脚本会核对文件摘要，从本地 Git 历史读取对应版本的测试程序。
3. 在普通权限的 64 位 PowerShell 中运行 [Test-Installer.ps1](./Test-Installer.ps1)，用 `-Installer` 指定新包，另加 `-PreviousInstaller` 可以测旧版覆盖升级。两种用法都只解包并重新封装，找不到 `ISCC.exe` 或 `innounp.exe` 时，用 `-Iscc` 和 `-Unpacker` 指定位置。首页由同一份源码编译的[验收程序](../../tests/Sidetto.App.FrameCheck/StartupUninstallFixture.cs)打开，使用临时设置、模拟账户和内存凭据，不注册桌面快捷键。脚本不会直接运行传入的安装包或正式主窗口。全机安装、旧个人安装迁移和真实 UAC 仍需在隔离测试机上单独验收。

4. [Test-Repair.ps1](./Test-Repair.ps1) 会在隔离目录里分别损坏主程序和更新器，再删掉一份字体，看看从另一个入口能不能修好。它还会检查开始菜单里的快捷方式、取消下载、自动换源、重启和额外文件的保留情况。运行时传入 `-Iscc` 即可。测试用的签名和下载源都在本机，窗口截图在 `artifacts/checks/repair/` 里。

（PS：上面举例的本地试装包没有配更新源。带更新源的版本还要校验发布清单的签名，具体参数见 [Build-Installer.ps1](./Build-Installer.ps1) 开头的说明。）

## 打包后怎么核对安装文件？

安装包旁边会有一份[安装文件清单](./New-InstallManifest.ps1)。联网发行包用更新证书签名，文件叫 `install-manifest.json`。试装包用 `install-manifest.unsigned.json`，只在本地核对。两个版本都保留原来的 `SHA256SUMS.txt` 格式，旧版还要用它来检查安装包。

下面这条命令会解开本机刚打好的试装包，核对主程序、子会话助手、会话代理、更新器、字体和授权文件的相对路径、大小和 SHA-256，测试结束后清理临时目录。`-Unpacker` 填本机 `innounp.exe` 的位置。

```powershell
./packaging/windows/Test-InstallManifest.ps1 `
    -Installer ./artifacts/trials/installers/0.0.1-alpha.1/Sidetto-0.0.1-alpha.1-Setup-x64.exe `
    -Unpacker 'C:\Tools\innounp.exe'
```

核对联网发行包时换成 `artifacts/releases/` 里的安装包，再加 `-PublicKey` 指定本地保存的发行公钥 `public.pem`。通过后将清单[单独存档到站点](../feed/README.md#安装文件清单怎么留)。GitHub 和 CNB 上的安装包、校验文件和签名仍按原来的方式同步。

「检查并修复」会读取这份清单。发行包里增减文件或者改了文件名，记得一起改 [Test-PublishLayout.ps1](./Test-PublishLayout.ps1) 和 [InstallationRepair.cs](../../src/Sidetto.App/Features/Updates/InstallationRepair.cs) 里的文件列表。发版时把对应版本的清单传到站点，回读核对后再推送更新。

## 发了新版以后，CNB 怎么同步？

在 GitHub 发布或编辑发行版后，[同步 CNB 发行版](../../.github/workflows/cnb-release.yml) 会调用 [Sync-CnbRelease.ps1](./Sync-CnbRelease.ps1)。假如上传安装包的时候断了，脚本会先回去看一下草稿。已经传好、大小和 SHA-256 都对得上的附件可以继续用。遇到临时网络故障，每项传输最多再试两次。

补写更新日志时也可以在 GitHub Actions 里手动运行这个工作流，填上之前的标签。假如 CNB 那边已经发布了这个版本，脚本会从公开下载入口把附件读回来，全部核对通过后再同步说明。已经发布的附件会保留。

想在本机试一下，运行 `./packaging/windows/Test-CnbRelease.ps1` 和 `./packaging/windows/Test-CnbHome.ps1` 即可。这两项测试都在本机完成。

如果想知道旧版还能不能从原来的 CNB 地址下载，可以在仓库根目录运行下面这条命令。`-CheckOnly` 会从 GitHub 和 CNB 分别下载一次安装包、校验清单和签名，逐个文件比对，不需要 CNB 令牌，也不会上传文件。

```powershell
./packaging/windows/Sync-CnbRelease.ps1 -CheckOnly -Tag v0.3.0 -GitHubRepository RayFlows/SideStage -CnbRepository fouramstage/SideStage
```

检查时请把 `-GitHubRepository` 换成现在的 GitHub 仓库名，`-CnbRepository` 填您想验证的国内源。旧版检查更新时不会自动跟随仓库跳转，所以这条命令会先按旧版的方式读 CNB 发行列表。下载附件时可以跟随 CDN 跳转。

## 为什么在 CNB 有两个仓库？

[Sidetto](https://cnb.cool/fouramstage/Sidetto) 是现在的国内下载站。[SideStage](https://cnb.cool/fouramstage/SideStage) 和 [GitHub 上的同名仓库](https://github.com/RayFlows/SideStage) 都保留到 `v0.3.0`。旧版用户更新到这一版以后，重新打开应用再检查一次更新，就能从 Sidetto 获取后续版本。具体原因见[旧版升级测试](../../docs/sidetto-upgrade.md#为什么两个旧仓库都留到-v030)。

1. 打包时指定 `-UpdateRepository RayFlows/Sidetto`，国内源默认用 `fouramstage/Sidetto`。生成[签名清单](../feed/README.md)时可以省略 `-Github` 和 `-Cnb`。
2. GitHub Actions 的 `CNB_REPOSITORY` 默认用 `fouramstage/Sidetto`。同步脚本会在上传前检查旧仓库的版本上限，测试版也一样。
3. 补发以前的版本时，工作流会核对 GitHub 当前的最新正式版。假如最新的是 `v0.3.0`，这时补发 `v0.2.2`，下载首页仍然推荐 `v0.3.0`。
4. 发布后看一下同步任务的结果。GitHub 和 CNB 都能免登录下载并通过校验后，再发布签名清单。

[返回源码目录](../../src/README.md) · [各版本更新日志](../../docs/releases/)
