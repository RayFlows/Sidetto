/*
 * 文件职责：在不创建预览窗口的情况下验证关窗确认、目标变化及主桌面排除规则。
 * 测试边界：使用内存快照和记录回调，不读取登录身份或向 Windows 发送注销请求。
 */
using Sidetto.Core.Sessions;

namespace Sidetto.App.Tests;

/// <summary>关闭窗口不自动等同于授权注销任何当前存在的子会话。</summary>
[TestClass]
public sealed class PreviewCloseTests
{
    /// <summary>最小化与用户隐藏分开。稳定轮询、暂时读不到状态及自动恢复都不能抢走焦点。</summary>
    [TestMethod]
    public void HiddenSessionStaysHiddenUntilExplicitResumeOrSignIn()
    {
        var transitions = new List<bool>();
        var presenter = new SessionWindowPresenter(() => transitions.Add(true), () => transitions.Add(false));
        presenter.Present(SessionSurface.Desktop);
        presenter.Present(SessionSurface.Desktop);
        presenter.Dismiss();
        presenter.Present(SessionSurface.Waiting);
        presenter.Present(SessionSurface.Reconnecting);
        presenter.Present(SessionSurface.Desktop);
        Assert.IsFalse(presenter.Showing);
        presenter.Resume();
        presenter.Present(SessionSurface.Desktop);
        presenter.Dismiss();
        presenter.Present(SessionSurface.SignIn);
        Assert.IsTrue(presenter.Showing);
        presenter.Dismiss();
        presenter.Present(SessionSurface.Idle);
        presenter.Present(SessionSurface.Desktop);
        CollectionAssert.AreEqual(new[] { true, false, true, false, true, false, true }, transitions);
    }

    private static readonly SessionSnapshot Parent = new(new(1), SessionConnectionState.Active, false, DateTimeOffset.UtcNow);
    private static readonly SessionSnapshot Child = Parent with { Id = new(2), IsChildSession = true };
    private static readonly SessionWindowTarget Ready = new(7, new("Example", "fake", "test"),
        new(true, Child.Id, true), true, true);

    /// <summary>只在勾选且操作成功后沿用；选过隐藏或断开也不更改首页退出行为。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void RememberOnlyCompletedWindowActions(bool remember)
    {
        foreach (var action in Enum.GetValues<SessionWindowAction>())
        {
            List<SessionWindowAction> actions = [];
            int asked = 0;
            var saved = SessionWindowAction.Ask;
            for (int i = 0; i < 2; i++)
                SessionWindowClose.Run(saved, () => Ready, _ => { asked++; return new(action, remember); },
                    actual => { Assert.IsTrue(actual); actions.Add(SessionWindowAction.Hide); },
                    () => { actions.Add(SessionWindowAction.Disconnect); return true; },
                    (account, id) =>
                    {
                        Assert.AreEqual(Ready.Account, account);
                        Assert.AreEqual(Child.Id, id);
                        actions.Add(SessionWindowAction.SignOut);
                    }, value => saved = value);
            Assert.AreEqual(remember ? action : SessionWindowAction.Ask, saved);
            Assert.AreEqual(saved == SessionWindowAction.Ask ? 2 : 1, asked);
            Assert.AreEqual(action == SessionWindowAction.Ask ? 0 : 2, actions.Count);
            Assert.IsTrue(actions.All(x => x == action));
        }
    }

    /// <summary>同一 Windows 编号重连、换账户、锁屏、拒绝断开或注销失败时不保存或误操作。</summary>
    [TestMethod]
    public void RejectStaleOrFailedCommands()
    {
        foreach (var next in new[] { Ready with { Request = 8 }, Ready with { CanHide = false },
            Ready with { Account = new("Example", "changed", "test") } })
        {
            var target = Ready;
            Assert.ThrowsExactly<InvalidOperationException>(() => SessionWindowClose.Run(default, () => target,
                _ => { target = next; return new(SessionWindowAction.SignOut, true); },
                _ => Assert.Fail(), () => throw new AssertFailedException(), (_, _) => Assert.Fail(), _ => Assert.Fail()));
        }
        SessionWindowClose.Run(default, () => Ready, _ => new(SessionWindowAction.Disconnect, true),
            _ => Assert.Fail(), () => false, (_, _) => Assert.Fail(), _ => Assert.Fail());
        Assert.ThrowsExactly<UnauthorizedAccessException>(() => SessionWindowClose.Run(default, () => Ready,
            _ => new(SessionWindowAction.SignOut, true), _ => Assert.Fail(), () => false,
            (_, _) => throw new UnauthorizedAccessException(), _ => Assert.Fail()));
    }

