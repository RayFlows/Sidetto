/*
 * 文件职责：让桌面程序、子会话代理和独立修复工具使用同一份语言偏好。
 * 只切换界面资源。日期、数字以及 Windows 接口继续按各自原有的格式处理。
 */
using Microsoft.Win32;
using System.Globalization;
using System.Security;

namespace Sidetto;

internal static class DisplayLanguage
{
    internal const string SystemDefault = "system", Chinese = "zh-CN", English = "en-US";
    private const string ValueName = "DisplayLanguage";
    private static readonly CultureInfo WindowsLanguage = CultureInfo.CurrentUICulture;
    internal static bool IsEnglish => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "en";

    /// <summary>已保存的选择优先，旧版用户沿用中文。首次运行读取安装向导的选择，源码运行时跟随系统。</summary>
    internal static string Read(string path, string? legacy = null, bool initialize = false, string? registration = null)
    {
        try
        {
            using var current = Registry.CurrentUser.OpenSubKey(path);
            if (current?.GetValue(ValueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames)
                is string saved and (Chinese or English or SystemDefault)) return saved;
            using var previous = legacy == null ? null : Registry.CurrentUser.OpenSubKey(legacy);
            string choice = current?.ValueCount > 0 || previous?.ValueCount > 0 ? Chinese : InitialChoice(registration);
            if (initialize) Save(path, choice);
            return choice;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            return SystemDefault;
        }
    }

    /// <summary>只认首次安装记录的语言。更新或修复时向导使用的语言可能已经变了。</summary>
    private static string InitialChoice(string? registration)
    {
        if (registration == null) return SystemDefault;
        using var install = Registry.LocalMachine.OpenSubKey(registration) ?? Registry.CurrentUser.OpenSubKey(registration);
        return install?.GetValue("SidettoInitialLanguage", null, RegistryValueOptions.DoNotExpandEnvironmentNames) switch
        {
            "en" => English,
            "zhcn" => Chinese,
            _ => SystemDefault
        };
    }

    /// <summary>仅保存确认过的选项，当前连接继续使用窗口启动时的语言。</summary>
    internal static bool Save(string path, string choice)
    {
        if (choice is not (Chinese or English or SystemDefault)) return false;
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(path);
            key.SetValue(ValueName, choice, RegistryValueKind.String);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            return false;
        }
    }

    /// <summary>繁体和简体中文系统均用简体，其他系统使用英文。</summary>
    internal static string Resolve(string choice, CultureInfo windows) => choice switch
    {
        Chinese or English => choice,
        _ => windows.TwoLetterISOLanguageName == "zh" ? Chinese : English
    };

    /// <summary>用覆盖界面语言前的系统值判断，切换到相同语言时只保存偏好。</summary>
    internal static bool ChangesInterface(string choice) =>
        Resolve(choice, WindowsLanguage) != CultureInfo.CurrentUICulture.Name;

    /// <summary>在创建窗口及后台工作线程前设置语言，保留 Windows 当前的地区格式。</summary>
    internal static void Apply(string choice)
    {
        var language = CultureInfo.GetCultureInfo(Resolve(choice, WindowsLanguage));
        CultureInfo.DefaultThreadCurrentUICulture = language;
        CultureInfo.CurrentUICulture = language;
    }
}
