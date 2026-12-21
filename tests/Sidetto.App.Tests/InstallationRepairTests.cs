/*
 * 文件职责：用临时签名与合成文件验证同版修复边界，不触碰用户的安装、设置和凭据。
 */
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Sidetto.App.Tests;

[TestClass]
public sealed class InstallationRepairTests
{
    private static readonly ReleaseVersion Current = ReleaseVersion.Parse("1.2.3-beta.4")!;
    private static readonly string Hash = Convert.ToHexStringLower(SHA256.HashData(new byte[] { 1 }));

    /// <summary>每项只有一个字节，可区分长度不同与长度相同但摘要不同。</summary>
    private static InstallManifest Sample() => new("sidetto/v2/manifest", Current.Text, "win-x64",
        Guid.NewGuid().ToString("N"), ReleaseOffer.InstallerName(Current, true), 1, Hash,
        new[] { "Sidetto.exe", "Sidetto.Updater.exe", "Sidetto.SessionAgent.exe", "Sidetto.Assistant.exe", "Licenses/Sidetto-LICENSE.txt",
         "Licenses/UpdateSources.txt", "Artwork/Fonts/LICENSE_Fonts.txt", "Artwork/Fonts/HarmonyOS_Sans_SC_Bold.ttf",
         "Artwork/Fonts/HarmonyOS_Sans_SC_Regular.ttf" }.Select(path => new InstalledFile(path, 1, Hash)).ToArray());

    /// <summary>本次测试自行签发。清单有合法签名时仍须核对文件集合、平台、包名和当前版本。</summary>
    [TestMethod]
    public void AcceptsOnlyCompleteSignedManifestOfThisBuildVersion()
    {
        using var key = RSA.Create(2048);
        using var client = new HttpClient();
        var feed = new SignedProjectFeed(client, Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()));
        byte[] Sign(InstallManifest manifest)
        {
            byte[] payload = JsonSerializer.SerializeToUtf8Bytes(manifest, JsonSerializerOptions.Web);
            return JsonSerializer.SerializeToUtf8Bytes(new
            {
                payload, signature = key.SignData(payload, HashAlgorithmName.SHA256, RSASignaturePadding.Pss)
            });
        }
        var original = Sample();
        var signed = Sign(original);
        var verified = feed.VerifyManifest(signed, Current);
        CollectionAssert.AreEqual(original.Files, verified.Files);
        var other = ReleaseVersion.Parse("1.2.3")!;
        Assert.Throws<InvalidDataException>(() => feed.VerifyManifest(signed, other));
        signed[^10] ^= 1;
        Assert.Throws<InvalidDataException>(() => feed.VerifyManifest(signed, Current));
        foreach (var invalid in new[] {
            original with { Architecture = "win-arm64" }, original with { Installer = "different.exe" },
            original with { Kind = "sidetto/v1/updates" }, original with { Sha256 = "" },
            original with { Files = original.Files[1..] },
            original with { Files = [original.Files[1], .. original.Files[1..]] },
            original with { Files = [new("../private.txt", 1, Hash), .. original.Files[1..]] }
        }) Assert.Throws<InvalidDataException>(() => feed.VerifyManifest(Sign(invalid), Current));
    }

    /// <summary>只报告清单里的缺失或修改，不碰用户额外保存的文件。文件正被占用时不作损坏判断。</summary>
    [TestMethod]
    public async Task ChecksFilesWithoutMutatingInstallation()
    {
        var root = Directory.CreateTempSubdirectory("Sidetto-Check-");
        try
        {
            var data = Sample();
            foreach (var item in data.Files)
            {
                string path = Path.Combine(root.FullName, item.Path);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllBytes(path, [1]);
            }
            string extra = Path.Combine(root.FullName, "notes.txt");
            File.WriteAllText(extra, "keep");
            async Task<string[]> Check(CancellationToken token = default) =>
                await InstallationRepair.InspectAsync(root.FullName, data, token);
            Assert.IsEmpty(await Check());
            string app = Path.Combine(root.FullName, "Sidetto.exe");
            File.WriteAllBytes(app, [2]);
            File.Delete(Path.Combine(root.FullName, "Sidetto.Updater.exe"));
            File.WriteAllBytes(Path.Combine(root.FullName, "Sidetto.SessionAgent.exe"), []);
            File.Delete(Path.Combine(root.FullName, "Sidetto.Assistant.exe"));
            var issues = await Check();
            Assert.HasCount(4, issues);
            Assert.AreEqual(string.Format(UiText.MissingFile, "Sidetto.Assistant.exe"), issues[3]);
            Assert.AreEqual(string.Format(UiText.FileMismatch, "Sidetto.exe"), issues[0]);
            Assert.AreEqual(string.Format(UiText.MissingFile, "Sidetto.Updater.exe"), issues[1]);
            Assert.AreEqual("keep", File.ReadAllText(extra));
            Assert.AreEqual(2, File.ReadAllBytes(app)[0]);
            using var locked = File.Open(app, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            await Assert.ThrowsAsync<IOException>(() => Check());
            await Assert.ThrowsAsync<OperationCanceledException>(() => Check(new(true)));
        }
        finally { root.Delete(true); }
    }
}
