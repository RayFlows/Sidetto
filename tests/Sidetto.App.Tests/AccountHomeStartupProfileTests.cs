// 文件职责：用内存账户、模拟进程和离屏控件验证未连接时的独立启动项。禁止 Windows 登录、实际启动或修改任何登记。
using Sidetto.Windows.RemoteDesktop;
using static Sidetto.App.Tests.AccountCredentialFlowTests;

namespace Sidetto.App.Tests;

public sealed partial class AccountHomeTests
{
    /// <summary>打开真实的账户页签只显示说明，不读取密码、调用主桌面扫描器或尝试 RDP。</summary>
    [STATestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void IndependentStartupOpensBeforeConnectionWithoutBorrowingDesktopCredentials(bool saved)
    {
        _local.SelectedSid = "admin";
        var vault = new AccountVault(sid => new(() => saved && sid == "admin",
            () => throw new AssertFailedException("尚未主动加载"), _ => Assert.Fail(), () => Assert.Fail()));
        var desktop = new StartupStore(null);
        using var host = new Panel { Size = new(900, 660) };
        using var form = Create(host, vault, startupInventory: desktop, independentAgentInstalled: true);
        Button(host, UiText.HomeSettings).PerformClick();
        Button(host, UiText.HomeStartup).PerformClick();
        var page = All(host).OfType<IndependentStartupPage>().Single();
        Assert.AreEqual(saved, Button(page, UiText.IndependentStartupLoad).Enabled);
        var password = All(page).OfType<TextBox>().Single();
        Assert.AreEqual("", password.Text);
        Assert.AreNotEqual('\0', password.PasswordChar);
        Assert.AreEqual(!saved, password.Visible);
        if (saved)
        {
            Button(page, UiText.StartupUseOnce).PerformClick();
            Assert.IsTrue(password.Visible);
            Assert.IsFalse(Button(page, UiText.IndependentStartupLoad).Enabled);
            password.Text = "mock";
            Button(page, UiText.StartupUseSaved).PerformClick();
            Assert.AreEqual("", password.Text);
            Assert.IsFalse(password.Visible);
            Assert.IsTrue(Button(page, UiText.IndependentStartupLoad).Enabled);
            Button(page, UiText.StartupUseOnce).PerformClick();
        }
        password.Text = "mock";
        Assert.IsTrue(Button(page, UiText.IndependentStartupLoad).Enabled);
        Button(host, UiText.HomeConnection).PerformClick();
        Assert.IsTrue(page.IsDisposed);
        Assert.AreEqual(0, desktop.Scans + desktop.Changes + desktop.Restores);
        Assert.IsEmpty(_requests);
    }

    /// <summary>旧密码被拒绝后等待用户输入，临时密码不保存。单项开关及重扫共用本人进程，不做第二次验证。</summary>
    [STATestMethod]
    public void IndependentStartupRequiresExplicitLoadAndReusesOnlyThisPage()
    {
        using var ui = new StartupUi();
        using var host = new Panel { Size = new(900, 650) };
        using var hints = new ToolTip();
        var target = StartupTarget();
        int opens = 0, reads = 0;
        var worker = new ProfileWorker();
        using var page = new IndependentStartupPage(target, host.Font, host.Font, hints, false, () => { },
            () => { reads++; return Sample(target.Account.Name); },
            (request, input, _) =>
            {
                Assert.AreEqual(target, request);
                Assert.AreEqual(target.Account.Name, input.UserName);
                if (++opens == 1) throw new InvalidOperationException(UiText.BadCredentials);
                return Task.FromResult<IStartupProfile>(worker);
            });
        host.Controls.Add(page);
        host.CreateControl();
        var button = Button(page, UiText.IndependentStartupLoad);
        page.UpdateSaved(target.Owner, true);
        Assert.IsFalse(button.Enabled);
        page.UpdateSaved(target.Account, true);
        Assert.IsTrue(button.Enabled);
        button.PerformClick();
        ui.Until(() => !page.Busy);
        Assert.IsTrue(All(page).Any(c => c.Text == UiText.BadCredentials));
        page.UpdateSaved(target.Account, true);
        Assert.IsFalse(button.Enabled);
        var secret = All(page).OfType<TextBox>().Single();
        Assert.IsTrue(secret.Visible);
        secret.Text = "mock";
        button.PerformClick();
        ui.Until(() => !page.Busy);
        Assert.AreEqual("", secret.Text);
        Assert.IsTrue(Button(page, UiText.DisableAll).Enabled);
        var row = All(page).OfType<StartupAppRow>().Single();
        typeof(CheckBox).GetMethod("OnClick", Private)!.Invoke(row, [EventArgs.Empty]);
        ui.Until(() => !page.Busy);
        Assert.IsFalse(All(page).OfType<StartupAppRow>().Single().Checked);
        Assert.IsTrue(Button(page, UiText.EnableAll).Enabled);
        Assert.IsTrue(Button(page, UiText.RestoreAllStartupApps).Enabled);
        Button(page, UiText.ScanNow).PerformClick();
        ui.Until(() => !page.Busy);
        Assert.AreEqual(2, opens);
        Assert.AreEqual(1, reads);
        CollectionAssert.AreEqual(new[] { StartupProfileAction.Scan, StartupProfileAction.Disable, StartupProfileAction.Scan },
            worker.Actions);
        page.Dispose();
        Assert.IsTrue(worker.Closed);
    }

    /// <summary>首开不能读密码。成功后针对该 SID 开启；重开只允许消费一次保存项，失败后关闭跨页自动重试。</summary>
    [STATestMethod]
    public void StartupAutoLoadRequiresOptInAndStopsAfterRejection()
    {
        using var ui = new StartupUi();
        using var host = new Panel { Size = new(900, 650) };
        using var hints = new ToolTip();
        var target = StartupTarget();
        var store = new AccountPreviewPreferences(_key);
        var paused = new HashSet<string>();
        int reads = 0;
        bool reject = false;
        IndependentStartupPage Open(bool saved)
        {
            var page = new IndependentStartupPage(target, host.Font, host.Font, hints, saved, () => { },
                () => { reads++; return Sample(target.Account.Name); },
                (_, _, _) => reject ? throw new InvalidOperationException(UiText.BadCredentials) :
                    Task.FromResult<IStartupProfile>(new ProfileWorker()), store.ForAccount(target.Account.Sid), paused);
            host.Controls.Add(page);
            return page;
        }
        using (var first = Open(true))
        {
            first.OnTabOpened();
            Assert.AreEqual(0, reads);
            Button(first, UiText.IndependentStartupLoad).PerformClick();
            ui.Until(() => !first.Busy);
            var toggle = All(first).OfType<SettingsSwitch>().Single(c => c.Text == UiText.LoadStartupOnOpen);
            Assert.IsTrue(toggle.Visible);
            toggle.Checked = true;
            Assert.IsTrue(store.ForAccount(target.Account.Sid).Profile.LoadStartupOnOpen);
            Assert.IsFalse(store.ForAccount(target.Owner.Sid).Profile.LoadStartupOnOpen);
        }
        using (var second = Open(false))
        {
            second.UpdateSaved(target.Account, true); // 重建页面本身不代表用户点了页签。
            Assert.AreEqual(1, reads);
            second.OnTabOpened();
            second.UpdateSaved(target.Account, true);
            ui.Until(() => !second.Busy);
            Assert.AreEqual(2, reads);
            Assert.IsTrue(Button(second, UiText.ScanNow).Enabled);
        }
        reject = true;
        using (var third = Open(false))
        {
            third.OnTabOpened();
            third.UpdateSaved(target.Owner, true);
            Assert.AreEqual(2, reads);
            third.UpdateSaved(target.Account, true);
            ui.Until(() => !third.Busy);
            Assert.IsFalse(store.ForAccount(target.Account.Sid).Profile.LoadStartupOnOpen);
            Assert.IsTrue(All(third).Any(c => c.Text.Contains(UiText.BadCredentials) && c.Text.Contains(UiText.StartupAutoStopped)));
            Assert.IsFalse(Button(third, UiText.IndependentStartupLoad).Enabled);
        }
        using var retry = Open(true);
        retry.OnTabOpened();
        Assert.AreEqual(3, reads);
    }

    /// <summary>用户已经开始手填或者上一次验证尚未结束，迟到的后台查询不得抢先验证保存项。</summary>
    [STATestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void StartupAutoLoadNeverOvertakesAnExistingAttemptOrDraft(bool typing)
    {
        using var host = new Panel { Size = new(900, 650) };
        using var hints = new ToolTip();
        var target = StartupTarget();
        var pref = new AccountConnectionPreferences(new() { LoadStartupOnOpen = true }, null);
        var paused = new HashSet<string>();
        if (!typing) paused.Add(target.Account.Sid);
        using var page = new IndependentStartupPage(target, host.Font, host.Font, hints, false, () => { },
            () => throw new AssertFailedException(), (_, _, _) => throw new AssertFailedException(), pref, paused);
        host.Controls.Add(page);
        page.OnTabOpened();
        var input = All(page).OfType<TextBox>().Single();
        if (typing) input.Text = "mock";
        page.UpdateSaved(target.Account, true);
        Assert.AreEqual(typing ? "mock" : "", input.Text);
        Assert.AreEqual(typing, input.Visible);
        Assert.IsFalse(page.Busy);
        Assert.IsTrue(Button(page, UiText.IndependentStartupLoad).Enabled);
    }

    /// <summary>保存项无法回读时只提示在启动项页重填；本次输入即使扫描成功，也不能开启下次使用保存项。</summary>
    [STATestMethod]
    public void StartupUnreadablePasswordOffersOneTimeInputWithoutReenablingAutomaticLoad()
    {
        using var ui = new StartupUi();
        using var host = new Panel { Size = new(900, 650) };
        using var hints = new ToolTip();
        var target = StartupTarget();
        var pref = new AccountPreviewPreferences(_key).ForAccount(target.Account.Sid);
        Assert.IsTrue(pref.SaveStartupLoad(true));
        int opens = 0;
        using var page = new IndependentStartupPage(target, host.Font, host.Font, hints, true, () => { },
            () => throw new InvalidDataException(UiText.CredentialReadbackFailed),
            (_, _, _) => { opens++; return Task.FromResult<IStartupProfile>(new ProfileWorker()); }, pref);
        host.Controls.Add(page);
        page.OnTabOpened();
        Assert.AreEqual(0, opens);
        Assert.IsFalse(pref.Profile.LoadStartupOnOpen);
        Assert.IsTrue(All(page).Any(c => c.Text.Contains(UiText.StartupPasswordUnavailable)));
        All(page).OfType<TextBox>().Single().Text = "mock";
        Button(page, UiText.IndependentStartupLoad).PerformClick();
        ui.Until(() => !page.Busy);
        Assert.AreEqual(1, opens);
        Assert.IsTrue(Button(page, UiText.ScanNow).Enabled);
        Assert.IsFalse(All(page).Any(c => c.Visible && c.Text == UiText.LoadStartupOnOpen));
    }

    /// <summary>模拟账户只有本机身份，没有子会话。绑定必须抵御同名重建及检查期间登录。</summary>
    private StartupProfileAccess StartupTarget()
    {
        _local.Accounts.Add(new("Own", "child", "test"));
        _local.SelectedSid = "child";
        var state = new SessionAccounts(_local).Inspect(_local).Accounts;
        return new(state.Desktop, state.Selected, state.Binding);
    }

    /// <summary>无子会话可以加载；换 SID、换账户、产生新子会话或身份失效必须重新打开。</summary>
    [TestMethod]
    public void IndependentStartupBindsTheExactSelectedAccountAndSession()
    {
        var target = StartupTarget();
        void Check() => target.Require(new SessionAccounts(_local).Inspect(_local).Accounts);
        Check();
        _local.ChildSid = target.Account.Sid;
        Assert.Throws<InvalidOperationException>(Check);
        _local.ChildSid = null;
        _local.SelectedSid = _local.Desktop.Sid;
        Assert.Throws<InvalidOperationException>(Check);
        _local.SelectedSid = target.Account.Sid;
        _local.InvalidSid = target.Account.Sid;
        Assert.Throws<InvalidOperationException>(Check);
        _local.Accounts[0] = target.Account with { Sid = "replacement" };
        _local.SelectedSid = "replacement";
        Assert.Throws<InvalidOperationException>(Check);
    }

    /// <summary>检验将交给 Windows 的启动配置，拒绝继承主桌面用户路径、密码或运行时加载选项。永不执行。</summary>
    [TestMethod]
    public void IndependentStartupProcessUsesOnlyPersonalProfileAndFixedArguments()
    {
        var target = StartupTarget();
        var id = Guid.NewGuid();
        var info = target.Prepare(@"C:\Program Files\Sidetto\Sidetto.exe", @"C:\Users\Child-Test", id);
        Assert.IsNull(info.Password);
        Assert.IsTrue(info.LoadUserProfile && info.CreateNoWindow && !info.UseShellExecute);
        Assert.AreEqual(target.Account.Name, info.UserName);
        Assert.AreEqual(target.Account.Domain, info.Domain);
        Assert.AreEqual(@"C:\Users\Child-Test", info.Environment["USERPROFILE"]);
        Assert.AreEqual(@"C:\Users\Child-Test\AppData\Local", info.Environment["LOCALAPPDATA"]);
        Assert.IsFalse(info.Environment.Keys.Any(k => k.StartsWith("DOTNET_", StringComparison.OrdinalIgnoreCase)));
        CollectionAssert.AreEqual(new[] { StartupProfilePipe.Argument, id.ToString("N") }, info.ArgumentList.ToArray());
    }

    /// <summary>进程只映射最近一次扫描的编号；主进程看不到命令、图标路径或真实指纹，无法扩大目标。</summary>
    [TestMethod]
    public void StartupProfileDoesNotExportTargetsOrAcceptStaleOrDuplicateRows()
    {
        StartupEntry item = new("CurrentUser", "A", "Run (Registry64)", @"C:\Only-In-Profile\program.exe",
            "original-fingerprint", WindowsEnabled: true);
        int changes = 0;
        var commands = new StartupProfileCommands(() => [item], batch =>
        {
            Assert.AreSame(item, batch.Candidates.Single());
            item = item with { Blocked = !batch.Allowed };
            batch.Changed.Add(item);
            changes++;
        }, () => throw new AssertFailedException(), () => { });
        var scan = new StartupProfileCommand(StartupProfileAction.Scan, 0, []);
        var first = commands.Execute(scan);
        var row = first.Entries(scan).Single();
        Assert.IsNull(row.IconPath);
        Assert.AreNotEqual(item.Fingerprint, row.Fingerprint);
        var disable = new StartupProfileCommand(StartupProfileAction.Disable, first.Revision, [0]);
        Assert.Throws<InvalidDataException>(() => commands.Execute(disable with { Rows = [0, 0] }));
        Assert.Throws<InvalidDataException>(() => commands.Execute(disable with { Rows = [-1] }));
        Assert.Throws<InvalidDataException>(() => commands.Execute(disable with { Action = StartupProfileAction.Enable }));
        Assert.Throws<InvalidDataException>(() => commands.Execute(disable with { Action = StartupProfileAction.Restore }));
        Assert.IsTrue(commands.Execute(disable).Entries(disable).Single().Blocked);
        Assert.Throws<InvalidDataException>(() => commands.Execute(disable));
        Assert.AreEqual(1, changes);
    }

    /// <summary>扫描失败或混入其他账户范围时没有可操作行，但仍可从真实托管登记恢复。</summary>
    [TestMethod]
    public void StartupProfileAllowsPersonalRestoreAfterFailedScanAndRejectsOtherScopes()
    {
        bool restored = false;
        var commands = new StartupProfileCommands(() => [new("LocalMachine", "Other", "Run (Registry64)")],
            _ => Assert.Fail(), () => { restored = true; return 0; }, () => { });
        Assert.IsNull(commands.Execute(new(StartupProfileAction.Scan, 0, [])).Items);
        Assert.Throws<InvalidDataException>(() => commands.Execute(new(StartupProfileAction.Disable, 1, [0])));
        commands.Execute(new(StartupProfileAction.Restore, 1, []));
        Assert.IsTrue(restored);
    }

    /// <summary>用内存流检查有界分帧、异常回执与合法的双语个人清单。</summary>
    [TestMethod]
    public async Task StartupProfileRejectsUntrustedReplySizesAndCounts()
    {
        var command = new StartupProfileCommand(StartupProfileAction.Scan, 0, []);
        using var stream = new MemoryStream();
        await StartupProfilePipe.WriteAsync(stream, new StartupProfileReply(1, [new("标题", true, true, false, true, -1)], 0, 0), default);
        stream.Position = 0;
        var response = await StartupProfilePipe.ReadAsync<StartupProfileReply>(stream, default);
        Assert.AreEqual("标题", response.Entries(command).Single().Name);
        Assert.Throws<InvalidDataException>(() => (response with { Changed = 1 }).Entries(command));
        Assert.Throws<InvalidDataException>(() => (response with { Revision = 20 }).Entries(command));
        using var oversized = new MemoryStream(BitConverter.GetBytes(int.MaxValue));
        await Assert.ThrowsAsync<InvalidDataException>(() => StartupProfilePipe.ReadAsync<StartupProfileReply>(oversized, default));
    }

    /// <summary>仅在内存保存一条可切换的个人启动项。</summary>
    private sealed class ProfileWorker : IStartupProfile
    {
        internal readonly List<StartupProfileAction> Actions = [];
        internal bool Closed;
        private bool _blocked;

        /// <summary>普通离屏清单不带图标，禁止回退到真实系统路径。</summary>
        public Task<byte[]> IconAsync(int revision, int row, CancellationToken cancellation) =>
            Task.FromResult(Array.Empty<byte>());

        /// <summary>按每次请求返回新快照，测试操作不依赖真实进程或管道。</summary>
        public Task<StartupProfileReply> SendAsync(StartupProfileCommand request, CancellationToken cancellation)
        {
            Assert.AreEqual(Actions.Count, request.Revision);
            Actions.Add(request.Action);
            if (request.Action == StartupProfileAction.Disable) _blocked = true;
            return Task.FromResult(new StartupProfileReply(Actions.Count,
                [new("Sample", false, true, _blocked, true, -1)], request.Rows.Length, 0));
        }

        /// <summary>记录关页后通道已经撤销。</summary>
        public void Dispose() => Closed = true;
    }
}
