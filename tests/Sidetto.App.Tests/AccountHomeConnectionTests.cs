// 文件职责：从首页的两种进入方式提交请求，模拟 RDP 回调和日志筛选。测试不启动 ActiveX 或资源管理器。
using Microsoft.Win32;
using Sidetto.Windows.RemoteDesktop;
using static Sidetto.App.Tests.AccountCredentialFlowTests;

namespace Sidetto.App.Tests;

public sealed partial class AccountHomeTests
{
    /// <summary>提前结束即使只有未知码也可直达错误。旧筛选不丢，已读标记不会被轮询复活。</summary>
    [STATestMethod]
    [DataRow(772, 544, true)]
    [DataRow(1252, 742, false)]
    public void FailureLinkOpensTheErrorAndRetainsTheOriginalAttempt(int width, int height, bool parchment)
    {
        if (parchment) Assert.IsTrue(new PreviewPreferences(_key).SaveHomeTheme(HomeTheme.Parchment));
        _local.SelectedSid = _local.ChildSid = "standard";
        _local.Accounts.Add(new("Sidetto-Standard", "standard", "test"));
        var vault = new AccountVault(_ => new(() => true, () => Sample("Sidetto-Standard"), _ => Assert.Fail(), () => Assert.Fail()));
        using var root = new Panel { Size = new(width, height) };
        using var form = Create(root, vault, inspectDialog: dialog =>
        {
            Assert.IsTrue(All(dialog).Any(c => c.Text.ReplaceLineEndings() == UiText.FaqUnlock.ReplaceLineEndings()));
            Assert.IsTrue(All(dialog).Any(c => c.Text == UiText.MoreFaq));
        });
        var log = Button(root, UiText.ActivityLog);
        var view = (ActivityLogView)Field(form, "_eventLog");
        var tile = All(root).OfType<SessionTile>().Single();
        log.PerformClick();
        Button(root, UiText.HomeLogWarn).PerformClick();
        Button(root, "Sidetto-Standard").PerformClick();
        tile.PerformClick();
        var report = ((ConnectionCoordinator)Field(form, "_coordinator")).NoticeSink;
        report(new(RdpPreviewEvent.Connected));
        report(new(RdpPreviewEvent.LogonNotice, unchecked((int)0xC000015B)));
        Assert.AreNotEqual(UiText.HomeLogError, log.AccessibleDescription);
        report(new(RdpPreviewEvent.Disconnected, 9988));
        Refresh(form);
        Assert.AreEqual(UiText.HomeLogError, log.AccessibleDescription);
        var note = (Label)Field(form, "_accountNotice");
        var link = All(root).OfType<LinkLabel>().Single(x => x.Visible && x.Text == UiText.ViewErrors);
        Assert.AreEqual(UiText.HomeLogonDenied, note.Text);
        Assert.IsTrue(note.Bottom <= note.Parent!.Height && note.Right < link.Left && link.Width > 0);
        Capture(root, "failure");
        _answers.Add(DialogResult.Cancel);
        ((IButtonControl)All(root).OfType<LinkLabel>().Single(x => x.Visible && x.Text == UiText.Faq)).PerformClick();
        Assert.AreEqual(1, _dialogs);
        Assert.AreEqual(UiText.HomeLogError, log.AccessibleDescription);
        form.AppendLog("unrelated", LogLevel.Error);
        ((IButtonControl)link).PerformClick();
        Assert.AreEqual(LogLevel.Error, view.Filter);
        Assert.AreEqual("#1", view.SelectedText);
        Assert.AreEqual("", log.AccessibleDescription);
        foreach (string part in new[] { "#1", UiText.OwnAccount, UiText.StandardRole, UiText.Reconnect,
            UiText.WaitingForSignInFailed, "0xC000015B", "9988" }) StringAssert.Contains(view.Text, part);
        Assert.IsFalse(view.Text.Contains("Sidetto-Standard") || view.Text.Contains(UiText.CheckCredentials));
        Capture(root, "error-log");
        Button(root, UiText.HomeLogWarn).PerformClick();
        form.AppendLog("next", LogLevel.Error);
        Assert.AreEqual(LogLevel.Warning, view.Filter);
        log.PerformClick();
        Assert.IsNull(view.Filter);
        StringAssert.Contains(view.Text, "next");
        Assert.AreEqual("", log.AccessibleDescription);
        Assert.IsFalse(form.IsHandleCreated);
    }

