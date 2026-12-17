using System.Globalization;
using AiUsage.Core;

namespace AiUsage.App.UI;

public sealed class OverviewPanel : UserControl, IRefreshable
{
    private const int HeaderHeight = 58;
    private const int BannerHeight = 100;
    private const int KpiHeight = 216;
    private const int HealthHeight = 228;
    private const int BottomHeight = 218;

    private readonly AppRuntime _runtime;
    private readonly TableLayoutPanel _root;
    private readonly Panel _banner;
    private readonly Label _bannerText;
    private readonly Label _freshness;
    private readonly Label _windowLabel;
    private readonly KpiCard _spend;
    private readonly KpiCard _requests;
    private readonly KpiCard _input;
    private readonly KpiCard _output;
    private readonly KpiCard _cached;
    private readonly KpiCard _cacheRate;
    private readonly KpiCard _avgInput;
    private readonly KpiCard _since;
    private readonly List<ProviderRow> _providerRows = new();
    private readonly Label[] _quotaValues = new Label[3];
    private readonly Label _quotaReset;
    private readonly Label _quotaStatus;
    private readonly Label _lastModel;
    private readonly Label _lastProvider;
    private readonly Label _lastTokens;
    private readonly Label _lastCache;
    private readonly Label _lastCost;
    private readonly Label _lastTime;
    private readonly Label _balance;
    private UsageSnapshot _snapshot;
    private long? _lastEventAtMs;
    private bool _hasData;

    public OverviewPanel(AppRuntime runtime)
    {
        _runtime = runtime;
        _snapshot = runtime.State.Current;
        BackColor = Theme.BgMain;
        AutoScroll = true;

        // One fixed-row table owns the whole page: every card row has the same height
        // at every DPI, and unused space cannot make the second KPI row shorter.
        _root = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = HeaderHeight + KpiHeight + HealthHeight + BottomHeight + 8,
            ColumnCount = 1,
            RowCount = 5,
            BackColor = Theme.BgMain,
            Padding = new Padding(0, 0, 0, 8),
            Margin = new Padding(0),
            AutoSize = false,
        };
        _root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        _root.RowStyles.Add(new RowStyle(SizeType.Absolute, HeaderHeight));
        _root.RowStyles.Add(new RowStyle(SizeType.Absolute, 0f));
        _root.RowStyles.Add(new RowStyle(SizeType.Absolute, KpiHeight));
        _root.RowStyles.Add(new RowStyle(SizeType.Absolute, HealthHeight));
        _root.RowStyles.Add(new RowStyle(SizeType.Absolute, BottomHeight));
        Controls.Add(_root);

        var header = new Panel { Dock = DockStyle.Fill, BackColor = Theme.BgMain, Margin = new Padding(0) };
        _root.Controls.Add(header, 0, 0);
        var title = Ui.Label("Tổng quan", 17f, Theme.TextWhite, true, 300, 34);
        title.Location = new Point(0, 0);
        header.Controls.Add(title);
        _windowLabel = Ui.Value("", 8.8f, Theme.TextGray, 0, 32, 640, 20);
        header.Controls.Add(_windowLabel);
        _freshness = Ui.Value("", 9f, Theme.TextGray, 0, 4, 260, 22, bold: true, right: true);
        header.Controls.Add(_freshness);
        header.Resize += (_, _) =>
        {
            _freshness.Left = Math.Max(0, header.ClientSize.Width - _freshness.Width);
            _windowLabel.Width = Math.Max(120, _freshness.Left - 12);
        };

        _banner = Ui.Card(0, 0, 600, BannerHeight, Theme.BgCard2);
        _banner.Dock = DockStyle.Fill;
        _banner.Margin = new Padding(0, 0, 0, 8);
        _root.Controls.Add(_banner, 0, 1);
        _banner.Controls.Add(new Panel
        {
            BackColor = Theme.Orange,
            Location = new Point(0, 0),
            Size = new Size(4, BannerHeight),
            Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left,
        });
        _bannerText = new Label
        {
            AutoSize = false, Location = new Point(16, 8), Size = new Size(440, BannerHeight - 16),
            ForeColor = Theme.TextWhite, BackColor = Color.Transparent,
            Font = new Font("Segoe UI", 8.8f), TextAlign = ContentAlignment.MiddleLeft,
            AutoEllipsis = false,
        };
        _banner.Controls.Add(_bannerText);
        var openProviders = Ui.AutoButton("Mở Providers", () => _runtime.ShowProviders(), 30, primary: true, minWidth: 124);
        openProviders.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        _banner.Controls.Add(openProviders);
        _banner.Resize += (_, _) =>
        {
            openProviders.Location = new Point(Math.Max(16, _banner.ClientSize.Width - openProviders.Width - 16),
                Math.Max(8, (_banner.ClientSize.Height - openProviders.Height) / 2));
            _bannerText.Width = Math.Max(120, openProviders.Left - _bannerText.Left - 12);
            _bannerText.Height = Math.Max(20, _banner.ClientSize.Height - 16);
        };

