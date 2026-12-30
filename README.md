<p align="center">
  <img src="./assets/branding/Sidetto.png" width="128" height="128" alt="" />
</p>

<h1 align="center">Sidetto</h1>

<p align="center">简体中文 · <a href="./README.en.md">English</a></p>

<p align="center">
  <a href="#download"><img alt="Windows 10 / 11 x64" src="https://img.shields.io/badge/platform-Windows%2010%20%2F%2011%20x64-36778B?style=flat-square&amp;labelColor=163F50" /></a>
  <a href="https://github.com/RayFlows/Sidetto/releases"><img alt="发行版本（含预发行版）" src="https://img.shields.io/github/v/release/RayFlows/Sidetto?include_prereleases&amp;sort=semver&amp;label=release&amp;style=flat-square&amp;color=DFB66E&amp;labelColor=163F50" /></a>
  <a href="https://github.com/RayFlows/Sidetto/releases"><img alt="GitHub 下载量" src="https://img.shields.io/github/downloads/RayFlows/Sidetto/total?style=flat-square&amp;logo=github&amp;label=downloads&amp;color=36778B&amp;labelColor=163F50" /></a>
</p>
<p align="center">⭐ 喜欢项目的话，感谢您点一个Star啦~ · QQ 交流群 1140988147</p>

利用RDP回环连接，把本机的 Windows 子会话连进一个普通窗口，此时该窗口的模拟输入事件将不会再影响主桌面的输入（也就是不抢鼠标和窗口聚焦了），同时关闭物理显示器之后也不会再影响在子会话中进行窗口捕捉的脚本与应用。

![Sidetto 主窗口：左侧选择登录账户，右侧可以连接子会话、进入观看模式或打开账户设置](./images/home.png)

本项目旨在解决某些脚本/应用不使用虚拟机，而是直接使用物理机进行窗口捕捉/模拟输入等需要“抢鼠标”或者窗口聚焦操作的问题。

## 具体能解决什么问题？

1. **连点器只能在前台用，一动鼠标就点到别的地方去了。**\
   在子会话里打开连点器和它要操作的程序，您就可以在主桌面照常用鼠标了。

2. **游戏窗口一被挡住，脚本就识别不到画面了。**\
   把游戏和脚本都放在子会话里。您在主桌面打开浏览器、看视频，都不会挡住里面的游戏画面。

3. **每次跑脚本都得把屏幕分辨率改成 1920 × 1080，跑完还得改回来。**\
   连接前给子会话单独设一次就可以了，主桌面的分辨率不用动。

