// 文件职责：为主页和画面创建独立控件，统一处理尺寸校验、画面设置和输入选项的双向同步。
using System.Globalization;
using Sidetto.Windows.RemoteDesktop;

namespace Sidetto.App;

internal sealed partial class ParchmentPreviewForm
{
    private sealed record ConnectionFields(PaperComboBox Size, PaperComboBox Scale, SettingsSwitch Aspect,
        TextBox Width, TextBox Height, SettingsSwitch Mute, SettingsSwitch Clipboard, SettingsSwitch Mouse);
    private readonly List<ConnectionFields> _connectionViews = [];

    private ConnectionFields? ViewFor(object? sender) => _connectionViews.FirstOrDefault(v =>
        sender == v.Size || sender == v.Scale || sender == v.Aspect || sender == v.Width || sender == v.Height);

    /// <summary>仅由主绑定写入参数。另一窗口只转发更改和接收回读，保存失败时以回读值为准。</summary>
    private static void BindSwitch(SettingsSwitch primary, SettingsSwitch other)
    {
        bool binding = false;
        void Sync()
        {
            if (other.IsDisposed || primary.IsDisposed) return;
            binding = true;
            try { other.Checked = primary.Checked; other.Enabled = primary.Enabled; }
            finally { binding = false; }
        }
        primary.CheckedChanged += (_, _) => Sync();
        primary.EnabledChanged += (_, _) => Sync();
        other.CheckedChanged += (_, _) =>
        {
            if (binding || primary.IsDisposed) return;
            primary.Checked = other.Checked;
            Sync();
        };
        Sync();
    }

    /// <summary>在纸面设置栏中建立实际的分辨率、缩放、比例与声音控件。</summary>
    private Panel BuildCompactSettingsPanel(SettingsList? input = null)
    {
        SettingsList p = new();

        // 分辨率
        var size = new PaperComboBox(UiText.RemoteResolution)
        {
            Font = _bodyFont,
        };
        size.Items.AddRange(
            RemoteDesktopResolution.Common
                .Select(r => (object)new ResolutionOption(r.ToString(), r))
                .Append(new ResolutionOption(UiText.Custom, null))
                .ToArray());
        p.AddRow(size);

        var width = CreateDimensionInput();
        var height = CreateDimensionInput();
        p.AddRow(new SettingsInputRow(UiText.Width, width, _bodyFont) { Visible = false });
        p.AddRow(new SettingsInputRow(UiText.Height, height, _bodyFont) { Visible = false });

        // 缩放
        var scale = new PaperComboBox(UiText.Scaling)
        {
            Font = _bodyFont,
        };
        scale.Items.AddRange(
        [
            new ScalingModeOption(UiText.FitWindow,    PreviewScalingMode.Adaptive),
            new ScalingModeOption(UiText.ActualSize, PreviewScalingMode.OneToOne),
        ]);
        p.AddRow(scale);

        var aspect = new SettingsSwitch(UiText.KeepAspect, _bodyFont) { Checked = true };
        p.AddRow(aspect);

        var mute = new SettingsSwitch(UiText.Mute, _bodyFont,
            new PaperInfoButton(_drawerArrowFont, _labelFont, UiText.Mute, UiText.MuteTip));
        p.AddRow(mute);
        var clipboard = new SettingsSwitch(UiText.ShareClipboard, _bodyFont,
            new PaperInfoButton(_drawerArrowFont, _labelFont, UiText.ShareClipboard, UiText.ClipboardTip));
        input ??= p;
        input.AddRow(clipboard);
        var mouseInfo = new PaperInfoButton(_drawerArrowFont, _labelFont, UiText.GameMouseHelp,
            UiText.FrameGeneration);
        var mouse = new SettingsSwitch(UiText.GameMouse, _bodyFont, mouseInfo)
            { Checked = _previewPreferences.GameMouse };
        _commandHints.SetToolTip(mouse, UiText.MouseTip);
        input.AddRow(mouse);

        var view = new ConnectionFields(size, scale, aspect, width, height, mute, clipboard, mouse);
        if (_connectionViews.Count == 0)
        {
            _resolutionSelector = size;
            _scalingModeSelector = scale;
            _muteAudioToggle = mute;
            _relativeMouseToggle = mouse;
            _sharing = new(_previewPanel.PreviewControl, _previewPreferences, mute, clipboard, AppendLog);
            mouse.CheckedChanged += ChangeRelativeMouse;
        }
        else
        {
            var primary = _connectionViews[0];
            BindSwitch(primary.Mute, mute);
            BindSwitch(primary.Clipboard, clipboard);
            BindSwitch(primary.Mouse, mouse);
        }
        _connectionViews.Add(view);
        // 注册变更事件
        size.ConfirmedItemChanged += ChangeDisplaySettings;
        scale.ConfirmedItemChanged += ChangeDisplaySettings;
        aspect.CheckedChanged  += ChangeDisplaySettings;

        SynchronizeDisplaySettingsControls(_previewPanel.Settings, _previewPreferences.CustomResolution);
        return p;
    }

    // ── 操作：显示设置 ───────────────────────────────────────────────────
    /// <summary>建立右对齐的像素输入框。用户可逐位输入或粘贴，回车或离开时才校验并应用。</summary>
    private TextBox CreateDimensionInput()
    {
        TextBox field = new() { BorderStyle = BorderStyle.None, TextAlign = HorizontalAlignment.Right, ImeMode = ImeMode.Disable };
        field.Leave += CommitDimension;
        field.KeyDown += (_, e) =>
        {
            if (e.KeyCode != Keys.Enter) return;
            e.SuppressKeyPress = true;
            CommitDimension(field, EventArgs.Empty);
        };
        return field;
    }

