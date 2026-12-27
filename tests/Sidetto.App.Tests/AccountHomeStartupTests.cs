// 文件职责：以模拟启动清单离屏验证主桌面和独立账户助手的操作入口，不读取实际 Windows 启动项。
using System.Collections.Concurrent;

namespace Sidetto.App.Tests;

public sealed partial class AccountHomeTests
{
    /// <summary>个人清单按名称显示但提交原编号。展开只读项不能替换已回读的开关，也不能藏起还原入口。</summary>
    [STATestMethod]
    public void StartupReadOnlyGroupPreservesRestoreRowAndSnapshotIndexes()
    {
        using var page = new PaperScrollPage { Size = new(580, 420) };
        using var hints = new ToolTip();
        StartupEntry? clicked = null;
        var list = new StartupAppList(page, page.Font, page.Font, hints, row => clicked = row.Entry);
        page.SetPageContent(list);
        page.CreateControl();
        StartupProfileItem[] snapshot =
        [
            new("Zulu", false, true, false, true, -1),
            new("Disabled", false, false, false, true, 1),
            new("Alpha", true, false, true, true, 1)
        ];
        var entries = new StartupProfileReply(1, snapshot, 0, 0).Entries(new(StartupProfileAction.Scan, 0, []));
        list.Render(entries);
        var rows = All(page).OfType<StartupAppRow>().ToArray();
        CollectionAssert.AreEqual(new[] { "Alpha", "Zulu" }, rows.Select(r => r.Text).ToArray());
        Assert.AreSame(entries[2], rows[0].Entry);
        var click = typeof(CheckBox).GetMethod("OnClick", Private)!;
        click.Invoke(rows[0], [EventArgs.Empty]);
        Assert.AreEqual("2", clicked?.Fingerprint);
        Button(page, string.Format(UiText.ShowReadOnly, 1)).PerformClick();
        var disabled = All(page).OfType<StartupAppRow>().Single(r => r.Text == "Disabled");
        clicked = null;
        click.Invoke(disabled, [EventArgs.Empty]);
        Assert.IsNull(clicked);
        Button(page, UiText.HideReadOnly).PerformClick();
        Assert.IsTrue(disabled.IsDisposed);
        Assert.AreSame(rows[1], All(page).OfType<StartupAppRow>().Single(r => r.Text == "Zulu"));
        click.Invoke(rows[1], [EventArgs.Empty]);
        Assert.AreEqual("0", clicked?.Fingerprint);
    }

    /// <summary>新版首页和子会话助手都有三种批量动作。失去证明后，助手只保留还原入口。</summary>
    [STATestMethod]
    public void StartupActionsShareTheSameScopeInBothEditors()
    {
        using var ui = new StartupUi();
        using var host = new Panel { Size = new(1100, 740) };
        StartupEntry open = new("CurrentUser", "Open", "Run (Registry64)", Fingerprint: "A", WindowsEnabled: true);
        var blocked = open with { Name = "Closed", Fingerprint = "B", Blocked = true };
        StartupEntry[] entries = [open, blocked];
        using var form = Create(host, startupInventory: new StartupStore(entries));
        Button(host, UiText.HomeSettings).PerformClick();
        Button(host, UiText.HomeStartup).PerformClick();
        ui.Until(() => !form.StartupItemsBusy);

        using var editor = new IndependentStartupEditor("Example", new StartupRegistrations(personalOnly: true),
            () => throw new AssertFailedException("离屏展示不应查询真实会话。"));
        editor.Present(true, entries);
        Button InAssistant(string title) => All(editor).OfType<SettingsActionRow>().Single(c => c.Text == title);
        foreach (string title in new[] { UiText.EnableAll, UiText.DisableAll, UiText.RestoreAllStartupApps })
        {
            Assert.IsTrue(Button(host, title).Enabled);
            Assert.IsTrue(InAssistant(title).Enabled);
        }
        editor.Present(false, entries);
        Assert.IsFalse(InAssistant(UiText.EnableAll).Enabled);
        Assert.IsFalse(InAssistant(UiText.DisableAll).Enabled);
        Assert.IsTrue(InAssistant(UiText.RestoreAllStartupApps).Enabled);
        Assert.AreEqual(blocked.Name, All(editor).OfType<StartupAppRow>().Single().Text);
        editor.Present(true, [blocked with { ReadOnlyReason = UiText.DisabledByWindows, WindowsEnabled = false }]);
        Assert.IsFalse(InAssistant(UiText.EnableAll).Enabled);
        Assert.IsTrue(InAssistant(UiText.RestoreAllStartupApps).Enabled);
    }

