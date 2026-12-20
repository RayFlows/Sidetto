/*
 * 文件职责：在不打开远控应用的情况下，检查设置和助手实际绘制的图标。
 */
namespace Sidetto.App.Tests;

[TestClass]
public sealed class RemoteAppIconTests
{
    /// <summary>按不同缩放比例绘制，检查每款应用都有独立的彩色标识，避免又退回相同的单色符号。</summary>
    [STATestMethod]
    [DataRow(20)]
    [DataRow(30)]
    [DataRow(40)]
    public void RemoteApplicationsHaveDistinctArtwork(int side)
    {
        using var uu = RemoteAppIcon.Uu();
        using var toDesk = RemoteAppIcon.ToDesk();
        using var sunlogin = RemoteAppIcon.Sunlogin();
        var images = new List<int[]>();
        foreach (var icon in new[] { uu, toDesk, sunlogin })
        {
            icon.BackColor = Color.White;
            // 先完成 DrawerMetrics 在句柄创建时的测量，再指定本轮要验收的像素尺寸。
            icon.CreateControl();
            icon.Size = new Size(side, side);
            using var bitmap = new Bitmap(side, side);
            icon.DrawToBitmap(bitmap, icon.ClientRectangle);
            Assert.AreEqual(bitmap.Size, icon.ClientSize);
            var pixels = (from y in Enumerable.Range(0, side)
                          from x in Enumerable.Range(0, side)
                          select bitmap.GetPixel(x, y)).ToArray();
            Assert.IsGreaterThan(side * side / 8, pixels.Count(c => c.GetSaturation() > 0.7f));
            int[] colors = pixels.Select(c => c.ToArgb()).ToArray();
            Assert.IsFalse(images.Any(previous => previous.SequenceEqual(colors)));
            images.Add(colors);

            icon.Enabled = false;
            icon.DrawToBitmap(bitmap, icon.ClientRectangle);
            var gray = (from y in Enumerable.Range(0, side)
                        from x in Enumerable.Range(0, side)
                        select bitmap.GetPixel(x, y)).ToArray();
            Assert.IsTrue(gray.All(c => c.R == c.G && c.G == c.B));
            Assert.IsGreaterThan(side * side / 8, gray.Count(c => c.R < 240));
        }
    }
}
