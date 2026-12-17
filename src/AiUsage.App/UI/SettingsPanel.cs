using AiUsage.Core;

namespace AiUsage.App.UI;

/// <summary>Editable settings, maintenance actions and environment information.</summary>
public sealed class SettingsPanel : UserControl, IRefreshable
{
    private readonly AppRuntime _runtime;
    private readonly Panel _body;
    private readonly NumericUpDown _warn;
    private readonly NumericUpDown _hot;
    private readonly CheckBox _gatewayEnabled;
    private readonly NumericUpDown _gatewayPort;
    private readonly CheckBox _includeUsage;
    private readonly CheckBox _autostart;
    private readonly Label _startupState;
    private readonly Label _vaultState;
    private readonly Label _paths;

    public SettingsPanel(AppRuntime runtime)
    {
        _runtime = runtime;
        BackColor = Theme.BgMain;

        var header = new Panel { Dock = DockStyle.Top, Height = 60, BackColor = Theme.BgMain };
        Controls.Add(header);
        var title = Ui.Label("Cài đặt", 17f, Theme.TextWhite, true, 260, 34);
        title.Location = new Point(0, 0);
        header.Controls.Add(title);
        var hint = Ui.Label("Thay đổi được lưu vào data/config.json. Key không bao giờ nằm trong config.",
            8.8f, Theme.TextGray, false, 640, 18);
        hint.Location = new Point(0, 30);
        header.Controls.Add(hint);

        _body = new Panel { Dock = DockStyle.Fill, BackColor = Theme.BgMain, AutoScroll = true };
        Controls.Add(_body);
        _body.BringToFront();

        // Overlay options (bật/tắt, vị trí, opacity, cỡ chữ, chu kỳ, cửa sổ thống kê,
        // hotkey) live on the Hiển thị page only — Cài đặt used to duplicate them and the
        // two copies could disagree.
        int y = 8;
        y = Section("CẢNH BÁO", y);
        _warn = AddNumeric("Ngưỡng cảnh báo (%)", y, ConfigManager.Current.Alerts.WarnPercent, 1, 99, 5);
        y += 34;
        _hot = AddNumeric("Ngưỡng nguy hiểm (%)", y, ConfigManager.Current.Alerts.HotPercent, 2, 100, 5);
        y += 34;
        y = Section("GATEWAY", y);
        _gatewayEnabled = AddCheck("Bật gateway", y, ConfigManager.Current.Gateway.Enabled);
        y += 28;
        _gatewayPort = AddNumeric("Cổng loopback", y, ConfigManager.Current.Gateway.Port, 1024, 65535, 1);
        y += 34;
        _includeUsage = AddCheck("Tự thêm stream_options.include_usage", y, ConfigManager.Current.Gateway.IncludeUsageOption);
        y += 34;

        y = Section("HỆ THỐNG", y);
        _autostart = AddCheck("Tự chạy cùng Windows", y, ConfigManager.Current.Autostart);
        _autostart.CheckedChanged += (_, _) => UpdateStartupLabel();
        y += 28;
        _startupState = LabelAt("", 0, y, 520);
        _body.Controls.Add(_startupState);
        y += 24;
        _vaultState = LabelAt("", 0, y, 520);
        _body.Controls.Add(_vaultState);
        y += 24;
        _paths = LabelAt("", 0, y, 760);
        _paths.Height = 58;
        _body.Controls.Add(_paths);
        y += 66;

        // Measured buttons + cumulative X: fixed widths clipped "Sao lưu DB"/"Xuất JSON"
        // at 150% DPI, where labels are 1.5x wider than the 96-DPI design.
        int x = 0;
        foreach (var (text, action, primary, min) in new (string, Action, bool, int)[]
                 {
                     ("Lưu cài đặt", Save, true, 130),
                     ("Sao lưu DB", () => _runtime.BackupNow(), false, 100),
                     ("Xuất CSV", () => _runtime.ExportCsv(), false, 90),
                     ("Xuất JSON", () => _runtime.ExportJson(), false, 95),
                 })
        {
            var button = Ui.AutoButton(text, action, 34, primary: primary, minWidth: min);
            button.Location = new Point(x, y);
            _body.Controls.Add(button);
            x += button.Width + 8;
        }
        y += 44;

        x = 0;
        foreach (var (text, action, min) in new (string, Action, int)[]
                 {
                     ("Chẩn đoán", () => _runtime.ExportDiagnostics(), 100),
                     ("Mở nhật ký", () => _runtime.OpenLogs(), 100),
                     ("Thư mục app", () => _runtime.OpenAppFolder(), 110),
                     ("Đổi passphrase", OnChangePassphrase, 120),
                     ("Xoá dữ liệu", () => _runtime.ClearData(), 110),
                 })
        {
            var button = Ui.AutoButton(text, action, 32, minWidth: min);
            button.Location = new Point(x, y);
            _body.Controls.Add(button);
            x += button.Width + 8;
        }
        y += 42;

        var about = LabelAt(
            AppInfo.Name + " · v" + AppInfo.Version + " · " + (runtime.IsDemo ? "DEMO" : "portable") +
            Environment.NewLine +
            "Dữ liệu chỉ nằm trên máy. Không upload prompt/completion. " +
            "OpenRouter dùng key trong vault và có thể đối soát generation khi request đi qua gateway.",
            0, y, 760);
        about.Height = 48;
        about.ForeColor = Theme.TextDim;
        _body.Controls.Add(about);

        UpdateStartupLabel();
        RefreshData(runtime.State.Current);
    }

    private int Section(string text, int y)
    {
        var label = Ui.Section(text, 0, y, 760);
        _body.Controls.Add(label);
        return y + 24;
    }