    /// <summary>非桌面状态不能沿用自动注销；最小化允许回到登录画面，单击取消不保存。</summary>
    [STATestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void DialogOffersOnlyValidActions(bool ready)
    {
        var target = Ready with { CanHide = ready };
        using var dialog = new SessionWindowDialog(target);
        Assert.AreEqual(DialogResult.OK, dialog.AcceptButton!.DialogResult);
        Assert.AreEqual(DialogResult.Cancel, dialog.CancelButton!.DialogResult);
        var grid = dialog.Controls.OfType<TableLayoutPanel>().Single();
        var remember = grid.Controls.OfType<CheckBox>().SingleOrDefault();
        Assert.AreEqual(ready, remember != null);
        Assert.IsFalse(dialog.Choice(DialogResult.OK).Remember);
        if (remember != null) remember.Checked = true;
        Assert.AreEqual(default(SessionWindowChoice), dialog.Choice(DialogResult.Cancel));
        Assert.AreEqual(new SessionWindowChoice(SessionWindowAction.Disconnect, ready), dialog.Choice(DialogResult.No));
        var buttons = grid.Controls.OfType<FlowLayoutPanel>().Single().Controls.OfType<Button>();
        Assert.AreEqual(ready, buttons.Any(b => b.DialogResult == DialogResult.Yes));
        Assert.IsFalse(dialog.IsHandleCreated);
        if (ready) return;
        bool minimized = false;
        SessionWindowClose.Run(SessionWindowAction.SignOut, () => target, _ => dialog.Choice(DialogResult.OK),
            canHide => minimized = !canHide, () => false, (_, _) => Assert.Fail(), _ => Assert.Fail());
        Assert.IsTrue(minimized);
    }

    /// <summary>活动、锁屏或断开后保留的子会话都可以重新连接。监听器和正在销毁的会话没有可返回的桌面。</summary>
    [TestMethod]
    public void HomeRecognizesRetainedChildOnly()
    {
        SessionId? Existing(SessionSnapshot? child) => SessionStatus.ExistingChildId(child, Parent.Id);
        Assert.AreEqual(Child.Id, Existing(Child));
        Assert.AreEqual(Child.Id, Existing(Child with { IsLocked = true }));
        Assert.AreEqual(Child.Id, Existing(Child with { ConnectionState = SessionConnectionState.Disconnected }));
        Assert.AreEqual(Child.Id, Existing(Child with { ConnectionState = SessionConnectionState.Unknown, StateQueryError = 5 }));
        Assert.IsNull(Existing(null));
        Assert.IsNull(Existing(Child with { Id = new(0) }));
        Assert.IsNull(Existing(Child with { Id = Parent.Id }));
        Assert.IsNull(Existing(Child with { IsChildSession = false }));
        Assert.IsNull(Existing(Child with { ConnectionState = SessionConnectionState.Listen }));
        Assert.IsNull(Existing(Child with { ConnectionState = SessionConnectionState.Reset }));
        Assert.IsNull(Existing(Child with { ConnectionState = SessionConnectionState.Down }));
    }

    /// <summary>未核实的后台会话只有保留或取消，即使错误地返回注销也不能结束会话。</summary>
    [TestMethod]
    public void UnverifiedSessionCannotBeSignedOut()
    {
        foreach (var target in new CloseTarget[] { new(false, Child.Id), new(true, null), new(true, Child.Id) })
        foreach (ExitChoice choice in Enum.GetValues<ExitChoice>())
        {
            bool close = PreviewClose.Confirm(() => target, actual =>
            {
                Assert.AreEqual(target, actual);
                return choice;
            }, _ => Assert.Fail());
            Assert.AreEqual(choice == ExitChoice.Keep, close);
        }
    }

    /// <summary>两种连接状态下默认都保留，取消不退出，未核实的目标没有注销操作。</summary>
    [STATestMethod]
    [DataRow(true, true)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    public void ExitDialogDefaultsToKeepingApps(bool active, bool verified)
    {
        using var dialog = ParchmentPreviewForm.ExitDialog(new(active, Child.Id, verified), "Example");
        Assert.AreEqual(DialogResult.OK, dialog.AcceptButton!.DialogResult);
        Assert.AreSame(dialog.AcceptButton, dialog.ActiveControl as IButtonControl);
        Assert.AreEqual(DialogResult.Cancel, dialog.CancelButton!.DialogResult);
        Assert.AreEqual(verified, dialog.Controls.OfType<TableLayoutPanel>().Single().Controls.OfType<FlowLayoutPanel>().Single().Controls.OfType<Button>().Any(b => b.DialogResult == DialogResult.Yes));
        Assert.IsFalse(dialog.IsHandleCreated);
    }

    /// <summary>只有系统确认的、属于当前连接的非主桌面子会话可以成为注销目标。</summary>
    [TestMethod]
    public void RejectsUnknownForeignOrParentTargets()
    {
        int reads = 0;
        Func<SessionSnapshot> read = () => { reads++; return Parent; };
        Assert.IsFalse(SessionStatus.MatchesChild(null, Child.Id, read));
        Assert.IsFalse(SessionStatus.MatchesChild(Child with { StateQueryError = 5 }, Child.Id, read));
        Assert.IsFalse(SessionStatus.MatchesChild(Child with { IsChildSession = false }, Child.Id, read));
        Assert.IsFalse(SessionStatus.MatchesChild(Child, new SessionId(3), read));
        Assert.AreEqual(0, reads);
        Assert.IsFalse(SessionStatus.MatchesChild(Child with { Id = Parent.Id }, Parent.Id, read));
        Assert.IsTrue(SessionStatus.MatchesChild(Child, Child.Id, read));
    }

    /// <summary>用户同意后目标被替换或连接已断开，原确认都不能授权实际注销。</summary>
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void RevalidatesTargetAfterConfirmation(bool stillConnected)
    {
        int reads = 0, logoffs = 0;
        Assert.ThrowsExactly<InvalidOperationException>(() => PreviewClose.Confirm(
            () => ++reads == 1 ? new(true, Child.Id, true) : new(stillConnected, stillConnected ? new SessionId(3) : null, true),
            _ => ExitChoice.SignOut, _ => logoffs++));
        Assert.AreEqual(2, reads);
        Assert.AreEqual(0, logoffs);
    }

    /// <summary>只有明确确认的原账户才能注销。保留直接退出，失败仍交给调用方显示。</summary>
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void OnlyExplicitlyConfirmedBoundTargetIsLoggedOff(bool active)
    {
        var calls = new List<SessionId>();
        CloseTarget Read() => new(active, Child.Id, true);
        Assert.IsFalse(PreviewClose.Confirm(Read, _ => ExitChoice.Cancel, calls.Add));
        Assert.IsTrue(PreviewClose.Confirm(Read, _ => ExitChoice.Keep, calls.Add));
        Assert.IsTrue(PreviewClose.Confirm(() => default, _ => throw new InvalidOperationException(), calls.Add));
        Assert.IsEmpty(calls);
        Assert.IsTrue(PreviewClose.Confirm(Read, _ => ExitChoice.SignOut, calls.Add));
        CollectionAssert.AreEqual(new[] { Child.Id }, calls);
        Assert.ThrowsExactly<UnauthorizedAccessException>(() => PreviewClose.Confirm(Read, _ => ExitChoice.SignOut,
            _ => throw new UnauthorizedAccessException()));
    }
}
