using AiUsage.Core;
using AiUsage.App.UI.GHelperStyle;

namespace AiUsage.App.UI;

public interface IRefreshable
{
    void RefreshData(UsageSnapshot snapshot);
}

/// <summary>
/// The single control window: overlay settings, status and dashboard live here as nav
/// pages. Only one instance exists per runtime and it is never recreated on show.
/// </summary>
public sealed class DashboardForm : RForm
{
    private readonly AppRuntime _runtime;
    private readonly Panel _content;
    private readonly Panel _sidebar;
    private readonly Dictionary<string, Button> _nav = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Control> _panels = new(StringComparer.OrdinalIgnoreCase);
    private readonly System.Windows.Forms.Timer _timer;
    private readonly Label _status;
    private readonly Button _vaultButton;
    private string _current = "overview";
    private OverviewPanel? _overview;

    public DashboardForm(AppRuntime runtime)
    {
        _runtime = runtime;
        Text = "AI Usage Monitor — Điều khiển";
        ClientSize = new Size(1180, 740);
        MinimumSize = new Size(980, 640);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Theme.BgMain;
        ForeColor = Theme.TextWhite;
        Font = new Font("Segoe UI", 9.5f);
        InitTheme();

        _content = new Panel
        {
            Dock = DockStyle.Fill, BackColor = Theme.BgMain,
            Padding = new Padding(20, 16, 20, 16),
        };
        Controls.Add(_content);

        _sidebar = new Panel { Dock = DockStyle.Left, Width = 210, BackColor = Theme.BgCard };
        Controls.Add(_sidebar);
        // Added after the fill panel: WinForms docks in reverse z-order, so the sidebar is
        // laid out first and the content keeps the remaining width. Calling BringToFront on
        // the sidebar would let Fill take the whole form and hide the content's left edge.

        var brand = Ui.Label("AI USAGE", 15f, Theme.TextWhite, true, 174, 28);
        brand.Location = new Point(18, 16);
        _sidebar.Controls.Add(brand);
        var sub = Ui.Label("Monitor · local-first", 8.5f, Theme.TextDim, false, 174, 18);
        sub.Location = new Point(18, 44);
        _sidebar.Controls.Add(sub);
        _sidebar.Controls.Add(new Panel { BackColor = Theme.Accent, Location = new Point(18, 70), Size = new Size(174, 2) });

        int y = 84;
        AddNav("overview", "Tổng quan", y); y += 38;
        AddNav("requests", "Yêu cầu", y); y += 38;
        AddNav("trends", "Xu hướng", y); y += 38;
        AddNav("providers", "Providers", y); y += 38;
        AddNav("gateway", "Gateway", y); y += 38;
        AddNav("display", "Hiển thị", y); y += 38;
        AddNav("settings", "Cài đặt", y);

        // Footer first in the collection so WinForms docks it before the nav filler.
        var footer = new Panel { Dock = DockStyle.Bottom, Height = 146, BackColor = Theme.BgCard };
        _sidebar.Controls.Add(footer);

        _status = new Label
        {
            Location = new Point(10, 6), Size = new Size(190, 52),
            ForeColor = Theme.TextGray, Font = new Font("Segoe UI", 8.3f),
        };
        footer.Controls.Add(_status);

        int half = 90;
        var sync = Compact("Đồng bộ", () => _runtime.SyncNow(), 10, 62, half);
        var backup = Compact("Sao lưu", () => _runtime.BackupNow(), 10 + half + 8, 62, half);
        _vaultButton = Compact("Khoá vault", OnVault, 10, 96, half);
        var logs = Compact("Nhật ký", () => _runtime.OpenLogs(), 10 + half + 8, 96, half);
        footer.Controls.Add(sync);
        footer.Controls.Add(backup);
        footer.Controls.Add(_vaultButton);
        footer.Controls.Add(logs);

        _timer = new System.Windows.Forms.Timer { Interval = 1000 };
        _timer.Tick += (_, _) => _overview?.Tick();
        _timer.Start();

        ShowPanel("overview");
        RefreshStatus(runtime.State.Current);
    }

