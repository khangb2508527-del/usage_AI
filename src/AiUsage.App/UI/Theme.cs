using System.Drawing.Drawing2D;
using AiUsage.Core;

namespace AiUsage.App.UI;

public static class AppState
{
    public static OverlayManager? Overlay;
    public static AppRuntime? Runtime;
    /// <summary>The one control window (dashboard + overlay settings). Null until first shown.</summary>
    public static DashboardForm? ControlForm;
    public static bool Demo;
}

public static class Theme
{
    public static readonly Color BgMain = Color.FromArgb(15, 20, 30);
    public static readonly Color BgCard = Color.FromArgb(22, 30, 48);
    public static readonly Color BgCard2 = Color.FromArgb(28, 38, 58);
    public static readonly Color BgInput = Color.FromArgb(15, 20, 35);
    public static readonly Color BgToggle = Color.FromArgb(25, 35, 55);
    public static readonly Color Accent = Color.FromArgb(78, 204, 163);
    public static readonly Color AccentDim = Color.FromArgb(40, 78, 204, 163);
    public static readonly Color TextWhite = Color.FromArgb(230, 235, 240);
    public static readonly Color TextGray = Color.FromArgb(120, 130, 145);
    public static readonly Color TextDim = Color.FromArgb(90, 100, 115);
    public static readonly Color TextTeal = Color.FromArgb(78, 204, 163);
    public static readonly Color Teal = Color.FromArgb(45, 212, 191);
    public static readonly Color Red = Color.FromArgb(239, 68, 68);
    public static readonly Color Orange = Color.FromArgb(249, 115, 22);
    public static readonly Color Yellow = Color.FromArgb(234, 179, 8);
    public static readonly Color Green = Color.FromArgb(34, 197, 94);
    public static readonly Color Cyan = Color.FromArgb(56, 189, 248);
    public static readonly Color ToggleOff = Color.FromArgb(60, 65, 80);
    public static readonly Color Border = Color.FromArgb(40, 255, 255, 255);
    /// <summary>Opaque version of <see cref="Border"/>: DataGridView.GridColor rejects alpha.</summary>
    public static readonly Color BorderSolid = Color.FromArgb(58, 64, 74);
}

public static class Ui
{
    public const string Missing = Fmt.Missing;

    public static Label Label(string text, float size = 9.5f, Color? color = null,
        bool bold = false, int width = 0, int height = 0)
    {
        return new Label
        {
            Text = text,
            AutoSize = width <= 0,
            Size = width > 0 ? new Size(width, height > 0 ? height : 20) : Size.Empty,
            ForeColor = color ?? Theme.TextWhite,
            BackColor = Color.Transparent,
            Font = new Font("Segoe UI", size, bold ? FontStyle.Bold : FontStyle.Regular),
        };
    }

    /// <summary>Single-line label with a fixed width: long text is ellipsized, never clipped.</summary>
    public static Label Value(string text, float size, Color color, int x, int y, int width, int height,
        bool bold = false, bool right = false)
    {
        return new Label
        {
            Text = text,
            AutoSize = false,
            Location = new Point(x, y),
            Size = new Size(Math.Max(20, width), height),
            ForeColor = color,
            BackColor = Color.Transparent,
            Font = new Font("Segoe UI", size, bold ? FontStyle.Bold : FontStyle.Regular),
            TextAlign = right ? ContentAlignment.MiddleRight : ContentAlignment.MiddleLeft,
            AutoEllipsis = true,
            UseMnemonic = false,
        };
    }

    /// <summary>Monospaced = tabular figures, used for every number column and KPI value.</summary>
    public static Font NumericFont(float size, bool bold = false) =>
        new Font("Consolas", size, bold ? FontStyle.Bold : FontStyle.Regular);

    /// <summary>
    /// Cell label that always stays on ONE line: it ellipsizes instead of word-wrapping,
    /// so a long provider status cannot make a table row taller than its neighbours.
    /// </summary>
    public static Label CellLabel(string text, float size, Color color, bool bold, bool right)
    {
        return new SingleLineLabel
        {
            Text = text,
            AutoSize = false,
            Dock = DockStyle.Fill,
            ForeColor = color,
            BackColor = Color.Transparent,
            Font = new Font("Segoe UI", size, bold ? FontStyle.Bold : FontStyle.Regular),
            TextAlign = right ? ContentAlignment.MiddleRight : ContentAlignment.MiddleLeft,
            Margin = new Padding(0, 0, 6, 0),
            UseMnemonic = false,
        };
    }

/// <summary>Label that draws a single ellipsized line; never wraps to a second line.</summary>
public sealed class SingleLineLabel : Label
{
    public SingleLineLabel()
    {
        AutoSize = false;
        BackColor = Color.Transparent;
        UseMnemonic = false;
        SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Color behind = Parent?.BackColor ?? BackColor;
        if (behind.A > 0)
            e.Graphics.Clear(behind);

        var flags = TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter |
                    TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping;
        if (TextAlign is ContentAlignment.MiddleRight or ContentAlignment.TopRight or ContentAlignment.BottomRight)
            flags |= TextFormatFlags.Right;
        else if (TextAlign is ContentAlignment.MiddleCenter or ContentAlignment.TopCenter or ContentAlignment.BottomCenter)
            flags |= TextFormatFlags.HorizontalCenter;

        Rectangle rect = ClientRectangle;
        TextRenderer.DrawText(e.Graphics, Text, Font, rect, ForeColor, flags);
    }
}

