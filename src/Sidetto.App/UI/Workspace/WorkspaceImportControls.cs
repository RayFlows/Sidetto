// 文件职责：让拖入、选择文件和选择文件夹共用导入偏好、来源确认和同一份操作请求。
namespace Sidetto.App;

internal sealed class WorkspaceImportControls
{
    private readonly PreviewPreferences _preferences;
    private readonly Action<string, string> _showError;
    private readonly PaperComboBox _mode;
    private readonly WorkspaceDropBox _dropBox;
    private readonly SettingsList _options = new();

    internal event Action<IReadOnlyList<string>, DragDropEffects, bool>? Selected;

    /// <summary>导入方式只由用户确认的下拉选项改变；下次打开页面从当前主桌面用户的配置恢复。</summary>
    internal WorkspaceImportControls(TableLayoutPanel page, Font title, Font hint, Font body,
        PreviewPreferences preferences, Action<string, string> showError)
    {
        _preferences = preferences;
        _showError = showError;
        _dropBox = new WorkspaceDropBox(title, hint) { Dock = DockStyle.Top };
        DrawerMetrics.Margin(_dropBox, 14, 6, 14, 10);
        _dropBox.FilesDropped += (paths, allowed, confirm) => Selected?.Invoke(paths, allowed, confirm);
        _dropBox.SetPreference(preferences.WorkspaceImport);
        page.Controls.Add(_dropBox);

        _mode = new PaperComboBox(UiText.WorkspaceImportMode) { Font = body };
        _mode.Items.AddRange([UiText.WorkspaceImportAsk, UiText.WorkspaceImportCopy, UiText.WorkspaceImportMove]);
        _mode.SelectedIndex = (int)preferences.WorkspaceImport;
        _mode.ConfirmedItemChanged += (_, _) => ChangePreference();
        _options.AddRow(_mode);
        _options.AddRow(new SettingsActionRow(UiText.WorkspacePickFiles, body, (_, _) => Pick(false)));
        _options.AddRow(new SettingsActionRow(UiText.WorkspacePickFolders, body, (_, _) => Pick(true)));
        page.Controls.Add(_options);
        SetBusy(true);
    }

    /// <summary>路径未就绪或正在操作文件时，三个入口与导入方式同时暂停。</summary>
    internal void SetBusy(bool busy)
    {
        if (_dropBox.IsDisposed) return;
        _dropBox.SetBusy(busy);
        _options.Enabled = !busy;
    }

    /// <summary>只在用户确实导入成功后应用「记住这次选择」，取消和失败不改偏好。</summary>
    internal void Remember(WorkspaceTransferMode mode)
    {
        if (!_mode.IsDisposed)
            _mode.SelectedIndex = (int)(mode == WorkspaceTransferMode.Move
                ? WorkspaceImportPreference.Move : WorkspaceImportPreference.Copy);
    }

    /// <summary>保存失败时让选项、拖放说明和实际行为都恢复到同一个值。</summary>
    private void ChangePreference()
    {
        var chosen = (WorkspaceImportPreference)_mode.SelectedIndex;
        if (chosen == _preferences.WorkspaceImport) return;
        if (!_preferences.SaveWorkspaceImport(chosen))
        {
            _mode.SelectedIndex = (int)_preferences.WorkspaceImport;
            _showError(UiText.WorkspaceImportMode, UiText.PreferenceNotSaved);
            return;
        }
        _dropBox.SetPreference(chosen);
    }

