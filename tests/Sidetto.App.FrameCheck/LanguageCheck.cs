/*
 * 文件职责：用隔离设置和模拟会话生成双语窗口对照图。各窗口只绘制自身控件，不读取桌面像素。
 */
using Microsoft.Win32;
using Sidetto.Windows.Platform.Windows;
using Sidetto.Windows.RemoteDesktop;
using System.Drawing.Imaging;
using System.Net.Http;

namespace Sidetto.App.FrameCheck;

internal static class LanguageCheck
{
    internal const string RestartCheck = "SIDETTO_FRAMECHECK_RESTART";

    /// <summary>每种语言单独启动一次，覆盖首屏、两种侧栏、助手和安装维护窗口。</summary>
    internal static int Run(string language, string output)
    {
        var directory = Directory.CreateDirectory(output);
        var temp = Directory.CreateTempSubdirectory("Sidetto-Language-");
        Guid id = Guid.NewGuid();
        string key = SettingsKey(id);
        try
        {
            var windows = System.Globalization.CultureInfo.CurrentUICulture;
            DisplayLanguage.Save(key, language);
            DisplayLanguage.Apply(DisplayLanguage.Read(key));
            if (DisplayLanguage.IsEnglish != (language == "en-US")) throw new InvalidOperationException("语言选择失效。");
            if (DisplayLanguage.ChangesInterface("system") != (DisplayLanguage.Resolve("system", windows) != language))
                throw new InvalidOperationException("跟随系统时误用了应用当前的语言。");
            using var http = new HttpClient();
            bool outside = false;
            var feed = new ReleaseUpdateFeed(http, "0.3.2", null);
            var inventory = new StartupInventory(Path.Combine(temp.FullName, "StartupInventory"));
            var sample = new StartupEntry("CurrentUser", "Example", "Run (Registry64)", Fingerprint: "test", WindowsEnabled: true);
            inventory.Remember(new(StartupInventory.Schema, DateTimeOffset.Now, [sample], []), sample);
            using var window = new ParchmentPreviewForm(new WindowsChildSessionCredentialStore(temp.Name), temp.FullName,
                pollSessions: false, sessionInspector: new Program.FirstUseSessions(), settingsKey: key,
                updateFeed: feed, readRemoteApps: () => new(true, true, true), startupInventory: inventory)
            {
                ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(70, 80),
                SettingsWorkArea = bounds => outside ? Rectangle.Inflate(bounds, 900, 100) : Program.RightEdge(bounds)
            };
            Program.DrainLogOnDispose(window);
            window.Size = window.MinimumSize;
            window.Show();
            window.DisplayPrivilegeCheck(true);
            void Save(Control control, string name)
            {
                Settle();
                using var bitmap = new Bitmap(control.Width, control.Height);
                control.DrawToBitmap(bitmap, new Rectangle(Point.Empty, bitmap.Size));
                if (control == window)
                {
                    // DrawToBitmap 会把原生预览画到首页上方。按实际叠放顺序重画位于前景的首页。
                    var home = Children(window).OfType<PaperSurface>().Single();
                    var origin = window.PointToClient(home.PointToScreen(Point.Empty));
                    home.DrawToBitmap(bitmap, new Rectangle(origin, home.Size));
                    if (home.HorizontalScroll.Visible) throw new InvalidOperationException($"{name} 出现横向滚动条。");
                }
                bitmap.Save(Path.Combine(directory.FullName, $"{language}-{name}.png"), ImageFormat.Png);
            }
            Save(window, "home");
            var controls = Children(window).ToArray();
            var advanced = controls.OfType<Button>().Single(b => b.Text == UiText.Advanced);
            advanced.PerformClick();
            Save(window, "inside");
            int initial = window.DeviceDpi;
            foreach (int dpi in new[] { 120, 144, 192, initial })
            {
                HomeDpiCycleCheck.SetDpi(window, dpi);
                window.Size = window.MinimumSize;
                if (window.DeviceDpi != dpi) throw new InvalidOperationException("未收到 DPI 变化。");
                Save(window, $"inside-{dpi}");
            }
            var back = controls.OfType<Button>().Single(b => b.AccessibleName == UiText.BackAdvanced);
            var drawer = back.Parent!.Parent!.Parent!;
            var selector = controls.OfType<PaperComboBox>().Single(c => c.AccessibleName == UiText.Language);
            if (selector.SelectedIndex != (language == "en-US" ? 2 : 1)) throw new InvalidOperationException("语言下拉框未还原。");
            outside = true;
            window.Left += 2;
            Settle();
            if (selector.FindForm() is not SettingsWing wing) throw new InvalidOperationException("侧栏未向外展开。");
            Save(wing, "outside");
            window.Height = window.LogicalToDeviceUnits(820);
            var page = controls.OfType<Panel>().Single(p => p.AutoScroll && p.Contains(selector));
            page.ScrollControlIntoView(selector.Parent!);
            Save(drawer, "language");
            page.AutoScrollPosition = new Point(0, page.DisplayRectangle.Height);
            Save(drawer, "updates");
            foreach (var (name, title) in new[] { ("hotkeys", UiText.GlobalShortcuts), ("remote", UiText.RemoteAccess),
                ("assistant-settings", UiText.Assistant), ("appearance", UiText.Appearance), ("credentials", UiText.Credentials),
                ("startup", UiText.StartupApps) })
            {
                var entry = controls.OfType<SettingsActionRow>().Single(b => page.Contains(b) && b.Text == title);
                page.ScrollControlIntoView(entry);
                entry.PerformClick();
                if (!back.Visible) throw new InvalidOperationException(title);
                Save(drawer, name);
                if (name == "hotkeys")
                {
                    // 只模拟行尾状态，不占用用户的组合键。
                    var rows = Children(drawer).OfType<SettingsActionRow>().Where(r => r.Visible).ToArray();
                    foreach (var (action, value) in new[] { (UiText.OpenAdvanced, UiText.ShortcutTaken),
                        (UiText.ToggleWatch, UiText.ChildShortcutUnavailable), (UiText.ToggleGameMouse, UiText.DuplicateShortcut) })
                    {
                        var row = rows.Single(r => r.Text == action);
                        row.SetEditableValue(value, Color.FromArgb(153, 46, 40), value);
                        using var graphics = row.CreateGraphics();
                        int Width(string text) => TextRenderer.MeasureText(graphics, text, row.Font, Size.Empty,
                            TextFormatFlags.NoPadding | TextFormatFlags.SingleLine).Width;
                        if (Width(action) + row.LogicalToDeviceUnits(8) + Width(value) > PaperFieldSurface.Content(row).Width)
                            throw new InvalidOperationException($"快捷键状态显示不全：{action} {value}");
                    }
                    Save(drawer, "hotkeys-conflict");
                }
                if (name == "remote")
                {
                    var scroll = Children(drawer).OfType<Panel>().Single(p => p.Visible && p.AutoScroll &&
                        Children(p).OfType<RemoteAppIcon>().Any());
                    scroll.AutoScrollPosition = new Point(0, scroll.DisplayRectangle.Height);
                    Save(drawer, "remote-bottom");
                }
                back.PerformClick();
            }
            page.ScrollControlIntoView(selector);
            int original = selector.SelectedIndex;
            int target = language == "en-US" ? 1 : 2;
            string next = language == "en-US" ? "zh-CN" : "en-US";
            ChooseLanguage(window, selector, target, false, Save);
            Settle();
            if (window.IsDisposed || window.LanguageRestartRequested || DisplayLanguage.Read(key) != next ||
                System.Globalization.CultureInfo.CurrentUICulture.Name != language)
                throw new InvalidOperationException("切换语言未保存，或影响了当前窗口。");
            selector.SelectedIndex = original;
            if (DisplayLanguage.Read(key) != language) throw new InvalidOperationException("未还原当前显示语言。");
            CheckConnection(window, Save);
            using var assistant = new AssistantWindow(7, _ => throw new InvalidOperationException());
            assistant.UpdateStatus(new(UiText.Connected, UiText.StreamingChild, UiText.NoRemote, true, true,
                false, true, "", UiText.AwaitingReconnect));
            Save(assistant, "assistant");
            assistant.ShutDown();
            using var help = new CredentialPasswordHelp();
            help.Show();
            Save(help, "password");
            using var dialog = new PaperDialog("Sidetto", string.Format(UiText.SignOutId, 7), UiText.SignOutDetail);
            dialog.AddConfirmation(UiText.SignOutChild);
            dialog.Show();
            Save(dialog, "signout");
            var location = new Uri("https://example.invalid/");
            var offer = new ReleaseOffer(ReleaseVersion.Parse("0.3.2")!, location, File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "v0.3.2.md")),
                [new(true, location), new(false, location)]);
            using var update = new ReleaseUpdateWindow(ReleaseVersion.Parse("0.3.1")!, offer, (_, _, _) => throw new InvalidOperationException(),
                _ => throw new InvalidOperationException(), () => { }, default);
            update.Show();
            Save(update, "update");
            var notes = Children(update).OfType<ReleaseNotesFrame>().Single();
            var text = Children(notes).OfType<Label>().Single().Text;
            if (text.Contains("## English") || text.Contains("What's new since") != DisplayLanguage.IsEnglish ||
                text.Contains("自 v0.3.1 正式版以来的更新") == DisplayLanguage.IsEnglish)
                throw new InvalidOperationException("更新窗口未按当前界面语言显示发行说明。");
            using var repair = new RepairWindow(feed, new UpdatePreferences(key), registration: key);
            repair.Show();
            Save(repair, "repair");
            Console.WriteLine($"{language} {window.DeviceDpi} DPI {window.MinimumSize}");
            // 模拟远控恢复期间切换语言。重启应取消后续重连，且只出现一次确认。
            var remote = (RemoteControlCoordinator)typeof(ParchmentPreviewForm)
                .GetField("_remoteControl", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .GetValue(window)!;
            typeof(RemoteControlCoordinator).GetProperty(nameof(remote.Progress),
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .SetValue(remote, PreviewProgress.RestoreToDesk);
            using (var instance = DesktopInstance.TryAcquire(InstanceName(id)) ?? throw new InvalidOperationException())
            {
                instance.Listen(() => throw new InvalidOperationException("重启唤回了旧窗口。"));
                window.BeginInvoke(() => ChooseLanguage(window, selector, target, true, Save));
                Application.Run(window);
                if (!window.IsDisposed || !window.LanguageRestartRequested || remote.Active || DisplayLanguage.Read(key) != next)
                    throw new InvalidOperationException("重启未按顺序取消重连、关闭窗口并保存新语言。");
            }
            CheckRelaunch(id);
            DisplayLanguage.Apply(DisplayLanguage.Read(key));
            if (inventory.Cached() != null) throw new InvalidOperationException("沿用了旧语言的启动项快照。");
            using var reopened = new ParchmentPreviewForm(new WindowsChildSessionCredentialStore(temp.Name), temp.FullName,
                pollSessions: false, sessionInspector: new Program.FirstUseSessions(), settingsKey: key, updateFeed: feed,
                readRemoteApps: () => new(false, false, false));
            Program.DrainLogOnDispose(reopened);
            reopened.Show();
            var restored = Children(reopened).OfType<PaperComboBox>().Single(c => c.AccessibleName == UiText.Language);
            if (restored.SelectedIndex != (next == "en-US" ? 2 : 1) ||
                !Children(reopened).Any(c => c.Text == (next == "en-US" ? "Connect" : "连接")))
                throw new InvalidOperationException("重新打开后未显示所选语言。");
            return 0;
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(key, false);
            temp.Delete(true);
        }
    }

