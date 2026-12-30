/*
 * 文件名称：InlineCredentialEditor.cs
 * 文件职责：在账户设置及旧版侧栏中编辑登录凭据，管理当前独立账户。
 * 生命周期：打开时预填当前 Windows 账户名，密码留空。已保存标志只决定能否删除凭据，删除独立账户由当前身份和会话状态决定。
 * 输入边界：提交时清空密码，等待 Windows 验证。失败时在输入行下方提示，保留账户名和所属域。
 */
using System.ComponentModel;
using Sidetto.Windows.RemoteDesktop;

namespace Sidetto.App;

internal sealed class InlineCredentialEditor : PaperScrollPage
{
    internal event Action<string, Exception?>? Failure;
    private readonly TextBox _account = new() { Text = Environment.UserName };
    private readonly TextBox _password = new(), _domain = new();
    private readonly SettingsSwitch _advanced;
    private readonly CredentialSaveCheck _check;
    private readonly SettingsList _fields = new();
    private readonly SettingsList? _accountOptions;
    private readonly SettingsActionRow _submit;
    private readonly SettingsCaption _hint;
    private readonly LinkLabel _help;
    private readonly SettingsCaption _feedback = new();
    private readonly Action<WindowsChildSessionCredentials> _save;
    private readonly Action _delete;
    private readonly SettingsActionRow? _connectOnce;
    private readonly Action<WindowsChildSessionCredentials>? _once;
    private readonly Func<bool>? _confirmConnection;
    private readonly PasswordVisibilityButton _eye;
    private readonly LoginAccount? _owner;
    private readonly bool _separate;
    private readonly Action<WindowsChildSessionCredentials>? _validateOwner;
    private readonly SettingsActionRow _remove;
    private readonly SettingsActionRow? _removeAccount;
    private readonly Control? _management;
    private readonly FlowLayoutPanel _confirm = new();

