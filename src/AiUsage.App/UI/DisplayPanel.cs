using AiUsage.Core;
using Microsoft.Win32;

namespace AiUsage.App.UI;

/// <summary>
/// Overlay/display settings, hosted as a page of the single control window instead of a
/// second top-level form. Every control keeps the behaviour it had in the old separate
/// overlay-settings form: changes save immediately and are applied to the live overlay.
/// The page fills the nav content area and scrolls instead of holding a fixed 760x610.
/// </summary>
public sealed class DisplayPanel : UserControl, IRefreshable
{
    private const int ColumnWidth = 372;

    private readonly AppRuntime _runtime;
    private readonly Panel _scroll;
    private readonly Panel _board;
    private bool _overlayOn;
    private bool _updating;
    private Panel _toggleTrack = null!;
    private Panel _toggleThumb = null!;
    private Label _toggleStatus = null!;
    private Label _statusVault = null!;
    private Label _statusGateway = null!;
    private Label _statusHotkey = null!;
    private Label _statusData = null!;
    private Label _statusLast = null!;
    private Label _orKeysStatus = null!;
    private Button _vaultButton = null!;
    private Button _reconcileButton = null!;
    private CheckBox _collectOpenRouter = null!;
    private CheckBox _reconcileHistory = null!;
    private readonly List<CheckBox> _moduleChecks = new();
    private readonly EventHandler _displayChangedHandler;

    public DisplayPanel(AppRuntime runtime)
    {
        _runtime = runtime;
        BackColor = Theme.BgMain;
        ForeColor = Theme.TextWhite;
        Font = new Font("Segoe UI", 9.5f);
        _overlayOn = runtime.Overlay.Visible;

        var header = new Panel { Dock = DockStyle.Top, Height = 60, BackColor = Theme.BgMain };
        Controls.Add(header);
        var title = Ui.Label("Hiển thị", 17f, Theme.TextWhite, true, 260, 34);
        title.Location = new Point(0, 0);
        header.Controls.Add(title);
        var hint = Ui.Label("Overlay, màn hình hiển thị, dòng và chỉ số. Thay đổi được lưu ngay, không cần bấm Lưu.",
            8.8f, Theme.TextGray, false, 720, 18);
        hint.Location = new Point(0, 30);
        header.Controls.Add(hint);

        _scroll = new Panel { Dock = DockStyle.Fill, BackColor = Theme.BgMain, AutoScroll = true };
        Controls.Add(_scroll);
        // BringToFront puts the fill panel at z-order index 0, so the docked header above
        // is laid out first and the scroll area keeps what is left.
        _scroll.BringToFront();

        _board = new Panel
        {
            Location = new Point(0, 8),
            Size = new Size(ColumnWidth * 2, 320),
            BackColor = Theme.BgMain,
        };
        _scroll.Controls.Add(_board);

        BuildUi();

        _displayChangedHandler = (_, _) => RebuildLayoutDeferred();
        SystemEvents.DisplaySettingsChanged += _displayChangedHandler;
        DpiChangedAfterParent += (_, _) => RebuildLayoutDeferred();
        VisibleChanged += (_, _) =>
        {
            // SettingsPanel edits the same overlay values; rebuild when the page is
            // reopened so no slider shows (and then saves) a stale number.
            if (Visible) RebuildLayoutDeferred();
        };
        RefreshState();
    }

    private void BuildUi()
    {
        var left = new Panel { Location = new Point(0, 0), Size = new Size(ColumnWidth, 540) };
        var right = new Panel { Location = new Point(ColumnWidth, 0), Size = new Size(ColumnWidth, 540) };
        _board.Controls.Add(left);
        _board.Controls.Add(right);

        int leftY = BuildLeft(left);
        int rightY = BuildRight(right);
        int contentHeight = Math.Max(leftY, rightY);
        left.Height = right.Height = contentHeight;
        _board.Size = new Size(ColumnWidth * 2, contentHeight);
    }

