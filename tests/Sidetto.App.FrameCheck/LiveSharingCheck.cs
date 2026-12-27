/*
 * 文件职责：在本机真实子会话中播放低音量测试音，核对主程序的音频流和两个方向的剪贴板。
 * 测试范围：只比较本轮随机文本。使用临时设置，结束后断开预览并保留子会话。
 */
using Microsoft.Win32;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using Sidetto.Core.Platform.Windows;
using Sidetto.Core.Processes;
using Sidetto.Core.Sessions;
using Sidetto.Windows.Platform.Windows;
using Sidetto.Windows.Processes;
using Sidetto.Windows.RemoteDesktop;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Sidetto.App.FrameCheck;

internal static partial class LiveInputSwitchCheck
{
    /// <summary>只允许新登录或连回明确指定的已断开子会话，测试窗关闭时保留原有应用。</summary>
    internal static int RunSharing(SessionId? expected, bool includePlayback)
    {
        var store = new WindowsChildSessionCredentialStore();
        var inspector = new WindowsSessionInspector();
        if (!inspector.IsChildSessionsEnabled() || !store.HasSavedCredentials() || !inspector.GetCurrentSession().IsDesktopReady)
            throw new InvalidOperationException("请先启用子会话、保存本机登录凭据并解锁主桌面。");
        string key = $@"Software\Sidetto.FrameCheck\{Guid.NewGuid():N}";
        int result = 1;
        try
        {
            // 在预览控件首次创建音频会话前取得独立的读数接口，避免同一个 COM 对象被包装为两种托管类。
            using var devices = includePlayback ? new MMDeviceEnumerator() : null;
            using var window = new ParchmentPreviewForm(store, Path.GetTempPath(), settingsKey: key,
                readRemoteApps: () => new(false, false, false));
            var controls = Descendants(window).ToArray();
            var preview = controls.OfType<ChildSessionPreviewControl>().Single();
            var sharing = controls.OfType<SettingsSwitch>().Single(c => c.Text == UiText.ShareClipboard);
            var mute = controls.OfType<SettingsSwitch>().Single(c => c.Text == UiText.Mute);
            window.Shown += async (_, _) =>
            {
                try
                {
                    await Task.Yield();
                    if (!sharing.Checked || !mute.Checked) throw new InvalidOperationException("首次使用默认值错误。");
                    foreach (bool share in new[] { true, false, true })
                    {
                        if (preview.ShareClipboard != share) throw new InvalidOperationException("剪贴板设置未传递。");
                        var id = await ConnectWatchAsync(window, preview, store, expected, watch: false);
                        expected = id;
                        await WaitAsync(() => mute.Enabled);
                        // 当前连接仍应使用连接前的选择。
                        sharing.Checked = !share;
                        if (!share && devices != null) await CheckPlaybackAsync(id, preview, mute, devices);
                        await CheckClipboardAsync(id, share);
                        await DisconnectWatchAsync(preview, window);
                        await Task.Delay(1000);
                    }
                    result = 0;
                }
                catch (Exception error) { Console.Error.WriteLine(error); }
                finally
                {
                    try { await DisconnectWatchAsync(preview); }
                    catch (Exception error) { result = 1; Console.Error.WriteLine(error); }
                    Application.ExitThread();
                }
            };
            Application.Run(window);
            return result;
        }
        finally { Registry.CurrentUser.DeleteSubKeyTree(key, false); }
    }

