<p align="center">
  <img src="./assets/branding/Sidetto.png" width="128" height="128" alt="" />
</p>

<h1 align="center">Sidetto</h1>

<p align="center"><a href="./README.md">简体中文</a> · English</p>

<p align="center">
  <a href="#download"><img alt="Windows 10 / 11 x64" src="https://img.shields.io/badge/platform-Windows%2010%20%2F%2011%20x64-1E9BFA?style=flat-square" /></a>
  <a href="https://github.com/RayFlows/Sidetto/releases"><img alt="Latest release, including prereleases" src="https://img.shields.io/github/v/release/RayFlows/Sidetto?include_prereleases&amp;sort=semver&amp;label=release&amp;style=flat-square&amp;color=1E9BFA" /></a>
  <a href="https://github.com/RayFlows/Sidetto/releases"><img alt="GitHub downloads" src="https://img.shields.io/github/downloads/RayFlows/Sidetto/total?style=flat-square&amp;logo=github&amp;label=downloads&amp;color=1E9BFA" /></a>
</p>
<p align="center">⭐ If Sidetto helps you, we'd appreciate a star! · QQ group 1140988147</p>

Sidetto uses an RDP loopback connection to open a local Windows child session in a regular window. Run your scripts inside that window and keep using the rest of your desktop as usual.

![Environment checks with Advanced settings open](./images/home.png)

If you've ever switched to a chat window to reply to a message and had a script start typing into it, you'll know why we built Sidetto. We wanted scripts to be able to capture windows, click and type without taking over the mouse or stealing focus, all without running a virtual machine.

![Opening Advanced settings in Sidetto, checking the scaling options and setting a custom resolution](./images/sidetto-tour.gif)

## What can I do with Sidetto?

