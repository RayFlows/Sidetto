// 文件职责：共享工作区配置模型、原子读写、损坏回退与跨进程互斥。
using System.Text.Json;
using Sidetto.Windows.Platform.Workspace;

namespace Sidetto.App;

internal sealed record WorkspaceConfig(
    int Version,
    string WorkspacePath,
    DateTimeOffset UpdatedAtUtc,
    string UpdatedBySid);

internal sealed record WorkspaceLocation(
    string PublicRoot,
    string MetadataDirectory,
    string ConfigPath,
    string DefaultWorkspacePath,
    string CurrentPath,
    bool UsingFallback,
    string? LoadWarning)
{
    internal bool CurrentIsDefault => WorkspacePaths.EqualsPath(CurrentPath, DefaultWorkspacePath);
}

/// <summary>串行化所有工作区配置写入和迁移；Mutex 的获取与释放必须发生在同一个后台线程。</summary>
internal sealed class WorkspaceGate
{
    private readonly SemaphoreSlim _local = new(1, 1);
    private readonly string? _mutexName;
    private readonly Action<string, LogLevel>? _log;
    private readonly TimeSpan _timeout;

    internal WorkspaceGate(string? mutexName = null, Action<string, LogLevel>? log = null, TimeSpan? timeout = null)
    {
        _mutexName = mutexName;
        _log = log;
        _timeout = timeout ?? TimeSpan.FromSeconds(20);
    }

    internal static string DefaultMutexName => @"Global\Sidetto.Workspace." + Environment.MachineName;

    internal async Task<T> RunAsync<T>(Func<T> action, CancellationToken cancellationToken = default)
    {
        await _local.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await Task.Run(() => RunOwned(action, cancellationToken), cancellationToken).ConfigureAwait(false);
        }
        finally { _local.Release(); }
    }

    internal async Task RunAsync(Action action, CancellationToken cancellationToken = default) =>
        await RunAsync(() => { action(); return true; }, cancellationToken).ConfigureAwait(false);

    private T RunOwned<T>(Func<T> action, CancellationToken cancellationToken)
    {
        if (_mutexName == null) return action();
        using var mutex = new Mutex(false, _mutexName);
        bool acquired = false;
        try
        {
            long deadline = Environment.TickCount64 + (long)_timeout.TotalMilliseconds;
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    if (mutex.WaitOne(100))
                    {
                        acquired = true;
                        break;
                    }
                }
                catch (AbandonedMutexException)
                {
                    acquired = true;
                    _log?.Invoke("检测到上次异常退出遗留的工作区互斥锁，已接管。", LogLevel.Warning);
                    break;
                }
                if (Environment.TickCount64 >= deadline)
                    throw new TimeoutException("另一个 Sidetto 实例正在切换或修改工作区，请稍后重试。");
            }
            return action();
        }
        finally
        {
            if (acquired) mutex.ReleaseMutex();
        }
    }
}

