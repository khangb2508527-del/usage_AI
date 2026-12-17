using System.Runtime.InteropServices;
using AiUsage.Core;
using Microsoft.Win32;

namespace AiUsage.App.UI;

/// <summary>One unchanged overlay renderer per selected monitor, one shared timer and hotkey.</summary>
public sealed class OverlayManager : IDisposable
{
    private readonly Control _dispatcher = new();
    private readonly Dictionary<string, OverlayForm> _forms = new(StringComparer.OrdinalIgnoreCase);
    private volatile OverlayForm[] _snapshot = Array.Empty<OverlayForm>();
    private volatile UsageSnapshot _lastData;
    private volatile bool _disposed;
    private int _reconcileQueued;
    private HotkeyWindow? _hotkey;
    private readonly System.Windows.Forms.Timer _tickTimer;
    private bool _sessionLocked;
    private string _registeredHotkey = "";
    public bool Visible { get; private set; }
    public bool MoveMode { get; private set; }
    public bool HotkeyRegistered => _hotkey?.Registered == true;
    public string? HotkeyError => _hotkey?.Error;
    public bool IsDisposed => _disposed;

    public OverlayManager(UsageSnapshot initial)
    {
        _lastData = initial;
        _ = _dispatcher.Handle;
        Visible = ConfigManager.Current.Overlay.Enabled;
        _tickTimer = new System.Windows.Forms.Timer
        {
            Interval = Math.Clamp(ConfigManager.Current.Overlay.RefreshMs, 250, 5000),
        };
        _tickTimer.Tick += (_, _) =>
        {
            if (!Visible || _sessionLocked || _disposed) return;
            foreach (var form in _snapshot) form.Tick();
        };
        _tickTimer.Start();
        UpdateHotkey();
        ConfigManager.OnConfigChanged += QueueReconcile;
        SystemEvents.DisplaySettingsChanged += OnDisplaysChanged;
        SystemEvents.UserPreferenceChanged += OnWorkAreaChanged;
        SystemEvents.SessionSwitch += OnSessionSwitch;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        Reconcile();
    }

    public static Screen[] OrderedScreens() => Screen.AllScreens
        .OrderBy(s => s.DeviceName, StringComparer.OrdinalIgnoreCase).ToArray();

    internal static string[] SelectDevices(string mode, IEnumerable<string> selected,
        (string Device, bool Primary)[] available)
    {
        if (mode == "all") return available.Select(s => s.Device).ToArray();
        var chosen = new HashSet<string>(selected, StringComparer.OrdinalIgnoreCase);
        if (mode == "selected")
        {
            var found = available.Where(s => chosen.Contains(s.Device)).Select(s => s.Device).ToArray();
            if (found.Length > 0) return found;
        }
        return available.OrderByDescending(s => s.Primary).Take(1).Select(s => s.Device).ToArray();
    }

    private void OnDisplaysChanged(object? sender, EventArgs e) => QueueReconcile();
    private void OnWorkAreaChanged(object? sender, UserPreferenceChangedEventArgs e) => QueueReconcile();

    private void OnSessionSwitch(object? sender, SessionSwitchEventArgs e)
    {
        _sessionLocked = e.Reason is SessionSwitchReason.SessionLock or SessionSwitchReason.SessionLogoff;
        if (!_sessionLocked && Visible)
            foreach (var form in _snapshot) form.RefreshNow();
    }

