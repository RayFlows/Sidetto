// 文件职责：创建本机账户或更改已登记账户的类型。草稿只在本页存活，确认前不调用写入接口。
using Sidetto.Windows.RemoteDesktop;

namespace Sidetto.App;

internal sealed class AccountEditor : PaperScrollPage
{
    private readonly TextBox _name = new() { BorderStyle = BorderStyle.None };
    private readonly TextBox _password = new() { BorderStyle = BorderStyle.None, PlaceholderText = UiText.NewSecret };
    private readonly PasswordVisibilityButton _eye;
    private readonly SettingsInputRow _nameRow;
    private readonly PaperCommandButton _reset;
    private readonly SettingsSwitch _remember;
    private readonly SettingsSwitch _remote;
    private readonly SettingsList _remoteRow = new(10);
    private readonly SettingsCaption _remoteHint;
    private readonly AccountChoice _admin, _standard;
    private readonly SettingsCaption _error;
    private readonly PaperCommandButton _submit;
    private readonly bool? _original;
    private readonly Func<string, string?> _validate;
    private readonly Func<string, string, bool> _confirm;
    private readonly Action<bool, WindowsChildSessionCredentials?, bool, bool> _apply;
    private bool? _role;
    private bool _custom, _suggesting;
    private bool Creating => _original == null;

