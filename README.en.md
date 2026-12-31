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

1. **AI tools such as Codex with Computer Use take over your mouse and browser.**\
   Open the tool and the browser it controls in the child session so you can keep using your mouse on the main desktop. To use the same browser on both desktops at once, connect to the child session with a separate Windows account. Each account has its own browser profile and sign-ins.

2. **Your script loses track of the game when another window covers it.**\
   Run the game and the script together in the child session. You can browse the web or watch a video on the main desktop without blocking the script's view.

3. **Some automated UI tests need to run in the foreground, switching between windows and taking over your mouse.**\
   Run the test script and the app under test in the child session so you can keep working on your main desktop.

4. **Your auto-clicker clicks the wrong spot as soon as you move the mouse.**\
   Open the auto-clicker and the app it controls in the child session. You can keep using your mouse on the main desktop.

5. **An app needs a specific resolution, but you don't want to change your main display's resolution.**\
   Set a custom resolution for the child session and let Sidetto scale the picture to fit the window. Your main desktop keeps its usual resolution.

#### ▶︎ If you've used Windows child sessions before, you may have run into these issues

<table><tr><td>

1. **You have to enter your password every time you connect.** Sidetto can save your login credentials and use them automatically the next time you connect.
2. **You can't run apps as administrator in the child session.** Sidetto lets you sign in to the child session with your Windows account password. See question 6 in the [Q&A](#qa).
3. **Some apps won't open in the child session if they're already running on your main desktop, and vice versa.** Sidetto lets you sign in to the child session with a separate Windows account. Each account has its own app settings and sign-ins.
4. **Your startup apps open a second time when you sign in to the child session.** Sidetto lets you manage startup apps separately for the child session. Apps you turn off here still start as usual when you sign in to Windows directly.
5. **You can't copy and paste between the two desktops.** Turn on Share clipboard (共享剪贴板) in Sidetto to copy and paste between them, or turn it off to keep the clipboards separate.
6. **You can still hear audio from the child session on your main desktop.** Just turn on Mute playback (静音播放) in Sidetto.
7. **Your script stops responding to clicks and keystrokes after you disconnect from Windows Remote Desktop.** When you use the main desktop account, Sidetto can automatically reconnect the main desktop to the local console to try to restore mouse and keyboard input.
8. **UU Remote or ToDesk connects to the child session.** When you use the main desktop account, Sidetto can switch back to the main desktop automatically. You can also switch back manually from the child session assistant.
9. **You want to check a script's progress without clicking anything by accident.** Turn on View-only mode (观看模式) to watch the child session without sending it any mouse or keyboard input.

</td></tr></table>

## Download