    private int BuildLeft(Panel parent)
    {
        int y = 0;
        y = BuildOverlayToggle(parent, y) + 12;
        parent.Controls.Add(Ui.Section("MÀN HÌNH HIỂN THỊ", 16, y, 340));
        y += 22;
        y = BuildDisplaySettings(parent, y) + 10;
        parent.Controls.Add(Ui.Section("PROVIDER TRÊN OVERLAY", 16, y, 340));
        y += 22;
        y = BuildProviderVisibility(parent, y) + 10;
        parent.Controls.Add(Ui.Section("DÒNG HIỂN THỊ", 16, y, 340));
        y += 22;
        y = BuildModules(parent, y) + 10;
        parent.Controls.Add(Ui.Section("CHỈ SỐ HIỂN THỊ", 16, y, 340));
        y += 22;
        y = BuildMetrics(parent, y) + 10;

        var hint = Ui.Label("Overlay tự cập nhật mỗi giây cho bộ đếm, không gọi mạng.\n" +
                            "Chuột phải khi di chuyển để khoá overlay.",
            8.3f, Theme.TextDim, false, Math.Max(220, parent.Width - 32), 34);
        hint.Location = new Point(16, y);
        parent.Controls.Add(hint);
        return y + 38;
    }

    private int BuildRight(Panel parent)
    {
        int y = 0;
        parent.Controls.Add(Ui.Section("VỊ TRÍ VÀ HIỂN THỊ", 16, y, 340));
        y += 22;
        var cfg = ConfigManager.Current;
        int maxX = Screen.AllScreens.Max(s => s.WorkingArea.Width);
        int maxY = Screen.AllScreens.Max(s => s.WorkingArea.Height);
        y = AddSlider(parent, "Lề trên", cfg.Overlay.TopOffset, "px", 0, maxY, 1, y, value =>
        {
            var c = ConfigManager.Current;
            c.Overlay.TopOffset = value;
            c.Overlay.Positions.Clear();
            ConfigManager.SaveDeferred();
            _runtime.Overlay.ApplySettings();
        });
        y = AddSlider(parent, "Lề phải", cfg.Overlay.RightOffset, "px", 0, maxX, 1, y, value =>
        {
            var c = ConfigManager.Current;
            c.Overlay.RightOffset = value;
            c.Overlay.Positions.Clear();
            ConfigManager.SaveDeferred();
            _runtime.Overlay.ApplySettings();
        });
        y = AddSlider(parent, "Độ mờ", cfg.Overlay.Opacity, "/255", 0, 255, 5, y, value =>
        {
            ConfigManager.Current.Overlay.Opacity = value;
            ConfigManager.SaveDeferred();
            _runtime.Overlay.ApplySettings();
        });
        y = AddSlider(parent, "Cỡ chữ", cfg.Overlay.FontSize, "pt", 6, 28, 1, y, value =>
        {
            ConfigManager.Current.Overlay.FontSize = value;
            ConfigManager.SaveDeferred();
            _runtime.Overlay.ApplySettings();
        });
        y = AddStepper(parent, "Chu kỳ UI", cfg.Overlay.RefreshMs, "ms", 250, 5000, 250, y, value =>
        {
            ConfigManager.Current.Overlay.RefreshMs = value;
            ConfigManager.SaveDeferred();
            _runtime.Overlay.ApplySettings();
        });

        parent.Controls.Add(new Label
        {
            Text = "Cửa sổ thống kê", Location = new Point(16, y + 6), AutoSize = true, ForeColor = Theme.TextGray,
        });
        var windowCombo = new ComboBox
        {
            Location = new Point(16, y + 26), Width = 340, DropDownStyle = ComboBoxStyle.DropDownList,
            BackColor = Theme.BgInput, ForeColor = Theme.TextWhite, FlatStyle = FlatStyle.Flat,
        };
        windowCombo.Items.AddRange(new object[]
        {
            Ui.StatsWindowLabel(StatsWindow.Today),
            Ui.StatsWindowLabel(StatsWindow.Last24Hours),
            Ui.StatsWindowLabel(StatsWindow.Session),
        });
        var currentWindow = StatsWindowExtensions.Parse(ConfigManager.Current.Overlay.StatsWindow);
        windowCombo.SelectedIndex = (int)currentWindow;
        windowCombo.SelectedIndexChanged += (_, _) =>
        {
            if (_updating) return;
            var window = (StatsWindow)windowCombo.SelectedIndex;
            ConfigManager.Current.Overlay.StatsWindow = window.ToId();
            ConfigManager.SaveDeferred();
            _runtime.State.SetStatsWindow(window);
        };
        parent.Controls.Add(windowCombo);
        y += 58;

        // Hotkey lives here (with the other overlay options) instead of duplicating an
        // Overlay section on the Settings page.
        parent.Controls.Add(new Label
        {
            Text = "Hotkey bật/tắt overlay", Location = new Point(16, y + 4), AutoSize = true,
            ForeColor = Theme.TextGray,
        });
        var hotkey = new TextBox
        {
            Location = new Point(16, y + 24), Width = 340,
            Text = ConfigManager.Current.Overlay.Hotkey,
            BackColor = Theme.BgInput, ForeColor = Theme.TextWhite,
            BorderStyle = BorderStyle.FixedSingle,
        };
        hotkey.Leave += (_, _) =>
        {
            string value = string.IsNullOrWhiteSpace(hotkey.Text) ? "Ctrl+Shift+A" : hotkey.Text.Trim();
            hotkey.Text = value;
            ConfigManager.Current.Overlay.Hotkey = value;
            ConfigManager.SaveDeferred();
            _runtime.Overlay.ApplySettings();
        };
        parent.Controls.Add(hotkey);
        y += 58;

        parent.Controls.Add(Ui.Section("OPENROUTER", 16, y, 340));
        y += 22;
        y = BuildOpenRouterCard(parent, y) + 10;

        parent.Controls.Add(Ui.Section("TRẠNG THÁI", 16, y, 340));
        y += 22;
        var statusCard = Ui.Card(16, y, 340, 142);
        parent.Controls.Add(statusCard);
        _statusVault = AddStatus(statusCard, 12);
        _statusGateway = AddStatus(statusCard, 34);
        _statusHotkey = AddStatus(statusCard, 56);
        _statusData = AddStatus(statusCard, 78);
        _statusLast = AddStatus(statusCard, 100);
        _statusLast.Size = new Size(158, 18);   // chừa chỗ cho nút vault ở x=178
        _vaultButton = Ui.Button("Mở khoá vault", () => OnVault(), 150, 30);
        _vaultButton.Location = new Point(178, 106);
        statusCard.Controls.Add(_vaultButton);
        y += 152;

        var sync = Ui.Button("Đồng bộ ngay", () => _runtime.SyncNow(), 120, 34, primary: true);
        sync.Location = new Point(16, y);
        parent.Controls.Add(sync);
        var backup = Ui.Button("Sao lưu", () => _runtime.BackupNow(), 100, 34);
        backup.Location = new Point(146, y);
        parent.Controls.Add(backup);
        var logs = Ui.Button("Nhật ký", () => _runtime.OpenLogs(), 84, 34);
        logs.Location = new Point(252, y);
        parent.Controls.Add(logs);
        y += 42;

        if (ConfigManager.Current.Autostart)
        {
            var auto = Ui.Label("Tự chạy cùng Windows: đã bật", 8.5f, Theme.Green, false, 340, 18);
            auto.Location = new Point(16, y);
            parent.Controls.Add(auto);
            y += 22;
        }
        return y;
    }

