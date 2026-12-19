<p align="center">
  <img src="./assets/branding/Sidetto.png" width="128" height="128" alt="" />
</p>

<h1 align="center">Sidetto</h1>

<p align="center">简体中文 · <a href="./README.en.md">English</a></p>

<p align="center">
  <a href="#download"><img alt="Windows 10 / 11 x64" src="https://img.shields.io/badge/platform-Windows%2010%20%2F%2011%20x64-1E9BFA?style=flat-square" /></a>
  <a href="https://github.com/RayFlows/Sidetto/releases"><img alt="发行版本（含预发行版）" src="https://img.shields.io/github/v/release/RayFlows/Sidetto?include_prereleases&amp;sort=semver&amp;label=release&amp;style=flat-square&amp;color=1E9BFA" /></a>
  <a href="https://github.com/RayFlows/Sidetto/releases"><img alt="GitHub 下载量" src="https://img.shields.io/github/downloads/RayFlows/Sidetto/total?style=flat-square&amp;logo=github&amp;label=downloads&amp;color=1E9BFA" /></a>
</p>
<p align="center">⭐ 喜欢项目的话，感谢您点一个Star啦~ · QQ 交流群 1140988147</p>

Sidetto 利用 RDP 回环连接，把本机的 Windows 子会话放进一个普通窗口里。您可以在窗口里跑脚本，自己在外面照常用电脑。

![环境检查](./images/home.png)

假如您用过一些需要一直截图、点鼠标的脚本，应该遇到过这种情况。脚本跑得好好的，您切出去回了条消息，它就把字打到聊天框里了。最初做这个项目，就是想在不开虚拟机的情况下，解决脚本和自己“抢鼠标”、抢窗口焦点的问题。

![Sidetto 从环境检查首页打开高级设置，查看子会话画面缩放选项并调整自定义分辨率](./images/sidetto-tour.gif)

## 具体能解决什么问题？