    /// <summary>正式窗口使用的单实例事件和用户设置都换成本次验收专用的名字。</summary>
    private static string SettingsKey(Guid id) => $@"Software\Sidetto.FrameCheck\Language-{id:N}";

    /// <summary>两个验收进程使用同一个事件，和当前安装目录的窗口相互独立。</summary>
    private static string InstanceName(Guid id) => DesktopInstance.Name($"FrameCheck-{id:N}", AppContext.BaseDirectory);

    /// <summary>只允许普通权限的验收宿主重启自身，避免误启动开发目录里的主程序。</summary>
    private static void CheckRelaunch(Guid id)
    {
        if (StartupElevation.IsAdministrator() || Path.GetFileName(Environment.ProcessPath) != "Sidetto.App.FrameCheck.exe")
        {
            Console.WriteLine("跳过跨进程重启，需普通权限的 FrameCheck.exe。");
            return;
        }
        using var ready = new EventWaitHandle(false, EventResetMode.AutoReset, InstanceName(id) + ".Ready");
        Environment.SetEnvironmentVariable(RestartCheck, id.ToString("N"));
        try { DesktopRestart.Reopen(standard: true); }
        finally { Environment.SetEnvironmentVariable(RestartCheck, null); }
        if (!ready.WaitOne(TimeSpan.FromSeconds(5))) throw new TimeoutException("新进程未接手单实例事件。");
        Console.WriteLine("新进程已接手单实例事件。");
    }

