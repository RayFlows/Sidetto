/*
 * 文件职责：从高级设置和独立修复工具检查当前安装，确认后下载同版安装包并准备交接。
 * 窗口使用系统字体，缺少随包字体时也能显示。关闭或取消均不会提交安装。
 */
using System.Net.Http;
using System.Security.Cryptography;

namespace Sidetto.App;

internal sealed class RepairWindow : Form
{
    private readonly ReleaseUpdateFeed _feed;
    private readonly UpdatePreferences _preferences;
    private readonly Func<Form, Task<bool>>? _beforeInstall;
    private readonly string _registration;
    private readonly UpdateDownload _download;
    private readonly Font _body = new("Microsoft YaHei UI", 10), _heading = new("Microsoft YaHei UI", 15, FontStyle.Bold),
        _hint = new("Microsoft YaHei UI", 9);
    private readonly Label _title = new() { AutoSize = true, Text = "正在检查安装文件…" };
    private readonly Panel _details = new() { Dock = DockStyle.Fill, Margin = new Padding(2, 10, 2, 8) };
    private readonly TableLayoutPanel _sources = new() { ColumnCount = 2, AutoSize = true, Dock = DockStyle.Fill, Visible = false };
    private readonly Label _status = new() { AutoSize = true, Dock = DockStyle.Fill, UseMnemonic = false };
    private readonly ReleaseProgressBar _progress = new() { Dock = DockStyle.Fill, Height = 8, AccessibleName = "修复进度" };
    private readonly PaperCommandButton _primary = PaperCommandButton.DialogAction("重新检查", true),
        _close = PaperCommandButton.DialogAction("取消");
    private CancellationTokenSource? _operation;
    private RepairReport? _report;
    private VerifiedUpdate? _verified;
    internal UpdateHandoff? Handoff { get; private set; }

