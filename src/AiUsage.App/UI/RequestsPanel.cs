using AiUsage.Core;

namespace AiUsage.App.UI;

public sealed class RequestsPanel : UserControl, IRefreshable
{
    private readonly AppRuntime _runtime;
    private readonly DataGridView _grid;
    private readonly TextBox _search;
    private readonly ComboBox _provider;
    private readonly ComboBox _status;
    private readonly ComboBox _range;
    private readonly Label _pageLabel;
    private readonly Button _prev;
    private readonly Button _next;
    private readonly TextBox _detail;
    private EventPage _page = new();
    private int _offset;
    private const int PageSize = 100;
    private bool _loading;
    private bool _loaded;

    public RequestsPanel(AppRuntime runtime)
    {
        _runtime = runtime;
        BackColor = Theme.BgMain;

        var header = new Panel { Dock = DockStyle.Top, Height = 96, BackColor = Theme.BgMain };
        Controls.Add(header);
        var title = Ui.Label("Requests", 17f, Theme.TextWhite, true, 300, 34);
        title.Location = new Point(0, 0);
        header.Controls.Add(title);
        var hint = Ui.Label("Chỉ metadata; không bao giờ hiện nội dung prompt/completion.",
            8.5f, Theme.TextDim, false, 420, 18);
        hint.Location = new Point(0, 30);
        header.Controls.Add(hint);

        // A flow strip keeps every filter inside the panel at 1280 and 1920 px instead
        // of running past the right edge with hard-coded X positions.
        var filters = new FlowLayoutPanel
        {
            Location = new Point(0, 52), Height = 34, Width = 620,
            BackColor = Theme.BgMain, FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false, AutoScroll = true, Margin = new Padding(0), Padding = new Padding(0),
        };
        header.Controls.Add(filters);
        header.Resize += (_, _) => filters.Width = Math.Max(200, header.ClientSize.Width - 4);

        _provider = Combo(filters, 150, new[] { "Tất cả provider", "OpenRouter", "OrcaRouter", "OpenCode Go" });
        _status = Combo(filters, 128, new[] { "Mọi trạng thái", "thành công", "lỗi", "đã huỷ" });
        _range = Combo(filters, 118, new[] { "Mọi lúc", "Hôm nay", "24 giờ", "7 ngày", "30 ngày" });
        _range.SelectedIndex = 2;
        _search = new TextBox
        {
            Width = 180, PlaceholderText = "model / request id", Margin = new Padding(0, 3, 6, 0),
            BackColor = Theme.BgInput, ForeColor = Theme.TextWhite, BorderStyle = BorderStyle.FixedSingle,
        };
        _search.KeyPress += (_, e) => { if (e.KeyChar == (char)Keys.Enter) { e.Handled = true; Apply(); } };
        filters.Controls.Add(_search);
        var apply = Ui.Button("Lọc", Apply, 62, 28, primary: true);
        apply.Margin = new Padding(0, 2, 0, 0);
        filters.Controls.Add(apply);

        var body = new Panel { Dock = DockStyle.Fill, BackColor = Theme.BgMain };
        Controls.Add(body);
        body.BringToFront();

        _grid = new DataGridView
        {
            Dock = DockStyle.Fill,
            BackgroundColor = Theme.BgMain,
            BorderStyle = BorderStyle.None,
            GridColor = Theme.BorderSolid,
            RowHeadersVisible = false,
            AllowUserToAddRows = false,
            AllowUserToDeleteRows = false,
            AllowUserToResizeRows = false,
            ReadOnly = true,
            MultiSelect = false,
            SelectionMode = DataGridViewSelectionMode.FullRowSelect,
            VirtualMode = true,
            AutoGenerateColumns = false,
            EnableHeadersVisualStyles = false,
            ColumnHeadersHeight = 30,
            RowTemplate = { Height = 26 },
        };
        _grid.DefaultCellStyle.BackColor = Theme.BgCard;
        _grid.DefaultCellStyle.ForeColor = Theme.TextWhite;
        _grid.DefaultCellStyle.SelectionBackColor = Theme.BgCard2;
        _grid.DefaultCellStyle.SelectionForeColor = Theme.Accent;
        _grid.DefaultCellStyle.Font = new Font("Segoe UI", 8.7f);
        _grid.ColumnHeadersDefaultCellStyle.BackColor = Theme.BgCard2;
        _grid.ColumnHeadersDefaultCellStyle.ForeColor = Theme.TextTeal;
        _grid.ColumnHeadersDefaultCellStyle.Font = new Font("Segoe UI", 8.5f, FontStyle.Bold);
        AddColumns();
        _grid.CellValueNeeded += OnCellValueNeeded;
        _grid.SelectionChanged += (_, _) => ShowDetail();
        body.Controls.Add(_grid);

        var footer = new Panel { Dock = DockStyle.Bottom, Height = 34, BackColor = Theme.BgMain };
        Controls.Add(footer);
        _pageLabel = Ui.Label("", 8.5f, Theme.TextGray, false, 300, 20);
        _pageLabel.Location = new Point(0, 8);
        footer.Controls.Add(_pageLabel);
        _prev = Ui.Button("‹ Trước", () => Page(-1), 80, 26);
        _prev.Location = new Point(320, 4);
        footer.Controls.Add(_prev);
        _next = Ui.Button("Sau ›", () => Page(1), 80, 26);
        _next.Location = new Point(408, 4);
        footer.Controls.Add(_next);

        var detailPanel = new Panel { Dock = DockStyle.Bottom, Height = 150, BackColor = Theme.BgMain, Padding = new Padding(0, 6, 0, 0) };
        Controls.Add(detailPanel);
        detailPanel.BringToFront();
        var detailTitle = Ui.Label("Chi tiết request", 9f, Theme.TextTeal, true, 200, 18);
        detailTitle.Location = new Point(0, 4);
        detailPanel.Controls.Add(detailTitle);
        _detail = new TextBox
        {
            Location = new Point(0, 24), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Bottom,
            Size = new Size(detailPanel.Width, 118), Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical,
            BackColor = Theme.BgCard, ForeColor = Theme.TextWhite, BorderStyle = BorderStyle.None,
            Font = new Font("Consolas", 8.5f),
        };
        detailPanel.Controls.Add(_detail);
        detailPanel.Resize += (_, _) => _detail.Size = new Size(detailPanel.ClientSize.Width, Math.Max(40, detailPanel.ClientSize.Height - 28));
        detailPanel.Height = 160;

        LoadPage();
    }

