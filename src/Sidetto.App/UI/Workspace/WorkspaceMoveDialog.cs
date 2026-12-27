// 文件职责：切换工作区时以纸面开关展示转移/保留选项，并明确移动、复制与仅切换语义。
namespace Sidetto.App;

internal enum WorkspaceMoveChoice { Cancel, Migrate, SwitchOnly }

internal sealed class WorkspaceMoveDialog : PaperDialog
{
    private readonly SettingsSwitch _transfer;
    private readonly SettingsSwitch _keep;
    private readonly SettingsCaption _explanation;
    private readonly PaperCommandButton _migrate;

    internal WorkspaceMoveDialog(string currentPath, string targetPath)
        : base(Program.DisplayName, UiText.WorkspaceMoveTitle,
            string.Format(UiText.WorkspaceMoveBody, currentPath, targetPath), width: 460)
    {
        var options = new TableLayoutPanel
        {
            Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1, Margin = new Padding(0, 10, 0, 0), BackColor = BackColor,
        };
        options.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        var switches = new SettingsList(topGap: 2, bottomGap: 2);
        _transfer = new SettingsSwitch(UiText.WorkspaceTransferFiles, Font) { Checked = true };
        _keep = new SettingsSwitch(UiText.WorkspaceKeepOriginal, Font);
        switches.AddRow(_transfer);
        switches.AddRow(_keep);
        _explanation = new SettingsCaption
        {
            AutoSize = true, Dock = DockStyle.Top, Font = Font, ForeColor = PaperFieldSurface.Ink,
            Margin = new Padding(4, 6, 4, 0), MaximumSize = new Size(430, 0),
        };
        options.Controls.Add(switches, 0, 0);
        options.Controls.Add(_explanation, 0, 1);
        _transfer.CheckedChanged += (_, _) => UpdateState();
        _keep.CheckedChanged += (_, _) => UpdateState();
        AddOptions(options);

        _migrate = AddAction(UiText.WorkspaceMoveAction, DialogResult.OK, accent: true);
        var switchOnly = AddAction(UiText.WorkspaceSwitchOnly, DialogResult.Yes);
        var cancel = AddAction(UiText.Cancel, DialogResult.Cancel);
        _migrate.Click += (_, _) => Choice = WorkspaceMoveChoice.Migrate;
        switchOnly.Click += (_, _) => Choice = WorkspaceMoveChoice.SwitchOnly;
        cancel.Click += (_, _) => Choice = WorkspaceMoveChoice.Cancel;
        AcceptButton = CancelButton = cancel;
        ActiveControl = cancel;
        UpdateState();
    }

    internal WorkspaceMoveChoice Choice { get; private set; } = WorkspaceMoveChoice.Cancel;
    internal bool TransferFiles => _transfer.Checked;
    internal bool KeepOriginal => _keep.Checked;
    internal SettingsSwitch TransferToggle => _transfer;
    internal SettingsSwitch KeepToggle => _keep;
    internal Label Explanation => _explanation;
    internal Button MigrateButton => _migrate;

    private void UpdateState()
    {
        _keep.Enabled = _transfer.Checked;
        if (!_keep.Enabled) _keep.Checked = false;
        _explanation.Text = !_transfer.Checked ? UiText.WorkspaceMoveExplanationSwitchOnly
            : _keep.Checked ? UiText.WorkspaceMoveExplanationCopy : UiText.WorkspaceMoveExplanationMove;
        _migrate.Enabled = _transfer.Checked;
        PerformLayout();
    }
}