        var grid = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, BackColor = Theme.BgMain, Padding = new Padding(0),
            Margin = new Padding(0), ColumnCount = 4, RowCount = 2,
        };
        for (int i = 0; i < 4; i++) grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25f));
        for (int i = 0; i < 2; i++) grid.RowStyles.Add(new RowStyle(SizeType.Percent, 50f));
        _root.Controls.Add(grid, 0, 2);

        _spend = AddCard(grid, 0, 0, "Chi phí", Theme.Accent);
        _requests = AddCard(grid, 1, 0, "Yêu cầu", Theme.Cyan);
        _input = AddCard(grid, 2, 0, "Token vào", Theme.TextWhite);
        _output = AddCard(grid, 3, 0, "Token ra", Theme.TextWhite);
        _cached = AddCard(grid, 0, 1, "Cache đọc", Theme.TextWhite);
        _cacheRate = AddCard(grid, 1, 1, "Tỷ lệ cache", Theme.Green);
        _avgInput = AddCard(grid, 2, 1, "TB token vào / yêu cầu", Theme.TextWhite);
        _since = AddCard(grid, 3, 1, "Từ request cuối", Theme.Teal);

        var health = new Panel { Dock = DockStyle.Fill, BackColor = Theme.BgMain, Padding = new Padding(0), Margin = new Padding(0) };
        _root.Controls.Add(health, 0, 3);
        var healthTitle = Ui.Label("Sức khoẻ provider", 10f, Theme.TextWhite, true, 300, 24);
        healthTitle.Location = new Point(0, 8);
        health.Controls.Add(healthTitle);
        var healthHint = Ui.Value("Nguồn: gateway cục bộ / API provider / đối soát. Giá trị cũ hiển thị —.",
            8.3f, Theme.TextDim, 0, 34, 600, 18);
        health.Controls.Add(healthHint);
        var tableHeader = new Panel { Location = new Point(0, 50), Height = 22, BackColor = Color.Transparent };
        var headerTable = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 6, RowCount = 1,
            BackColor = Color.Transparent, Padding = new Padding(12, 0, 12, 0), Margin = new Padding(0),
        };
        foreach (float width in ProviderRow.ColumnWidths)
            headerTable.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, width));
        headerTable.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        string[] headers = { "Provider", "Trạng thái", "Yêu cầu", "Lần cuối", "Cache", "Chi phí" };
        for (int i = 0; i < headers.Length; i++)
        {
            var cell = Ui.CellLabel(headers[i], 8f, Theme.TextDim, false, i >= 2);
            headerTable.Controls.Add(cell, i, 0);
        }
        tableHeader.Controls.Add(headerTable);
        health.Controls.Add(tableHeader);

        int y = 76;
        foreach (var kind in ProviderKindExtensions.All)
        {
            var row = new ProviderRow();
            row.Location = new Point(0, y);
            row.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            health.Controls.Add(row);
            _providerRows.Add(row);
            y += 50;
        }
        health.Resize += (_, _) =>
        {
            healthHint.Width = Math.Max(120, health.ClientSize.Width - 8);
            tableHeader.Width = Math.Max(400, health.ClientSize.Width);
            foreach (var row in _providerRows) row.Width = Math.Max(400, health.ClientSize.Width);
        };

        var bottom = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1,
            BackColor = Theme.BgMain, Padding = new Padding(0, 8, 0, 0), Margin = new Padding(0),
        };
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
        bottom.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        _root.Controls.Add(bottom, 0, 4);

        var quota = Ui.Card(0, 0, 420, BottomHeight - 8);
        quota.Dock = DockStyle.Fill;
        quota.Margin = new Padding(0, 0, 6, 0);
        bottom.Controls.Add(quota, 0, 0);
        var quotaTitle = Ui.Label("Hạn mức OpenCode Go", 10f, Theme.TextWhite, true, 240, 24);
        quotaTitle.Location = new Point(14, 10);
        quota.Controls.Add(quotaTitle);

        var quotaTable = new TableLayoutPanel
        {
            Location = new Point(14, 40), Size = new Size(380, 96), ColumnCount = 2, RowCount = 3,
            BackColor = Color.Transparent, Margin = new Padding(0), Padding = new Padding(0),
        };
        quotaTable.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 62f));
        quotaTable.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 38f));
        for (int i = 0; i < 3; i++) quotaTable.RowStyles.Add(new RowStyle(SizeType.Absolute, 32f));
        quota.Controls.Add(quotaTable);
        string[] quotaNames = { "5 giờ", "Tuần", "Tháng" };
        for (int i = 0; i < 3; i++)
        {
            var caption = Ui.Value(quotaNames[i], 9f, Theme.TextGray, 0, 0, 120, 24);
            caption.Dock = DockStyle.Fill;
            caption.Margin = new Padding(0, 4, 0, 4);
            quotaTable.Controls.Add(caption, 0, i);
            var value = Ui.Value("—", 9.5f, Theme.TextGray, 0, 0, 120, 24, bold: true, right: true);
            value.Dock = DockStyle.Fill;
            value.Margin = new Padding(0, 4, 0, 4);
            value.Font = Ui.NumericFont(9.5f, true);
            quotaTable.Controls.Add(value, 1, i);
            _quotaValues[i] = value;
        }
        _quotaReset = Ui.Value("↻ —", 9f, Theme.TextGray, 14, 142, 380, 20);
        quota.Controls.Add(_quotaReset);
        _quotaStatus = Ui.Value("—", 9f, Theme.TextGray, 14, 166, 380, 20);
        quota.Controls.Add(_quotaStatus);
        quota.Resize += (_, _) =>
        {
            int inner = Math.Max(160, quota.ClientSize.Width - 28);
            quotaTable.Width = inner;
            _quotaReset.Width = inner;
            _quotaStatus.Width = inner;
        };

        var last = Ui.Card(0, 0, 420, BottomHeight - 8);
        last.Dock = DockStyle.Fill;
        last.Margin = new Padding(6, 0, 0, 0);
        bottom.Controls.Add(last, 1, 0);
        var lastTitle = Ui.Label("Request gần nhất", 10f, Theme.TextWhite, true, 240, 24);
        lastTitle.Location = new Point(14, 10);
        last.Controls.Add(lastTitle);
        _lastModel = Ui.Value("Chưa có request", 10.5f, Theme.TextWhite, 14, 36, 390, 24, bold: true);
        last.Controls.Add(_lastModel);
        _lastProvider = Ui.Value("", 9f, Theme.TextGray, 14, 62, 390, 20);
        last.Controls.Add(_lastProvider);
        _lastTokens = Ui.Value("", 9f, Theme.TextWhite, 14, 86, 390, 20);
        last.Controls.Add(_lastTokens);
        _lastCache = Ui.Value("", 9f, Theme.TextGray, 14, 108, 390, 20);
        last.Controls.Add(_lastCache);
        _lastCost = Ui.Value("", 9f, Theme.TextWhite, 14, 130, 390, 20);
        last.Controls.Add(_lastCost);
        _lastTime = Ui.Value("", 9f, Theme.TextGray, 14, 152, 390, 20);
        last.Controls.Add(_lastTime);
        _balance = Ui.Value("", 8.8f, Theme.TextGray, 14, 176, 390, 20);
        last.Controls.Add(_balance);
        last.Resize += (_, _) =>
        {
            int inner = Math.Max(160, last.ClientSize.Width - 28);
            _lastModel.Width = inner;
            _lastProvider.Width = inner;
            _lastTokens.Width = inner;
            _lastCache.Width = inner;
            _lastCost.Width = inner;
            _lastTime.Width = inner;
            _balance.Width = inner;
        };

        RefreshData(_snapshot);
    }

    private static KpiCard AddCard(TableLayoutPanel grid, int col, int row, string title, Color color)
    {
        var card = new KpiCard(title, color) { Dock = DockStyle.Fill, Margin = new Padding(6) };
        grid.Controls.Add(card, col, row);
        return card;
    }

    public void RefreshData(UsageSnapshot snapshot)
    {
        _snapshot = snapshot;
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        _windowLabel.Text = WindowText(snapshot);

        var totals = Sum(snapshot);
        _hasData = totals.Requests > 0 || snapshot.LastEvent != null ||
                   snapshot.Providers.Any(p => p.InputTokens is > 0 || p.OutputTokens is > 0 ||
                                               p.CachedReadTokens is > 0 ||
                                               p.CostExact > 0 || p.CostEstimated > 0);
        SetBanner(!_hasData, snapshot);

        string noData = "chưa có dữ liệu sử dụng";
        bool hasCost = totals.CostExact > 0 || totals.CostEstimated > 0;
        if (hasCost)
        {
            _spend.Set(SpendValue(totals), SpendSub(totals), Theme.Accent);
        }
        else if (KeySpendToday(snapshot) is double keySpend)
        {
            // No gateway/activity rows yet, but /key already knows what this key spent.
            // Show it explicitly as key-scoped so it is never read as workspace totals.
            _spend.Set(Fmt.Money(keySpend), "từ /key · chỉ key này", Theme.Accent);
        }
        else
        {
            _spend.Set(Ui.Missing, noData, Theme.Accent);
        }

        if (totals.Requests > 0)
        {
            _requests.Set(Fmt.Count(totals.Requests),
                totals.Failed > 0 ? Fmt.Count(totals.Failed) + " lỗi" : "không có lỗi",
                totals.Failed > 0 ? Theme.Orange : Theme.Cyan);
        }
        else
        {
            _requests.Set(Ui.Missing, noData, Theme.Cyan);
        }

        _input.Set(totals.InputTokens.HasValue ? Fmt.Tokens(totals.InputTokens) + " tok" : Ui.Missing,
            totals.InputTokens.HasValue ? "token đã chuẩn hoá" : _hasData ? "provider chưa báo" : noData,
            Theme.TextWhite);
        _output.Set(totals.OutputTokens.HasValue ? Fmt.Tokens(totals.OutputTokens) + " tok" : Ui.Missing,
            totals.OutputTokens.HasValue ? "provider báo cáo" : _hasData ? "provider chưa báo" : noData,
            Theme.TextWhite);
        _cached.Set(totals.CachedReadTokens.HasValue ? Fmt.Tokens(totals.CachedReadTokens) + " tok" : Ui.Missing,
            totals.CachedReadTokens.HasValue
                ? "ghi " + (totals.CacheWriteTokens.HasValue ? Fmt.Tokens(totals.CacheWriteTokens) + " tok" : "—")
                : _hasData ? "chưa có cache" : noData,
            Theme.TextWhite);
        _cacheRate.Set(totals.CacheHitRate.HasValue ? Fmt.Percent(totals.CacheHitRate) : Ui.Missing,
            totals.CacheHitRate.HasValue
                ? Fmt.Count(totals.CacheKnownRequests) + " yêu cầu có cache"
                : _hasData ? "chưa đủ dữ liệu cache" : noData,
            Theme.Green);
        _avgInput.Set(totals.Requests > 0 && totals.InputTokens.HasValue
                ? Fmt.Tokens(totals.InputTokens.Value / (double)totals.Requests) + " tok"
                : Ui.Missing,
            totals.Requests > 0 ? "mỗi yêu cầu" : noData, Theme.TextWhite);
        _since.Set(totals.LastRequestAtMs.HasValue ? Fmt.Age(now, totals.LastRequestAtMs) : Ui.Missing,
            totals.LastRequestAtMs.HasValue ? Fmt.LocalTimeShort(totals.LastRequestAtMs) : noData,
            Theme.Teal);

        FreshnessStatus freshness = snapshot.VaultLocked ? FreshnessStatus.Unavailable
            : snapshot.Providers.Any(p => p.Freshness == FreshnessStatus.Live) ? FreshnessStatus.Live
            : snapshot.Providers.Any(p => p.Freshness == FreshnessStatus.Recent) ? FreshnessStatus.Recent
            : snapshot.Providers.Any(p => p.Freshness == FreshnessStatus.Reconciled) ? FreshnessStatus.Reconciled
            : snapshot.Providers.Count > 0 ? FreshnessStatus.Stale : FreshnessStatus.Unavailable;
        _freshness.Text = "Dữ liệu: " + (snapshot.VaultLocked ? "vault đang khoá" : Ui.FreshnessLabel(freshness)) +
                          " · " + Fmt.Age(now, snapshot.GeneratedAtMs) + " trước";
        _freshness.ForeColor = Ui.FreshnessColor(freshness);

        for (int i = 0; i < _providerRows.Count; i++)
        {
            var kind = ProviderKindExtensions.All[i];
            var usage = snapshot.For(kind);
            if (usage != null) _providerRows[i].Set(usage, now);
            else _providerRows[i].SetEmpty(kind);
        }

        var q = snapshot.GoQuota;
        ApplyQuota(0, q?.RollingPercent);
        ApplyQuota(1, q?.WeeklyPercent);
        ApplyQuota(2, q?.MonthlyPercent);
        _quotaReset.Text = "↻ đặt lại " + Fmt.Countdown(now, q?.ResetsAtMs) +
                           (q != null ? " · cập nhật " + Fmt.Age(now, q.CapturedAtMs) + " trước" : "");
        _quotaStatus.Text = q == null ? "Chưa có dữ liệu hạn mức."
            : "Trạng thái: " + (q.Status ?? "ổn");
        _quotaStatus.ForeColor = q?.Status?.Contains("limit", StringComparison.OrdinalIgnoreCase) == true
            ? Theme.Red : Theme.TextGray;

        _lastEventAtMs = snapshot.LastEvent?.CompletedAtMs ?? snapshot.LastEvent?.LocallyObservedAtMs;
        if (snapshot.LastEvent is { } e)
        {
            _lastModel.Text = Fmt.ShortModel(e.ActualModel ?? e.RequestedModel, 48);
            _lastProvider.Text = e.Provider.ToDisplay() + " · " + Ui.RequestStatusLabel(e.Status) +
                                 " · " + Ui.CaptureSourceLabel(e.CaptureSource) +
                                 " · " + Fmt.Age(now, _lastEventAtMs);
            _lastTokens.Text = "Vào " + Fmt.Tokens(e.InputTotalTokensNormalized ?? e.PromptTokensReported) + " tok" +
                               "  →  ra " + Fmt.Tokens(e.OutputTokens) + " tok" +
                               (e.ReasoningTokens.HasValue ? "  ·  lý luận " + Fmt.Tokens(e.ReasoningTokens) + " tok" : "");
            _lastCache.Text = "Cache đọc " + Fmt.Tokens(e.CachedReadTokens) + " tok" +
                              "  ·  ghi " + Fmt.Tokens(e.CacheWriteTokens) + " tok" +
                              "  ·  hit " + (e.CacheHitRate.HasValue ? Fmt.Percent(e.CacheHitRate) : "—");
            _lastCost.Text = "Chi phí " + Ui.CostText(e.CostUsd, e.CostBasis, e.AllowanceCostUsd) +
                             "  ·  " + CostBasisLabel(e.CostBasis);
            _lastTime.Text = Fmt.LocalTime(_lastEventAtMs) +
                             (e.TtftMs.HasValue ? "  ·  TTFT " + Fmt.Duration(e.TtftMs) : "") +
                             (e.DurationMs.HasValue ? "  ·  tổng " + Fmt.Duration(e.DurationMs) : "");
        }
        else
        {
            _lastModel.Text = "Chưa có request";
            _lastProvider.Text = "Chưa có traffic qua gateway.";
            _lastTokens.Text = "";
            _lastCache.Text = "";
            _lastCost.Text = "";
            _lastTime.Text = "";
        }

        _balance.Text = snapshot.Balances.Count == 0
            ? "Số dư: —"
            : "Số dư: " + string.Join("  ·  ", snapshot.Balances.Select(b =>
                b.Label + " " + Fmt.MoneyShort(b.AmountUsd) + " (" + Fmt.Age(now, b.CapturedAtMs) + ")"));
        var amounts = snapshot.Balances.Where(b => b.AmountUsd.HasValue).Select(b => b.AmountUsd!.Value).ToList();
        _balance.ForeColor = amounts.Count == 0 ? Theme.TextGray
            : Color.FromArgb(Thresholds.ColorForBalance(amounts.Min(), ConfigManager.Current.Alerts.LowBalanceUsd));
    }

    private void SetBanner(bool visible, UsageSnapshot snapshot)
    {
        if (_banner.Visible != visible)
        {
            _banner.Visible = visible;
            _root.RowStyles[1].Height = visible ? BannerHeight : 0f;
            _root.Height = HeaderHeight + (visible ? BannerHeight : 0) + KpiHeight + HealthHeight + BottomHeight + 8;
        }
        if (!visible) return;
        int port = snapshot.GatewayPort > 0 ? snapshot.GatewayPort : ConfigManager.Current.Gateway.Port;
        var parts = new List<string>();

        var key = snapshot.OpenRouterKey;
        if (key is not null)
        {
            // OpenRouter's label is already a masked key ("sk-or-v1-e11...0b4"); show the
            // last four only once instead of appending a duplicate suffix.
            string who = !string.IsNullOrWhiteSpace(key.Last4)
                ? "…" + key.Last4
                : !string.IsNullOrWhiteSpace(key.Label) ? key.Label! : "OpenRouter";
            parts.Add("key " + who + ": hôm nay " + Fmt.Money(key.UsageDailyUsd));
        }

        var credits = snapshot.Balances.FirstOrDefault(b => b.Source == "credits") ??
                      snapshot.Balances.FirstOrDefault();
        if (credits?.CreditsUsageUsd is double used)
            parts.Add("workspace đã dùng " + Fmt.Money(used) + " (còn " +
                      Fmt.Money(credits.AmountUsd) + ")");

        if (snapshot.Coverage?.NeedsManagementKey == true)
            parts.Add("thiếu Management key → chưa nhập được /activity 30 ngày");
        else if (!string.IsNullOrWhiteSpace(snapshot.Coverage?.Reason))
            parts.Add(snapshot.Coverage!.Reason!);

        _bannerText.Text = "Chưa có request nào qua gateway 127.0.0.1:" + port +
                           ". " + string.Join(" · ", parts) + ".";
    }

    /// <summary>Spend reported by /key for today, or null when /key has no spend yet.</summary>
    private static double? KeySpendToday(UsageSnapshot snapshot)
    {
        var key = snapshot.OpenRouterKey;
        if (key is null) return null;
        if (key.UsageDailyUsd is > 0) return key.UsageDailyUsd;
        if (key.UsageMonthlyUsd is > 0) return key.UsageMonthlyUsd;
        return null;
    }

    private void ApplyQuota(int index, double? percent)
    {
        _quotaValues[index].Text = Fmt.Percent(percent);
        _quotaValues[index].ForeColor = ThresholdsColor(percent);
    }

    private static string CostBasisLabel(CostBasis basis) => basis switch
    {
        CostBasis.Exact => "chính xác",
        CostBasis.Estimated => "ước tính",
        _ => "chưa rõ",
    };

    private static string WindowText(UsageSnapshot snapshot)
    {
        long startMs = snapshot.WindowStartMs > 0 ? snapshot.WindowStartMs : snapshot.GeneratedAtMs;
        long endMs = snapshot.WindowEndMs > 0 ? snapshot.WindowEndMs : snapshot.GeneratedAtMs;
        var start = DateTimeOffset.FromUnixTimeMilliseconds(startMs).ToLocalTime();
        var end = DateTimeOffset.FromUnixTimeMilliseconds(endMs).ToLocalTime();

        // "Hôm nay" is anchored on UTC days (07:00 local on GMT+7), so the raw start would
        // label the page with yesterday's date and an odd 07:00. Show the local calendar
        // day and 00:00 instead; the underlying range still covers every UTC row.
        if (snapshot.Window == StatsWindow.Today)
        {
            return WeekdayVi(end.DayOfWeek) + ", " + end.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture) +
                   " · " + Ui.StatsWindowLabel(snapshot.Window) +
                   " · 00:00 → " + end.ToString("HH:mm", CultureInfo.InvariantCulture);
        }

        return WeekdayVi(start.DayOfWeek) + ", " + start.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture) +
               " · " + Ui.StatsWindowLabel(snapshot.Window) +
               " · " + start.ToString("HH:mm", CultureInfo.InvariantCulture) +
               " → " + end.ToString("HH:mm", CultureInfo.InvariantCulture);
    }

    private static string WeekdayVi(DayOfWeek day) => day switch
    {
        DayOfWeek.Monday => "Thứ Hai",
        DayOfWeek.Tuesday => "Thứ Ba",
        DayOfWeek.Wednesday => "Thứ Tư",
        DayOfWeek.Thursday => "Thứ Năm",
        DayOfWeek.Friday => "Thứ Sáu",
        DayOfWeek.Saturday => "Thứ Bảy",
        _ => "Chủ Nhật",
    };

    public void Tick()
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var totals = Sum(_snapshot);
        if (totals.LastRequestAtMs.HasValue)
        {
            _since.Set(Fmt.Age(now, totals.LastRequestAtMs), Fmt.LocalTimeShort(totals.LastRequestAtMs), Theme.Teal);
        }
        if (_lastEventAtMs.HasValue && _snapshot.LastEvent is { } last)
        {
            _lastProvider.Text = last.Provider.ToDisplay() + " · " + Ui.RequestStatusLabel(last.Status) +
                                 " · " + Ui.CaptureSourceLabel(last.CaptureSource) +
                                 " · " + Fmt.Age(now, _lastEventAtMs);
        }
        foreach (var row in _providerRows) row.Tick(now);
    }

    private static Color ThresholdsColor(double? percent)
    {
        if (!percent.HasValue) return Theme.TextGray;
        var alerts = ConfigManager.Current.Alerts;
        if (percent.Value >= alerts.HotPercent) return Theme.Red;
        if (percent.Value >= alerts.WarnPercent) return Theme.Orange;
        return Theme.Green;
    }

    private static KpiTotals Sum(UsageSnapshot snapshot)
    {
        var t = new KpiTotals();
        foreach (var p in snapshot.Providers)
        {
            t.Requests += p.Requests;
            t.Failed += p.Failed;
            t.InputTokens = Add(t.InputTokens, p.InputTokens);
            t.OutputTokens = Add(t.OutputTokens, p.OutputTokens);
            t.CachedReadTokens = Add(t.CachedReadTokens, p.CachedReadTokens);
            t.CacheWriteTokens = Add(t.CacheWriteTokens, p.CacheWriteTokens);
            t.CostExact += p.CostExact;
            t.CostEstimated += p.CostEstimated;
            t.CostUnavailableRequests += p.CostUnavailableRequests;
            t.CacheKnownRequests += p.CacheKnownRequests;
            t.CacheHitRequests += p.CacheHitRequests;
            t.LastRequestAtMs = Max(t.LastRequestAtMs, p.LastRequestAtMs);
            t.LastSuccessAtMs = Max(t.LastSuccessAtMs, p.LastSuccessAtMs);
        }
        long cached = snapshot.Providers.Sum(p => p.CachedReadTokens ?? 0);
        long eligible = snapshot.Providers.Sum(p => p.CacheEligibleTokens ?? 0);
        t.CacheHitRate = eligible > 0 ? cached * 100d / eligible : null;
        return t;
    }

    private static long? Add(long? a, long? b) => a.HasValue || b.HasValue ? (a ?? 0) + (b ?? 0) : null;
    private static long? Max(long? a, long? b) => a.HasValue || b.HasValue ? Math.Max(a ?? 0, b ?? 0) : null;

    private static string SpendValue(KpiTotals t)
    {
        if (t.CostExact > 0) return Fmt.Money(t.CostExact);
        return Fmt.Money(t.CostEstimated, CostBasis.Estimated);
    }

    private static string SpendSub(KpiTotals t)
    {
        var parts = new List<string>();
        if (t.CostExact > 0) parts.Add("chính xác " + Fmt.Money(t.CostExact));
        if (t.CostEstimated > 0) parts.Add("ước tính " + Fmt.Money(t.CostEstimated, CostBasis.Estimated));
        if (t.CostUnavailableRequests > 0) parts.Add(Fmt.Count(t.CostUnavailableRequests) + " chưa rõ");
        return parts.Count == 0 ? "chưa có dữ liệu chi phí" : string.Join(" · ", parts);
    }
}

