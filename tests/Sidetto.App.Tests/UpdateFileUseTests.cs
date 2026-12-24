// 文件职责：模拟 Windows Restart Manager 的列表变化，验证更新和修复对文件占用的等待与错误反馈。
namespace Sidetto.App.Tests;

[TestClass]
public sealed class UpdateFileUseTests
{
    /// <summary>每次取样都需扩充列表时，仍保留完整的等待次数，文件释放后可继续更新。</summary>
    [TestMethod]
    public void BufferGrowthDoesNotConsumeTheWaitForFiles()
    {
        int snapshots = 0, waits = 0, allocations = 0;
        int Read(out uint needed, ref uint count, UpdateFileUse.ProcessInfo[]? owners)
        {
            needed = 1;
            if (owners == null) { allocations++; return 234; }
            snapshots++;
            owners[0] = new() { ProcessId = snapshots < 5 ? -123 : Environment.ProcessId };
            count = 1;
            return 0;
        }
        UpdateFileUse.EnsureAvailable(Read, () => waits++);
        Assert.AreEqual(5, snapshots);
        Assert.AreEqual(5, allocations);
        Assert.AreEqual(4, waits);
    }

    /// <summary>持续占用给出占用者，连续列表变化和系统查询错误也必须停止，不能继续覆盖文件。</summary>
    [TestMethod]
    [DataRow(0)]
    [DataRow(234)]
    [DataRow(5)]
    public void AnUnresolvedQueryStopsTheUpdate(int error)
    {
        int calls = 0;
        int Read(out uint needed, ref uint count, UpdateFileUse.ProcessInfo[]? owners)
        {
            calls++;
            needed = 1;
            if (error != 0) return error;
            if (owners == null) return 234;
            owners[0] = new() { ProcessId = -123 };
            count = 1;
            return 0;
        }
        var failure = Assert.Throws<IOException>(() => UpdateFileUse.EnsureAvailable(Read, () => { }));
        if (error == 0) StringAssert.Contains(failure.Message, "-123");
        else if (error == 234) Assert.AreEqual(UiText.FilesChanging, failure.Message);
        Assert.IsLessThanOrEqualTo(10, calls);
    }
}
