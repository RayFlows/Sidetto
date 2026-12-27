/*
 * 文件职责：按 Windows SID 保存连接偏好和通用默认值，升级时一次性保留已有账户的旧选择。
 * 所有资料仍归启动 Sidetto 的 Windows 用户，写入一个注册表值以避免半次迁移或半次恢复。
 */
using System.Security;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;
using Sidetto.Windows.RemoteDesktop;

namespace Sidetto.App;

internal sealed class AccountPreviewPreferences(string keyPath)
{
    internal const string ValueName = "AccountPreviewPreferences";
    private sealed record SavedProfiles(int Version, bool Imported, ConnectionProfile Defaults,
        Dictionary<string, ConnectionProfile> Accounts);
    internal string MutexName { get; } = @"Local\Sidetto.AccountPreferences." +
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(keyPath.ToUpperInvariant())));

    /// <summary>首次升级时保存所有已登记身份，主桌面沿用旧值，独立账户保留原先关闭的功能。</summary>
    internal void Initialize(string desktopSid, IEnumerable<string> registeredSids)
    {
        if (ReadSnapshot().Imported) return;
        WithStore(state =>
        {
            if (state.Imported) return (state, false);
            var legacy = ConnectionProfile.From(new PreviewPreferences(keyPath));
            state.Accounts.TryAdd(desktopSid, legacy);
            using var key = Registry.CurrentUser.OpenSubKey(keyPath);
            foreach (string sid in registeredSids)
                state.Accounts.TryAdd(sid, legacy with
                {
                    ShareClipboard = key?.GetValue("ShareClipboard." + sid) is 1,
                    GameMouse = key?.GetValue("NativeMouse." + sid) is 1
                });
            return (state with { Imported = true }, true);
        });
    }

    /// <summary>返回独立的窗口快照。新身份首次出现时复制当时的通用默认值。</summary>
    internal AccountConnectionPreferences ForAccount(string sid)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sid);
        var state = ReadSnapshot();
        if (!state.Accounts.ContainsKey(sid))
            state = WithStore(saved => (saved, saved.Accounts.TryAdd(sid, saved.Defaults)));
        return new(state.Accounts[sid], update => UpdateAccount(sid, update));
    }

    /// <summary>读取供新账户复制的默认选项，不改变已有账户。</summary>
    internal ConnectionProfile ReadDefaults() => ReadSnapshot().Defaults;

    /// <summary>通用设置页使用独立的编辑快照，逐项保存时同样保留其他窗口的改动。</summary>
    internal AccountConnectionPreferences EditDefaults() => new(ReadDefaults(), update =>
        WithStore(saved => (saved with { Defaults = update(saved.Defaults).Normalize() }, true)).Defaults);

    /// <summary>只保存通用默认值。已经登记的账户继续使用各自的快照。</summary>
    internal bool SaveDefaults(ConnectionProfile defaults) => TryChange(() =>
        WithStore(saved => (saved with { Defaults = defaults.Normalize() }, true)));

    /// <summary>只恢复确认框列出的画面、声音、剪贴板和游戏鼠标，不改变助手和启动项页的选择。</summary>
    internal bool RestoreDefaults(string sid)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sid);
        return TryChange(() => WithStore(saved =>
        {
            var current = saved.Accounts.GetValueOrDefault(sid) ?? saved.Defaults;
            saved.Accounts[sid] = saved.Defaults with
            {
                AutomaticAssistant = current.AutomaticAssistant,
                LoadStartupOnOpen = current.LoadStartupOnOpen
            };
            return (saved, true);
        }));
    }

    /// <summary>只移除已经删除的账户对应的偏好，名称相同但 SID 不同的新账户重新复制默认值。</summary>
    internal bool RemoveAccount(string sid) => TryChange(() =>
        WithStore(saved => (saved, saved.Accounts.Remove(sid))));

    /// <summary>每次修改重读最新资料，另一个窗口修改的其他选项会被保留。</summary>
    private ConnectionProfile UpdateAccount(string sid, Func<ConnectionProfile, ConnectionProfile> update)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sid);
        var state = WithStore(saved =>
        {
            saved.Accounts[sid] = update(saved.Accounts.GetValueOrDefault(sid) ?? saved.Defaults).Normalize();
            return (saved, true);
        });
        return state.Accounts[sid];
    }

    /// <summary>所有账户连同版本号保存在单值内，读取已提交的快照无需等待其他进程写入。</summary>
    private SavedProfiles ReadSnapshot()
    {
        using var key = Registry.CurrentUser.OpenSubKey(keyPath);
        return Decode(key);
    }

    /// <summary>首次迁移和写前合并复用同一套默认值与格式校验。</summary>
    private SavedProfiles Decode(RegistryKey? key)
    {
        object? value = key?.GetValue(ValueName);
        SavedProfiles state;
        if (value == null)
        {
            // 旧版共用的输入选项只代表主桌面。新账户仅继承画面和声音，除非用户另设通用默认值。
            var defaults = ConnectionProfile.From(new PreviewPreferences(keyPath)) with
            {
                ShareClipboard = false,
                GameMouse = false
            };
            state = new(1, false, defaults, []);
        }
        else
        {
            try
            {
                state = value is string json ? JsonSerializer.Deserialize<SavedProfiles>(json)! : null!;
                if (state is not { Version: 1, Defaults: not null, Accounts: not null } ||
                    state.Accounts.Any(pair => string.IsNullOrWhiteSpace(pair.Key) || pair.Value == null))
                    throw new JsonException();
            }
            catch (JsonException ex) { throw new IOException(UiText.AccountPreferencesUnavailable, ex); }
            state = state with
            {
                // 使用已保存密码加载启动项只能由本人逐账户选择，不能从通用默认值继承。
                Defaults = state.Defaults.Normalize() with { LoadStartupOnOpen = false },
                Accounts = state.Accounts.ToDictionary(pair => pair.Key, pair => pair.Value.Normalize())
            };
        }
        return state;
    }

    /// <summary>串行合并同一用户的多个窗口。单值提交同时包含迁移标记与全部账户快照。</summary>
    private SavedProfiles WithStore(Func<SavedProfiles, (SavedProfiles State, bool Changed)> change)
    {
        using var mutex = new Mutex(false, MutexName);
        int timeout = Application.MessageLoop || SynchronizationContext.Current is WindowsFormsSynchronizationContext ? 0 : 3000;
        try { if (!mutex.WaitOne(timeout)) throw new IOException(UiText.AccountPreferencesUnavailable); }
        catch (AbandonedMutexException) { }
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(keyPath);
            var state = Decode(key);
            var result = change(state);
            if (result.Changed) key.SetValue(ValueName, JsonSerializer.Serialize(result.State));
            return result.State;
        }
        finally { mutex.ReleaseMutex(); }
    }

    /// <summary>保存失败交由界面提示，保留原资料，不回写旧版共用配置。</summary>
    internal static bool TryChange(Action change)
    {
        try { change(); return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        { return false; }
    }
}

