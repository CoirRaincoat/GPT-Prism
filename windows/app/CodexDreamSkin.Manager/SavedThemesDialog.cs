namespace CodexDreamSkin.Manager;

// Both pickers contain ordinary WinForms controls only. Keep the fade on
// these modal windows, away from the live wallpaper and composition surface.
internal abstract class LibraryDialog : Form
{
  protected static readonly Color Canvas = Color.FromArgb(17, 19, 24);
  protected static readonly Color Surface = Color.FromArgb(25, 28, 35);
  protected static readonly Color SurfaceRaised = Color.FromArgb(34, 38, 47);
  protected static readonly Color TextPrimary = Color.FromArgb(244, 240, 243);
  protected static readonly Color TextMuted = Color.FromArgb(167, 170, 180);
  private readonly WorkbenchSceneMotion _appearance;
  private WorkbenchSceneMotion? _listArrival;
  private bool _exiting, _exitComplete;

  protected LibraryDialog()
  {
    _appearance = new(this, progress => Opacity = .04 + .96 * progress);
  }

  protected override void OnLoad(EventArgs e)
  {
    _appearance.Snap(!Modal || !MainForm.MotionEnabled);
    base.OnLoad(e);
  }

  protected override void OnShown(EventArgs e)
  {
    _appearance.To(true, 165);
    base.OnShown(e);
  }

  protected void RevealItems(ListBox list)
  {
    // Keep native scrolling, multi-selection and the focus rectangle intact.
    if (_exiting || list.Items.Count == 0 || !list.Visible || !MainForm.MotionEnabled) return;
    _listArrival ??= new(list, value => list.ForeColor = MainForm.Blend(TextMuted, TextPrimary, value));
    _listArrival.Snap(false);
    _listArrival.To(true, 160);
  }

  protected override void OnFormClosing(FormClosingEventArgs e)
  {
    // ShowDialog checks DialogResult again on the next message-loop pass.
    // Validate once, retain OK/Cancel across the fade and never delay shutdown.
    if (_exitComplete) return;
    bool userClose = e.CloseReason is CloseReason.UserClosing or CloseReason.None;
    if (_exiting && userClose)
    {
      DialogResult = DialogResult.None;
      e.Cancel = true;
      return;
    }
    base.OnFormClosing(e);
    if (e.Cancel || !userClose || !Modal || !Visible || !IsHandleCreated ||
        _appearance.Current == 0 || !MainForm.MotionEnabled) return;
    var result = DialogResult == DialogResult.None ? DialogResult.Cancel : DialogResult;
    _exiting = true;
    e.Cancel = true;
    DialogResult = DialogResult.None;
    Enabled = false;
    _appearance.To(false, 120, () =>
    {
      _exitComplete = true;
      DialogResult = result;
    });
    // The system motion preference may have changed before To() started.
    if (_exitComplete) e.Cancel = false;
  }
}

internal sealed class SavedThemesDialog : LibraryDialog
{
  private readonly DreamSkinService _service;
  private readonly CancellationToken _cancellationToken;
  private readonly ListBox _themes = new();
  private readonly TextBox _nameBox = new();
  private readonly DialogStatusLabel _statusLabel = new(TextMuted);
  private readonly DialogErrorDetails _errorDetails = new() { BackColor = Surface, ForeColor = TextPrimary };
  private readonly MainForm.DeskButton _applyButton = new(ActionGlyph.Apply) { Primary = true };
  private readonly MainForm.DeskButton _saveButton = new(ActionGlyph.SavedThemes);
  private bool _busy;