    /// <summary>没有快照且扫描失败时，两类账户都能还原实际规则，但不能借空列表新增、修改规则。</summary>
    [STATestMethod]
    public void RestoreRemainsAvailableWithoutAnInventory()
    {
        using var ui = new StartupUi();
        using var host = new Panel { Size = new(1100, 740) };
        var store = new StartupStore(null);
        using var form = Create(host, startupInventory: store);
        Button(host, UiText.HomeSettings).PerformClick();
        Button(host, UiText.HomeStartup).PerformClick();
        ui.Until(() => !form.StartupItemsBusy);
        Assert.AreEqual(1, store.Scans);
        Assert.IsFalse(Button(host, UiText.EnableAll).Enabled);
        Assert.IsFalse(Button(host, UiText.DisableAll).Enabled);
        Assert.IsTrue(Button(host, UiText.RestoreAllStartupApps).Enabled);
        // 已模拟用户完成确认，不显示弹窗。恢复和随后再失败的扫描都只走内存替身。
        var restore = (Task)typeof(ParchmentPreviewForm).GetMethod("RestoreStartupAsync", Private)!.Invoke(form, null)!;
        ui.Until(() => restore.IsCompleted);
        Assert.IsTrue(restore.IsCompletedSuccessfully, restore.Exception?.ToString());
        Assert.AreEqual(1, store.Restores);
        Assert.AreEqual(2, store.Scans);
        Assert.IsFalse(store.FileAccessOnUi);
        Assert.IsTrue(Button(host, UiText.RestoreAllStartupApps).Enabled);
        string status = ((Label)Field(form, "_startupScanStatus")).Text;
        StringAssert.Contains(status, UiText.StartupAppsRestored);
        StringAssert.Contains(status, UiText.ScanRetry);

        // 先核验会话，再枚举个人登记。探测失败应立即返回，不能触碰 Windows 启动项。
        using var editor = new IndependentStartupEditor("Example", new StartupRegistrations(personalOnly: true),
            () => throw new IOException("模拟读取失败"));
        var read = editor.ScanAsync();
        ui.Until(() => read.IsCompleted);
        Assert.IsTrue(read.IsCompletedSuccessfully, read.Exception?.ToString());
        foreach (var action in All(editor).OfType<SettingsActionRow>())
            Assert.AreEqual(action.Text == UiText.RestoreAllStartupApps, action.Enabled);
        Assert.IsTrue(All(editor).OfType<SettingsActionRow>().Any(button => button.Text == UiText.RestoreAllStartupApps));
    }

    /// <summary>用户在忙碌状态刚解除时立即点回开关，必须提交 Windows 回读的定义。</summary>
    [STATestMethod]
    public void StartupToggleUsesReadbackBeforeAcceptingAnotherClick()
    {
        using var ui = new StartupUi();
        using var host = new Panel { Size = new(1100, 740) };
        var store = new StartupStore([new("CurrentUser", "Test", "Run (Registry64)", Fingerprint: "original")]);
        using var form = Create(host, startupInventory: store);
        Button(host, UiText.HomeSettings).PerformClick();
        Button(host, UiText.HomeStartup).PerformClick();
        ui.Until(() => !form.StartupItemsBusy);
        var row = All(host).OfType<StartupAppRow>().Single();
        var click = typeof(CheckBox).GetMethod("OnClick", Private)!;
        click.Invoke(row, [EventArgs.Empty]);
        store.Commit.SetResult();
        ui.Until(() => !form.StartupItemsBusy);
        Assert.IsFalse(row.Checked);
        click.Invoke(row, [EventArgs.Empty]);
        Assert.AreEqual("new", store.LastCandidate?.Fingerprint);
        Assert.IsTrue(store.LastCandidate?.Blocked);
        ui.Until(() => !form.StartupItemsBusy);
        Assert.IsTrue(row.Checked);
    }

    /// <summary>慢写入期间拦截重复操作；离开后重开同一页，后台回读只作用于新行。</summary>
    [STATestMethod]
    public void StartupToggleCompletesOnReopenedPageAndExcludesCompetingActions()
    {
        using var ui = new StartupUi();
        using var host = new Panel { Size = new(1100, 740) };
        var store = new StartupStore([new("CurrentUser", "Test", "Run (Registry64)", Fingerprint: "original")]);
        using var form = Create(host, startupInventory: store);
        Button(host, UiText.HomeSettings).PerformClick();
        Button(host, UiText.HomeStartup).PerformClick();
        ui.Until(() => !form.StartupItemsBusy);
        var row = All(host).OfType<StartupAppRow>().Single();
        var click = typeof(CheckBox).GetMethod("OnClick", Private)!;
        click.Invoke(row, [EventArgs.Empty]);
        Assert.IsTrue(form.StartupItemsBusy);
        Assert.IsTrue(row.Checked);
        Assert.IsFalse(Button(host, UiText.ScanNow).Enabled);
        Assert.IsFalse(Button(host, UiText.RestoreAllStartupApps).Enabled);
        click.Invoke(row, [EventArgs.Empty]);
        Assert.AreEqual(1, store.Changes);
        Button(host, UiText.HomeConnection).PerformClick();
        Assert.IsTrue(row.IsDisposed);
        Button(host, UiText.HomeStartup).PerformClick();
        Assert.IsTrue(form.StartupItemsBusy);
        Assert.IsFalse(Button(host, UiText.DisableAll).Enabled);
        Assert.IsTrue(All(host).OfType<StartupAppRow>().Single().Checked);
        store.Commit.SetResult();
        ui.Until(() => !form.StartupItemsBusy);
        Assert.IsTrue(store.CompletedOnUi);
        Assert.AreEqual(0, store.Scans, ((Label)Field(form, "_startupScanStatus")).Text);
        Assert.IsFalse(All(host).OfType<StartupAppRow>().Single().Checked);
        Assert.IsTrue(Button(host, UiText.EnableAll).Enabled);
        Assert.IsTrue(Button(host, UiText.RestoreAllStartupApps).Enabled);
        var preference = All(host).OfType<SettingsSwitch>().Single(item => item.Text == UiText.ScanOnStartup);
        preference.Checked = true;
        ui.Until(() => !form.StartupItemsBusy);
        Assert.AreEqual(true, store.Saved?.OnLaunch);
        Assert.IsFalse(store.FileAccessOnUi);
    }