    /// <summary>建立登录凭据设置页。所有入口都提供相同的保存操作，存在保存项时开放删除。</summary>
    internal InlineCredentialEditor(Font font, Font smallFont, bool hasSavedCredentials,
        CredentialSaveCheck check, Action<WindowsChildSessionCredentials> save, Action delete, LoginAccount? owner = null, bool separate = false,
        Action<WindowsChildSessionCredentials>? once = null,
        Action<WindowsChildSessionCredentials>? validateOwner = null, SettingsList? accountOptions = null, bool retained = false,
        Action? deleteAccount = null, Label? loginHeading = null, Control? management = null,
        Func<bool>? confirmConnection = null)
    {
        Font = font;
        Dock = DockStyle.Fill;
        _check = check;
        _save = save;
        _once = once;
        _confirmConnection = confirmConnection;
        _delete = delete;
        _owner = owner;
        _validateOwner = validateOwner;
        _separate = separate;
        if (owner != null) { _account.Text = owner.Name; _account.ReadOnly = true; }
        _eye = new PasswordVisibilityButton(_password);
        TableLayoutPanel stack = new() { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1 };
        DrawerMetrics.Bind(stack, () => stack.Padding = DrawerMetrics.Space(stack, 0, 0, 0, 4));
        stack.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        stack.SuspendLayout();
        _accountOptions = accountOptions;
        _management = management;
        if (loginHeading != null) stack.Controls.Add(loginHeading);
        if (retained) stack.Controls.Add(SettingsCaption.Footnote(separate ? UiText.SessionRetainedOwn : UiText.SessionRetained, smallFont));
        if (accountOptions != null) stack.Controls.Add(accountOptions);
        if (separate && owner != null)
            stack.Controls.Add(SettingsCaption.Footnote(string.Format(UiText.LocalDomainNote, owner.Domain), smallFont));
        stack.Controls.Add(_fields);
        // 选择行已经显示账户名，提交仍绑定打开本页时核实过的只读身份。
        var accountRow = InputRow(UiText.AccountName, _account, UiText.WindowsUser);
        accountRow.Visible = retained || accountOptions == null;
        _fields.AddRow(accountRow);
        _fields.AddRow(InputRow(UiText.AccountPassword, _password, hasSavedCredentials ? UiText.SameSecret : UiText.WindowsPassword, _eye));
        _advanced = new SettingsSwitch(UiText.DomainOptions, font);
        _advanced.Visible = !separate;
        _fields.AddRow(_advanced);
        var domainRow = InputRow(UiText.Domain, _domain, UiText.DomainPlaceholder);
        domainRow.Visible = _advanced.Checked;
        _fields.AddRow(domainRow);
        _advanced.CheckedChanged += (_, _) => domainRow.Visible = _advanced.Checked;
        _hint = SettingsCaption.Footnote(CredentialPasswordHelp.PasswordHint, smallFont);
        stack.Controls.Add(_hint);
        foreach (var field in new[] { _account, _password, _domain }) field.TextChanged += ClearError;
        _help = CredentialPasswordHelp.CreateLink(smallFont);
        DrawerMetrics.Margin(_help, PaperFieldSurface.TextInset, 4, PaperFieldSurface.TextInset, 0);
        stack.Controls.Add(_help);
        // 提醒独立于表单错误，用户修改密码时仍能看到连续试错的风险。
        var warning = SettingsCaption.Footnote(CredentialPasswordHelp.LockoutWarning, smallFont);
        warning.ForeColor = Color.FromArgb(137, 65, 52);
        DrawerMetrics.Margin(warning, PaperFieldSurface.TextInset, 10, PaperFieldSurface.TextInset, 0);
        stack.Controls.Add(warning);

        var actions = new SettingsList(6, 2);
        stack.Controls.Add(actions);
        _submit = new SettingsActionRow(UiText.SaveCredentials, font, (_, _) => Submit());
        actions.AddRow(_submit);
        if (once != null)
        {
            _connectOnce = new SettingsActionRow(UiText.ConnectOnce, font, (_, _) => Submit(once));
            actions.AddRow(_connectOnce);
        }
        _remove = new SettingsActionRow(UiText.DeleteSavedCredentials, font, (_, _) => SetConfirmation(true))
            { Visible = hasSavedCredentials, ForeColor = Color.FromArgb(137, 65, 52) };
        actions.AddRow(_remove);
        if (deleteAccount != null)
        {
            _removeAccount = new SettingsActionRow(UiText.DeleteOwn, font, (_, _) => deleteAccount())
                { ForeColor = _remove.ForeColor };
            actions.AddRow(_removeAccount);
        }
        _password.TextChanged += (_, _) => UpdateAction();
        UpdateAction();
        _feedback.AutoSize = true;
        _feedback.Dock = DockStyle.Top;
        DrawerMetrics.Margin(_feedback, PaperFieldSurface.TextInset, 8, PaperFieldSurface.TextInset, 2);
        _feedback.ForeColor = PaperFieldSurface.Ink;
        _feedback.Visible = false;
        _feedback.TextChanged += (_, _) => _feedback.Visible = _feedback.Text.Length > 0;
        stack.Controls.Add(_feedback);
        _confirm.AutoSize = true;
        DrawerMetrics.Margin(_confirm, PaperFieldSurface.TextInset, 4, 0, 0);
        _confirm.Visible = false;
        _confirm.Controls.Add(ConfirmationButton(UiText.Cancel, (_, _) => SetConfirmation(false)));
        _confirm.Controls.Add(ConfirmationButton(UiText.ConfirmRemove, DeleteSaved));
        stack.Controls.Add(_confirm);
        stack.Controls.Add(SettingsCaption.Footnote(once == null ? UiText.SaveCredentialsPrivacy : UiText.LoginActionsNote, smallFont));
        if (_management != null) stack.Controls.Add(_management);
        stack.ResumeLayout(false);
        SetPageContent(stack);
        _password.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Enter) return;
            e.SuppressKeyPress = true;
            _submit.PerformClick();
        };
    }

    /// <summary>显示账户操作确认前隐藏密码，取消时保留尚未提交的内容。</summary>
    internal void MaskPassword() => _eye.SetRevealed(false);

    /// <summary>两种账户都用「仅本次连接」提交新输入的密码。留空时交给调用方查找原保存项。</summary>
    internal bool TryConnectDraft()
    {
        if (_confirm.Visible)
        {
            RestorePosition(CapturePosition(), _confirm);
            _confirm.Controls[0].Focus();
            return true;
        }
        if (_check.IsChecking) { ShowError(UiText.CheckInProgress); return true; }
        if (_once == null || _password.TextLength == 0) return false;
        Submit(_once);
        return true;
    }

    /// <summary>就地显示缺少凭据或回读失败，确认不存在保存项时才收起删除入口。</summary>
    internal void PromptForPassword(string message, bool missing)
    {
        if (missing) _remove.Visible = false;
        _password.PlaceholderText = UiText.WindowsPassword;
        _password.Focus();
        ShowError(message);
    }

    /// <summary>创建带有可访问名称的输入行，使用弹性列给长账户名保留编辑空间。</summary>
    private SettingsInputRow InputRow(string name, TextBox input, string placeholder, Button? trailingAction = null)
    {
        input.PlaceholderText = placeholder;
        input.BorderStyle = BorderStyle.None;
        return new SettingsInputRow(name, input, Font, trailingAction, stacked: _owner != null);
    }

    /// <summary>为删除确认提供两个键盘可操作的按钮。</summary>
    private Button ConfirmationButton(string caption, EventHandler click)
    {
        PaperCommandButton button = new() { Text = caption, Font = Font };
        DrawerMetrics.Bind(button, () => button.Size = new Size(Math.Max(button.LogicalToDeviceUnits(88),
            button.PreferredSize.Width), DrawerMetrics.RowHeight(button, 32)));
        DrawerMetrics.Margin(button, 3, 3, 3, 3);
        button.Click += click;
        return button;
    }

    /// <summary>确认删除凭据或验证密码期间，同时锁定账户选择和下方的删除账户操作。</summary>
    private void SetAccountActionsEnabled(bool enabled)
    {
        if (_accountOptions != null) _accountOptions.Enabled = enabled;
        if (_removeAccount != null) _removeAccount.Enabled = enabled;
        if (_management != null) _management.Enabled = enabled;
    }

    /// <summary>切换侧栏内的删除确认，默认焦点落在取消上。</summary>
    private void SetConfirmation(bool show)
    {
        SetAccountActionsEnabled(!show);
        _confirm.Visible = show;
        UpdateAction();
        _feedback.Text = show ? UiText.DeleteCredentialsPrompt : string.Empty;
        if (show) _confirm.Controls[0].Focus();
        else _remove.Focus();
    }

    /// <summary>仅在用户第二次确认后执行删除，同时清除表单中先前的账户信息。</summary>
    private void DeleteSaved(object? sender, EventArgs e)
    {
        if (!_confirm.Visible) return;
        try
        {
            _delete();
            if (_owner == null) _account.Clear();
            _domain.Clear();
            _password.Clear();
            _advanced.Checked = false;
            _remove.Visible = _confirm.Visible = false;
            SetAccountActionsEnabled(true);
            _password.PlaceholderText = UiText.WindowsPassword;
            UpdateAction();
            _feedback.Text = UiText.CredentialsRemoved;
            if (FindForm() is Form form) form.ActiveControl = null;
        }
        catch (Exception ex) when (IsOperationError(ex))
        {
            Failure?.Invoke(UiText.DeleteCredentialError, ex);
            ShowError(ex.Message);
        }
    }

    /// <summary>在输入区域下方显示原因。小窗口滚动到提示处，避免错误信息藏在活动日志后面。</summary>
    private void ShowError(string message)
    {
        if (IsDisposed || Disposing) return;
        _hint.ForeColor = Color.FromArgb(137, 65, 52);
        _hint.Text = message;
        RestorePosition(CapturePosition(), _hint);
    }

    /// <summary>区分首次填写和替换已有凭据，说明下次连接时会使用哪一份。</summary>
    private void ShowVerificationFailure(string message)
    {
        Failure?.Invoke(message, null);
        ShowError(message + (_remove.Visible ? UiText.KeptCredentials : UiText.NotSaved));
    }

    /// <summary>删除和保存都可能遇到存储不可用或账户状态改变。</summary>
    private static bool IsOperationError(Exception ex) => ex is ArgumentException or Win32Exception or
        InvalidOperationException or InvalidDataException or UnauthorizedAccessException or
        System.Runtime.InteropServices.COMException or IOException or System.Security.SecurityException;

    /// <summary>开始修改表单时，恢复常规密码说明。</summary>
    private void ClearError(object? sender, EventArgs e)
    {
        if (_hint.Text == CredentialPasswordHelp.PasswordHint) return;
        _hint.ForeColor = Color.FromArgb(101, 85, 67);
        _hint.Text = CredentialPasswordHelp.PasswordHint;
    }

    /// <summary>两个操作只使用新输入；留空保留原凭据，不把一次连接当作新的保存偏好。</summary>
    private void UpdateAction()
    {
        if (_connectOnce == null || Disposing || IsDisposed) return;
        _submit.Enabled = _connectOnce.Enabled = _password.TextLength > 0 && !_confirm.Visible;
    }

    /// <summary>验证时禁止重复提交。</summary>
    private void SetChecking(bool checking)
    {
        _submit.Text = checking ? UiText.Verifying : UiText.SaveCredentials;
        SetAccountActionsEnabled(!checking);
        _fields.Enabled = _submit.Enabled = _remove.Enabled = _help.Enabled = !checking;
        if (checking && _connectOnce != null) _connectOnce.Enabled = false;
        if (!checking) UpdateAction();
    }

    /// <summary>保存时验证并写入；仅本次连接直接交给连接流程，不修改原凭据。</summary>
    private async void Submit(Action<WindowsChildSessionCredentials>? connectOnce = null)
    {
        if (_confirm.Visible || !_submit.Enabled) return;
        if (_check.IsChecking) { ShowError(UiText.CheckInProgress); return; }
        if (string.IsNullOrWhiteSpace(_account.Text)) { _account.Focus(); ShowError(UiText.EnterUsername); return; }
        if (_password.TextLength == 0) { _password.Focus(); ShowError(UiText.EnterPassword); return; }
        bool saving = false;
        try
        {
            _eye.SetRevealed(false);
            // 先确认本次连接再取出草稿。取消时保留密码框和撤销状态。
            if (connectOnce != null && (_confirmConnection?.Invoke() == false || IsDisposed || Disposing)) return;
            _feedback.Text = string.Empty;
            string domain = _separate ? _owner!.Domain : _advanced.Checked ? _domain.Text : "";
            using var credentials = CredentialInputDialog.ReadFields(_account, domain, _password);
            _validateOwner?.Invoke(credentials);
            if (connectOnce != null) { connectOnce(credentials); return; }
            SetChecking(true);
            if (await _check.CanSaveAsync(this, credentials, ShowVerificationFailure, _owner?.Sid) && !IsDisposed && Visible)
            {
                saving = true;
                _save(credentials);
            }
        }
        catch (Exception ex) when (IsOperationError(ex))
        {
            string message = ex.Message == UiText.WrongSavedOwner || ex.Message == UiText.CredentialReadbackFailed ||
                ex.Message == UiText.OwnerMismatch || ex.Message == UiText.TargetChanged ? ex.Message :
                saving ? UiText.CredentialSaveRetry : connectOnce != null ? UiText.ConnectError : UiText.CheckCredentialError;
            Failure?.Invoke(message, ex);
            ShowError(saving ? message : ex.Message);
        }
        finally { if (!IsDisposed && !Disposing) SetChecking(false); }
    }

    /// <summary>侧栏收起或页面销毁时清除编辑中的密码和撤销缓冲区。</summary>
    protected override void Dispose(bool disposing)
    {
        if (disposing && !_password.IsDisposed) { _password.Clear(); _password.ClearUndo(); }
        base.Dispose(disposing);
    }
}
