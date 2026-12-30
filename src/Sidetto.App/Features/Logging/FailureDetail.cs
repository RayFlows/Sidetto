// 文件职责：为账户、助手和更新操作附上可检索的系统错误码，不把异常中的账户、路径或地址写入日志。
using System.ComponentModel;
using System.Net.Http;
using Sidetto.Core.Processes;

namespace Sidetto.App;

internal static class FailureDetail
{
    /// <summary>说明由调用方提供。优先使用系统原生码，保留启动助手时失败的阶段。</summary>
    internal static string Format(string message, Exception error)
    {
        string code = error switch
        {
            Win32Exception win => $"Win32 {win.NativeErrorCode}",
            ChildProcessLaunchException { NativeErrorCode: int native } child => $"{child.Stage} · Win32 {native}",
            ChildProcessLaunchException child => child.Stage,
            HttpRequestException { StatusCode: { } status } => $"HTTP {(int)status}",
            HttpRequestException http => http.HttpRequestError.ToString(),
            HttpIOException http => http.HttpRequestError.ToString(),
            _ => $"{error.GetType().Name} · 0x{error.HResult:X8}"
        };
        return $"{message} ({code})";
    }
}
