/*
 * 文件职责：让标题栏和预览区共用当前操作的进度。只有需要临时断开并连回的操作才提供重连说明。
 */
namespace Sidetto.App;

internal readonly record struct PreviewProgress(string Status, string? ReconnectDetail = null)
{
    internal static PreviewProgress SwitchAudio => new(UiText.ChangingAudio, UiText.DisconnectAudio);
    internal static PreviewProgress ApplyAudio => new(UiText.ReconnectingChild, UiText.ApplyingAudio);
    internal static PreviewProgress RestoreUu => new(UiText.SwitchingUu, UiText.UuBriefDisconnect);
    internal static PreviewProgress RestoreToDesk => new(UiText.WaitingForToDesk, UiText.ReconnectAfterSwitch);

    /// <summary>临时断开前先说明这次重连由哪款远控引起。</summary>
    internal static PreviewProgress PrepareRemote(string app) =>
        new(UiText.PreparingReconnect, string.Format(UiText.SwitchingDesktop, app));

    /// <summary>远控切换超时也会连回子会话，只有确认主桌面上的新串流后才提示成功。</summary>
    internal static PreviewProgress ResumeRemote(string app, bool confirmed) =>
        new(UiText.ReconnectingChild, confirmed ? string.Format(UiText.DesktopRestored, app) : string.Format(UiText.DesktopUnconfirmed, app));
}
