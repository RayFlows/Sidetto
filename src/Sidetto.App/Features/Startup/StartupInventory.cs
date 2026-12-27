/*
 * 文件职责：执行只读启动项扫描，并在当前用户目录保存最近一次成功的快照。
 * 扫描约定：每次重新读取登录登记和所有应用包清单，历史快照只用于展示。
 * 持久化约定：独立保存用户偏好及扫描结果。完整写入临时文件后替换，失败时保留上次结果。
 */
using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace Sidetto.App;

/// <summary>控制是否在应用启动时刷新清单。旧配置的扫描方式字段由反序列化器忽略。</summary>
internal sealed record StartupScanPreferences(bool OnLaunch = false);

/// <summary>Windows 对同一条运行中任务再次触发时的处理方式。未知表示未取得有效定义。</summary>
internal enum StartupRepeatPolicy { Unknown, IgnoreNew, Parallel, Queue, StopExisting }

/// <summary>一条登录登记的扫描结果。WindowsEnabled 表示系统登记状态，Blocked 表示子会话规则。</summary>
internal sealed record StartupEntry(string Source, string Name, string Detail, string? IconPath = null,
    string? Fingerprint = null, string? ReadOnlyReason = null, bool Blocked = false, string? DisplayName = null,
    bool? WindowsEnabled = null, StartupRepeatPolicy RepeatPolicy = StartupRepeatPolicy.Unknown, bool RequiresAdmin = false,
    bool LegacyGate = false, bool ShortcutReadFailed = false);

/// <summary>打包保存普通登记及按应用包版本索引的声明，包括没有声明的包。</summary>
internal sealed record StartupSnapshot(int Schema, DateTimeOffset Completed, StartupEntry[] Entries, Dictionary<string, StartupEntry[]> Packages)
{
    internal bool MatchesProcess => Elevated == StartupElevation.IsAdministrator();
    public bool Elevated { get; init; } = StartupElevation.IsAdministrator();
    public string Language { get; init; } = System.Globalization.CultureInfo.CurrentUICulture.Name;
    internal IEnumerable<StartupEntry> Items => Entries.Concat(Packages.Values.SelectMany(items => items));
}

/// <summary>首页只接触启动项清单和用户操作，不直接访问注册表、计划任务服务或备份。</summary>
internal interface IStartupInventory
{
    string GateDirectory { get; }
    /// <summary>读取是否在启动时扫描。</summary>
    StartupScanPreferences Preferences();
    /// <summary>单独保存扫描偏好，不修改清单。</summary>
    void SavePreferences(StartupScanPreferences preferences);
    /// <summary>返回可展示的快照；不可用时返回空。</summary>
    StartupSnapshot? Cached();
    /// <summary>扫描并持久化当前账户的启动项。</summary>
    Task<StartupSnapshot> ScanAsync(CancellationToken token);
    /// <summary>在后台更改规则并回读，必要时回到调用线程确认修复范围。</summary>
    Task<StartupSnapshot> ApplyAsync(StartupSnapshot snapshot, StartupRuleBatch batch,
        Func<List<StartupRuleBatch.Repair>, IReadOnlySet<StartupRuleBatch.Repair>> confirmRepairs);
    /// <summary>直接还原实际登记，不依赖快照。</summary>
    int RestoreOriginal();
}

/// <summary>只读取写当前用户的快照与扫描偏好，可为验收指定隔离目录。</summary>
internal sealed class StartupInventory(string directory, StartupRegistrations? registrations = null) : IStartupInventory
{
    // 旧快照没有语言记录。切换语言后重新取得只读原因，不影响独立保存的规则和扫描偏好。
    internal const int Schema = 9;
    private StartupRegistrations Registrations { get; } = registrations ?? new();
    public string GateDirectory => Registrations.GateDirectory;
    internal sealed record ScanOutput(StartupEntry[] Entries, Dictionary<string, StartupEntry[]> Packages, bool Incomplete = false);

    /// <summary>加载开关和方式。没有偏好或文件已损坏时使用首次安装的默认值。</summary>
    public StartupScanPreferences Preferences() => Read<StartupScanPreferences>("preferences.json") ?? new();

    /// <summary>持久化启动时自动扫描开关，手动扫描始终可用。</summary>
    public void SavePreferences(StartupScanPreferences preferences) => Write("preferences.json", preferences);

