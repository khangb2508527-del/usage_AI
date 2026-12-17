using AiUsage.Core;

namespace AiUsage.App.UI;

/// <summary>Loopback gateway status and client wiring instructions.</summary>
public sealed class GatewayPanel : UserControl, IRefreshable
{
    private readonly AppRuntime _runtime;
    private readonly Label _status;
    private readonly Label _requests;
    private readonly TextBox _baseUrl;
    private readonly TextBox _token;
    private readonly TextBox _snippet;
    private readonly CheckBox _showToken;
    private readonly CheckBox _enabled;
    private readonly CheckBox _includeUsage;
    private readonly Label _hint;

    public GatewayPanel(AppRuntime runtime)
    {
        _runtime = runtime;
        BackColor = Theme.BgMain;

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, BackColor = Theme.BgMain,
            ColumnCount = 1, RowCount = 5, Padding = new Padding(0), Margin = new Padding(0),
        };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 66));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 132));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 210));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 116));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        Controls.Add(layout);

        var header = new Panel { Dock = DockStyle.Fill, BackColor = Theme.BgMain };
        layout.Controls.Add(header, 0, 0);
        var title = Ui.Label("Gateway", 17f, Theme.TextWhite, true, 260, 34);
        title.Location = new Point(0, 0);
        header.Controls.Add(title);
        _hint = Ui.Label("Proxy loopback có xác thực. Client chỉ thấy token cục bộ; key thật nằm trong vault.",
            8.8f, Theme.TextGray, false, 720, 18);
        _hint.Location = new Point(0, 30);
        header.Controls.Add(_hint);

        var statusCard = Ui.Card(0, 0, 600, 120);
        statusCard.Dock = DockStyle.Fill;
        statusCard.Margin = new Padding(0, 0, 0, 8);
        layout.Controls.Add(statusCard, 0, 1);
        var statusTitle = Ui.Label("Trạng thái", 9.5f, Theme.TextTeal, true, 200, 20);
        statusTitle.Location = new Point(14, 10);
        statusCard.Controls.Add(statusTitle);
        _status = Ui.Label("", 11f, Theme.TextWhite, true, 520, 26);
        _status.Location = new Point(14, 34);
        statusCard.Controls.Add(_status);
        _requests = Ui.Label("", 8.8f, Theme.TextGray, false, 520, 18);
        _requests.Location = new Point(14, 64);
        statusCard.Controls.Add(_requests);

        var restart = Ui.Button("Khởi động lại gateway", OnRestart, 160, 30);
        restart.Location = new Point(14, 84);
        statusCard.Controls.Add(restart);

        var configCard = Ui.Card(0, 0, 600, 198);
        configCard.Dock = DockStyle.Fill;
        configCard.Margin = new Padding(0, 0, 0, 8);
        layout.Controls.Add(configCard, 0, 2);
        var configTitle = Ui.Label("Cấu hình client (OpenAI SDK)", 9.5f, Theme.TextTeal, true, 300, 20);
        configTitle.Location = new Point(14, 10);
        configCard.Controls.Add(configTitle);

        var baseLabel = Ui.Label("Base URL", 8.5f, Theme.TextGray, false, 90, 18);
        baseLabel.Location = new Point(14, 38);
        configCard.Controls.Add(baseLabel);
        _baseUrl = new TextBox
        {
            Location = new Point(110, 36), Width = 470, ReadOnly = true,
            BackColor = Theme.BgInput, ForeColor = Theme.TextWhite, BorderStyle = BorderStyle.FixedSingle,
            Font = new Font("Consolas", 9f),
        };
        configCard.Controls.Add(_baseUrl);
        var copyBase = Ui.Button("Copy", () => Copy(_baseUrl.Text), 64, 24);
        copyBase.Location = new Point(588, 35);
        configCard.Controls.Add(copyBase);

        var tokenLabel = Ui.Label("API key", 8.5f, Theme.TextGray, false, 90, 18);
        tokenLabel.Location = new Point(14, 70);
        configCard.Controls.Add(tokenLabel);
        _token = new TextBox
        {
            Location = new Point(110, 68), Width = 470, ReadOnly = true,
            BackColor = Theme.BgInput, ForeColor = Theme.TextWhite, BorderStyle = BorderStyle.FixedSingle,
            UseSystemPasswordChar = true, Font = new Font("Consolas", 9f),
        };
        configCard.Controls.Add(_token);
        var copyToken = Ui.Button("Copy", () => Copy(_token.Text), 64, 24);
        copyToken.Location = new Point(588, 67);
        configCard.Controls.Add(copyToken);
        _showToken = new CheckBox
        {
            Text = "Hiện token", AutoSize = true, Location = new Point(110, 96),
            ForeColor = Theme.TextGray, BackColor = Color.Transparent,
        };
        _showToken.CheckedChanged += (_, _) => _token.UseSystemPasswordChar = !_showToken.Checked;
        configCard.Controls.Add(_showToken);

        _snippet = new TextBox
        {
            Location = new Point(14, 122), Size = new Size(638, 64), Multiline = true, ReadOnly = true,
            BackColor = Theme.BgInput, ForeColor = Theme.TextGray, BorderStyle = BorderStyle.None,
            Font = new Font("Consolas", 8.3f), ScrollBars = ScrollBars.Vertical,
        };
        _snippet.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
        configCard.Controls.Add(_snippet);
        configCard.Resize += (_, _) => _snippet.Width = Math.Max(200, configCard.ClientSize.Width - 28);

        var optionsCard = Ui.Card(0, 0, 600, 104);
        optionsCard.Dock = DockStyle.Fill;
        optionsCard.Margin = new Padding(0, 0, 0, 8);
        layout.Controls.Add(optionsCard, 0, 3);
        var optionsTitle = Ui.Label("Tuỳ chọn", 9.5f, Theme.TextTeal, true, 200, 20);
        optionsTitle.Location = new Point(14, 10);
        optionsCard.Controls.Add(optionsTitle);
        _enabled = new CheckBox
        {
            Text = "Bật gateway khi mở app", AutoSize = true, Location = new Point(14, 38),
            ForeColor = Theme.TextWhite, BackColor = Color.Transparent,
        };
        _enabled.CheckedChanged += (_, _) => SaveGateway(enabled: _enabled.Checked);
        optionsCard.Controls.Add(_enabled);
        _includeUsage = new CheckBox
        {
            Text = "Tự thêm stream_options.include_usage cho request streaming (khuyến nghị)",
            AutoSize = true, Location = new Point(14, 64),
            ForeColor = Theme.TextWhite, BackColor = Color.Transparent,
        };
        _includeUsage.CheckedChanged += (_, _) => SaveGateway(includeUsage: _includeUsage.Checked);
        optionsCard.Controls.Add(_includeUsage);

        var note = Ui.Label(
            "OpenRouter: đặt base_url = http://127.0.0.1:<port>/openrouter và api_key = token ở trên.\n" +
            "Mọi request sẽ đi qua gateway để đo token/cost; key OpenRouter không bao giờ rời máy.",
            8.5f, Theme.TextDim, false, 720, 38);
        note.Dock = DockStyle.Fill;
        note.TextAlign = ContentAlignment.TopLeft;
        layout.Controls.Add(note, 0, 4);

        UpdateStatus(runtime.State.Current);
    }

    private static void Copy(string text)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(text)) Clipboard.SetText(text);
        }
        catch { }
    }

    private void SaveGateway(bool? enabled = null, bool? includeUsage = null)
    {
        var gateway = ConfigManager.Current.Gateway;
        bool changed = false;
        if (enabled.HasValue && gateway.Enabled != enabled.Value) { gateway.Enabled = enabled.Value; changed = true; }
        if (includeUsage.HasValue) gateway.IncludeUsageOption = includeUsage.Value;
        ConfigManager.Save();
        UpdateStatus(_runtime.State.Current);
        if (changed) _ = RestartAsync();
    }

    private async Task RestartAsync()
    {
        try { await _runtime.RestartGatewayAsync(); }
        catch (Exception ex)
        {
            MessageBox.Show(FindForm(), "Không bật/tắt được gateway: " + SecretRedactor.Redact(ex.Message),
                "Gateway", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        UpdateStatus(_runtime.State.Current);
    }

    private async void OnRestart()
    {
        try
        {
            await _runtime.RestartGatewayAsync();
        }
        catch (Exception ex)
        {
            MessageBox.Show(FindForm(), "Không khởi động lại được gateway: " + SecretRedactor.Redact(ex.Message),
                "Gateway", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        UpdateStatus(_runtime.State.Current);
    }

    public void RefreshData(UsageSnapshot snapshot) => UpdateStatus(snapshot);

    private void UpdateStatus(UsageSnapshot snapshot)
    {
        if (IsDisposed) return;
        var gateway = ConfigManager.Current.Gateway;
        int port = snapshot.GatewayPort > 0 ? snapshot.GatewayPort : gateway.Port;
        _status.Text = snapshot.GatewayRunning
            ? "Đang chạy · 127.0.0.1:" + port
            : "Đang tắt" + (gateway.Enabled ? " (sẽ bật khi vault mở)" : "");
        _status.ForeColor = snapshot.GatewayRunning ? Theme.Green : Theme.TextGray;
        _requests.Text = snapshot.GatewayRunning
            ? Fmt.Count(snapshot.GatewayRequests) + " yêu cầu đã đi qua trong phiên này"
            : "Bật gateway để bắt đầu đo usage.";
        _baseUrl.Text = "http://127.0.0.1:" + port + "/openrouter";
        string? token = _runtime.Vault.GetSecret("gateway.local_token");
        _token.Text = token ?? "";
        _token.PlaceholderText = token == null ? "Vault đang khoá — mở vault để tạo token" : "";
        _showToken.Enabled = token != null;
        _snippet.Text =
            "from openai import OpenAI" + Environment.NewLine +
            "client = OpenAI(" + Environment.NewLine +
            "    base_url=\"" + _baseUrl.Text + "\"," + Environment.NewLine +
            "    api_key=\"" + (token ?? "<local-token>") + "\"," + Environment.NewLine +
            ")";
        _enabled.Checked = gateway.Enabled;
        _includeUsage.Checked = gateway.IncludeUsageOption;
    }
}
