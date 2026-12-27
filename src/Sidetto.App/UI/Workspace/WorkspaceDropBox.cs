// 文件职责：接收资源管理器的文件和文件夹，按工作区的导入设置显示操作及来源允许的拖放效果。
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace Sidetto.App;

internal sealed class WorkspaceDropBox : Control
{
    private const int WmDropFiles = 0x0233;
    private const int WmCopyData = 0x004A;
    private const int WmCopyGlobalData = 0x0049;
    private const uint MsgFltAllow = 1;
    private readonly Font _titleFont;
    private readonly Font _hintFont;
    private readonly bool _useOleDrop;
    private WorkspaceImportPreference _preference;
    private bool _hover;
    private bool _busy;

    /// <summary>初始化拖放框样式，默认根据进程权限决定是否启用 OLE 拖放。</summary>
    internal WorkspaceDropBox(Font titleFont, Font hintFont, bool? useOleDrop = null)
    {
        _titleFont = titleFont;
        _hintFont = hintFont;
        // 提权进程若注册 OLE IDropTarget，UIPI 仍会拦截来自普通权限资源管理器的拖放；
        // 此时改用 DragAcceptFiles + WM_DROPFILES 并放行消息。非提权进程保留 OLE 以获得悬停反馈。
        _useOleDrop = useOleDrop ?? !StartupElevation.IsAdministrator();
        AllowDrop = _useOleDrop;
        TabStop = false;
        AccessibleRole = AccessibleRole.StaticText;
        AccessibleName = UiText.WorkspaceDropBoxTitle;
        AccessibleDescription = UiText.WorkspaceDropBoxHint;
        BackColor = PaperFieldSurface.Paper;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw |
            ControlStyles.SupportsTransparentBackColor, true);
        DrawerMetrics.Bind(this, () => Height = LogicalToDeviceUnits(116));
        EnabledChanged += (_, _) => { if (!Enabled) _hover = false; Invalidate(); };
    }

    internal event Action<IReadOnlyList<string>, DragDropEffects, bool>? FilesDropped;

    internal bool Highlighted => _hover;
    internal bool Busy => _busy;
    internal bool AcceptsDrop => !_busy && Enabled;

    /// <summary>同步用户看到的提示和悬停光标；更改设置不会触发导入。</summary>
    internal void SetPreference(WorkspaceImportPreference preference)
    {
        _preference = preference;
        AccessibleDescription = Hint;
        Invalidate();
    }

    private string Hint => _preference switch
    {
        WorkspaceImportPreference.Move => UiText.WorkspaceImportMoveHint,
        WorkspaceImportPreference.Copy => UiText.WorkspaceImportCopyHint,
        _ => UiText.WorkspaceDropBoxHint,
    };

    /// <summary>切换导入状态，忙碌时暂停接收文件并更新提示。</summary>
    internal void SetBusy(bool busy)
    {
        if (_busy == busy) return;
        _busy = busy;
        if (busy) _hover = false;
        // 不用 Enabled=false 表示忙碌：控制可能在建句柄前就进入忙碌状态，
        // 保持 Enabled 让拖放消息/目标保持可用；忙碌时在拖放处理内部忽略数据。
        AccessibleName = busy ? UiText.WorkspaceDropBoxBusy : UiText.WorkspaceDropBoxTitle;
        Invalidate();
    }

    /// <summary>测试/状态检查使用；真实拖拽状态由 OLE DragEnter/DragLeave/Drop 更新。</summary>
    internal void SimulateDragState(bool active)
    {
        _hover = active && AcceptsDrop;
        Invalidate();
    }

    /// <summary>模拟文件悬停并返回当前可用的拖放效果，不触发导入。</summary>
    internal DragDropEffects PreviewDragEffect(IDataObject? data, DragDropEffects allowed)
    {
        var args = new DragEventArgs(data, 0, 0, 0, allowed, DragDropEffects.None);
        UpdateDropEffect(args);
        return args.Effect;
    }

    /// <summary>从 OLE 拖放数据中提取非空路径，数据不可读时返回空列表。</summary>
    internal static IReadOnlyList<string> ExtractPaths(IDataObject? data)
    {
        try
        {
            if (!HasFileDrop(data)) return [];
            return data!.GetData(DataFormats.FileDrop) is string[] files
                ? files.Where(path => !string.IsNullOrWhiteSpace(path)).ToArray()
                : [];
        }
        catch (Exception ex) when (ex is ExternalException or InvalidOperationException or ArgumentException)
        {
            return [];
        }
    }

    /// <summary>检查拖放源能否提供文件列表，查询失败时视为不支持。</summary>
    private static bool HasFileDrop(IDataObject? data)
    {
        try { return data?.GetDataPresent(DataFormats.FileDrop) == true; }
        catch (Exception ex) when (ex is ExternalException or InvalidOperationException or ArgumentException)
        { return false; }
    }

    /// <summary>在进程和指定窗口放行来自较低权限进程的文件拖放消息。</summary>
    private static void AllowCrossIntegrityDrop(nint handle)
    {
        foreach (uint message in new[] { (uint)WmDropFiles, (uint)WmCopyData, (uint)WmCopyGlobalData })
        {
            _ = ChangeWindowMessageFilter(message, MsgFltAllow);
            _ = ChangeWindowMessageFilterEx(handle, message, MsgFltAllow, 0);
        }
    }

    /// <summary>读取 HDROP 中的文件路径，拖放句柄由调用方释放。</summary>
    internal static IReadOnlyList<string> ExtractHDrop(nint hDrop)
    {
        if (hDrop == 0) return [];
        uint count = DragQueryFileW(hDrop, 0xFFFFFFFF, null, 0);
        if (count == 0 || count > 100_000) return [];
        var paths = new List<string>((int)Math.Min(count, 1024));
        for (uint i = 0; i < count; i++)
        {
            uint length = DragQueryFileW(hDrop, i, null, 0);
            if (length == 0) continue;
            var buffer = new System.Text.StringBuilder((int)length + 1);
            if (DragQueryFileW(hDrop, i, buffer, (uint)buffer.Capacity) > 0)
                paths.Add(buffer.ToString());
        }
        return paths;
    }

    /// <summary>调整当前进程的窗口消息过滤规则。</summary>
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool ChangeWindowMessageFilter(uint message, uint flag);

    /// <summary>调整指定窗口的消息过滤规则。</summary>
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool ChangeWindowMessageFilterEx(nint hwnd, uint message, uint action, nint changeFilterStruct);

    /// <summary>启用或停止指定窗口对文件拖放消息的接收。</summary>
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern void DragAcceptFiles(nint hwnd, [MarshalAs(UnmanagedType.Bool)] bool accept);

    /// <summary>查询拖入的文件数量、单个路径长度或完整路径。</summary>
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern uint DragQueryFileW(nint hDrop, uint fileIndex, System.Text.StringBuilder? buffer, uint length);

    /// <summary>释放系统为此次文件拖放分配的句柄。</summary>
    [DllImport("shell32.dll")]
    private static extern void DragFinish(nint hDrop);

    /// <summary>为新窗口句柄注册文件拖放，并按需启用 OLE 拖放目标。</summary>
    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        // 提权窗口必须放行 WM_DROPFILES/WM_COPYDATA/WM_COPYGLOBALDATA 才能接收资源管理器拖入；
        // 非提权窗口同时保留 OLE 目标与 WM_DROPFILES 兜底。
        AllowCrossIntegrityDrop(Handle);
        if (FindForm() is { IsHandleCreated: true } form && form.Handle != Handle)
            AllowCrossIntegrityDrop(form.Handle);
        DragAcceptFiles(Handle, true);
        if (_useOleDrop) AllowDrop = true;
    }

    /// <summary>窗口句柄销毁前停止接收文件拖放消息。</summary>
    protected override void OnHandleDestroyed(EventArgs e)
    {
        if (IsHandleCreated) DragAcceptFiles(Handle, false);
        base.OnHandleDestroyed(e);
    }

    /// <summary>处理 WM_DROPFILES，即使忽略此次拖放也释放句柄。</summary>
    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WmDropFiles)
        {
            IReadOnlyList<string> paths;
            try { paths = AcceptsDrop ? ExtractHDrop(m.WParam) : []; }
            finally { DragFinish(m.WParam); }
            m.Result = 0;
            // 普通权限进程也可以发送此消息，释放句柄后仍需用户核对来源和目标。
            if (paths.Count > 0)
                FilesDropped?.Invoke(paths, DragDropEffects.Copy | DragDropEffects.Move, true);
            return;
        }
        base.WndProc(ref m);
    }

    /// <summary>拖放进入时根据数据类型和控件状态显示反馈。</summary>
    protected override void OnDragEnter(DragEventArgs e)
    {
        base.OnDragEnter(e);
        UpdateDropEffect(e);
    }

    /// <summary>悬停期间重新检查能否接收文件。</summary>
    protected override void OnDragOver(DragEventArgs e)
    {
        base.OnDragOver(e);
        UpdateDropEffect(e);
    }

    /// <summary>拖放离开时清除悬停高亮。</summary>
    protected override void OnDragLeave(EventArgs e)
    {
        if (_hover)
        {
            _hover = false;
            Invalidate();
        }
        base.OnDragLeave(e);
    }

    /// <summary>结束悬停并将可接收的 OLE 文件路径交给导入流程。</summary>
    protected override void OnDragDrop(DragEventArgs e)
    {
        base.OnDragDrop(e);
        _hover = false;
        Invalidate();
        // 异步导入尚未成功，不能向拖放源报告移动完成并让它删除原件。
        e.Effect = DragDropEffects.None;
        if (!AcceptsDrop || ChooseEffect(e) == DragDropEffects.None) return;
        var paths = ExtractPaths(e.Data);
        if (paths.Count > 0) FilesDropped?.Invoke(paths, e.AllowedEffect, false);
    }

    /// <summary>同步拖放框高亮和拖放源的光标反馈。</summary>
    private void UpdateDropEffect(DragEventArgs e)
    {
        e.Effect = AcceptsDrop && HasFileDrop(e.Data) ? ChooseEffect(e) : DragDropEffects.None;
        bool accepted = e.Effect != DragDropEffects.None;
        if (_hover != accepted)
        {
            _hover = accepted;
            Invalidate();
        }
    }

    /// <summary>不把仅支持复制的来源当作可移动文件；选定操作不可用时也不自动执行另一种操作。</summary>
    private DragDropEffects ChooseEffect(DragEventArgs e) => _preference switch
    {
        WorkspaceImportPreference.Move => e.AllowedEffect & DragDropEffects.Move,
        WorkspaceImportPreference.Copy => e.AllowedEffect & DragDropEffects.Copy,
        _ => (e.AllowedEffect & DragDropEffects.Copy) != 0 ? DragDropEffects.Copy : e.AllowedEffect & DragDropEffects.Move,
    };

    /// <summary>根据悬停、忙碌和禁用状态绘制拖放框及提示。</summary>
    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var graphics = e.Graphics;
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        graphics.PixelOffsetMode = PixelOffsetMode.Half;
        float scale = DeviceDpi / 96f;
        var bounds = new RectangleF(1.5f * scale, 1.5f * scale, Width - 3f * scale, Height - 3f * scale);
        if (bounds.Width <= 2 || bounds.Height <= 2) return;
        bool muted = _busy || !Enabled;
        Color fill = muted ? Color.FromArgb(243, 237, 225)
            : _hover ? Color.FromArgb(240, 223, 190) : Color.FromArgb(248, 243, 232);
        Color border = muted ? Color.FromArgb(205, 194, 176)
            : _hover ? Color.FromArgb(155, 112, 55) : PaperFieldSurface.Brass;
        using (var outline = PaperCommandButton.RoundedOutline(bounds, 8 * scale))
        {
            using var background = new SolidBrush(fill);
            graphics.FillPath(background, outline);
            using var pen = new Pen(border, (_hover ? 2f : 1.4f) * scale)
            {
                DashStyle = _hover ? DashStyle.Solid : DashStyle.Dash,
                DashCap = DashCap.Round,
                Alignment = PenAlignment.Inset,
            };
            graphics.DrawPath(pen, outline);
        }
        DrawArrow(graphics, Width / 2, LogicalToDeviceUnits(13), scale, border);
        string title = _busy ? UiText.WorkspaceDropBoxBusy
            : _hover ? UiText.WorkspaceDropBoxActiveTitle : UiText.WorkspaceDropBoxTitle;
        string hint = _busy ? UiText.WorkspaceDropBoxBusyHint : Hint;
        Color ink = muted ? Color.FromArgb(126, 113, 97)
            : _hover ? Color.FromArgb(72, 48, 48) : PaperFieldSurface.Ink;
        int inset = LogicalToDeviceUnits(16);
        int textTop = LogicalToDeviceUnits(43);
        var titleRect = new Rectangle(inset, textTop, Math.Max(1, Width - inset * 2), _titleFont.Height + LogicalToDeviceUnits(2));
        TextRenderer.DrawText(graphics, title, _titleFont, titleRect, ink,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
            TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        var hintRect = new Rectangle(inset, titleRect.Bottom + LogicalToDeviceUnits(3),
            Math.Max(1, Width - inset * 2), Math.Max(1, Height - titleRect.Bottom - LogicalToDeviceUnits(10)));
        TextRenderer.DrawText(graphics, hint, _hintFont, hintRect, ink,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
    }

    /// <summary>按当前缩放比例绘制指向托盘的向下箭头。</summary>
    private static void DrawArrow(Graphics graphics, int centerX, int top, float scale, Color color)
    {
        int size = (int)Math.Round(24 * scale);
        int left = centerX - size / 2;
        using var pen = new Pen(color, 1.8f * scale)
        {
            StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round,
        };
        int shaftTop = top + (int)Math.Round(1 * scale);
        int tip = top + (int)Math.Round(15 * scale);
        graphics.DrawLine(pen, centerX, shaftTop, centerX, tip);
        int wing = (int)Math.Round(5 * scale);
        int wingTop = tip - (int)Math.Round(5 * scale);
        graphics.DrawLines(pen, [new Point(centerX - wing, wingTop), new Point(centerX, tip), new Point(centerX + wing, wingTop)]);
        int trayTop = top + (int)Math.Round(19 * scale);
        graphics.DrawLines(pen, [new Point(left, trayTop), new Point(left, trayTop + (int)Math.Round(4 * scale)),
            new Point(left + size, trayTop + (int)Math.Round(4 * scale)), new Point(left + size, trayTop)]);
    }
}
