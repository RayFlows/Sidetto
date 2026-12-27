// 文件职责：在新建子会话提前断开后，区分 Windows 接受连接前拒绝和接受后的会话初始化失败。
// 不订阅系统日志，不读安全日志、凭据或账户名。无法关联或没有读取权限时保留原始 RDP 提示。
using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.Security;

namespace Sidetto.App;

internal readonly record struct ListenerEvent(Guid Activity, int Id, string Value, uint Error = 0);
internal enum EarlyFailure { AccessDenied, Initialization }

internal static class ChildConnectionFailure
{
    private const string Channel = "Microsoft-Windows-RemoteDesktopServices-RdpCoreTS/Operational";
    private const string Sessions = "Microsoft-Windows-TerminalServices-LocalSessionManager/Operational";
    private const string ChildListener = "7A78855482A04FA781DC";

    /// <summary>仅接受实验中确认的子会话监听器及其数字实例后缀，排除普通 RDP 和未知监听器。</summary>
    private static bool IsChild(string name) => name == ChildListener ||
        (name.StartsWith(ChildListener + "#", StringComparison.Ordinal) &&
         uint.TryParse(name.AsSpan(ChildListener.Length + 1), NumberStyles.None, CultureInfo.InvariantCulture, out _));

    /// <summary>只接受一次可定位的子会话请求，忽略同时间的普通远程桌面连接。</summary>
    private static ListenerEvent? UniqueChild(IReadOnlyList<ListenerEvent> records)
    {
        var starts = records.Where(e => e.Id == 65 && IsChild(e.Value)).ToArray();
        return starts.Length == 1 && starts[0].Activity != Guid.Empty ? starts[0] : null;
    }

    /// <summary>只匹配唯一活动中连续的策略发送和安全阶段拒绝。已接受、已分配和关联不明的活动不作推断。</summary>
    internal static bool Matches(IReadOnlyList<ListenerEvent> records)
    {
        if (UniqueChild(records) is not { } start) return false;
        bool started = false, policy = false, denied = false;
        foreach (var e in records)
        {
            if (e.Activity != start.Activity) continue;
            switch (e.Id)
            {
                case 65:
                    if (started) return false;
                    started = true;
                    break;
                case 66:
                case 72 when e.Value is "AcceptConnection" or "OnReady":
                    return false;
                case 72:
                    policy = started && e.Value == "SendPolicyData";
                    break;
                case 226:
                    if (!policy || e.Value != "RDP_SEC" || e.Error != 0x80070005) return false;
                    denied = true;
                    break;
            }
        }
        return denied;
    }

    /// <summary>两条通道的事件可能同一时刻写入，只对监听器内部要求先接受、再准备、最后报错。</summary>
    internal static bool MatchesInitialization(IReadOnlyList<ListenerEvent> records)
    {
        if (UniqueChild(records) is not { } start) return false;
        bool started = false, accepted = false, creating = false, failed = false, confirmed = false;
        foreach (var e in records)
        {
            if (e.Activity != start.Activity) continue;
            switch (e.Id)
            {
                case 65:
                    if (started) return false;
                    started = true;
                    break;
                case 66:
                case 72 when e.Value is "OnConnected" or "OnReady":
                    return false;
                case 72 when e.Value == "AcceptConnection":
                    if (!started || accepted) return false;
                    accepted = true;
                    break;
                case 72 when e.Value == "PreCreate":
                    if (!accepted || creating) return false;
                    creating = true;
                    break;
                case 67:
                    if (!creating || failed || e.Value != start.Value || e.Error != 0x80070016) return false;
                    failed = true;
                    break;
                case 36:
                    if (confirmed || e.Value != "EvCsrInitialized" || e.Error != 0x80070016) return false;
                    confirmed = true;
                    break;
            }
        }
        return failed && confirmed;
    }

