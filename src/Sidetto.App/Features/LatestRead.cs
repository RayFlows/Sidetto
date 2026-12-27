// 文件职责：在调用线程合并重复请求，只把无界面依赖的读取交给后台。过期结果和错误都不回写。
namespace Sidetto.App;

internal sealed class LatestRead<T> where T : class
{
    private int _generation;
    private bool _reading;
    private Func<T>? _next;

    /// <summary>注销、换账户或页面销毁后，未返回的结果及待执行的读取一并作废。</summary>
    internal void Invalidate()
    {
        _generation++;
        _next = null;
    }

    /// <summary>并发时折叠普通轮询。显式刷新将排队的操作替换为最新委托，首个调用接收最终结果。</summary>
    internal async Task<T?> ReadAsync(Func<T> read, bool refresh = false)
    {
        if (_reading)
        {
            if (refresh)
            {
                _generation++;
                _next = read;
            }
            return null;
        }
        _reading = true;
        try
        {
            while (true)
            {
                int generation = _generation;
                try
                {
                    var result = await Task.Run(read);
                    if (generation == _generation) return result;
                }
                catch (Exception) when (generation != _generation) { /* 已切换目标，旧错误不属于这个页面。 */ }
                if (_next == null) return null;
                read = _next;
                _next = null;
            }
        }
        finally { _reading = false; }
    }
}
