// 文件职责：按目标相对路径识别同批重名，把覆盖同意绑定到用户预检过的来源和目标版本。
using System.Security.Cryptography;
using System.Text;
using Sidetto.Windows.Platform.Workspace;

namespace Sidetto.App;

internal enum WorkspaceConflictKind { FileExists, DirectoryExists, FileVsDirectory, DirectoryVsFile, Batch, Reserved }

internal sealed record WorkspaceConflict(string RelativePath, WorkspaceConflictKind Kind, string? Source = null,
    string? Target = null, string? Snapshot = null)
{
    /// <summary>记录目标身份，不能把覆盖某个文件的同意转用到同名目录或另一份来源。</summary>
    internal static WorkspaceConflict Existing(string relative, string source, bool sourceIsDirectory,
        string target, bool targetIsDirectory, IWorkspacePlatform platform, CancellationToken ct)
    {
        var kind = sourceIsDirectory ? WorkspaceConflictKind.DirectoryVsFile :
            targetIsDirectory ? WorkspaceConflictKind.FileVsDirectory : WorkspaceConflictKind.FileExists;
        return new(relative, kind, source, target, SnapshotAt(target, platform, ct));
    }

    /// <summary>只检查名称、类型、大小和时间，不读取项目内容。文件替换目录时也要覆盖其子项的变化。</summary>
    internal static string SnapshotAt(string path, IWorkspacePlatform platform, CancellationToken ct)
    {
        if (!Directory.Exists(path)) return FileStamp(path);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Visit(path);
        return Convert.ToHexString(hash.GetHashAndReset());

        void Visit(string entry)
        {
            ct.ThrowIfCancellationRequested();
            if (platform.IsReparsePoint(entry))
                throw new IOException(string.Format(UiText.WorkspaceReparsePoint, entry));
            bool directory = Directory.Exists(entry);
            string stamp = directory ? $"d:{Directory.GetCreationTimeUtc(entry).Ticks}" : FileStamp(entry);
            hash.AppendData(Encoding.UTF8.GetBytes($"{Path.GetRelativePath(path, entry)}\0{stamp}\0"));
            if (!directory) return;
            foreach (string child in Directory.EnumerateFileSystemEntries(entry).Order(StringComparer.Ordinal))
                Visit(child);
        }

        static string FileStamp(string entry)
        {
            var file = new FileInfo(entry);
            return $"f:{file.CreationTimeUtc.Ticks}:{file.LastWriteTimeUtc.Ticks}:{file.Length}";
        }
    }

    /// <summary>同批目标不能互相覆盖。未确认或新增的目标需要用户重新判断。</summary>
    internal static bool AllowsOverwrite(IEnumerable<WorkspaceConflict> current, IReadOnlySet<WorkspaceConflict>? approved) =>
        current.All(item => item.Kind == WorkspaceConflictKind.Reserved ||
            item.Kind != WorkspaceConflictKind.Batch && approved?.Contains(item) == true);
}

/// <summary>允许多个来源往同一目录添加不同的文件，但不能让先移入的文件成为后一个的覆盖目标。</summary>
internal sealed class WorkspaceBatchTargets
{
    private readonly Dictionary<string, bool> _directories = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>每批从空索引开始；目录与文件同名也要在第一项动盘之前报告。</summary>
    internal void Reserve(string relative, bool directory, List<WorkspaceConflict> conflicts)
    {
        if (!_directories.TryAdd(relative, directory) && !(directory && _directories[relative]))
            conflicts.Add(new(relative, WorkspaceConflictKind.Batch));
    }
}