public sealed class KpiCard : Panel
{
    private readonly Label _title;
    private readonly Label _value;
    private readonly Label _sub;
    private string _lastSub = "";

    public KpiCard(string title, Color accent)
    {
        BackColor = Theme.BgCard;
        _title = Ui.Value(title, 8.3f, Theme.TextGray, 14, 6, 200, 16);
        Controls.Add(_title);
        _value = new Label
        {
            Text = "—", AutoSize = false, AutoEllipsis = true, Location = new Point(14, 22),
            Size = new Size(200, 30), ForeColor = accent, BackColor = Color.Transparent,
            Font = Ui.NumericFont(15f, true), TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false,
        };
        Controls.Add(_value);
        _sub = new Label
        {
            Text = "", AutoSize = false, Location = new Point(14, 56), Size = new Size(200, 34),
            ForeColor = Theme.TextGray, BackColor = Color.Transparent,
            Font = new Font("Segoe UI", 8f), TextAlign = ContentAlignment.TopLeft, UseMnemonic = false,
        };
        Controls.Add(_sub);
        Paint += (_, e) =>
        {
            e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using var pen = new Pen(Theme.Border, 1);
            using var path = Ui.RoundRect(new Rectangle(0, 0, Width - 1, Height - 1), 7);
            e.Graphics.DrawPath(pen, path);
        };
        Resize += (_, _) =>
        {
            int width = Math.Max(60, Width - 28);
            _title.Width = width;
            _value.Width = width;
            _sub.Width = width;
            if (_lastSub.Length > 0) SetSub(_lastSub);
        };
    }

