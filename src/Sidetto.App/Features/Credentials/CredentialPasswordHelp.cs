/*
 * 文件职责：为侧栏和经典窗口提供相同的密码填写说明、账户锁定提醒和按需打开的帮助。
 * 操作边界：只解释登录方式和密码重置入口。用户主动点微软链接时才打开浏览器，不传递表单内容。
 */
using System.ComponentModel;
using System.Diagnostics;

namespace Sidetto.App;

internal sealed class CredentialPasswordHelp : PaperDialog
{
    internal static string PasswordHint => UiText.PasswordHint;
    internal static string LockoutWarning => UiText.LockoutWarning;
    private static string HelpTitle => UiText.PasswordHelp;
    private const string ResetUrl = "https://account.live.com/password/reset";

    /// <summary>先介绍如何查看当前登录方式，再按账户类型列出密码来源和忘记密码时的操作。</summary>
    internal CredentialPasswordHelp()
        : base(UiText.Credentials, UiText.WhichPassword,
            UiText.CheckSignIn, width: 448)
    {
        var guide = new TableLayoutPanel
        {
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Top,
            ColumnCount = 1, Margin = Padding.Empty,
        };
        guide.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        AddSection(guide, UiText.FindPassword,
            UiText.CheckAccount);
        AddSection(guide, UiText.LocalAccount,
            UiText.LocalAccountHelp);
        AddSection(guide, UiText.MicrosoftAccount,
            UiText.MicrosoftAccountHelp);
        var reset = MakeLink(UiText.ResetMicrosoft, Font);
        reset.LinkClicked += OpenResetPage;
        guide.Controls.Add(reset);
        AddSection(guide, UiText.WorkAccount, UiText.WorkAccountHelp);
        AddOptions(guide);
        var close = AddAction(UiText.GotIt, DialogResult.OK, accent: true);
        AcceptButton = CancelButton = close;
        ActiveControl = close;
    }

    /// <summary>用同一列布局各段标题和正文，让长句沿弹窗的可用宽度换行。</summary>
    private static void AddSection(TableLayoutPanel guide, string title, string text)
    {
        guide.Controls.Add(new Label { Text = title, AutoSize = true, Dock = DockStyle.Top,
            ForeColor = PaperFieldSurface.Brass, Margin = new Padding(0, 12, 0, 3) });
        guide.Controls.Add(new Label { Text = text, AutoSize = true, Dock = DockStyle.Top, Margin = Padding.Empty });
    }

    /// <summary>创建可通过键盘激活的帮助入口，沿用侧栏里可操作文字的颜色。</summary>
    private static LinkLabel MakeLink(string text, Font font) => new()
    {
        Text = text, Font = font, AutoSize = true, Anchor = AnchorStyles.Left,
        LinkBehavior = LinkBehavior.HoverUnderline, LinkColor = PaperFieldSurface.EditableInk,
        ActiveLinkColor = PaperFieldSurface.Brass, Margin = new Padding(0, 4, 0, 0),
    };

    /// <summary>打开说明只需所属窗口，不读取或提交当前输入。</summary>
    internal static LinkLabel CreateLink(Font font)
    {
        var link = MakeLink(HelpTitle, font);
        link.LinkClicked += (_, _) =>
        {
            using var help = new CredentialPasswordHelp();
            help.ShowDialog(FindDialogOwner(link));
        };
        return link;
    }

    /// <summary>打开微软的固定重置页面。默认浏览器不可用时给出系统内的操作路径。</summary>
    private void OpenResetPage(object? sender, LinkLabelLinkClickedEventArgs e)
    {
        try { using var browser = Process.Start(new ProcessStartInfo(ResetUrl) { UseShellExecute = true }); }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            Tell(this, UiText.BrowserError, UiText.ResetAtSignIn);
        }
    }
}
