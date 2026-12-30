// 文件职责：定义两种铜框窗口需要的界面命令。连接窗不持有首页类型，也不决定应用何时退出。
using System.Drawing.Drawing2D;

namespace Sidetto.App;

/// <summary>两个窗口共用的绘制与焦点协作，不暴露凭据、会话控制或账户设置。</summary>
internal interface IFrameCommands
{
    bool KeepRendering { get; }
    bool HasNativePreview { get; }
    bool Watching { get; }
    Font CaptionFont { get; }
    Font SymbolFont { get; }
    SettingsWing? DrawerWing { get; }
    SettingsGear? DrawerGear { get; }
    void HintSettings(Button button);
    void SettleDrawer();
    /// <summary>按连接窗口的位置摆放设置侧栏；平移时可将附属窗口并入同一批移动。</summary>
    void PositionSettingsDrawer(FrameMoveBatch? move = null);
    void PositionWatchSurface();
    void PaintHomePaper(Graphics graphics, GraphicsPath inner);
    void DismissShortcut();
    void AppendLog(string message, LogLevel level = LogLevel.Info);
    void ReleaseFieldFocus();
    void ReleasePreviewInput();
    void FocusDrawerRow(Control focus);
    void ToggleFrameSettings(BronzeFramedForm host);
}

/// <summary>原生预览只转交窗口消息和用户意图；关闭预览与退出应用是两个命令。</summary>
internal interface IPreviewWindowCommands : IFrameCommands
{
    void InstallSessionMenu(nint handle);
    bool HandleSessionMessage(BronzeFramedForm host, ref Message message);
    bool HandlePreviewKey(Keys key);
    void CloseSessionView();
}
