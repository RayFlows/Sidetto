// 文件职责：独立代理只接受绑定的子会话与用户，每次交付都要求宿主重新核对安装和账户归属。
using System.Security.Principal;
using Sidetto.Core.Processes;
using Sidetto.Core.Sessions;

namespace Sidetto.Windows.Processes;

internal sealed class IndependentSessionTarget(SecurityIdentifier user, Func<uint?> verifyOwner)
{
    internal SecurityIdentifier User { get; } = user;

    /// <summary>独立输入代理只能订阅快捷键或发送鼠标位移，两种模式均禁止附带其他请求。</summary>
    internal void Require(SessionAgentLaunchRequest request, bool hostElevated, SecurityIdentifier? host)
    {
        if (request.ExpectedSessionId <= 0 || !(request.IsMouseOnly || request.IsShortcutOnly))
            throw new ChildProcessLaunchException("IndependentAgentOperation", UiText.PipeIdentityError);
        RequireOwner(new((uint)request.ExpectedSessionId), hostElevated, host);
    }

    /// <summary>投递和握手结束时分别核验。普通权限宿主或未核实目标不能借用独立账户的身份。</summary>
    internal void RequireOwner(SessionId session, bool hostElevated, SecurityIdentifier? host)
    {
        if (!hostElevated || host == null || User == host || !User.IsAccountSid() ||
            session.Value is 0 or > int.MaxValue || verifyOwner() != session.Value)
            throw new ChildProcessLaunchException("IndependentAgentOwner", UiText.OwnerMismatch);
    }
}