    private static ComboBox Combo(Control parent, int width, string[] items)
    {
        var combo = new ComboBox
        {
            Width = width, DropDownStyle = ComboBoxStyle.DropDownList,
            Margin = new Padding(0, 3, 6, 0),
            BackColor = Theme.BgInput, ForeColor = Theme.TextWhite, FlatStyle = FlatStyle.Flat,
        };
        combo.Items.AddRange(items);
        combo.SelectedIndex = 0;
        parent.Controls.Add(combo);
        return combo;
    }

    private void AddColumns()
    {
        void Add(string name, string header, int width, bool right = false, bool fill = false)
        {
            var column = new DataGridViewTextBoxColumn
            {
                Name = name, HeaderText = header, Width = width, MinimumWidth = width,
                SortMode = DataGridViewColumnSortMode.NotSortable,
                DefaultCellStyle = new DataGridViewCellStyle
                {
                    Alignment = right
                        ? DataGridViewContentAlignment.MiddleRight
                        : DataGridViewContentAlignment.MiddleLeft,
                },
            };
            if (fill)
            {
                column.AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
                column.FillWeight = 100f;
                column.MinimumWidth = 160;
            }
            column.HeaderCell.Style.Alignment = right
                ? DataGridViewContentAlignment.MiddleRight
                : DataGridViewContentAlignment.MiddleLeft;
            if (right) column.DefaultCellStyle.Font = Ui.NumericFont(8.7f);
            _grid.Columns.Add(column);
        }
        Add("time", "Thời gian", 132);
        Add("provider", "Prov", 50);
        Add("model", "Model", 170, fill: true);
        Add("status", "Trạng thái", 82);
        Add("requests", "SL", 46, right: true);
        Add("input", "Vào", 68, right: true);
        Add("cached", "Cache đọc", 78, right: true);
        Add("write", "Ghi", 62, right: true);
        Add("output", "Ra", 64, right: true);
        Add("cache", "%", 52, right: true);
        Add("cost", "Chi phí", 82, right: true);
        Add("duration", "TG", 56, right: true);
        Add("source", "Nguồn", 72);
    }

