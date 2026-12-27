// 文件职责：主桌面只发送显示状态；子会话只返回显示回执或一种操作，不提供任意命令。
using System.Text.Json;

namespace Sidetto.App;

internal enum AssistantAction : byte { RestoreUu, RestoreToDesk, Pause15, Pause30, Pause60, PauseSession, Resume }
internal enum AssistantMode { Linked, SameAccount, Independent }

/// <summary>助手只接收当前桌面的状态和操作说明，不传递主程序的配置文件或完整日志。</summary>
internal sealed record AssistantStatus(string Connection, string Uu, string ToDesk, bool Authorized,
    bool CanRestoreUu, bool CanRestoreToDesk, bool Automatic, string Pause, string Activity,
    AssistantAction PauseChoice = AssistantAction.Resume, int OpenRequest = 0)
{
    public string Language { get; init; } = System.Globalization.CultureInfo.CurrentUICulture.Name;
}

internal static class AssistantProtocol
{
    internal const string Argument = "--child-assistant";
    internal const string Prefix = "Sidetto.Assistant.";
    internal const byte Shown = 0xff;
    internal const byte Reused = 0xfe;

    /// <summary>跨账户只传递显示状态、语言和展开请求。远控状态、历史、权限和暂停时间始终留在主桌面。</summary>
    internal static AssistantStatus ForChannel(AssistantStatus state, bool independent, int open) => independent
        ? new(state.Connection, "", "", false, false, false, false, "", "", OpenRequest: open) { Language = state.Language }
        : state with { OpenRequest = open };

    /// <summary>首次握手和后续刷新沿用同一种逐行状态格式。</summary>
    internal static async Task WriteAsync(StreamWriter writer, AssistantStatus state, CancellationToken stop)
    {
        await writer.WriteLineAsync(JsonSerializer.Serialize(state).AsMemory(), stop).ConfigureAwait(false);
        await writer.FlushAsync(stop).ConfigureAwait(false);
    }

    /// <summary>读取一份状态，管道关闭或空消息表示助手应结束，不复用此前权限。</summary>
    internal static async Task<AssistantStatus?> ReadAsync(StreamReader reader, CancellationToken stop = default)
    {
        string? text = await reader.ReadLineAsync(stop).ConfigureAwait(false);
        return text == null ? null : JsonSerializer.Deserialize<AssistantStatus>(text);
    }
}
