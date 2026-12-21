<p align="center">
  <img src="./assets/branding/Sidetto.png" width="128" height="128" alt="" />
</p>

<h1 align="center">Sidetto</h1>

<p align="center"><a href="./README.md">简体中文</a> · English</p>

<p align="center">
  <a href="#download"><img alt="Windows 10 / 11 x64" src="https://img.shields.io/badge/platform-Windows%2010%20%2F%2011%20x64-36778B?style=flat-square&amp;labelColor=163F50" /></a>
  <a href="https://github.com/RayFlows/Sidetto/releases"><img alt="Latest release, including prereleases" src="https://img.shields.io/github/v/release/RayFlows/Sidetto?include_prereleases&amp;sort=semver&amp;label=release&amp;style=flat-square&amp;color=DFB66E&amp;labelColor=163F50" /></a>
  <a href="https://github.com/RayFlows/Sidetto/releases"><img alt="GitHub downloads" src="https://img.shields.io/github/downloads/RayFlows/Sidetto/total?style=flat-square&amp;logo=github&amp;label=downloads&amp;color=36778B&amp;labelColor=163F50" /></a>
</p>
<p align="center">⭐ If Sidetto helps you, we'd appreciate a star! · QQ group 1140988147</p>

Sidetto uses an RDP loopback connection to open a local Windows child session in a regular window. Run your scripts inside that window and keep using the rest of your desktop as usual.

![Environment checks with Advanced settings open](./images/home.png)

If you've ever switched to a chat window to reply to a message and had a script start typing into it, you'll know why we built Sidetto. We wanted scripts to be able to capture windows, click and type without taking over the mouse or stealing focus, all without running a virtual machine.

![Opening Advanced settings in Sidetto, checking the scaling options and setting a custom resolution](./images/sidetto-tour.gif)

## What can I do with Sidetto?

1. **Your auto-clicker clicks the wrong spot as soon as you move the mouse.**\
   Open the auto-clicker and the app it controls in the child session. You can keep using your mouse on the main desktop.

2. **Your script loses track of the game when another window covers it.**\
   Run the game and the script together in the child session. You can browse the web or watch a video on the main desktop without blocking the script's view.

3. **You have to switch to 1920 × 1080 every time you run a script, then switch back.**\
   Set the child session's resolution once before connecting. Your main desktop keeps its usual resolution.

