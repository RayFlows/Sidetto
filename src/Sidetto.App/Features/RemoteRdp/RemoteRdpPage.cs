// 文件职责：首页的远程桌面标签页。目标、输入选项、一次性密码和预览窗口均独立于本机账户。
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security;
using Sidetto.Windows.RemoteDesktop;

namespace Sidetto.App;

internal sealed class RemoteRdpPage : PaperScrollPage
{
    private readonly TextBox _server = new(), _port = new(), _user = new(), _domain = new(), _password = new();
    private readonly SettingsSwitch _clipboard, _mouse;
    private readonly TableLayoutPanel _fields;
    private readonly PaperCommandButton _connect = PaperCommandButton.DialogAction(UiText.Connect, accent: true);
    private readonly PaperCommandButton _reconnect = PaperCommandButton.DialogAction(UiText.Reconnect);
    private readonly PaperCommandButton _disconnect = PaperCommandButton.DialogAction(UiText.Disconnect);
    private readonly SettingsCaption _optionsHint, _status;
    private bool _submitted;

    internal RemoteRdpConnection Connection { get; }
    internal bool HasDraftPassword => _password.TextLength != 0;

    /// <summary>保留上次输入的目标，密码框在提交、离页和退出时清空。</summary>
    internal RemoteRdpPage(Font font, Font small, Func<IRemoteRdpWindow>? createWindow = null)
    {
        Font = font;
        Connection = new(createWindow ?? (() => new RemoteRdpWindow(Font)));
        var stack = Table(100);
        stack.SuspendLayout();
        _fields = Table(64, 36);
        _port.Text = RemoteRdpProfile.DefaultPort.ToString(CultureInfo.InvariantCulture);
        AddField(_server, UiText.RemoteRdpServer, UiText.RemoteRdpServerHint, 0, 0);
        AddField(_port, UiText.RemoteRdpPort, "", 1, 0);
        AddField(_user, UiText.RemoteRdpUser, UiText.RemoteRdpUserHint, 0, 1);
        AddField(_domain, UiText.Domain, UiText.RemoteRdpDomainHint, 1, 1);
        AddField(_password, UiText.Password, UiText.WindowsPassword, 0, 2, new PasswordVisibilityButton(_password));
        stack.Controls.Add(_fields);
        stack.Controls.Add(SettingsCaption.Footnote(UiText.RemoteRdpPrivacy, small));

        var options = new SettingsList(topGap: 14);
        _clipboard = new(UiText.RemoteRdpClipboard, font);
        _mouse = new(UiText.RemoteRdpMouse, font);
        options.AddRow(_clipboard);
        options.AddRow(_mouse);
        stack.Controls.Add(options);
        _optionsHint = SettingsCaption.Footnote(UiText.RemoteRdpOptionsHint, small);
        stack.Controls.Add(_optionsHint);

        var actions = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true };
        DrawerMetrics.Margin(actions, 0, 14, 0, 4);
        foreach (var button in new[] { _connect, _reconnect, _disconnect })
        {
            DrawerMetrics.Bind(button, () => button.MinimumSize = button.LogicalToDeviceUnits(new Size(112, 40)));
            DrawerMetrics.Margin(button, 0, 0, 10, 4);
            actions.Controls.Add(button);
        }
        stack.Controls.Add(actions);
        _status = SettingsCaption.Footnote("", font);
        DrawerMetrics.Margin(_status, 0, 6, 0, 6);
        stack.Controls.Add(_status);
        stack.ResumeLayout(false);
        SetPageContent(stack);

