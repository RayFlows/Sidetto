// 文件职责：从正式首页提交模拟连接并检查本次观看选择和活动日志，不发起登录或启用系统能力。
using Microsoft.Win32;
using Sidetto.Windows.Platform.Windows;
using Sidetto.Windows.RemoteDesktop;

namespace Sidetto.App.FrameCheck;

internal static partial class AccountHomeCheck
{
    internal static int CheckConnectionScenarios(bool activityLog)
    {
        string id = Guid.NewGuid().ToString("N"), key = $@"Software\Sidetto.FrameCheck\{id}";
        var root = Directory.CreateTempSubdirectory("Sidetto.HomeLog-");
        try
        {
            var local = new FrameAccounts();
            var sessions = new Program.FirstUseSessions();
            sessions.EnableAsync().GetAwaiter().GetResult();
            int requests = 0;
            string? opened = null;
            var vault = new AccountVault(_ => new(() => true, () =>
            {
                using var password = new System.Security.SecureString();
                password.AppendChar('x');
                return new(local.Desktop.Name, "test", password);
            }, _ => throw new NotSupportedException(), () => throw new NotSupportedException()));
            using var home = new ParchmentPreviewForm(new WindowsChildSessionCredentialStore(id), root.FullName,
                openFolder: path => opened = path, pollSessions: false, sessionInspector: sessions, settingsKey: key,
                localAccounts: local, vault: vault, accountHome: true, registerDesktopKeys: false,
                enableChildSessions: sessions.EnableAsync, signOutSession: _ => throw new NotSupportedException(),
                requestPreviewConnection: _ => requests++, readRemoteApps: () => default,
                showAccountDialog: _ => DialogResult.OK, showError: (_, message) => throw new InvalidOperationException(message));
            T Get<T>(string field) => (T)typeof(ParchmentPreviewForm).GetField(field, Hidden)!.GetValue(home)!;
            void Click(string title) => All(home).OfType<Button>().Single(b => b.Visible && b.Text == title).PerformClick();
            home.Show();
            Program.Settle();
            // 本用例只有内存账户和回调计数器，模拟已经过启动授权的首页。
            home.DisplayPrivilegeCheck(true);
            var tile = All(home).OfType<SessionTile>().Single();
            tile.Watch.PerformClick();
            var connection = Get<SessionConnection>("_connection");
            Check(requests == 1 && connection.Current?.WatchRequested == true, "首次点击观看只发一次请求");
            var first = Get<ConnectionCoordinator>("_coordinator").NoticeSink;
            first(new(RdpPreviewEvent.Connected));
            first(new(RdpPreviewEvent.LoginComplete));
            first(new(RdpPreviewEvent.Disconnected, 3, 7));
            tile.PerformClick();
            first(new(RdpPreviewEvent.FatalError, 8181));
            Check(requests == 2 && connection.Current is { Active: true, WatchRequested: false }, "迟到通知和上次观看均不影响下一次普通连接");
            if (activityLog)
            {
                var second = Get<ConnectionCoordinator>("_coordinator").NoticeSink;
                second(new(RdpPreviewEvent.LogonNotice, unchecked((int)0xC000015B)));
                second(new(RdpPreviewEvent.FatalError, 8383));
                Click(UiText.ActivityLog);
                Click(UiText.HomeLogError);
                var view = Get<ActivityLogView>("_eventLog");
                Check(view.Text.Contains("8383") && !view.Text.Contains("8181"), "仅显示本次致命错误");
                Click(UiText.HomeLogAll);
                string all = view.Text;
                Click(UiText.DesktopAccount);
                Click(UiText.ActivityLog);
                Check(all == view.Text, "切回日志时记录不丢失且不重复");
                Get<ActivityLog>("_activityLog").OpenDirectoryAsync().GetAwaiter().GetResult();
                Check(opened == root.FullName && root.GetFiles().Any(f => File.ReadAllText(f.FullName).Contains("8383")), "打开与写入同一日志目录");
            }
            home.Close();
            home.CompleteLogging().GetAwaiter().GetResult();
            return 0;
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKey(key, false);
            root.Delete(recursive: true);
        }
    }
}