    /// <summary>固定此次请求的时间范围，后台核对对应阶段的本机事件。</summary>
    internal static Task<bool> CheckAsync(DateTime start, DateTime end, CancellationToken token, EarlyFailure suspected) =>
        CheckAsync(start, end, token, (from, to, ct) => ReadWindow(from, to, ct, suspected));

    /// <summary>只在一次断开后短暂复查。可以用离线快照重放事件延迟，不访问测试机的系统日志。</summary>
    internal static async Task<bool> CheckAsync(DateTime start, DateTime end, CancellationToken token,
        Func<DateTime, DateTime, CancellationToken, bool> readWindow)
    {
        if (end < start || end - start > TimeSpan.FromSeconds(10)) return false;
        try
        {
            // 控件回调可能先于事件可读。每次重新查询同一小段，避免拼接两次读取的残缺记录。
            foreach (int delay in new[] { 350, 900, 1800 })
            {
                await Task.Delay(delay, token).ConfigureAwait(false);
                if (readWindow(start, end, token)) return true;
            }
            return false;
        }
        catch (Exception ex) when (ex is EventLogException or UnauthorizedAccessException or SecurityException
            or IOException or InvalidOperationException or System.ComponentModel.Win32Exception or ArgumentException)
        {
            return false;
        }
    }

    /// <summary>仅在初始化阶段出错时补查会话管理器；常规注销和旧版独立账户拒绝不查第二条通道。</summary>
    private static bool ReadWindow(DateTime start, DateTime end, CancellationToken token, EarlyFailure suspected)
    {
        var events = new List<ListenerEvent>();
        string ids = suspected == EarlyFailure.Initialization
            ? "EventID=65 or EventID=66 or EventID=72 or EventID=67"
            : "EventID=65 or EventID=66 or EventID=72 or EventID=226";
        if (!ReadEvents(Channel, ids, start, end, token, events)) return false;
        if (suspected == EarlyFailure.AccessDenied) return Matches(events);
        return events.Any(e => e.Id == 67 && e.Error == 0x80070016) &&
            ReadEvents(Sessions, "EventID=36", start, end, token, events) && MatchesInitialization(events);
    }

    /// <summary>查询时向外取整到毫秒，读取后用原始时间精度核对，避免误收相邻点击。</summary>
    private static bool ReadEvents(string channel, string ids, DateTime start, DateTime end, CancellationToken token,
        List<ListenerEvent> events)
    {
        var query = FormattableString.Invariant(
            $"*[System[({ids}) and TimeCreated[@SystemTime >= '{start:yyyy-MM-ddTHH:mm:ss.fffZ}' and @SystemTime < '{end.AddMilliseconds(1):yyyy-MM-ddTHH:mm:ss.fffZ}']]]");
        using var reader = new EventLogReader(new EventLogQuery(channel, PathType.LogName, query));
        for (int count = 0; count < 128; count++)
        {
            token.ThrowIfCancellationRequested();
            using var entry = reader.ReadEvent();
            if (entry == null) return true;
            if (entry.TimeCreated?.ToUniversalTime() is not { } time || time < start || time > end) continue;
            // 36 含状态、转换事件及 HRESULT；67 与 226 的 HRESULT 列不同。字段不符合时不猜测。
            var fields = entry.Properties;
            string value = entry.Id == 36
                ? fields.ElementAtOrDefault(2)?.Value is "CsrConnected" ? fields.ElementAtOrDefault(4)?.Value as string ?? "" : ""
                : fields.FirstOrDefault()?.Value as string ?? "";
            int column = entry.Id switch { 36 => 5, 67 => 1, 226 => 7, _ => -1 };
            uint error = fields.ElementAtOrDefault(column)?.Value switch
            {
                int i => unchecked((uint)i),
                uint u => u,
                _ => 0
            };
            events.Add(new(entry.ActivityId ?? Guid.Empty, entry.Id, value, error));
        }
        return false;
    }
}