        _connect.Click += (_, _) => Submit();
        _reconnect.Click += (_, _) => Connection.Reconnect(_clipboard.Checked, _mouse.Checked);
        _disconnect.Click += (_, _) => Connection.Disconnect();
        _clipboard.CheckedChanged += (_, _) => RefreshHint();
        _mouse.CheckedChanged += (_, _) => RefreshHint();
        _password.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Enter || e.Modifiers != Keys.None) return;
            e.SuppressKeyPress = true;
            _connect.PerformClick();
        };
        foreach (var field in new[] { _server, _port, _user, _domain })
            field.TextChanged += (_, _) =>
            {
                if (Connection.State != RemoteRdpState.Idle) return;
                ClearDraft();
                _submitted = false;
                _connect.Text = UiText.Connect;
                _status.Visible = false;
                Connection.ClearStatus();
            };
        VisibleChanged += (_, _) =>
        {
            if (!Visible) ClearDraft();
            else if (_status.Visible) RestorePosition(CapturePosition(), _status);
        };
        Connection.Changed += RefreshConnection;
        RefreshConnection();
    }

    /// <summary>以百分比列宽跟随页面和 DPI，内容超高时交给现有纸面滚动条。</summary>
    private static TableLayoutPanel Table(params int[] widths)
    {
        var table = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = widths.Length,
            Margin = Padding.Empty
        };
        foreach (int width in widths) table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, width));
        return table;
    }

    /// <summary>输入框复用账户页的边框、可访问名称及密码显示按钮。</summary>
    private void AddField(TextBox box, string title, string hint, int column, int row, Button? action = null)
    {
        box.BorderStyle = BorderStyle.None;
        box.PlaceholderText = hint;
        var field = new SettingsInputRow(title, box, Font, action, stacked: true) { Dock = DockStyle.Top };
        DrawerMetrics.Margin(field, column == 1 ? 4 : 0, 0, column == 0 && action == null ? 4 : 0, 6);
        _fields.Controls.Add(field, column, row);
        if (action != null) _fields.SetColumnSpan(field, 2);
    }

    /// <summary>已连接时只恢复窗口。用户输入不合法时原地提示，不创建 ActiveX。</summary>
    private void Submit()
    {
        if (Connection.State != RemoteRdpState.Idle)
        {
            Connection.ShowDesktop();
            return;
        }
        try
        {
            _ = int.TryParse(_port.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int port);
            var profile = new RemoteRdpProfile(_server.Text, port, _user.Text, _domain.Text, _clipboard.Checked, _mouse.Checked);
            using var password = TakePassword();
            _submitted = true;
            Connection.Connect(profile, password);
        }
        catch (ArgumentException ex)
        {
            ShowStatus(new(ex.Message, true));
        }
    }

    /// <summary>直接从原生密码框读到可清零的字符缓冲区，不生成额外的托管明文字符串。</summary>
    private SecureString TakePassword()
    {
        int length = _password.TextLength;
        if (length == 0) throw new ArgumentException(UiText.EnterPassword);
        var buffer = new char[length + 1];
        var password = new SecureString();
        try
        {
            if (GetWindowText(_password.Handle, buffer, buffer.Length) != length)
                throw new ArgumentException(UiText.EnterPassword);
            for (int i = 0; i < length; i++) password.AppendChar(buffer[i]);
            password.MakeReadOnly();
            return password;
        }
        catch
        {
            password.Dispose();
            throw;
        }
        finally
        {
            Array.Clear(buffer);
            ClearDraft();
        }
    }

    /// <summary>读当前进程自己的编辑框，返回不含终止符的 UTF-16 字符数。</summary>
    [DllImport("user32.dll", EntryPoint = "GetWindowTextW", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(nint window, [Out] char[] buffer, int capacity);

    /// <summary>连同原生撤销历史一起清除，防止切页后恢复密码。</summary>
    private void ClearDraft()
    {
        if (_password.IsDisposed) return;
        _password.Clear();
        _password.ClearUndo();
    }

    /// <summary>连接存续期间锁定目标和身份，两个开关仍可为重连选择新值。</summary>
    private void RefreshConnection()
    {
        bool idle = Connection.State == RemoteRdpState.Idle;
        bool closing = Connection.State == RemoteRdpState.Disconnecting;
        _fields.Enabled = idle;
        _connect.Text = !idle ? UiText.RemoteRdpOpen : _submitted ? UiText.Reconnect : UiText.Connect;
        _connect.Enabled = _clipboard.Enabled = _mouse.Enabled = !closing;
        _disconnect.Visible = !idle;
        _disconnect.Enabled = !closing;
        _reconnect.Visible = Connection.CanReconnect;
        RefreshHint();
        ShowStatus(Connection.Status);
    }

    /// <summary>区分本次协商的设置与尚未应用的新选择。</summary>
    private void RefreshHint()
    {
        bool pending = Connection.Profile is { } profile &&
            (profile.ShareClipboard != _clipboard.Checked || profile.RelativeMouseMode != _mouse.Checked);
        _optionsHint.Text = pending ? UiText.RemoteRdpApply : UiText.RemoteRdpOptionsHint;
    }

    /// <summary>错误显示在本页。小窗口自动滚到提示处。</summary>
    private void ShowStatus(RemoteRdpStatus status)
    {
        _status.ForeColor = status.Error ? Color.FromArgb(137, 65, 52) : PaperFieldSurface.EditableInk;
        _status.Text = status.Message;
        _status.Visible = status.Message.Length != 0;
        if (status.Error && Visible) RestorePosition(CapturePosition(), _status);
    }

    /// <summary>首页销毁时结束远程连接，普通切页只清除未提交的密码。</summary>
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            ClearDraft();
            Connection.Dispose();
        }
        base.Dispose(disposing);
    }
}