  public SavedThemesDialog(DreamSkinService service, CancellationToken cancellationToken)
  {
    _service = service;
    _cancellationToken = cancellationToken;

    Text = ManagerLanguage.Text("已保存主题", "Saved themes");
    StartPosition = FormStartPosition.CenterParent;
    FormBorderStyle = FormBorderStyle.FixedDialog;
    MaximizeBox = false;
    MinimizeBox = false;
    ShowInTaskbar = false;
    ClientSize = new Size(520, 430);
    BackColor = Canvas;
    ForeColor = TextPrimary;
    Font = new Font("Segoe UI Variable Text", 10f, FontStyle.Regular, GraphicsUnit.Point);

    BuildLayout();
    // Scale after all children exist: the assignment arms required-scaling and
    // the next layout pass scales the tree by the live DPI factor.
    AutoScaleMode = AutoScaleMode.Dpi;
    AutoScaleDimensions = new SizeF(96F, 96F);
    ResumeLayout(false);
    PerformLayout();
    Shown += async (_, _) => await ReloadThemesAsync();
  }

  public SavedTheme? LastAppliedTheme { get; private set; }

  private void BuildLayout()
  {
    var layout = new TableLayoutPanel
    {
      Dock = DockStyle.Fill,
      ColumnCount = 1,
      RowCount = 6,
      Padding = new Padding(20),
      BackColor = Canvas,
    };
    layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
    layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
    layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
    layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
    layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 62));
    layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 46));

    var heading = new Label
    {
      Dock = DockStyle.Fill,
      Text = ManagerLanguage.Text("已保存主题", "Saved themes"),
      Font = new Font(Font.FontFamily, 14f, FontStyle.Bold),
      ForeColor = TextPrimary,
      TextAlign = ContentAlignment.MiddleLeft,
    };
    layout.Controls.Add(heading, 0, 0);

    _themes.Dock = DockStyle.Fill;
    _themes.BorderStyle = BorderStyle.FixedSingle;
    _themes.BackColor = Surface;
    _themes.ForeColor = TextPrimary;
    _themes.IntegralHeight = false;
    _themes.AccessibleName = ManagerLanguage.Text("已保存主题列表", "List of saved themes");
    _themes.AccessibleDescription = ManagerLanguage.Text("选择静态或动态主题后可应用到 Codex。", "Choose a static or animated theme to apply to Codex.");
    _themes.SelectedIndexChanged += (_, _) => UpdateActionState();
    layout.Controls.Add(_themes, 0, 1);

    _statusLabel.Display(ManagerLanguage.Text("正在读取已保存主题…", "Loading saved themes…"));
    layout.Controls.Add(_statusLabel, 0, 2);
    layout.Controls.Add(_errorDetails, 0, 3);

    var savePanel = new TableLayoutPanel
    {
      Dock = DockStyle.Fill,
      ColumnCount = 2,
      RowCount = 1,
      Margin = new Padding(0, 4, 0, 4),
    };
    savePanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
    savePanel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 128));
    _nameBox.Dock = DockStyle.Fill;
    _nameBox.PlaceholderText = ManagerLanguage.Text("输入名称以保存当前主题（最多 80 字符）", "Theme name (up to 80 characters)");
    _nameBox.BackColor = SurfaceRaised;
    _nameBox.ForeColor = TextPrimary;
    _nameBox.BorderStyle = BorderStyle.FixedSingle;
    _nameBox.AccessibleName = ManagerLanguage.Text("当前主题名称", "Current theme name");
    _nameBox.TextChanged += (_, _) => UpdateActionState();
    savePanel.Controls.Add(_nameBox, 0, 0);
    _saveButton.Text = ManagerLanguage.Text("保存当前主题", "Save current");
    _saveButton.Dock = DockStyle.Fill;
    _saveButton.AccessibleName = ManagerLanguage.Text("保存当前主题", "Save current theme");
    _saveButton.Click += async (_, _) => await SaveCurrentThemeAsync();
    savePanel.Controls.Add(_saveButton, 1, 0);
    layout.Controls.Add(savePanel, 0, 4);

    var actions = new FlowLayoutPanel
    {
      Dock = DockStyle.Fill,
      FlowDirection = FlowDirection.RightToLeft,
      WrapContents = false,
      BackColor = Canvas,
      Padding = new Padding(0, 4, 0, 0),
    };
    var closeButton = new MainForm.DeskButton(ActionGlyph.Close) { DialogResult = DialogResult.Cancel, Width = 92, Height = 34 };
    closeButton.Text = ManagerLanguage.Text("关闭", "Close");
    closeButton.AccessibleName = ManagerLanguage.Text("关闭已保存主题窗口", "Close the saved themes window");
    _applyButton.Text = ManagerLanguage.Text("应用主题", "Apply theme");
    _applyButton.Width = 112;
    _applyButton.Height = 34;
    _applyButton.AccessibleName = ManagerLanguage.Text("应用选中的主题", "Apply the selected theme");
    _applyButton.Click += async (_, _) => await ApplySelectedThemeAsync();
    actions.Controls.Add(closeButton);
    actions.Controls.Add(_applyButton);
    layout.Controls.Add(actions, 0, 5);

    CancelButton = closeButton;
    Controls.Add(layout);
    UpdateActionState();
  }

  private async Task ReloadThemesAsync(SavedTheme? saved = null)
  {
    SetBusy(true);
    _statusLabel.Display(ManagerLanguage.Text("正在读取已保存主题…", "Loading saved themes…"));
    try
    {
      var themes = await _service.ListSavedThemesAsync(_cancellationToken);
      if (IsDisposed)
      {
        return;
      }
      _themes.BeginUpdate();
      try
      {
        _themes.Items.Clear();
        foreach (var theme in themes)
        {
          _themes.Items.Add(theme);
        }
        var selectedId = saved?.Id;
        var selectedIndex = string.IsNullOrWhiteSpace(selectedId)
          ? -1
          : themes.ToList().FindIndex(theme => theme.Id.Equals(selectedId, StringComparison.Ordinal));
        if (selectedIndex >= 0)
        {
          _themes.SelectedIndex = selectedIndex;
        }
      }
      finally
      {
        _themes.EndUpdate();
      }
      RevealItems(_themes);
      _statusLabel.Display(saved is not null
        ? ManagerLanguage.Text($"已保存：{saved.Name}", $"Saved: {saved.Name}")
        : themes.Count == 0
          ? ManagerLanguage.Text("暂无已保存主题。", "No saved themes yet.")
          : ManagerLanguage.Text($"共 {themes.Count} 个主题，支持静态和动态壁纸。", $"Saved themes: {themes.Count}. Static and animated wallpapers are supported."));
    }
    catch (OperationCanceledException)
    {
      _statusLabel.Display(saved is null
        ? ManagerLanguage.Text("读取已取消。", "Loading cancelled.")
        : ManagerLanguage.Text("主题已保存，刷新列表已取消。", "Theme saved. List refresh cancelled."));
    }
    catch (Exception exception)
    {
      var summary = saved is null
        ? ManagerLanguage.Text("无法读取已保存主题。", "Could not load saved themes.")
        : ManagerLanguage.Text("主题已保存，但无法刷新列表。", "Theme saved, but the list could not be refreshed.");
      _errorDetails.ShowError(_statusLabel, summary, exception);
    }
    finally
    {
      if (!IsDisposed)
      {
        SetBusy(false);
      }
    }
  }

  private async Task SaveCurrentThemeAsync()
  {
    var name = _nameBox.Text.Trim();
    if (name.Length == 0)
    {
      _nameBox.Focus();
      return;
    }
    SetBusy(true);
    _statusLabel.Display(ManagerLanguage.Text("正在保存当前主题…", "Saving the current theme…"));
    try
    {
      var saved = await _service.SaveCurrentThemeAsync(name, _cancellationToken);
      if (!IsDisposed)
      {
        _nameBox.Clear();
        await ReloadThemesAsync(saved);
      }
    }
    catch (OperationCanceledException)
    {
      _statusLabel.Display(ManagerLanguage.Text("保存已取消。", "Save cancelled."));
    }
    catch (Exception exception)
    {
      _errorDetails.ShowError(_statusLabel, ManagerLanguage.Text("无法保存当前主题。", "Could not save the current theme."), exception);
    }
    finally
    {
      if (!IsDisposed)
      {
        SetBusy(false);
      }
    }
  }

  private async Task ApplySelectedThemeAsync()
  {
    if (_themes.SelectedItem is not SavedTheme selectedTheme)
    {
      return;
    }
    SetBusy(true);
    _statusLabel.Display(ManagerLanguage.Text($"正在应用：{selectedTheme.Name}…", $"Applying: {selectedTheme.Name}…"));
    try
    {
      LastAppliedTheme = await _service.ApplySavedThemeAsync(selectedTheme.Id, _cancellationToken);
      _statusLabel.Display(ManagerLanguage.Text($"已应用：{LastAppliedTheme.Name}", $"Applied: {LastAppliedTheme.Name}"));
    }
    catch (OperationCanceledException)
    {
      _statusLabel.Display(ManagerLanguage.Text("应用已取消。", "Apply cancelled."));
    }
    catch (Exception exception)
    {
      _errorDetails.ShowError(_statusLabel, ManagerLanguage.Text("无法应用所选主题。", "Could not apply the selected theme."), exception);
    }
    finally
    {
      if (!IsDisposed)
      {
        SetBusy(false);
      }
    }
  }

  private void SetBusy(bool busy)
  {
    _busy = busy;
    if (busy) _errorDetails.Collapse();
    _themes.Enabled = !busy;
    _nameBox.Enabled = !busy;
    UpdateActionState();
    UseWaitCursor = busy;
  }

  private void UpdateActionState()
  {
    _applyButton.Enabled = !_busy && _themes.SelectedItem is SavedTheme;
    _saveButton.Enabled = !_busy && !string.IsNullOrWhiteSpace(_nameBox.Text);
  }
}

