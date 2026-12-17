using AiUsage.Core;

namespace AiUsage.App.UI;

/// <summary>Provider connection cards embedded in the dashboard.</summary>
public sealed class ProvidersPanel : UserControl, IRefreshable
{
    private const int CardHeight = 164;
    private const string HintText =
        "Theo dõi cùng lúc nhiều provider: bật từng provider và dán key tương ứng. " +
        "OpenRouter cần Management key để có lịch sử 30 ngày; Orca/OpenCode Go dùng key riêng.";

    private readonly AppRuntime _runtime;
    private readonly Panel _list;
    private readonly Label _vault;
    private readonly Button _manage;
    private readonly Button _syncAll;
    private readonly Panel _hintBar;
    private readonly Label _hintText;
    private readonly Button _addKey;
    private readonly RowStyle _hintRow;
    private readonly Dictionary<ProviderKind, ProviderCard> _cards = new();

    public ProvidersPanel(AppRuntime runtime)
    {
        _runtime = runtime;
        BackColor = Theme.BgMain;

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, BackColor = Theme.BgMain,
            ColumnCount = 1, RowCount = 4, Padding = new Padding(0), Margin = new Padding(0),
        };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 72));
        _hintRow = new RowStyle(SizeType.Absolute, 56);
        layout.RowStyles.Add(_hintRow);
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 58));
        Controls.Add(layout);

        var header = new Panel { Dock = DockStyle.Fill, BackColor = Theme.BgMain };
        layout.Controls.Add(header, 0, 0);
        var title = Ui.Label("Providers", 17f, Theme.TextWhite, true, 260, 34);
        title.Location = new Point(0, 0);
        header.Controls.Add(title);
        _vault = Ui.Value("", 8.8f, Theme.TextGray, 0, 32, 540, 20);
        header.Controls.Add(_vault);

        // Previously this reopened the Providers page (a no-op once the dashboard became
        // one window). It now opens the add-key flow for any of the three providers.
        _manage = Ui.AutoButton("＋ Thêm key", ShowAddKeyMenu, 30, primary: true, minWidth: 112);
        _manage.Location = new Point(480, 2);
        header.Controls.Add(_manage);
        _syncAll = Ui.AutoButton("Đồng bộ tất cả", () => _runtime.SyncNow(), 30, primary: true, minWidth: 124);
        _syncAll.Location = new Point(610, 2);
        header.Controls.Add(_syncAll);
        header.Resize += (_, _) =>
        {
            _syncAll.Location = new Point(Math.Max(0, header.ClientSize.Width - _syncAll.Width), 2);
            _manage.Location = new Point(Math.Max(0, _syncAll.Left - _manage.Width - 8), 2);
            _vault.Width = Math.Max(160, _manage.Left - 16);
        };

        // Visible only while at least one provider has no key: it answers "how do I start?"
        // without adding a permanent banner to an already-configured setup.
        _hintBar = new Panel { Dock = DockStyle.Fill, BackColor = Theme.BgCard, Visible = false };
        _hintBar.Controls.Add(new Panel { Dock = DockStyle.Left, Width = 3, BackColor = Theme.Accent });
        _hintText = new Label
        {
            Text = HintText,
            Location = new Point(14, 4), Size = new Size(640, 44),
            ForeColor = Theme.TextGray, BackColor = Color.Transparent,
            Font = new Font("Segoe UI", 8.5f), AutoSize = false, UseMnemonic = false,
        };
        _hintBar.Controls.Add(_hintText);
        _addKey = Ui.AutoButton("Thêm key", () => OnAddKey(), 28, primary: true, minWidth: 96);
        _hintBar.Controls.Add(_addKey);
        _hintBar.Resize += (_, _) =>
        {
            _addKey.Location = new Point(Math.Max(0, _hintBar.ClientSize.Width - _addKey.Width - 12),
                Math.Max(0, (_hintBar.ClientSize.Height - _addKey.Height) / 2));
            _hintText.Width = Math.Max(200, _addKey.Left - 24);
        };
        layout.Controls.Add(_hintBar, 0, 1);

        _list = new Panel { Dock = DockStyle.Fill, BackColor = Theme.BgMain, AutoScroll = true };
        layout.Controls.Add(_list, 0, 2);

        var footer = new Label
        {
            Dock = DockStyle.Fill,
            Text = "OpenRouter: số dư lấy từ /credits (management key) hoặc /key (API key). " +
                   "Management key cũng cần cho /activity — lịch sử 30 ngày. " +
                   "Request qua gateway được đối soát generation để lấy cost/token chính xác.",
            ForeColor = Theme.TextDim, BackColor = Color.Transparent,
            Font = new Font("Segoe UI", 8.3f), TextAlign = ContentAlignment.MiddleLeft,
            AutoSize = false, UseMnemonic = false,
        };
        layout.Controls.Add(footer, 0, 3);

        BuildCards();
        UpdateCards();
    }

    private bool HasKey(ProviderKind kind)
    {
        if (!_runtime.IsVaultUnlocked) return false;
        var pcfg = _runtime.Config.Provider(kind);
        return _runtime.Vault.GetSecret(pcfg.VaultKey) is { Length: > 0 };
    }

    private ProviderKind? FirstUnconfigured() =>
        ProviderKindExtensions.All.FirstOrDefault(k => !HasKey(k));

    private void BuildCards()
    {
        _list.Controls.Clear();
        _cards.Clear();
        int y = 0;
        foreach (var kind in ProviderKindExtensions.All)
        {
            var card = new ProviderCard(_runtime, kind) { Height = CardHeight };
            card.Location = new Point(0, y);
            _list.Controls.Add(card);
            _cards[kind] = card;
            y += CardHeight + 10;
        }
        _list.Resize += (_, _) => ResizeCards();
        ResizeCards();
    }

    private void ResizeCards()
    {
        int width = Math.Max(620, _list.ClientSize.Width - (_list.VerticalScroll.Visible ? 24 : 8));
        foreach (var card in _cards.Values) card.Width = width;
    }

    private void UpdateHintBar(UsageSnapshot snapshot)
    {
        var missing = FirstUnconfigured();
        bool show = missing != null && _runtime.IsVaultUnlocked && !snapshot.VaultLocked;
        _hintBar.Visible = show;
        _hintRow.Height = show ? 56 : 0;
        _addKey.Enabled = show;
    }

    private void ShowAddKeyMenu()
    {
        var menu = new ContextMenuStrip { ShowImageMargin = false };
        foreach (var kind in ProviderKindExtensions.All)
        {
            var k = kind;
            var item = new ToolStripMenuItem(k.ToDisplay() + (HasKey(k) ? "  · đã có key" : "  · chưa có key"));
            item.Click += (_, _) => OnAddKey(k);
            menu.Items.Add(item);
        }
        menu.Show(_manage, new Point(0, _manage.Height));
    }

    private void OnAddKey() => OnAddKey(FirstUnconfigured());

    private void OnAddKey(ProviderKind? kind)
    {
        if (!_runtime.IsVaultUnlocked)
        {
            _runtime.UnlockVault();
            if (!_runtime.IsVaultUnlocked)
            {
                MessageBox.Show(FindForm(), "Cần mở khoá vault trước khi thêm key.", "Providers",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
        }
        kind ??= FirstUnconfigured();
        if (kind == null) return;
        using var form = new ProviderKeyForm(kind.Value, _runtime.Config, _runtime.Vault);
        form.ShowDialog(FindForm());
        _runtime.EnsureProviderAccount(kind.Value);
        UpdateCards();
    }

    private void UpdateCards()
    {
        var snapshot = _runtime.State.Current;
        var health = _runtime.State.GetHealth();
        _vault.Text = snapshot.VaultLocked
            ? "Vault đang khoá — API key không dùng được."
            : "Vault đã mở. Key chỉ nằm trong vault, không ghi ra config.";
        _vault.ForeColor = snapshot.VaultLocked ? Theme.Orange : Theme.Green;
        foreach (var (kind, card) in _cards)
            card.Update(snapshot, health.FirstOrDefault(h => h.Provider == kind));
        UpdateHintBar(snapshot);
    }

    public void RefreshData(UsageSnapshot snapshot) => UpdateCards();
}

/// <summary>Shared wording so the dashboard cards and the management dialog never drift apart.</summary>
internal static class ProviderCardCopy
{
    public static string SourceLine(UsageSnapshot snapshot, ProviderKind kind, bool hasKey)
    {
        if (!hasKey) return "Chưa cấu hình — dán key để bắt đầu";
        var usage = snapshot.For(kind);
        var coverage = usage?.Coverage;
        switch (kind)
        {
            case ProviderKind.OpenRouter:
                if (coverage?.Source == "activity")
                {
                    long requests = usage?.Requests ?? coverage.AnalyticsRequests;
                    return "Nguồn: /activity 30 ngày · " +
                           (requests > 0 ? Fmt.Count(requests) + " yêu cầu" : "chưa có request");
                }
                if (coverage?.Source == "gateway")
                    return "Nguồn: gateway · " + GatewayText(coverage.GatewayRequests);
                if (coverage?.Source == "key")
                    return "Nguồn: /key · " + (usage is { Requests: > 0 } keyUsage
                        ? Fmt.Count(keyUsage.Requests) + " yêu cầu"
                        : "chưa có lịch sử 30 ngày");
                if (coverage is { NeedsManagementKey: true })
                    return "Nguồn: /activity 30 ngày · cần Management key";
                return "Nguồn: /activity 30 ngày · chưa có request";
            case ProviderKind.OrcaRouter:
                if (usage is { Requests: > 0 })
                    return "Nguồn: /metrics/workspace" + (usage.IsRolling30Day ? " 30 ngày" : "") +
                           " · " + Fmt.Count(usage.Requests) + " yêu cầu";
                return "Nguồn: /metrics/workspace · chưa có request";
            default:
                return snapshot.GoQuota == null
                    ? "Nguồn: /inference/go/v1/usage · chưa có dữ liệu"
                    : "Nguồn: quota Go · hạn mức 5h / tuần / tháng";
        }
    }

    private static string GatewayText(long requests) =>
        requests > 0 ? Fmt.Count(requests) + " request" : "chưa có request";

    public static string KeyLine(UsageSnapshot snapshot, ProviderKind kind, string? secret, string? management)
    {
        if (string.IsNullOrWhiteSpace(secret)) return "Key: chưa có";
        string masked = SecretRedactor.MaskToken(secret);
        // OpenRouter's own label is already a masked key ("sk-or-v1-e11...0b4"): printing
        // label + masked showed the same key twice and made the line unreadable.
        string? label = kind == ProviderKind.OpenRouter ? snapshot.OpenRouterKey?.Label : null;
        string text = "Key: " + (string.IsNullOrWhiteSpace(label) ? masked : label);
        if (kind == ProviderKind.OpenRouter)
            text += "  ·  Management: " + (string.IsNullOrWhiteSpace(management)
                ? "chưa có"
                : SecretRedactor.MaskToken(management) + " (/activity)");
        return text;
    }
}

internal sealed class ProviderCard : Panel
{
    private readonly AppRuntime _runtime;
    private readonly ProviderKind _kind;
    private readonly Label _name;
    private readonly Label _status;
    private readonly Label _source;
    private readonly Label _key;
    private readonly Label _meta;
    private readonly Label _balance;
    private readonly CheckBox _enabled;
    private readonly Button _connect;
    private readonly Button _sync;
    private readonly Button _disconnect;
    private readonly Button _logs;
    private readonly Button? _history;
    private bool _updating;

    public ProviderCard(AppRuntime runtime, ProviderKind kind)
    {
        _runtime = runtime;
        _kind = kind;
        Height = 164;
        BackColor = Theme.BgCard;
        Paint += (_, e) =>
        {
            e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using var pen = new Pen(Theme.Border, 1);
            using var path = Ui.RoundRect(new Rectangle(0, 0, Width - 1, Height - 1), 7);
            e.Graphics.DrawPath(pen, path);
        };

        _name = Ui.Value(kind.ToDisplay(), 12f, Theme.TextWhite, 14, 8, 260, 24, bold: true);
        Controls.Add(_name);

        _status = Ui.Value("", 8.6f, Theme.TextGray, 14, 32, 300, 18);
        Controls.Add(_status);

        // One readable line: where the numbers on this card come from and how many they cover.
        _source = Ui.Value("", 9.2f, Theme.TextWhite, 14, 54, 320, 20);
        Controls.Add(_source);

        _key = Ui.Value("", 8.2f, Theme.TextDim, 14, 76, 320, 18);
        Controls.Add(_key);

        _meta = Ui.Value("", 8f, Theme.TextDim, 14, 98, 320, 18);
        Controls.Add(_meta);

        _balance = Ui.Value("", 10f, Theme.Accent, 0, 6, 120, 24, bold: true, right: true);
        _balance.Font = Ui.NumericFont(10f, true);
        Controls.Add(_balance);

        _enabled = new CheckBox
        {
            Text = "Bật", AutoSize = false, Size = new Size(72, 22), Location = new Point(360, 54),
            ForeColor = Theme.TextGray, BackColor = Color.Transparent, Cursor = Cursors.Hand,
        };
        _enabled.CheckedChanged += (_, _) =>
        {
            if (_updating) return;
            _runtime.SetProviderEnabled(_kind, _enabled.Checked);
            Update(_runtime.State.Current, _runtime.State.GetHealth().FirstOrDefault(h => h.Provider == _kind));
        };
        Controls.Add(_enabled);

        // One primary action; everything else lives in the quiet secondary row below it.
        _connect = Ui.AutoButton("Kết nối / sửa", OnConnect, 30, primary: true, minWidth: 124);
        Controls.Add(_connect);

        _sync = Secondary("Sync", () => _runtime.SyncNow(_kind));
        Controls.Add(_sync);

        _logs = Secondary("Nhật ký", () => _runtime.OpenLogs());
        Controls.Add(_logs);

        if (kind == ProviderKind.OpenRouter)
        {
            _history = Secondary("Đối soát lịch sử", OnHistory, minWidth: 124);
            Controls.Add(_history);
        }

        _disconnect = Secondary("Ngắt kết nối", OnDisconnect, danger: true);
        Controls.Add(_disconnect);

        LayoutActions();
        Resize += (_, _) => LayoutActions();
    }

    private static Button Secondary(string text, Action onClick, bool danger = false, int minWidth = 0)
    {
        var button = new Button
        {
            Text = text, FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand,
            BackColor = Theme.BgCard2, ForeColor = danger ? Theme.Red : Theme.TextTeal,
            Font = new Font("Segoe UI", 8.3f), UseMnemonic = false,
        };
        button.FlatAppearance.BorderColor = Theme.Border;
        button.FlatAppearance.BorderSize = 1;
        var measured = TextRenderer.MeasureText(text, button.Font);
        button.Size = new Size(Math.Max(minWidth, measured.Width + 22), 24);
        button.Click += (_, _) => onClick();
        return button;
    }

    /// <summary>
    /// Anchor=Right with an absolute X computed against a 0-width parent pushes the
    /// buttons outside the card once it is widened. Position them from Width instead.
    /// Fixed heights keep all three cards identical at 1280 and 1920.
    /// </summary>
    private void LayoutActions()
    {
        int right = Math.Max(360, Width - 20);
        _connect.Left = right - _connect.Width;
        _connect.Top = 50;
        _balance.Left = right - _balance.Width;
        _balance.Top = 6;
        _enabled.Left = Math.Max(300, _connect.Left - _enabled.Width - 12);
        _enabled.Top = 54;

        int rowY = 128;
        int x = 14;
        _sync.Location = new Point(x, rowY);
        x += _sync.Width + 6;
        _logs.Location = new Point(x, rowY);
        x += _logs.Width + 6;
        if (_history != null)
        {
            _history.Location = new Point(x, rowY);
            x += _history.Width + 6;
        }
        _disconnect.Location = new Point(right - _disconnect.Width, rowY);

        int textWidth = Math.Max(240, _enabled.Left - 26);
        _name.Width = Math.Min(320, textWidth);
        _status.Width = textWidth;
        _source.Width = textWidth;
        _key.Width = textWidth;
        _meta.Width = textWidth;
    }

    public void Update(UsageSnapshot snapshot, ProviderHealth? health)
    {
        _updating = true;
        try
        {
            UpdateCore(snapshot, health);
        }
        finally
        {
            _updating = false;
        }
    }

    private void UpdateCore(UsageSnapshot snapshot, ProviderHealth? health)
    {
        var pcfg = _runtime.Config.Provider(_kind);
        bool unlocked = _runtime.IsVaultUnlocked && !snapshot.VaultLocked;
        string? secret = unlocked ? _runtime.Vault.GetSecret(pcfg.VaultKey) : null;
        bool hasKey = secret is { Length: > 0 };
        bool failed = health?.LastError is { Length: > 0 } || health?.Status == ConnectionStatus.Error;

        // "Vault locked" is reserved for a genuinely locked vault. With the vault open
        // but no key the honest state is "Chưa cấu hình", not a misleading lock.
        if (!unlocked) _status.Text = "Vault đang khoá";
        else if (!hasKey) _status.Text = "Chưa cấu hình";
        else if (failed) _status.Text = "Lỗi kết nối";
        else if (health == null) _status.Text = "Chưa đồng bộ";
        else if (health.Status is ConnectionStatus.Connected) _status.Text = "Đã kết nối";
        else _status.Text = Ui.ConnectionLabel(health.Status);

        _status.ForeColor = !unlocked ? Theme.Orange
            : failed ? Theme.Red
            : hasKey && health?.Status == ConnectionStatus.Connected ? Theme.Green
            : Theme.TextGray;

        string? management = unlocked && _kind == ProviderKind.OpenRouter
            ? _runtime.Vault.GetSecret(pcfg.ManagementVaultKey)
            : null;
        _key.Text = ProviderCardCopy.KeyLine(snapshot, _kind, hasKey ? secret : null, management);
        _source.Text = ProviderCardCopy.SourceLine(snapshot, _kind, hasKey);
        _source.ForeColor = hasKey ? Theme.TextWhite : Theme.TextGray;

        _meta.Text = health?.LastError is { Length: > 0 } error
            ? SecretRedactor.Redact(error)
            : "Sync: " + Fmt.LocalTimeShort(health?.LastSyncAtMs) +
              "  ·  dữ liệu: " + Fmt.LocalTimeShort(health?.LatestDataAtMs) +
              (_kind == ProviderKind.OpenRouter &&
               snapshot.OpenRouterKey is { UsageMonthlyUsd: > 0 } keyUsage
                  ? "  ·  key " + Fmt.Money(keyUsage.UsageMonthlyUsd) + "/30 ngày"
                  : "");
        _meta.ForeColor = health?.LastError is { Length: > 0 } ? Theme.Red : Theme.TextDim;

        _balance.Text = _kind switch
        {
            ProviderKind.OpenRouter => snapshot.Balances.FirstOrDefault(b => b.Provider == _kind) is { } balance
                ? Fmt.Money(balance.AmountUsd)
                : Ui.Missing,
            ProviderKind.OpenCodeGo => snapshot.GoQuota is { } quota
                ? Fmt.Percent(MaxPercent(quota))
                : Ui.Missing,
            _ => snapshot.For(_kind) is { IsRolling30Day: true } usage
                ? Fmt.Money(usage.CostExact)
                : Ui.Missing,
        };
        var openRouterBalance = snapshot.Balances.FirstOrDefault(b => b.Provider == _kind);
        _balance.ForeColor = _kind == ProviderKind.OpenRouter &&
                             openRouterBalance?.AmountUsd is { } amount &&
                             amount <= _runtime.Config.Alerts.LowBalanceUsd
            ? Theme.Orange
            : Theme.Accent;

        _enabled.ForeColor = Theme.TextGray;
        _enabled.Checked = pcfg.Enabled;
        _enabled.Text = pcfg.Enabled ? "Bật" : "Tắt";
    }

    private static double? MaxPercent(QuotaSnapshot quota)
    {
        var values = new[] { quota.RollingPercent, quota.WeeklyPercent, quota.MonthlyPercent }
            .Where(v => v.HasValue).Select(v => v!.Value).ToArray();
        return values.Length == 0 ? null : values.Max();
    }

    private void OnConnect()
    {
        using var form = new ProviderKeyForm(_kind, _runtime.Config, _runtime.Vault);
        form.ShowDialog(FindForm());
        _runtime.EnsureProviderAccount(_kind);
        Update(_runtime.State.Current, _runtime.State.GetHealth().FirstOrDefault(h => h.Provider == _kind));
    }

    private void OnDisconnect()
    {
        var pcfg = _runtime.Config.Provider(_kind);
        if (MessageBox.Show(FindForm(),
                "Xoá key của " + _kind.ToDisplay() + " khỏi vault và dừng poll?",
                "Ngắt kết nối", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
        _runtime.Vault.RemoveSecret(pcfg.VaultKey);
        if (_kind == ProviderKind.OpenRouter)
            _runtime.Vault.RemoveSecret(pcfg.ManagementVaultKey);
        _runtime.SetProviderEnabled(_kind, false);
        Update(_runtime.State.Current, _runtime.State.GetHealth().FirstOrDefault(h => h.Provider == _kind));
    }

    private async void OnHistory()
    {
        if (!_runtime.IsVaultUnlocked)
        {
            MessageBox.Show(FindForm(), "Cần mở khoá vault trước.", "OpenRouter",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        if (string.IsNullOrWhiteSpace(_runtime.Vault.GetSecret(_runtime.Config.Provider(_kind).ManagementVaultKey)))
        {
            MessageBox.Show(FindForm(),
                "Đối soát lịch sử cần Management key trong form kết nối OpenRouter.",
                "OpenRouter", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        Cursor = Cursors.WaitCursor;
        try
        {
            var result = await _runtime.ImportOpenRouterHistoryAsync();
            MessageBox.Show(FindForm(),
                result == null
                    ? "Không có dữ liệu lịch sử mới."
                    : $"Đã đọc {result.RecordsRead} dòng activity, ghi {result.RecordsWritten} ngày/model" +
                      (result.Skipped > 0
                          ? $", bỏ qua {result.Skipped} dòng đã có trong gateway."
                          : "."),
                "Đối soát OpenRouter", MessageBoxButtons.OK, MessageBoxIcon.Information);
            _runtime.State.Refresh();
        }
        catch (Exception ex)
        {
            MessageBox.Show(FindForm(), "Lỗi đối soát: " + SecretRedactor.Redact(ex.Message),
                "OpenRouter", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally
        {
            Cursor = Cursors.Default;
        }
    }
}