    /// <summary>校验单边像素值。非法输入恢复当前生效的尺寸，并在该字段提示允许的范围。</summary>
    private void CommitDimension(object? sender, EventArgs e)
    {
        if (_synchronizingDisplaySettings || sender is not TextBox field || ViewFor(sender) is not { } view ||
            view.Size.ConfirmedItem is not ResolutionOption { Resolution: null }) return;
        RemoteDesktopResolution current = _previewPanel.Settings.Resolution;
        int active = field == view.Width ? current.Width : current.Height;
        if (!int.TryParse(field.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int pixels) ||
            pixels is < 200 or > 8192)
        {
            field.Text = active.ToString(CultureInfo.InvariantCulture);
            if (field.Visible) _commandHints.Show(UiText.DimensionRange, field, 0, field.Height, 2400);
            return;
        }
        field.Text = pixels.ToString(CultureInfo.InvariantCulture);
        if (pixels != active) ChangeDisplaySettings(field, EventArgs.Empty);
    }

    /// <summary>应用分辨率、缩放或宽高比。自定义行只提交当前字段，另一边沿用生效值。</summary>
    private void ChangeDisplaySettings(object? sender, EventArgs e)
    {
        if (_synchronizingDisplaySettings || ViewFor(sender) is not { } view
            || view.Size.ConfirmedItem is not ResolutionOption resOpt
            || view.Scale.ConfirmedItem is not ScalingModeOption scaleOpt)
            return;
        try
        {
            RemoteDesktopResolution resolution = resOpt.Resolution ??
                (sender == view.Size ? _connectionPreferences.LastCustomResolution : null) ??
                _previewPanel.Settings.Resolution;
            if (sender is TextBox field)
            {
                int pixels = int.Parse(field.Text, CultureInfo.InvariantCulture);
                resolution = field == view.Width ? new(pixels, resolution.Height) : new(resolution.Width, pixels);
            }
            ChildSessionPreviewSettings settings = new(
                resolution, scaleOpt.Mode, view.Aspect?.Checked ?? true);
            _previewPanel.SetSettings(settings);
            if (!_connectionPreferences.SaveDisplay(settings, resOpt.Resolution is null))
                AppendLog(UiText.DisplayNotSaved, LogLevel.Warning);
            SynchronizeDisplaySettingsControls(settings, keepCustomResolution: resOpt.Resolution is null);
            AppendLog(string.Format(UiText.DisplaySettings, settings.Resolution, (settings.ScalingMode == PreviewScalingMode.OneToOne ? "1:1" : UiText.FitWindow), (settings.PreserveAspectRatio ? UiText.FitAspect : UiText.Fill)));
        }
        catch (Exception ex) when (IsDisplayable(ex))
        {
            SynchronizeDisplaySettingsControls(_previewPanel.Settings, _connectionPreferences.CustomResolution);
            ShowError(UiText.DisplayChangeError, ex);
        }
        UpdateSettingsAvailability(_previewPanel.PreviewControl.GetConnectionState());
    }

    /// <summary>按控件已接受的参数回填显示选项，暂时屏蔽变更事件并保留显式自定义模式。</summary>
    private void SynchronizeDisplaySettingsControls(
        ChildSessionPreviewSettings settings, bool keepCustomResolution = false)
    {
        if (_connectionViews.Count == 0) return;
        _synchronizingDisplaySettings = true;
        try
        {
            foreach (var view in _connectionViews)
            {
                ResolutionOption? match = view.Size.Items.OfType<ResolutionOption>()
                    .FirstOrDefault(o => o.Resolution == settings.Resolution);
                view.Size.SelectedItem = match is not null && !keepCustomResolution
                    ? match
                    : view.Size.Items.OfType<ResolutionOption>().Single(o => o.Resolution is null);
                view.Width.Text = settings.Resolution.Width.ToString(CultureInfo.InvariantCulture);
                view.Height.Text = settings.Resolution.Height.ToString(CultureInfo.InvariantCulture);
                view.Scale.SelectedItem = view.Scale.Items
                    .OfType<ScalingModeOption>().Single(o => o.Mode == settings.ScalingMode);
                view.Aspect.Checked = settings.PreserveAspectRatio;
            }
        }
        finally { _synchronizingDisplaySettings = false; }
    }

    /// <summary>根据连接阶段更新可编辑性。自定义尺寸按整行显示或隐藏，使相邻分隔线随之收合。</summary>
    private void UpdateSettingsAvailability(RdpPreviewConnectionState state)
    {
        bool disconnected   = state == RdpPreviewConnectionState.Disconnected && CurrentProgress == null && !(_accountHome && _accounts.HasSession);
        bool canChangeScale = state != RdpPreviewConnectionState.Connecting;
        foreach (var view in _connectionViews)
        {
            bool isCustom       = view.Size.ConfirmedItem is ResolutionOption { Resolution: null };

            view.Size.Enabled  = disconnected;
            if (view.Width?.Parent is Control widthRow) { widthRow.Enabled = disconnected; widthRow.Visible = isCustom; }
            if (view.Height?.Parent is Control heightRow) { heightRow.Enabled = disconnected; heightRow.Visible = isCustom; }
            view.Scale.Enabled  = canChangeScale;
            view.Aspect.Enabled = canChangeScale &&
                    view.Scale.ConfirmedItem is ScalingModeOption { Mode: PreviewScalingMode.Adaptive };
        }
    }

}