    /// <summary>离屏测试没有 Application.Run。只在创建控件的 STA 上派发本用例的回调，不处理其他窗口的消息。</summary>
    private sealed class StartupUi : SynchronizationContext, IDisposable
    {
        private readonly SynchronizationContext? _previous = Current;
        private readonly BlockingCollection<Action> _pending = new();

        /// <summary>让每一次 await 都可以回到当前 STA。</summary>
        internal StartupUi() => SetSynchronizationContext(this);

        /// <summary>允许后台读取完成后线程安全地排入回调。</summary>
        public override void Post(SendOrPostCallback callback, object? state) => _pending.Add(() => callback(state));

        /// <summary>执行回调直到指定操作结束，超时不能假定成功。</summary>
        internal void Until(Func<bool> done)
        {
            while (!done())
            {
                Assert.IsTrue(_pending.TryTake(out var callback, 5000), "等待启动项的界面回调超时。");
                callback();
            }
        }

        /// <summary>恢复测试框架原有上下文。</summary>
        public void Dispose()
        {
            SetSynchronizationContext(_previous);
            _pending.Dispose();
        }
    }

    /// <summary>用可暂停的写入和固定失败的扫描模拟慢磁盘；全部读写都在内存中。</summary>
    private sealed class StartupStore(StartupEntry[]? entries) : IStartupInventory
    {
        private readonly int _ui = Environment.CurrentManagedThreadId;
        internal bool FileAccessOnUi { get; private set; }
        internal StartupEntry? LastCandidate;
        internal int Changes, Scans, Restores;
        internal bool CompletedOnUi;
        internal StartupScanPreferences? Saved;
        internal TaskCompletionSource Commit { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public string GateDirectory => "test";

        /// <summary>记录同步读写在何处执行，不接触真实设置。</summary>
        private void ObserveAccess() => FileAccessOnUi |= Environment.CurrentManagedThreadId == _ui;

        /// <summary>默认不开启自动扫描。</summary>
        public StartupScanPreferences Preferences() { ObserveAccess(); return new(); }

        /// <summary>只保留本次设置。</summary>
        public void SavePreferences(StartupScanPreferences preferences) { ObserveAccess(); Saved = preferences; }

        /// <summary>缓存缺失时由页面决定是否扫描。</summary>
        public StartupSnapshot? Cached()
        {
            ObserveAccess();
            return entries == null ? null : new(StartupInventory.Schema, DateTimeOffset.UtcNow, entries, []);
        }

        /// <summary>模拟启动项枚举不可用，不启动扫描进程。</summary>
        public Task<StartupSnapshot> ScanAsync(CancellationToken token)
        {
            ObserveAccess();
            Scans++;
            throw new IOException("模拟扫描失败");
        }

        /// <summary>直到测试明确允许完成才回传新状态。</summary>
        public async Task<StartupSnapshot> ApplyAsync(StartupSnapshot snapshot, StartupRuleBatch batch,
            Func<List<StartupRuleBatch.Repair>, IReadOnlySet<StartupRuleBatch.Repair>> confirmRepairs)
        {
            LastCandidate = batch.Candidates.Single();
            Changes++;
            await Commit.Task;
            CompletedOnUi = Environment.CurrentManagedThreadId == _ui;
            var entry = batch.Candidates.Single() with { Blocked = !batch.Allowed, Fingerprint = "new" };
            batch.Changed.Add(entry);
            return snapshot with { Entries = [entry] };
        }

        /// <summary>仅记录恢复请求。</summary>
        public int RestoreOriginal() { ObserveAccess(); Restores++; return 0; }
    }
}
