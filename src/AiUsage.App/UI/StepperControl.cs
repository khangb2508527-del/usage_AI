using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace AiUsage.App.UI
{
    /// <summary>
    /// Custom stepper control — label + editable value + ▲▼ buttons bên phải.
    /// Tái sử dụng cho mọi setting. Thêm setting mới = 1 dòng AddStepper().
    /// 
    /// Layout:
    ///   ┌─────────────────────────────────────┐
    ///   │ Label          [  value unit ] [▲]  │
    ///   │                               [▼]  │
    ///   └─────────────────────────────────────┘
    /// </summary>
    public class StepperControl : UserControl
    {
        // ── Colors ────────────────────────────────────────────────
        private static readonly Color BgCard    = Color.FromArgb(22, 30, 48);
        private static readonly Color BgInput   = Color.FromArgb(15, 20, 35);
        private static readonly Color Accent    = Color.FromArgb(78, 204, 163); // #4ECCA3
        private static readonly Color AccentHov = Color.FromArgb(100, 230, 190);
        private static readonly Color TextWhite = Color.FromArgb(230, 235, 240);
        private static readonly Color TextGray  = Color.FromArgb(120, 130, 145);
        private static readonly Color BtnNormal = Color.FromArgb(35, 45, 65);
        private static readonly Color BtnHover  = Color.FromArgb(50, 65, 90);

        // ── Properties ────────────────────────────────────────────
        public string Label { get; set; } = "";
        public string Unit { get; set; } = "";
        public int Value { get; private set; }
        public int Min { get; set; } = 0;
        public int Max { get; set; } = 9999;
        public int Step { get; set; } = 1;

        public event Action<int>? ValueChanged;

        // ── Controls ──────────────────────────────────────────────
        private readonly System.Windows.Forms.Label _label;
        private readonly TextBox _input;
        private readonly System.Windows.Forms.Label _unitLabel;
        private readonly Button _btnUp;
        private readonly Button _btnDown;
        private readonly System.Windows.Forms.Timer _repeatTimer;
        private int _repeatDirection = 0;

        public StepperControl()
        {
            Height = 44;
            BackColor = BgCard;
            DoubleBuffered = true;
            Padding = new Padding(0);
            Margin = new Padding(0, 0, 0, 2);

            // ── Label ─────────────────────────────────────────────
            _label = new System.Windows.Forms.Label
            {
                ForeColor = TextWhite,
                Font = new Font("Segoe UI", 9.5f, FontStyle.Regular),
                AutoSize = false,
                TextAlign = ContentAlignment.MiddleLeft
            };
            Controls.Add(_label);

            // ── Input ─────────────────────────────────────────────
            _input = new TextBox
            {
                BackColor = BgInput,
                ForeColor = TextWhite,
                Font = new Font("Consolas", 10f, FontStyle.Bold),
                BorderStyle = BorderStyle.None,
                TextAlign = HorizontalAlignment.Right
            };
            _input.KeyPress += (s, e) =>
            {
                if (e.KeyChar == (char)Keys.Enter)
                { ApplyInput(); e.Handled = true; }
                else if (!char.IsDigit(e.KeyChar) && e.KeyChar != (char)Keys.Back)
                    e.Handled = true;
            };
            _input.Leave += (s, e) => ApplyInput();
            Controls.Add(_input);

            // ── Unit label ────────────────────────────────────────
            _unitLabel = new System.Windows.Forms.Label
            {
                ForeColor = TextGray,
                Font = new Font("Segoe UI", 8.5f),
                AutoSize = false,
                TextAlign = ContentAlignment.MiddleLeft
            };
            Controls.Add(_unitLabel);

            // ── Up button ─────────────────────────────────────────
            _btnUp = CreateArrowButton("▲");
            _btnUp.Click += (s, e) => Adjust(Step);
            _btnUp.MouseDown += (s, e) => { _repeatDirection = Step; _repeatTimer.Start(); };
            _btnUp.MouseUp += (s, e) => _repeatTimer.Stop();
            _btnUp.MouseLeave += (s, e) => _repeatTimer.Stop();
            Controls.Add(_btnUp);

            // ── Down button ───────────────────────────────────────
            _btnDown = CreateArrowButton("▼");
            _btnDown.Click += (s, e) => Adjust(-Step);
            _btnDown.MouseDown += (s, e) => { _repeatDirection = -Step; _repeatTimer.Start(); };
            _btnDown.MouseUp += (s, e) => _repeatTimer.Stop();
            _btnDown.MouseLeave += (s, e) => _repeatTimer.Stop();
            Controls.Add(_btnDown);

            // ── Auto-repeat timer ─────────────────────────────────
            _repeatTimer = new System.Windows.Forms.Timer { Interval = 120 };
            _repeatTimer.Tick += (s, e) => Adjust(_repeatDirection);

            Resize += (s, e) => LayoutControls();
        }

        private Button CreateArrowButton(string text)
        {
            var btn = new Button
            {
                Text = text,
                FlatStyle = FlatStyle.Flat,
                BackColor = BtnNormal,
                ForeColor = Accent,
                Font = new Font("Segoe UI", 7f, FontStyle.Bold),
                Cursor = Cursors.Hand,
                TabStop = false
            };
            btn.FlatAppearance.BorderSize = 0;
            btn.FlatAppearance.MouseOverBackColor = BtnHover;
            btn.FlatAppearance.MouseDownBackColor = Accent;
            return btn;
        }

        public void SetValue(int val, bool fireEvent = false)
        {
            Value = Math.Clamp(val, Min, Max);
            _input.Text = Value.ToString();
            if (fireEvent) ValueChanged?.Invoke(Value);
        }

        private void Adjust(int delta)
        {
            int newVal = Math.Clamp(Value + delta, Min, Max);
            if (newVal == Value) return;
            Value = newVal;
            _input.Text = Value.ToString();
            ValueChanged?.Invoke(Value);
        }

        private void ApplyInput()
        {
            if (int.TryParse(_input.Text, out int val))
            {
                val = Math.Clamp(val, Min, Max);
                if (val != Value)
                {
                    Value = val;
                    ValueChanged?.Invoke(Value);
                }
            }
            _input.Text = Value.ToString();
        }

        private void LayoutControls()
        {
            int w = Width, h = Height;
            int btnW = 28, btnH = h / 2 - 1;
            int inputW = 70, unitW = Math.Max(40, TextRenderer.MeasureText(Unit, _unitLabel.Font).Width + 6);
            int rightBlock = btnW + inputW + unitW + 8;

            _label.SetBounds(12, 0, w - rightBlock - 16, h);
            _label.Text = Label;

            _input.SetBounds(w - rightBlock, (h - 20) / 2, inputW, 20);

            _unitLabel.SetBounds(w - btnW - unitW - 2, 0, unitW, h);
            _unitLabel.Text = Unit;

            _btnUp.SetBounds(w - btnW - 1, 1, btnW, btnH);
            _btnDown.SetBounds(w - btnW - 1, btnH + 2, btnW, btnH);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using var pen = new Pen(Color.FromArgb(40, 255, 255, 255), 1);
            var rect = new Rectangle(0, 0, Width - 1, Height - 1);
            int r = 6;
            using var path = new GraphicsPath();
            path.AddArc(rect.X, rect.Y, r * 2, r * 2, 180, 90);
            path.AddArc(rect.Right - r * 2, rect.Y, r * 2, r * 2, 270, 90);
            path.AddArc(rect.Right - r * 2, rect.Bottom - r * 2, r * 2, r * 2, 0, 90);
            path.AddArc(rect.X, rect.Bottom - r * 2, r * 2, r * 2, 90, 90);
            path.CloseFigure();
            using var bgBrush = new SolidBrush(BgCard);
            g.FillPath(bgBrush, path);
            g.DrawPath(pen, path);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _repeatTimer?.Dispose();
            base.Dispose(disposing);
        }
    }
}
