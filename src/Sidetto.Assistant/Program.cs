/*
 * 文件职责：给子会话助手单独的进程名和文件说明。助手沿用主窗口传来的语言和授权状态。
 */
using Sidetto.App;

namespace Sidetto.Assistant;

internal static class Program
{
    /// <summary>核对目标会话和主进程，收到第一份状态后才显示助手。</summary>
    [STAThread]
    private static int Main(string[] args) => AssistantWorker.Run(args);
}