**[GitHub Releases](https://github.com/RayFlows/Sidetto/releases)** · **[CNB mirror for China](https://cnb.cool/fouramstage/Sidetto)**

For Windows 10 or 11 x64, download the installer ending in `-Setup-x64.exe`. It includes the .NET runtime.

You can choose Simplified Chinese or English during installation. To switch languages later, go to General settings → Language (通用设置 → 语言 / Language) and restart Sidetto.

> If you're looking for SideStage, you're in the right place. It was renamed Sidetto in `v0.3.0`. If you're using an older version, choose Advanced settings → Check for updates (高级设置 → 立即检查更新). Once you've installed `v0.3.0`, reopen the app and check again for later releases. Your settings carry over.

<a id="usage"></a>

## Getting started

To connect to another Windows PC, open **Tools → Remote Desktop**. Enter the hostname or IP address, port (default 3389), username, optional domain and password. The remote desktop opens in a separate window. Turn on two-way clipboard sharing or relative mouse mode as needed, then select **Reconnect** to apply changes. Remote policies can restrict either clipboard direction. After disconnecting, enter the password again.

### Use a local child session

1. Open Sidetto on the main desktop and approve the Windows prompt. **Sidetto needs administrator access under your current Windows account.** If you cancel or use a different administrator account, the main window won't open.
2. Open System check (环境检查). If Child sessions (子会话功能) shows Disabled (未启用), click Enable (启用子会话).
3. By default, Sidetto uses your main desktop account, so you can keep using your existing app settings and sign-ins. To keep app data separate on the two desktops, click Add separate account (添加独立账户).
4. Go to Main desktop → Account settings → Sign-in & account (主桌面账户 → 账户设置 → 登录与账户). Enter your Windows account password, not your PIN, and click Save credentials (保存凭据). You can also save the password when you add a separate account. If you haven't saved your main desktop password, System check shows “Not saved”.
5. Return to Desktop (桌面) and click Connect to a child session (连接子会话). When the second desktop appears, open the apps you want to use there.

Separate accounts have their own connection settings, app settings and sign-ins. To let tools in the child session work on an existing project, open Shared workspace (共享工作区) on the home screen and choose the project folder. If access is missing, Sidetto lists the folder and the accounts that need access before asking you to approve; those accounts can then read, edit and delete files in the folder. You can also drag files or folders into the shared workspace and choose to copy or move them.

Once Sidetto is installed, the assistant opens by default when you connect with either type of account. To reopen the assistant, launch Sidetto again inside the child session. To stop it from opening automatically, go to Account settings → Assistant.

With the session window in focus, use Ctrl + Alt + S for settings, Ctrl + Alt + W for View-only mode and Ctrl + Alt + G for Relative mouse. When you switch to another app, Sidetto leaves these shortcuts to that app.

On the home screen, press Ctrl + Alt + S to open General settings. To try the new look, choose Parchment under Home theme. The shortcut keeps you on the current page while you enter credentials, add an account or change its type.

After a separate account's first sign-in, you can manage its personal startup apps from the main desktop. If you've saved the password for that account, you won't have to enter it again. You can also make changes in the child session's assistant. Separate accounts can turn their own standard logon tasks on or off. The lists may differ because each account has its own apps, personal startup entries and permissions to view scheduled tasks. For details, see [Startup apps in child sessions](./src/Sidetto.App/Features/Startup/README.md) (in Chinese).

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
   We've heard from a Windows Home user who signed in with a separate account. Microsoft's [list of Remote Desktop host editions](https://learn.microsoft.com/en-us/windows-server/remote/remote-desktop-services/remotepc/remote-desktop-allow-access) covers connections from other PCs. Sidetto connects to a child session on the same PC.

   **System check** now has one row for each account type. On the same Windows 11 25H2 virtual machine, a separate account couldn't sign in on `26200.9457` but worked on `26200.9974`. We haven't tested every build in between. If you see **May not work**, you can still try connecting. Hover over the warning for details or share your results in [#46](https://github.com/RayFlows/Sidetto/issues/46).

5. **Can scripts still capture windows with the monitor off?**\
   Keep Sidetto connected and minimize its window before turning off the monitor. If you also choose “Disconnect,” some scripts may stop receiving new frames.

6. **Why does right-clicking an app and choosing “Run as administrator” sometimes fail in the child session?**\
   In our comparison, Windows returned the logon flags `0x8120` when we signed in with the account password and `0x48120` when we used the main desktop's identity. The extra `0x40000` (`LOGON_NO_ELEVATION`) means elevation was unavailable for that sign-in. We observed these values on the machine we tested. To try a fresh sign-in, save your work in the child session, sign out of that session, then sign in with your Windows account password. Disconnecting and reconnecting resumes the original session. Saving the password lets you skip entering it again. Your account keeps the same administrator rights.

7. **I clicked Connect and ended up back on the home page. What went wrong?**\
   Click FAQ next to the message. If you got in once but couldn’t unlock the desktop after reconnecting, the steps are different from those for a failed first sign-in.

   Click View errors to see what Windows reported. If you tried several times, switch to All and look for the same attempt number (such as `#2`). When reporting an issue, include the account type, whether you clicked Connect or Reconnect, and the error code from that attempt.

   You can also open Activity log in the sidebar. For the log files, hover over the “i” next to the filters and click Open log folder.

8. **Why does my browser open on the main desktop when I launch it in the child session?**\
   When both desktops share a browser profile, an existing browser process may open the new window on its own desktop. This can also happen when you use Codex with Computer Use.

   To use the browser on both desktops, try connecting with a separate Windows account. If a child session is already running, save your work and sign out of that session first. On the home screen, select an existing separate account or click **Add separate account**. Each account has its own browser profile, so you may need to sign in to websites again. If Windows rejects the separate account, you can use the main desktop account for now. See [#46](https://github.com/RayFlows/Sidetto/issues/46).

9. **UU Remote or ToDesk connected to the child session. How do I get back to the main desktop?**\
   With the main desktop account, click Switch to main desktop… (恢复主桌面…) under UU Remote or ToDesk in the child session assistant. Scripts may pause during the switch. The remote device can then control your main desktop. For automatic recovery, go to Account settings → Assistant. See [Remote connections and the main desktop](./docs/remote-desktop.md) (in Chinese). Remote recovery isn't available for separate accounts.

10. **What are the limits of a separate account, and what should I know before deleting one?**\
    On some PCs running older versions of Windows, you may not be able to sign in with a separate account (see [#46](https://github.com/RayFlows/Sidetto/issues/46)). Remote recovery is available only with the main desktop account. If you can't unlock a standard account's session after disconnecting, check Allow Remote Desktop sign-in under Account settings → Sign-in & account. To delete a separate account, save your work, sign out of its child session, then go to Account settings → Sign-in & account → Manage account. **Deleting a separate account also deletes the corresponding local Windows account.** Sidetto removes its saved password as well. The user folder stays on disk, but you may lose access to encrypted files, so back them up first. When you uninstall Sidetto, you can choose to delete separate accounts or keep them (the default).

If something goes wrong, [open an issue](https://github.com/RayFlows/Sidetto/issues/new/choose) and tell us what you clicked and what happened. Screenshots are welcome. To include your Windows version, click the version number in **System check** to copy it. If you used AI to prepare your report, choose **AI-assisted feedback**.

> P.S. Some issues come from Windows RDP itself. Feel free to discuss solutions in [Issues](https://github.com/RayFlows/Sidetto/issues). [BetterGI](https://github.com/babalae/better-genshin-impact)'s desktop clone feature was a big inspiration for this project. We wanted to use it with other apps too, so we built a standalone tool. You may also find answers in [BetterGI's desktop clone documentation](https://www.bettergi.com/feats/command/session.html) or [the related BetterGI issues](https://github.com/babalae/better-genshin-impact/issues?q=is%3Aissue%20label%3A%E6%A1%8C%E9%9D%A2%E5%88%86%E8%BA%AB). Thanks to the BetterGI team. We love your scripts!

## Run from source

Install the .NET 10 SDK on Windows x64 and run these commands from the repository root. You only need the SDK to build Sidetto from source, not to run the app from the installer. `global.json` specifies `10.0.400` as the starting version and also allows newer SDKs in the `10.0` series. You can run these three commands without installing PowerShell 7 separately.

```powershell
dotnet build Sidetto.slnx -c Release
dotnet test --solution Sidetto.slnx -c Release --no-build
dotnet run --project src/Sidetto.App -c Release --no-build
```
