using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using AiUsage.Core;

namespace AiUsage.App.UI;

/// <summary>
/// Layered per-pixel overlay renderer derived from SensorOverlay. The schema and row
/// builder are injected, so the same renderer can serve the sensor and AI apps.
/// </summary>
public sealed class OverlayForm : Form
{
    private static readonly StringFormat _clipFormat = new(StringFormatFlags.NoWrap)
    {
        Trimming = StringTrimming.EllipsisCharacter,
    };

    private readonly string _deviceName;
    private OverlaySchema _schema;
    private volatile UsageSnapshot _currentData;
    private List<OverlayRow> _rows = new();
    private Font _mainFont;
    private Font _headerFont;
    private int _lineH = 25;
    private int _padLeft = 12;
    private int _padRight = 14;
    private int _gap = 10;

    private bool _frameLocked;
    private Size _lockedSize = Size.Empty;
    private Point _lockedPos = Point.Empty;
    private float[] _lockedColW = Array.Empty<float>();
    private int _lockedRowCount;
    private float _contentScale = 1;
    private bool _moveMode;
    private Point? _dragStart;
    private Point _dragWindow;

    private GraphicsPath? _cachedPath;
    private LinearGradientBrush? _cachedBgBrush;
    private readonly Dictionary<int, SolidBrush> _brushCache = new();
    private readonly Pen _borderPen = new(Color.FromArgb(80, 255, 255, 255), 1);
    private readonly Pen _sepPen = new(Color.FromArgb(45, 255, 255, 255), 1);
    private Bitmap? _renderBuffer;
    private Size _renderBufferSize = Size.Empty;
    private string _lastFrameSignature = "";
    private int _renderQueued;
    private long _lastRenderTicks;
    private string? _lastEventId;
    private ProviderKind? _flashProvider;
    private long _flashUntilMs;

    private Screen TargetScreen => Screen.AllScreens.FirstOrDefault(s => s.DeviceName == _deviceName)
        ?? Screen.PrimaryScreen ?? Screen.AllScreens[0];

