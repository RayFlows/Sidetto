// 文件职责：使用 Restart Manager 预检被占用的工作区文件，不结束任何进程。
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Sidetto.Windows.Platform.Workspace;

internal sealed class WindowsFileLockInspector : IWorkspaceLockInspector
{
    private const int ErrorMoreData = 234;
    private const int MaxBatch = 128;

    public Task<IReadOnlyList<WorkspaceLockedFileInfo>> FindLockedAsync(IReadOnlyList<string> files,
        CancellationToken cancellationToken = default) =>
        Task.Run(() => FindLocked(files, cancellationToken), cancellationToken);

    internal static IReadOnlyList<WorkspaceLockedFileInfo> FindLocked(IReadOnlyList<string> files, CancellationToken cancellationToken)
    {
        if (files.Count == 0) return [];
        var locked = new List<WorkspaceLockedFileInfo>();
        foreach (string[] batch in files.Chunk(MaxBatch))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var paths = batch.Where(File.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (paths.Length == 0) continue;
            try
            {
                var labels = QueryProcesses(paths, cancellationToken);
                if (labels.Count == 0) continue;
                if (paths.Length == 1)
                {
                    locked.Add(new(paths[0], labels));
                    continue;
                }
                // Restart Manager 只说明批内有资源被占用，不含资源与进程的对应关系；命中后逐文件精确定位。
                foreach (string path in paths)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var single = QueryProcesses([path], cancellationToken);
                    if (single.Count > 0) locked.Add(new(path, single));
                }
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or COMException
                or InvalidOperationException or Win32Exception)
            {
                // Restart Manager 不可用时由实际移动/删除错误兜底。
            }
        }
        return locked;
    }

    private static IReadOnlyList<string> QueryProcesses(string[] paths, CancellationToken cancellationToken)
    {
        uint handle = 0;
        string key = "SidettoWorkspace-" + Guid.NewGuid().ToString("N");
        int start = RmStartSession(out handle, 0, key);
        if (start != 0) return [];
        try
        {
            int register = RmRegisterResources(handle, (uint)paths.Length, paths, 0, null, 0, null);
            if (register != 0) return [];
            uint needed = 0, count = 0, reason = 0;
            int query = RmGetList(handle, out needed, ref count, null, out reason);
            if (query == 0 || query != ErrorMoreData || needed == 0) return [];
            count = needed;
            var infos = new RmProcessInfo[count];
            query = RmGetList(handle, out needed, ref count, infos, out reason);
            if (query != 0 && query != ErrorMoreData) return [];
            var labels = new List<string>();
            foreach (var info in infos.Take((int)Math.Min(count, (uint)infos.Length)))
            {
                cancellationToken.ThrowIfCancellationRequested();
                string name;
                try { name = Process.GetProcessById(info.Process.dwProcessId).ProcessName; }
                catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception)
                { name = $"PID {info.Process.dwProcessId}"; }
                string label = $"{name} (PID {info.Process.dwProcessId})";
                if (!labels.Contains(label, StringComparer.OrdinalIgnoreCase)) labels.Add(label);
            }
            return labels;
        }
        finally { RmEndSession(handle); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileTime { internal uint LowDateTime, HighDateTime; }

    [StructLayout(LayoutKind.Sequential)]
    private struct RmUniqueProcess { internal int dwProcessId; internal FileTime ProcessStartTime; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct RmProcessInfo
    {
        internal RmUniqueProcess Process;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] internal string strAppName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] internal string strServiceShortName;
        internal int ApplicationType;
        internal uint AppStatus;
        internal uint TSSessionId;
        [MarshalAs(UnmanagedType.Bool)] internal bool bRestartable;
    }

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int RmStartSession(out uint session, int flags, string key);

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int RmRegisterResources(uint session, uint fileCount, string[]? files,
        uint applicationCount, nint[]? applications, uint serviceCount, string[]? services);

    [DllImport("rstrtmgr.dll", ExactSpelling = true)]
    private static extern int RmGetList(uint session, out uint needed, ref uint count,
        [Out] RmProcessInfo[]? info, out uint reason);

    [DllImport("rstrtmgr.dll", ExactSpelling = true)]
    private static extern int RmEndSession(uint session);
}
