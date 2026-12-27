/*
 * 文件职责：在已核实的账户切换时装载对应连接偏好，原有设置控件继续共用同一份账户选择。
 * 页面重新排版留给 UI 原型确认后的实现，此处不调整导航和功能能力。
 */
using System.Security;

namespace Sidetto.App;

internal sealed partial class ParchmentPreviewForm
{
    private string? _preferencesSid;
    // 旧窗口没有独立账户的输入说明，仍按原边界提供功能。
    private bool AccountInputAvailable => _access.Clipboard && (_accountHome || _access.DesktopAgent);
    // 整次连接只走一条鼠标路径。未安装的副本仍能在连接前协商原生相对鼠标。
    private readonly bool _independentAgentInstalled;
    private bool LiveMouseAvailable => _access.DesktopAgent || _access.Independent && _independentAgentInstalled;
    private bool NativeMouseRequested => _accountHome && _access.Independent && !LiveMouseAvailable && _connectionPreferences.GameMouse;

    /// <summary>首页和连接窗口显示相同的当前账户说明。</summary>
    private void SetMouseHints(bool watching)
    {
        string hint = watching ? UiText.MouseDisabledTip : !_access.Independent ? UiText.MouseTip :
            _independentAgentInstalled ? UiText.MouseTip + "\n" + UiText.IndependentMouseLimited :
                UiText.IndependentMouse + "\n" + UiText.IndependentMouseInstall;
        foreach (var view in _connectionViews) _commandHints.SetToolTip(view.Mouse, hint);
    }

    /// <summary>只在身份变化时读取并回填，不因定时刷新重新加载设置或产生写入。</summary>
    private void LoadAccountPreferences()
    {
        string sid = _accounts.Selected.Sid;
        if (_preferencesSid == sid) return;
        try
        {
            _accountPreferences.Initialize(_accounts.Desktop.Sid, _accounts.Profiles.Select(p => p.Account.Sid));
            _connectionPreferences = _accountPreferences.ForAccount(sid);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            // 无法读取时保留磁盘资料，临时选择也不能写进另一个账户或旧版的共用配置。
            var fallback = ConnectionProfile.From(_previewPreferences);
            if (_accounts.Separate) fallback = fallback with { ShareClipboard = false, GameMouse = false };
            _connectionPreferences = new AccountConnectionPreferences(fallback, null);
            AppendLog(UiText.AccountPreferencesUnavailable, LogLevel.Warning);
        }
        _previewPanel.SetSettings(_connectionPreferences.Display);
        SynchronizeDisplaySettingsControls(_connectionPreferences.Display, _connectionPreferences.CustomResolution);
        _sharing.SetPreferences(_connectionPreferences, !AccountInputAvailable);
        SetMouseHints(_watchGuard);
        RefreshHotkeyCaption();
        _relativeMouseToggle!.CheckedChanged -= ChangeRelativeMouse;
        try { _relativeMouseToggle.Checked = _connectionPreferences.GameMouse; }
        finally { _relativeMouseToggle.CheckedChanged += ChangeRelativeMouse; }
        _preferencesSid = sid;
    }
}