    public OverlayForm(string deviceName, OverlaySchema schema, UsageSnapshot initial)
    {
        _deviceName = deviceName;
        _schema = schema;
        _currentData = initial;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        _mainFont = new Font("Consolas", ConfigManager.Current.Overlay.FontSize, FontStyle.Regular);
        _headerFont = new Font("Consolas", ConfigManager.Current.Overlay.FontSize, FontStyle.Regular);

        Location = TargetScreen.WorkingArea.Location;
        _ = Handle;
        DpiChanged += (_, _) =>
        {
            if (!IsDisposed && IsHandleCreated) BeginInvoke(new Action(ApplySettings));
        };
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= 0x80000 | 0x80 | 0x08000000;
            if (!_moveMode) cp.ExStyle |= 0x20;
            return cp;
        }
    }

    public string DeviceName => _deviceName;

    public void ApplySettings() => UnlockAndApply();

    /// <summary>Swap the column schema (metrics selection changed) and re-fit the frame.</summary>
    public void ApplySchema(OverlaySchema schema)
    {
        _schema = schema;
        _lockedColW = Array.Empty<float>();
        _frameLocked = false;
        _lastFrameSignature = "";
        // RefreshNow() can be swallowed by the MaxRenderFps throttle; a schema change
        // must repaint immediately, otherwise the new column count waits for the tick.
        Interlocked.Exchange(ref _lastRenderTicks, 0);
        RefreshNow();
    }

    public void SetMoveMode(bool enabled)
    {
        _moveMode = enabled;
        Cursor = enabled ? Cursors.SizeAll : Cursors.Default;
        UpdateStyles();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (!_moveMode) return;
        if (e.Button == MouseButtons.Right)
        {
            AppState.Overlay?.SetMoveMode(false);
            return;
        }
        if (e.Button != MouseButtons.Left) return;
        _dragStart = Cursor.Position;
        _dragWindow = Location;
        Capture = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!_dragStart.HasValue) return;
        var area = TargetScreen.WorkingArea;
        var point = Cursor.Position;
        int x = _dragWindow.X + point.X - _dragStart.Value.X;
        int y = _dragWindow.Y + point.Y - _dragStart.Value.Y;
        var bounds = OverlayPlacement.Fit(area, Size, new WindowPosition
        {
            RightOffset = area.Right - Width - x,
            TopOffset = y - area.Top,
        });
        _lockedPos = bounds.Location;
        Location = _lockedPos;
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (!_dragStart.HasValue) return;
        _dragStart = null;
        Capture = false;
        var area = TargetScreen.WorkingArea;
        var cfg = ConfigManager.Current;
        cfg.Overlay.Positions[_deviceName] = new WindowPosition
        {
            RightOffset = Math.Max(0, area.Right - Right),
            TopOffset = Math.Max(0, Top - area.Top),
        };
        ConfigManager.Save();
    }

    private void UnlockAndApply()
    {
        if (IsDisposed || Disposing) return;
        _frameLocked = false;
        _lastFrameSignature = "";
        _cachedPath?.Dispose();
        _cachedPath = null;
        _cachedBgBrush?.Dispose();
        _cachedBgBrush = null;
        _mainFont.Dispose();
        _headerFont.Dispose();
        _mainFont = new Font("Consolas", ConfigManager.Current.Overlay.FontSize, FontStyle.Regular);
        _headerFont = new Font("Consolas", ConfigManager.Current.Overlay.FontSize, FontStyle.Regular);
        Render();
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x0021) { m.Result = new IntPtr(3); return; } // MA_NOACTIVATE
        base.WndProc(ref m);
    }

    public void UpdateData(UsageSnapshot data)
    {
        _currentData = data;
        string? id = data.LastEvent?.Id;
        if (!string.IsNullOrWhiteSpace(id) && id != _lastEventId)
        {
            _lastEventId = id;
            if (ConfigManager.Current.Overlay.FlashOnNew)
            {
                _flashProvider = data.LastEvent?.Provider;
                _flashUntilMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + 900;
            }
        }
        QueueRender();
    }

    public void Tick() => QueueRender();

    public void RefreshNow()
    {
        _lastFrameSignature = "";
        QueueRender();
    }

    private void QueueRender()
    {
        if (IsDisposed || Disposing || !IsHandleCreated) return;
        int maxFps = Math.Max(1, ConfigManager.Current.Overlay.MaxRenderFps);
        long minInterval = 1000 / maxFps;
        long since = Environment.TickCount64 - Interlocked.Read(ref _lastRenderTicks);
        if (since < minInterval) return;
        if (Interlocked.CompareExchange(ref _renderQueued, 1, 0) != 0) return;
        try
        {
            BeginInvoke(new Action(() =>
            {
                try
                {
                    Interlocked.Exchange(ref _lastRenderTicks, Environment.TickCount64);
                    Render();
                }
                catch (ObjectDisposedException) { }
                finally
                {
                    Interlocked.Exchange(ref _renderQueued, 0);
                }
            }));
        }
        catch (ObjectDisposedException)
        {
            Interlocked.Exchange(ref _renderQueued, 0);
        }
        catch (InvalidOperationException)
        {
            Interlocked.Exchange(ref _renderQueued, 0);
        }
    }

    /// <summary>The title row starts with "AI USAGE" and is drawn dim/non-bold.</summary>
    private static bool IsHeaderRow(OverlayRow row) =>
        row.Cells.Count > 0 && row.Cells[0].Text.StartsWith("AI USAGE", StringComparison.Ordinal);

    private Font FontFor(OverlayRow row) => IsHeaderRow(row) ? _headerFont : _mainFont;

    /// <summary>Internal row ids that read poorly to a Vietnamese user.</summary>
    private static string DisplayText(OverlayCell cell) =>
        cell.Text == "BAL" ? "Số dư" : cell.Text;

    private void SetFrameFromRows()
    {
        var cfg = ConfigManager.Current;
        var screen = TargetScreen.WorkingArea;
        using var g = CreateGraphics();
        _lineH = (int)Math.Max(g.MeasureString("Ag", _mainFont).Height,
                               g.MeasureString("Ag", _headerFont).Height) + 6;
        // The schema's default padding is generous; cap it here so the overlay stays
        // compact without changing the shared OverlaySchema contract.
        // 3/3/4 keeps the 3-provider frame at ~519px at font 10 (limit ~520px).
        _padLeft = Math.Min(_schema.PadLeft, 3);
        _padRight = Math.Min(_schema.PadRight, 3);
        _gap = Math.Min(_schema.ColumnGap, 4);

        var colW = new float[_schema.ColumnCount];
        var spanned = new List<(int Start, int Span, float Width)>();
        foreach (var row in _rows)
        {
            var font = FontFor(row);
            int c = 0;
            foreach (var cell in row.Cells)
            {
                int span = Math.Max(1, cell.ColSpan);
                int clamped = Math.Min(span, Math.Max(0, _schema.ColumnCount - c));
                if (!cell.Empty && clamped > 0)
                {
                    float w = g.MeasureString(DisplayText(cell), font).Width;
                    if (clamped == 1)
                    {
                        if (w > colW[c]) colW[c] = w;
                    }
                    else
                    {
                        spanned.Add((c, clamped, w));
                    }
                }
                c += span;
            }
        }
        for (int c = 0; c < _schema.ColumnCount; c++)
        {
            // No header row exists anymore, so the old header refs (MinRefs) would only
            // inflate every column and make the HUD ~950px wide. Size from real content.
            if (colW[c] < _schema.MinColumnWidth) colW[c] = _schema.MinColumnWidth;
        }
        // A cell spanning several columns needs the sum of those columns (plus gaps)
        // to be wide enough, otherwise the frame is too narrow and text is clipped.
        foreach (var cell in spanned)
        {
            float have = _gap * (cell.Span - 1);
            for (int k = 0; k < cell.Span; k++) have += colW[cell.Start + k];
            if (have >= cell.Width) continue;
            // Put the deficit on the last column of the span instead of spreading it over
            // all of them: spreading inflated every provider column and made the HUD ~950px.
            colW[cell.Start + cell.Span - 1] += cell.Width - have;
        }
        _lockedColW = colW;

        int totalW = _padLeft + _padRight + (int)colW.Sum() +
                     _gap * (_schema.ColumnCount - 1);
        int totalH = _rows.Count * _lineH + _schema.RowPadding;
        totalW = Math.Max(totalW, 220);
        totalH = Math.Max(totalH, 24);
        _contentScale = Math.Min(1f, Math.Min((float)screen.Width / totalW, (float)screen.Height / totalH));
        var naturalSize = new Size((int)Math.Ceiling(totalW * _contentScale),
            (int)Math.Ceiling(totalH * _contentScale));
        var position = cfg.Overlay.Positions.TryGetValue(_deviceName, out var saved)
            ? saved
            : new WindowPosition { RightOffset = cfg.Overlay.RightOffset, TopOffset = cfg.Overlay.TopOffset };
        var bounds = OverlayPlacement.Fit(screen, naturalSize, position);
        _lockedSize = bounds.Size;
        _lockedPos = bounds.Location;
        _lockedRowCount = _rows.Count;
        Size = _lockedSize;
        Location = _lockedPos;
        _frameLocked = true;
        _cachedPath?.Dispose();
        _cachedPath = null;
        _cachedBgBrush?.Dispose();
        _cachedBgBrush = null;
    }

    private void Render()
    {
        if (IsDisposed || Disposing || Width <= 0 || Height <= 0) return;
        var frameData = _currentData;
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        _rows = AiOverlayRows.Build(frameData, ConfigManager.Current, now,
            _flashProvider, _flashUntilMs);
        if (_rows.Count != _lockedRowCount) _frameLocked = false;

        if (_frameLocked)
        {
            var sb = new System.Text.StringBuilder(256);
            foreach (var row in _rows)
            {
                foreach (var cell in row.Cells)
                {
                    sb.Append(cell.Empty ? "\0" : cell.Text + "\u0001" +
                              cell.Argb.ToString("X") + "\u0001" + cell.ColSpan + "\u0002");
                }
            }
            string sig = sb.ToString();
            if (sig == _lastFrameSignature)
            {
                if (Size != _lockedSize) Size = _lockedSize;
                if (Location != _lockedPos) Location = _lockedPos;
                SetWindowPos(Handle, HWND_TOPMOST, 0, 0, 0, 0,
                    SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE);
                return;
            }
            _lastFrameSignature = sig;
        }
        else _lastFrameSignature = "";

        if (!_frameLocked) SetFrameFromRows();
        else
        {
            if (Size != _lockedSize) Size = _lockedSize;
            if (Location != _lockedPos) Location = _lockedPos;
        }
        if (Width <= 0 || Height <= 0) return;

        SetWindowPos(Handle, HWND_TOPMOST, 0, 0, 0, 0,
            SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE);

        var bmp = GetRenderBuffer(Width, Height);
        using var gr = Graphics.FromImage(bmp);
        gr.SetClip(new Rectangle(0, 0, Width, Height), CombineMode.Replace);
        gr.SmoothingMode = SmoothingMode.HighQuality;
        gr.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        gr.Clear(Color.Transparent);
        DrawBackground(gr);
        gr.ScaleTransform(_contentScale, _contentScale);
        DrawGrid(gr);

        IntPtr screenDc = GetDC(IntPtr.Zero);
        IntPtr memDc = CreateCompatibleDC(screenDc);
        IntPtr hBmp = bmp.GetHbitmap(Color.FromArgb(0));
        IntPtr old = SelectObject(memDc, hBmp);
        Size sz = new(Width, Height);
        Point pSrc = Point.Empty;
        Point pDst = Location;
        var blend = new BLENDFUNCTION
        {
            BlendOp = AC_SRC_OVER,
            SourceConstantAlpha = 255,
            AlphaFormat = AC_SRC_ALPHA,
        };
        UpdateLayeredWindow(Handle, screenDc, ref pDst, ref sz, memDc, ref pSrc, 0, ref blend, ULW_ALPHA);
        SelectObject(memDc, old);
        DeleteObject(hBmp);
        DeleteDC(memDc);
        ReleaseDC(IntPtr.Zero, screenDc);
    }

    private Bitmap GetRenderBuffer(int w, int h)
    {
        if (_renderBuffer == null || _renderBufferSize.Width < w || _renderBufferSize.Height < h)
        {
            _renderBuffer?.Dispose();
            int bw = Math.Max(w, _renderBufferSize.Width) + 16;
            int bh = Math.Max(h, _renderBufferSize.Height) + 16;
            _renderBuffer = new Bitmap(bw, bh, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            _renderBufferSize = new Size(bw, bh);
        }
        return _renderBuffer;
    }

    private void DrawBackground(Graphics g)
    {
        var cfg = ConfigManager.Current;
        var rect = new Rectangle(0, 0, Width, Height);
        if (_cachedPath == null)
        {
            _cachedPath = new GraphicsPath();
            int r = 10;
            _cachedPath.AddArc(rect.X, rect.Y, r * 2, r * 2, 180, 90);
            _cachedPath.AddArc(rect.Right - r * 2, rect.Y, r * 2, r * 2, 270, 90);
            _cachedPath.AddArc(rect.Right - r * 2, rect.Bottom - r * 2, r * 2, r * 2, 0, 90);
            _cachedPath.AddArc(rect.X, rect.Bottom - r * 2, r * 2, r * 2, 90, 90);
            _cachedPath.CloseFigure();
        }
        if (_cachedBgBrush == null)
            _cachedBgBrush = new LinearGradientBrush(rect,
                Color.FromArgb(cfg.Overlay.Opacity, 10, 15, 25),
                Color.FromArgb(cfg.Overlay.Opacity, 25, 35, 55), 45f);
        g.FillPath(_cachedBgBrush, _cachedPath);
        int bAlpha = Math.Min(80, cfg.Overlay.Opacity * 80 / 255);
        if (bAlpha > 0)
        {
            _borderPen.Color = Color.FromArgb(bAlpha, 255, 255, 255);
            g.DrawPath(_borderPen, _cachedPath);
        }
    }

    private void DrawGrid(Graphics g)
    {
        if (_rows.Count == 0 || _lockedColW.Length == 0) return;
        int n = _schema.ColumnCount;
        float[] colX = new float[n];
        colX[0] = _padLeft;
        for (int c = 1; c < n; c++)
            colX[c] = colX[c - 1] + _lockedColW[c - 1] + _gap;

        int y = _schema.TopPadding;
        int sepAlpha = Math.Min(45, ConfigManager.Current.Overlay.Opacity * 45 / 255);
        foreach (var row in _rows)
        {
            var font = FontFor(row);
            int c = 0;
            foreach (var cell in row.Cells)
            {
                if (c >= n) break;
                int span = Math.Clamp(cell.ColSpan, 1, n - c);
                float cx = colX[c];
                float cw = 0;
                for (int k = 0; k < span; k++) cw += _lockedColW[c + k];
                cw += _gap * (span - 1);
                int midY = y + _lineH / 2 - 1;

                if (cell.Empty)
                {
                    if (sepAlpha > 0)
                    {
                        _sepPen.Color = Color.FromArgb(sepAlpha, 255, 255, 255);
                        g.DrawLine(_sepPen, cx + 2, midY, cx + cw - 2, midY);
                    }
                }
                else
                {
                    int argb = cell.Argb;
                    if (!_brushCache.TryGetValue(argb, out var brush))
                    {
                        brush = new SolidBrush(Color.FromArgb(argb));
                        _brushCache[argb] = brush;
                    }
                    // Clip to the cell and ellipsize: an over-long model row must never
                    // bleed past the frame edge or get hard-cut mid-glyph.
                    g.DrawString(DisplayText(cell), font, brush,
                        new RectangleF(cx, y, Math.Max(1, cw), _lineH), _clipFormat);
                }
                c += span;
            }
            y += _lineH;
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _mainFont.Dispose();
            _headerFont.Dispose();
            _borderPen.Dispose();
            _sepPen.Dispose();
            _cachedPath?.Dispose();
            _cachedBgBrush?.Dispose();
            _renderBuffer?.Dispose();
            foreach (var b in _brushCache.Values) b.Dispose();
        }
        base.Dispose(disposing);
    }

    // ── P/Invoke ─────────────────────────────────────────────────────
    [DllImport("user32.dll")]
    private static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, ref Point pDst,
        ref Size sz, IntPtr hdcSrc, ref Point pSrc, uint key, [In] ref BLENDFUNCTION blend, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y,
        int cx, int cy, uint uFlags);
    private static readonly IntPtr HWND_TOPMOST = new(-1);
    private const uint SWP_NOSIZE = 0x0001, SWP_NOMOVE = 0x0002, SWP_NOACTIVATE = 0x0010;

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct BLENDFUNCTION { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }
    private const byte AC_SRC_OVER = 0x00;
    private const byte AC_SRC_ALPHA = 0x01;
    private const uint ULW_ALPHA = 0x02;
}
