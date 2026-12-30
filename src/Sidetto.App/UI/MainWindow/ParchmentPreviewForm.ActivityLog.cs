// 文件职责：维护活动日志页的筛选和未读错误。后台事件不打断当前编辑或改变用户正在看的筛选。
namespace Sidetto.App;

internal sealed partial class ParchmentPreviewForm
{
    private readonly List<(HomeLink Link, LogLevel? Filter)> _logTabs = [];
    private bool _unreadError;

    /// <summary>警告可能只是一次重试。只对当前页面看不到的错误保留一个标记。</summary>
    private void AppendLogLine(string line, LogLevel level)
    {
        _eventLog?.AppendEntry(line, level);
        if (!_accountHome || _logLink == null || _unreadError || level != LogLevel.Error ||
            _homePage == HomePage.Log && _eventLog?.Filter != LogLevel.Warning) return;
        _unreadError = true;
        UpdateLogBadge();
    }

    /// <summary>页面刷新不清除未读标记。</summary>
    private void UpdateLogBadge() => _logLink.Mark(_homePage == HomePage.Log,
        _unreadError ? UiText.HomeLogError : "", StatusErr);

    /// <summary>首页直达错误。侧栏沿用原筛选，只有它挡住新错误时才切回全部。</summary>
    private void OpenHomeLog(bool errors = false)
    {
        if (errors) FilterHomeLog(LogLevel.Error);
        else if (_unreadError) FilterHomeLog(_eventLog!.Filter == LogLevel.Warning ? null : _eventLog.Filter);
        GoHome(HomePage.Log);
        if (errors) _eventLog!.RevealError(_lastPollError == null && _homeFailure != null ? _coordinator.Attempt : null);
    }

    /// <summary>切换到能看到错误的视图才清掉标记。</summary>
    private void FilterHomeLog(LogLevel? filter)
    {
        if (_eventLog!.SetFilter(filter))
            foreach (var entry in _logTabs) entry.Link.Mark(entry.Filter == filter);
        if (filter == LogLevel.Warning || !_unreadError) return;
        _unreadError = false;
        UpdateLogBadge();
    }

    /// <summary>首页的常见问题跟随当前账户。日志页可能同时显示多次尝试，提供通用的阅读说明。</summary>
    private LinkLabel FaqLink()
    {
        var link = new LinkLabel
        {
            Text = UiText.Faq, Font = _labelFont, LinkColor = TextOnLight, ActiveLinkColor = PaperFieldSurface.Brass,
            TextAlign = ContentAlignment.MiddleRight, BackColor = Color.Transparent
        };
        link.LinkClicked += (_, _) =>
        {
            var problem = _homePage == HomePage.Desktop && _lastPollError == null ? _homeFailure : null;
            using var dialog = new PaperDialog(Program.DisplayName, UiText.Faq, problem?.Advice ?? UiText.FaqLog, 420);
            var close = dialog.AddAction(UiText.Close, DialogResult.Cancel);
            dialog.AddAction(UiText.MoreFaq, DialogResult.Yes);
            if (_homePage != HomePage.Log) dialog.AddAction(UiText.ViewErrors, DialogResult.OK, accent: true);
            dialog.AcceptButton = dialog.CancelButton = close;
            switch (_showAccountDialog(dialog))
            {
                case DialogResult.OK: OpenHomeLog(errors: true); break;
                case DialogResult.Yes:
                    OpenProjectPage(DisplayLanguage.IsEnglish ? "blob/main/README.en.md#qa" : "blob/main/README.md#qa");
                    break;
            }
        };
        return link;
    }

    /// <summary>首页单独显示完整活动日志，可筛选或打开原日志目录。</summary>
    private void BuildHomeLog()
    {
        var log = new Panel();
        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, WrapContents = false, Margin = Padding.Empty };
        DrawerMetrics.Bind(bar, () => bar.Height = bar.LogicalToDeviceUnits(46));
        foreach (var (title, filter) in new[] { (UiText.HomeLogAll, (LogLevel?)null), (UiText.HomeLogWarn, LogLevel.Warning), (UiText.HomeLogError, LogLevel.Error) })
        {
            var button = new HomeLink(title, _bodyFont, _drawerArrowFont, _labelFont, HomeIcon.None, (_, _) => FilterHomeLog(filter), HomeLink.Style.Section);
            button.Mark(filter == null);
            _logTabs.Add((button, filter));
            DrawerMetrics.Bind(button, () => button.Size = new(TextRenderer.MeasureText(title, button.Font).Width + button.LogicalToDeviceUnits(22), button.LogicalToDeviceUnits(34)));
            bar.Controls.Add(button);
        }
        bar.Controls.Add(new ActivityLogInfoButton(_drawerArrowFont, _labelFont, _activityLog.OpenDirectory));
        var faq = FaqLink();
        DrawerMetrics.Bind(faq, () => faq.Size = new(TextRenderer.MeasureText(faq.Text, faq.Font).Width + faq.LogicalToDeviceUnits(12), faq.LogicalToDeviceUnits(34)));
        faq.Margin = Padding.Empty;
        bar.Controls.Add(faq);
        _eventLog = new ActivityLogView { AccessibleName = UiText.ActivityLog, Font = _bodyFont };
        log.Controls.Add(new PaperTextFrame(_eventLog));
        log.Controls.Add(bar);
        RegisterHomePage(HomePage.Log, log);
    }
}
