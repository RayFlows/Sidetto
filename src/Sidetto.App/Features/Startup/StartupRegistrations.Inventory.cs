// 文件职责：在同一套 Windows 登记读取器上划分个人可管理范围和额外只读来源，后者不参与写入或恢复。
using Microsoft.Win32;
using Sidetto.StartupGate;

namespace Sidetto.App;

internal sealed partial class StartupRegistrations
{
    /// <summary>主桌面列出所有登记；个人规则只枚举自己的 Run 和启动文件夹。</summary>
    internal IEnumerable<StartupEntry> ReadEntries()
    {
        foreach (var row in ReadRunKind(RegistryHive.CurrentUser, RegistryView.Registry64, "Run")) yield return row;
        if (!_personalOnly)
            foreach (var source in OtherRunSources())
                foreach (var row in source) yield return row;
        foreach (var row in ReadStartupFolder("Startup", _personalFolder)) yield return row;
        if (!_personalOnly)
            foreach (var row in ReadStartupFolder("CommonStartup", _commonFolder)) yield return row;
    }

    /// <summary>独立账户按来源补充只读登记。任一键或公共目录不可访问时，继续其余来源，不影响个人清单。</summary>
    internal IEnumerable<StartupEntry> ReadAdditionalEntries()
    {
        if (!_personalOnly) yield break;
        foreach (var source in OtherRunSources().Append(ReadStartupFolder("CommonStartup", _commonFolder)))
        {
            using var rows = source.GetEnumerator();
            while (true)
            {
                try { if (!rows.MoveNext()) break; }
                catch (Exception error) when (StartupRuleBatch.Recoverable(error) || error is NotSupportedException) { break; }
                yield return rows.Current with { Fingerprint = null, Blocked = false };
            }
        }
    }

    /// <summary>个人登记两种视图共用，额外只列一次性和策略项；全机登记包括两种视图。</summary>
    private IEnumerable<IEnumerable<StartupEntry>> OtherRunSources()
    {
        foreach (var kind in Kinds)
            if (kind != "Run") yield return ReadRunKind(RegistryHive.CurrentUser, RegistryView.Registry64, kind);
        foreach (var view in Views)
            foreach (var kind in Kinds) yield return ReadRunKind(RegistryHive.LocalMachine, view, kind);
    }

    /// <summary>用登记所在的账户和视图读取 Windows 启用状态，避免同名的个人项和全机项相互覆盖。</summary>
    private IEnumerable<StartupEntry> ReadRunKind(RegistryHive hive, RegistryView view, string kind)
    {
        using var root = RegistryKey.OpenBaseKey(hive, view);
        using var key = root.OpenSubKey(_versionKey + "\\" + kind);
        if (key == null) yield break;
        foreach (string name in key.GetValueNames())
            if (ReadRun(root, key, hive, view, kind, name) is { } row) yield return row;
    }

    /// <summary>只枚举当前进程已知的本机启动目录，额外的公共目录也不得通过链接指向其他位置。</summary>
    private IEnumerable<StartupEntry> ReadStartupFolder(string source, string folder)
    {
        if (!Dispatcher.LocalPath(folder)) yield break;
        if (_personalOnly && source == "CommonStartup") PersonalRestore.CheckPath(folder);
        if (!Directory.Exists(folder)) yield break;
        foreach (var path in Directory.EnumerateFiles(folder))
            if (!Path.GetFileName(path).Equals("desktop.ini", StringComparison.OrdinalIgnoreCase))
                yield return ReadFolder(source, path);
    }

    /// <summary>附加项不解析外部路径。目标无效时仍列出登记名，但不尝试读取图标或产品名。</summary>
    private static bool AdditionalTarget(string target)
    {
        try
        {
            if (!Dispatcher.LocalPath(target) || Path.GetFullPath(target) != target ||
                Path.GetExtension(target).ToLowerInvariant() is not (".exe" or ".cmd" or ".bat")) return false;
            PersonalRestore.CheckPath(target);
            return true;
        }
        catch (Exception error) when (StartupRuleBatch.Recoverable(error) || error is NotSupportedException) { return false; }
    }
}