1. **脚本要用鼠标和键盘，您还想继续用电脑。** 把脚本和它要操作的程序一起放进子会话。脚本可以在里面点击、打字、切换窗口，您可以在主桌面继续工作。
2. **只想看看脚本跑到哪儿了，又怕误点。** 默认按 `Ctrl + Alt + W` 打开「观看模式」，画面会继续刷新，您在窗口里的键鼠操作不会传到子会话。想自己操作的时候再按一次就行了。
3. **每次连接都要重新输入密码。** 可以在「高级设置 → 登录凭据」里保存 Windows 账户密码，下次连接时自动使用。主桌面仍然可以用 PIN 登录。
4. **在子会话里，有时无法以管理员身份打开应用。** 部分设备在沿用主桌面登录身份时会遇到这个问题。可以先保存里面的工作，注销子会话，再用 Windows 账户密码登录。详见下面的 Q&A。
5. **主桌面已经启动的软件，登录子会话时又开了一遍。** 在「高级设置 → 子会话启动项」里，可以逐项选择登录子会话时要跳过的程序，也可以批量开关。主桌面仍按原有设置启动。
6. **脚本需要固定分辨率，但子会话窗口太占地方。** 可以让子会话保持在脚本需要的分辨率（如 `1920 × 1080`），同时把画面按比例缩小。也可以单独将子会话静音，主桌面的声音照常播放。
7. **想更新 Sidetto 或暂时关掉窗口，但子会话里的程序还开着。** 在「高级设置」里点「断开连接」，回到首页后就可以关掉窗口了。下次打开 Sidetto，点「重新连接」就能回到刚才的子会话。
8. **从另一台电脑断开 Windows 远程桌面后，子会话里的程序还在跑，脚本的点击和按键却失效了。** 假如主会话还在，Sidetto 会尝试把主桌面接回本机控制台，恢复子会话里的键鼠输入。（\*此功能需要管理员权限。接回后，本机屏幕可能会显示主桌面。您自己按 `Win + L` 锁的屏仍会保持锁定。）
9. **从其他设备用 UU 远程或 ToDesk 连回电脑，看到的却是子会话。** 在子会话右下角的助手里点「恢复主桌面…」即可。假如助手已经最小化了，点一下子会话系统托盘里的 Sidetto 图标就可以再打开。（\*主桌面上的 Sidetto 需要以管理员身份运行。）
10. **Codex 等 AI 工具的 Computer Use 功能会占用鼠标和浏览器。** 把这些工具和它们操作的浏览器放进子会话，您可以继续在主桌面用鼠标。（\*假如两边都用同一份浏览器数据，可能只有一边能打开浏览器，详见 [#25](https://github.com/RayFlows/Sidetto/issues/25)。）

<a id="download"></a>

## 下载

[GitHub Releases](https://github.com/RayFlows/Sidetto/releases) · [CNB 国内源](https://cnb.cool/fouramstage/Sidetto)

目前提供 Windows 10 / 11 x64 安装包，下载文件名以 `-Setup-x64.exe` 结尾的安装程序即可（不需要单独装 .NET）。

**以前装过 SideStage 的用户可以直接更新。** 从 `v0.3.0` 开始，SideStage 更名为 Sidetto。为了让旧版也能找到更新，`v0.3.0` 的安装包还叫 `SideStage-0.3.0-Setup-x64.exe`，您没下错。更新后在开始菜单里搜 Sidetto 就能找到，原来的窗口大小、登录凭据和子会话启动项设置都会保留。

假如您用的是 `v0.3.0` 之前的版本，可以在「高级设置」里点「立即检查更新」。更新到 `v0.3.0` 后，重新打开应用，再检查一次更新就可以收到后续版本了。

## 使用方法

1. **打开 Sidetto，看一下首页的「子会话功能」。** 假如显示「未启用」，点旁边的「启用子会话」即可。第一次启用时，Windows 可能会弹出管理员授权窗口。
2. **我们非常建议您在「高级设置 → 登录凭据」里配置一下登录凭据。** 平时用 PIN 开机的用户也请填写 **Windows 账户密码**，不要填 PIN。假如您不确定自己平时用的是哪一个，可以点页面里的「怎么区分 PIN 和密码？忘了密码怎么办？」。点「保存凭据」时，Windows 会验证一次，连续输错可能会锁定账户，请先确认密码再试。
3. **回到首页，点「连接」。** 假如您没保存凭据，第一次点「连接」会打开登录凭据页面。您也可以先关掉设置，再点一次「连接」，选择「直接连接」，让 Windows 尝试沿用主桌面的登录身份。
4. **在子会话里打开要用的程序和脚本。** 假如双击图标后发现窗口开在了主桌面上，可能是这个应用只允许同一个账户开一份。

**有几点需要注意**

1. 环境检查表里有黄色提示也可以尝试连接。建议以管理员身份运行 Sidetto，否则无法控制子会话启动项，也无法使用主桌面恢复功能。
2. 子会话和主桌面用的是同一台电脑、同一个 Windows 账户。子会话里的程序也能访问您账户下的文件，**千万不要拿它当沙箱跑来路不明的东西**。
3. 改分辨率要先断开连接。切换「静音子会话」会自动重连一次，里面的程序会保留。画面缩放、宽高比和游戏鼠标都可以在连接时调整。

## Q&A

1. **关掉窗口，里面的程序会没吗？**

   想保留里面的程序，先点「高级设置 → 断开连接」，回到首页再关窗口。假如您已经点了右上角的 ×，可以看一下弹窗里的按钮写的是什么。

   | 您点的按钮 | 子会话里的程序 |
   | --- | --- |
   | 仅关闭窗口 | 保留。下次打开 Sidetto，点「重新连接」即可。 |
   | 断开并关闭 | 保留。Sidetto 会先断开连接，再关闭窗口。 |
   | 注销并关闭 | **全部结束，未保存的工作会丢失。** |

   假如您的脚本还要继续截图、点鼠标，建议保持连接，把窗口最小化。断开后程序虽然还在，脚本可能就停在原地了。

2. **登录凭据保存在哪里？卸载的时候会一起删掉吗？**

   仅保存在本机当前用户的 Windows 凭据管理器里。**卸载 Sidetto 会保留已经保存的凭据。** 假如您想一起删掉，可以在卸载前到「高级设置 → 登录凭据」里点「删除已保存的凭据」。

3. **主桌面会被锁吗？能同时开几个子会话？**

   连接本机子会话不会锁住主桌面。同一台电脑同一时间只能有一个处于活动且已连接状态的子会话。假如您**注销主桌面上的 Windows 账户**，子会话也会结束。详见微软的[子会话说明](https://learn.microsoft.com/zh-cn/windows/win32/termserv/child-sessions)。

4. **Windows 家庭版能用吗？**

   可以尝试。微软[列出的远程桌面主机版本](https://learn.microsoft.com/zh-cn/windows-server/remote/remote-desktop-services/remotepc/remote-desktop-allow-access)包括专业版、企业版和教育版，家庭版无法接收来自其他电脑的 Windows 远程桌面连接。Sidetto 连接的是本机子会话，家庭版在首页会有一个黄色提示，您仍然可以点「连接」，能否登录以实际连接为准。

5. **关掉显示器，脚本还能截图吗？**

   建议先让 Sidetto 保持连接，关掉显示器跑一小段，再打开显示器看看脚本有没有继续往下跑。不同应用捕捉画面的方式有所区别。假如您关掉显示器后电脑也跟着睡眠了，脚本也会暂停。

6. **为什么有时在子会话里不能右键「以管理员身份运行」？**

   假如您之前选了「直接连接」，可以先保存子会话里的工作，点「高级设置 → 注销子会话…」，配置好登录凭据，再用 Windows 账户密码登录。只点「断开连接」再连回来，还是原来那次登录。

   在我们测试的那台电脑上，使用账户密码时，Windows 返回的登录标志是 `0x8120`，沿用主桌面身份时是 `0x48120`，多出的 `0x40000`（`LOGON_NO_ELEVATION`）表示那次登录不允许提权。保存密码本身不会给账户增加管理员权限。

7. **每次用 UU 远程或 ToDesk 连回电脑，都要手动恢复主桌面吗？**

   两个应用都可以单独设置自动恢复，默认关闭。请在主桌面上以管理员身份运行 Sidetto，打开「高级设置 → 远程连接与主桌面」。

   **UU 远程**可以先打开「保持 UU 远程连接主桌面」。Sidetto 会在连接子会话时检查，防止 UU 远程直接连入子会话。假如 UU 重启或更新后又连入了子会话，Sidetto 会提醒您手动恢复。想让 Sidetto 帮您处理这一步，可以再打开「运行期间自动恢复」。运行期间恢复时，UU 远程会短暂断开。

   **ToDesk** 可以打开「运行期间自动恢复（实验版）」。每次 ToDesk 连入子会话，Sidetto 都会暂时断开与子会话的连接，等 ToDesk 切回主桌面后，再尝试连回原来的子会话。

   恢复过程中子会话里的程序会保留，脚本可能暂停。假如您这次就想远程操作子会话，可以在主窗口或子会话助手里暂停自动恢复。

   **通过助手恢复后，其他设备就可以看到并操作您的主桌面了。** 假如您不想让操作子会话的人切回主桌面，可以在「高级设置 → 子会话助手」里关掉「允许从子会话恢复主桌面」。这个开关默认开启。

8. **日志在哪里？**

   把鼠标放到「高级设置 → 活动日志」旁边的「i」上，点气泡里的「打开完整日志文件夹」即可。

（PS 有些问题和 Windows 自身的 RDP 有关，欢迎大家在 [issue](https://github.com/RayFlows/Sidetto/issues) 里留言讨论解决方案。本项目其实有很大一部分动力与灵感来自 [BetterGI](https://github.com/babalae/better-genshin-impact) 的桌面分身。当时想把桌面分身单独拿出来给别的应用用，于是就有了这个项目。有些问题也许在 [BetterGI 的桌面分身文档](https://www.bettergi.com/feats/command/session.html) 或 [BetterGI 的相关 issue](https://github.com/babalae/better-genshin-impact/issues?q=is%3Aissue%20label%3A%E6%A1%8C%E9%9D%A2%E5%88%86%E8%BA%AB) 里能找到解决方案，可以进行参考【感谢一下 BetterGI 的开发组，脚本 tql 太好用了】）

## 源码运行

在 Windows x64 上安装 .NET 10 SDK，在仓库根目录执行以下命令。`global.json` 指定的起始版本是 `10.0.400`，也允许同一 `10.0` 系列中更新的 SDK。只运行下面三条命令不需要额外安装 PowerShell 7。

```powershell
dotnet build Sidetto.slnx -c Release
dotnet test  Sidetto.slnx -c Release --no-build
dotnet run --project src/Sidetto.App -c Release --no-build
```
