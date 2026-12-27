/*
 * 文件职责：安装前向 Windows Restart Manager 查询这份安装中仍被占用的程序文件。
 * 使用边界：仅查询占用者。更新器会等待当前窗口退出，其他占用需先解除。
 */
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace Sidetto.App;

internal static class UpdateFileUse
{
    /// <summary>只登记安装目录里的实际文件。占用列表变化时重新取样，释放查询会话后仍由安装器作最终检查。</summary>
    internal static void EnsureAvailable(string directory)
    {
        string[] files = new[] { "Sidetto.exe", "Sidetto.Assistant.exe", "Sidetto.SessionAgent.exe", "Sidetto.Updater.exe",
                "SideStage.exe", "SideStage.SessionAgent.exe", "SideStage.Updater.exe" }
            .Select(name => Path.Combine(directory, name)).Where(File.Exists).ToArray();
        Check(RmStartSession(out uint session, 0, new StringBuilder(33)));
        try
        {
            Check(RmRegisterResources(session, (uint)files.Length, files, 0, 0, 0, 0));
            EnsureAvailable((out uint needed, ref uint count, ProcessInfo[]? owners) =>
                RmGetList(session, out needed, ref count, owners, out _), () => Thread.Sleep(250));
        }
        finally { RmEndSession(session); }
    }

    /// <summary>只对完整的占用快照计次。Windows 要求扩充缓冲区时，不消耗等待文件释放的次数。</summary>
    internal static void EnsureAvailable(ReadList read, Action wait)
    {
        for (int attempt = 0; attempt < 5; attempt++)
        {
            var others = ReadOwners(read).Where(pid => pid != Environment.ProcessId).Distinct().ToArray();
            if (others.Length == 0) return;
            // Windows 服务可能在主程序刚退出时短暂读取文件。后台复查，持续占用仍交给用户处理。
            if (attempt < 4) { wait(); continue; }
            throw new IOException(string.Format(UiText.FilesInUse, string.Join(UiText.ListSeparator, others)));
        }
    }

    /// <summary>给变化中的列表留少量余量，按 Windows 实际返回的数量读取，连续无法取全时停止。</summary>
    private static int[] ReadOwners(ReadList read)
    {
        ProcessInfo[]? owners = null;
        for (int attempt = 0; attempt < 5; attempt++)
        {
            uint count = (uint)(owners?.Length ?? 0);
            int error = read(out uint needed, ref count, owners);
            if (error == 234)
            {
                owners = new ProcessInfo[checked((int)Math.Max(needed, count + 4))];
                continue;
            }
            Check(error);
            return (owners ?? []).Take((int)count).Select(p => p.ProcessId).ToArray();
        }
        throw new IOException(UiText.FilesChanging);
    }

    /// <summary>查询占用列表。隔离测试用相同签名模拟列表增长和文件释放。</summary>
    internal delegate int ReadList(out uint needed, ref uint count, ProcessInfo[]? owners);

    /// <summary>把 Windows 查询失败和确有占用分开报告，保留原窗口供用户重试。</summary>
    private static void Check(int error)
    {
        if (error != 0) throw new IOException(string.Format(UiText.FileCheckFailed, new Win32Exception(error).Message));
    }

    // 固定布局与 RM_PROCESS_INFO 一致，前三个整数是进程号及创建时间 FILETIME。
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct ProcessInfo
    {
        internal int ProcessId;
        private System.Runtime.InteropServices.ComTypes.FILETIME _start;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] private string _app;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] private string _service;
        private uint _type, _status, _session;
        private int _restartable;
    }

    /// <summary>开始只读查询，系统返回本轮会话句柄及唯一标识。</summary>
    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int RmStartSession(out uint session, uint flags, [Out] StringBuilder key);

    /// <summary>按绝对路径登记待替换文件，其他安装目录的同名程序不计入占用。</summary>
    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int RmRegisterResources(uint session, uint count, string[] files, uint apps, nint processes, uint services, nint names);

    /// <summary>先查询记录数，再使用对应大小的缓冲区读取进程列表。</summary>
    [DllImport("rstrtmgr.dll", ExactSpelling = true)]
    private static extern int RmGetList(uint session, out uint needed, ref uint count, [In, Out] ProcessInfo[]? owners, out uint reasons);

    /// <summary>结束查询并释放 Restart Manager 的资源。</summary>
    [DllImport("rstrtmgr.dll", ExactSpelling = true)]
    private static extern int RmEndSession(uint session);
}