    /// <summary>独立入口从屏幕中央打开，主窗口入口由调用方指定所有者。测试使用隔离检查和下载目录。</summary>
    internal RepairWindow(ReleaseUpdateFeed feed, UpdatePreferences preferences, Func<Form, Task<bool>>? beforeInstall = null,
        string registration = DesktopRestart.UninstallKey, UpdateDownload? download = null)
    {
        _feed = feed;
        _preferences = preferences;
        _beforeInstall = beforeInstall;
        _registration = registration;
        _download = download ?? new();
        Text = "Sidetto 修复工具";
        Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath!);
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = beforeInstall == null ? FormStartPosition.CenterScreen : FormStartPosition.CenterParent;
        Font = _body;
        BackColor = PaperFieldSurface.Paper;
        ForeColor = PaperFieldSurface.Ink;
        ClientSize = new Size(546, 348);
        MinimumSize = new Size(506, 350);
        MinimizeBox = beforeInstall == null;
        _title.Font = _heading;
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(22, 16, 22, 14), ColumnCount = 1, RowCount = 7 };
        grid.ColumnStyles.Add(new(SizeType.Percent, 100));
        for (int i = 0; i < grid.RowCount; i++)
            grid.RowStyles.Add(i == 2 ? new(SizeType.Percent, 100) : new(SizeType.AutoSize));
        grid.Controls.Add(_title, 0, 0);
        grid.Controls.Add(new Label { Text = $"Sidetto  {feed.Current.Text}", AutoSize = true }, 0, 1);
        grid.Controls.Add(_details, 0, 2);
        _sources.ColumnStyles.Add(new(SizeType.Percent, 50));
        _sources.ColumnStyles.Add(new(SizeType.Percent, 50));
        grid.Controls.Add(_sources, 0, 3);
        grid.Controls.Add(_progress, 0, 4);
        grid.Controls.Add(_status, 0, 5);
        var actions = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft,
            Margin = new Padding(0, 10, 0, 0) };
        actions.Controls.AddRange([_primary, _close]);
        grid.Controls.Add(actions, 0, 6);
        Controls.Add(grid);
        _primary.Click += async (_, _) => await RunAsync();
        _close.Click += (_, _) =>
        {
            if (_operation != null) _operation.Cancel();
            else Close();
        };
        CancelButton = _close;
        // WinForms 为 CancelButton 自动设置 Cancel。下载时按 Esc 只取消传输，保留检查结果。
        _close.DialogResult = DialogResult.None;
        Shown += async (_, _) => await RunAsync();
    }

    /// <summary>检查、选择下载源和确认修复分开进行，下载完成后等待用户操作。</summary>
    private async Task RunAsync()
    {
        if (_operation != null) return;
        using var operation = _operation = new CancellationTokenSource();
        var token = operation.Token;
        _close.Text = "取消";
        _primary.Enabled = _sources.Enabled = false;
        _progress.Style = ProgressBarStyle.Marquee;
        _progress.Visible = true;
        _status.Text = "";
        try
        {
            if (_report == null)
            {
                _primary.Visible = false;
                ShowDetails("正在检查安装文件…", "正在获取当前版本的安装文件清单，并核对程序、字体和许可文件。");
                if (_feed.ProjectFeed == null) throw new InvalidOperationException("此版本未配置在线修复。请使用同版本安装包重新安装。");
                var report = await StartupUserAccess.AsUser(() => InstallationRepair.CheckAsync(_feed,
                    InstallationRepair.RegisteredDirectory(_feed.Current, _registration), token));
                token.ThrowIfCancellationRequested();
                _report = report;
                if (report.Issues.Length == 0)
                {
                    if (WindowState == FormWindowState.Normal)
                    {
                        MinimumSize = new Size(MinimumSize.Width, LogicalToDeviceUnits(235));
                        ClientSize = new Size(ClientSize.Width, LogicalToDeviceUnits(220));
                    }
                    ShowDetails("安装文件完整", $"已核对 {report.Manifest.Files.Length} 个文件，均与当前版本一致。无需修复。");
                    return;
                }
                ShowDetails($"发现 {report.Issues.Length} 个异常文件", string.Join(Environment.NewLine, report.Issues));
                _status.Text = $"将下载同版本安装包（{report.Manifest.Size / 1048576d:0.#} MB）。修复后会保留您的设置和登录凭据。";
                AddSources(report.Offer);
                _primary.Text = "下载修复包";
                _primary.Visible = true;
                return;
            }
            _status.Text = "正在核对版本…";
            if (!await _feed.CanProceedAsync(_report.Offer, _preferences.ReceivePrereleases(null), token))
                throw new InvalidOperationException("当前版本已暂停安装，请检查更新或稍后重试。");
            token.ThrowIfCancellationRequested();
            if (_verified == null)
            {
                var package = await DownloadAsync(_report.Offer, operation);
                token.ThrowIfCancellationRequested();
                _verified = package;
                _primary.Text = "修复并重启";
                _status.Text = "安装包已校验。修复会替换同版本的程序文件，完成后重新打开 Sidetto。";
                return;
            }
            _status.Text = "正在准备修复…";
            var directory = InstallationRepair.RegisteredDirectory(_feed.Current, _registration);
            if (_beforeInstall != null && !await _beforeInstall(this))
            {
                _status.Text = "已取消修复，当前连接已保留。";
                return;
            }
            token.ThrowIfCancellationRequested();
            Handoff = await UpdateHandoff.PrepareAtPathAsync(_verified, directory, token, _report.Ticket(Environment.ProcessPath!));
            token.ThrowIfCancellationRequested();
            DialogResult = DialogResult.OK;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or HttpRequestException or
            OperationCanceledException or UnauthorizedAccessException or InvalidOperationException or CryptographicException or
            System.ComponentModel.Win32Exception or System.Security.SecurityException or FormatException or ArgumentException)
        {
            Handoff?.Dispose();
            Handoff = null;
            string message = ex switch
            {
                OperationCanceledException when token.IsCancellationRequested => "已取消。",
                OperationCanceledException => "操作超时，请稍后重试。",
                HttpRequestException or HttpIOException => "网络连接中断，请稍后重试。",
                _ => ex.Message
            };
            if (_report == null) ShowDetails("检查未完成", message);
            else _status.Text = message;
            _primary.Visible = true;
        }
        finally
        {
            _operation = null;
            _progress.Visible = false;
            _close.Text = "关闭";
            _sources.Enabled = _verified == null;
            _primary.Enabled = true;
        }
    }

    /// <summary>检查结果和失败原因共用更新窗口的滚动区域。</summary>
    private void ShowDetails(string title, string details)
    {
        _title.Text = title;
        if (_details.Controls.Count != 0) _details.Controls[0].Dispose();
        _details.Controls.Add(new ReleaseNotesFrame(details));
    }

    /// <summary>沿用更新窗口里选择的下载源，自动换源时保留用户偏好。</summary>
    private void AddSources(ReleaseOffer offer)
    {
        bool preferred = _preferences.PreferDomesticSource();
        foreach (var source in offer.Sources)
        {
            var option = new ReleaseSourceOption(source, _hint) { Dock = DockStyle.Fill, Checked = source.Domestic == preferred };
            option.Height = option.GetPreferredSize(Size.Empty).Height;
            option.CheckedChanged += (_, _) =>
            {
                if (!option.Checked || _operation != null) return;
                try { _preferences.SetDownloadSource(source.Domestic); }
                catch (Exception ex) when (UpdatePreferences.IsAccessError(ex)) { _status.Text = "本次选择未能保存。"; }
            };
            _sources.Controls.Add(option);
        }
        _sources.Visible = true;
    }

    /// <summary>签名或摘要不符时停止，只有网络中断时自动换一次线路。</summary>
    private async Task<VerifiedUpdate> DownloadAsync(ReleaseOffer offer, CancellationTokenSource operation)
    {
        var options = _sources.Controls.OfType<ReleaseSourceOption>().OrderByDescending(item => item.Checked).ToArray();
        foreach (var option in options)
        {
            option.Checked = true;
            var progress = new Progress<int>(value =>
            {
                if (_operation != operation || !option.Checked) return;
                _progress.Style = value < 0 ? ProgressBarStyle.Marquee : ProgressBarStyle.Continuous;
                if (value >= 0) _progress.Value = value;
                _status.Text = value < 0 ? "正在下载修复包…" : $"正在下载修复包　{value}%";
            });
            try
            {
                return await StartupUserAccess.AsUser(() => _download.FetchAsync(offer, option.Source,
                    _feed.SigningKey, progress, operation.Token));
            }
            catch (Exception ex) when (option == options[0] && !operation.IsCancellationRequested &&
                ex is HttpRequestException or HttpIOException or OperationCanceledException)
            { _status.Text = "下载中断，正在切换下载来源…"; }
        }
        throw new HttpRequestException();
    }

    /// <summary>点关闭时等待当前操作取消，避免在窗口释放后继续交接。</summary>
    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (_operation != null && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            _operation.Cancel();
        }
        base.OnFormClosing(e);
    }

    /// <summary>取消尚未提交的安装，释放字体与窗口图标。</summary>
    protected override void Dispose(bool disposing)
    {
        if (disposing && !IsDisposed)
        {
            _operation?.Cancel();
            Handoff?.Dispose();
            _heading.Dispose();
            _hint.Dispose();
            _body.Dispose();
            Icon?.Dispose();
        }
        base.Dispose(disposing);
    }
}
