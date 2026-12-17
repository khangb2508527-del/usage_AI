using AiUsage.Core;
using AiUsage.Providers;

namespace AiUsage.App.UI;

public sealed class VaultUnlockForm : Form
{
    private readonly Vault _vault;
    private readonly bool _create;
    private readonly TextBox _pass;
    private readonly TextBox _confirm;
    private readonly Label _status;
    private readonly Button _action;

    public VaultUnlockForm(Vault vault)
    {
        _vault = vault;
        _create = !vault.Exists;
        Text = _create ? "Tạo vault bảo mật" : "Mở khoá vault";
        ClientSize = new Size(470, _create ? 330 : 270);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Theme.BgMain;
        ForeColor = Theme.TextWhite;
        Font = new Font("Segoe UI", 9.5f);

        var titleLabel = Ui.Label(_create ? "Tạo vault cho API key" : "Nhập passphrase vault",
            15f, Theme.TextWhite, true, 430, 32);
        titleLabel.Location = new Point(20, 14);
        Controls.Add(titleLabel);
        Controls.Add(new Panel { BackColor = Theme.Accent, Location = new Point(20, 50), Size = new Size(430, 2) });

        int y = 68;
        Controls.Add(new Label
        {
            Text = _create
                ? "Passphrase bảo vệ API key trong thư mục portable.\nTối thiểu 12 ký tự. Không có cơ chế khôi phục."
                : "Vault đã tồn tại. Nhập passphrase để mở khoá.\nNếu quên, bạn phải nhập lại API key.",
            Location = new Point(20, y), Size = new Size(430, 40),
            ForeColor = Theme.TextGray, Font = new Font("Segoe UI", 8.7f),
        });
        y += 48;
        Controls.Add(new Label { Text = "Passphrase", Location = new Point(20, y), AutoSize = true, ForeColor = Theme.TextGray });
        y += 20;
        _pass = new TextBox
        {
            Location = new Point(20, y), Width = 430, UseSystemPasswordChar = true,
            BackColor = Theme.BgInput, ForeColor = Theme.TextWhite, BorderStyle = BorderStyle.FixedSingle,
        };
        Controls.Add(_pass);
        y += 34;

        _confirm = new TextBox
        {
            Location = new Point(20, y), Width = 430, UseSystemPasswordChar = true,
            BackColor = Theme.BgInput, ForeColor = Theme.TextWhite, BorderStyle = BorderStyle.FixedSingle,
            Visible = _create,
        };
        if (_create)
        {
            Controls.Add(new Label { Text = "Nhập lại passphrase", Location = new Point(20, y - 20), AutoSize = true, ForeColor = Theme.TextGray });
            Controls.Add(_confirm);
            y += 34;
        }

        _status = new Label
        {
            Location = new Point(20, y), Size = new Size(430, 36),
            ForeColor = Theme.Orange, Font = new Font("Segoe UI", 8.5f),
        };
        Controls.Add(_status);
        y += 40;

        _action = Ui.Button(_create ? "Tạo vault" : "Mở khoá", OnAction, 150, 36, primary: true);
        _action.Location = new Point(20, y);
        Controls.Add(_action);
        var cancel = Ui.Button("Huỷ", () => { DialogResult = DialogResult.Cancel; Close(); }, 100, 36);
        cancel.Location = new Point(180, y);
        Controls.Add(cancel);

        if (!_create)
        {
            var reset = new LinkLabel
            {
                Text = "Quên passphrase? Xoá vault và nhập lại key",
                Location = new Point(20, y + 46), AutoSize = true,
                LinkColor = Theme.TextGray, ActiveLinkColor = Theme.Orange,
            };
            reset.LinkClicked += (_, _) =>
            {
                if (MessageBox.Show(this,
                        "Xoá secrets.vault? Toàn bộ API key đã lưu sẽ mất và phải nhập lại.\n" +
                        "Dữ liệu usage trong usage.db vẫn còn.",
                        "Xoá vault", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
                _vault.Delete();
                DialogResult = DialogResult.Retry;
                Close();
            };
            Controls.Add(reset);
        }

        AcceptButton = _action;
        Shown += (_, _) => _pass.Focus();
    }

    private void OnAction()
    {
        string pass = _pass.Text;
        try
        {
            if (_create)
            {
                if (pass != _confirm.Text) { _status.Text = "Passphrase nhập lại không khớp."; return; }
                Vault.ValidatePassphrase(pass);
                _vault.Create(pass);
                Log.Info("Vault đã tạo qua wizard.");
            }
            else
            {
                if (!_vault.UnlockWithPassphrase(pass))
                {
                    _status.Text = _vault.LastError ?? "Passphrase không đúng.";
                    _pass.SelectAll();
                    return;
                }
            }
            DialogResult = DialogResult.OK;
            Close();
        }
        catch (Exception ex)
        {
            _status.Text = SecretRedactor.Redact(ex.Message);
        }
    }
}

public sealed class ChangePassphraseForm : Form
{
    private readonly Vault _vault;
    private readonly TextBox _current;
    private readonly TextBox _next;
    private readonly TextBox _confirm;
    private readonly Label _status;

    public ChangePassphraseForm(Vault vault)
    {
        _vault = vault;
        Text = "Đổi passphrase vault";
        ClientSize = new Size(460, 300);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Theme.BgMain;
        ForeColor = Theme.TextWhite;
        Font = new Font("Segoe UI", 9.5f);
        int y = 20;
        var changeTitle = Ui.Label("Đổi passphrase vault", 14f, Theme.TextWhite, true, 420, 28);
        changeTitle.Location = new Point(20, y);
        Controls.Add(changeTitle);
        y += 36;
        _current = AddField("Passphrase hiện tại", ref y);
        _next = AddField("Passphrase mới (>= 12 ký tự)", ref y);
        _confirm = AddField("Nhập lại passphrase mới", ref y);
        _status = new Label { Location = new Point(20, y), Size = new Size(420, 34), ForeColor = Theme.Orange };
        Controls.Add(_status);
        y += 38;
        var ok = Ui.Button("Đổi", OnOk, 120, 34, primary: true);
        ok.Location = new Point(20, y);
        Controls.Add(ok);
        var cancel = Ui.Button("Huỷ", () => Close(), 100, 34);
        cancel.Location = new Point(150, y);
        Controls.Add(cancel);
        AcceptButton = ok;
    }

    private static Label SetLoc(Label label, int x, int y) { label.Location = new Point(x, y); return label; }

    private TextBox AddField(string label, ref int y)
    {
        Controls.Add(new Label { Text = label, Location = new Point(20, y), AutoSize = true, ForeColor = Theme.TextGray });
        y += 20;
        var box = new TextBox
        {
            Location = new Point(20, y), Width = 420, UseSystemPasswordChar = true,
            BackColor = Theme.BgInput, ForeColor = Theme.TextWhite, BorderStyle = BorderStyle.FixedSingle,
        };
        Controls.Add(box);
        y += 34;
        return box;
    }

    private void OnOk()
    {
        if (_next.Text != _confirm.Text) { _status.Text = "Passphrase mới nhập lại không khớp."; return; }
        try
        {
            Vault.ValidatePassphrase(_next.Text);
            if (!_vault.ChangePassphrase(_current.Text, _next.Text))
            {
                _status.Text = "Passphrase hiện tại không đúng.";
                return;
            }
            MessageBox.Show(this, "Đã đổi passphrase. DPAPI wrap đã được tạo lại trên máy này.",
                "Vault", MessageBoxButtons.OK, MessageBoxIcon.Information);
            Close();
        }
        catch (Exception ex)
        {
            _status.Text = SecretRedactor.Redact(ex.Message);
        }
    }
}

public sealed class ProviderKeyForm : Form
{
    private const string OpenRouterPrefix = "sk-or-v1-";
    private const string ManagementKeysUrl = "https://openrouter.ai/settings/management-keys";
    private static readonly Font ChipFont = new("Segoe UI", 9f);
    private static readonly Font ChipFontBold = new("Segoe UI", 9f, FontStyle.Bold);

    private ProviderKind _provider;
    private ProviderSettings _providerSettings;
    private readonly AppSettings _settings;
    private readonly Vault _vault;
    private readonly TextBox _display;
    private readonly TextBox _key;
    private readonly TextBox _management;
    private readonly TextBox _baseUrl;
    private readonly NumericUpDown _poll;
    private readonly CheckBox _enabled;
    private readonly Label _status;
    private readonly Label _detectHint;
    private readonly Label _managementLabel;
    private readonly Label _managementNote;
    private readonly LinkLabel _managementLink;
    private readonly Button _test;
    private readonly Dictionary<ProviderKind, Button> _chips = new();
    private bool _manualChoice;

    public ProviderKeyForm(ProviderKind provider, AppSettings settings, Vault vault)
    {
        _provider = provider;
        _settings = settings;
        _vault = vault;
        _providerSettings = settings.Provider(provider);
        Text = "Thêm key — " + provider.ToDisplay();
        ClientSize = new Size(580, 610);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Theme.BgMain;
        ForeColor = Theme.TextWhite;
        Font = new Font("Segoe UI", 9.5f);

        var header = Ui.Label("Dán key vào đây", 16f, Theme.TextWhite, true, 420, 30);
        header.Location = new Point(24, 16);
        Controls.Add(header);
        Controls.Add(new Panel { BackColor = Theme.Accent, Location = new Point(24, 50), Size = new Size(532, 2) });

        Controls.Add(new Label
        {
            Text = "Dán key OpenRouter (sk-or-v1-…), OrcaRouter hoặc OpenCode Go — tự nhận diện provider.\n" +
                   "Autodetect chỉ chọn provider; bạn vẫn có thể chọn tay ở hàng dưới.",
            Location = new Point(24, 60), Size = new Size(532, 36),
            ForeColor = Theme.TextGray, Font = new Font("Segoe UI", 8.6f),
            AutoSize = false, UseMnemonic = false,
        });

        Controls.Add(new Label
        {
            Text = "API key (gọi model / gateway)",
            Location = new Point(24, 100), AutoSize = true, ForeColor = Theme.TextGray,
        });
        _key = AddFixedBox(24, 120, 532, password: true);

        _detectHint = Ui.Value("", 8.6f, Theme.TextGray, 24, 156, 352, 22);
        Controls.Add(_detectHint);
        var detect = Ui.AutoButton("Nhận diện", DetectNow, 24, minWidth: 108);
        detect.Location = new Point(448, 154);
        Controls.Add(detect);

        Controls.Add(new Label
        {
            Text = "Provider (chọn tay nếu key không tự nhận diện)",
            Location = new Point(24, 188), AutoSize = true, ForeColor = Theme.TextGray,
        });
        int chipX = 24;
        foreach (var kind in ProviderKindExtensions.All)
        {
            var chip = new Button
            {
                Text = kind.ToDisplay(),
                Location = new Point(chipX, 208), Size = new Size(156, 30),
                FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand, Font = ChipFont,
                BackColor = Theme.BgToggle, ForeColor = Theme.TextGray,
                UseMnemonic = false,
            };
            chip.FlatAppearance.BorderColor = Theme.Border;
            chip.FlatAppearance.BorderSize = 1;
            var chosen = kind;
            chip.Click += (_, _) => ChooseProvider(chosen);
            Controls.Add(chip);
            _chips[kind] = chip;
            chipX += 164;
        }

        Controls.Add(new Label { Text = "Tên hiển thị", Location = new Point(24, 250), AutoSize = true, ForeColor = Theme.TextGray });
        _display = AddFixedBox(24, 268, 532);

        _managementLabel = new Label
        {
            Text = "Management key (chỉ đọc lịch sử 30 ngày — tạo ở openrouter.ai/settings/management-keys)",
            Location = new Point(24, 306), Size = new Size(532, 34),
            ForeColor = Theme.TextGray, Font = new Font("Segoe UI", 8.6f),
            AutoSize = false, UseMnemonic = false,
        };
        Controls.Add(_managementLabel);
        _management = AddFixedBox(24, 342, 532, password: true);
        _managementNote = new Label
        {
            Location = new Point(24, 378), Size = new Size(360, 18),
            ForeColor = Theme.TextDim, Font = new Font("Segoe UI", 8.2f),
            AutoSize = false, UseMnemonic = false,
        };
        Controls.Add(_managementNote);
        _managementLink = new LinkLabel
        {
            Text = "Mở trang tạo key",
            Location = new Point(392, 376), Size = new Size(164, 18),
            TextAlign = ContentAlignment.MiddleRight,
            LinkColor = Theme.Cyan, ActiveLinkColor = Theme.Accent,
            Font = new Font("Segoe UI", 8.4f), UseMnemonic = false,
        };
        _managementLink.LinkClicked += (_, _) => OpenManagementKeysPage();
        Controls.Add(_managementLink);

        Controls.Add(new Label { Text = "Base URL (mặc định của provider)", Location = new Point(24, 402), AutoSize = true, ForeColor = Theme.TextGray });
        _baseUrl = AddFixedBox(24, 420, 532);

        Controls.Add(new Label { Text = "Chu kỳ poll (giây)", Location = new Point(24, 458), AutoSize = true, ForeColor = Theme.TextGray });
        _poll = new NumericUpDown
        {
            Location = new Point(24, 476), Width = 100, Minimum = 5, Maximum = 3600,
            Value = Math.Clamp(_providerSettings.PollSeconds, 5, 3600),
            BackColor = Theme.BgInput, ForeColor = Theme.TextWhite, BorderStyle = BorderStyle.FixedSingle,
        };
        Controls.Add(_poll);
        _enabled = new CheckBox
        {
            Text = "Bật provider này", Location = new Point(150, 480), AutoSize = true,
            Checked = _providerSettings.Enabled, ForeColor = Theme.TextWhite, BackColor = Color.Transparent,
        };
        Controls.Add(_enabled);

        _status = new Label
        {
            Location = new Point(24, 512), Size = new Size(532, 56),
            ForeColor = Theme.TextGray, Font = new Font("Segoe UI", 8.6f),
            AutoSize = false, UseMnemonic = false,
        };
        Controls.Add(_status);

        var save = Ui.Button("Lưu", OnSave, 100, 34, primary: true);
        save.Location = new Point(24, 570);
        Controls.Add(save);
        _test = Ui.Button("Kiểm tra kết nối", OnTest, 150, 34);
        _test.Location = new Point(132, 570);
        Controls.Add(_test);
        var disconnect = Ui.Button("Ngắt kết nối", OnDisconnect, 130, 34);
        disconnect.Location = new Point(290, 570);
        Controls.Add(disconnect);
        var cancel = Ui.Button("Đóng", () => Close(), 80, 34);
        cancel.Location = new Point(428, 570);
        Controls.Add(cancel);
        AcceptButton = save;

        _key.TextChanged += (_, _) => OnKeyTextChanged();
        ApplyProvider(provider);
    }

    private TextBox AddFixedBox(int x, int y, int width, bool password = false)
    {
        var box = new TextBox
        {
            Location = new Point(x, y), Width = width,
            UseSystemPasswordChar = password,
            BackColor = Theme.BgInput, ForeColor = Theme.TextWhite, BorderStyle = BorderStyle.FixedSingle,
        };
        Controls.Add(box);
        return box;
    }

    /// <summary>Local prefix check only: this never hits the network per keystroke.</summary>
    internal static ProviderKind? DetectProvider(string? value)
    {
        string key = (value ?? "").Trim();
        if (key.Length == 0) return null;
        if (key.StartsWith(OpenRouterPrefix, StringComparison.OrdinalIgnoreCase)) return ProviderKind.OpenRouter;
        return null;
    }

    private void OnKeyTextChanged()
    {
        var detected = DetectProvider(_key.Text);
        if (detected is { } kind)
        {
            if (_provider != kind)
            {
                if (_manualChoice)
                {
                    _detectHint.ForeColor = Theme.Yellow;
                    _detectHint.Text = "Key trông giống " + kind.ToDisplay() + " — bạn đã chọn tay " + _provider.ToDisplay() + ".";
                    return;
                }
                ApplyProvider(kind, autoFillBase: true);
            }
            _detectHint.ForeColor = Theme.Green;
            _detectHint.Text = "Đã nhận diện: " + kind.ToDisplay();
        }
        else if (_key.Text.Trim().Length > 0)
        {
            _detectHint.ForeColor = Theme.TextGray;
            _detectHint.Text = "Chưa nhận diện được — chọn provider bên dưới.";
        }
        else
        {
            _detectHint.ForeColor = Theme.TextGray;
            _detectHint.Text = "";
        }
    }

    private void DetectNow()
    {
        _manualChoice = false;
        OnKeyTextChanged();
        if (DetectProvider(_key.Text) == null && _key.Text.Trim().Length > 0)
        {
            _detectHint.ForeColor = Theme.Orange;
            _detectHint.Text = "Không thấy tiền tố sk-or-v1- — chọn provider ở hàng dưới.";
        }
    }

    private void ChooseProvider(ProviderKind kind)
    {
        _manualChoice = true;
        ApplyProvider(kind);
        var detected = DetectProvider(_key.Text);
        if (detected is { } d && d != kind)
        {
            _detectHint.ForeColor = Theme.Yellow;
            _detectHint.Text = "Key trông giống " + d.ToDisplay() + " — bạn đã chọn tay " + kind.ToDisplay() + ".";
        }
        else if (detected == kind)
        {
            _detectHint.ForeColor = Theme.Green;
            _detectHint.Text = "Đã chọn: " + kind.ToDisplay();
        }
    }

    private void ApplyProvider(ProviderKind kind, bool autoFillBase = false)
    {
        _provider = kind;
        _providerSettings = _settings.Provider(kind);
        var defaults = ProviderSettings.CreateDefault(kind);
        Text = "Thêm key — " + kind.ToDisplay();

        if (autoFillBase || _baseUrl.Text.Trim().Length == 0 || IsProviderDefaultBase(_baseUrl.Text))
            _baseUrl.Text = string.IsNullOrWhiteSpace(_providerSettings.BaseUrl)
                ? defaults.BaseUrl : _providerSettings.BaseUrl;
        if (IsProviderDefaultDisplay(_display.Text))
            _display.Text = string.IsNullOrWhiteSpace(_providerSettings.DisplayName)
                ? defaults.DisplayName : _providerSettings.DisplayName;

        _poll.Value = Math.Clamp(_providerSettings.PollSeconds, 5, 3600);

        string? existing = _vault.GetSecret(_providerSettings.VaultKey);
        // First-time setup: saving a brand-new key should start collecting data without a
        // second trip back to tick "Bật". An existing key keeps whatever the user chose.
        _enabled.Checked = _providerSettings.Enabled || existing == null;
        _key.PlaceholderText = existing != null
            ? "Đã lưu " + SecretRedactor.MaskToken(existing) + " — dán key mới để thay"
            : "Dán key vào đây (Ctrl+V)";

        bool openRouter = kind == ProviderKind.OpenRouter;
        _management.Visible = openRouter;
        _managementLabel.Visible = openRouter;
        _managementLink.Visible = openRouter;
        _managementNote.Visible = true;
        if (openRouter)
        {
            _management.PlaceholderText = _vault.GetSecret(_providerSettings.ManagementVaultKey) != null
                ? "Đã lưu management key — để trống nếu không đổi"
                : "Tuỳ chọn — dán management key nếu có";
            _managementNote.Text = "Tuỳ chọn — thiếu key này vẫn gọi model bằng API key ở trên.";
        }
        else
        {
            _management.Text = "";
            _managementNote.Text = "Provider này chỉ cần một API key.";
        }

        _status.ForeColor = Theme.TextGray;
        _status.Text = kind switch
        {
            ProviderKind.OpenRouter => "Kiểm tra sẽ thử /key (API key), /credits và /activity (lịch sử 30 ngày).",
            ProviderKind.OrcaRouter => "Kiểm tra đọc /metrics/workspace (số liệu workspace 30 ngày).",
            _ => "Kiểm tra đọc quota tại /inference/go/v1/usage.",
        };

        foreach (var (chipKind, chip) in _chips)
        {
            bool selected = chipKind == kind;
            chip.BackColor = selected ? Theme.Accent : Theme.BgToggle;
            chip.ForeColor = selected ? Theme.BgMain : Theme.TextGray;
            chip.Font = selected ? ChipFontBold : ChipFont;
        }
    }

    private static bool IsProviderDefaultBase(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return true;
        foreach (var kind in ProviderKindExtensions.All)
        {
            string candidate = ProviderSettings.CreateDefault(kind).BaseUrl.TrimEnd('/');
            if (string.Equals(url.Trim().TrimEnd('/'), candidate, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    private static bool IsProviderDefaultDisplay(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return true;
        foreach (var kind in ProviderKindExtensions.All)
            if (string.Equals(name.Trim(), kind.ToDisplay(), StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    private void OpenManagementKeysPage()
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(ManagementKeysUrl)
            {
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            Log.Warn("Mở trang management key: " + ex.Message);
        }
    }

    private void OnSave()
    {
        try
        {
            string typed = _key.Text.Trim();
            if (typed.Length == 0 && !_vault.HasSecret(_providerSettings.VaultKey))
            {
                _status.ForeColor = Theme.Orange;
                _status.Text = "Cần nhập API key lần đầu cho " + _provider.ToDisplay() + ".";
                return;
            }
            if (typed.Length > 0)
                _vault.SetSecret(_providerSettings.VaultKey, typed);
            if (_provider == ProviderKind.OpenRouter && !string.IsNullOrWhiteSpace(_management.Text))
                _vault.SetSecret(_providerSettings.ManagementVaultKey, _management.Text.Trim());

            _providerSettings.DisplayName = string.IsNullOrWhiteSpace(_display.Text)
                ? _provider.ToDisplay() : _display.Text.Trim();
            _providerSettings.BaseUrl = string.IsNullOrWhiteSpace(_baseUrl.Text)
                ? ProviderSettings.CreateDefault(_provider).BaseUrl : _baseUrl.Text.Trim();
            _providerSettings.PollSeconds = (int)_poll.Value;
            _providerSettings.Enabled = _enabled.Checked;
            ConfigManager.Save();
            AppState.Runtime?.SetProviderEnabled(_provider, _enabled.Checked);
            bool hasManagement = _provider == ProviderKind.OpenRouter &&
                !string.IsNullOrWhiteSpace(_vault.GetSecret(_providerSettings.ManagementVaultKey));
            _status.ForeColor = Theme.Green;
            _status.Text = "Đã lưu key " + _provider.ToDisplay() +
                           ". Scheduler dùng key mới ở chu kỳ kế tiếp" +
                           (!hasManagement && _provider == ProviderKind.OpenRouter
                               ? "; chưa có Management key nên lịch sử 30 ngày sẽ trống."
                               : ".");
            Log.Info("Đã lưu cấu hình provider " + _provider);
            AppState.Runtime?.SyncNow(_provider);
        }
        catch (Exception ex)
        {
            _status.ForeColor = Theme.Red;
            _status.Text = SecretRedactor.Redact(ex.Message);
        }
    }

    private async void OnTest()
    {
        _test.Enabled = false;
        _status.ForeColor = Theme.TextGray;
        _status.Text = "Đang kiểm tra...";
        try
        {
            // Use the key currently typed, without requiring Save.
            string? key = string.IsNullOrWhiteSpace(_key.Text)
                ? _vault.GetSecret(_providerSettings.VaultKey)
                : _key.Text.Trim();
            if (string.IsNullOrWhiteSpace(key))
            {
                _status.ForeColor = Theme.Orange;
                _status.Text = "Chưa có API key để kiểm tra.";
                return;
            }
            string? management = _provider == ProviderKind.OpenRouter
                ? (string.IsNullOrWhiteSpace(_management.Text)
                    ? _vault.GetSecret(_providerSettings.ManagementVaultKey)
                    : _management.Text.Trim())
                : null;

            var tempSettings = new ProviderSettings
            {
                Enabled = true,
                DisplayName = _providerSettings.DisplayName,
                AccountId = _providerSettings.AccountId,
                BaseUrl = string.IsNullOrWhiteSpace(_baseUrl.Text) ? _providerSettings.BaseUrl : _baseUrl.Text.Trim(),
                PollSeconds = _providerSettings.PollSeconds,
                VaultKey = _providerSettings.VaultKey,
                ManagementVaultKey = _providerSettings.ManagementVaultKey,
            };
            var clone = CloneSettingsWith(tempSettings);
            CreateTempVault(key, management);
            try
            {
                if (_provider == ProviderKind.OpenRouter)
                {
                    _status.Text = await ProbeOpenRouterAsync(clone, key, management);
                    _status.ForeColor = ProbeColor(_status.Text);
                }
                else
                {
                    var adapter = ProviderAdapterFactory.Create(_provider, clone, _tempVault!);
                    var status = await adapter.TestConnectionAsync(CancellationToken.None);
                    bool ok = status == ConnectionStatus.Connected;
                    string endpoint = _provider == ProviderKind.OrcaRouter
                        ? "/metrics/workspace"
                        : "/inference/go/v1/usage";
                    _status.ForeColor = ok ? Theme.Green : Ui.ConnectionColor(status);
                    _status.Text = (ok ? "✓ " : "✗ ") + "Kết nối: " + status.ToLabel() +
                                   "\r\n" + (ok
                                       ? endpoint + " đọc được — số liệu sẽ xuất hiện ở lần sync kế tiếp."
                                       : "Chưa đọc được " + endpoint + ". Key hoặc Base URL chưa đúng.");
                }
            }
            finally
            {
                DeleteTempVault();
            }
        }
        catch (ProviderApiException ex)
        {
            _status.ForeColor = Theme.Red;
            _status.Text = "✗ " + SecretRedactor.Redact(ex.Message);
        }
        catch (Exception ex)
        {
            _status.ForeColor = Theme.Red;
            _status.Text = "✗ " + SecretRedactor.Redact(ex.Message);
        }
        finally
        {
            _test.Enabled = true;
        }
    }

    /// <summary>
    /// Names each OpenRouter check instead of reducing everything to one status: /key proves the
    /// API key, /credits proves the balance, /activity proves the management key. Currency/booleans
    /// only — the key material never appears in the result text.
    /// </summary>
    private async Task<string> ProbeOpenRouterAsync(AppSettings testSettings, string key, string? management)
    {
        var lines = new List<string>();
        bool keyOk = false;
        var adapter = (OpenRouterAdapter)ProviderAdapterFactory.Create(ProviderKind.OpenRouter, testSettings, _tempVault!);

        try
        {
            var status = await adapter.TestConnectionAsync(CancellationToken.None);
            keyOk = status == ConnectionStatus.Connected;
            lines.Add(keyOk
                ? "✓ Key: hợp lệ (GET /key)"
                : "✗ Key: OpenRouter từ chối key (HTTP 401/403)");
        }
        catch (ProviderApiException ex)
        {
            lines.Add("✗ Key: " + SecretRedactor.Redact(ex.Message));
        }

        if (keyOk)
        {
            try
            {
                var balance = await adapter.FetchBalanceAsync(CancellationToken.None);
                if (balance?.Source == "credits")
                    lines.Add("✓ Credits (/credits): số dư " + Fmt.Money(balance.AmountUsd));
                else if (balance?.Source == "key_limit")
                    lines.Add("• Credits (/credits): key này không đọc được — chỉ có số liệu /key");
                else
                    lines.Add("• Credits: không có số dư trả về");
            }
            catch (Exception ex)
            {
                lines.Add("• Credits (/credits): " + SecretRedactor.Redact(ex.Message));
            }

            try
            {
                if (!string.IsNullOrWhiteSpace(management))
                {
                    var activity = await adapter.FetchActivityAsync(CancellationToken.None);
                    if (activity.Ok)
                        lines.Add("✓ Activity (/activity): đọc được lịch sử 30 ngày");
                    else if (activity.NeedsManagementKey)
                        lines.Add("Key này không phải management key — lịch sử 30 ngày sẽ trống");
                    else
                        lines.Add("✗ Activity (/activity): " + SecretRedactor.Redact(activity.FailureReason ?? "không đọc được"));
                }
                else
                {
                    // No management key configured: try the API key itself so a management key pasted
                    // into the main box still gets an honest answer.
                    var probe = new OpenRouterAdapter(testSettings.Provider(ProviderKind.OpenRouter),
                        () => key, () => key);
                    var activity = await probe.FetchActivityAsync(CancellationToken.None);
                    if (activity.Ok)
                        lines.Add("✓ Activity (/activity): key này đọc được lịch sử 30 ngày — dùng luôn cho ô Management key.");
                    else
                        lines.Add("Key này không phải management key — lịch sử 30 ngày sẽ trống");
                }
            }
            catch (Exception ex)
            {
                lines.Add("• Activity (/activity): " + SecretRedactor.Redact(ex.Message));
            }
        }

        return string.Join(Environment.NewLine, lines);
    }

    private static Color ProbeColor(string text)
    {
        if (text.Contains("✗", StringComparison.Ordinal)) return Theme.Red;
        if (text.Contains("•", StringComparison.Ordinal) ||
            text.Contains("không phải management key", StringComparison.OrdinalIgnoreCase))
            return Theme.Orange;
        return Theme.Green;
    }

    private AppSettings CloneSettingsWith(ProviderSettings p)
    {
        var clone = new AppSettings
        {
            Overlay = _settings.Overlay,
            Gateway = _settings.Gateway,
            Alerts = _settings.Alerts,
            Ui = _settings.Ui,
            Autostart = _settings.Autostart,
            VaultIterations = _settings.VaultIterations,
            Providers = new Dictionary<string, ProviderSettings>(_settings.Providers, StringComparer.OrdinalIgnoreCase),
        };
        clone.Providers[_provider.ToId()] = p;
        return clone;
    }

    private Vault? _tempVault;
    private string? _tempVaultPath;

    private Vault CreateTempVault(string key, string? management = null)
    {
        _tempVaultPath = Path.Combine(Path.GetTempPath(), "aiusage-test-" + Guid.NewGuid().ToString("N") + ".vault");
        _tempVault = new Vault(_tempVaultPath);
        _tempVault.Create("test-passphrase-123456");
        _tempVault.SetSecret(_providerSettings.VaultKey, key);
        if (!string.IsNullOrWhiteSpace(management) &&
            !string.IsNullOrWhiteSpace(_providerSettings.ManagementVaultKey))
            _tempVault.SetSecret(_providerSettings.ManagementVaultKey, management);
        return _tempVault;
    }

    private void DeleteTempVault()
    {
        try { _tempVault?.Dispose(); } catch { }
        try { if (_tempVaultPath != null && File.Exists(_tempVaultPath)) File.Delete(_tempVaultPath); } catch { }
        try { if (_tempVaultPath != null && File.Exists(_tempVaultPath + ".bak")) File.Delete(_tempVaultPath + ".bak"); } catch { }
        _tempVault = null;
        _tempVaultPath = null;
    }

    private void OnDisconnect()
    {
        if (MessageBox.Show(this, "Xoá API key của " + _provider.ToDisplay() + " khỏi vault và dừng poll?",
                "Ngắt kết nối", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
        _vault.RemoveSecret(_providerSettings.VaultKey);
        if (_provider == ProviderKind.OpenRouter)
            _vault.RemoveSecret(_providerSettings.ManagementVaultKey);
        _providerSettings.Enabled = false;
        ConfigManager.Save();
        AppState.Runtime?.SetProviderEnabled(_provider, false);
        _enabled.Checked = false;
        _key.Clear();
        _key.PlaceholderText = "Dán key vào đây (Ctrl+V)";
        _status.ForeColor = Theme.TextGray;
        _status.Text = "Đã ngắt kết nối " + _provider.ToDisplay() + ".";
    }
}