4. **AI tools such as Codex with Computer Use take over your mouse and browser.**\
   Open the tool and the browser it controls in the child session so you can keep using your mouse on the main desktop. If both desktops use the same browser profile, the browser may only open in one session. See [#25](https://github.com/RayFlows/Sidetto/issues/25).

#### ▶︎ If you've used Windows child sessions before, you may have run into these issues

<table><tr><td>

1. **You have to enter your password every time you connect.** Sidetto can save your login credentials and use them automatically the next time you connect.
2. **You can't run apps as administrator in the child session.** Sidetto lets you sign in to the child session with your Windows account password. See question 6 in the [Q&A](#qa).
3. **Your startup apps open a second time when you sign in to the child session.** Sidetto lets you manage startup apps for the child session separately. The main desktop keeps its usual settings.
4. **Your script stops responding to clicks and keystrokes after you disconnect from Windows Remote Desktop.** Sidetto can automatically reconnect the main desktop to the local console to try to restore mouse and keyboard input.
5. **UU Remote or ToDesk connects to the child session.** Sidetto can switch back to the main desktop automatically. You can also switch back manually from the child session assistant.
6. **You want to check a script's progress without clicking anything by accident.** Turn on View-only mode (观看模式) to watch the child session without sending it any mouse or keyboard input.

</td></tr></table>

## Download

**[GitHub Releases](https://github.com/RayFlows/Sidetto/releases)** · **[CNB mirror for China](https://cnb.cool/fouramstage/Sidetto)**

For Windows 10 or 11 x64, download the installer ending in `-Setup-x64.exe`. It includes the .NET runtime. Starting with v0.3.2, choose **English** in Setup to use Sidetto in English on first launch.

> SideStage became Sidetto in `v0.3.0`. The installer for that release is still called `SideStage-0.3.0-Setup-x64.exe`. If you're using an older version, choose Advanced settings → Check for updates (高级设置 → 立即检查更新). Once you've installed `v0.3.0`, reopen the app and check again for later releases. Your settings carry over.

<a id="usage"></a>

## Getting started

If Sidetto opens in Chinese after an upgrade, go to **高级设置 → Sidetto → 语言 / Language**, select **English**, then choose **立即重启** (Restart now). If a script is running in the child session, choose **稍后** (Later) to stay connected. Sidetto will switch to English the next time you open it.

1. Open Sidetto. If Child sessions (子会话功能) shows Disabled (未启用), click Enable (启用子会话).
2. Under Advanced settings → Sign-in credentials (高级设置 → 登录凭据), we recommend entering your **Windows account password** and clicking Save credentials (保存凭据). A Windows Hello PIN won't work here. Repeated failures can lock your account.
3. Return to the home screen and click Connect (连接). When the second desktop appears, open your script and the app it controls there.

We recommend running Sidetto as administrator. Managing startup apps in the child session and restoring the main desktop both require administrator access.

> [!WARNING]
> Both desktops use the same Windows account. Programs in the child session can access your files. **Never use the child session as a sandbox for untrusted software.**

## Q&A

1. **Will the programs in the session close when I close the Sidetto window?**\
   Yes, if you close the window while connected. Sidetto asks you to confirm first. Choosing Sign out and close (注销并关闭) ends all programs in the child session and discards unsaved work. To keep your programs open, choose Advanced settings → Disconnect (高级设置 → 断开连接) first. Back on the home screen, click × and choose Close window only (仅关闭窗口). The next time you open Sidetto, click Reconnect (重新连接) to return to the same session.

2. **Do I have to enter my password every time?**\
   Open Advanced settings → Sign-in credentials (高级设置 → 登录凭据), enter your Windows account name and password, and select Save credentials (保存凭据). Even if you normally sign in with a PIN, enter your account password here. Sidetto can use it the next time you connect. The credentials are stored locally in the current user's Windows Credential Manager. **They stay there after you uninstall Sidetto.**

3. **Will the main desktop lock? How many child sessions can I open at once?**\
   The main desktop stays unlocked. Each PC can have one active, connected child session at a time. The child session depends on the main session. Disconnecting Sidetto leaves the child session running. **Signing out of your Windows account on the main desktop** ends the child session as well. See Microsoft's [child sessions documentation](https://learn.microsoft.com/en-us/windows/win32/termserv/child-sessions).

4. **Can I use Windows Home?**\
   Microsoft's list of [editions that can host a regular Remote Desktop connection](https://learn.microsoft.com/en-us/windows-server/remote/remote-desktop-services/remotepc/remote-desktop-allow-access) includes Pro, Enterprise, and Education. Sidetto connects to a local child session. On Windows Home, it shows a yellow warning and still lets you try connecting. Whether you can sign in depends on your PC.

5. **Can scripts still capture windows with the monitor off?**\
   Keep Sidetto connected and minimize its window before turning off the monitor. If you also choose “Disconnect,” some scripts may stop receiving new frames.

6. **Why does right-clicking an app and choosing “Run as administrator” sometimes fail in the child session?**\
   In our comparison, Windows returned the logon flags `0x8120` when we signed in with the account password and `0x48120` when we used the main desktop's identity. The extra `0x40000` (`LOGON_NO_ELEVATION`) means elevation was unavailable for that sign-in. We observed these values on the machine we tested. To try a fresh sign-in, save your work in the child session, sign out of that session, then sign in with your Windows account password. Disconnecting and reconnecting resumes the original session. Saving the password lets you skip entering it again. Your account keeps the same administrator rights.

7. **Where can I find the logs?**\
   Open Advanced settings (高级设置), hover over the information icon beside Activity log (活动日志), and click the blue link in the tooltip.

8. **Why does my browser open on the main desktop when I launch it in the child session?**\
   Some browsers only let one session use a given profile at a time. This can also affect tools such as Codex with Computer Use. See [#25](https://github.com/RayFlows/Sidetto/issues/25).

9. **UU Remote or ToDesk connected to the child session. How do I get back to the main desktop?**\
   In the child session assistant, click Switch to main desktop… (恢复主桌面…) under UU Remote or ToDesk. Scripts may pause during the switch. The remote device can then control your main desktop. For automatic recovery, go to Advanced settings → Remote access. See [Remote connections and the main desktop](./docs/remote-desktop.md) (in Chinese).

> P.S. Some issues come from Windows RDP itself. Feel free to discuss solutions in [Issues](https://github.com/RayFlows/Sidetto/issues). [BetterGI](https://github.com/babalae/better-genshin-impact)'s desktop clone feature was a big inspiration for this project. We wanted to use it with other apps too, so we built a standalone tool. You may also find answers in [BetterGI's desktop clone documentation](https://www.bettergi.com/feats/command/session.html) or [the related BetterGI issues](https://github.com/babalae/better-genshin-impact/issues?q=is%3Aissue%20label%3A%E6%A1%8C%E9%9D%A2%E5%88%86%E8%BA%AB). Thanks to the BetterGI team. We love your scripts!

## Run from source

Install the .NET 10 SDK on Windows x64 and run these commands from the repository root. `global.json` specifies `10.0.400` as the starting version and also allows newer SDKs in the `10.0` series. You can run these three commands without installing PowerShell 7 separately.

```powershell
dotnet build Sidetto.slnx -c Release
dotnet test  Sidetto.slnx -c Release --no-build
dotnet run --project src/Sidetto.App -c Release --no-build
```
