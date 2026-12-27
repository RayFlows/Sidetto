// 文件职责：用临时图标、内存管道和离屏列表验证独立账户缩略图及额外只读项，不启动外部进程。
using System.Drawing.Imaging;
using System.Text.Json;

namespace Sidetto.App.Tests;

public sealed partial class AccountHomeTests
{
    /// <summary>两条同名登记只能按原始行号取图标。主桌面收不到路径，过期编号不能读取新快照或写入全机项。</summary>
    [TestMethod]
    public async Task StartupIconsUseOnlyCurrentSnapshotAndFixedSizePixels()
    {
        var root = Directory.CreateTempSubdirectory("Sidetto.Icon.");
        try
        {
            string path = Path.Combine(root.FullName, "only-in-child.png");
            using (var source = new Bitmap(32, 32))
            {
                using (var g = Graphics.FromImage(source)) g.Clear(Color.MediumSeaGreen);
                source.Save(path, ImageFormat.Png);
            }
            // 只读取本次构建随测试复制的程序图标资源，不执行程序。
            var own = new StartupEntry("CurrentUser", "Technical", "Run (Registry64)",
                Path.Combine(AppContext.BaseDirectory, "Sidetto.exe"), Fingerprint: "original",
                DisplayName: "Sample", WindowsEnabled: true);
            var common = new StartupEntry("LocalMachine", "Sample", "Run (Registry32)", path,
                ReadOnlyReason: UiText.SharedEntry, WindowsEnabled: false);
            var worker = new StartupProfileCommands(() => [own], _ => Assert.Fail(), () => throw new AssertFailedException(),
                () => { }, () => [common]);
            var scan = new StartupProfileCommand(StartupProfileAction.Scan, 0, []);
            var reply = worker.Execute(scan);
            Assert.IsFalse(JsonSerializer.Serialize(reply).Contains("only-in-child"));
            var entries = reply.Entries(scan);
            Assert.AreEqual("Sample", entries[0].Name);
            Assert.AreEqual(entries[0].Name, entries[1].Name);
            Assert.AreEqual(false, entries[1].WindowsEnabled);
            Assert.IsTrue(IndependentStartupTool.IsAdditional(entries[1]));
            Assert.IsNull(entries[1].IconPath);
            Assert.AreEqual("0", new StartupRuleBatch(entries, false).Candidates.Single().Fingerprint);
            Assert.Throws<InvalidDataException>(() => worker.Execute(new(StartupProfileAction.Disable, 1, [1])));
            Assert.Throws<InvalidDataException>(() => (reply.Items![1] with { Identified = true }).ToEntry(1));
            Assert.Throws<InvalidDataException>(() => (reply.Items![1] with { Detail = path }).ToEntry(1));
            var icon = new StartupProfileCommand(StartupProfileAction.Icon, 1, [1]);
            var app = worker.ReadIcon(icon with { Rows = [0] });
            Assert.HasCount(StartupIcon.Bytes, app);
            Assert.IsTrue(app.Any(value => value != 0));
            Assert.IsEmpty(worker.ReadIcon(icon with { Rows = [0, 1] }));
            Assert.IsEmpty(worker.ReadIcon(icon with { Rows = [-1] }));
            Assert.IsEmpty(worker.ReadIcon(icon with { Rows = [2] }));
            using var stream = new MemoryStream();
            await StartupProfilePipe.WriteAsync(stream, worker.ReadIcon(icon), default);
            stream.Position = 0;
            var pixels = await StartupProfilePipe.ReadAsync<byte[]>(stream, default, StartupIcon.Bytes * 4 / 3 + 2);
            using var bitmap = StartupIcon.FromPixels(pixels);
            Assert.IsNotNull(bitmap);
            Assert.AreEqual(Color.MediumSeaGreen.ToArgb(), bitmap.GetPixel(24, 24).ToArgb());
            Assert.IsNull(StartupIcon.FromPixels(pixels[1..]));
            Assert.IsNull(StartupIcon.FromPixels([.. pixels, 0]));
            Assert.AreEqual(2, worker.Execute(scan with { Revision = 1 }).Revision);
            Assert.IsEmpty(worker.ReadIcon(icon));
            File.Delete(path);
            Assert.IsEmpty(worker.ReadIcon(icon with { Revision = 2 }));
        }
        finally { root.Delete(true); }
    }

    /// <summary>排序后按屏幕上的实际行绘制，折叠的只读项不预读，展开也不应沿用相邻行的图标。</summary>
    [STATestMethod]
    public void StartupIconsFollowOriginalIndexesAfterSortingAndExpanding()
    {
        using var page = new PaperScrollPage { Size = new(620, 450) };
        using var hints = new ToolTip();
        var list = new StartupAppList(page, page.Font, page.Font, hints, _ => Assert.Fail());
        page.SetPageContent(list);
        page.CreateControl();
        var requested = new List<int>();
        list.Render([new("Startup", "Zulu", "StartupFolder"), new("CommonStartup", "Beta", "StartupFolder",
            ReadOnlyReason: UiText.SharedEntry), new("Startup", "Alpha", "StartupFolder")], index =>
        {
            requested.Add(index);
            return Task.FromResult<Bitmap?>(null);
        });
        void Paint(string name)
        {
            var row = All(list).OfType<StartupAppRow>().Single(c => c.Text == name);
            using var image = new Bitmap(row.Width, row.Height);
            row.DrawToBitmap(image, row.ClientRectangle);
        }
        Paint("Alpha");
        Paint("Zulu");
        CollectionAssert.AreEqual(new[] { 2, 0 }, requested);
        Button(page, string.Format(UiText.ShowReadOnly, 1)).PerformClick();
        Paint("Beta");
        CollectionAssert.AreEqual(new[] { 2, 0, 1 }, requested);
    }
}