4. **Codex 等 AI 工具的 Computer Use 功能会占用鼠标和浏览器。**\
   把这些工具和它们操作的浏览器放进子会话，您可以继续在主桌面用鼠标。（\*假如两边都用同一份浏览器数据，可能只有一边能打开浏览器，详见 [#46](https://github.com/RayFlows/Sidetto/issues/46)。）

#### ▶︎ 假如您之前使用过 Windows 子会话，或许还遇到过以下问题

<table><tr><td>

1. **每次连接都需要重新输入密码。** Sidetto 支持保存登录凭据，后续连接时自动使用。
2. **在子会话里无法以管理员身份运行应用。** Sidetto 支持用 Windows 账户密码登录子会话，详见 [Q&A](#qa) 第 6 条。
3. **每次登录子会话，启动项都会再启动一遍。** 在首页选好账户，点「账户设置 → 启动项」。独立账户再点一下「加载启动项」，不用先连接子会话。用已保存的密码加载成功后，还可以设置成下次点「启动项」就自动加载。两种账户都可以逐项开关、全部打开、全部关闭或恢复原样，单独登录 Windows 时照常启动。
4. **断开 Windows 远程桌面后，子会话里的脚本无法正常操作。** 用主桌面账户连接时，Sidetto 支持自动接回主桌面，尝试恢复键鼠输入。
5. **使用 UU 远程或 ToDesk 时，连到了子会话。** 用主桌面账户连接时，Sidetto 支持自动切回主桌面，您也可以通过子会话助手手动恢复。
6. **想查看脚本运行情况，又担心误操作。** Sidetto 提供「观看模式」，开启后不会将您的键鼠操作传给子会话。

</td></tr></table>

<a id="download"></a>

## 下载

**[GitHub Releases](https://github.com/RayFlows/Sidetto/releases)** · **[CNB 国内源](https://cnb.cool/fouramstage/Sidetto)**

目前提供 Windows 10 / 11 x64 安装包，下载文件名以 `-Setup-x64.exe` 结尾的安装程序即可（不需要单独装 .NET）。

从 `v0.3.2` 开始，首次安装时可以选择简体中文或英文。假如您已经在用 Sidetto，可以在「通用设置 → 语言 / Language」里选好语言，点「立即重启」就好。假如子会话里还在跑脚本，建议点「稍后」，下次打开 Sidetto 时生效。

> SideStage 从 `v0.3.0` 开始更名为 Sidetto，这一版的安装包还叫 `SideStage-0.3.0-Setup-x64.exe`，您没下错。老用户可以在「高级设置」里点「立即检查更新」，升到 `v0.3.0` 后重新打开应用，再检查一次更新即可。原来的设置会保留。

## 使用方法

1. 在主桌面打开 Sidetto，按 Windows 提示确认管理员权限。**主桌面上的 Sidetto 需要当前 Windows 账户的管理员权限**，取消授权或改用另一个管理员账户都不会打开首页。
2. 点开「环境检查」，假如「子会话功能」显示「未启用」，点一下旁边的「启用子会话」。
3. 默认使用「主桌面账户」。也可以点「添加独立账户」，让子会话使用自己的应用设置和登录状态。每个主桌面账户最多可创建两个独立账户：一个管理员账户和一个标准账户。建议您在「账户设置 → 登录与账户」里填好这个账户的 **Windows 账户密码**，点「保存凭据」。请不要填 PIN，连续输错可能会锁定账户。
4. 回到「桌面」点「连接子会话」。等窗口里出现另一个桌面，在里面打开脚本和它要操作的程序就可以了。

独立账户有自己的连接设置、应用配置和登录状态。要让子会话里的工具处理现有项目，可以在首页打开「共享工作区」，选择项目目录。缺少权限时，Sidetto 会列出目录和需要访问的账户，确认后这些账户就能读取、修改和删除里面的文件。也可以把文件或文件夹拖进共享工作区，选择复制或移动。

装好 Sidetto 后，两种账户连接时默认都会打开助手。在子会话里再打开一次 Sidetto 就能把助手叫回来，不用再确认管理员权限。不想自动打开的话，可以在「账户设置 → 助手」里关掉。预览窗口有焦点时，默认按 Ctrl + Alt + S 打开设置，Ctrl + Alt + W 切换观看模式，Ctrl + Alt + G 开关游戏鼠标。首页按 Ctrl + Alt + S 打开通用设置。切到其他应用后，这些按键留给当前应用。

独立账户首次登录后，就能在主桌面管理它的个人启动项。保存过这个账户的密码就不用再填，也可以直接在子会话助手里改。独立账户也能开关自己的普通登录计划任务。两个账户各自安装的应用、个人启动项和能看到的计划任务可能不同。两种账户分别能看到哪些项目，见[子会话启动项](./src/Sidetto.App/Features/Startup/README.md)。

> [!WARNING]
> 默认情况下，子会话和主桌面用的是同一个 Windows 账户，里面的程序也能访问您的文件。即使用了独立账户，**也不要拿它当沙箱跑来路不明的东西**。

## Q&A

1. **Q：关掉窗口，里面的程序会没吗？**\
   **A：** 进入子会话桌面后，点连接窗口的 ×，Sidetto 默认会询问您想怎么做。假如您想让脚本继续操作桌面，选「隐藏窗口」就行，回到首页点「进入子会话」就能回来。「断开连接」会保留子会话和里面的程序，但依赖键鼠的脚本可能会暂停。**「注销子会话」会关闭里面的所有程序，未保存的工作会丢失。** 记住的选择对所有账户生效，可以在「通用设置 → 关闭连接窗口时」里改回「每次询问」。

   假如您关的是首页，子会话还在运行时会单独确认。选「保留子会话并退出」会断开连接，下次打开 Sidetto 时点「重新连接」即可。选「注销并退出」会关闭子会话里的所有程序。点「取消」就继续用。

2. **Q：每次都要输密码？**\
   **A：** 在「账户设置 → 登录与账户」里填好 Windows 账户密码，点「保存凭据」，下次连接这个账户时就可以直接用了。假如您平时用 PIN 开机，这里还是要填账户密码。凭据按账户分别保存在本机当前用户的 Windows 凭据管理器里。卸载默认保留账户和凭据；如果您选择删除某个独立账户，Sidetto 也会清理它的凭据。

3. **Q：主桌面会被锁吗？能同时开几个子会话？**\
   **A：** 不会。连接本机子会话不会因为这次连接而锁住主桌面。同一台电脑同一时间只能有一个处于活动且已连接状态的子会话。它依附于主会话：断开 Sidetto 不等于注销，但如果你**注销主桌面上的 Windows 账户**，子会话也会结束。见微软的[子会话说明](https://learn.microsoft.com/zh-cn/windows/win32/termserv/child-sessions)。

4. **Q：Windows 家庭版能用吗？**\
   **A：** 微软[列出的普通远程桌面主机版本](https://learn.microsoft.com/zh-cn/windows-server/remote/remote-desktop-services/remotepc/remote-desktop-allow-access)包括专业版、企业版和教育版，不包括家庭版。Sidetto 连接的是本机子会话：家庭版会显示黄色提示，但不会仅因为版本就禁止连接。能否登录，以这台电脑上的实际结果为准。

5. **Q：关掉显示器，脚本还能截图吗？**\
   **A：** 保持 Sidetto 连接，把窗口最小化，再关掉显示器就行。假如您还点了「断开连接」，部分脚本就拿不到新的画面了。

6. **Q：为什么有时在子会话里不能右键「以管理员身份运行」？**\
   **A：** 在我们的对照测试中，使用账户密码时，Windows 返回的登录标志是 `0x8120`，沿用主桌面身份时是 `0x48120`，多出的 `0x40000`（`LOGON_NO_ELEVATION`）表示那次登录不允许提权。（注：这只是特定机器的观测结果）假如您已经登录了子会话，记得先保存里面的工作，注销子会话，再用账户密码重新登录。只点「断开连接」再连回来，还是原来那次登录。保存密码只是免去重复输入，不会给账户自己增加管理员权限。

7. **Q：日志在哪里？**\
   **A：** 点首页左侧的「活动日志」。想看完整日志的话，把鼠标放到筛选按钮旁边的「i」上，点气泡里的「打开完整日志文件夹」。

8. **Q：为什么在子会话里打开浏览器，窗口却出现在了主桌面上？**\
   **A：** 假如两边用的是同一份浏览器数据，有些浏览器会把新窗口交给已经运行的进程。用 Codex 的 Computer Use 操作浏览器时也会遇到这个问题。

   想在两边同时用浏览器，可以用独立账户连接。假如已经有子会话，请先保存工作并注销子会话，再到首页选择已有的独立账户，或点「添加独立账户」。新账户有自己的浏览器数据，可能需要重新登录网站。假如 Windows 拒绝独立账户连接，可以先用主桌面账户，详见 [#46](https://github.com/RayFlows/Sidetto/issues/46)。

9. **Q：用 UU 远程或 ToDesk 连到了子会话，怎么回到主桌面？**\
   **A：** 用主桌面账户连接时，可以在子会话助手里点「恢复主桌面…」。恢复时脚本可能会暂停，恢复后其他设备就可以操作您的主桌面了。想让 Sidetto 自动处理的话，可以在「账户设置 → 助手」里设置，详见[远程连接与主桌面](./docs/remote-desktop.md)。独立账户不提供远控恢复。

10. **Q：独立账户有什么限制？删除时要注意什么？**\
    **A：** 独立账户有自己的应用设置和登录状态，但不是隔离沙箱，仍不要用它运行来路不明的程序。部分电脑上 Windows 仍可能拒绝独立账户登录，远控恢复也只支持主桌面账户。标准账户断开后若无法解锁，可在「账户设置 → 登录与账户」里检查「允许远程桌面登录」。要删除独立账户，请先保存工作并注销它的子会话，再到「账户设置 → 登录与账户」的「账户管理」里操作。删除会清除 Sidetto 为它保存的密码，用户文件夹会保留，但原来的加密文件可能打不开，请先备份。卸载时默认保留独立账户，也可以选择一并删除。

反馈故障时，点击「环境检查 → 复制规格并反馈」，再把剪贴板内容粘贴到 GitHub 表单的「Windows 规格」栏。Sidetto 只复制 Windows 版本和完整内部版本号，由您检查后提交。

> （PS 有些问题和 Windows 自身的 RDP 有关，欢迎大家在 [issue](https://github.com/RayFlows/Sidetto/issues) 里留言讨论解决方案。本项目其实有很大一部分动力与灵感来自 [BetterGI](https://github.com/babalae/better-genshin-impact) 的桌面分身。当时想把桌面分身单独拿出来给别的应用用，于是就有了这个项目。有些问题也许在 [BetterGI 的桌面分身文档](https://www.bettergi.com/feats/command/session.html) 或 [BetterGI 的相关 issue](https://github.com/babalae/better-genshin-impact/issues?q=is%3Aissue%20label%3A%E6%A1%8C%E9%9D%A2%E5%88%86%E8%BA%AB) 里能找到解决方案，可以进行参考【感谢一下 BetterGI 的开发组，脚本 tql 太好用了】）

## 源码运行

在 Windows x64 上安装 .NET 10 SDK，在仓库根目录执行以下命令。`global.json` 指定的起始版本是 `10.0.400`，也允许同一 `10.0` 系列中更新的 SDK。只运行下面三条命令不需要额外安装 PowerShell 7。

```powershell
dotnet build Sidetto.slnx -c Release
dotnet test --solution Sidetto.slnx -c Release --no-build
dotnet run --project src/Sidetto.App -c Release --no-build
```