    public void Set(string value, string sub, Color color)
    {
        _value.Text = value;
        _value.ForeColor = color;
        _lastSub = sub;
        SetSub(sub);
    }

    /// <summary>
    /// The caption area is exactly two lines high. Text is wrapped at word
    /// boundaries, trailing separators are dropped, and overflow ends in "…" —
    /// so a caption never leaves a lone "·" on its second line.
    /// </summary>
    private void SetSub(string text)
    {
        _sub.Text = text;
        if (string.IsNullOrWhiteSpace(text))
        {
            _sub.Text = "";
            return;
        }
        int width = Math.Max(40, _sub.Width);
        string[] words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var lines = new List<string>();
        int index = 0;
        while (index < words.Length && lines.Count < 2)
        {
            var line = new System.Text.StringBuilder();
            while (index < words.Length)
            {
                if (line.Length == 0 && IsSeparatorWord(words[index]))
                {
                    index++;
                    continue;
                }
                string candidate = line.Length == 0 ? words[index] : line + " " + words[index];
                if (TextRenderer.MeasureText(candidate, _sub.Font).Width > width) break;
                line.Clear().Append(candidate);
                index++;
            }
            if (line.Length == 0 && index < words.Length)
            {
                line.Append(words[index]);
                index++;
            }
            string completed = TrimSeparators(line.ToString());
            if (completed.Length > 0) lines.Add(completed);
        }
        bool truncated = index < words.Length;
        if (truncated && lines.Count > 0)
        {
            int last = lines.Count - 1;
            string tail = lines[last];
            while (tail.Length > 1 && TextRenderer.MeasureText(tail + "…", _sub.Font).Width > width)
                tail = tail[..^1].TrimEnd(' ', ',', '·', '-', '–');
            lines[last] = tail + "…";
        }
        // Avoid a one-word widow on the second line when the caption fits in two lines.
        if (!truncated && lines.Count == 2)
        {
            var firstWords = lines[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var secondWords = lines[1].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (secondWords.Length == 1 && firstWords.Length > 1)
            {
                lines[1] = firstWords[^1] + " " + lines[1];
                lines[0] = string.Join(" ", firstWords[..^1]);
            }
        }
        _sub.Text = lines.Count == 0 ? "…" : string.Join(Environment.NewLine, lines);
    }

    private static bool IsSeparatorWord(string word) =>
        word is "·" or "-" or "–" or "—" or "," or "|" or "+" or "→";

    private static string TrimSeparators(string line) =>
        line.TrimEnd(' ', ',', '·', '-', '–', '—', '|', '+');
}

public sealed class ProviderRow : Panel
{
    private readonly ToolTip _tips = new() { InitialDelay = 300, ReshowDelay = 100 };
    internal static readonly float[] ColumnWidths = { 24f, 26f, 16f, 14f, 8f, 12f };
    private readonly Label _name;
    private readonly Label _status;
    private readonly Label _requests;
    private readonly Label _last;
    private readonly Label _cache;
    private readonly Label _cost;
    private ProviderUsage? _data;

