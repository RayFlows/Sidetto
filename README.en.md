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

![Sidetto main window with the main desktop account selected, showing options to connect to a child session, use View-only mode or open Account settings](./images/home.png)

If you've ever switched to a chat window to reply to a message and had a script start typing into it, you'll know why we built Sidetto. We wanted scripts to be able to capture windows, click and type without taking over the mouse or stealing focus, all without running a virtual machine.

## What can I do with Sidetto?

1. **Your auto-clicker clicks the wrong spot as soon as you move the mouse.**\
   Open the auto-clicker and the app it controls in the child session. You can keep using your mouse on the main desktop.

2. **Your script loses track of the game when another window covers it.**\
   Run the game and the script together in the child session. You can browse the web or watch a video on the main desktop without blocking the script's view.

3. **You have to switch to 1920 × 1080 every time you run a script, then switch back.**\
   Set the child session's resolution once before connecting. Your main desktop keeps its usual resolution.

4. **AI tools such as Codex with Computer Use take over your mouse and browser.**\
   Open the tool and the browser it controls in the child session so you can keep using your mouse on the main desktop. If both desktops use the same browser profile, the browser may only open in one session. See [#46](https://github.com/RayFlows/Sidetto/issues/46).

#### ▶︎ If you've used Windows child sessions before, you may have run into these issues

<table><tr><td>

1. **You have to enter your password every time you connect.** Sidetto can save your login credentials and use them automatically the next time you connect.
2. **You can't run apps as administrator in the child session.** Sidetto lets you sign in to the child session with your Windows account password. See question 6 in the [Q&A](#qa).
3. **Your startup apps open a second time when you sign in to the child session.** Select the account on the home screen and go to Account settings → Startup apps. For a separate account, click Load startup apps. You don't need to connect first. Once you've loaded the list with the saved password, you can choose to load it automatically whenever you open this tab. Turn individual apps or all of them on or off, or restore the original settings. Apps still start as usual when you sign in to Windows directly.
4. **Your script stops responding to clicks and keystrokes after you disconnect from Windows Remote Desktop.** When you use the main desktop account, Sidetto can automatically reconnect the main desktop to the local console to try to restore mouse and keyboard input.
5. **UU Remote or ToDesk connects to the child session.** When you use the main desktop account, Sidetto can switch back to the main desktop automatically. You can also switch back manually from the child session assistant.
6. **You want to check a script's progress without clicking anything by accident.** Turn on View-only mode (观看模式) to watch the child session without sending it any mouse or keyboard input.

</td></tr></table>

## Download

**[GitHub Releases](https://github.com/RayFlows/Sidetto/releases)** · **[CNB mirror for China](https://cnb.cool/fouramstage/Sidetto)**

For Windows 10 or 11 x64, download the installer ending in `-Setup-x64.exe`. It includes the .NET runtime. Starting with v0.3.2, choose **English** in Setup to use Sidetto in English on first launch.

> SideStage became Sidetto in `v0.3.0`. The installer for that release is still called `SideStage-0.3.0-Setup-x64.exe`. If you're using an older version, choose Advanced settings → Check for updates (高级设置 → 立即检查更新). Once you've installed `v0.3.0`, reopen the app and check again for later releases. Your settings carry over.

<a id="usage"></a>

## Getting started

If Sidetto opens in Chinese after an upgrade, go to **通用设置 → 语言 / Language**, select **English**, then choose **立即重启** (Restart now). If a script is running in the child session, choose **稍后** (Later) to stay connected. Sidetto will switch to English the next time you open it.

1. Open Sidetto on the main desktop and approve the Windows prompt. **Sidetto needs administrator access under your current Windows account.** If you cancel or use a different administrator account, the main window won't open.
2. Open System check (环境检查). If Child sessions (子会话功能) shows Disabled (未启用), click Enable (启用子会话).
3. Sidetto uses the main desktop account by default. You can also select Add separate account (添加独立账户) to give the child session its own app settings and sign-ins. Each main desktop account can create up to two separate accounts: one administrator account and one standard account. Under Account settings → Sign-in & account (账户设置 → 登录与账户), enter that account's **Windows password** and click Save credentials (保存凭据) if you want Sidetto to remember it. A Windows Hello PIN won't work here. Repeated failures can lock your account.
4. Return to Desktop (桌面) and click Connect to a child session (连接子会话). When the second desktop appears, open your script and the app it controls there.

Separate accounts have their own connection settings, app settings and sign-ins. To let tools in the child session work on an existing project, open Shared workspace (共享工作区) on the home screen and choose the project folder. If access is missing, Sidetto lists the folder and the accounts that need access before asking you to approve; those accounts can then read, edit and delete files in the folder. You can also drag files or folders into the shared workspace and choose to copy or move them.

Once Sidetto is installed, the assistant opens by default when you connect with either type of account. Open Sidetto again inside the child session to bring it back without another administrator prompt. You can turn this off under Account settings → Assistant. With the preview in focus, use Ctrl + Alt + S for settings, Ctrl + Alt + W for View-only mode and Ctrl + Alt + G for Relative mouse. On the home screen, Ctrl + Alt + S opens General settings. When you switch to another app, Sidetto leaves these shortcuts to that app.

After a separate account's first sign-in, you can manage its personal startup apps from the main desktop. If you've saved the password for that account, you won't have to enter it again. You can also make changes in the child session's assistant. You can also turn the account's own standard logon tasks on or off. The lists may differ because each account has its own apps, personal startup entries and permissions to view scheduled tasks.

> [!WARNING]
> By default, both desktops use the same Windows account, so programs in the child session can access your files. **Never use the child session as a sandbox for untrusted software**, even with a separate account.

## Q&A

1. **Will the programs in the session close when I close the Sidetto window?**\
   By default, Sidetto asks what to do when you click × on the session window after the desktop is ready. To keep a script controlling the desktop, choose **Hide window** (隐藏窗口). Click **Enter session** (进入子会话) on the home screen to return. **Disconnect** (断开连接) leaves apps open, but scripts that rely on mouse or keyboard input may pause. **Sign out** (注销子会话) closes all apps in the child session and discards unsaved work. A remembered choice applies to all accounts. To restore the prompt, go to **General settings → When closing the session window → Ask every time**.

   If a child session is running, closing the home screen brings up a separate prompt. **Keep session and exit** (保留子会话并退出) disconnects you. Click **Reconnect** the next time you open Sidetto to return. **Sign out and exit** (注销并退出) closes all apps in the child session. **Cancel** keeps Sidetto open.

2. **Do I have to enter my password every time?**\
   Under Account settings → Sign-in & account (账户设置 → 登录与账户), enter your Windows password and select Save credentials (保存凭据). Even if you normally sign in with a PIN, enter your account password here. Sidetto stores each account's credentials separately in the current user's Windows Credential Manager. Uninstalling keeps accounts and credentials by default. If you choose to delete a separate account, Sidetto also removes its saved credentials.

3. **Will the main desktop lock? How many child sessions can I open at once?**\
   The main desktop stays unlocked. Each PC can have one active, connected child session at a time. The child session depends on the main session. Disconnecting Sidetto leaves the child session running. **Signing out of your Windows account on the main desktop** ends the child session as well. See Microsoft's [child sessions documentation](https://learn.microsoft.com/en-us/windows/win32/termserv/child-sessions).

4. **Can I use Windows Home?**\
   Microsoft's list of [editions that can host a regular Remote Desktop connection](https://learn.microsoft.com/en-us/windows-server/remote/remote-desktop-services/remotepc/remote-desktop-allow-access) includes Pro, Enterprise, and Education. Sidetto connects to a local child session. On Windows Home, it shows a yellow warning and still lets you try connecting. Whether you can sign in depends on your PC.

5. **Can scripts still capture windows with the monitor off?**\
   Keep Sidetto connected and minimize its window before turning off the monitor. If you also choose “Disconnect,” some scripts may stop receiving new frames.

6. **Why does right-clicking an app and choosing “Run as administrator” sometimes fail in the child session?**\
   In our comparison, Windows returned the logon flags `0x8120` when we signed in with the account password and `0x48120` when we used the main desktop's identity. The extra `0x40000` (`LOGON_NO_ELEVATION`) means elevation was unavailable for that sign-in. We observed these values on the machine we tested. To try a fresh sign-in, save your work in the child session, sign out of that session, then sign in with your Windows account password. Disconnecting and reconnecting resumes the original session. Saving the password lets you skip entering it again. Your account keeps the same administrator rights.

7. **Where can I find the logs?**\
   Open Activity log (活动日志) in the sidebar. For the log files, hover over the information icon next to the filters and click Open log folder in the tooltip.

8. **Why does my browser open on the main desktop when I launch it in the child session?**\
   When both desktops share a browser profile, an existing browser process may open the new window on its own desktop. This can also happen when you use Codex with Computer Use.

   To use the browser on both desktops, try connecting with a separate Windows account. If a child session is already running, save your work and sign out of that session first. On the home screen, select an existing separate account or click **Add separate account**. Each account has its own browser profile, so you may need to sign in to websites again. If Windows rejects the separate account, you can use the main desktop account for now. See [#46](https://github.com/RayFlows/Sidetto/issues/46).

9. **UU Remote or ToDesk connected to the child session. How do I get back to the main desktop?**\
   With the main desktop account, click Switch to main desktop… (恢复主桌面…) under UU Remote or ToDesk in the child session assistant. Scripts may pause during the switch. The remote device can then control your main desktop. For automatic recovery, go to Account settings → Assistant. See [Remote connections and the main desktop](./docs/remote-desktop.md) (in Chinese). Remote recovery isn't available for separate accounts.

10. **Q: What are the limits of a separate account, and what should I know before deleting one?**\
    **A:** A separate account has its own app settings and sign-ins, but it's not a sandbox; don't use it to run untrusted programs. On some PCs, Windows may still refuse separate-account sign-in, and remote recovery is available only with the main desktop account. If a standard account can't unlock its session after you disconnect, try Allow Remote Desktop sign-in under Account settings → Sign-in & account. Before deleting a separate account, save your work and sign out of its child session, then use Manage account under Account settings → Sign-in & account. Deleting it removes the Windows account and the password Sidetto saved for it, but keeps the user folder; encrypted files may no longer be accessible, so back them up first. Uninstalling keeps separate accounts by default and also offers to delete them.

To report a bug, select **System check → Copy specs and report**, then paste into **Windows specifications** on GitHub. Sidetto copies only your Windows edition, version and full OS build. Review and submit the report yourself.

> P.S. Some issues come from Windows RDP itself. Feel free to discuss solutions in [Issues](https://github.com/RayFlows/Sidetto/issues). [BetterGI](https://github.com/babalae/better-genshin-impact)'s desktop clone feature was a big inspiration for this project. We wanted to use it with other apps too, so we built a standalone tool. You may also find answers in [BetterGI's desktop clone documentation](https://www.bettergi.com/feats/command/session.html) or [the related BetterGI issues](https://github.com/babalae/better-genshin-impact/issues?q=is%3Aissue%20label%3A%E6%A1%8C%E9%9D%A2%E5%88%86%E8%BA%AB). Thanks to the BetterGI team. We love your scripts!

## Run from source

Install the .NET 10 SDK on Windows x64 and run these commands from the repository root. `global.json` specifies `10.0.400` as the starting version and also allows newer SDKs in the `10.0` series. You can run these three commands without installing PowerShell 7 separately.

```powershell
dotnet build Sidetto.slnx -c Release
dotnet test --solution Sidetto.slnx -c Release --no-build
dotnet run --project src/Sidetto.App -c Release --no-build
```
