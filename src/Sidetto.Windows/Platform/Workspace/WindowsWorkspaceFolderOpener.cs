// 文件职责：通过 Windows 资源管理器打开工作区目录，参数按独立参数传递，不拼接 shell 命令。
using System.Diagnostics;

namespace Sidetto.Windows.Platform.Workspace;

internal sealed class WindowsWorkspaceFolderOpener : IWorkspaceFolderOpener
{
    public void Open(string directory)
    {
        using var process = Process.Start(CreateStartInfo(directory));
    }

    /// <summary>测试可单独检查参数构造；不直接使用 shell 执行路径文本。</summary>
    internal static ProcessStartInfo CreateStartInfo(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        var info = new ProcessStartInfo("explorer.exe")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        info.ArgumentList.Add(directory);
        return info;
    }
}
