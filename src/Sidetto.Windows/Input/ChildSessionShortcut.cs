/*
 * 文件职责：在已连接的本机子会话收取指定系统热键的通知。
 * 不读取普通键盘输入。代理有独立生命周期，取消订阅会关闭管道并归还子会话内的热键。
 */
using Sidetto.Core.Sessions;
using Sidetto.Core.Platform.Windows;
using Sidetto.Windows.Processes;

namespace Sidetto.Windows.RemoteDesktop;

/// <summary>让宿主能响应已被 RDP 送入子会话的快捷键。</summary>
public static class ChildSessionShortcut
{
    /// <summary>核验目标后在后台建立订阅。注册成功时调用 ready，每次触发调用 pressed，均在后台线程上执行。</summary>
    public static Task ListenAsync(SessionId target, Keys shortcut, Action pressed, Action ready, CancellationToken token) =>
        ListenManyAsync(target, [shortcut], _ => pressed(), _ => ready(), token);

    /// <summary>一次订阅一到三个不同的组合。就绪回调列出实际注册成功的组合，按键回调只通知其中的一项。</summary>
    public static Task ListenManyAsync(SessionId target, IReadOnlyList<Keys> shortcuts, Action<Keys> pressed,
        Action<IReadOnlyList<Keys>> ready, CancellationToken token) =>
        ListenManyAsync(target, shortcuts, pressed, ready, token, null);

    /// <summary>独立账户必须携带本次核验目标，注册失败时不得以主桌面账户重试。</summary>
    internal static Task ListenManyAsync(SessionId target, IReadOnlyList<Keys> shortcuts, Action<Keys> pressed,
        Action<IReadOnlyList<Keys>> ready, CancellationToken token, IndependentSessionTarget? independent)
    {
        if (shortcuts.Count is < 1 or > 3 || shortcuts.Contains(Keys.None) ||
            shortcuts.Distinct().Count() != shortcuts.Count)
            throw new ArgumentException(UiText.ShortcutKeys, nameof(shortcuts));
        Keys[] snapshot = shortcuts.ToArray();
        return Task.Run(async () =>
        {
            WindowsChildSessionProcessLauncher.ValidateTargetChildSession(new WindowsSessionInspector(), target);
            await new WindowsTaskSchedulerChildSessionProcessStarter().ListenShortcutAsync(target, snapshot, pressed, ready, token, independent);
        }, token);
    }
}