internal sealed class WorkspaceConfigStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
    };

    private readonly IWorkspacePlatform _platform;
    private readonly IWorkspaceSecurityPlatform _security;
    private readonly Action<string, LogLevel> _log;

    internal WorkspaceConfigStore(IWorkspacePlatform platform, IWorkspaceSecurityPlatform security,
        WorkspaceGate gate, Action<string, LogLevel> log)
    {
        _platform = platform;
        _security = security;
        Gate = gate;
        _log = log;
    }

    internal WorkspaceGate Gate { get; }

    internal string PublicRoot => WorkspacePaths.DefaultRoot(_platform.GetPublicFolder());

    internal WorkspaceLocation LoadCore()
    {
        string publicRoot = PublicRoot;
        string metadata = WorkspacePaths.MetadataDirectory(publicRoot);
        string configPath = WorkspacePaths.ConfigPath(publicRoot);
        string defaultPath = publicRoot;

        if (IsReparse(publicRoot) || IsReparse(metadata))
            return new(publicRoot, metadata, configPath, defaultPath, defaultPath, true, UiText.WorkspaceMetadataLink);

        EnsureDefaultLayout(publicRoot, metadata, configPath);
        if (_platform.IsAdministrator)
        {
            try { _security.ProtectMetadata(metadata, File.Exists(configPath) ? configPath : null); }
            catch (Exception ex) when (IsRecoverable(ex))
            { _log(string.Format(UiText.WorkspaceMetadataAclWarning, metadata, ex.Message), LogLevel.Warning); }
        }

        if (!File.Exists(configPath))
        {
            string warning = "";
            try { SaveCore(defaultPath, _platform.GetCurrentUserSid()); }
            catch (Exception ex) when (IsRecoverable(ex))
            {
                warning = string.Format(UiText.WorkspaceConfigWriteWarning, ex.Message);
                _log(warning, LogLevel.Warning);
            }
            return new(publicRoot, metadata, configPath, defaultPath, defaultPath, false, warning.Length == 0 ? null : warning);
        }

        try
        {
            var info = new FileInfo(configPath);
            if (info.Length > WorkspacePaths.MaxConfigBytes) throw new InvalidDataException("配置超过大小限制");
            string json = File.ReadAllText(configPath);
            var config = JsonSerializer.Deserialize<WorkspaceConfig>(json, JsonOptions)
                ?? throw new InvalidDataException("配置为空");
            if (config.Version != WorkspacePaths.ConfigVersion)
                throw new InvalidDataException("未知的配置版本");
            if (!WorkspacePaths.IsSupportedLocalPath(config.WorkspacePath))
                throw new InvalidDataException("工作区路径不是受支持的本地路径");
            string current = WorkspacePaths.Normalize(config.WorkspacePath);
            if (!WorkspacePaths.IsSupportedLocalPath(current) || WorkspacePaths.IsWithinMetadata(current, publicRoot) ||
                (WorkspacePaths.ContainsFixedPublicRoot(current, publicRoot) && !WorkspacePaths.EqualsPath(current, publicRoot)))
                throw new InvalidDataException("工作区路径不能位于配置元数据目录内或包含固定公共目录");
            return new(publicRoot, metadata, configPath, defaultPath, current, false, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException
            or InvalidDataException or ArgumentException or NotSupportedException or PathTooLongException)
        {
            _log(string.Format(UiText.WorkspaceConfigCorruptFallback, configPath, ex.Message), LogLevel.Warning);
            Quarantine(configPath);
            string warning = string.Format(UiText.WorkspaceConfigCorruptFallback, configPath, ex.Message);
            return new(publicRoot, metadata, configPath, defaultPath, defaultPath, true, warning);
        }
    }

    internal void SaveCore(string workspacePath, string updatedBySid)
    {
        if (!WorkspacePaths.IsSupportedLocalPath(workspacePath))
            throw new InvalidOperationException(UiText.WorkspacePathUnsupported);
        string normalized = WorkspacePaths.Normalize(workspacePath);
        string publicRoot = PublicRoot;
        string metadata = WorkspacePaths.MetadataDirectory(publicRoot);
        string configPath = WorkspacePaths.ConfigPath(publicRoot);
        if (WorkspacePaths.IsWithinMetadata(normalized, publicRoot) ||
            (WorkspacePaths.ContainsFixedPublicRoot(normalized, publicRoot) && !WorkspacePaths.EqualsPath(normalized, publicRoot)))
            throw new InvalidOperationException(UiText.WorkspacePathUnsupported);
        if (IsReparse(publicRoot) || IsReparse(metadata))
            throw new InvalidOperationException(UiText.WorkspaceMetadataLink);

        EnsureDefaultLayout(publicRoot, metadata, configPath);
        var config = new WorkspaceConfig(WorkspacePaths.ConfigVersion, normalized, DateTimeOffset.UtcNow, updatedBySid);
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(config, JsonOptions);
        string temp = Path.Combine(metadata, $"workspace.{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                4096, FileOptions.WriteThrough))
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }
            try { _security.ApplyProtectedFileAcl(temp); }
            catch (Exception ex) when (IsRecoverable(ex)) { _log(string.Format(UiText.WorkspaceConfigAclWarning, ex.Message), LogLevel.Warning); }

            if (File.Exists(configPath)) File.Replace(temp, configPath, null, ignoreMetadataErrors: true);
            else File.Move(temp, configPath);
            try { _security.ProtectMetadata(metadata, configPath); }
            catch (Exception ex) when (IsRecoverable(ex)) { _log(string.Format(UiText.WorkspaceConfigAclWarning, ex.Message), LogLevel.Warning); }
            try { File.SetAttributes(configPath, File.GetAttributes(configPath) | FileAttributes.Hidden); }
            catch (Exception ex) when (IsRecoverable(ex)) { /* 隐藏属性不是安全边界。 */ }
        }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); }
            catch (Exception ex) when (IsRecoverable(ex)) { _log(string.Format(UiText.WorkspaceConfigTempCleanup, temp, ex.Message), LogLevel.Warning); }
        }
    }

    internal async Task<WorkspaceLocation> LoadAsync(CancellationToken cancellationToken = default) =>
        await Gate.RunAsync(LoadCore, cancellationToken).ConfigureAwait(false);

    internal async Task SaveAsync(string workspacePath, CancellationToken cancellationToken = default)
    {
        string sid = _platform.GetCurrentUserSid();
        await Gate.RunAsync(() => SaveCore(workspacePath, sid), cancellationToken).ConfigureAwait(false);
    }

    private void EnsureDefaultLayout(string publicRoot, string metadata, string configPath)
    {
        if (!Directory.Exists(publicRoot))
        {
            Directory.CreateDirectory(publicRoot);
            try { _security.EnsureDirectoryAcl(publicRoot, [_platform.GetCurrentUserSid()]); }
            catch (Exception ex) when (IsRecoverable(ex))
            { _log(string.Format(UiText.WorkspaceAclWarning, publicRoot, ex.Message), LogLevel.Warning); }
        }
        if (!Directory.Exists(metadata))
        {
            var info = Directory.CreateDirectory(metadata);
            try { info.Attributes |= FileAttributes.Hidden; }
            catch (Exception ex) when (IsRecoverable(ex)) { /* 隐藏属性不是安全边界。 */ }
            try { _security.ProtectMetadata(metadata, File.Exists(configPath) ? configPath : null); }
            catch (Exception ex) when (IsRecoverable(ex))
            { _log(string.Format(UiText.WorkspaceMetadataAclWarning, metadata, ex.Message), LogLevel.Warning); }
        }
    }

    private void Quarantine(string configPath)
    {
        try
        {
            string backup = configPath + ".corrupt-" + DateTime.UtcNow.Ticks;
            File.Move(configPath, backup, overwrite: true);
            _log(string.Format(UiText.WorkspaceConfigQuarantined, configPath, backup), LogLevel.Warning);
        }
        catch (Exception ex) when (IsRecoverable(ex))
        {
            _log(string.Format(UiText.WorkspaceConfigQuarantineFailed, configPath, ex.Message), LogLevel.Warning);
        }
    }

    private bool IsReparse(string path) => _platform.IsReparsePoint(path);

    internal static bool IsRecoverable(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or System.Security.SecurityException
            or System.ComponentModel.Win32Exception or InvalidOperationException or ArgumentException
            or NotSupportedException or PlatformNotSupportedException;
}