    private int BuildOpenRouterCard(Panel parent, int y)
    {
        var pcfg = ConfigManager.Current.Provider(ProviderKind.OpenRouter);
        var card = Ui.Card(16, y, 340, 238);
        parent.Controls.Add(card);

        _collectOpenRouter = new CheckBox
        {
            Text = "Thu thập OpenRouter", Checked = pcfg.Enabled, AutoSize = false,
            Size = new Size(316, 22), Location = new Point(12, 10),
            ForeColor = pcfg.Enabled ? Theme.Accent : Theme.TextGray,
            BackColor = Color.Transparent, Cursor = Cursors.Hand,
        };
        _collectOpenRouter.CheckedChanged += (_, _) =>
        {
            if (_updating) return;
            _collectOpenRouter.ForeColor = _collectOpenRouter.Checked ? Theme.Accent : Theme.TextGray;
            _runtime.SetProviderEnabled(ProviderKind.OpenRouter, _collectOpenRouter.Checked);
            RefreshState();
        };
        card.Controls.Add(_collectOpenRouter);

        var poll = new StepperControl
        {
            Label = "Chu kỳ poll", Unit = "giây", Min = 5, Max = 3600, Step = 5,
            Size = new Size(316, 44), Location = new Point(12, 34),
        };
        poll.SetValue(Math.Clamp(pcfg.PollSeconds, 5, 3600));
        poll.ValueChanged += value =>
        {
            ConfigManager.Current.Provider(ProviderKind.OpenRouter).PollSeconds = value;
            ConfigManager.SaveDeferred();
        };
        card.Controls.Add(poll);

        var low = new StepperControl
        {
            Label = "Cảnh báo số dư", Unit = "USD", Min = 0, Max = 100, Step = 1,
            Size = new Size(316, 44), Location = new Point(12, 80),
        };
        low.SetValue((int)Math.Round(ConfigManager.Current.Alerts.LowBalanceUsd));
        low.ValueChanged += value =>
        {
            ConfigManager.Current.Alerts.LowBalanceUsd = value;
            ConfigManager.SaveDeferred();
            _runtime.Overlay.UpdateData(_runtime.State.Current);
        };
        card.Controls.Add(low);

        _reconcileHistory = new CheckBox
        {
            Text = "Tự đối soát 30 ngày", Checked = pcfg.ReconcileHistory, AutoSize = false,
            Size = new Size(316, 22), Location = new Point(12, 128),
            ForeColor = pcfg.ReconcileHistory ? Theme.Accent : Theme.TextGray,
            BackColor = Color.Transparent, Cursor = Cursors.Hand,
        };
        _reconcileHistory.CheckedChanged += (_, _) =>
        {
            if (_updating) return;
            _reconcileHistory.ForeColor = _reconcileHistory.Checked ? Theme.Accent : Theme.TextGray;
            ConfigManager.Current.Provider(ProviderKind.OpenRouter).ReconcileHistory = _reconcileHistory.Checked;
            ConfigManager.SaveDeferred();
        };
        card.Controls.Add(_reconcileHistory);

        _orKeysStatus = new Label
        {
            Location = new Point(12, 154), Size = new Size(316, 36),
            ForeColor = Theme.TextGray, BackColor = Color.Transparent,
            Font = new Font("Segoe UI", 8.3f),
        };
        card.Controls.Add(_orKeysStatus);

        _reconcileButton = Ui.Button("Đối soát lịch sử", () => _ = ImportOpenRouterHistoryAsync(), 152, 30);
        _reconcileButton.Location = new Point(12, 198);
        card.Controls.Add(_reconcileButton);

        var keys = Ui.AutoButton("Quản lý key", () => _runtime.ShowProviders(), 30, minWidth: 132);
        keys.Location = new Point(172, 198);
        card.Controls.Add(keys);

        return y + card.Height;
    }