/// <summary>一个账户在当前窗口里的已读快照，保存时只合并用户修改的字段。</summary>
internal sealed class AccountConnectionPreferences(ConnectionProfile profile,
    Func<Func<ConnectionProfile, ConnectionProfile>, ConnectionProfile>? save) : IPreviewPreferences
{
    internal ConnectionProfile Profile { get; private set; } = profile;
    public ChildSessionPreviewSettings Display => Profile.Display;
    public bool CustomResolution => Profile.CustomResolution;
    public RemoteDesktopResolution? LastCustomResolution => Profile.LastCustomResolution;
    public bool Muted => Profile.Muted;
    public bool ShareClipboard => Profile.ShareClipboard;
    public bool GameMouse => Profile.GameMouse;

    /// <summary>只合并本窗口改过的显示项，预设模式保留最近一次已保存的自定义尺寸。</summary>
    public bool SaveDisplay(ChildSessionPreviewSettings settings, bool custom)
    {
        bool size = settings.Resolution != Display.Resolution || custom != CustomResolution;
        bool scale = settings.ScalingMode != Display.ScalingMode;
        bool aspect = settings.PreserveAspectRatio != Display.PreserveAspectRatio;
        return Change(current => current with
        {
            Width = size ? settings.Resolution.Width : current.Width,
            Height = size ? settings.Resolution.Height : current.Height,
            CustomResolution = size ? custom : current.CustomResolution,
            LastWidth = size && custom ? settings.Resolution.Width : current.LastWidth,
            LastHeight = size && custom ? settings.Resolution.Height : current.LastHeight,
            ScalingMode = scale ? settings.ScalingMode : current.ScalingMode,
            KeepAspect = aspect ? settings.PreserveAspectRatio : current.KeepAspect
        }, keepTemporary: true);
    }

    /// <summary>只修改当前账户的声音选择。</summary>
    public bool SaveMuted(bool muted) => Change(current => current with { Muted = muted }, keepTemporary: true);

    /// <summary>只修改当前账户下次连接的剪贴板选择。</summary>
    public bool SaveClipboard(bool share) => Change(current => current with { ShareClipboard = share });

    /// <summary>只修改当前账户的游戏鼠标选择，能力是否支持仍由连接代码判断。</summary>
    public bool SaveGameMouse(bool enabled) => Change(current => current with { GameMouse = enabled }, keepTemporary: true);

    /// <summary>独立账户单独保存助手开关，删除账户时随同一 SID 的偏好一并清理。</summary>
    internal bool SaveAssistant(bool enabled) => Change(current => current with { AutomaticAssistant = enabled }, keepTemporary: true);

    /// <summary>仅在当前独立账户上记住下次主动打开启动项页时是否使用保存项。</summary>
    internal bool SaveStartupLoad(bool enabled) => Change(current => current with { LoadStartupOnOpen = enabled });

    /// <summary>保存失败时只保留允许当次生效的选择，临时对象不向其他账户回退保存。</summary>
    private bool Change(Func<ConnectionProfile, ConnectionProfile> update, bool keepTemporary = false)
    {
        bool saved = save != null && AccountPreviewPreferences.TryChange(() => Profile = save(update));
        if (!saved && keepTemporary) Profile = update(Profile).Normalize();
        return saved;
    }
}