    private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode != PowerModes.Resume) return;
        foreach (var form in _snapshot) form.RefreshNow();
        QueueReconcile();
    }

    private void QueueReconcile()
    {
        if (_disposed || Interlocked.Exchange(ref _reconcileQueued, 1) != 0) return;
        try
        {
            _dispatcher.BeginInvoke(new Action(() =>
            {
                Interlocked.Exchange(ref _reconcileQueued, 0);
                if (!_disposed) Reconcile();
            }));
        }
        catch (InvalidOperationException)
        {
            Interlocked.Exchange(ref _reconcileQueued, 0);
        }
    }

    private void Reconcile()
    {
        _tickTimer.Interval = Math.Clamp(ConfigManager.Current.Overlay.RefreshMs, 250, 5000);
        // A config.json edited elsewhere (or a Settings toggle) must win over the
        // in-memory Visible flag; Show()/Hide() are not the only writers.
        if (ConfigManager.Current.Overlay.Enabled != Visible)
            Visible = ConfigManager.Current.Overlay.Enabled;
        var screens = OrderedScreens();
        var options = ConfigManager.Current.Overlay;
        var devices = SelectDevices(options.Mode, options.SelectedDevices,
            screens.Select(s => (s.DeviceName, s.Primary)).ToArray());
        foreach (string device in _forms.Keys.Except(devices, StringComparer.OrdinalIgnoreCase).ToArray())
        {
            var form = _forms[device];
            _forms.Remove(device);
            form.Dispose();
        }
        foreach (string device in devices)
        {
            if (!_forms.TryGetValue(device, out var form))
            {
                form = new OverlayForm(device, OverlaySchema.For(ConfigManager.Current.Overlay.Metrics), _lastData);
                form.SetMoveMode(MoveMode);
                _forms.Add(device, form);
            }
            form.ApplySettings();
            if (Visible) form.Show(); else form.Hide();
            form.UpdateData(_lastData);
        }
        _snapshot = _forms.Values.ToArray();
        UpdateHotkey();
    }

    private void UpdateHotkey()
    {
        string desired = ConfigManager.Current.Overlay.Hotkey;
        if (_hotkey != null && _registeredHotkey == desired) return;
        _hotkey?.Dispose();
        _hotkey = new HotkeyWindow(desired, Toggle);
        _registeredHotkey = desired;
        if (!_hotkey.Registered)
            Log.Warn("Hotkey đăng ký thất bại: " + desired + " — " + _hotkey.Error);
    }

    private void Toggle()
    {
        if (Visible) Hide(); else Show();
        ConfigManager.Current.Overlay.Enabled = Visible;
        ConfigManager.SaveDeferred();
    }

    public void UpdateData(UsageSnapshot data)
    {
        _lastData = data;
        if (_disposed) return;
        foreach (var form in _snapshot) form.UpdateData(data);
    }

    /// <summary>Re-apply the current metrics schema to every open overlay.</summary>
    public void ApplySchema()
    {
        if (_disposed) return;
        var schema = OverlaySchema.For(ConfigManager.Current.Overlay.Metrics);
        foreach (var form in _snapshot) form.ApplySchema(schema);
    }

    /// <summary>
    /// Bật/tắt ngay các thiết lập hiển thị (opacity, font, offset, nhịp vẽ) sau khi
    /// SaveDeferred: debounce chỉ ghi file và không phát OnConfigChanged.
    /// </summary>
    public void ApplySettings()
    {
        if (_disposed) return;
        _tickTimer.Interval = Math.Clamp(ConfigManager.Current.Overlay.RefreshMs, 250, 5000);
        foreach (var form in _snapshot) form.ApplySettings();
    }

    public void Show()
    {
        Visible = true;
        foreach (var form in _snapshot) form.Show();
        foreach (var form in _snapshot) form.RefreshNow();
    }

    public void Hide()
    {
        Visible = false;
        foreach (var form in _snapshot) form.Hide();
    }

    public void SetMoveMode(bool enabled)
    {
        MoveMode = enabled;
        foreach (var form in _snapshot) form.SetMoveMode(enabled);
    }

    public static void IdentifyScreens()
    {
        foreach (var screen in OrderedScreens())
        {
            var form = new Form
            {
                FormBorderStyle = FormBorderStyle.None,
                TopMost = true,
                ShowInTaskbar = false,
                StartPosition = FormStartPosition.Manual,
                BackColor = Color.FromArgb(22, 30, 48),
                Size = new Size(220, 120),
            };
            form.Location = new Point(screen.WorkingArea.Left + (screen.WorkingArea.Width - form.Width) / 2,
                screen.WorkingArea.Top + (screen.WorkingArea.Height - form.Height) / 2);
            form.Controls.Add(new Label
            {
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleCenter,
                ForeColor = Color.Aquamarine,
                Font = new Font("Segoe UI", 32, FontStyle.Bold),
                Text = System.Text.RegularExpressions.Regex.Match(screen.DeviceName, @"\d+$").Value,
            });
            var timer = new System.Windows.Forms.Timer { Interval = 2000 };
            timer.Tick += (_, _) => form.Close();
            form.FormClosed += (_, _) => { timer.Stop(); timer.Dispose(); form.Dispose(); };
            form.Show();
            timer.Start();
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        ConfigManager.OnConfigChanged -= QueueReconcile;
        SystemEvents.DisplaySettingsChanged -= OnDisplaysChanged;
        SystemEvents.UserPreferenceChanged -= OnWorkAreaChanged;
        SystemEvents.SessionSwitch -= OnSessionSwitch;
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        _tickTimer.Stop();
        _tickTimer.Dispose();
        _hotkey?.Dispose();
        foreach (var form in _snapshot) if (!form.IsDisposed) form.Dispose();
        _snapshot = Array.Empty<OverlayForm>();
        _dispatcher.Dispose();
    }

    private sealed class HotkeyWindow : NativeWindow, IDisposable
    {
        private readonly Action _toggle;
        private const int Id = 0xA11;
        [DllImport("user32.dll")]
        private static extern bool RegisterHotKey(IntPtr handle, int id, uint modifiers, uint key);
        [DllImport("user32.dll")]
        private static extern bool UnregisterHotKey(IntPtr handle, int id);

        public bool Registered { get; }
        public string? Error { get; }

        public HotkeyWindow(string hotkey, Action toggle)
        {
            _toggle = toggle;
            CreateHandle(new CreateParams { Parent = new IntPtr(-3) });
            if (!TryParse(hotkey, out uint modifiers, out uint key, out string? error))
            {
                Registered = false;
                Error = error;
                return;
            }
            Registered = RegisterHotKey(Handle, Id, modifiers | 0x4000, key);
            Error = Registered ? null : "Đã có ứng dụng khác giữ " + hotkey + ".";
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x0312 && m.WParam.ToInt32() == Id) _toggle();
            base.WndProc(ref m);
        }

        public void Dispose()
        {
            if (Handle != IntPtr.Zero)
            {
                UnregisterHotKey(Handle, Id);
                DestroyHandle();
            }
        }

        private static bool TryParse(string text, out uint modifiers, out uint key, out string? error)
        {
            modifiers = 0;
            key = 0;
            error = null;
            string[] parts = (text ?? "").Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length < 2) { error = "Hotkey phải có modifier, ví dụ Ctrl+Shift+A."; return false; }
            foreach (string part in parts[..^1])
            {
                switch (part.ToLowerInvariant())
                {
                    case "ctrl" or "control": modifiers |= 0x2; break;
                    case "shift": modifiers |= 0x4; break;
                    case "alt": modifiers |= 0x1; break;
                    case "win" or "windows": modifiers |= 0x8; break;
                    default: error = "Modifier không hợp lệ: " + part; return false;
                }
            }
            string keyName = parts[^1].Trim();
            if (keyName.Length == 1 && char.IsLetterOrDigit(keyName[0]))
                key = char.ToUpperInvariant(keyName[0]);
            else if (!Enum.TryParse(keyName, true, out Keys parsed))
            {
                error = "Phím không hợp lệ: " + keyName;
                return false;
            }
            else key = (uint)parsed;
            return key != 0;
        }
    }
}
