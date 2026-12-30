// 文件职责：在离屏窗口中模拟更新源和下载失败。没有网络、文件写入、安装和提权操作。
using System.Net;
using System.Net.Http;

namespace Sidetto.App.Tests;

public sealed partial class AccountHomeTests
{
    private sealed class UnavailableFeed : HttpMessageHandler
    {
        /// <summary>模拟远端限流。异常消息中的标志不能出现在日志中。</summary>
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromException<HttpResponseMessage>(new HttpRequestException("private-address", null, HttpStatusCode.TooManyRequests));
    }

    /// <summary>后台检查不弹窗、不挂错误标记。用户点检查时提供可见反馈，允许重试。</summary>
    [STATestMethod]
    public void ManualAndStartupUpdateFailuresHaveDifferentUrgency()
    {
        using var http = new HttpClient(new UnavailableFeed());
        using var root = new Panel { Size = new(772, 544) };
        using var form = Create(root, updates: new(http, "0.4.0", "example/Sidetto"));
        var check = typeof(ParchmentPreviewForm).GetMethod("CheckUpdatesAsync", Private)!;
        var log = Button(root, UiText.ActivityLog);
        var view = (ActivityLogView)Field(form, "_eventLog");
        ((Task)check.Invoke(form, [true])!).GetAwaiter().GetResult();
        Assert.AreNotEqual(UiText.HomeLogError, log.AccessibleDescription);
        StringAssert.Contains(view.Text, "WARNING");
        StringAssert.Contains(view.Text, "HTTP 429");
        Button(root, UiText.HomeGeneral).PerformClick();
        var row = Button(root, UiText.CheckNow);
        row.PerformClick();
        Assert.IsTrue(row.Enabled);
        StringAssert.Contains(((Label)Field(form, "_updateStatus")).Text, UiText.UpdateRateLimited);
        Assert.AreEqual(UiText.HomeLogError, log.AccessibleDescription);
        Assert.IsFalse(view.Text.Contains("private-address"));
        log.PerformClick();
        Button(root, UiText.HomeLogError).PerformClick();
        StringAssert.Contains(view.Text, "HTTP 429");
        StringAssert.Contains(view.Text, UiText.UpdateRateLimited);
        Assert.IsFalse(form.IsHandleCreated);
    }

    /// <summary>第一次下载中断，自动换源。手动取消不算错误，校验失败不得进入安装。</summary>
    [STATestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void BackgroundDownloadDistinguishesCancelFromVerificationFailure(bool cancel)
    {
        var version = ReleaseVersion.Parse("0.4.1")!;
        var address = new Uri("https://example.invalid/");
        var offer = new ReleaseOffer(version, address, "", [new(true, address), new(false, address)]);
        var reports = new List<(string Text, LogLevel Level)>();
        var attempts = new List<bool>();
        ReleaseUpdateWindow? window = null;
        Task<VerifiedUpdate> Download(UpdateSource source, IProgress<int> progress, CancellationToken token)
        {
            attempts.Add(source.Domestic);
            if (attempts.Count == 1) throw new HttpRequestException("private-address");
            if (cancel)
            {
                ((CancellationTokenSource)Field(window!, "_transfer")).Cancel();
                token.ThrowIfCancellationRequested();
            }
            throw new InvalidDataException("private-file");
        }
        using var dialog = window = new ReleaseUpdateWindow(ReleaseVersion.Parse("0.4.0")!, offer, Download,
            _ => throw new AssertFailedException(), () => Assert.Fail(), default,
            report: (text, level) => reports.Add((text, level)));
        var run = typeof(ReleaseUpdateWindow).GetMethod("RunPrimaryAsync", Private)!;
        ((Task)run.Invoke(dialog, null)!).GetAwaiter().GetResult();
        CollectionAssert.AreEqual(new[] { true, false }, attempts);
        Assert.AreEqual(LogLevel.Warning, reports[0].Level);
        Assert.AreEqual(cancel ? 1 : 2, reports.Count);
        if (!cancel)
        {
            Assert.AreEqual(LogLevel.Error, reports[1].Level);
            StringAssert.Contains(reports[1].Text, UiText.UpdateVerifyError);
        }
        Assert.IsFalse(reports.Any(r => r.Text.Contains("private-")));
        Assert.AreEqual(UiText.RetryDownload, ((Button)Field(dialog, "_primary")).Text);
        Assert.IsFalse(dialog.HasAcceptedUpdate || dialog.IsHandleCreated);
    }
}
