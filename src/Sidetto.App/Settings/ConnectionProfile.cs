/*
 * 文件职责：描述一个登录账户的画面、声音和输入选择，供账户页、连接窗口及通用默认值共用。
 * 不包含密码、账户权限、启动项登记或已经建立的 Windows 会话状态。
 */
using System.Text.Json.Serialization;
using Sidetto.Windows.RemoteDesktop;

namespace Sidetto.App;

/// <summary>让现有预览控件共用旧版偏好、账户偏好和通用默认值的编辑入口。</summary>
internal interface IPreviewPreferences
{
    ChildSessionPreviewSettings Display { get; }
    bool CustomResolution { get; }
    RemoteDesktopResolution? LastCustomResolution { get; }
    bool Muted { get; }
    bool ShareClipboard { get; }
    bool GameMouse { get; }
    /// <summary>保存当前目标的显示选择。</summary>
    bool SaveDisplay(ChildSessionPreviewSettings settings, bool custom);
    /// <summary>保存当前目标的声音选择。</summary>
    bool SaveMuted(bool muted);
    /// <summary>保存当前目标下次连接的剪贴板选择。</summary>
    bool SaveClipboard(bool share);
    /// <summary>保存当前目标的游戏鼠标选择。</summary>
    bool SaveGameMouse(bool enabled);
}

/// <summary>保存原始标量，读取后逐项校验，避免损坏的尺寸连带重置声音等其他选择。</summary>
internal sealed record ConnectionProfile
{
    public int Width { get; init; } = 1920;
    public int Height { get; init; } = 1080;
    public PreviewScalingMode ScalingMode { get; init; } = PreviewScalingMode.Adaptive;
    public bool KeepAspect { get; init; } = true;
    public bool CustomResolution { get; init; }
    public int? LastWidth { get; init; }
    public int? LastHeight { get; init; }
    public bool Muted { get; init; } = true;
    public bool ShareClipboard { get; init; } = true;
    public bool GameMouse { get; init; }
    public bool AutomaticAssistant { get; init; } = true;
    public bool LoadStartupOnOpen { get; init; }

    [JsonIgnore]
    internal ChildSessionPreviewSettings Display => new(new(Width, Height), ScalingMode, KeepAspect);

    [JsonIgnore]
    internal RemoteDesktopResolution? LastCustomResolution => LastWidth is int width && LastHeight is int height
        ? new(width, height) : null;

    /// <summary>从旧配置或当前连接选择生成独立快照，后续修改不会影响原对象。</summary>
    internal static ConnectionProfile From(IPreviewPreferences source) => new()
    {
        Width = source.Display.Resolution.Width, Height = source.Display.Resolution.Height,
        ScalingMode = source.Display.ScalingMode, KeepAspect = source.Display.PreserveAspectRatio,
        CustomResolution = source.CustomResolution,
        LastWidth = source.LastCustomResolution?.Width, LastHeight = source.LastCustomResolution?.Height,
        Muted = source.Muted, ShareClipboard = source.ShareClipboard, GameMouse = source.GameMouse
    };

    /// <summary>尺寸或枚举异常时只回退对应字段，自定义历史损坏时清除该历史。</summary>
    internal ConnectionProfile Normalize()
    {
        bool validSize = Width is >= 200 and <= 8192 && Height is >= 200 and <= 8192;
        bool validHistory = LastWidth is >= 200 and <= 8192 && LastHeight is >= 200 and <= 8192;
        return this with
        {
            Width = validSize ? Width : 1920, Height = validSize ? Height : 1080,
            CustomResolution = validSize && CustomResolution,
            ScalingMode = Enum.IsDefined(ScalingMode) ? ScalingMode : PreviewScalingMode.Adaptive,
            LastWidth = validSize && CustomResolution ? Width : validHistory ? LastWidth : null,
            LastHeight = validSize && CustomResolution ? Height : validHistory ? LastHeight : null
        };
    }
}