    private async Task ImportOpenRouterHistoryAsync()
    {
        _reconcileButton.Enabled = false;
        try
        {
            var result = await _runtime.ImportOpenRouterHistoryAsync();
            if (result == null)
            {
                MessageBox.Show(this, "Không có dữ liệu để đối soát.", "OpenRouter",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            else
            {
                MessageBox.Show(this,
                    $"Đã đọc {result.RecordsRead} dòng, ghi {result.RecordsWritten}, bỏ qua {result.Skipped}.",
                    "Đối soát OpenRouter", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, SecretRedactor.Redact(ex.Message), "Đối soát lỗi",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            RefreshState();
        }
    }

    private static Label AddStatus(Panel card, int y)
    {
        var label = new Label
        {
            Location = new Point(12, y), Size = new Size(310, 18),
            ForeColor = Theme.TextGray, BackColor = Color.Transparent,
            Font = new Font("Segoe UI", 8.8f), AutoSize = false, AutoEllipsis = true, UseMnemonic = false,
        };
        card.Controls.Add(label);
        return label;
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

    private int BuildOverlayToggle(Panel parent, int y)
    {
        var card = Ui.Card(16, y, 340, 52, Theme.BgToggle);
        parent.Controls.Add(card);
        var label = Ui.Label("Overlay", 11f, Theme.TextWhite, true, 100, 24);
        label.Location = new Point(14, 14);
        card.Controls.Add(label);
        _toggleStatus = Ui.Label(_overlayOn ? "ON" : "OFF", 8.5f,
            _overlayOn ? Theme.Accent : Theme.TextGray, true, 40, 18);
        _toggleStatus.Location = new Point(236, 18);
        card.Controls.Add(_toggleStatus);
        _toggleTrack = new Panel
        {
            Size = new Size(48, 26), Location = new Point(280, 13),
            BackColor = Color.Transparent, Cursor = Cursors.Hand,
        };
        _toggleTrack.Paint += (_, e) =>
        {
            e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using var brush = new SolidBrush(_overlayOn ? Theme.Accent : Theme.ToggleOff);
            using var path = Ui.RoundRect(new Rectangle(0, 0, 47, 25), 13);
            e.Graphics.FillPath(brush, path);
        };
        _toggleTrack.Click += (_, _) => ToggleOverlay();
        card.Controls.Add(_toggleTrack);
        _toggleThumb = new Panel
        {
            Size = new Size(20, 20), Location = new Point(_overlayOn ? 24 : 3, 3),
            BackColor = Color.White, Cursor = Cursors.Hand,
        };
        _toggleThumb.Paint += (_, e) =>
        {
            e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            e.Graphics.Clear(_overlayOn ? Theme.Accent : Theme.ToggleOff);
            using var brush = new SolidBrush(Color.White);
            using var path = Ui.RoundRect(new Rectangle(0, 0, 19, 19), 10);
            e.Graphics.FillPath(brush, path);
        };
        _toggleThumb.Click += (_, _) => ToggleOverlay();
        _toggleTrack.Controls.Add(_toggleThumb);
        return y + card.Height;
    }

    private void ToggleOverlay()
    {
        _overlayOn = !_runtime.Overlay.Visible;
        _runtime.SetOverlayVisible(_overlayOn);
        _toggleThumb.Location = new Point(_overlayOn ? 24 : 3, 3);
        _toggleStatus.Text = _overlayOn ? "ON" : "OFF";
        _toggleStatus.ForeColor = _overlayOn ? Theme.Accent : Theme.TextGray;
        _toggleTrack.Invalidate();
        _toggleThumb.Invalidate();
    }

    private int BuildDisplaySettings(Panel parent, int y)
    {
        var screens = OverlayManager.OrderedScreens();
        var options = ConfigManager.Current.Overlay;
        var active = OverlayManager.SelectDevices(options.Mode, options.SelectedDevices,
            screens.Select(s => (s.DeviceName, s.Primary)).ToArray());
        if (options.Mode != "selected" || options.SelectedDevices.Count == 0)
        {
            options.Mode = "selected";
            options.SelectedDevices = active.ToList();
            ConfigManager.SaveDeferred();
        }

        int columns = screens.Length > 4 ? 2 : 1;
        int rows = Math.Max(1, (screens.Length + columns - 1) / columns);
        var list = new FlowLayoutPanel
        {
            Location = new Point(16, y), Size = new Size(340, rows * 28 + 8),
            BackColor = Theme.BgCard, Padding = new Padding(8, 4, 4, 4),
            FlowDirection = FlowDirection.LeftToRight, WrapContents = true,
        };
        parent.Controls.Add(list);
        foreach (var screen in screens)
        {
            string number = System.Text.RegularExpressions.Regex.Match(screen.DeviceName, @"\d+$").Value;
            var checkbox = new CheckBox
            {
                Text = columns == 1
                    ? $"Màn {number}{(screen.Primary ? " (chính)" : "")} — {screen.Bounds.Width}×{screen.Bounds.Height}"
                    : $"Màn {number}{(screen.Primary ? " (chính)" : "")}",
                Checked = active.Contains(screen.DeviceName),
                ForeColor = Theme.TextWhite,
                AutoSize = false,
                Size = new Size(columns == 1 ? 316 : 160, 24),
                Margin = new Padding(0, 0, 4, 4),
                Cursor = Cursors.Hand,
                BackColor = Color.Transparent,
            };
            string device = screen.DeviceName;
            checkbox.CheckedChanged += (_, _) =>
            {
                var current = ConfigManager.Current.Overlay;
                current.Mode = "selected";
                current.SelectedDevices.RemoveAll(item => item.Equals(device, StringComparison.OrdinalIgnoreCase));
                if (checkbox.Checked) current.SelectedDevices.Add(device);
                ConfigManager.Save();
            };
            list.Controls.Add(checkbox);
        }
        y += list.Height + 8;

        var identify = Ui.Button("Nhận diện màn", () => OverlayManager.IdentifyScreens(), 158, 32);
        identify.Location = new Point(16, y);
        parent.Controls.Add(identify);
        var move = Ui.Button("Di chuyển / khoá", () => _runtime.Overlay.SetMoveMode(!_runtime.Overlay.MoveMode), 158, 32);
        move.Location = new Point(184, y);
        parent.Controls.Add(move);
        y += 38;

        var hint = Ui.Label("Tick màn cần hiện. Bỏ hết tick để dùng màn chính.\nKéo chữ overlay; chuột phải để khoá.",
            8.3f, Theme.TextDim, false, 340, 34);
        hint.Location = new Point(16, y);
        parent.Controls.Add(hint);
        return y + 38;
    }

    private void AddToggle(Panel card, int index, string text, bool value, Action<bool> set)
    {
        int col = index % 2, row = index / 2;
        var cb = new CheckBox
        {
            Text = text, Checked = value, AutoSize = true,
            ForeColor = value ? Theme.Accent : Theme.TextGray,
            BackColor = Color.Transparent, Cursor = Cursors.Hand,
            Location = new Point(12 + col * 160, 10 + row * 28),
        };
        cb.CheckedChanged += (_, _) =>
        {
            cb.ForeColor = cb.Checked ? Theme.Accent : Theme.TextGray;
            if (_updating) return;
            set(cb.Checked);
        };
        card.Controls.Add(cb);
        _moduleChecks.Add(cb);
    }

    private int BuildProviderVisibility(Panel parent, int y)
    {
        var m = ConfigManager.Current.Overlay.Modules;
        var card = Ui.Card(16, y, 340, 72);
        parent.Controls.Add(card);
        AddToggle(card, 0, "OpenRouter", m.ShowOpenRouter, v => { m.ShowOpenRouter = v; SaveAndApply(); });
        AddToggle(card, 1, "OrcaRouter", m.ShowOrcaRouter, v => { m.ShowOrcaRouter = v; SaveAndApply(); });
        AddToggle(card, 2, "OpenCode Go", m.ShowOpenCodeGo, v =>
        {
            m.ShowOpenCodeGo = v;
            SaveAndApply();
            RebuildLayoutDeferred();
        });

        var only = Ui.Button("Chỉ OpenRouter", () =>
        {
            ConfigManager.Current.Overlay.Modules.OnlyOpenRouter();
            SaveAndApply();
            RebuildLayoutDeferred();
        }, 150, 30);
        only.Location = new Point(16, y + card.Height + 6);
        parent.Controls.Add(only);
        return y + card.Height + 42;
    }

    private int BuildModules(Panel parent, int y)
    {
        var modules = ConfigManager.Current.Overlay.Modules;
        var items = new List<(string Text, bool Value, Action<bool> Set)>
        {
            ("Providers", modules.Providers, v => { modules.Providers = v; SaveAndApply(); }),
            ("Last request", modules.LastRequest, v => { modules.LastRequest = v; SaveAndApply(); }),
            ("Balance", modules.Balance, v => { modules.Balance = v; SaveAndApply(); }),
        };
        if (modules.ShowOpenCodeGo)
            items.Add(("GO quota", modules.GoQuota, v => { modules.GoQuota = v; SaveAndApply(); }));

        int rows = (items.Count + 1) / 2;
        var card = Ui.Card(16, y, 340, rows * 28 + 16);
        parent.Controls.Add(card);
        for (int i = 0; i < items.Count; i++)
            AddToggle(card, i, items[i].Text, items[i].Value, items[i].Set);
        return y + card.Height;
    }

    private int BuildMetrics(Panel parent, int y)
    {
        var card = Ui.Card(16, y, 340, 100);
        parent.Controls.Add(card);
        var m = ConfigManager.Current.Overlay.Metrics;
        AddToggle(card, 0, "Requests", m.Requests, v => { m.Requests = v; OnMetricsChanged(); });
        AddToggle(card, 1, "Last age", m.LastAge, v => { m.LastAge = v; OnMetricsChanged(); });
        AddToggle(card, 2, "Tokens", m.Tokens, v => { m.Tokens = v; OnMetricsChanged(); });
        AddToggle(card, 3, "Cache", m.Cache, v => { m.Cache = v; OnMetricsChanged(); });
        AddToggle(card, 4, "Cost", m.Cost, v => { m.Cost = v; OnMetricsChanged(); });
        return y + card.Height;
    }

    private void OnMetricsChanged()
    {
        var m = ConfigManager.Current.Overlay.Metrics;
        if (m.Enabled == 0)
        {
            m.Cost = true;
            ConfigManager.Save();
            _runtime.Overlay.ApplySchema();
            _runtime.Overlay.UpdateData(_runtime.State.Current);
            RebuildLayoutDeferred();
            return;
        }
        ConfigManager.Save();
        _runtime.Overlay.ApplySchema();
        _runtime.Overlay.UpdateData(_runtime.State.Current);
    }

    private int AddSlider(Panel parent, string label, int value, string unit,
        int min, int max, int step, int y, Action<int> onChange)
    {
        var slider = new SliderControl
        {
            Label = label, Unit = unit, Min = min, Max = max, Step = step,
            Size = new Size(340, 54), Location = new Point(16, y),
        };
        slider.SetValue(value);
        slider.ValueChanged += onChange;
        parent.Controls.Add(slider);
        return y + 56;
    }

    private int AddStepper(Panel parent, string label, int value, string unit,
        int min, int max, int step, int y, Action<int> onChange)
    {
        var stepper = new StepperControl
        {
            Label = label, Unit = unit, Min = min, Max = max, Step = step,
            Size = new Size(340, 44), Location = new Point(16, y),
        };
        stepper.SetValue(value);
        stepper.ValueChanged += onChange;
        parent.Controls.Add(stepper);
        return y + 46;
    }

    private void SaveAndApply()
    {
        ConfigManager.Save();
        _runtime.Overlay.UpdateData(_runtime.State.Current);
    }

    private void OnVault()
    {
        if (_runtime.Vault.IsUnlocked)
        {
            if (MessageBox.Show(FindForm(), "Khoá vault? Gateway và scheduler sẽ tạm dừng.",
                    "Vault", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                _runtime.LockVault();
        }
        else
        {
            _runtime.UnlockVault();
        }
        RefreshState();
    }

    public void RefreshState()
    {
        if (IsDisposed) return;
        if (_toggleTrack is null || _statusVault is null) return;
        _updating = true;
        try
        {
            _overlayOn = _runtime.Overlay.Visible;
            _toggleThumb.Location = new Point(_overlayOn ? 24 : 3, 3);
            _toggleStatus.Text = _overlayOn ? "ON" : "OFF";
            _toggleStatus.ForeColor = _overlayOn ? Theme.Accent : Theme.TextGray;
            _toggleTrack.Invalidate();
            _toggleThumb.Invalidate();

            var snapshot = _runtime.State.Current;
            _statusVault.Text = snapshot.VaultLocked
                ? "Vault: đang khoá — key không dùng được"
                : "Vault: đã mở";
            _statusVault.ForeColor = snapshot.VaultLocked ? Theme.Orange : Theme.Green;
            _vaultButton.Text = snapshot.VaultLocked ? "Mở khoá vault" : "Khoá vault";

            _statusGateway.Text = snapshot.GatewayRunning
                ? $"Gateway: 127.0.0.1:{snapshot.GatewayPort} · {Fmt.Count(snapshot.GatewayRequests)} yêu cầu"
                : "Gateway: tắt";
            _statusGateway.ForeColor = snapshot.GatewayRunning ? Theme.Accent : Theme.TextGray;

            _statusHotkey.Text = "Hotkey: " + ConfigManager.Current.Overlay.Hotkey +
                                 (_runtime.Overlay.HotkeyError == null ? "" : " — lỗi");
            _statusHotkey.ForeColor = _runtime.Overlay.HotkeyError == null ? Theme.TextGray : Theme.Red;

            if (snapshot.Providers.Count == 0)
            {
                _statusData.Text = "Dữ liệu: " + DbSizeText() + " · chưa bật provider";
                _statusData.ForeColor = Theme.TextGray;
            }
            else
            {
                _statusData.Text = "Dữ liệu: " + DbSizeText() + " · " + string.Join(" · ", snapshot.Providers.Select(p =>
                    p.Provider.ToLabel() + " " + Fmt.Count(p.Requests) + " yêu cầu"));
                _statusData.ForeColor = Theme.TextGray;
            }

            if (snapshot.LastEvent is { } last)
            {
                _statusLast.Text = "Gần nhất: " + Fmt.Age(snapshot.GeneratedAtMs, last.CompletedAtMs) +
                                   " · " + Fmt.ShortModel(last.ActualModel ?? last.RequestedModel, 20) +
                                   " · " + last.Provider.ToLabel();
                _statusLast.ForeColor = Theme.TextWhite;
            }
            else
            {
                _statusLast.Text = "Gần nhất: chưa có request";
                _statusLast.ForeColor = Theme.TextGray;
            }

            var pcfg = ConfigManager.Current.Provider(ProviderKind.OpenRouter);
            bool unlocked = _runtime.Vault.IsUnlocked;
            bool hasApi = unlocked && _runtime.Vault.HasSecret(pcfg.VaultKey);
            bool hasManagement = unlocked && _runtime.Vault.HasSecret(pcfg.ManagementVaultKey);
            _collectOpenRouter.Checked = pcfg.Enabled;
            _collectOpenRouter.ForeColor = pcfg.Enabled ? Theme.Accent : Theme.TextGray;
            _reconcileHistory.Checked = pcfg.ReconcileHistory;
            _reconcileHistory.ForeColor = pcfg.ReconcileHistory ? Theme.Accent : Theme.TextGray;
            _orKeysStatus.Text =
                "API key: " + (hasApi ? "có" : "chưa") +
                " · Management: " + (hasManagement ? "có" : "chưa") + "\n" +
                "Số dư: /credits" + (hasManagement ? "" : " (qua API key) → /key nếu 403") +
                (unlocked ? "" : " · vault đang khoá");
            _orKeysStatus.ForeColor = hasApi ? Theme.TextGray : Theme.Orange;
            _reconcileButton.Enabled = hasManagement;
        }
        finally
        {
            _updating = false;
        }
    }

    public void RefreshData(UsageSnapshot snapshot) => RefreshState();

    private void RebuildLayout()
    {
        if (IsDisposed || _board.IsDisposed) return;
        foreach (Control child in _board.Controls.Cast<Control>().ToArray()) child.Dispose();
        _moduleChecks.Clear();
        BuildUi();
        RefreshState();
    }

    /// <summary>
    /// Không dựng lại giao diện ngay trong handler của checkbox/button: control đang
    /// phát sự kiện sẽ bị Dispose trước khi WinForms xử lý xong (ObjectDisposedException).
    /// </summary>
    private void RebuildLayoutDeferred()
    {
        if (IsDisposed || !IsHandleCreated) return;
        try { BeginInvoke(new Action(RebuildLayout)); }
        catch (InvalidOperationException) { }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            SystemEvents.DisplaySettingsChanged -= _displayChangedHandler;
        }
        base.Dispose(disposing);
    }
}
