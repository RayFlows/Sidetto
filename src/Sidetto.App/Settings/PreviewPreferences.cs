/*
 * 文件职责：为当前 Windows 用户记住画面、声音、输入模式、快捷键、首页装扮和设置入口样式。
 * 保存时机：用户的修改被预览控件接受后立即写入。每个窗口只写自己改过的选项，
 * 避免另一个窗口使用较早的设置覆盖新选择。自定义模式和宽高作为一个值保存。
 */
using System.Security;
using System.Text.Json;
using Microsoft.Win32;
using Sidetto.Windows.RemoteDesktop;

using Sidetto.Input;

namespace Sidetto.App;

/// <summary>保存在用户配置里的入口样式。贴顶时的临时图标只由窗口决定。</summary>
internal enum SettingsEntryStyle { Brass = 0, Paperclip = 1, Standard = 2 }

/// <summary>首页装扮由当前主桌面用户选择，切换登录账户时沿用。</summary>
internal enum HomeTheme { Default = 0, Parchment = 1 }

/// <summary>导入操作属于主桌面用户个人偏好，不随公共工作区路径或当前子会话账户变化。</summary>
internal enum WorkspaceImportPreference { Ask = 0, Copy = 1, Move = 2 }

/// <summary>窗口创建时读取一次用户偏好。预览控件仍然只接收普通参数，可由其他宿主独立使用。</summary>
internal sealed class PreviewPreferences : IPreviewPreferences
{
    private readonly string _keyPath;
    private sealed record SavedResolution(int Width, int Height, bool Custom, int? LastWidth = null, int? LastHeight = null);

    internal ChildSessionPreviewSettings Display { get; private set; } = ChildSessionPreviewSettings.Default;
    internal bool CustomResolution { get; private set; }
    internal RemoteDesktopResolution? LastCustomResolution { get; private set; }
    internal bool Muted { get; private set; } = true;
    internal bool ShareClipboard { get; private set; } = true;
    internal Keys OpenSettingsKey { get; private set; } = SettingsHotkey.Default;
    internal Keys WatchModeKey { get; private set; } = SettingsHotkey.WatchModeDefault;
    internal Keys GameMouseKey { get; private set; } = SettingsHotkey.GameMouseDefault;
    internal bool GameMouse { get; private set; }
    internal bool HideWatchClickReminder { get; private set; }
    internal bool HideMousePauseReminder { get; private set; }
    internal SettingsEntryStyle EntryStyle { get; private set; } = SettingsEntryStyle.Brass;
    internal HomeTheme Theme { get; private set; } = HomeTheme.Default;
    internal WorkspaceImportPreference WorkspaceImport { get; private set; } = WorkspaceImportPreference.Ask;
    internal SessionWindowAction OnSessionWindowClose { get; private set; }