    /// <summary>资源管理器无法向提升权限的窗口拖放时，仍可在系统选择器中一次选取多个项目。</summary>
    private void Pick(bool folders)
    {
        if (!_options.Enabled) return;
        string[] paths;
        var owner = PaperDialog.FindDialogOwner(_options);
        try
        {
            if (folders)
            {
                using var picker = new FolderBrowserDialog
                {
                    Description = UiText.WorkspacePickFolders, UseDescriptionForTitle = true,
                    ShowNewFolderButton = false, Multiselect = true,
                };
                if (picker.ShowDialog(owner) != DialogResult.OK) return;
                paths = picker.SelectedPaths;
            }
            else
            {
                using var picker = new OpenFileDialog
                {
                    Title = UiText.WorkspacePickFiles, Multiselect = true, DereferenceLinks = false,
                    CheckFileExists = true, RestoreDirectory = true,
                };
                if (picker.ShowDialog(owner) != DialogResult.OK) return;
                paths = picker.FileNames;
            }
        }
        catch (Exception ex) when (WorkspaceConfigStore.IsRecoverable(ex) || ex is System.Runtime.InteropServices.ExternalException)
        {
            _showError(UiText.Workspace, ex.Message);
            return;
        }
        if (paths.Length > 0) Selected?.Invoke(paths, DragDropEffects.Copy | DragDropEffects.Move, false);
    }

    /// <summary>普通拖放和选择器遵守个人设置。跨权限消息始终要核对实际路径，与询问方式合并为一次确认。</summary>
    internal WorkspaceDropRequest? Confirm(IReadOnlyList<string> paths, string target, DragDropEffects allowed,
        bool requireConfirmation, Func<PaperDialog, DialogResult> show, out bool remember)
    {
        remember = false;
        var preference = _preferences.WorkspaceImport;
        bool copy = preference != WorkspaceImportPreference.Move && (allowed & DragDropEffects.Copy) != 0;
        bool move = preference != WorkspaceImportPreference.Copy && (allowed & DragDropEffects.Move) != 0;
        if (paths.Count == 0 || !copy && !move) return null;
        // 确认框里逐行展示的路径必须与最终交给迁移引擎的相同，不接受能插入新行或反转显示的路径。
        if (!CanDisplay(target) || paths.Any(path => !CanDisplay(path)))
        {
            _showError(UiText.Workspace, UiText.WorkspacePathUnsupported);
            return null;
        }
        var sources = paths.Select(WorkspacePaths.Normalize).ToArray();
        string destination = WorkspacePaths.Normalize(target);
        bool ask = preference == WorkspaceImportPreference.Ask;
        if (!ask && !requireConfirmation)
            return new(sources, destination, copy ? WorkspaceTransferMode.Copy : WorkspaceTransferMode.Move);

        string prompt = copy && move ? UiText.WorkspaceImportExplanation
            : copy ? UiText.WorkspaceImportCopyHint : UiText.WorkspaceImportMoveHint;
        using var dialog = new PaperDialog(Program.DisplayName, UiText.WorkspaceImportTitle,
            string.Format(UiText.WorkspaceImportBody, prompt, destination, string.Join(Environment.NewLine, sources)), width: 460);
        using var save = new CheckBox { Text = UiText.WorkspaceImportRemember, AutoSize = true, Margin = new Padding(0, 12, 0, 0) };
        if (ask) dialog.AddOptions(save);
        if (copy) dialog.AddAction(UiText.WorkspaceImportCopy, DialogResult.OK, accent: true);
        if (move) dialog.AddAction(UiText.WorkspaceImportMove, DialogResult.Yes);
        var cancel = dialog.AddAction(UiText.Cancel, DialogResult.Cancel);
        dialog.AcceptButton = dialog.CancelButton = cancel;
        dialog.ActiveControl = cancel;
        WorkspaceTransferMode? mode = show(dialog) switch
        {
            DialogResult.OK when copy => WorkspaceTransferMode.Copy,
            DialogResult.Yes when move => WorkspaceTransferMode.Move,
            _ => null,
        };
        remember = mode.HasValue && ask && save.Checked;
        return mode.HasValue ? new(sources, destination, mode.Value) : null;
    }

    /// <summary>只允许可单行展示的本地绝对路径，保留中文等常用文件名。</summary>
    private static bool CanDisplay(string path) => WorkspacePaths.IsSupportedLocalPath(path) &&
        !path.Any(c => char.IsControl(c) || c is >= '\u2028' and <= '\u202E' or >= '\u2066' and <= '\u2069');
}
