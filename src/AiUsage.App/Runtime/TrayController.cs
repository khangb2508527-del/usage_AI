using AiUsage.Core;

namespace AiUsage.App.UI;

public sealed class TrayController : IDisposable
{
    private readonly AppRuntime _runtime;
    private readonly NotifyIcon _icon;
    private readonly ToolStripMenuItem _overlayItem;
    private readonly ToolStripMenuItem _vaultItem;
    private readonly ToolStripMenuItem _syncItem;
    private readonly SynchronizationContext _ui;
    private bool _disposed;

    public TrayController(AppRuntime runtime)
    {
        _runtime = runtime;
        _ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
        var menu = new ContextMenuStrip
        {
            BackColor = Theme.BgCard,
            ForeColor = Theme.TextWhite,
            Renderer = new ToolStripProfessionalRenderer(new DarkColors()),
        };
        _overlayItem = new ToolStripMenuItem("Ẩn overlay", null, (_, _) => _runtime.ToggleOverlay());
        _vaultItem = new ToolStripMenuItem("Vault", null, (_, _) => OnVault());
        _syncItem = new ToolStripMenuItem("Sync ngay", null, (_, _) => _runtime.SyncNow());
        menu.Items.Add(_overlayItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(new ToolStripMenuItem("Mở bảng điều khiển", null, (_, _) => _runtime.ShowDashboard()));
        menu.Items.Add(new ToolStripMenuItem("Providers…", null, (_, _) => _runtime.ShowProviders()));
        menu.Items.Add(_syncItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(_vaultItem);
        menu.Items.Add(new ToolStripMenuItem("Backup ngay", null, (_, _) => _runtime.BackupNow()));
        menu.Items.Add(new ToolStripMenuItem("Mở thư mục app", null, (_, _) => _runtime.OpenAppFolder()));
        menu.Items.Add(new ToolStripMenuItem("Mở log", null, (_, _) => _runtime.OpenLogs()));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(new ToolStripMenuItem("Thoát", null, (_, _) => _runtime.Shutdown()));

        _icon = new NotifyIcon
        {
            Icon = SystemIcons.Application,
            Text = AppInfo.Name,
            Visible = true,
            ContextMenuStrip = menu,
        };
        _icon.DoubleClick += (_, _) => _runtime.ShowDashboard();
        _icon.BalloonTipClicked += (_, _) => _runtime.ShowDashboard();
    }

    private void OnVault()
    {
        if (_runtime.Vault.IsUnlocked)
        {
            if (MessageBox.Show("Khoá vault? Gateway và scheduler sẽ tạm dừng.",
                    "Vault", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                _runtime.LockVault();
        }
        else
        {
            _runtime.UnlockVault();
        }
    }

    public void Update(UsageSnapshot snapshot)
    {
        if (_disposed) return;
        _overlayItem.Text = _runtime.Overlay.Visible ? "Ẩn overlay" : "Hiện overlay";
        _vaultItem.Text = snapshot.VaultLocked ? "Vault đang khoá — mở khoá…" : "Vault đã mở — khoá…";
        _syncItem.Enabled = snapshot.VaultLocked == false && !_runtime.IsDemo;
        string tooltip = AppInfo.Name;
        if (snapshot.VaultLocked) tooltip += " · vault locked";
        else if (snapshot.Providers.Count > 0)
            tooltip += " · " + string.Join(" ", snapshot.Providers.Take(3)
                .Select(p => p.Provider.ToLabel() + " " + Fmt.Tokens(p.Requests)));
        if (snapshot.Demo) tooltip += " · DEMO";
        if (tooltip.Length > 63) tooltip = tooltip[..62];
        _icon.Text = tooltip;
    }

    public void ShowBalloon(string title, string text, ToolTipIcon icon = ToolTipIcon.Info)
    {
        if (_disposed) return;
        if (SynchronizationContext.Current != _ui)
        {
            _ui.Post(_ => ShowBalloon(title, text, icon), null);
            return;
        }
        try
        {
            _icon.ShowBalloonTip(5000, title, SecretRedactor.Redact(text), icon);
        }
        catch (Exception ex)
        {
            Log.Warn("Balloon: " + ex.Message);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _icon.Visible = false;
        _icon.Dispose();
    }

    private sealed class DarkColors : ProfessionalColorTable
    {
        public override Color MenuItemSelected => Theme.BgCard2;
        public override Color MenuItemSelectedGradientBegin => Theme.BgCard2;
        public override Color MenuItemSelectedGradientEnd => Theme.BgCard2;
        public override Color MenuItemBorder => Theme.Accent;
        public override Color ToolStripDropDownBackground => Theme.BgCard;
        public override Color ImageMarginGradientBegin => Theme.BgCard;
        public override Color ImageMarginGradientMiddle => Theme.BgCard;
        public override Color ImageMarginGradientEnd => Theme.BgCard;
        public override Color SeparatorDark => Theme.Border;
        public override Color SeparatorLight => Theme.Border;
    }
}