    /// <summary>只有同一轮的 Windows 证据才能把「可能」改成明确拒绝。</summary>
    [STATestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void SeparateAccountHelpNeedsEvidenceForADiagnosis(bool confirmed)
    {
        _local.SelectedSid = "admin";
        var vault = new AccountVault(_ => new(() => true, () => Sample("Sidetto-Admin"), _ => Assert.Fail(), () => Assert.Fail()));
        using var root = new Panel { Size = new(772, 544) };
        using var form = Create(root, vault, checkFailure: (_, _, _, suspect) => Task.FromResult(confirmed && suspect == EarlyFailure.AccessDenied));
        All(root).OfType<SessionTile>().Single().PerformClick();
        ((ConnectionCoordinator)Field(form, "_coordinator")).NoticeSink(new(RdpPreviewEvent.Disconnected, 4, 7));
        var problem = (ConnectionProblem)Field(form, "_homeFailure");
        Assert.AreEqual(confirmed ? UiText.HomeDenied : UiText.HomeSeparateClosed, problem.Summary);
        Assert.AreEqual(confirmed ? UiText.FaqDenied : UiText.FaqSeparate, problem.Advice);
        Button(root, UiText.ActivityLog).PerformClick();
        Button(root, UiText.HomeLogError).PerformClick();
        string text = ((ActivityLogView)Field(form, "_eventLog")).Text;
        Assert.AreEqual(confirmed, text.Contains("0x80070005"));
        Assert.IsFalse(text.Contains(UiText.CheckCredentials));
        StringAssert.Contains(text, RdpErrorDescription.DescribeDisconnect(4, 7));
    }

    /// <summary>登录时输错密码仍可在原窗口纠正；桌面就绪后再中断，不沿用之前的密码提示。</summary>
    [STATestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void ARecoveredPasswordNoticeIsNotTheCauseOfALaterInterruption(bool ready)
    {
        using var root = new Panel { Size = new(772, 544) };
        using var form = Create(root);
        All(root).OfType<SessionTile>().Single().PerformClick();
        var coordinator = (ConnectionCoordinator)Field(form, "_coordinator");
        var report = coordinator.NoticeSink;
        report(new(RdpPreviewEvent.Connected));
        report(new(RdpPreviewEvent.LogonNotice, unchecked((int)0xC000006A)));
        Assert.IsNull(Field(form, "_homeFailure"));
        if (ready)
        {
            report(new(RdpPreviewEvent.LoginComplete));
            var request = coordinator.State.Current!;
            coordinator.State.Observe(request.Id, request.Target with { Child = FakeAccounts.Child.Id }, true, false, false);
        }
        report(new(RdpPreviewEvent.Disconnected, 2308));
        var problem = (ConnectionProblem)Field(form, "_homeFailure");
        Assert.AreEqual(ready ? UiText.FaqInterrupted : UiText.FaqPassword, problem.Advice);
        Button(root, UiText.ActivityLog).PerformClick();
        Button(root, UiText.HomeLogError).PerformClick();
        string error = ((ActivityLogView)Field(form, "_eventLog")).Text;
        Assert.AreEqual(!ready, error.Contains("0xC000006A"));
        Assert.AreEqual(ready, error.Contains(UiText.SessionInterrupted));
        StringAssert.Contains(error, "2308");
    }

    /// <summary>实机上收到了正在连接和原因码 3，中间没有连接成功或登录完成。仅看「错误」也应能找到这次失败。</summary>
    [STATestMethod]
    public void EarlyServerCloseIsVisibleInErrorsWithoutGuessingTheCause()
    {
        using var root = new Panel { Size = new(968, 680) };
        using var form = Create(root);
        All(root).OfType<SessionTile>().Single().PerformClick();
        var report = ((ConnectionCoordinator)Field(form, "_coordinator")).NoticeSink;
        report(new(RdpPreviewEvent.Connecting));
        report(new(RdpPreviewEvent.Disconnected, 3));
        Assert.AreEqual(UiText.HomeFailure, ((Control)Field(form, "_accountNotice")).Text);
        Button(root, UiText.ActivityLog).PerformClick();
        Button(root, UiText.HomeLogError).PerformClick();
        var log = (ActivityLogView)Field(form, "_eventLog");
        StringAssert.Contains(log.Text, RdpErrorDescription.DescribeDisconnect(3));
        Assert.IsFalse(log.Text.Contains(UiText.HomeDenied));
        Assert.IsFalse(form.IsHandleCreated);
    }

    /// <summary>两种账户新建时都可能在 Windows 初始化阶段失败；重连、已连接及正常注销不走此诊断。</summary>
    [STATestMethod]
    [DataRow(null, false, false)]
    [DataRow("admin", false, false)]
    [DataRow(null, true, false)]
    [DataRow(null, false, true)]
    public void InitializationEvidenceAppliesOnlyBeforeTransportOnNewSession(string? sid, bool retained, bool connected)
    {
        _local.SelectedSid = sid;
        if (retained) _local.ChildSid = _local.Desktop.Sid;
        int checks = 0;
        using var root = new Panel { Size = new(968, 680) };
        using var form = Create(root, checkFailure: (start, end, token, suspect) =>
        {
            Assert.AreEqual(EarlyFailure.Initialization, suspect);
            Assert.IsTrue(start != default && start <= end && !token.IsCancellationRequested);
            checks++;
            return Task.FromResult(true);
        });
        All(root).OfType<SessionTile>().Single().PerformClick();
        if (sid != null)
        {
            All(root).OfType<TextBox>().Single(c => c.Visible && c.AccessibleName == UiText.AccountPassword).Text =
                Guid.NewGuid().ToString("N");
            Button(root, UiText.ConnectOnce).PerformClick();
        }
        var report = ((ConnectionCoordinator)Field(form, "_coordinator")).NoticeSink;
        report(new(RdpPreviewEvent.Connecting));
        if (connected) report(new(RdpPreviewEvent.Connected));
        report(new(RdpPreviewEvent.Disconnected, 3));
        bool diagnosed = !retained && !connected;
        Assert.AreEqual(diagnosed ? 1 : 0, checks);
        Assert.AreEqual(diagnosed ? UiText.HomeInitializationFailed : UiText.HomeFailure,
            ((Control)Field(form, "_accountNotice")).Text);
        Button(root, UiText.ActivityLog).PerformClick();
        Button(root, UiText.HomeLogError).PerformClick();
        string text = ((ActivityLogView)Field(form, "_eventLog")).Text;
        Assert.AreEqual(diagnosed, text.Contains("0x80070016"));
        StringAssert.Contains(text, RdpErrorDescription.DescribeDisconnect(3));
        Assert.HasCount(1, _requests);
        Assert.IsFalse(form.IsHandleCreated);
    }

    /// <summary>三类账户从首页选择观看并重试，均只向原身份发送本次请求。</summary>
    [STATestMethod]
    [DataRow(null, false)]
    [DataRow(null, true)]
    [DataRow("admin", false)]
    [DataRow("admin", true)]
    [DataRow("standard", false)]
    [DataRow("standard", true)]
    public void WatchChoiceBelongsToThisRequestOnly(string? sid, bool retained)
    {
        if (sid == "standard") _local.Accounts.Add(new("Sidetto-Standard", sid, "test"));
        _local.SelectedSid = sid;
        if (retained) _local.ChildSid = _local.SelectedSid ?? _local.Desktop.Sid;
        using (var old = Registry.CurrentUser.CreateSubKey(_key)) old.SetValue("WatchMode", 1);
        using var root = new Panel { Size = new(968, 680) };
        using var form = Create(root);
        var tile = All(root).OfType<SessionTile>().Single();
        var session = (SessionConnection)Field(form, "_connection");
        void SubmitIfNeeded()
        {
            if (sid == null) return;
            var box = All(root).OfType<TextBox>().Single(c => c.Visible && c.AccessibleName == UiText.AccountPassword);
            box.Text = Guid.NewGuid().ToString("N");
            Button(root, UiText.ConnectOnce).PerformClick();
        }
        Assert.IsTrue(tile.Watch.Visible && tile.Watch.Enabled);
        tile.Watch.PerformClick();
        SubmitIfNeeded();
        Assert.AreEqual(1, _requests.Count);
        Assert.IsTrue(session.Current!.WatchRequested && !session.Current.Watching);
        Assert.AreEqual(sid ?? _local.Desktop.Sid, session.Current.Target.Sid);
        Assert.AreEqual(retained, session.Current.Target.Child.HasValue);
        var prior = ((ConnectionCoordinator)Field(form, "_coordinator")).NoticeSink;
        prior(new(RdpPreviewEvent.LoginComplete));
        Assert.AreEqual(ConnectionPhase.SignedIn, session.Current.Phase);
        prior(new(RdpPreviewEvent.Disconnected, 3, 7));
        Refresh(form);
        Assert.AreEqual(UiText.HomeFailure, ((Control)Field(form, "_accountNotice")).Text);
        tile.PerformClick();
        SubmitIfNeeded();
        Assert.HasCount(2, _requests);
        var next = session.Current;
        Assert.IsTrue(next.Active && !next.WatchRequested);
        prior(new(RdpPreviewEvent.LoginComplete));
        prior(new(RdpPreviewEvent.FatalError, 9191));
        Assert.AreEqual(next, session.Current);
        Assert.IsNull(Field(form, "_homeFailure"));
        Assert.IsFalse(form.IsHandleCreated);
    }

    [STATestMethod]
    public void DeniedWatchDoesNotOverrideNextNormalEntry()
    {
        using var root = new Panel { Size = new(968, 680) };
        var errors = new List<string>();
        using var form = Create(root, showError: (title, _) => errors.Add(title));
        form.DisplayPrivilegeCheck(false);
        var tile = All(root).OfType<SessionTile>().Single();
        tile.Watch.PerformClick();
        Assert.IsEmpty(_requests);
        Assert.AreEqual(UiText.HomeRights, errors.Single());
        form.DisplayPrivilegeCheck(true);
        tile.PerformClick();
        Assert.HasCount(1, _requests);
        Assert.IsFalse(((SessionConnection)Field(form, "_connection")).Current!.WatchRequested);
    }

    [STATestMethod]
    public void SignInIsNotDesktopReadinessAndLosingALockedSessionIsNotALoginFailure()
    {
        using var root = new Panel { Size = new(968, 680) };
        using var form = Create(root);
        All(root).OfType<SessionTile>().Single().PerformClick();
        var session = (SessionConnection)Field(form, "_connection");
        var report = ((ConnectionCoordinator)Field(form, "_coordinator")).NoticeSink;
        var view = (ActivityLogView)Field(form, "_eventLog");
        var id = session.Current!.Id;
        var binding = session.Current.Target with { Child = FakeAccounts.Child.Id };
        string ready = string.Format(UiText.ChildDesktopReady, FakeAccounts.Child.Id.Value);
        report(new(RdpPreviewEvent.Connected));
        report(new(RdpPreviewEvent.LoginComplete));
        session.Observe(id, binding, false, true, false);
        Assert.IsTrue(view.Text.Contains(UiText.RdpSignedIn) && !view.Text.Contains(ready));
        session.Observe(id, binding, true, false, false);
        session.SetWatch(id, true);
        session.Observe(id, binding, true, false, true);
        session.Observe(id, binding, false, true, false);
        report(new(RdpPreviewEvent.Disconnected, 3, 7));
        Assert.AreEqual(2, view.Text.Split(ready).Length);
        Assert.IsNull(Field(form, "_homeFailure"));
        Button(root, UiText.ActivityLog).PerformClick();
        Button(root, UiText.HomeLogError).PerformClick();
        Assert.IsFalse(view.Text.Contains(RdpErrorDescription.DescribeDisconnect(3, 7)));
    }

    [STATestMethod]
    public void HomeLogFiltersDoNotLoseOriginalEventsAndAnUncorroboratedFourIsNotADiagnosis()
    {
        _local.SelectedSid = "admin";
        var vault = new AccountVault(_ => new(() => true, () => Sample("Sidetto-Admin"), _ => Assert.Fail(), () => Assert.Fail()));
        var dir = Directory.CreateTempSubdirectory("Sidetto.Tests.Log-");
        try
        {
            using var root = new Panel { Size = new(968, 680) };
            string? opened = null;
            using var form = Create(root, vault, logDirectory: dir.FullName, openFolder: path => opened = path);
            var tile = All(root).OfType<SessionTile>().Single();
            void Click(string title) => Button(root, title).PerformClick();
            tile.PerformClick();
            var old = ((ConnectionCoordinator)Field(form, "_coordinator")).NoticeSink;
            old(new(RdpPreviewEvent.Disconnected, 4, 7));
            Assert.AreEqual(UiText.HomeSeparateClosed, ((ConnectionProblem)Field(form, "_homeFailure")).Summary);
            tile.PerformClick();
            var report = ((ConnectionCoordinator)Field(form, "_coordinator")).NoticeSink;
            report(new(RdpPreviewEvent.Connected));
            report(new(RdpPreviewEvent.LogonNotice, unchecked((int)0xC000015B)));
            report(new(RdpPreviewEvent.FatalError, 8399));
            old(new(RdpPreviewEvent.FatalError, 8181));
            Assert.AreEqual(UiText.HomeLogonDenied, ((ConnectionProblem)Field(form, "_homeFailure")).Summary);
            Click(UiText.ActivityLog);
            var view = (ActivityLogView)Field(form, "_eventLog");
            string all = view.Text;
            Assert.IsTrue(all.Contains(UiText.RdpConnected) && !all.Contains("8181"));
            Click(UiText.HomeLogWarn);
            Assert.IsTrue(view.Text.Contains(UiText.LogonRightDenied) && !view.Text.Contains("8399"));
            Click(UiText.HomeLogError);
            Assert.IsTrue(view.Text.Contains("8399") && view.Text.Contains(UiText.LogonRightDenied));
            Click(UiText.HomeLogAll);
            Click(UiText.DesktopAccount);
            Assert.IsNull(Field(form, "_homeFailure"));
            Click(UiText.ActivityLog);
            Assert.IsTrue(view.Text.StartsWith(all, StringComparison.Ordinal));
            ((ActivityLog)Field(form, "_activityLog")).OpenDirectoryAsync().GetAwaiter().GetResult();
            Assert.AreEqual(dir.FullName, opened);
            var text = string.Join("\n", dir.GetFiles().Select(f => File.ReadAllText(f.FullName)));
            Assert.IsTrue(text.Contains(UiText.LogonRightDenied) && !text.Contains("8181"));
            Assert.AreEqual(2, text.Split("8399").Length);
            Assert.IsFalse(form.IsHandleCreated);
            form.CompleteLogging().GetAwaiter().GetResult();
        }
        finally { dir.Delete(recursive: true); }
    }
}
