/*
 * 文件职责：在临时目录与独立的富文本控件中核对活动日志保留策略。
 * 验证范围：旧版命名、多窗口占用、超时与配额回收、分卷、更新诊断与复制选区。
 */
using System.Text;
using System.Collections.Concurrent;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Sidetto.App;
using Sidetto.Windows.RemoteDesktop;

namespace Sidetto.App.Tests;

[TestClass]
public sealed class ActivityLogTests
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("Sidetto.LogTest-");
    private readonly DateTime _now = DateTime.UtcNow;

    /// <summary>只移除本用例创建的临时数据。残留占用会使测试失败。</summary>
    [TestCleanup]
    public void Cleanup() => _root.Delete(true);

    /// <summary>用普通文件占住目录路径。持续故障只提示一次，恢复写入后仍保留原始级别及完整文本。</summary>
    [STATestMethod]
    public void FileFailureDoesNotSilenceTheView()
    {
        string path = Path.Combine(_root.FullName, "logs");
        File.WriteAllText(path, "占位");
        var entries = new List<(string Line, LogLevel Level)>();
        string? opened = null;
        var ui = new ConcurrentQueue<Action>();
        using var activity = new ActivityLog(path, folder => opened = folder,
            (line, level) => entries.Add((line, level)), post: ui.Enqueue);
        activity.Append("第一条", LogLevel.Info);
        activity.Append("第二条", LogLevel.Error);
        activity.FlushAsync().GetAwaiter().GetResult();
        Assert.HasCount(2, entries);
        Assert.IsTrue(ui.TryDequeue(out var showError));
        showError();
        Assert.IsTrue(ui.IsEmpty);
        Assert.HasCount(3, entries);
        Assert.Contains("INFO  第一条", entries[0].Line);
        Assert.Contains("ERROR  第二条", entries[1].Line);
        Assert.AreEqual(LogLevel.Warning, entries[2].Level);
        Assert.Contains(DisplayLanguage.IsEnglish ? "Couldn't write to the local log" : "本机日志写入失败", entries[2].Line);
        File.Delete(path);
        activity.Append("第三条", LogLevel.Warning);
        activity.OpenDirectoryAsync().GetAwaiter().GetResult();
        activity.CompleteAsync().GetAwaiter().GetResult();
        Assert.AreEqual(path, opened);
        Assert.HasCount(4, entries);
        Assert.AreEqual(entries[3].Line, File.ReadAllLines(Directory.GetFiles(path, "*.log").Single()).Single());
    }

    private sealed class SimulatedStore(Action<string> write) : IActivityLogStore
    {
        /// <summary>模拟文件系统暂停或失败。</summary>
        public void Append(string line, DateTime utcNow) => write(line);

        /// <summary>与正常写入共用操作顺序。</summary>
        public void Maintain(DateTime utcNow) => write("maintain");

        /// <summary>记录最终关闭位置。</summary>
        public void Dispose() => write("closed");
    }

    /// <summary>第一条追加被阻塞时，后续回调仍可显示和关窗；实际释放一定发生在最后一条记录之后。</summary>
    [STATestMethod]
    public void BlockedDiskDoesNotDelayDisplayOrDisposalAndKeepsEveryRecordInOrder()
    {
        using var started = new ManualResetEventSlim();
        using var unblock = new ManualResetEventSlim();
        var persisted = new List<string>();
        var displayed = new List<string>();
        int uiThread = Environment.CurrentManagedThreadId;
        int writerThread = 0;
        var store = new SimulatedStore(line =>
        {
            if (persisted.Count == 0)
            {
                writerThread = Environment.CurrentManagedThreadId;
                started.Set();
                if (!unblock.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException();
            }
            persisted.Add(line);
        });
        using var log = new ActivityLog(_root.FullName, null, (line, _) => displayed.Add(line), store);
        try
        {
            log.Append("start", LogLevel.Info);
            Assert.IsTrue(started.Wait(TimeSpan.FromSeconds(3)));
            Assert.AreNotEqual(uiThread, writerThread);
            for (int i = 0; i < 520; ++i) log.Append($"next {i}", LogLevel.Info);
            Assert.HasCount(521, displayed);
            log.Dispose();
            Assert.IsFalse(log.CompleteAsync().IsCompleted);
            log.Append("too late", LogLevel.Error);
        }
        finally
        {
            unblock.Set();
            log.CompleteAsync().GetAwaiter().GetResult();
        }
        Assert.HasCount(521, displayed);
        CollectionAssert.AreEqual(displayed.Append("closed").ToArray(), persisted);
    }

    /// <summary>维护操作不超车。写入失败连续发生只提示一次，一次成功后再失败会重新提示。</summary>
    [TestMethod]
    public async Task MaintenanceUsesTheSameQueueAndErrorsResetOnlyAfterSuccess()
    {
        var order = new List<string>();
        var reports = new List<string>();
        var writer = new ActivityLogWriter(new SimulatedStore(line =>
        {
            order.Add(line);
            if (line.StartsWith("fail", StringComparison.Ordinal)) throw new IOException(line);
        }), (_, detail) => reports.Add(detail));
        writer.Append("fail1", _now);
        writer.Maintain(_now);
        writer.Append("fail2", _now);
        writer.Append("success", _now);
        writer.Append("fail3", _now);
        await writer.CompleteAsync();
        CollectionAssert.AreEqual(new[] { "fail1", "maintain", "fail2", "success", "fail3", "closed" }, order);
        CollectionAssert.AreEqual(new[] { "fail1", "fail3" }, reports);
    }

    /// <summary>已经投递的失败回调不得在窗口销毁后访问控件。</summary>
    [STATestMethod]
    public void LateWarningIsIgnoredAfterWindowDisposal()
    {
        var ui = new ConcurrentQueue<Action>();
        var store = new SimulatedStore(line => { if (line != "closed") throw new IOException(); });
        var display = new List<string>();
        using var log = new ActivityLog(_root.FullName, null, (line, _) => display.Add(line), store, ui.Enqueue);
        log.Append("event", LogLevel.Info);
        log.FlushAsync().GetAwaiter().GetResult();
        Assert.IsTrue(ui.TryDequeue(out var warning));
        log.CompleteAsync().GetAwaiter().GetResult();
        warning();
        Assert.HasCount(1, display);
    }

    /// <summary>同一数值在登录与断开事件中含义不同，进度、可重试的拒绝与终止错误须分别显示。</summary>
    [TestMethod]
    [DataRow(RdpPreviewEvent.LogonNotice, -2, "Info", "继续登录", "signing you in")]
    [DataRow(RdpPreviewEvent.LogonNotice, 0, "Warning", "未接受登录凭据", "didn't accept your credentials")]
    [DataRow(RdpPreviewEvent.LogonNotice, 1, "Warning", "更改密码", "Change your password")]
    [DataRow(RdpPreviewEvent.LogonNotice, unchecked((int)0xC0000072), "Warning", "禁用", "disabled")]
    [DataRow(RdpPreviewEvent.LogonNotice, unchecked((int)0xC0000234), "Warning", "锁定", "locked")]
    [DataRow(RdpPreviewEvent.LogonNotice, 45678, "Info", "登录通知", "sign-in notification")]
    [DataRow(RdpPreviewEvent.Disconnected, 1, "Info", "本地断开", "This PC ended the connection")]
    [DataRow(RdpPreviewEvent.Disconnected, 4, "Error", "登录阶段", "during sign-in")]
    [DataRow(RdpPreviewEvent.Disconnected, 264, "Error", "超时", "timed out")]
    [DataRow(RdpPreviewEvent.Disconnected, 516, "Error", "无法连接到本机远程桌面服务", "Couldn't connect to the local Remote Desktop service")]
    [DataRow(RdpPreviewEvent.Disconnected, 2055, "Error", "未接受登录凭据", "didn't accept the sign-in credentials")]
    [DataRow(RdpPreviewEvent.Disconnected, 3335, "Error", "锁定", "locked")]
    [DataRow(RdpPreviewEvent.Disconnected, 8455, "Error", "已保存的凭据", "saved credentials")]
    [DataRow(RdpPreviewEvent.FatalError, 2, "Error", "内存不足", "out of memory")]
    [DataRow(RdpPreviewEvent.FatalError, 100, "Error", "致命错误", "fatal error")]
    public void RdpLogPreservesMeaningAndCode(RdpPreviewEvent kind, int code, string severity, string chinese, string english)
    {
        var entry = RdpActivityLog.Describe(new(kind, code));
        Assert.AreEqual(severity, entry.Level.ToString());
        Assert.Contains(DisplayLanguage.IsEnglish ? english : chinese, entry.Message);
        Assert.Contains(DisplayLanguage.IsEnglish ? $" {code})" : $" {code}）", entry.Message);
    }

    /// <summary>断开事件同时保留扩展原因码并给出对应说明，未知扩展原因也保留原码。</summary>
    [TestMethod]
    [DataRow(4, 10, "重新输入凭据", "fresh credentials", "代码 10", "code 10")]
    [DataRow(3335, 0, "锁定", "locked", "3335）", "3335)")]
    [DataRow(516, 999, "无法连接", "Couldn't connect", "扩展原因代码 999", "Extended reason code 999")]
    public void DisconnectIncludesExtendedReason(int code, int extended, string chinese, string english,
        string chineseCode, string englishCode)
    {
        var entry = RdpActivityLog.Describe(new(RdpPreviewEvent.Disconnected, code, extended));
        Assert.Contains(DisplayLanguage.IsEnglish ? english : chinese, entry.Message);
        Assert.Contains(DisplayLanguage.IsEnglish ? englishCode : chineseCode, entry.Message);
    }

    /// <summary>未知原因码保留原码并提示排查；连接核验异常组合断开、扩展和致命错误说明。</summary>
    [TestMethod]
    public void ErrorDescriptionCoversUnknownAndConnectionLost()
    {
        string unknown = RdpErrorDescription.DescribeDisconnect(9876);
        Assert.Contains("9876", unknown);
        Assert.Contains(DisplayLanguage.IsEnglish ? "didn't provide more detail" : "未提供此原因码的详细说明", unknown);
        Assert.AreEqual("Warning", RdpActivityLog.Describe(new(RdpPreviewEvent.Disconnected, 9876)).Level.ToString());

        string missing = RdpErrorDescription.DescribeConnectionLost(null, null, null);
        Assert.Contains(DisplayLanguage.IsEnglish ? "without a reason code" : "没有收到原因码", missing);

        string lost = RdpErrorDescription.DescribeConnectionLost(4, 10, 100);
        Assert.Contains(DisplayLanguage.IsEnglish ? "during sign-in" : "登录阶段", lost);
        Assert.Contains(DisplayLanguage.IsEnglish ? "fresh credentials" : "重新输入凭据", lost);
        Assert.Contains("Winsock", lost);
        Assert.Contains("4", lost);
        Assert.Contains("10", lost);
        Assert.Contains("100", lost);
    }

    /// <summary>生成与首版完全相同的文件名，并设置确定的大小和历史写入时间。</summary>
    private string Historical(int days, int size = 1, DirectoryInfo? parent = null)
    {
        string path = Path.Combine((parent ?? _root).FullName, $"preview-20250101-010000-{Guid.NewGuid():N}.log");
        using (var stream = File.Create(path)) stream.SetLength(size);
        File.SetLastWriteTimeUtc(path, _now.AddDays(-days));
        return path;
    }

    /// <summary>过期卷和超总容量的最旧卷应被淘汰，而用户文件、嵌套目录和较新分卷仍保留。</summary>
    [TestMethod]
    public void PrunesOwnedOldestFilesFirst()
    {
        string expired = Historical(15);
        string overBudget = Historical(10, ActivityLogStore.TotalBytes);
        string recent = Historical(2);
        string nested = Historical(20, parent: _root.CreateSubdirectory("备份"));
        string unrelated = Path.Combine(_root.FullName, "preview-manual.log");
        File.WriteAllText(unrelated, "保留");
        File.SetLastWriteTimeUtc(unrelated, _now.AddDays(-30));
        using var store = new ActivityLogStore(_root.FullName);
        store.Append("本次启动", _now);
        Assert.IsFalse(File.Exists(expired));
        Assert.IsFalse(File.Exists(overBudget));
        Assert.IsTrue(File.Exists(recent) && File.Exists(nested) && File.Exists(unrelated));
    }

    /// <summary>大量小文件只触发数量限制。活跃窗口继续写原卷，并允许普通文本读取。</summary>
    [TestMethod]
    public void PreservesActiveWriterUnderCountPressure()
    {
        using var first = new ActivityLogStore(_root.FullName);
        first.Append("第一条", _now);
        string active = _root.GetFiles().Single().FullName;
        File.SetLastWriteTimeUtc(active, _now.AddDays(-20));
        for (int i = 0; i < ActivityLogStore.MaxFiles; i++) Historical(1);
        using var second = new ActivityLogStore(_root.FullName);
        second.Append("第二个窗口", _now);
        Assert.HasCount(ActivityLogStore.MaxFiles, _root.GetFiles());
        first.Append("继续写入", _now);
        CollectionAssert.AreEqual(new[] { "第一条", "继续写入" }, File.ReadAllLines(active));
        first.Dispose();
        File.SetLastWriteTimeUtc(active, _now.AddDays(-20));
        second.Maintain(_now);
        Assert.IsFalse(File.Exists(active));
    }

    /// <summary>按实际 UTF-8 字节数换卷，超长单条显式截断且解码完整。静置窗口跨日也能回收。</summary>
    [TestMethod]
    public void RollsAndBoundsIndividualSegments()
    {
        using var store = new ActivityLogStore(_root.FullName);
        string line = new('中', ActivityLogStore.SegmentBytes / 5);
        store.Append(line, _now);
        store.Append(line, _now);
        Assert.HasCount(2, _root.GetFiles());
        foreach (var file in _root.GetFiles()) Assert.AreEqual(line + Environment.NewLine, File.ReadAllText(file.FullName));
        store.Append(new string('文', ActivityLogStore.SegmentBytes / 3 + 1), _now);
        var files = _root.GetFiles();
        Assert.HasCount(3, files);
        var largest = files.MaxBy(file => file.Length)!;
        Assert.IsTrue(largest.Length <= ActivityLogStore.SegmentBytes);
        Assert.EndsWith(UiText.LogTruncated + Environment.NewLine, File.ReadAllText(largest.FullName, new UTF8Encoding(false, true)));
        store.Maintain(_now.AddDays(16));
        Assert.IsEmpty(_root.GetFiles());
    }

    /// <summary>启动即清过期安装和重启诊断，近期日志、自备附件和非缓存目录都保持原样。</summary>
    [TestMethod]
    public void UpdateMaintenanceUsesIndividualFileAge()
    {
        var owned = _root.CreateSubdirectory(new string('a', 64));
        var fresh = _root.CreateSubdirectory(new string('b', 64));
        var other = _root.CreateSubdirectory("备份");
        foreach (var dir in new[] { owned, fresh, other })
            foreach (string name in new[] { "install.log", "restart-error.log", "notes.txt" })
            {
                string file = Path.Combine(dir.FullName, name);
                File.WriteAllText(file, "测试");
                File.SetLastWriteTimeUtc(file, dir == fresh ? _now : _now.AddDays(-15));
            }
        new UpdateDownload(root: _root.FullName).RemoveExpiredLogs();
        CollectionAssert.AreEqual(new[] { "notes.txt" }, owned.GetFiles().Select(file => file.Name).ToArray());
        Assert.HasCount(3, fresh.GetFiles());
        Assert.HasCount(3, other.GetFiles());
    }

    /// <summary>淘汰包含多行的记录时，富文本选区只保留尚在屏幕上的字符及其严重程度颜色。</summary>
    [STATestMethod]
    public void ViewRetainsSelectionAcrossEviction()
    {
        using var view = new ActivityLogView();
        view.AppendEntry("首条\r\n第二行", Color.Teal);
        view.AppendEntry("要复制", Color.Maroon);
        for (int i = 2; i < ActivityLogStore.VisibleEntries; i++) view.AppendEntry($"记录{i}", Color.Teal);
        view.Select(0, view.Text.IndexOf("要复制", StringComparison.Ordinal) + 3);
        view.AppendEntry("新增", Color.Teal);
        Assert.StartsWith("要复制\n", view.Text);
        Assert.AreEqual("要复制", view.SelectedText);
        Assert.AreEqual(Color.Maroon.ToArgb(), view.SelectionColor.ToArgb());
        view.AppendEntry("再新增", Color.Teal);
        Assert.AreEqual(0, view.SelectionLength);
        Assert.StartsWith("记录2\n", view.Text);
    }

    /// <summary>筛选保留最近 500 条原记录。淘汰第一条时只做首尾修改，保留仍能复制的选区和颜色。</summary>
    [STATestMethod]
    public void FilteredEvictionDoesNotRewriteTheWholeLogOrLoseSelection()
    {
        using var view = new ActivityLogView();
        view.AppendEntry("first\r\nline 2", LogLevel.Error);
        view.AppendEntry("hidden", LogLevel.Warning);
        view.AppendEntry("copy", LogLevel.Error);
        for (int i = 3; i < ActivityLogStore.VisibleEntries; i++) view.AppendEntry($"record{i}", LogLevel.Error);
        Assert.IsTrue(view.SetFilter(LogLevel.Error));
        Assert.IsFalse(view.Text.Contains("hidden"));
        view.Select(view.Text.IndexOf("copy", StringComparison.Ordinal), 4);
        var color = view.SelectionColor;
        int changes = 0;
        view.TextChanged += (_, _) => changes++;
        view.AppendEntry("last", LogLevel.Error);
        Assert.IsTrue(changes <= 2, $"Unexpected whole-log change count: {changes}");
        Assert.StartsWith("copy\n", view.Text);
        Assert.AreEqual("copy", view.SelectedText);
        Assert.AreEqual(color.ToArgb(), view.SelectionColor.ToArgb());
        changes = 0;
        view.AppendEntry("new warning", LogLevel.Warning);
        Assert.IsFalse(view.SetFilter(LogLevel.Error));
        Assert.AreEqual(0, changes);
        view.AppendEntry("new info", LogLevel.Info);
        Assert.StartsWith("record3\n", view.Text);
        Assert.AreEqual(0, view.SelectionLength);
        Assert.IsTrue(view.SetFilter(LogLevel.Warning));
        Assert.AreEqual("new warning\n", view.Text);
        Assert.IsTrue(view.SetFilter(null));
        Assert.StartsWith("record3\n", view.Text);
        Assert.EndsWith("last\nnew warning\nnew info\n", view.Text);
        view.AppendEntry("after return", LogLevel.Error);
        Assert.StartsWith("record4\n", view.Text);
    }
}