    private void Apply()
    {
        _offset = 0;
        LoadPage();
    }

    private void Page(int direction)
    {
        int next = _offset + direction * PageSize;
        if (next < 0) return;
        if (direction > 0 && _offset + _page.Events.Count >= _page.TotalCount) return;
        _offset = next;
        LoadPage();
    }

    private EventFilter BuildFilter()
    {
        var filter = new EventFilter { Offset = _offset, Limit = PageSize };
        if (_provider.SelectedIndex > 0)
            filter.Provider = (ProviderKind)(_provider.SelectedIndex - 1);
        if (_status.SelectedIndex > 0)
            filter.Status = RequestStatusExtensions.Parse(_status.SelectedItem?.ToString());
        if (!string.IsNullOrWhiteSpace(_search.Text))
            filter.Search = _search.Text.Trim();
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        filter.FromMs = _range.SelectedIndex switch
        {
            1 => StatsWindowRange.Resolve(StatsWindow.Today, now, null).FromMs,
            2 => now - 24L * 3600 * 1000,
            3 => now - 7L * 24 * 3600 * 1000,
            4 => now - 30L * 24 * 3600 * 1000,
            _ => null,
        };
        return filter;
    }

    private async void LoadPage()
    {
        if (_loading) return;
        _loading = true;
        _prev.Enabled = false;
        _next.Enabled = false;
        _pageLabel.Text = "Đang tải…";
        try
        {
            var filter = BuildFilter();
            var page = await Task.Run(() => _runtime.Db.QueryEvents(filter));
            if (IsDisposed) return;
            _page = page;
            _grid.RowCount = 0;
            _grid.RowCount = page.Events.Count;
            _grid.Invalidate();
            int pageNo = page.Events.Count == 0 ? 1 : _offset / PageSize + 1;
            _pageLabel.Text = $"{Fmt.Count(page.TotalCount)} yêu cầu · trang {pageNo} · {page.Events.Count} dòng";
            _prev.Enabled = _offset > 0;
            _next.Enabled = _offset + page.Events.Count < page.TotalCount;
            _loaded = true;
            if (page.Events.Count > 0)
            {
                _grid.Rows[0].Selected = true;
                ShowDetail();
            }
            else _detail.Text = "Không có request khớp bộ lọc.";
        }
        catch (Exception ex)
        {
            _pageLabel.Text = "Lỗi: " + SecretRedactor.Redact(ex.Message);
        }
        finally
        {
            _loading = false;
        }
    }