    private static Label LabelAt(string text, int x, int y, int width = 160)
    {
        return new Label
        {
            Text = text, Location = new Point(x, y), AutoSize = true,
            ForeColor = Theme.TextGray, BackColor = Color.Transparent,
            Font = new Font("Segoe UI", 8.7f),
        };
    }

    private NumericUpDown AddNumeric(string label, int y, int value, int min, int max, int step)
    {
        _body.Controls.Add(LabelAt(label, 0, y + 2));
        var numeric = new NumericUpDown
        {
            Location = new Point(260, y), Width = 110, Minimum = min, Maximum = max,
            Increment = step, Value = Math.Clamp(value, min, max),
            BackColor = Theme.BgInput, ForeColor = Theme.TextWhite, BorderStyle = BorderStyle.FixedSingle,
        };
        _body.Controls.Add(numeric);
        return numeric;
    }

    private CheckBox AddCheck(string text, int y, bool value)
    {
        var check = new CheckBox
        {
            Text = text, Location = new Point(0, y), AutoSize = true, Checked = value,
            ForeColor = Theme.TextWhite, BackColor = Color.Transparent, Cursor = Cursors.Hand,
        };
        _body.Controls.Add(check);
        return check;
    }

    private ComboBox AddCombo(int y, string[] items, int width)
    {
        var combo = new ComboBox
        {
            Location = new Point(170, y), Width = width, DropDownStyle = ComboBoxStyle.DropDownList,
            BackColor = Theme.BgInput, ForeColor = Theme.TextWhite, FlatStyle = FlatStyle.Flat,
        };
        combo.Items.AddRange(items);
        combo.SelectedIndex = (int)StatsWindowExtensions.Parse(ConfigManager.Current.Overlay.StatsWindow);
        return combo;
    }

    private void Save()
    {
        try
        {
            var cfg = ConfigManager.Current;
            bool gatewayWasEnabled = cfg.Gateway.Enabled;
            int gatewayWasPort = cfg.Gateway.Port;
            cfg.Alerts.WarnPercent = (int)_warn.Value;
            cfg.Alerts.HotPercent = Math.Max((int)_warn.Value + 1, (int)_hot.Value);
            cfg.Gateway.Enabled = _gatewayEnabled.Checked;
            cfg.Gateway.Port = (int)_gatewayPort.Value;
            cfg.Gateway.IncludeUsageOption = _includeUsage.Checked;
            ConfigManager.Save();
            StartupManager.SetEnabled(_autostart.Checked);
            _runtime.Overlay.UpdateData(_runtime.State.Current);
            UpdateStartupLabel();
            bool gatewayChanged = gatewayWasEnabled != cfg.Gateway.Enabled || gatewayWasPort != cfg.Gateway.Port;
            if (gatewayChanged) _ = RestartGatewayAsync();
            MessageBox.Show(FindForm(), "Đã lưu cài đặt." +
                                        (gatewayChanged ? Environment.NewLine + "Gateway đang khởi động lại." : ""),
                "Cài đặt", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(FindForm(), "Lưu lỗi: " + SecretRedactor.Redact(ex.Message),
                "Cài đặt", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void UpdateStartupLabel()
    {
        var state = StartupManager.GetState();
        _startupState.Text = "Tự chạy cùng Windows: " + state.Message;
        _startupState.ForeColor = state.BlockedByWindows ? Theme.Orange
            : state.RegistryPresent && state.PathMatches ? Theme.Green : Theme.TextGray;
    }

    private void OnChangePassphrase()
    {
        if (!_runtime.Vault.IsUnlocked)
        {
            MessageBox.Show(FindForm(), "Cần mở khoá vault trước.", "Vault",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        using var form = new ChangePassphraseForm(_runtime.Vault);
        form.ShowDialog(FindForm());
    }

    private async Task RestartGatewayAsync()
    {
        try { await _runtime.RestartGatewayAsync(); }
        catch (Exception ex)
        {
            MessageBox.Show(FindForm(), "Không khởi động lại được gateway: " + SecretRedactor.Redact(ex.Message),
                "Gateway", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    public void RefreshData(UsageSnapshot snapshot)
    {
        if (IsDisposed) return;
        _vaultState.Text = snapshot.VaultLocked
            ? "Vault: đang khoá"
            : "Vault: đã mở · " + _runtime.Vault.SecretNames.Count + " khoá";
        _vaultState.ForeColor = snapshot.VaultLocked ? Theme.Orange : Theme.Green;
        if (!ContainsFocus)
        {
            // DisplayPanel writes the same settings; re-read them so this cached panel
            // cannot save a stale value back over a newer one.
            var cfg = ConfigManager.Current;
            _warn.Value = Math.Clamp(cfg.Alerts.WarnPercent, 1, 99);
            _hot.Value = Math.Clamp(cfg.Alerts.HotPercent, 2, 100);
            _gatewayEnabled.Checked = cfg.Gateway.Enabled;
            _gatewayPort.Value = Math.Clamp(cfg.Gateway.Port, 1024, 65535);
            _includeUsage.Checked = cfg.Gateway.IncludeUsageOption;
        }
        _paths.Text = "Dữ liệu: " + AppPaths.DataDirectory +
                      (AppPaths.IsFallback ? " (dự phòng)" : "") +
                      Environment.NewLine +
                      "Cấu hình: " + AppPaths.ConfigPath +
                      Environment.NewLine +
                      "CSDL: " + AppPaths.DbPath + "  ·  " + DbSizeText();
        _paths.Height = 58;
        _paths.ForeColor = Theme.TextDim;
        UpdateStartupLabel();
    }

    private static string DbSizeText()
    {
        try
        {
            var info = new FileInfo(AppPaths.DbPath);
            return Fmt.Bytes(info.Exists ? info.Length : 0);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Fmt.Missing;
        }
    }
}
