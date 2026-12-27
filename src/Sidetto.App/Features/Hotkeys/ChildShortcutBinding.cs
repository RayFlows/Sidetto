/*
 * 文件职责：管理同一子会话内的快捷键订阅，按组合分别回报注册结果。
 * 线程约定：宿主在界面线程同步订阅，代理通知切回同一消息循环后再次核对订阅身份。
 * 失败处理：保留失败的绑定，避免焦点轮询不断重试；换键或重新连接时允许重试。
 */
using Sidetto.Input;
using Sidetto.Windows.RemoteDesktop;

namespace Sidetto.App;

/// <summary>一条订阅只能属于一个已核验的会话和一组按键。</summary>
internal sealed class ChildShortcutBinding
{
    internal delegate Task Listen(SessionInputTarget target, IReadOnlyList<Keys> chords, Action<Keys> pressed,
        Action<IReadOnlyList<Keys>> ready, CancellationToken token);
    private readonly Listen _listen;
    private readonly Func<SessionInputTarget?> _receiver;
    private (SessionInputTarget, Keys, Keys, Keys)? _binding;
    private CancellationTokenSource? _stop;

    internal IReadOnlyList<Keys> Registered { get; private set; } = [];
    internal string? Error { get; private set; }
    internal event Action<Keys>? Pressed;
    internal event Action? ErrorChanged;

    /// <summary>按键送达时再次读取焦点所在的可操作目标。默认使用库的代理，验收可替换为受控的通知源。</summary>
    internal ChildShortcutBinding(Func<SessionInputTarget?> receiver, Listen? listen = null)
    {
        _receiver = receiver;
        _listen = listen ?? ((target, keys, pressed, ready, token) => ChildSessionShortcut.ListenManyAsync(
            target.Session, keys, pressed, ready, token, target.Agent()));
    }

    /// <summary>目标、按键未变化时不重复注册。没有已核验目标或组合已禁用时立即撤销。</summary>
    internal void Sync(SessionInputTarget? target, Keys settings, Keys watch = Keys.None, Keys mouse = Keys.None)
    {
        if (target is not { } session || (settings | watch | mouse) == Keys.None)
        {
            Stop();
            return;
        }
        if (_binding == (session, settings, watch, mouse)) return;
        Stop();
        _binding = (session, settings, watch, mouse);
        _ = ListenAsync(session, new[] { settings, watch, mouse }.Where(key => key != Keys.None).ToArray());
    }

    /// <summary>对每次实际注册分配独立的取消范围，防止旧消息在相同组合重新注册后生效。</summary>
    private async Task ListenAsync(SessionInputTarget target, Keys[] keys)
    {
        using var stop = new CancellationTokenSource();
        _stop = stop;
        try
        {
            var ui = SynchronizationContext.Current ?? throw new InvalidOperationException(UiText.NoMessageLoop);
            await _listen(target, keys,
                key => ui.Post(_ =>
                {
                    // 失焦、观看或切换账户后，即便下一次订阅轮询尚未执行，也要丢弃旧通知。
                    if (_stop == stop && Registered.Contains(key) && _receiver() == target) Pressed?.Invoke(key);
                }, null),
                active => ui.Post(_ =>
                {
                    if (_stop != stop) return;
                    Registered = active;
                    var missing = keys.Except(active).Select(SettingsHotkey.Describe).ToArray();
                    if (missing.Length == 0) return;
                    Error = string.Format(UiText.ShortcutInUse, string.Join(UiText.ListSeparator, missing));
                    ErrorChanged?.Invoke();
                }, null), stop.Token);
        }
        catch (Exception ex)
        {
            if (_stop != stop) return;
            Registered = [];
            Error = string.Format(UiText.ShortcutUnavailable, ex.Message);
            ErrorChanged?.Invoke();
        }
        finally { if (_stop == stop) _stop = null; }
    }

    /// <summary>先撤销已排队通知的资格，再请求代理取消，最后清除上次失败提示。</summary>
    internal void Stop()
    {
        _binding = null;
        Registered = [];
        var stop = _stop;
        _stop = null;
        stop?.Cancel();
        if (Error == null) return;
        Error = null;
        ErrorChanged?.Invoke();
    }
}
