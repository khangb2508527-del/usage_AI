using System.Windows.Forms.DataVisualization.Charting;
using AiUsage.App.UI.GHelperStyle;
using AiUsage.Core;

namespace AiUsage.App.UI;

/// <summary>Hourly/daily rollups and the model mix for the selected range.</summary>
public sealed class TrendsPanel : UserControl, IRefreshable
{
    private enum Metric
    {
        Requests,
        Cost,
        Tokens,
    }

    private readonly AppRuntime _runtime;
    private readonly ComboBox _range;
    private readonly ComboBox _metric;
    private readonly RChart _chart;
    private readonly DataGridView _models;
    private readonly Label _summary;
    private readonly Label _status;
    private DateTimeOffset _lastLoad = DateTimeOffset.MinValue;
    private bool _loading;

    public TrendsPanel(AppRuntime runtime)
    {
        _runtime = runtime;
        BackColor = Theme.BgMain;

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = Theme.BgMain,
            ColumnCount = 1,
            RowCount = 3,
            Padding = new Padding(0),
            Margin = new Padding(0),
        };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 66));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 300));
        Controls.Add(layout);

        var header = new Panel { Dock = DockStyle.Fill, BackColor = Theme.BgMain };
        layout.Controls.Add(header, 0, 0);
        var title = Ui.Label("Xu hướng", 17f, Theme.TextWhite, true, 260, 34);
        title.Location = new Point(0, 0);
        header.Controls.Add(title);
        _summary = Ui.Label("", 8.8f, Theme.TextGray, false, 520, 18);
        _summary.Location = new Point(0, 30);
        header.Controls.Add(_summary);

        _range = new ComboBox
        {
            Location = new Point(560, 2), Width = 120, DropDownStyle = ComboBoxStyle.DropDownList,
            BackColor = Theme.BgInput, ForeColor = Theme.TextWhite, FlatStyle = FlatStyle.Flat,
        };
        _range.Items.AddRange(new object[] { "24 giờ", "7 ngày", "30 ngày" });
        _range.SelectedIndex = 0;
        _range.SelectedIndexChanged += (_, _) => { _lastLoad = DateTimeOffset.MinValue; LoadAsync(); };
        header.Controls.Add(_range);

        _metric = new ComboBox
        {
            Location = new Point(690, 2), Width = 120, DropDownStyle = ComboBoxStyle.DropDownList,
            BackColor = Theme.BgInput, ForeColor = Theme.TextWhite, FlatStyle = FlatStyle.Flat,
        };
        _metric.Items.AddRange(new object[] { "Yêu cầu", "Chi phí", "Token" });
        _metric.SelectedIndex = 0;
        _metric.SelectedIndexChanged += (_, _) => { _lastLoad = DateTimeOffset.MinValue; LoadAsync(); };
        header.Controls.Add(_metric);

        var refresh = Ui.Button("Tải lại", () => { _lastLoad = DateTimeOffset.MinValue; LoadAsync(); }, 84, 26);
        refresh.Location = new Point(820, 1);
        header.Controls.Add(refresh);

        _status = Ui.Label("", 8.3f, Theme.TextDim, false, 520, 18);
        _status.Location = new Point(0, 46);
        _status.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
        header.Controls.Add(_status);

        header.Resize += (_, _) =>
        {
            refresh.Left = Math.Max(0, header.ClientSize.Width - refresh.Width);
            _metric.Left = Math.Max(0, refresh.Left - _metric.Width - 12);
            _range.Left = Math.Max(0, _metric.Left - _range.Width - 12);
            _summary.Width = Math.Max(160, _range.Left - 12);
            _status.Width = Math.Max(160, header.ClientSize.Width - 8);
        };

        var chartCard = Ui.Card(0, 0, 600, 300);
        chartCard.Dock = DockStyle.Fill;
        chartCard.Margin = new Padding(0, 0, 0, 8);
        layout.Controls.Add(chartCard, 0, 1);

        _chart = new RChart { Dock = DockStyle.Fill, BackColor = Theme.BgCard, Margin = new Padding(8) };
        ConfigureChart();
        chartCard.Controls.Add(_chart);

        var modelsCard = Ui.Card(0, 0, 600, 224);
        modelsCard.Dock = DockStyle.Fill;
        modelsCard.Margin = new Padding(0);
        layout.Controls.Add(modelsCard, 0, 2);
        var modelsTitle = Ui.Label("Model nổi bật", 9.5f, Theme.TextTeal, true, 220, 20);
        modelsTitle.Location = new Point(12, 8);
        modelsCard.Controls.Add(modelsTitle);

        _models = new DataGridView
        {
            Location = new Point(12, 30), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Bottom,
            Size = new Size(modelsCard.Width - 24, modelsCard.Height - 40),
            BackgroundColor = Theme.BgCard,
            BorderStyle = BorderStyle.None,
            GridColor = Theme.BorderSolid,
            RowHeadersVisible = false,
            AllowUserToAddRows = false,
            AllowUserToDeleteRows = false,
            AllowUserToResizeRows = false,
            ReadOnly = true,
            MultiSelect = false,
            SelectionMode = DataGridViewSelectionMode.FullRowSelect,
            AutoGenerateColumns = false,
            EnableHeadersVisualStyles = false,
            ColumnHeadersHeight = 26,
            RowTemplate = { Height = 23 },
        };
        _models.DefaultCellStyle.BackColor = Theme.BgCard;
        _models.DefaultCellStyle.ForeColor = Theme.TextWhite;
        _models.DefaultCellStyle.SelectionBackColor = Theme.BgCard2;
        _models.DefaultCellStyle.SelectionForeColor = Theme.Accent;
        _models.DefaultCellStyle.Font = new Font("Segoe UI", 8.5f);
        _models.ColumnHeadersDefaultCellStyle.BackColor = Theme.BgCard2;
        _models.ColumnHeadersDefaultCellStyle.ForeColor = Theme.TextTeal;
        _models.ColumnHeadersDefaultCellStyle.Font = new Font("Segoe UI", 8.3f, FontStyle.Bold);
        AddModelColumns();
        modelsCard.Controls.Add(_models);
        modelsCard.Resize += (_, _) => _models.Size = new Size(
            Math.Max(200, modelsCard.ClientSize.Width - 24), Math.Max(80, modelsCard.ClientSize.Height - 40));

        LoadAsync();
    }

    private void ConfigureChart()
    {
        _chart.ChartAreas.Clear();
        _chart.Series.Clear();
        _chart.Legends.Clear();

        var area = new ChartArea("main")
        {
            BackColor = Theme.BgCard,
            AxisX =
            {
                LabelStyle = { ForeColor = Theme.TextGray, Font = new Font("Segoe UI", 7.8f) },
                MajorGrid = { LineColor = Theme.Border, LineDashStyle = ChartDashStyle.Dot },
                MajorTickMark = { LineColor = Theme.Border },
                LineColor = Theme.Border,
            },
            AxisY =
            {
                LabelStyle = { ForeColor = Theme.TextGray, Font = new Font("Segoe UI", 7.8f) },
                MajorGrid = { LineColor = Theme.Border, LineDashStyle = ChartDashStyle.Dot },
                MajorTickMark = { LineColor = Theme.Border },
                LineColor = Theme.Border,
            },
        };
        area.AxisX.IsMarginVisible = false;
        area.AxisY.IsStartedFromZero = true;
        _chart.ChartAreas.Add(area);

        var legend = new Legend("legend")
        {
            BackColor = Color.Transparent,
            ForeColor = Theme.TextGray,
            Font = new Font("Segoe UI", 8f),
            Docking = Docking.Top,
            Alignment = StringAlignment.Far,
        };
        _chart.Legends.Add(legend);

        foreach (var kind in ProviderKindExtensions.All)
        {
            var series = new Series(kind.ToId())
            {
                ChartArea = "main",
                Legend = "legend",
                ChartType = SeriesChartType.Spline,
                BorderWidth = 2,
                XValueType = ChartValueType.DateTime,
                IsVisibleInLegend = true,
                LegendText = kind.ToDisplay(),
                Color = ProviderColor(kind),
                ToolTip = "#VALY",
            };
            _chart.Series.Add(series);
        }
    }

    private static Color ProviderColor(ProviderKind kind) => kind switch
    {
        ProviderKind.OpenRouter => Theme.Accent,
        ProviderKind.OpenCodeGo => Theme.Cyan,
        _ => Theme.Orange,
    };

    private void AddModelColumns()
    {
        void Add(string name, string header, int width, bool right = false, bool fill = false)
        {
            var column = new DataGridViewTextBoxColumn
            {
                Name = name,
                HeaderText = header,
                Width = width,
                MinimumWidth = name == "model" ? 180 : width,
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
            }
            column.HeaderCell.Style.Alignment = right
                ? DataGridViewContentAlignment.MiddleRight
                : DataGridViewContentAlignment.MiddleLeft;
            if (right) column.DefaultCellStyle.Font = Ui.NumericFont(8.5f);
            _models.Columns.Add(column);
        }
        Add("model", "Model", 220, fill: true);
        Add("provider", "Prov", 60);
        Add("requests", "Yêu cầu", 84, right: true);
        Add("input", "Vào", 82, right: true);
        Add("output", "Ra", 82, right: true);
        Add("cost", "Chi phí", 92, right: true);
    }

    private (long From, long To, long BucketMs) ResolveRange()
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        return _range.SelectedIndex switch
        {
            1 => (now - 7L * 24 * 3600 * 1000, now, 24L * 3600 * 1000),
            2 => (now - 30L * 24 * 3600 * 1000, now, 24L * 3600 * 1000),
            _ => (now - 24L * 3600 * 1000, now, 3600L * 1000),
        };
    }

    private async void LoadAsync()
    {
        if (_loading || IsDisposed) return;
        if (DateTimeOffset.UtcNow - _lastLoad < TimeSpan.FromSeconds(5) && _lastLoad != DateTimeOffset.MinValue) return;
        _loading = true;
        _status.Text = "Đang tải…";
        try
        {
            var (from, to, bucketMs) = ResolveRange();
            var metric = (Metric)_metric.SelectedIndex;
            var trend = await Task.Run(() => _runtime.Db.GetTrend(from, to));
            var models = await Task.Run(() => _runtime.Db.GetModelBreakdown(from, to, 10));
            if (IsDisposed) return;
            RenderChart(trend, from, to, bucketMs, metric);
            RenderModels(models);
            _lastLoad = DateTimeOffset.UtcNow;
            _status.Text = "Nguồn: SQLite cục bộ · cập nhật " + DateTime.Now.ToString("HH:mm:ss");
        }
        catch (Exception ex)
        {
            _status.Text = "Lỗi: " + SecretRedactor.Redact(ex.Message);
        }
        finally
        {
            _loading = false;
        }
    }

    private void RenderChart(List<TrendPoint> trend, long from, long to, long bucketMs, Metric metric)
    {
        foreach (var series in _chart.Series) series.Points.Clear();
        int bucketCount = Math.Max(1, (int)Math.Ceiling((to - from) / (double)bucketMs));
        var buckets = new long[bucketCount];
        for (int i = 0; i < bucketCount; i++) buckets[i] = from + i * bucketMs;

        var values = new Dictionary<(ProviderKind, long), double>();
        foreach (var point in trend)
        {
            long bucket = from + ((point.BucketStartMs - from) / bucketMs) * bucketMs;
            var key = (point.Provider, bucket);
            double value = metric switch
            {
                Metric.Cost => point.CostExact + point.CostEstimated,
                Metric.Tokens => (point.InputTokens ?? 0) + (point.OutputTokens ?? 0),
                _ => point.Requests,
            };
            values[key] = values.GetValueOrDefault(key) + value;
        }

        double total = 0;
        foreach (var series in _chart.Series)
        {
            var kind = ProviderKindExtensions.TryParse(series.Name, out var parsed) ? parsed : ProviderKind.OpenRouter;
            foreach (long bucket in buckets)
            {
                double value = values.GetValueOrDefault((kind, bucket));
                total += value;
                var point = new DataPoint();
                point.SetValueXY(DateTimeOffset.FromUnixTimeMilliseconds(bucket).ToLocalTime().DateTime, value);
                point.ToolTip = kind.ToDisplay() + Environment.NewLine +
                                DateTimeOffset.FromUnixTimeMilliseconds(bucket).ToLocalTime().ToString("yyyy-MM-dd HH:mm") +
                                Environment.NewLine + FormatMetric(value, metric);
                series.Points.Add(point);
            }
        }

        string labelFormat = bucketMs >= 24L * 3600 * 1000 ? "MM-dd" : "HH:mm";
        _chart.ChartAreas[0].AxisX.LabelStyle.Format = labelFormat;
        _chart.ChartAreas[0].AxisX.Interval = Math.Max(1, bucketCount / 8);
        _chart.ChartAreas[0].AxisY.LabelStyle.Format = metric == Metric.Cost ? "$0.####" : "#,##0";
        _chart.ChartAreas[0].AxisY.Title = metric switch
        {
            Metric.Cost => "USD",
            Metric.Tokens => "token",
            _ => "yêu cầu",
        };
        _chart.ChartAreas[0].AxisY.TitleForeColor = Theme.TextDim;
        _chart.Invalidate();

        string rangeText = _range.SelectedIndex switch
        {
            1 => "7 ngày",
            2 => "30 ngày",
            _ => "24 giờ",
        };
        _summary.Text = rangeText + " · " + FormatMetric(total, metric) +
                        (metric == Metric.Requests ? "" : " · " + Fmt.Count(trend.Sum(p => p.Requests)) + " yêu cầu");
    }

    private static string FormatMetric(double value, Metric metric) => metric switch
    {
        Metric.Cost => Fmt.Money(value),
        Metric.Tokens => Fmt.Tokens(value) + " tok",
        _ => Fmt.Count(value) + " yêu cầu",
    };

    private void RenderModels(List<ModelBreakdown> models)
    {
        _models.Rows.Clear();
        foreach (var item in models)
        {
            int index = _models.Rows.Add(
                item.Model,
                item.Provider.ToLabel(),
                Fmt.Count(item.Requests),
                Fmt.Tokens(item.InputTokens),
                Fmt.Tokens(item.OutputTokens),
                item.CostExact > 0 ? Fmt.Money(item.CostExact)
                    : item.CostEstimated > 0 ? Fmt.Money(item.CostEstimated, CostBasis.Estimated) : Ui.Missing);
            _models.Rows[index].Cells[0].ToolTipText = item.Model;
        }
        if (models.Count == 0)
            _models.Rows.Add("Chưa có dữ liệu", "", "", "", "", "");
    }

    public void RefreshData(UsageSnapshot snapshot)
    {
        if (DateTimeOffset.UtcNow - _lastLoad > TimeSpan.FromSeconds(30))
            LoadAsync();
    }
}
