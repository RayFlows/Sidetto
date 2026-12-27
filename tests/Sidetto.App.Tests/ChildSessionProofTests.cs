// 文件职责：用模拟归属和临时本机管道核验助手、鼠标和启动项的授权范围；只读嵌入文件元数据，不执行代理。
using System.Diagnostics;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Principal;
using Sidetto.Core.Sessions;
using Sidetto.SessionIdentity;

namespace Sidetto.App.Tests;

[TestClass]
public sealed class ChildSessionProofTests
{
    /// <summary>归属正确也要比对数据端实际进程。另一个主程序提供的会话判定不能用于当前鼠标通道。</summary>
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void MouseProofMustComeFromTheDataServer(bool sameProcess)
    {
        using var process = Process.GetCurrentProcess();
        using var user = WindowsIdentity.GetCurrent();
        string channel = $"Sidetto.Test.Proof.{Guid.NewGuid():N}";
        using var broker = new ChildSessionBroker(channel, () => (uint)process.SessionId);
        uint expected = sameProcess ? (uint)process.Id : uint.MaxValue;
        Assert.AreEqual(sameProcess, ChildSessionProof.Ask(channel, sid => sid == user.User?.Value, expectedServer: expected));
    }

    /// <summary>用内存等待模拟未返回的 Windows 归属查询。关闭立即撤销令牌，不等待查询完成。</summary>
    [TestMethod]
    public async Task RetiringBrokerRevokesPendingDecisionWithoutWaitingForWindows()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken decision = default;
        var broker = new ChildSessionBroker(stop => { decision = stop; return release.Task; });
        try
        {
            await Task.Run(broker.Dispose).WaitAsync(TimeSpan.FromSeconds(2));
            Assert.IsTrue(decision.IsCancellationRequested);
            Assert.IsFalse(release.Task.IsCompleted);
            broker.Dispose();
        }
        finally { release.TrySetResult(); }
    }

    private sealed class Inspector : ISessionInspector
    {
        internal SessionSnapshot? Child = FakeAccounts.Child with { ConnectionState = SessionConnectionState.Active, IsLocked = false };
        internal bool Failure;
        public SessionSnapshot GetCurrentSession() => FakeAccounts.Main;
        public SessionSnapshot? TryGetChildSession() => Failure ? throw new UnauthorizedAccessException() : Child;
        public bool IsChildSessionsEnabled() => true;
    }

    /// <summary>首次核验绑定真实会话，换号或换账户不能继承；查询失败后不复用上一次成功的结果。</summary>
    [TestMethod]
    public void DecisionFollowsTheVerifiedChildAndOriginalAccountOnly()
    {
        var independent = new LoginAccount("Second", "standard", "test");
        var local = new FakeAccounts { ChildSid = independent.Sid };
        local.Accounts.Add(independent);
        var inspector = new Inspector();
        var proof = new ChildSessionOwner(local, inspector, independent, null);
        var child = inspector.Child!;
        Assert.AreEqual(child.Id.Value, proof.Check());
        inspector.Child = child with { Id = new(7) };
        Assert.IsNull(proof.Check());
        inspector.Child = child with { StateQueryError = 5 };
        Assert.IsNull(proof.Check());
        inspector.Child = child with { ConnectionState = SessionConnectionState.Unknown };
        Assert.IsNull(proof.Check());
        inspector.Child = FakeAccounts.Child;
        Assert.IsNull(proof.Check());
        inspector.Child = child;
        inspector.Failure = true;
        Assert.IsNull(proof.Check());
        inspector.Failure = false;
        local.ChildSid = local.Desktop.Sid;
        Assert.IsNull(proof.Check());
        local.ChildSid = independent.Sid;
        local.InvalidSid = independent.Sid;
        Assert.IsNull(proof.Check());
        local.InvalidSid = null;
        Assert.AreEqual(child.Id.Value, proof.Check());
        local.Accounts.Clear();
        Assert.IsNull(proof.Check());
    }

    /// <summary>已有会话重连时必须沿用确认的编号。仅有账户登记或上次选择，不能判定一次普通登录为子会话。</summary>
    [TestMethod]
    public void ReconnectRequiresTheExpectedSessionEvenBeforeTheFirstRequest()
    {
        var account = new LoginAccount("Second", "standard", "test");
        var local = new FakeAccounts { ChildSid = account.Sid, SelectedSid = account.Sid };
        local.Accounts.Add(account);
        var inspector = new Inspector();
        var proof = new ChildSessionOwner(local, inspector, account, new SessionId(7));
        Assert.IsNull(proof.Check());
        inspector.Child = null;
        Assert.IsNull(proof.Check());
        inspector.Child = FakeAccounts.Child with { Id = new(7), ConnectionState = SessionConnectionState.Connected };
        Assert.AreEqual(7u, proof.Check());
    }

    /// <summary>助手的普通权限查询不授权跳过启动项。只匹配登记 SID，拒绝空缺、重复、超额和主桌面自指。</summary>
    [TestMethod]
    public void ChannelsAndRegistrationAreScopedToOneSidAndOnePurpose()
    {
        Assert.AreNotEqual(ChildSessionProof.Channel("s1", true), ChildSessionProof.Channel("s1", false));
        Assert.AreNotEqual(ChildSessionProof.Channel("s1", false), ChildSessionProof.Channel("s2", false));
        string[] valid = ["s1", "First", "s2", "Second"];
        Assert.IsTrue(ChildSessionProof.Registered("owner", "s2", valid));
        Assert.IsFalse(ChildSessionProof.Registered("owner", "Second", valid));
        Assert.IsFalse(ChildSessionProof.Registered("owner", "s1", ["s1", "First", "s2"]));
        Assert.IsFalse(ChildSessionProof.Registered("owner", "s1", ["s1", "First", "s1", "Second"]));
        Assert.IsFalse(ChildSessionProof.Registered("owner", "s1", ["s1", "First", "s2", "FIRST"]));
        Assert.IsFalse(ChildSessionProof.Registered("s1", "s1", valid));
        Assert.IsFalse(ChildSessionProof.Registered("owner", "s1", [.. valid, "s3", "Third"]));
    }

    /// <summary>卸载后的恢复入口只需要系统自带的 Framework，不能依赖主程序或其运行时。</summary>
    [TestMethod]
    public void StartupRecoveryHasNoDependencyOnTheInstalledApplication()
    {
        using var resource = typeof(StartupRegistrations).Assembly.GetManifestResourceStream("Sidetto.StartupGate.exe")!;
        using var image = new MemoryStream();
        resource.CopyTo(image);
        image.Position = 0;
        using var binary = new PEReader(image);
        var metadata = binary.GetMetadataReader();
        var references = metadata.AssemblyReferences.Select(handle => metadata.GetAssemblyReference(handle)).ToArray();
        Assert.IsTrue(references.Any(reference => metadata.GetString(reference.Name) == "mscorlib" && reference.Version.Major == 4));
        Assert.IsFalse(references.Any(reference => metadata.GetString(reference.Name).StartsWith("Sidetto", StringComparison.Ordinal) ||
            metadata.GetString(reference.Name) == "System.Private.CoreLib"));
        var types = metadata.TypeDefinitions.Select(handle => metadata.GetString(metadata.GetTypeDefinition(handle).Name)).ToArray();
        Assert.Contains("PersonalRestore", types);
        Assert.Contains("ChildSessionProof", types);
    }
}