    private void OnCellValueNeeded(object? sender, DataGridViewCellValueEventArgs e)
    {
        if (e.RowIndex < 0 || e.RowIndex >= _page.Events.Count) return;
        var item = _page.Events[e.RowIndex];
        e.Value = _grid.Columns[e.ColumnIndex].Name switch
        {
            "time" => Fmt.LocalTime(item.CompletedAtMs ?? item.LocallyObservedAtMs),
            "provider" => item.Provider.ToLabel(),
            "model" => item.ActualModel ?? item.RequestedModel ?? Ui.Missing,
            "status" => Ui.RequestStatusLabel(item.Status),
            "requests" => Fmt.Count(item.RequestCount),
            "input" => Fmt.Tokens(item.InputTotalTokensNormalized ?? item.PromptTokensReported),
            "cached" => Fmt.Tokens(item.CachedReadTokens),
            "write" => Fmt.Tokens(item.CacheWriteTokens),
            "output" => Fmt.Tokens(item.OutputTokens),
            "cache" => item.CacheHitRate.HasValue ? Fmt.Percent(item.CacheHitRate) : Ui.Missing,
            "cost" => Ui.CostText(item.CostUsd, item.CostBasis, item.AllowanceCostUsd),
            "duration" => Fmt.Duration(item.DurationMs),
            "source" => Ui.CaptureSourceLabel(item.CaptureSource),
            _ => "",
        };
    }

    private void ShowDetail()
    {
        if (_grid.CurrentRow == null) return;
        int index = _grid.CurrentRow.Index;
        if (index < 0 || index >= _page.Events.Count) return;
        var e = _page.Events[index];
        string raw = e.RawUsageJson ?? "";
        if (raw.Length > 1800) raw = raw[..1800] + "…";
        _detail.Text =
            "id: " + e.Id + Environment.NewLine +
            "provider: " + e.Provider.ToDisplay() + "  status: " + e.Status.ToDb() +
            "  source: " + e.CaptureSource.ToDb() +
            "  requests: " + Fmt.Count(e.RequestCount) + Environment.NewLine +
            "model: " + (e.ActualModel ?? e.RequestedModel ?? "–") +
            "  requested: " + (e.RequestedModel ?? "–") + Environment.NewLine +
            "provider_request_id: " + (e.ProviderRequestId ?? "–") +
            "  local: " + e.LocalCorrelationId + Environment.NewLine +
            "completed: " + Fmt.LocalTime(e.CompletedAtMs) +
            "  observed: " + Fmt.LocalTime(e.LocallyObservedAtMs) +
            "  duration: " + Fmt.Duration(e.DurationMs) +
            "  ttft: " + Fmt.Duration(e.TtftMs) + Environment.NewLine +
            "tokens: input_reported=" + N(e.InputTokensReported) + " prompt=" + N(e.PromptTokensReported) +
            " input_total=" + N(e.InputTotalTokensNormalized) + " uncached=" + N(e.InputUncachedTokensNormalized) +
            " cached=" + N(e.CachedReadTokens) + " write=" + N(e.CacheWriteTokens) +
            " write5m=" + N(e.CacheWriteTokens5m) + " write1h=" + N(e.CacheWriteTokens1h) +
            " output=" + N(e.OutputTokens) + " reasoning=" + N(e.ReasoningTokens) + Environment.NewLine +
            "cache: rate=" + (e.CacheHitRate.HasValue ? Fmt.Percent(e.CacheHitRate) : "N/A") +
            " basis=" + (e.CacheHitRateBasis ?? "–") +
            " response_cache=" + (e.ResponseCacheStatus ?? "–") + Environment.NewLine +
            "cost: " + Ui.CostText(e.CostUsd, e.CostBasis, e.AllowanceCostUsd) +
            " basis=" + e.CostBasis.ToDb() + " list=" + (e.ListCostUsd.HasValue ? Fmt.Money(e.ListCostUsd) : "–") +
            " allowance=" + (e.AllowanceCostUsd.HasValue ? Fmt.Money(e.AllowanceCostUsd, CostBasis.Exact, true) : "–") +
            " billing=" + (e.BillingSource ?? "–") + Environment.NewLine +
            "raw usage (sanitized): " + (raw.Length == 0 ? "–" : raw);
    }

    private static string N(long? value) => value?.ToString() ?? "–";

    public void RefreshData(UsageSnapshot snapshot)
    {
        // Deliberately do not reload the page on every event; the user's scroll and
        // filters stay stable. The footer shows the local DB count when reloaded.
        if (!_loaded) LoadPage();
    }
}
