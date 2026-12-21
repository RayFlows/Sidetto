/*
 * 文件名称：ActivityLogInfoButton.cs
 * 文件职责：将活动日志保留策略和目录入口展示在通用说明气泡中。
 * 数据来源：直接使用当前日志存储的限制，避免提示与真实清理行为不一致。
 */

namespace Sidetto.App;

internal sealed class ActivityLogInfoButton : PaperInfoButton
{
    /// <summary>在日志标题旁显示本机活动记录的说明和目录链接。</summary>
    internal ActivityLogInfoButton(Font iconFont, Font bodyFont, Action openDirectory)
        : base(iconFont, bodyFont, UiText.AboutActivityLog,
            string.Format(UiText.LogRetention, ActivityLogStore.VisibleEntries, ActivityLogStore.RetentionDays, ActivityLogStore.TotalBytes / (1024 * 1024), ActivityLogStore.MaxFiles),
            UiText.OpenLogs, openDirectory) { }
}
