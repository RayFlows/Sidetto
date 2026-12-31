// 文件职责：校验一次普通 Windows 远程桌面连接的目标、登录名和输入选项。密码不进入配置对象。
namespace Sidetto.Windows.RemoteDesktop;

internal sealed class RemoteRdpProfile
{
    internal const int DefaultPort = 3389;

    internal string Server { get; }
    internal int Port { get; }
    internal string UserName { get; }
    internal string Domain { get; }
    internal bool ShareClipboard { get; }
    internal bool RelativeMouseMode { get; }

    /// <summary>主机与端口分别交给系统控件。支持域前缀和 UPN，不从本机账户补全身份。</summary>
    internal RemoteRdpProfile(string server, int port, string userName, string? domain,
        bool shareClipboard, bool relativeMouseMode)
    {
        server = server.Trim();
        if (Uri.CheckHostName(server) == UriHostNameType.Unknown || server.Any(char.IsWhiteSpace))
            throw new ArgumentException(UiText.RemoteRdpInvalidServer);
        if (port is < 1 or > 65535)
            throw new ArgumentException(UiText.RemoteRdpInvalidPort);

        userName = userName.Trim();
        domain = domain?.Trim() ?? "";
        int slash = userName.IndexOf('\\');
        if (slash >= 0)
        {
            if (domain.Length != 0 || slash == 0 || slash != userName.LastIndexOf('\\'))
                throw new ArgumentException(UiText.RemoteRdpInvalidAccount);
            domain = userName[..slash].Trim();
            userName = userName[(slash + 1)..].Trim();
        }
        if (userName.Length == 0)
            throw new ArgumentException(UiText.EnterUsername);
        if (domain.Contains('\\') || domain.Contains('/') || userName.Contains('/') ||
            domain.Any(char.IsControl) || userName.Any(char.IsControl))
            throw new ArgumentException(UiText.RemoteRdpInvalidAccount);

        Server = server;
        Port = port;
        UserName = userName;
        Domain = domain;
        ShareClipboard = shareClipboard;
        RelativeMouseMode = relativeMouseMode;
    }

    /// <summary>重连只允许切换输入选项，避免把当前连接的凭据交给另一台电脑或另一个账户。</summary>
    internal RemoteRdpProfile WithInput(bool shareClipboard, bool relativeMouseMode) =>
        new(Server, Port, UserName, Domain, shareClipboard, relativeMouseMode);
}
