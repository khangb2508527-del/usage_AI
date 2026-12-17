using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace AiUsage.App.UI
{
    /// <summary>
    /// Custom slider control — label + giá trị ở hàng trên, thanh trượt kéo được ở hàng dưới.
    /// Thay thế StepperControl (nhập tay + nút ▲▼) cho các setting không cần gõ số chính xác.
    /// Kéo chuột hoặc click trực tiếp trên track để đổi giá trị, tự snap theo Step.
    /// </summary>
    public class SliderControl : UserControl
    {
        // ── Colors ────────────────────────────────────────────────
        private static readonly Color BgCard    = Color.FromArgb(22, 30, 48);
        private static readonly Color TrackBg   = Color.FromArgb(15, 20, 35);
        private static readonly Color Accent    = Color.FromArgb(78, 204, 163); // #4ECCA3
        private static readonly Color TextWhite = Color.FromArgb(230, 235, 240);
        private static readonly Color TextGray  = Color.FromArgb(120, 130, 145);

        // ── Properties ────────────────────────────────────────────
        public string Label { get; set; } = "";
        public string Unit { get; set; } = "";
        public int Value { get; private set; }
        public int Min { get; set; } = 0;
        public int Max { get; set; } = 100;
        public int Step { get; set; } = 1;

        public event Action<int>? ValueChanged;

        // ── Controls ──────────────────────────────────────────────
        private readonly System.Windows.Forms.Label _label;
        private readonly System.Windows.Forms.Label _valueLabel;
        private bool _dragging = false;

        private const int TrackPadX = 12;
        private const int ThumbR = 7;
        private int TrackY => Height - 16;

        public SliderControl()
        {
            Height = 54;
            BackColor = BgCard;
            DoubleBuffered = true;
            Margin = new Padding(0, 0, 0, 2);
            Cursor = Cursors.Hand;

            // ── Label ─────────────────────────────────────────────
            _label = new System.Windows.Forms.Label
            {
                ForeColor = TextWhite,
                Font = new Font("Segoe UI", 9.5f, FontStyle.Regular),
                AutoSize = false,
                TextAlign = ContentAlignment.MiddleLeft,
                BackColor = Color.Transparent
            };
            Controls.Add(_label);

            // ── Value label ───────────────────────────────────────
            _valueLabel = new System.Windows.Forms.Label
            {
                ForeColor = Accent,
                Font = new Font("Consolas", 9.5f, FontStyle.Bold),
                AutoSize = false,
                TextAlign = ContentAlignment.MiddleRight,
                BackColor = Color.Transparent
            };
            Controls.Add(_valueLabel);

            MouseDown += OnMouseDown;
            MouseMove += OnMouseMove;
            MouseUp   += (s, e) => _dragging = false;
            MouseLeave += (s, e) => _dragging = false;
            Resize += (s, e) => LayoutControls();
        }

        // ── Public API ────────────────────────────────────────────
        public void SetValue(int val, bool fireEvent = false)
        {
            Value = Math.Clamp(val, Min, Max);
            UpdateValueLabel();
            Invalidate();
            if (fireEvent) ValueChanged?.Invoke(Value);
        }

        private void UpdateValueLabel() => _valueLabel.Text = string.IsNullOrEmpty(Unit) ? $"{Value}" : $"{Value} {Unit}";

        private void LayoutControls()
        {
            int w = Width;
            _label.SetBounds(12, 4, w - 100, 20);
            _label.Text = Label;
            _valueLabel.SetBounds(w - 92, 4, 80, 20);
            UpdateValueLabel();
        }

        // ── Mouse interaction ─────────────────────────────────────
        private void OnMouseDown(object? sender, MouseEventArgs e)
        {
            if (e.Y >= TrackY - 10 && e.Y <= TrackY + 10)
            {
                _dragging = true;
                UpdateFromMouse(e.X);
            }
        }

        private void OnMouseMove(object? sender, MouseEventArgs e)
        {
            if (_dragging) UpdateFromMouse(e.X);
        }

        private void UpdateFromMouse(int x)
        {
            int trackW = Math.Max(1, Width - TrackPadX * 2);
            float ratio = Math.Clamp((x - TrackPadX) / (float)trackW, 0f, 1f);
            int span = Max - Min;
            int steps = Step > 0 ? (int)Math.Round(ratio * span / Step) : 0;
            int newVal = Math.Clamp(Min + steps * Step, Min, Max);

            if (newVal != Value)
            {
                Value = newVal;
                UpdateValueLabel();
                ValueChanged?.Invoke(Value);
            }
            Invalidate();
        }

        // ── Paint ─────────────────────────────────────────────────
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            // Card background + border
            var rect = new Rectangle(0, 0, Width - 1, Height - 1);
            using (var path = RoundRect(rect, 6))
            using (var bgBrush = new SolidBrush(BgCard))
            using (var pen = new Pen(Color.FromArgb(40, 255, 255, 255), 1))
            {
                g.FillPath(bgBrush, path);
                g.DrawPath(pen, path);
            }

            int trackW = Math.Max(1, Width - TrackPadX * 2);
            int ty = TrackY;

            // Track background
            var trackRect = new Rectangle(TrackPadX, ty - 2, trackW, 4);
            using (var trackPath = RoundRect(trackRect, 2))
            using (var trackBrush = new SolidBrush(TrackBg))
            {
                g.FillPath(trackBrush, trackPath);
            }

            // Filled portion
            float ratio = Max > Min ? (Value - Min) / (float)(Max - Min) : 0f;
            int fillW = (int)(trackW * ratio);
            if (fillW > 2)
            {
                var fillRect = new Rectangle(TrackPadX, ty - 2, fillW, 4);
                using var fillPath = RoundRect(fillRect, 2);
                using var fillBrush = new SolidBrush(Accent);
                g.FillPath(fillBrush, fillPath);
            }

            // Thumb
            int thumbX = TrackPadX + fillW;
            var thumbRect = new Rectangle(thumbX - ThumbR, ty - ThumbR, ThumbR * 2, ThumbR * 2);
            using (var thumbBrush = new SolidBrush(Color.White))
            using (var thumbPen = new Pen(Accent, 2))
            {
                g.FillEllipse(thumbBrush, thumbRect);
                g.DrawEllipse(thumbPen, thumbRect);
            }
        }

        private static GraphicsPath RoundRect(Rectangle rect, int radius)
        {
            var path = new GraphicsPath();
            int d = radius * 2;
            if (d <= 0 || rect.Width <= d || rect.Height <= d)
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
    }
}
