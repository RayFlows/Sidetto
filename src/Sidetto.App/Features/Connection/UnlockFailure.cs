// 文件职责：只为标准独立账户重新连接后仍锁定的请求核对本机解锁拒绝。查询有界，不导出事件或修改权限。
using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.Security;
using System.Security.Principal;

namespace Sidetto.App;

internal sealed record UnlockAttempt(long Id, SessionBinding Target, LoginAccount Owner, DateTime StartedUtc);
internal readonly record struct UnlockEvent(DateTime Utc, int Id, string User, uint? Session = null,
    string? Sid = null, uint? LogonType = null, uint? Status = null, uint? SubStatus = null);

internal static class UnlockFailure
{
    private const string Sessions = "Microsoft-Windows-TerminalServices-LocalSessionManager/Operational";
    private const uint LogonTypeNotGranted = 0xC000015B;
    private static readonly TimeSpan Window = TimeSpan.FromSeconds(12);

    /// <summary>只解释本次连接的登录错误，不把传输断开原因或普通拒绝访问当作登录权问题。</summary>
    internal static bool Denied(int? code) => code is 1385 or unchecked((int)LogonTypeNotGranted);

    /// <summary>要求唯一的原会话重连记录，以及同一账户随后唯一的类型 7 登录权拒绝。冲突、成功或信息不全时不猜测。</summary>
    internal static bool Matches(UnlockAttempt attempt, DateTime end, IEnumerable<UnlockEvent> events)
    {
        if (attempt.Target.Child is not { } child || attempt.Owner.Sid != attempt.Target.Sid ||
            end < attempt.StartedUtc || end - attempt.StartedUtc > Window) return false;
        DateTime? reconnected = null, denied = null;
        foreach (var e in events)
        {
            if (e.Utc < attempt.StartedUtc || e.Utc > end) continue;
            bool sameUser = string.Equals(e.User, attempt.Owner.Qualified, StringComparison.OrdinalIgnoreCase);
            if (e.Id == 25)
            {
                if (!sameUser && e.Session != child.Value) continue;
                if (reconnected != null || !sameUser || e.Session != child.Value) return false;
                reconnected = e.Utc;
            }
            else if (e.Id is 4624 or 4625 && e.LogonType == 7)
            {
                // 失败事件可能只有 NULL SID。此时仍要求完整的本机域和用户名，以及上面的会话号证据。
                bool sameSid = e.Sid == attempt.Owner.Sid;
                if (!sameSid && !sameUser) continue;
                if (!sameUser || (!sameSid && e.Sid != "S-1-0-0") || denied != null ||
                    e.Id != 4625 || e.Status != LogonTypeNotGranted || e.SubStatus != 0) return false;
                denied = e.Utc;
            }
        }
        return reconnected != null && denied >= reconnected;
    }

    /// <summary>解锁可能晚于传输建立数秒。仅在短时间内重新查询完整窗口，后台等待日志可读，缺少审计权限时保持原状。</summary>
    internal static async Task<bool> CheckAsync(UnlockAttempt attempt, CancellationToken token)
    {
        try
        {
            foreach (int delay in new[] { 1200, 1800, 2800 })
            {
                await Task.Delay(delay, token).ConfigureAwait(false);
                var end = DateTime.UtcNow;
                if (end < attempt.StartedUtc || end - attempt.StartedUtc > Window) break;
                var records = new List<UnlockEvent>();
                if (Read(Sessions, attempt.StartedUtc, end, records, token) && records.Count != 0 &&
                    Read("Security", attempt.StartedUtc, end, records, token) && Matches(attempt, end, records))
                    return true;
            }
        }
        catch (Exception ex) when (ex is EventLogException or SecurityException or UnauthorizedAccessException
            or ArgumentException or InvalidOperationException or IOException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
        return false;
    }

    /// <summary>按 UTC 时间和事件类型筛选。安全事件只选择必要字段，不读取消息正文，超出限额的窗口视为证据不完整。</summary>
    private static bool Read(string channel, DateTime start, DateTime end, List<UnlockEvent> records, CancellationToken token)
    {
        bool security = channel == "Security";
        string ids = security ? "Provider[@Name='Microsoft-Windows-Security-Auditing'] and (EventID=4624 or EventID=4625)" : "EventID=25";
        string fields = security ? " and EventData[Data[@Name='LogonType']=7]" : "";
        string query = FormattableString.Invariant(
            $"*[System[{ids} and TimeCreated[@SystemTime >= '{start:yyyy-MM-ddTHH:mm:ss.fffZ}' and @SystemTime < '{end.AddMilliseconds(1):yyyy-MM-ddTHH:mm:ss.fffZ}']]{fields}]");
        using var reader = new EventLogReader(new EventLogQuery(channel, PathType.LogName, query));
        using var selector = security ? new EventLogPropertySelector(
            ["Event/EventData/Data[@Name='TargetDomainName']", "Event/EventData/Data[@Name='TargetUserName']",
             "Event/EventData/Data[@Name='TargetUserSid']", "Event/EventData/Data[@Name='LogonType']",
             "Event/EventData/Data[@Name='Status']", "Event/EventData/Data[@Name='SubStatus']"]) : null;
        for (int count = 0; count < 64; count++)
        {
            token.ThrowIfCancellationRequested();
            using var entry = reader.ReadEvent();
            if (entry == null) return true;
            if (entry.TimeCreated?.ToUniversalTime() is not { } time) return false;
            if (time < start || time > end) continue;
            if (selector == null)
            {
                var data = entry.Properties;
                if (data.Count < 2 || data[0].Value is not string user || Number(data[1].Value) is not uint session)
                    return false;
                records.Add(new(time, entry.Id, user, session));
            }
            else
            {
                if (entry is not EventLogRecord record) return false;
                var data = record.GetPropertyValues(selector);
                if (data.Count != 6 || data[0] is not string domain || data[1] is not string name ||
                    Number(data[3]) != 7) return false;
                string? sid = data[2] is SecurityIdentifier id ? id.Value : data[2] as string;
                records.Add(new(time, entry.Id, $@"{domain}\{name}", null, sid, 7, Number(data[4]), Number(data[5])));
            }
        }
        return false;
    }

    /// <summary>不同事件清单会把状态码返回为整数或十六进制文本，无法识别时不以零代替。</summary>
    private static uint? Number(object? value) => value switch
    {
        uint u => u,
        int i => unchecked((uint)i),
        string s when s.StartsWith("0x", StringComparison.OrdinalIgnoreCase) &&
            uint.TryParse(s.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint hex) => hex,
        string s when uint.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out uint n) => n,
        _ => null
    };
}