    /// <summary>从当前用户的应用设置恢复已知值。旧版本没有记录的项目，以及损坏的单项，使用原默认值。</summary>
    internal PreviewPreferences(string keyPath)
    {
        _keyPath = keyPath;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(keyPath);
            if (key is null) return;
            var resolution = Display.Resolution;
            if (ReadResolution(key) is { } saved)
            {
                resolution = new(saved.Width, saved.Height);
                CustomResolution = saved.Custom;
                LastCustomResolution = ReadCustomSize(saved);
            }
            var scaling = key.GetValue("PreviewScaling") is int mode && Enum.IsDefined((PreviewScalingMode)mode)
                ? (PreviewScalingMode)mode : Display.ScalingMode;
            Display = new(resolution, scaling, key.GetValue("PreviewKeepAspect") is not 0);
            Muted = key.GetValue("PreviewMuted") is not 0;
            ShareClipboard = key.GetValue("ShareClipboard") is null or 1;
            if (key.GetValue("SettingsEntryStyle") is int style && Enum.IsDefined((SettingsEntryStyle)style))
                EntryStyle = (SettingsEntryStyle)style;
            if (key.GetValue("HomeTheme") is int theme && Enum.IsDefined((HomeTheme)theme))
                Theme = (HomeTheme)theme;
            if (key.GetValue("WorkspaceImport") is int action && Enum.IsDefined((WorkspaceImportPreference)action))
                WorkspaceImport = (WorkspaceImportPreference)action;
            if (key.GetValue("SessionWindowClose") is int close && Enum.IsDefined((SessionWindowAction)close))
                OnSessionWindowClose = (SessionWindowAction)close;
            RestoreShortcuts(key);
            GameMouse = key.GetValue("GameMouse") is 1;
            HideWatchClickReminder = key.GetValue("HideWatchClickReminder") is 1;
            HideMousePauseReminder = key.GetValue("HideMousePauseReminder") is 1;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            // 用户配置暂时不可读时仍允许正常打开预览窗口。
        }
    }

    /// <summary>兼容只有宽、高和模式的旧记录。分辨率记录损坏时继续恢复声音和缩放。</summary>
    private static SavedResolution? ReadResolution(RegistryKey key)
    {
        if (key.GetValue("PreviewResolution") is not string json) return null;
        try
        {
            var saved = JsonSerializer.Deserialize<SavedResolution>(json);
            return saved is { Width: >= 200 and <= 8192, Height: >= 200 and <= 8192 } ? saved : null;
        }
        catch (JsonException) { return null; }
    }

    /// <summary>自定义模式直接沿用当前尺寸。预设模式单独校验上一次填写的尺寸。</summary>
    private static RemoteDesktopResolution? ReadCustomSize(SavedResolution? saved) => saved switch
    {
        { Custom: true } => new(saved.Width, saved.Height),
        { LastWidth: >= 200 and <= 8192, LastHeight: >= 200 and <= 8192 } =>
            new(saved.LastWidth.Value, saved.LastHeight.Value),
        _ => null
    };

    /// <summary>先保留用户选定的组合，再补齐缺失项。旧版设置键可能已占用新版观看或游戏鼠标的默认组合。</summary>
    private void RestoreShortcuts(RegistryKey key)
    {
        HashSet<Keys> assigned = [];
        var settings = ReadChord(key, "OpenSettingsHotkey", assigned);
        var watch = ReadChord(key, "WatchModeHotkey", assigned);
        var mouse = ReadChord(key, "GameMouseHotkey", assigned);
        OpenSettingsKey = settings ?? (assigned.Contains(OpenSettingsKey) ? Keys.None : OpenSettingsKey);
        WatchModeKey = watch ?? (assigned.Contains(WatchModeKey) ? Keys.None : WatchModeKey);
        GameMouseKey = mouse ?? (assigned.Contains(GameMouseKey) ? Keys.None : GameMouseKey);
    }

    /// <summary>缺失或损坏的记录允许回退到默认值。主动清除的键和重复组合留空，读取时不改写用户配置。</summary>
    private static Keys? ReadChord(RegistryKey key, string name, HashSet<Keys> assigned)
    {
        if (key.GetValue(name) is not int value) return null;
        if (value == 0) return Keys.None;
        var chord = (Keys)value;
        if (!SettingsHotkey.IsAllowed(chord)) return null;
        return assigned.Add(chord) ? chord : Keys.None;
    }

    /// <summary>保存用户选择的游戏鼠标开关。观看模式、失焦和代理停止只影响当次输入。</summary>
    internal bool SaveGameMouse(bool enabled)
    {
        GameMouse = enabled;
        return TryWrite(key => key.SetValue("GameMouse", enabled ? 1 : 0));
    }

    /// <summary>按弹窗来源分别记住不再提示的选择。</summary>
    internal bool SuppressReminder(bool mousePause)
    {
        if (mousePause) HideMousePauseReminder = true;
        else HideWatchClickReminder = true;
        return TryWrite(key => key.SetValue(mousePause ? "HideMousePauseReminder" : "HideWatchClickReminder", 1));
    }

    /// <summary>保存本机已接受的观看模式快捷键。</summary>
    internal bool SaveWatchModeKey(Keys keys)
    {
        WatchModeKey = keys;
        return TryWrite(key => key.SetValue("WatchModeHotkey", (int)keys));
    }

    /// <summary>保存本机已接受的游戏鼠标快捷键。</summary>
    internal bool SaveGameMouseKey(Keys keys)
    {
        GameMouseKey = keys;
        return TryWrite(key => key.SetValue("GameMouseHotkey", (int)keys));
    }

    /// <summary>保存本窗口实际变动的画面选项。自定义宽高即使恰好等于预设，也会恢复为可编辑模式。</summary>
    internal bool SaveDisplay(ChildSessionPreviewSettings settings, bool custom)
    {
        if (Display == settings && CustomResolution == custom) return true;
        var lastCustom = LastCustomResolution;
        if (!TryWrite(key =>
        {
            if (Display.Resolution != settings.Resolution || CustomResolution != custom)
            {
                // 切换预设时取最近一次保存的自定义尺寸，兼顾同时打开的其他窗口。
                lastCustom = custom ? settings.Resolution : ReadCustomSize(ReadResolution(key)) ?? lastCustom;
                key.SetValue("PreviewResolution", JsonSerializer.Serialize(new SavedResolution(
                    settings.Resolution.Width, settings.Resolution.Height, custom, lastCustom?.Width, lastCustom?.Height)));
            }
            if (Display.ScalingMode != settings.ScalingMode)
                key.SetValue("PreviewScaling", (int)settings.ScalingMode);
            if (Display.PreserveAspectRatio != settings.PreserveAspectRatio)
                key.SetValue("PreviewKeepAspect", settings.PreserveAspectRatio ? 1 : 0);
        })) return false;
        Display = settings;
        CustomResolution = custom;
        LastCustomResolution = lastCustom;
        return true;
    }

    /// <summary>保存已接受的静音选择，供下次创建预览时使用。</summary>
    internal bool SaveMuted(bool muted)
    {
        Muted = muted;
        return TryWrite(key => key.SetValue("PreviewMuted", muted ? 1 : 0));
    }

    /// <summary>只在写入成功后变更共享选择，便于在保存失败时还原开关。</summary>
    internal bool SaveClipboard(bool share)
    {
        if (!TryWrite(key => key.SetValue("ShareClipboard", share ? 1 : 0))) return false;
        ShareClipboard = share;
        return true;
    }

    /// <summary>只写入用户在设置页点选的样式。保存失败时仍沿用本次选择。</summary>
    internal bool SaveEntryStyle(SettingsEntryStyle style)
    {
        EntryStyle = style;
        return TryWrite(key => key.SetValue("SettingsEntryStyle", (int)style));
    }

    /// <summary>只保存首页装扮。写入失败时保留原选择，便于恢复选中项。</summary>
    internal bool SaveHomeTheme(HomeTheme theme)
    {
        if (!Enum.IsDefined(theme) || !TryWrite(key => key.SetValue("HomeTheme", (int)theme))) return false;
        Theme = theme;
        return true;
    }

    /// <summary>成功写入后再改变导入方式，防止界面显示复制、下次启动却仍然移动。</summary>
    internal bool SaveWorkspaceImport(WorkspaceImportPreference action)
    {
        if (!Enum.IsDefined(action) || !TryWrite(key => key.SetValue("WorkspaceImport", (int)action))) return false;
        WorkspaceImport = action;
        return true;
    }

    /// <summary>仅控制连接窗口的关闭键；退出首页、更新和最小化不读这个选项。</summary>
    internal bool SaveSessionWindowClose(SessionWindowAction action)
    {
        if (!Enum.IsDefined(action) || !TryWrite(key => key.SetValue("SessionWindowClose", (int)action))) return false;
        OnSessionWindowClose = action;
        return true;
    }

    /// <summary>记录已被系统接受的设置快捷键。保存失败时仍保留本次启动的选择。</summary>
    internal bool SaveOpenSettingsKey(Keys keys)
    {
        OpenSettingsKey = keys;
        return TryWrite(key => key.SetValue("OpenSettingsHotkey", (int)keys));
    }

    /// <summary>写入当前账户的注册表。失败时让调用方提示用户，仍保留本次已经生效的设置。</summary>
    private bool TryWrite(Action<RegistryKey> write)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(_keyPath);
            write(key);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            return false;
        }
    }

    ChildSessionPreviewSettings IPreviewPreferences.Display => Display;
    bool IPreviewPreferences.CustomResolution => CustomResolution;
    RemoteDesktopResolution? IPreviewPreferences.LastCustomResolution => LastCustomResolution;
    bool IPreviewPreferences.Muted => Muted;
    bool IPreviewPreferences.ShareClipboard => ShareClipboard;
    bool IPreviewPreferences.GameMouse => GameMouse;
    /// <summary>为旧窗口提供原有显示偏好的兼容入口。</summary>
    bool IPreviewPreferences.SaveDisplay(ChildSessionPreviewSettings settings, bool custom) => SaveDisplay(settings, custom);
    /// <summary>为旧窗口提供原有声音偏好的兼容入口。</summary>
    bool IPreviewPreferences.SaveMuted(bool muted) => SaveMuted(muted);
    /// <summary>为旧窗口提供原有剪贴板偏好的兼容入口。</summary>
    bool IPreviewPreferences.SaveClipboard(bool share) => SaveClipboard(share);
    /// <summary>为旧窗口提供原有游戏鼠标偏好的兼容入口。</summary>
    bool IPreviewPreferences.SaveGameMouse(bool enabled) => SaveGameMouse(enabled);
}