    /// <summary>未选择类型时不默认授予权限；更改类型时锁定原名。</summary>
    internal AccountEditor(Font font, Font small, Font heading, Font symbols, string? existing, bool? original,
        Func<string, string?> validate, Func<string, string, bool> confirm,
        Action<bool, WindowsChildSessionCredentials?, bool, bool> apply, LocalProfile? occupied = null)
    {
        _role = _original = original;
        _validate = validate;
        _confirm = confirm;
        _apply = apply;
        var stack = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, Dock = DockStyle.Top, Margin = Padding.Empty };
        stack.SuspendLayout();
        stack.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        var fields = new SettingsList();
        _reset = new PaperCommandButton { Font = symbols, Text = "\uE72C", AccessibleName = UiText.LocalNameReset };
        _reset.Click += (_, _) => { _custom = false; Suggest(); _name.Focus(); };
        _name.ReadOnly = !Creating;
        _name.Text = existing ?? "Sidetto";
        _eye = new PasswordVisibilityButton(_password);
        _nameRow = new SettingsInputRow(UiText.LocalAccountName, _name, font, _reset, stacked: true);
        fields.AddRow(_nameRow);
        fields.AddRow(new SettingsInputRow(UiText.AccountPassword, _password, font, _eye, stacked: true) { Visible = Creating });
        stack.Controls.Add(fields);
        _error = SettingsCaption.Footnote("", small);
        _error.ForeColor = Color.FromArgb(137, 65, 52);
        stack.Controls.Add(_error);
        stack.Controls.Add(SettingsCaption.Footnote(Creating ? UiText.NewLocalNote : UiText.ChangeLocalNote, small));
        var title = SettingsCaption.Footnote(UiText.ChooseRole, heading);
        DrawerMetrics.Margin(title, 12, 14, 8, 4);
        stack.Controls.Add(title);
        _admin = new(heading, small, symbols, "\uEA18", (_, _) => Choose(true));
        _standard = new(heading, small, symbols, "\uE77B", (_, _) => Choose(false));
        if (occupied != null)
        {
            var taken = occupied.Administrator == true ? _admin : _standard;
            taken.Enabled = false;
            taken.Present(taken == _admin ? UiText.Administrator : UiText.StandardRole,
                string.Format(UiText.RoleTaken, occupied.Account.Name), false);
        }
        stack.Controls.Add(_admin);
        stack.Controls.Add(_standard);
        _remote = new SettingsSwitch(UiText.RemoteLogon, font);
        _remoteRow.AddRow(_remote);
        _remoteHint = SettingsCaption.Footnote(UiText.RemoteLogonHint, small);
        stack.Controls.Add(_remoteRow);
        stack.Controls.Add(_remoteHint);
        var save = new SettingsList(10) { Visible = Creating };
        _remember = new SettingsSwitch(UiText.StoreHere, font) { Checked = true };
        save.AddRow(_remember);
        stack.Controls.Add(save);
        if (Creating)
        {
            var note = SettingsCaption.Footnote(UiText.StoreNote, small);
            _remember.CheckedChanged += (_, _) => note.Text = _remember.Checked ? UiText.StoreNote : UiText.NoStoreNote;
            stack.Controls.Add(note);
        }
        _submit = PaperCommandButton.DialogAction(Creating ? UiText.ConfirmOwn : UiText.ChangeRole, true);
        _submit.Font = heading;
        _submit.Dock = DockStyle.Top;
        DrawerMetrics.Margin(_submit, 0, 12, 0, 10);
        _submit.Click += Submit;
        stack.Controls.Add(_submit);
        stack.ResumeLayout(false);
        SetPageContent(stack);
        _name.TextChanged += (_, _) => { if (!_suggesting) { _custom = true; ValidateDraft(); } };
        _password.TextChanged += (_, _) => UpdateSubmit();
        Choose(original);
    }

    /// <summary>手动输入（包括清空）后保持名称，直到主动重置。</summary>
    private void Choose(bool? role)
    {
        _role = role;
        _remoteRow.Visible = _remoteHint.Visible = Creating && role == false;
        if (role != false) _remote.Checked = false;
        if (_admin.Enabled) _admin.Present(UiText.Administrator, UiText.RoleAdminHint, role == true);
        if (_standard.Enabled) _standard.Present(UiText.StandardRole, UiText.RoleStandardHint, role == false);
        if (Creating && !_custom) Suggest();
        else ValidateDraft();
    }

    /// <summary>应用当前类型对应的建议名。</summary>
    private void Suggest()
    {
        _suggesting = true;
        _name.Text = _role switch { true => "Sidetto-Admin", false => "Sidetto-Standard", null => "Sidetto" };
        _suggesting = false;
        ValidateDraft();
    }

    /// <summary>名称改变时就地反馈，不对密码做试登录。</summary>
    private void ValidateDraft()
    {
        if (Disposing || IsDisposed) return;
        _reset.Visible = _custom;
        try { _error.Text = Creating ? _validate(_name.Text) ?? "" : ""; }
        catch (SystemException error) { _error.Text = error.Message; }
        _nameRow.SetInvalid(_error.Text.Length > 0);
        _error.Visible = _error.Text.Length > 0;
        UpdateSubmit();
    }

    /// <summary>输入密码只更新提交状态，避免每敲一个字符都同步查询 Windows 账户。</summary>
    private void UpdateSubmit()
    {
        if (Disposing || IsDisposed) return;
        _submit.Enabled = _role.HasValue && _role != _original && _error.Text.Length == 0 && (!Creating || _password.TextLength > 0);
    }

    /// <summary>确认前遮盖密码；只有明确同意才取出一次性凭据。</summary>
    private void Submit(object? sender, EventArgs args)
    {
        ValidateDraft();
        if (!_submit.Enabled || _role is not bool admin) return;
        _eye.SetRevealed(false);
        string name = _name.Text;
        bool allow = Creating && !admin && _remote.Checked;
        if (!_confirm(Confirmation(name, Creating, admin, allow), _submit.Text) || IsDisposed ||
            _role != admin || _name.Text != name || allow != _remote.Checked) return;
        using var credential = Creating ? CredentialInputDialog.ReadFields(_name, Environment.MachineName, _password) : null;
        _apply(admin, credential, _remember.Checked, allow);
    }

    /// <summary>权限说明完整展开，取消保持为默认动作。</summary>
    internal static PaperDialog ConfirmationDialog(string title, string body, string action)
    {
        var dialog = new PaperDialog(Program.DisplayName, title, body, width: 444);
        dialog.AddConfirmation(action);
        return dialog;
    }

    /// <summary>将账户名、类型、操作范围和远程登录影响分行呈现。</summary>
    internal static string Confirmation(string name, bool creating, bool admin, bool allow = false)
    {
        string summary = string.Format(creating ? UiText.ConfirmLocalCreate : UiText.ConfirmLocalChange, name,
            admin ? UiText.Administrator : UiText.StandardRole);
        string scope = admin ? UiText.AdminGrant : creating && allow ? UiText.RemoteLogonScope :
            (creating ? "" : UiText.RemoveAdmin + "\n") + UiText.StandardGrant;
        return summary + "\n\n" + scope;
    }

    /// <summary>切页时清空文本和撤销缓冲区。</summary>
    protected override void Dispose(bool disposing)
    {
        if (disposing && !_password.IsDisposed) { _password.Clear(); _password.ClearUndo(); }
        base.Dispose(disposing);
    }
}