    /// <summary>普通启动参数保留下来时，新进程读取同一份临时配置，再打开测试窗口。</summary>
    internal static int Reopen(Guid id)
    {
        using var instance = DesktopInstance.TryAcquire(InstanceName(id));
        if (instance == null || !EventWaitHandle.TryOpenExisting(InstanceName(id) + ".Ready", out var ready)) return 1;
        using (ready)
        {
            string choice = DisplayLanguage.Read(SettingsKey(id));
            if (choice == DisplayLanguage.SystemDefault) return 1;
            DisplayLanguage.Apply(choice);
            var temp = Directory.CreateTempSubdirectory("Sidetto-Reopen-");
            try
            {
                using var client = new HttpClient();
                using var window = new ParchmentPreviewForm(new WindowsChildSessionCredentialStore(temp.Name), temp.FullName,
                    pollSessions: false, sessionInspector: new Program.FirstUseSessions(), settingsKey: SettingsKey(id),
                    updateFeed: new ReleaseUpdateFeed(client, "0.3.2", null), readRemoteApps: () => new(false, false, false));
                Program.DrainLogOnDispose(window);
                window.Show();
                if (!window.Visible || !Children(window).Any(c => c.Text == (choice == "en-US" ? "Connect" : "连接")))
                    return 1;
            }
            finally { temp.Delete(true); }
            ready.Set();
        }
        return 0;
    }

