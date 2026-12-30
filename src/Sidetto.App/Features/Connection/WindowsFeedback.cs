/*
 * 文件职责：给故障反馈准备 Windows 版本、发行版本与完整内部版本号。
 * 隐私边界：只复制这些系统字段。浏览器只打开固定模板，粘贴和提交由用户自己完成。
 */
using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security;
using Microsoft.Win32;

namespace Sidetto.App;

internal static class WindowsFeedback
{
    internal const string FormUrl = "https://github.com/RayFlows/Sidetto/issues/new?template=01-bug-report.yml";

    /// <summary>沿用后台 WMI 的产品名与运行中的内部版本号。补丁修订号不可用时不猜测，也不影响环境检查。</summary>
    internal static string? ReadSpecifications(string edition, Version? running)
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            if (key == null) return null;
            object? Read(string field) => key.GetValue(field, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            // 旧系统尚无 DisplayVersion。较新系统的 ReleaseId 可能始终为 2009。
            var release = Read("DisplayVersion") ?? (running is { Build: < 19042 } ? Read("ReleaseId") : null);
            return Format(edition, running, release, Read("CurrentBuildNumber"), Read("UBR"));
        }
        catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }

    /// <summary>只拼接已核对的字段。更新等待重启时不把新系统的修订号附到旧版本上。</summary>
    internal static string? Format(string edition, Version? running, object? release, object? build, object? revision)
    {
        if (running is not { Build: > 0 } || build is not string number ||
            number != running.Build.ToString(CultureInfo.InvariantCulture) || revision is not int patch || patch < 0 ||
            string.IsNullOrWhiteSpace(edition) || edition.Any(char.IsControl)) return null;
        if (release is not string { Length: 4 } version ||
            !(version.All(char.IsAsciiDigit) || (char.IsAsciiDigit(version[0]) && char.IsAsciiDigit(version[1]) &&
              version[2] == 'H' && version[3] is '1' or '2'))) return null;
        return string.Format(CultureInfo.InvariantCulture, UiText.WindowsSpecsFormat, edition, version, number, patch);
    }

    /// <summary>复制成功后直接打开模板。未复制时先提醒用户，取消就不打开网页。返回需要显示的打开错误。</summary>
    internal static string? Report(string? specifications, Action<string> copy, Func<string, bool> continueWithoutCopy,
        Action<string> open)
    {
        string? warning = null;
        if (string.IsNullOrWhiteSpace(specifications)) warning = UiText.WindowsSpecsMissing;
        else
        {
            try { copy(specifications); }
            catch (Exception ex) when (ex is ExternalException or ThreadStateException or SecurityException)
            {
                warning = UiText.WindowsSpecsCopyFailed;
            }
        }
        if (warning != null && !continueWithoutCopy(warning)) return null;

        try { open(FormUrl); }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException or
                                      UnauthorizedAccessException or NotSupportedException or SecurityException)
        {
            return string.Format(warning == null ? UiText.FeedbackCopiedNoBrowser : UiText.FeedbackNoBrowser, FormUrl);
        }
        return null;
    }
}
