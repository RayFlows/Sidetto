// 文件职责：工作区切换/拖入操作期间显示进度与取消，取消后保持窗口直到回滚完成。
using System.Runtime.ExceptionServices;

namespace Sidetto.App;

internal sealed class WorkspaceProgressDialog : Form
{
    private readonly Label _heading;
    private readonly Label _status;
    private readonly Label _current;
    private readonly ProgressBar _bar;
    private readonly PaperCommandButton _cancel;
    private CancellationTokenSource? _cts;
    private Exception? _error;
    private bool _completed;

    /// <summary>切换目录和直接导入共用进度窗口，标题区分当前执行的操作。</summary>
    internal WorkspaceProgressDialog(WorkspaceTransferMode? import = null)
    {
        Program.ApplyIdentity(this);
        Text = Program.DisplayName;
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MaximizeBox = MinimizeBox = ShowInTaskbar = false;
        BackColor = PaperFieldSurface.Paper;
        ForeColor = PaperFieldSurface.Ink;
        Font = TheatreTypography.Create(10);
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        var grid = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(22, 16, 22, 14), ColumnCount = 1, RowCount = 5,
        };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 430));
        for (int i = 0; i < grid.RowCount; i++) grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _heading = new Label
        {
            Text = import switch
            {
                WorkspaceTransferMode.Copy => UiText.WorkspacePhaseCopying,
                WorkspaceTransferMode.Move => UiText.WorkspacePhaseMoving,
                _ => UiText.WorkspaceProgressTitle,
            },
            Font = TheatreTypography.Create(15, FontStyle.Bold),
            AutoSize = true, Margin = Padding.Empty, UseMnemonic = false,
        };
        _status = new Label { Text = UiText.WorkspaceLoading, AutoSize = true, Margin = new Padding(0, 10, 0, 0), UseMnemonic = false };
        _current = new Label
        {
            Text = "", AutoSize = true, AutoEllipsis = true, MaximumSize = new Size(430, 0),
            ForeColor = Color.FromArgb(103, 82, 65), Margin = new Padding(0, 4, 0, 8), UseMnemonic = false,
        };
        _bar = new ProgressBar { Minimum = 0, Maximum = 100, Height = 16, Dock = DockStyle.Top, Margin = new Padding(0, 0, 0, 12) };
        _cancel = PaperCommandButton.DialogAction(UiText.WorkspaceProgressCancel);
        _cancel.Dock = DockStyle.Right;
        _cancel.Click += (_, _) => RequestCancel();
        _cancel.Margin = new Padding(0, 4, 0, 0);
        grid.Controls.Add(_heading, 0, 0);
        grid.Controls.Add(_status, 0, 1);
        grid.Controls.Add(_current, 0, 2);
        grid.Controls.Add(_bar, 0, 3);
        grid.Controls.Add(_cancel, 0, 4);
        Controls.Add(grid);
        KeyPreview = true;
        FormClosing += (_, e) =>
        {
            if (_completed || _cts == null) return;
            e.Cancel = true;
            RequestCancel();
        };
    }

    internal string StatusText => _status.Text;
    internal string CurrentPathText => _current.Text;
    internal ProgressBar Bar => _bar;
    internal Button CancelCommand => _cancel;

    /// <summary>以模态消息循环显示进度；工作完成后自动关闭，取消会等待回滚完成。</summary>
    internal void ShowProgress(IWin32Window owner, Func<IProgress<WorkspaceProgress>, CancellationToken, Task> operation)
    {
        Shown += async (_, _) =>
        {
            _cts = new CancellationTokenSource();
            var progress = new Progress<WorkspaceProgress>(Apply);
            try
            {
                await operation(progress, _cts.Token);
            }
            catch (Exception ex)
            {
                _error = ex;
            }
            finally
            {
                _completed = true;
                Close();
            }
        };
        ShowDialog(owner);
        if (_error != null) ExceptionDispatchInfo.Capture(_error).Throw();
    }

    private void Apply(WorkspaceProgress progress)
    {
        if (IsDisposed) return;
        if (_cts?.IsCancellationRequested != true) _status.Text = progress.Phase;
        _current.Text = progress.CurrentPath;
        if (progress.Total > 0)
        {
            int value = (int)Math.Clamp(progress.Completed * 100L / progress.Total, 0, 100);
            _bar.Style = ProgressBarStyle.Continuous;
            _bar.Value = value;
        }
        else
        {
            _bar.Style = ProgressBarStyle.Marquee;
        }
    }

    private void RequestCancel()
    {
        if (_completed || _cts == null || _cts.IsCancellationRequested) return;
        _cts.Cancel();
        _cancel.Enabled = false;
        _status.Text = UiText.WorkspaceProgressCanceling;
        _bar.Style = ProgressBarStyle.Marquee;
    }
}