    /// <summary>恢复覆盖当前账户的实时托管项。先淘汰旧快照，避免中断或重扫失败后仍展示已撤销的规则。</summary>
    public int RestoreOriginal()
    {
        // 锁住的展示缓存不能阻止还原真实登记。界面清空旧清单后重新扫描，不再回读缓存。
        try { File.Delete(Path.Combine(directory, "inventory.json")); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        return Registrations.RestoreAll();
    }

    /// <summary>只展示结构完整的最近成功快照，首次进入且没有有效快照时重新扫描。</summary>
    public StartupSnapshot? Cached()
    {
        var cached = Read<StartupSnapshot>("inventory.json");
        return cached is { Schema: Schema, Entries: not null, Packages: not null, MatchesProcess: true }
            && cached.Language == System.Globalization.CultureInfo.CurrentUICulture.Name
            && cached.Entries.All(Valid) && cached.Packages.Values.All(items => items != null && items.All(Valid)) ? cached : null;
    }

    /// <summary>旧入口可能在本次启动时刚迁移成功，缓存里的旧指纹不能再用于修改开关。</summary>
    private static bool Valid(StartupEntry? entry) =>
        entry is { Source: not null, Name: not null, Detail: not null, LegacyGate: false };

    /// <summary>主桌面只保存完整扫描。独立账户复用相同的枚举器，不读取或写入这份缓存。</summary>
    public async Task<StartupSnapshot> ScanAsync(CancellationToken token)
    {
        var scan = await QueryAsync(token);
        if (scan.Incomplete) throw new InvalidDataException(UiText.IncompleteScan);
        using var tasks = new StartupTaskRules(Registrations.GateDirectory, legacyDirectory: Registrations.LegacyDirectory);
        using var protectedTasks = new StartupTaskRules(ProtectedStartupStore.Location, protectedStore: true);
        var entries = Registrations.ReadEntries().Concat(scan.Entries.Select(seed =>
        {
            var entry = tasks.Inspect(seed);
            return Registrations.SupportsProtectedTasks && entry.RequiresAdmin ? protectedTasks.Inspect(seed) : entry;
        })).ToArray();
        var snapshot = new StartupSnapshot(Schema, DateTimeOffset.Now, entries, scan.Packages);
        token.ThrowIfCancellationRequested();
        Write("inventory.json", snapshot);
        return snapshot;
    }

    /// <summary>使用当前身份运行系统只读组件，取消或超时时回收本次查询进程。</summary>
    internal static async Task<ScanOutput> QueryAsync(CancellationToken token, int timeoutSeconds = 90)
    {
        using var resource = typeof(StartupInventory).Assembly.GetManifestResourceStream("Sidetto.StartupInventory.ps1")!;
        using var reader = new StreamReader(resource);
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"))
        {
            CreateNoWindow = true, UseShellExecute = false, WorkingDirectory = Environment.SystemDirectory,
            RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8
        };
        foreach (string argument in new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-Command", await reader.ReadToEndAsync(token) })
            start.ArgumentList.Add(argument);
        start.Environment["PSModulePath"] = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\Modules");
        using var process = Process.Start(start) ?? throw new IOException(UiText.StartupQueryError);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
        try
        {
            var output = process.StandardOutput.ReadToEndAsync(deadline.Token);
            var errors = process.StandardError.ReadToEndAsync(deadline.Token);
            await process.WaitForExitAsync(deadline.Token);
            await Task.WhenAll(output, errors);
            if (process.ExitCode != 0) throw new IOException(UiText.StartupReadError);
            return Parse(await output);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { throw new TimeoutException(UiText.ScanTimeout); }
        finally
        {
            if (!process.HasExited) process.Kill();
        }
    }

    /// <summary>枚举器只提供任务位置和应用包声明。任务可否修改由实际定义决定，包声明永远只读。</summary>
    internal static ScanOutput Parse(string json)
    {
        var scan = JsonSerializer.Deserialize<ScanOutput>(json) ?? throw new InvalidDataException(UiText.EmptyScan);
        if (scan.Entries == null || scan.Packages == null || !scan.Entries.All(item => Valid(item) && item.Source == "Task")
            || !scan.Packages.Values.All(items => items != null && items.All(item => Valid(item) && item.Source == "Package")))
            throw new InvalidDataException(UiText.IncompleteScan);
        foreach (var items in scan.Packages.Values)
            for (int i = 0; i < items.Length; i++)
            {
                var row = items[i];
                items[i] = new("Package", row.Name, row.Detail, row.IconPath, ReadOnlyReason: UiText.PackageManaged,
                    WindowsEnabled: row.WindowsEnabled);
            }
        return scan;
    }

    /// <summary>只更新被用户修改的那一行，保留扫描时间与其他缓存，浏览页面无需重新枚举。</summary>
    internal StartupSnapshot Remember(StartupSnapshot snapshot, StartupEntry changed)
        => Remember(snapshot, new[] { changed });

    /// <summary>单项和批量共用提交顺序。只在调用线程确认修复；互斥等待、写入、回读和持久化均在后台完成。</summary>
    public async Task<StartupSnapshot> ApplyAsync(StartupSnapshot snapshot, StartupRuleBatch batch,
        Func<List<StartupRuleBatch.Repair>, IReadOnlySet<StartupRuleBatch.Repair>> confirmRepairs)
    {
        await Task.Run(() => batch.Apply(Registrations));
        if (batch.Repairs.Count != 0)
        {
            var approved = confirmRepairs(batch.Repairs);
            await Task.Run(() => batch.FinishRepairs(Registrations, approved));
        }
        return batch.Changed.Count == 0 ? snapshot : await Task.Run(() => Remember(snapshot, batch.Changed));
    }

    /// <summary>批量完成后只替换一次缓存，保留原清单顺序及没有成功改动的登记。</summary>
    internal StartupSnapshot Remember(StartupSnapshot snapshot, IEnumerable<StartupEntry> changed)
    {
        var byLocation = changed.ToDictionary(item => (item.Source, item.Detail, item.Name));
        var result = snapshot with { Entries = snapshot.Entries.Select(entry =>
            byLocation.GetValueOrDefault((entry.Source, entry.Detail, entry.Name), entry)).ToArray() };
        Write("inventory.json", result);
        return result;
    }

    /// <summary>读取单个用户文件，缺失或损坏的内容视为没有可复用的数据。</summary>
    private T? Read<T>(string name) where T : class
    {
        try { return JsonSerializer.Deserialize<T>(File.ReadAllBytes(Path.Combine(directory, name))); }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException or System.Security.SecurityException) { return null; }
    }

    /// <summary>在同一目录以原子替换方式写入，防止读到另一个窗口尚未写完的 JSON。</summary>
    private void Write<T>(string name, T data)
    {
        Directory.CreateDirectory(directory);
        string temp = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(data));
            File.Move(temp, Path.Combine(directory, name), overwrite: true);
        }
        finally { File.Delete(temp); }
    }
}
