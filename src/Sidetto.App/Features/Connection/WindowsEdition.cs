/*
 * 文件名称：WindowsEdition.cs
 * 文件职责：读取本机 Windows 的本地化名称和版本标识，为首页选择兼容性提示。
 * 判断边界：按本机子会话的实测结果提示，不用于决定能否登录，也不依赖系统显示语言。
 */
using System.Management;
using Microsoft.Win32;

namespace Sidetto.App;

internal enum EditionMark { Unknown, Desktop, DesktopServer }

internal sealed record WindowsEdition(string Name, EditionMark Mark, WindowsFeedback? Feedback = null)
{
    // #46：同一台 25H2 虚拟机上 26200.9457 被拒、26200.9974 成功。后者仅用作提示的分界。
    private static readonly Version SeparateAccountSample = new(10, 0, 26200, 9974);

    internal bool SupportsDesktopAccount => Mark is EditionMark.Desktop or EditionMark.DesktopServer;
    internal bool SupportsSeparateAccount => Mark == EditionMark.Desktop && Feedback?.Version >= SeparateAccountSample;

    /// <summary>一次查询取得名称、产品 SKU 与系统版本。服务器另核实是否安装桌面体验。</summary>
    internal static WindowsEdition? Read()
    {
        using ManagementObjectSearcher query = new(@"root\CIMV2",
            "SELECT Caption, OperatingSystemSKU, ProductType, Version FROM Win32_OperatingSystem");
        query.Options.Timeout = TimeSpan.FromSeconds(4);
        using ManagementObjectCollection rows = query.Get();
        foreach (ManagementBaseObject row in rows)
        {
            using (row)
            {
                string? name = (row["Caption"] as string)?.Trim();
                if (string.IsNullOrEmpty(name)) continue;
                const string vendor = "Microsoft ";
                if (name.StartsWith(vendor, StringComparison.OrdinalIgnoreCase)) name = name[vendor.Length..];
                uint? type = row["ProductType"] as uint?;
                bool desktopServer = type is 2 or 3 && Registry.GetValue(
                    @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion",
                    "InstallationType", null) as string == "Server";
                Version.TryParse(row["Version"] as string, out Version? version);
                uint? sku = row["OperatingSystemSKU"] as uint?;
                if (DisplayLanguage.IsEnglish && type == 1) name = EnglishCaption(name, sku);
                return new(name, Classify(version, type, sku, desktopServer), WindowsFeedback.Read(name, version));
            }
        }
        return null;
    }

    /// <summary>WMI 返回系统本身的显示语言。已知桌面版本按产品编号显示英文名称，特殊版本保留原名。</summary>
    internal static string EnglishCaption(string caption, uint? sku)
    {
        if (!caption.StartsWith("Windows 10 ", StringComparison.Ordinal) &&
            !caption.StartsWith("Windows 11 ", StringComparison.Ordinal)) return caption;
        string? edition = sku switch
        {
            0x65 => "Home", 0x62 => "Home N", 0x64 => "Home Single Language",
            0x30 => "Pro", 0x31 => "Pro N",
            0xA1 => "Pro for Workstations", 0xA2 => "Pro N for Workstations",
            0xA4 => "Pro Education", 0xA5 => "Pro Education N",
            0x79 => "Education", 0x7A => "Education N",
            0x04 => "Enterprise", 0x1B => "Enterprise N",
            _ => null
        };
        return edition == null ? caption : caption[..11] + edition;
    }

    /// <summary>按 Win32_OperatingSystem 的数字字段匹配 Windows 10/11 桌面系列及现代桌面体验服务器。
    /// 未列入的产品不猜测，尤其不能把其他 Core 产品误当作家庭版。</summary>
    internal static EditionMark Classify(Version? version, uint? type, uint? sku, bool desktopServer)
    {
        if (version is not { Major: 10, Minor: 0 }) return EditionMark.Unknown;
        if (type is 2 or 3) return desktopServer ? EditionMark.DesktopServer : EditionMark.Unknown;
        if (type != 1) return EditionMark.Unknown;
        return sku switch
        {
            // 家庭版也有成功样本。本机子会话与接收其他电脑的远程桌面连接是两回事。
            0x62 or 0x63 or 0x64 or 0x65 => EditionMark.Desktop,
            // 专业版、工作站专业版、专业教育版及相应的 N 版。
            0x30 or 0x31 or 0xA1 or 0xA2 or 0xA4 or 0xA5 => EditionMark.Desktop,
            // 教育版；企业版、评估版、长期服务版以及对应的 N 版。
            0x79 or 0x7A or 0x04 or 0x1B or 0x48 or 0x54 or 0x7D or 0x7E or 0x81 or 0x82 => EditionMark.Desktop,
            _ => EditionMark.Unknown,
        };
    }
}