    public ProviderRow()
    {
        Height = 48;
        BackColor = Theme.BgCard;
        var table = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 6, RowCount = 1,
            BackColor = Color.Transparent, Padding = new Padding(12, 0, 12, 0), Margin = new Padding(0),
        };
        float[] widths = ColumnWidths;
        foreach (float width in widths) table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, width));
        table.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        Controls.Add(table);
        _name = Cell(table, 0, 9.5f, Theme.TextWhite, true, false);
        _status = Cell(table, 1, 8.8f, Theme.TextGray, false, false);
        _requests = Cell(table, 2, 9f, Theme.TextWhite, false, true);
        _last = Cell(table, 3, 9f, Theme.TextGray, false, true);
        _cache = Cell(table, 4, 9f, Theme.TextGray, false, true);
        _cost = Cell(table, 5, 9f, Theme.TextWhite, false, true);
        foreach (var label in new[] { _requests, _last, _cache, _cost }) label.Font = Ui.NumericFont(9f);
        Paint += (_, e) =>
        {
            e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using var pen = new Pen(Theme.Border, 1);
            using var path = Ui.RoundRect(new Rectangle(0, 0, Width - 1, Height - 1), 6);
            e.Graphics.DrawPath(pen, path);
        };
    }

    private static Label Cell(TableLayoutPanel table, int column, float size, Color color, bool bold, bool right)
    {
        var label = Ui.CellLabel("", size, color, bold, right);
        table.Controls.Add(label, column, 0);
        return label;
    }

    public void Set(ProviderUsage p, long now)
    {
        _data = p;
        bool stale = p.Freshness == FreshnessStatus.Stale ||
                     p.Connection is ConnectionStatus.Locked or ConnectionStatus.Disconnected or ConnectionStatus.Error;
        _name.Text = p.Provider.ToDisplay();
        _name.ForeColor = stale ? Theme.TextGray : Ui.ConnectionColor(p.Connection);
        _status.Text = Ui.ConnectionLabel(p.Connection) + " · " + Ui.FreshnessLabel(p.Freshness);
        _status.ForeColor = stale ? Theme.TextGray : Ui.ConnectionColor(p.Connection);
        _requests.Text = stale ? Ui.Missing : Fmt.Count(p.Requests);
        _tips.SetToolTip(_requests, p.IsRolling30Day ? "tổng 30 ngày" : "số yêu cầu đã đo");
        _requests.ForeColor = stale ? Theme.TextGray : Theme.TextWhite;
        _last.Text = stale ? Ui.Missing : Fmt.Age(now, p.LastRequestAtMs);
        _tips.SetToolTip(_last, "request gần nhất cách đây " + Fmt.Age(now, p.LastRequestAtMs));
        _last.ForeColor = Theme.TextGray;
        _cache.Text = stale ? "—" : p.CacheHitRate.HasValue ? Fmt.Percent(p.CacheHitRate) : "N/A";
        _cache.ForeColor = p.CacheHitRate.HasValue && !stale ? Theme.Green : Theme.TextGray;
        _cost.Text = stale ? Ui.Missing : (p.AllowanceCost is > 0
            ? Fmt.Money(p.AllowanceCost, CostBasis.Exact, allowance: true)
            : p.CostExact > 0 ? Fmt.Money(p.CostExact)
            : p.CostEstimated > 0 ? Fmt.Money(p.CostEstimated, CostBasis.Estimated)
            : Ui.Missing);
        _cost.ForeColor = stale ? Theme.TextGray : Theme.TextWhite;
    }

    public void SetEmpty(ProviderKind kind)
    {
        _data = null;
        _name.Text = kind.ToDisplay();
        _name.ForeColor = Theme.TextGray;
        _status.Text = "chưa bật";
        _status.ForeColor = Theme.TextGray;
        _requests.Text = Ui.Missing;
        _last.Text = Ui.Missing;
        _cache.Text = Ui.Missing;
        _cost.Text = Ui.Missing;
    }

    public void Tick(long now)
    {
        if (_data == null) return;
        bool stale = _data.Freshness == FreshnessStatus.Stale ||
                     _data.Connection is ConnectionStatus.Locked or ConnectionStatus.Disconnected or ConnectionStatus.Error;
        _last.Text = stale ? Ui.Missing : Fmt.Age(now, _data.LastRequestAtMs);
    }
}