    /// <summary>先验证两个桌面都能写入，再核对另一侧是否按预期收到本轮临时文本。</summary>
    private static async Task CheckClipboardAsync(SessionId session, bool share)
    {
        Guid parent = Guid.NewGuid(), child = Guid.NewGuid();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(32));
        await Task.Delay(1500);
        Clipboard.SetText(parent.ToString("N"));
        using var target = await StartProbeAsync(session, share ? "shared" : "isolated", parent, timeout.Token);
        if ((await target.WaitForExitAsync(timeout.Token)).ExitCode != 0)
            throw new InvalidOperationException($"主桌面到子会话的共享状态与预期 {share} 不符。");
        using var send = await StartProbeAsync(session, "send", child, timeout.Token);
        var written = await send.WaitForExitAsync(timeout.Token);
        if (written.ExitCode != 0)
            throw new InvalidOperationException($"未能写入子会话剪贴板，退出码 {written.ExitCode}。");
        if (share) await WaitAsync(() => MatchesMarker(child));
        else
        {
            await Task.Delay(2500);
            if (!MatchesMarker(parent)) throw new InvalidOperationException("主桌面的测试文本已变化。");
        }
        if (MatchesMarker(share ? child : parent)) Clipboard.Clear();
        Console.WriteLine($"剪贴板双向检查通过，共享={share}。");
    }

    /// <summary>只读取当前进程正在播放的音频流，排除尚未输出声音的空会话。</summary>
    private static async Task CheckPlaybackAsync(SessionId id, ChildSessionPreviewControl preview, CheckBox mute,
        MMDeviceEnumerator devices)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(18));
        using var output = devices.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
        var manager = output.AudioSessionManager;
        using var sound = await StartProbeAsync(id, "sound", Guid.NewGuid(), timeout.Token);
        foreach (bool muted in new[] { true, false, true })
        {
            mute.Checked = muted;
            await Task.Delay(400);
            await WaitAsync(() =>
            {
                if (sound.GetSnapshot().State != ChildProcessState.Running)
                    throw new InvalidOperationException("子会话测试音已结束。");
                manager.RefreshSessions();
                var sessions = manager.Sessions;
                int active = 0;
                for (int i = 0; i < sessions.Count; i++)
                {
                    using var stream = sessions[i];
                    if (stream.GetProcessID != Environment.ProcessId || stream.State != AudioSessionState.AudioSessionStateActive) continue;
                    active++;
                    if (stream.SimpleAudioVolume.Mute != muted)
                        throw new InvalidOperationException($"实际播放流静音状态与开关不符，预期 {muted}。");
                    if (!muted && stream.AudioMeterInformation.MasterPeakValue == 0)
                        return false;
                }
                return active > 0;
            });
            if (!mute.Enabled || preview.DisconnectPending || !preview.LoginCompleted ||
                preview.VerifyConnectedChildSession().Id != id || preview.AudioMode != ChildSessionAudioMode.RedirectToThisComputer)
                throw new InvalidOperationException("切换声音时改变了预览连接。");
            Console.WriteLine($"当前播放流静音={muted}，子会话 {id.Value} 保持连接。");
        }
        if ((await sound.WaitForExitAsync(timeout.Token)).ExitCode != 0) throw new InvalidOperationException("测试音播放失败。");
    }

    /// <summary>子会话中运行的也是本次编译的测试程序。</summary>
    private static Task<IManagedChildProcess> StartProbeAsync(SessionId id, string operation, Guid marker, CancellationToken token) =>
        new WindowsChildSessionProcessLauncher().StartAsync(id, new ChildProcessStartRequest(Environment.ProcessPath!,
            ["--sharing-target", id.Value.ToString(), operation, marker.ToString("N")]), token);

    /// <summary>不输出剪贴板内容，剪贴板忙时交给调用方重试。</summary>
    private static bool MatchesMarker(Guid marker)
    {
        try { return Clipboard.GetText() == marker.ToString("N"); }
        catch (ExternalException) { return false; }
    }

    /// <summary>测试进程每次只执行一项操作，超时自动退出。</summary>
    internal static int SharingTarget(int session, string operation, Guid marker)
    {
        using var self = Process.GetCurrentProcess();
        if (session <= 0 || self.SessionId != session) return 1;
        switch (operation)
        {
            case "send":
                Clipboard.SetText(marker.ToString("N"));
                for (int i = 0; i < 20; i++)
                {
                    Thread.Sleep(75);
                    if (MatchesMarker(marker)) return 0;
                }
                return 2;
            case "shared":
            case "isolated":
                var until = Environment.TickCount64 + (operation == "shared" ? 6500 : 2500);
                while (Environment.TickCount64 < until)
                {
                    if (MatchesMarker(marker)) return operation == "shared" ? 0 : 1;
                    Thread.Sleep(100);
                }
                return operation == "isolated" ? 0 : 1;
            case "sound":
                using (var player = new WasapiOut())
                {
                    player.Init(new SignalGenerator { Frequency = 440, Gain = 0.01, Type = SignalGeneratorType.Sin });
                    player.Play();
                    Thread.Sleep(7000);
                    return player.PlaybackState == PlaybackState.Playing ? 0 : 1;
                }
            default: return 1;
        }
    }
}
