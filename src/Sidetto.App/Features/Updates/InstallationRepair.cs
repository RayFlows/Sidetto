/*
 * 文件职责：核对本机安装与同一版本的签名清单。检查只读，修复交给同版本的完整安装包。
 * 检查范围：固定的程序、字体和许可文件，不枚举用户文件，不跟随目录或文件链接。
 */
using Microsoft.Win32;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace Sidetto.App;

internal sealed record InstalledFile(string Path, long Size, string Sha256);
internal sealed record InstallManifest(string Kind, string Version, string Architecture, string Build,
    string Installer, long Size, string Sha256, InstalledFile[] Files);

internal sealed partial class SignedProjectFeed
{
    // 与 Test-PublishLayout.ps1 的 Sidetto 正式负载一致。清单不能自行指定额外的本机路径。
    private static readonly string[] InstalledPaths =
    [
        "Sidetto.exe", "Sidetto.Assistant.exe", "Sidetto.SessionAgent.exe", "Sidetto.Updater.exe",
        "Artwork/Fonts/HarmonyOS_Sans_SC_Regular.ttf", "Artwork/Fonts/HarmonyOS_Sans_SC_Bold.ttf",
        "Artwork/Fonts/LICENSE_Fonts.txt", "Licenses/Sidetto-LICENSE.txt", "Licenses/UpdateSources.txt"
    ];

    /// <summary>只请求正在运行的版本。站点不可用与本地文件损坏分开报告。</summary>
    internal async Task<byte[]> ReadManifestAsync(ReleaseVersion version, CancellationToken token) =>
        await ReadAsync($"v2/manifests/{version.Text}", token).ConfigureAwait(false)
            ?? throw new IOException(UiText.ManifestUnavailable);

    /// <summary>检查清单的签名、版本、平台、安装包和文件集合，包括重复项与缺项。</summary>
    internal InstallManifest VerifyManifest(byte[] signed, ReleaseVersion current)
    {
        static bool Digest(string value) => value is { Length: 64 } && Regex.IsMatch(value, @"\A[a-f0-9]+\z");
        var data = OpenSigned<InstallManifest>(signed);
        var remaining = new HashSet<string>(InstalledPaths, StringComparer.Ordinal);
        if (data is not { Kind: "sidetto/v2/manifest", Architecture: "win-x64", Build.Length: 32,
                Size: > 0 and <= 300 * 1024 * 1024, Files: not null } ||
            !Guid.TryParseExact(data.Build, "N", out _) || data.Version != current.Text ||
            data.Installer != ReleaseOffer.InstallerName(current, true) || !Digest(data.Sha256) ||
            data.Files.Length != remaining.Count || data.Files.Any(file =>
                file == null || !remaining.Remove(file.Path) || file.Size <= 0 || !Digest(file.Sha256)))
            throw new InvalidDataException(UiText.ManifestInvalid);
        return data;
    }
}

internal sealed record RepairReport(ReleaseOffer Offer, byte[] SignedManifest, InstallManifest Manifest, string[] Issues)
{
    /// <summary>只复制本次正在运行且通过校验的入口。主程序和更新器任一缺失时都能从另一边修复。</summary>
    internal RepairTicket Ticket(string host)
    {
        string name = Path.GetFileName(host);
        if (name is not ("Sidetto.exe" or "Sidetto.Updater.exe")) throw new InvalidOperationException(UiText.RepairEntryError);
        return new(Manifest.Files.Single(f => f.Path == name).Sha256, SignedManifest);
    }
}

internal static class InstallationRepair
{
    /// <summary>检查和安装前分别读取一次，防止检查期间发生卸载、目录变更或升级。</summary>
    internal static string RegisteredDirectory(ReleaseVersion current, string registration = DesktopRestart.UninstallKey)
    {
        using var key = DesktopRestart.OpenInstallation(registration);
        string root = AppContext.BaseDirectory;
        if (key?.GetValue("DisplayVersion") as string != current.Text ||
            !DesktopRestart.IsInstalledDirectory(key.GetValue("InstallLocation") as string, root))
            throw new InvalidOperationException(UiText.RepairLocation);
        return root;
    }

    /// <summary>检查本机这份安装，不跟随最新版或测试版渠道切换版本。</summary>
    internal static async Task<RepairReport> CheckAsync(ReleaseUpdateFeed feed, string root, CancellationToken token)
    {
        var project = feed.ProjectFeed ?? throw new InvalidOperationException(UiText.OnlineRepairMissing);
        var current = feed.Current;
        var signed = await project.ReadManifestAsync(current, token).ConfigureAwait(false);
        var data = project.VerifyManifest(signed, current);
        var issues = await InspectAsync(root, data, token).ConfigureAwait(false);
        var offer = feed.RepairOffer(data);
        return new(offer, signed, data, issues);
    }

    /// <summary>逐个检查固定路径。只有确实缺失或摘要不同才建议重装，遇到访问错误时保留原文件。</summary>
    internal static async Task<string[]> InspectAsync(string root, InstallManifest data, CancellationToken token)
    {
        var issues = new List<string>();
        token.ThrowIfCancellationRequested();
        RejectLink(root);
        foreach (var entry in data.Files)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                string path = root;
                foreach (string part in entry.Path.Split('/'))
                {
                    path = Path.Combine(path, part);
                    RejectLink(path);
                }
                await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
                    65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
                if (file.Length != entry.Size ||
                    Convert.ToHexStringLower(await SHA256.HashDataAsync(file, token).ConfigureAwait(false)) != entry.Sha256)
                    issues.Add(string.Format(UiText.FileMismatch, entry.Path));
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            { issues.Add(string.Format(UiText.MissingFile, entry.Path)); }
        }
        return issues.ToArray();
    }

    /// <summary>遇到链接时停止检查，防止修复时覆盖安装目录之外的文件。</summary>
    private static void RejectLink(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException(string.Format(UiText.RepairLink, path));
    }
}