    private static Button Compact(string text, Action onClick, int x, int y, int width)
    {
        var button = new Button
        {
            Text = text,
            Location = new Point(x, y),
            Size = new Size(width, 28),
            FlatStyle = FlatStyle.Flat,
            BackColor = Theme.BgCard2,
            ForeColor = Theme.TextTeal,
            Font = new Font("Segoe UI", 8.2f),
            Cursor = Cursors.Hand,
            UseMnemonic = false,
        };
        button.FlatAppearance.BorderColor = Theme.BorderSolid;
        button.FlatAppearance.BorderSize = 1;
        button.Click += (_, _) => onClick();
        return button;
    }

    private void AddNav(string key, string text, int y)
    {
        var button = new Button
        {
            Text = text,
            Location = new Point(10, y),
            Size = new Size(190, 32),
            FlatStyle = FlatStyle.Flat,
            TextAlign = ContentAlignment.MiddleLeft,
            Padding = new Padding(10, 0, 0, 0),
            BackColor = Theme.BgCard,
            ForeColor = Theme.TextGray,
            Font = new Font("Segoe UI", 9.5f),
            Cursor = Cursors.Hand,
            UseMnemonic = false,
        };
        button.FlatAppearance.BorderSize = 0;
        button.Click += (_, _) => ShowPanel(key);
        _sidebar.Controls.Add(button);
        _nav[key] = button;
    }

    private void OnVault()
    {
        if (_runtime.IsVaultUnlocked)
        {
            if (MessageBox.Show(this, "Khoá vault? Gateway và scheduler sẽ tạm dừng.",
                    "Vault", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                _runtime.LockVault();
        }
        else
        {
            _runtime.UnlockVault();
        }
        RefreshStatus(_runtime.State.Current);
    }

    public void ShowPanel(string key)
    {
        if (!_nav.ContainsKey(key)) key = "overview";
        _current = key;
        foreach (var (k, b) in _nav)
        {
            bool active = k.Equals(key, StringComparison.OrdinalIgnoreCase);
            b.BackColor = active ? Theme.BgCard2 : Theme.BgCard;
            b.ForeColor = active ? Theme.Accent : Theme.TextGray;
            b.Font = new Font("Segoe UI", 9.5f, active ? FontStyle.Bold : FontStyle.Regular);
        }

        _content.Controls.Clear();
        if (!_panels.TryGetValue(key, out var panel))
        {
            panel = key switch
            {
                "requests" => new RequestsPanel(_runtime),
                "trends" => new TrendsPanel(_runtime),
                "providers" => new ProvidersPanel(_runtime),
                "gateway" => new GatewayPanel(_runtime),
                "display" => new DisplayPanel(_runtime),
                "settings" => new SettingsPanel(_runtime),
                _ => _overview ??= new OverviewPanel(_runtime),
            };
            _panels[key] = panel;
        }
        panel.Dock = DockStyle.Fill;
        _content.Controls.Add(panel);
        if (panel is IRefreshable refreshable) refreshable.RefreshData(_runtime.State.Current);
    }

    public void OnSnapshot(UsageSnapshot snapshot)
    {
        RefreshStatus(snapshot);
        if (_panels.TryGetValue(_current, out var panel) && panel is IRefreshable refreshable)
            refreshable.RefreshData(snapshot);
    }

    private void RefreshStatus(UsageSnapshot snapshot)
    {
        string vault = snapshot.VaultLocked ? "vault khoá" : "vault mở";
        string gw = snapshot.GatewayRunning ? "gateway :" + snapshot.GatewayPort : "gateway tắt";
        _status.Text = vault + "\n" + gw + "\n" + (snapshot.Demo ? "DEMO" : "v" + AppInfo.Version);
        _status.ForeColor = snapshot.VaultLocked ? Theme.Orange : Theme.TextGray;
        _vaultButton.Text = snapshot.VaultLocked ? "Mở khoá vault" : "Khoá vault";
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            Hide();
            return;
        }
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _timer.Stop();
            _timer.Dispose();
        }
        base.Dispose(disposing);
    }
}