    /// <summary>
    /// Button sized from its rendered text so Vietnamese labels are never clipped
    /// at 96/120/144 DPI.
    /// </summary>
    public static Button AutoButton(string text, Action onClick, int height = 32,
        bool primary = false, int minWidth = 0)
    {
        var button = Button(text, onClick, Math.Max(minWidth, 64), height, primary);
        var measured = TextRenderer.MeasureText(text, button.Font);
        button.Width = Math.Max(minWidth, measured.Width + 30);
        button.Height = Math.Max(height, measured.Height + 10);
        return button;
    }

    public static string ConnectionLabel(ConnectionStatus status) => status switch
    {
        ConnectionStatus.Connected => "Đã kết nối",
        ConnectionStatus.NeedsAttention => "Cần chú ý",
        ConnectionStatus.Disconnected => "Đã ngắt",
        ConnectionStatus.Error => "Lỗi kết nối",
        ConnectionStatus.Locked => "Vault đang khoá",
        _ => "Chưa rõ",
    };

    public static string FreshnessLabel(FreshnessStatus status) => status switch
    {
        FreshnessStatus.Live => "trực tiếp",
        FreshnessStatus.Recent => "gần đây",
        FreshnessStatus.Reconciled => "đã đối soát",
        FreshnessStatus.Stale => "cũ",
        _ => "chưa có",
    };

    public static string StatsWindowLabel(StatsWindow window) => window switch
    {
        StatsWindow.Last24Hours => "24 giờ qua",
        StatsWindow.Session => "Phiên này",
        _ => "Hôm nay",
    };

    public static string RequestStatusLabel(RequestStatus status) => status switch
    {
        RequestStatus.Success => "thành công",
        RequestStatus.Failed => "lỗi",
        RequestStatus.Cancelled => "đã huỷ",
        _ => "không rõ",
    };

    public static string CaptureSourceLabel(CaptureSource source) => source switch
    {
        CaptureSource.LocalGateway => "gateway",
        CaptureSource.ProviderApi => "provider API",
        CaptureSource.Analytics => "analytics",
        _ => "nhập tay",
    };

    public static Label Section(string text, int x, int y, int width)
    {
        return new Label
        {
            Text = text,
            Location = new Point(x, y),
            Size = new Size(width, 18),
            ForeColor = Theme.TextTeal,
            BackColor = Color.Transparent,
            Font = new Font("Segoe UI", 8f, FontStyle.Bold),
            TextAlign = ContentAlignment.BottomLeft,
        };
    }

    public static Button Button(string text, Action onClick, int width = 120, int height = 32,
        bool primary = false)
    {
        var button = new Button
        {
            Text = text,
            Size = new Size(width, height),
            FlatStyle = FlatStyle.Flat,
            BackColor = primary ? Theme.Accent : Theme.BgCard,
            ForeColor = primary ? Theme.BgMain : Theme.TextTeal,
            Cursor = Cursors.Hand,
            Font = new Font("Segoe UI", 9f, primary ? FontStyle.Bold : FontStyle.Regular),
        };
        button.FlatAppearance.BorderColor = Theme.Accent;
        button.FlatAppearance.BorderSize = 1;
        button.Click += (_, _) => onClick();
        return button;
    }

    public static Panel Card(int x, int y, int width, int height, Color? back = null)
    {
        var panel = new Panel
        {
            Location = new Point(x, y),
            Size = new Size(width, height),
            BackColor = back ?? Theme.BgCard,
        };
        panel.Paint += (_, e) =>
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using var pen = new Pen(Theme.Border, 1);
            using var path = RoundRect(new Rectangle(0, 0, panel.Width - 1, panel.Height - 1), 7);
            e.Graphics.DrawPath(pen, path);
        };
        return panel;
    }

    public static GraphicsPath RoundRect(Rectangle rect, int radius)
    {
        var path = new GraphicsPath();
        int d = Math.Max(1, radius * 2);
        if (rect.Width <= d || rect.Height <= d)
        {
            path.AddRectangle(rect);
            return path;
        }
        path.AddArc(rect.X, rect.Y, d, d, 180, 90);
        path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
        path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
        path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    public static Color FreshnessColor(FreshnessStatus status) => status switch
    {
        FreshnessStatus.Live => Theme.Green,
        FreshnessStatus.Recent => Theme.Accent,
        FreshnessStatus.Reconciled => Theme.Cyan,
        FreshnessStatus.Stale => Theme.Orange,
        _ => Theme.TextGray,
    };

    public static Color ConnectionColor(ConnectionStatus status) => status switch
    {
        ConnectionStatus.Connected => Theme.Green,
        ConnectionStatus.NeedsAttention => Theme.Yellow,
        ConnectionStatus.Locked => Theme.TextGray,
        ConnectionStatus.Disconnected => Theme.TextGray,
        ConnectionStatus.Error => Theme.Red,
        _ => Theme.TextGray,
    };

    public static string CostText(double? cost, CostBasis basis, double? allowance = null)
    {
        if (allowance is > 0) return Fmt.Money(allowance, CostBasis.Exact, allowance: true);
        if (basis == CostBasis.Estimated) return Fmt.Money(cost, CostBasis.Estimated);
        if (basis == CostBasis.Exact) return Fmt.Money(cost);
        return "\u2013";
    }
}