1. **Keep using your PC while a script controls the mouse and keyboard.** Open the script and the app it controls in the same child session. The script can click, type and switch windows while you work on the main desktop.
2. **Check a script's progress without clicking anything by accident.** Press `Ctrl + Alt + W` to turn on Watch mode (观看模式). The picture keeps updating while Sidetto stops forwarding your mouse and keyboard input. Press the shortcut again to take control.
3. **Connect without typing your password every time.** Save your Windows account password under Advanced settings → Login credentials (高级设置 → 登录凭据). You can still use a PIN on the main desktop.
4. **Run apps as administrator in the child session.** On some PCs, signing in with the main desktop's identity prevents apps from requesting elevation. Save your work, sign out of the child session and sign back in with your Windows account password. See the Q&A below.
5. **Keep startup apps from opening twice.** Under Advanced settings → Child session startup apps (子会话启动项), choose which entries to skip, individually or in bulk. The main desktop keeps its usual startup settings.
6. **Fit the window on your desktop while keeping the resolution your script needs.** For example, run the child session at `1920 × 1080` and scale the picture down to fit a smaller window. You can also mute the child session independently of the main desktop.
7. **Leave programs open while you update Sidetto or close the window.** Choose Disconnect (断开连接) in Advanced settings. Once you're back on the home screen, you can close Sidetto. Choose Reconnect (重新连接) the next time you open it.
8. **Restore script input after disconnecting Windows Remote Desktop from another PC.** If the main session is still running, Sidetto can try to reconnect it to the local console so the child session receives clicks and keystrokes again. This requires administrator access and may make the main desktop visible on the PC's screen. If you locked the PC with `Win + L`, it stays locked.
9. **Get back to the main desktop when UU Remote or ToDesk connects to the child session.** Choose Restore main desktop (恢复主桌面…) in the assistant at the bottom right of the child desktop. If you minimized the assistant, click the Sidetto icon in that desktop's system tray. Sidetto needs to be running as administrator on the main desktop.
10. **Keep using your mouse while an AI tool controls a browser.** Run the tool, such as Codex with Computer Use, and the browser it controls in the child session. If both desktops use the same browser profile, the browser may open in only one session. See [#25](https://github.com/RayFlows/Sidetto/issues/25).

## Download

[GitHub Releases](https://github.com/RayFlows/Sidetto/releases) · [CNB mirror for China](https://cnb.cool/fouramstage/Sidetto)

For Windows 10 or 11 x64, download the installer ending in `-Setup-x64.exe`. It includes the .NET runtime.

**Already using SideStage? You can update in place.** SideStage became Sidetto in `v0.3.0`. The installer for that release is still called `SideStage-0.3.0-Setup-x64.exe` so older versions can find it. After updating, look for Sidetto in the Start menu. Your window size, login credentials and child session startup settings carry over.

If you're on a version older than `v0.3.0`, open Advanced settings and choose Check for updates now (立即检查更新). Once you've installed `v0.3.0`, reopen the app and check again for later releases.

## Getting started

1. **Check the Child sessions row (子会话功能) on the home screen.** If it says Disabled (未启用), click Enable child sessions (启用子会话). Windows may ask for administrator approval the first time.
2. **We recommend setting up Login credentials (登录凭据) in Advanced settings.** Enter your **Windows account password**, even if you normally sign in with a PIN. If you're unsure which you use, open the help link (怎么区分 PIN 和密码？忘了密码怎么办？). Windows checks the password each time you click Save credentials (保存凭据). Repeated failures can lock your account, so check the password before trying again.
3. **Return to the home screen and click Connect (连接).** If you haven't saved credentials, your first click opens the credentials page. To try signing in with your main desktop's identity, close settings, click Connect again and choose Connect directly (直接连接).
4. **Open your apps and scripts inside the child session.** If an app opens on the main desktop instead, it may allow only one instance per user account.

**A few things to keep in mind**

1. You can still try connecting when you see a yellow warning. We recommend running Sidetto as administrator. Managing child session startup apps and restoring the main desktop both require administrator access.
2. Both desktops use the same PC and Windows account. Programs in the child session can access your files. **Never use the child session as a sandbox for untrusted software.**
3. Disconnect before changing the resolution. Toggling Mute child session (静音子会话) reconnects once and leaves your programs open. You can change scaling, aspect ratio and game mouse mode while connected.

## Q&A

1. **Will my programs close if I close the Sidetto window?**

   To keep them open, choose Advanced settings → Disconnect (高级设置 → 断开连接), then close the window from the home screen. If you've already clicked ×, check the button in the confirmation dialog.

   | Button | What happens to your programs |
   | --- | --- |
   | Close window only (仅关闭窗口) | They stay open. Choose Reconnect next time. |
   | Disconnect and close (断开并关闭) | They stay open. Sidetto disconnects before closing the window. |
   | Sign out and close (注销并关闭) | **All programs in the child session close. Unsaved work is lost.** |

   If your script needs to keep capturing the screen or clicking, leave Sidetto connected and minimize it. A script can stall after you disconnect even though its process is still running.

2. **Where are my credentials stored? Does uninstalling Sidetto remove them?**

   They're stored locally in Windows Credential Manager for the current user. **They stay there after you uninstall Sidetto.** To remove them first, open Advanced settings → Login credentials and choose Delete saved credentials (删除已保存的凭据).

3. **Will my main desktop lock? How many child sessions can I open at once?**

   Connecting to a local child session leaves your main desktop unlocked. Each PC can have one active, connected child session at a time. **Signing out of your Windows account on the main desktop** ends the child session too. See Microsoft's [child sessions documentation](https://learn.microsoft.com/en-us/windows/win32/termserv/child-sessions).

4. **Can I use Windows Home?**

   You can try. Microsoft's list of [editions that can host a Remote Desktop connection](https://learn.microsoft.com/en-us/windows-server/remote/remote-desktop-services/remotepc/remote-desktop-allow-access) includes Pro, Enterprise and Education. Windows Home can't accept Windows Remote Desktop connections from other computers. Sidetto connects to a local child session, so it shows a yellow warning and still lets you try connecting. Whether you can sign in depends on your PC.

5. **Can scripts still capture windows with the monitor off?**

   Leave Sidetto connected, turn off the monitor for a short time, then turn it back on and check whether your script made progress. Results depend on how the app captures the screen. If the PC goes to sleep, the script pauses too.

6. **Why does “Run as administrator” sometimes fail in the child session?**

   If you chose Connect directly, save your work in the child session, choose Advanced settings → Sign out of child session (注销子会话…), set up login credentials and sign back in with your Windows account password. Disconnecting and reconnecting resumes the original sign-in.

   On our test PC, Windows returned the logon flags `0x8120` when we used the account password and `0x48120` when we used the main desktop's identity. The extra `0x40000` (`LOGON_NO_ELEVATION`) meant elevation was unavailable for that sign-in. Saving a password grants no additional administrator rights.

7. **Do I need to switch back to the main desktop every time I connect with UU Remote or ToDesk?**

   You can enable automatic recovery separately for each app. Both options are off by default. Run Sidetto as administrator on the main desktop and open Advanced settings → Remote connections and main desktop (远程连接与主桌面).

   **UU Remote.** Turn on 保持 UU 远程连接主桌面 to have Sidetto check where UU connects when you open a child session. If UU connects to the child session again after a restart or update, Sidetto will prompt you to switch back. Turn on 运行期间自动恢复 to handle that step automatically. Recovering while UU is running briefly disconnects UU.

   **ToDesk.** Turn on 运行期间自动恢复（实验版） for experimental automatic recovery. Each time ToDesk connects to the child session, Sidetto briefly disconnects from that session. Once ToDesk switches to the main desktop, Sidetto tries to reconnect to the same child session.

   Your programs stay open during recovery, but scripts may pause. To control the child session remotely for a while, pause automatic recovery from the main window or the assistant.

   **Using the assistant to switch back lets the remote device see and control your main desktop.** To prevent someone in the child session from doing this, open Advanced settings → Child session assistant (子会话助手) and turn off 允许从子会话恢复主桌面. This permission is on by default.

8. **Where can I find the logs?**

   In Advanced settings, hover over the “i” beside Activity log (活动日志) and click Open full log folder (打开完整日志文件夹).

P.S. Some issues come from Windows RDP itself. Feel free to discuss solutions in [Issues](https://github.com/RayFlows/Sidetto/issues). [BetterGI](https://github.com/babalae/better-genshin-impact)'s desktop clone feature was a big inspiration for this project. We wanted to use it with other apps too, so we built a standalone tool. You may also find answers in [BetterGI's desktop clone documentation](https://www.bettergi.com/feats/command/session.html) or [the related BetterGI issues](https://github.com/babalae/better-genshin-impact/issues?q=is%3Aissue%20label%3A%E6%A1%8C%E9%9D%A2%E5%88%86%E8%BA%AB). Thanks to the BetterGI team. We love your scripts!

## Run from source

Install the .NET 10 SDK on Windows x64 and run these commands from the repository root. `global.json` specifies `10.0.400` as the starting version and also allows newer SDKs in the `10.0` series. You can run these three commands without installing PowerShell 7 separately.

```powershell
dotnet build Sidetto.slnx -c Release
dotnet test  Sidetto.slnx -c Release --no-build
dotnet run --project src/Sidetto.App -c Release --no-build
```