    /// <summary>点击两种操作，检查默认回车和 Esc 都保留当前连接。</summary>
    private static void ChooseLanguage(ParchmentPreviewForm window, PaperComboBox selector, int index, bool restart,
        Action<Control, string> save)
    {
        window.BeginInvoke(() =>
        {
            var prompt = Application.OpenForms.OfType<PaperDialog>().Single(d => d.Modal);
            var later = Children(prompt).OfType<Button>().Single(b => b.Text == UiText.Later);
            var now = Children(prompt).OfType<Button>().Single(b => b.Text == UiText.RestartNow);
            string message = restart ? UiText.LanguageRestartConnected : UiText.LanguageNextLaunch;
            if (prompt.Owner != window || prompt.AcceptButton != later || prompt.CancelButton != later ||
                !Children(prompt).Any(c => c.Text == message)) throw new InvalidOperationException("重启提示或默认按钮有误。");
            save(prompt, restart ? "language-connected" : "language-restart");
            (restart ? now : later).PerformClick();
        });
        selector.SelectedIndex = index;
    }

    /// <summary>模拟切换语言后继续使用当前窗口，核对连接、自动重连和断开时的文字与操作入口。</summary>
    private static void CheckConnection(ParchmentPreviewForm window, Action<Control, string> save)
    {
        var preview = Children(window).OfType<ChildSessionPreviewPanel>().Single();
        var home = Children(window).OfType<PaperSurface>().Single();
        window.Size = window.MinimumSize;
        window.UpdateHeaderStatus(RdpPreviewConnectionState.Connecting, null);
        window.SwitchMainView(RdpPreviewConnectionState.Connecting);
        if (!home.Visible || !window.Text.Contains(UiText.Connecting)) throw new InvalidOperationException(window.Text);
        ConnectedResizeCheck.ShowPreview(window, preview);
        window.UpdateHeaderStatus(RdpPreviewConnectionState.Connected, new(7));
        if (home.Visible || !window.Text.Contains(string.Format(UiText.ConnectedSession, 7)))
            throw new InvalidOperationException(window.Text);
        foreach (var (step, capture) in new[] { (PreviewProgress.RestoreUu, "reconnect-uu"),
            (PreviewProgress.RestoreToDesk, "reconnect-todesk") })
        {
            preview.SetPreviewState(RdpPreviewConnectionState.Disconnected, true, true, false);
            window.SwitchMainView(RdpPreviewConnectionState.Disconnected, step);
            var surface = Children(window).OfType<ReconnectSurface>().Single();
            if (!surface.Visible || home.Visible || surface.AccessibleName != step.Status ||
                !surface.Controls.OfType<Button>().Any(b => b.Visible && b.Text == UiText.CancelReconnect))
                throw new InvalidOperationException(step.Status);
            save(surface, capture);
            window.UpdateHeaderStatus(RdpPreviewConnectionState.Connected, new(7));
            ConnectedResizeCheck.ShowPreview(window, preview);
            if (surface.Visible || home.Visible) throw new InvalidOperationException("模拟重连后仍遮挡画面。");
        }
        preview.SetPreviewState(RdpPreviewConnectionState.Disconnected, false, false, false);
        window.UpdateHeaderStatus(RdpPreviewConnectionState.Disconnected, null);
        window.SwitchMainView(RdpPreviewConnectionState.Disconnected);
        if (!home.Visible || !window.Text.Contains(UiText.NotConnectedHere)) throw new InvalidOperationException(window.Text);
    }

    /// <summary>递归查找测试窗口里的控件。</summary>
    private static IEnumerable<Control> Children(Control parent) =>
        parent.Controls.Cast<Control>().SelectMany(c => Children(c).Prepend(c));

    /// <summary>等待窗口的展开动画和异步布局结束。</summary>
    private static void Settle()
    {
        long end = Environment.TickCount64 + 320;
        do { Application.DoEvents(); Thread.Sleep(8); } while (Environment.TickCount64 < end);
    }
}
