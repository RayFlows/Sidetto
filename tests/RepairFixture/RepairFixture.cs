/*
 * 文件职责：用隔离安装记录、内存 HTTP 和真实窗口验收同版本修复。
 * 只在验收脚本指定的临时构建中编译，不启动会话，不进入用户的主窗口。
 */
using System.Net;
using System.Net.Http;

namespace Sidetto.App;

internal static class RepairFixture
{
    /// <summary>缓存里的工作进程继续走生产代码。测试窗口和重启回执只使用专属目录。</summary>
    [STAThread]
    private static int Main(string[] args)
    {
        if (args is [_, var pipe, ..] && pipe.StartsWith("Sidetto.Repair.", StringComparison.Ordinal))
            return Updater.InstallWorker.Run(args);
        string dir = AppContext.BaseDirectory;
        var run = new DirectoryInfo(dir).Parent!;
        if (!Guid.TryParseExact(run.Name, "D", out _) || !File.Exists(Path.Combine(run.FullName, "install-manifest.json"))) return 3;
        if (args is ["--restore-startup-items", ..]) return 0;
        string registration = $@"Software\Microsoft\Windows\CurrentVersion\Uninstall\{{{run.Name}}}_is1";
        string key = $@"Software\Sidetto.Tests\{run.Name}";
        DisplayLanguage.Apply(DisplayLanguage.Read(key, initialize: true, registration: registration));
        if (args.Length == 0)
        {
            File.WriteAllText(Path.Combine(run.FullName, "restarted.txt"), System.Globalization.CultureInfo.CurrentUICulture.Name);
            return 0;
        }
        string action = args.Single();
        using var http = new HttpClient(new Files(run.FullName));
        var build = ReleaseUpdateFeed.FromBuild();
        var feed = new ReleaseUpdateFeed(http, build.Current.Text, "RayFlows/Sidetto", "fouramstage/Sidetto", build.SigningKey)
            { ProjectFeed = new(http, build.SigningKey!) };
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        using var window = new RepairWindow(feed, new(key),
            registration: registration, download: new(http, Path.Combine(run.FullName, "cache")))
            { Opacity = 0, ShowInTaskbar = false };
        using var timer = new System.Windows.Forms.Timer { Interval = 120 };
        int stage = 0;
        long end = Environment.TickCount64 + 60000;
        timer.Tick += (_, _) =>
        {
            var controls = All(window).ToArray();
            var primary = controls.OfType<Button>().FirstOrDefault(b => b.Visible && b.Enabled &&
                (b.Text == UiText.DownloadRepair || b.Text == UiText.RepairRestart));
            if (Environment.TickCount64 >= end)
            {
                File.WriteAllLines(Path.Combine(run.FullName, "timeout.txt"), controls.Select(c => c.Text));
                Environment.Exit(4);
            }
            if (stage == 0 && (primary != null || controls.Any(c => c.Text == UiText.FilesIntact)))
            {
                using var shot = new Bitmap(window.ClientSize.Width, window.ClientSize.Height);
                window.Controls[0].DrawToBitmap(shot, new Rectangle(Point.Empty, shot.Size));
                shot.Save(Path.Combine(run.FullName, action + ".png"));
                if (action == "healthy") { window.Close(); stage = primary == null ? 3 : -1; return; }
                if (primary?.Text != UiText.DownloadRepair) return;
                stage++;
                primary.PerformClick();
            }
            else if (stage == 1 && action == "cancel" && controls.OfType<Button>()
                .FirstOrDefault(b => b.Visible && b.Text == UiText.Cancel) is { } cancel)
            {
                stage++;
                cancel.PerformClick();
            }
            else if (stage == 2 && action == "cancel" && controls.Any(c => c.Text == UiText.Canceled))
            { stage++; window.Close(); }
            else if (stage == 1 && primary?.Text == UiText.RepairRestart && action != "cancel")
            { stage++; primary.PerformClick(); }
        };
        timer.Start();
        var result = window.ShowDialog();
        if (stage == 3 && window.Handoff == null) return 0;
        if (result != DialogResult.OK || window.Handoff == null)
        {
            File.WriteAllLines(Path.Combine(run.FullName, action + "-failure.txt"),
                new[] { $"DialogResult={result}", $"Stage={stage}", $"Handoff={window.Handoff != null}" }
                    .Concat(All(window).Select(c => $"{c.GetType().Name}: {c.Text}")));
            return 5;
        }
        window.Handoff.Commit();
        return 0;
    }

    /// <summary>只遍历本次验收创建的窗体控件。</summary>
    private static IEnumerable<Control> All(Control parent) =>
        parent.Controls.Cast<Control>().SelectMany(c => All(c).Prepend(c));

    /// <summary>所有请求都在进程内处理，模拟国内源失效后切换到另一条线路。</summary>
    private sealed class Files(string folder) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
        {
            var uri = request.RequestUri!;
            if (uri.Host == "cnb.cool" || uri.AbsolutePath == "/v2/compatibility.json") return new(HttpStatusCode.NotFound);
            string name = uri.AbsolutePath.StartsWith("/v2/manifests/", StringComparison.Ordinal)
                ? "install-manifest.json" : Path.GetFileName(uri.AbsolutePath);
            if (name.EndsWith(".exe", StringComparison.Ordinal)) await Task.Delay(500, cancel);
            return new(HttpStatusCode.OK) { Content = new StreamContent(File.OpenRead(Path.Combine(folder, name))) };
        }
    }
}