internal sealed class DialogStatusLabel : Label
{
  private readonly WorkbenchSceneMotion _arrival;
  private readonly Color _normal;
  private Color _ink;

  public DialogStatusLabel(Color normal)
  {
    _normal = normal;
    Dock = DockStyle.Fill;
    TextAlign = ContentAlignment.MiddleLeft;
    AutoEllipsis = true;
    UseMnemonic = false;
    LiveSetting = System.Windows.Forms.Automation.AutomationLiveSetting.Polite;
    _arrival = new(this, value => ForeColor = MainForm.Blend(BackColor, _ink, .55f + .45f * value));
  }

  public void Display(string message, bool error = false)
  {
    if (IsDisposed || Disposing) return;
    var ink = error ? Color.FromArgb(246, 128, 128) : _normal;
    if (Text == message && _ink == ink) return;
    _ink = ink;
    Text = message;
    if (IsHandleCreated && Visible && MainForm.MotionEnabled) _arrival.Snap(false);
    _arrival.To(true, 160);
  }
}

// An auto-sized table row collapses when this control is hidden, leaving the
// full list area available during normal operation in both library dialogs.
internal sealed class DialogErrorDetails : TextBox
{
  private readonly WorkbenchSceneMotion _disclosure;

  public DialogErrorDetails()
  {
    Visible = false;
    Dock = DockStyle.Top;
    Multiline = true;
    AutoSize = false;
    ReadOnly = true;
    WordWrap = true;
    ScrollBars = ScrollBars.Vertical;
    BorderStyle = BorderStyle.FixedSingle;
    Height = 0;
    _disclosure = new(this, ResizeDetails);
    DpiChangedAfterParent += (_, _) => ResizeDetails(_disclosure.Current);
    AccessibleName = ManagerLanguage.Text("错误详情", "Error details");
  }

  private void ResizeDetails(float progress) =>
    Height = (int)MathF.Round(62 * DeviceDpi / 96f * progress);

  public void Collapse()
  {
    TabStop = false;
    _disclosure.To(false, 140, () => Visible = false);
  }

  public void ShowError(DialogStatusLabel status, string summary, Exception exception)
  {
    if (IsDisposed || Disposing) return;
    status.Display(summary, error: true);
    Text = exception.Message.Trim().ReplaceLineEndings();
    if (TextLength == 0)
    {
      Collapse();
      return;
    }
    TabStop = true;
    Visible = true;
    _disclosure.To(true);
  }
}
