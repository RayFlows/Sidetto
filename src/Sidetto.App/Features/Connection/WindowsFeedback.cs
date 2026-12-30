/*
 * 文件职责：给故障反馈准备 Windows 版本、发行版本与完整内部版本号。
 * 隐私边界：环境检查只展示这三项，用户点击版本文字时才复制。
 */
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security;
using Microsoft.Win32;

namespace Sidetto.App;

internal sealed record WindowsFeedback(string Specifications, Version Version)
{
    /// <summary>沿用后台 WMI 的产品名与运行中的内部版本号。补丁修订号不可用时不猜测，也不影响环境检查。</summary>
    internal static WindowsFeedback? Read(string edition, Version? running)
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            if (key == null) return null;
            object? Read(string field) => key.GetValue(field, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            // 旧系统尚无 DisplayVersion。较新系统的 ReleaseId 可能始终为 2009。
            var release = Read("DisplayVersion") ?? (running is { Build: < 19042 } ? Read("ReleaseId") : null);
            return Create(edition, running, release, Read("CurrentBuildNumber"), Read("UBR"));
        }
        catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }

    /// <summary>只拼接已核对的字段。更新等待重启时不把新系统的修订号附到旧版本上。</summary>
    internal static WindowsFeedback? Create(string edition, Version? running, object? release, object? build, object? revision)
    {
        if (running is not { Build: > 0 } || build is not string number ||
            number != running.Build.ToString(CultureInfo.InvariantCulture) || revision is not int patch || patch < 0 ||
            string.IsNullOrWhiteSpace(edition) || edition.Any(char.IsControl)) return null;
        if (release is not string { Length: 4 } version ||
            !(version.All(char.IsAsciiDigit) || (char.IsAsciiDigit(version[0]) && char.IsAsciiDigit(version[1]) &&
              version[2] == 'H' && version[3] is '1' or '2'))) return null;
        return new(string.Format(CultureInfo.InvariantCulture, UiText.WindowsSpecsFormat, edition, version, number, patch),
            new Version(running.Major, running.Minor, running.Build, patch));
    }

    /// <summary>写入剪贴板后返回行内提示，剪贴板被占用时允许再次点击。</summary>
    internal static string Copy(string specifications, Action<string> copy)
    {
        try
        {
            copy(specifications);
            return UiText.WindowsSpecsCopied;
        }
        catch (Exception ex) when (ex is ExternalException or ThreadStateException or SecurityException)
        {
            return UiText.WindowsSpecsCopyFailed;
        }
    }
}
