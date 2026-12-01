using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;
using static ClaudeTaskbar.Native;

namespace ClaudeTaskbar;

internal enum TileKind { Claude, Usage }

internal sealed class Tile
{
    public TileKind Kind;
    public string Id => Kind == TileKind.Claude ? "claude" : "usage";
    public int Width;       // px
    public float X;         // drawn position (animated), px from the strip's left edge
    public float TargetX;   // slot position, px
}

/// <summary>
/// A per-pixel-alpha strip owned by the taskbar (Shell_TrayWnd), placed just left of the
/// notification area. It holds the Claude button and the usage widget, which can be
/// reordered by dragging, like taskbar buttons.
/// </summary>
internal sealed class StripForm : Form
{
    // Layout of the usage tile, in DIP.
    const float UPadL = 9, ULabelW = 7, UGap1 = 4, UBarW = 34, UBarH = 5, UGap2 = 5, UPadR = 9;
    const float ClaudeTileW = 44, TrayGap = 6;

    static readonly Color ClaudeOrange = Color.FromArgb(217, 119, 87);
    static readonly CultureInfo It = CultureInfo.GetCultureInfo("it-IT");

    readonly ClaudeApp _claude;
    readonly UsageService _usage;
    readonly AppSettings _settings;
    readonly DesktopKeeper _keeper;
    readonly Action _exit;

    public IntPtr TaskbarHandle { get; }

    WidgetConfig _config = WidgetConfig.Default;
    /// <summary>Colours and thresholds from config.jsonc (re-applied live when the file changes).</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public WidgetConfig Config
    {
        get => _config;
        set
        {
            _config = value ?? WidgetConfig.Default;
            Render();
            if (_tip.Visible && _tipTile?.Kind == TileKind.Usage) ShowTip();
        }
    }

    readonly List<Tile> _tiles = new();
    float _scale = 1f;
    int _stripW, _stripH, _posX, _posY;
    RECT _lastTb, _lastTray;
    float _textW;

    Tile _hover, _pressed, _drag;
    Point _downPt;
    int _moveKeys;
    const int WM_MOUSEMOVE = 0x0200, MK_LBUTTON = 0x0001;
    bool _dragging;
    float _grab;

    readonly System.Windows.Forms.Timer _tick = new() { Interval = 1000 };
    readonly System.Windows.Forms.Timer _anim = new() { Interval = 15 };
    readonly System.Windows.Forms.Timer _tipTimer = new() { Interval = 500 };
    readonly TipForm _tip = new();
    Tile _tipTile;

    bool _light;
    Color _accent;
    Bitmap _icon;
    int _iconPx;
    Font _fontPct, _fontLbl;
    readonly StringFormat _center = new(StringFormatFlags.NoWrap) { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
    readonly StringFormat _right = new(StringFormatFlags.NoWrap) { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center };

    uint _shellMsg;
    IntPtr _hookFg, _hookMin;
    WinEventDelegate _winEventProc;
    bool _attention;
    bool _hiddenWithTaskbar;
    bool _closing;
    float _indActive = -1, _indShown = -1; // animated state of Claude's indicator line (0..1)

    public StripForm(ClaudeApp claude, UsageService usage, AppSettings settings, DesktopKeeper keeper, Action exit, IntPtr taskbar)
    {
        _claude = claude;
        _usage = usage;
        _settings = settings;
        _keeper = keeper;
        _exit = exit;
        if (_keeper != null) _keeper.Changed += OnKeeperChanged;
        TaskbarHandle = taskbar;

        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;
        Text = "Claude Taskbar";

        BuildTiles();

        _tick.Tick += (_, _) => OnTick();
        _anim.Tick += (_, _) => Animate();
        _tipTimer.Tick += (_, _) => { _tipTimer.Stop(); ShowTip(); };
        _usage.Changed += OnUsageChanged;
        LoadTheme();
    }

    /// <summary>
    /// The Claude button lives here only when the option "Claude next to the widget" is on;
    /// otherwise Claude keeps its normal button in the centre and we show just the usage widget.
    /// </summary>
    void BuildTiles()
    {
        _tiles.Clear();
        foreach (var id in _settings.Order.Concat(new[] { "claude", "usage" }).Distinct())
        {
            if (id == "claude" && _settings.HideNativeClaudeButton) _tiles.Add(new Tile { Kind = TileKind.Claude });
            else if (id == "usage") _tiles.Add(new Tile { Kind = TileKind.Usage });
        }
        _hover = _pressed = _drag = null;
        _dragging = false;
    }

    // ---- Window setup -----------------------------------------------------------------------

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.Style = WS_POPUP;
            cp.ExStyle |= WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TOPMOST;
            cp.Parent = TaskbarHandle; // owner: we always stay above the taskbar and follow its z-order
            return cp;
        }
    }

    protected override bool ShowWithoutActivation => true;

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        EnsureOwner();
        _shellMsg = RegisterWindowMessage("SHELLHOOK");
        RegisterShellHookWindow(Handle);
        _winEventProc = OnWinEvent;
        _hookFg = SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, IntPtr.Zero, _winEventProc, 0, 0, WINEVENT_OUTOFCONTEXT);
        _hookMin = SetWinEventHook(EVENT_SYSTEM_MINIMIZESTART, EVENT_SYSTEM_MINIMIZEEND, IntPtr.Zero, _winEventProc, 0, 0, WINEVENT_OUTOFCONTEXT);
        _claude.Refresh();
        if (_settings.HideNativeClaudeButton) _claude.HideNewTabs();
        Relayout(true);
        _tick.Start();
    }

    protected override void OnHandleDestroyed(EventArgs e)
    {
        _tick.Stop();
        _anim.Stop();
        _tipTimer.Stop();
        DeregisterShellHookWindow(Handle);
        if (_hookFg != IntPtr.Zero) UnhookWinEvent(_hookFg);
        if (_hookMin != IntPtr.Zero) UnhookWinEvent(_hookMin);
        _hookFg = _hookMin = IntPtr.Zero;
        base.OnHandleDestroyed(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _closing = true;
            _usage.Changed -= OnUsageChanged;
            if (_keeper != null) _keeper.Changed -= OnKeeperChanged;
            _tick.Dispose();
            _anim.Dispose();
            _tipTimer.Dispose();
            _tip.Dispose();
            _icon?.Dispose();
            _fontPct?.Dispose();
            _fontLbl?.Dispose();
            _center.Dispose();
            _right.Dispose();
        }
        base.Dispose(disposing);
    }

    protected override void WndProc(ref Message m)
    {
        switch (m.Msg)
        {
            case WM_MOUSEACTIVATE:
                m.Result = MA_NOACTIVATE;
                return;
            case WM_DPICHANGED:
                Relayout(true);
                m.Result = IntPtr.Zero;
                return;
            case WM_DISPLAYCHANGE:
                BeginInvoke(() => Relayout(true));
                break;
            case WM_SETTINGCHANGE:
                if (m.LParam != IntPtr.Zero && Marshal.PtrToStringUni(m.LParam) == "ImmersiveColorSet")
                    BeginInvoke(() => { LoadTheme(); Render(); });
                break;
        }
        if (_shellMsg != 0 && m.Msg == (int)_shellMsg) OnShellHook(m.WParam.ToInt32(), m.LParam);
        if (m.Msg == WM_MOUSEMOVE) _moveKeys = (int)m.WParam.ToInt64(); // button state carried by the message itself
        base.WndProc(ref m);
    }

    // ---- Events from the system -------------------------------------------------------------

    void OnShellHook(int code, IntPtr hwnd)
    {
        const int HSHELL_WINDOWCREATED = 1, HSHELL_WINDOWACTIVATED = 4, HSHELL_REDRAW = 6, HSHELL_WINDOWREPLACED = 13, HSHELL_FLASH = 0x8006;
        int baseCode = code & 0x7FFF;
        if (!_claude.IsClaudeAppWindow(hwnd))
        {
            if (baseCode == HSHELL_WINDOWACTIVATED && _claude.UpdateActive()) Render();
            return;
        }
        if (code == HSHELL_FLASH) _attention = true;
        else if (baseCode == HSHELL_WINDOWACTIVATED) _attention = false;

        _claude.Refresh();
        if (baseCode == HSHELL_WINDOWCREATED) _keeper?.OnClaudeShown();
        if (_settings.HideNativeClaudeButton && baseCode is HSHELL_WINDOWCREATED or HSHELL_WINDOWACTIVATED or HSHELL_REDRAW or HSHELL_WINDOWREPLACED)
            _claude.HideTab(hwnd);
        Render();
    }

    void OnKeeperChanged()
    {
        if (_closing || !IsHandleCreated) return;
        Render();
    }

    void OnWinEvent(IntPtr hook, uint evt, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (_closing || !IsHandleCreated) return;
        bool changed = _claude.UpdateActive();
        if (_claude.IsActive) _attention = false;
        SyncWithTaskbar();
        if (changed) Render();
    }

    void OnUsageChanged()
    {
        if (_closing || !IsHandleCreated) return;
        Render();
        if (_tip.Visible && _tipTile?.Kind == TileKind.Usage) ShowTip();
    }

    /// <summary>
    /// WinForms re-parents tool forms to a hidden "parking" window (also after creation), so make
    /// the taskbar our owner again whenever needed: we then always stay right above it.
    /// </summary>
    void EnsureOwner()
    {
        if (IsHandleCreated && GetWindow(Handle, GW_OWNER) != TaskbarHandle)
            SetWindowLongPtr(Handle, GWLP_HWNDPARENT, TaskbarHandle);
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        EnsureOwner();
    }

    void OnTick()
    {
        if (_closing) return;
        EnsureOwner();
        Relayout();
        SyncWithTaskbar();
        if (_claude.Refresh())
        {
            if (_claude.IsActive) _attention = false;
            Render();
        }
        if (_settings.HideNativeClaudeButton) _claude.HideNewTabs();
        _keeper?.Tick();
        _usage.Tick();
        if (_tip.Visible && _tipTile?.Kind == TileKind.Usage && DateTime.Now.Second % 15 == 0) ShowTip();
    }

    /// <summary>
    /// Mirrors the taskbar instead of guessing about other windows: Explorer drops the taskbar's
    /// "topmost" state while a full-screen app (game, video) is in front, so we hide exactly then,
    /// and come back - explicitly above the taskbar - as soon as it is topmost again. This also
    /// self-heals if anything ever pushed the strip below the taskbar.
    /// </summary>
    void SyncWithTaskbar()
    {
        if (!IsHandleCreated) return;
        bool taskbarOnTop = IsWindowVisible(TaskbarHandle)
                            && (GetWindowLongPtr(TaskbarHandle, GWL_EXSTYLE).ToInt64() & WS_EX_TOPMOST) != 0;
        // The taskbar also loses "topmost" for a moment around screenshots: hide only when a real
        // full-screen window is in front (never for the screen-capture overlay).
        bool hide = !IsWindowVisible(TaskbarHandle) || (!taskbarOnTop && IsFullscreenAppInFront());
        if (hide)
        {
            if (_hiddenWithTaskbar) return;
            _hiddenWithTaskbar = true;
            HideTip();
            ShowWindow(Handle, SW_HIDE);
            return;
        }
        if (_hiddenWithTaskbar || !IsWindowVisible(Handle) || IsBelowTaskbar())
        {
            _hiddenWithTaskbar = false;
            SetWindowPos(Handle, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_SHOWWINDOW);
            Render();
        }
    }

    static readonly HashSet<string> ScreenCaptureApps = new(StringComparer.OrdinalIgnoreCase)
    {
        "SnippingTool.exe", "ScreenClippingHost.exe", "ScreenSketch.exe",
    };

    /// <summary>A visible, uncloaked foreground window covering the taskbar's whole monitor (not a screenshot overlay).</summary>
    bool IsFullscreenAppInFront()
    {
        var fg = GetForegroundWindow();
        if (fg == IntPtr.Zero || fg == Handle || fg == TaskbarHandle || !IsWindowVisible(fg)) return false;
        if (DwmGetWindowAttribute(fg, DWMWA_CLOAKED, out int cloaked, 4) == 0 && cloaked != 0) return false;
        var cls = new StringBuilder(64);
        GetClassName(fg, cls, cls.Capacity);
        if (cls.ToString() is "WorkerW" or "Progman") return false;
        var mon = MonitorFromWindow(fg, MONITOR_DEFAULTTONEAREST);
        if (mon != MonitorFromWindow(TaskbarHandle, MONITOR_DEFAULTTONEAREST)) return false;
        var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfo(mon, ref mi) || !GetWindowRect(fg, out var r)) return false;
        bool coversMonitor = r.Left <= mi.rcMonitor.Left && r.Top <= mi.rcMonitor.Top
                             && r.Right >= mi.rcMonitor.Right && r.Bottom >= mi.rcMonitor.Bottom;
        if (!coversMonitor) return false;
        GetWindowThreadProcessId(fg, out var pid);
        var exe = ClaudeApp.ProcessPath(pid);
        return exe == null || !ScreenCaptureApps.Contains(Path.GetFileName(exe));
    }

    bool IsBelowTaskbar()
    {
        for (var w = GetWindow(Handle, GW_HWNDPREV); w != IntPtr.Zero; w = GetWindow(w, GW_HWNDPREV))
            if (w == TaskbarHandle) return true;
        return false;
    }

    // ---- Theme & layout ---------------------------------------------------------------------

    void LoadTheme()
    {
        using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
            _light = k?.GetValue("SystemUsesLightTheme") is int v && v == 1;

        _accent = _light ? Color.FromArgb(0, 95, 184) : Color.FromArgb(96, 205, 255);
        using var a = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Accent");
        if (a?.GetValue("AccentPalette") is byte[] p && p.Length >= 32)
        {
            int i = _light ? 4 : 1; // dark taskbar uses a light tint of the accent, light taskbar a dark one
            _accent = Color.FromArgb(p[i * 4], p[i * 4 + 1], p[i * 4 + 2]);
        }
    }

    int S(float dip) => (int)Math.Round(dip * _scale);
    float SF(float dip) => dip * _scale;

    void RebuildResources()
    {
        _fontPct?.Dispose();
        _fontLbl?.Dispose();
        FontFamily fam;
        try { fam = new FontFamily("Segoe UI Variable Text"); }
        catch (ArgumentException) { fam = new FontFamily("Segoe UI"); }
        _fontPct = new Font(fam, 11.5f * _scale, FontStyle.Regular, GraphicsUnit.Pixel);
        _fontLbl = new Font(fam, 11f * _scale, FontStyle.Regular, GraphicsUnit.Pixel);
        using (var bmp = new Bitmap(1, 1))
        using (var g = Graphics.FromImage(bmp))
        {
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            _textW = g.MeasureString("100%", _fontPct, PointF.Empty, StringFormat.GenericTypographic).Width + SF(1);
        }

        int px = S(24);
        if (_icon == null || px != _iconPx)
        {
            _icon?.Dispose();
            _icon = _claude.LoadIcon(px);
            _iconPx = px;
        }

        foreach (var t in _tiles)
            t.Width = t.Kind == TileKind.Claude
                ? S(ClaudeTileW)
                : (int)Math.Ceiling(SF(UPadL + ULabelW + UGap1 + UBarW + UGap2) + _textW + SF(UPadR));
    }

    void Relayout(bool force = false)
    {
        if (!IsHandleCreated) return;
        if (!GetWindowRect(TaskbarHandle, out var tb)) return;
        var trayWnd = FindWindowEx(TaskbarHandle, IntPtr.Zero, "TrayNotifyWnd", null);
        RECT tray = default;
        bool hasTray = trayWnd != IntPtr.Zero && GetWindowRect(trayWnd, out tray) && tray.Width > 0;
        if (!force && tb.SameAs(_lastTb) && tray.SameAs(_lastTray)) return;
        _lastTb = tb;
        _lastTray = tray;

        float scale = GetDpiForWindow(TaskbarHandle) / 96f;
        if (scale <= 0) scale = 1;
        if (force || _fontPct == null || Math.Abs(scale - _scale) > 0.001f || _icon == null)
        {
            _scale = scale;
            RebuildResources();
        }

        _stripH = tb.Height;
        _stripW = _tiles.Sum(t => t.Width);
        int right = hasTray ? tray.Left - S(TrayGap) : tb.Right - S(220);
        _posX = right - _stripW;
        _posY = tb.Top;
        LayoutTargets(snap: !_dragging);
        Render();
    }

    void LayoutTargets(bool snap)
    {
        float x = 0;
        foreach (var t in _tiles)
        {
            t.TargetX = x;
            if (snap) t.X = x;
            x += t.Width;
        }
    }

    Tile HitTile(int x) => _tiles.FirstOrDefault(t => x >= t.TargetX && x < t.TargetX + t.Width);

    // ---- Rendering --------------------------------------------------------------------------

    void Render()
    {
        if (_closing || !IsHandleCreated || _stripW <= 0 || _stripH <= 0) return;
        if (!_anim.Enabled && StepIndicator()) _anim.Start(); // state changed: animate the indicator
        using var bmp = RenderBitmap();
        Push(bmp);
    }

    // Preview mode: renders the strip to a bitmap without touching the screen (used by --preview).
    bool _preview, _previewRunning, _previewActive;
    bool ClaudeRunning => _preview ? _previewRunning : _claude.HasWindows;
    bool ClaudeActive => _preview ? _previewActive : _claude.IsActive;

    internal Bitmap PreviewBitmap(float scale, int taskbarHeight, string hoverId, bool running, bool active, string[] order = null)
    {
        _preview = true;
        _previewRunning = running;
        _previewActive = active;
        if (order != null) _tiles.Sort((a, b) => Array.IndexOf(order, a.Id).CompareTo(Array.IndexOf(order, b.Id)));
        _scale = scale;
        RebuildResources();
        _stripH = taskbarHeight;
        _stripW = _tiles.Sum(t => t.Width);
        LayoutTargets(snap: true);
        _hover = _tiles.FirstOrDefault(t => t.Id == hoverId);
        StepIndicator();
        return RenderBitmap();
    }

    Bitmap RenderBitmap()
    {
        var bmp = new Bitmap(_stripW, _stripH, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(Color.FromArgb(1, 0, 0, 0)); // nearly invisible, but keeps the whole strip clickable
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            foreach (var t in _tiles) if (t != _drag) DrawTile(g, t);
            if (_drag != null) DrawTile(g, _drag);
        }
        return bmp;
    }

    void Push(Bitmap bmp)
    {
        IntPtr screen = GetDC(IntPtr.Zero);
        IntPtr mem = CreateCompatibleDC(screen);
        IntPtr hbmp = IntPtr.Zero, old = IntPtr.Zero;
        try
        {
            hbmp = bmp.GetHbitmap(Color.FromArgb(0));
            old = SelectObject(mem, hbmp);
            var size = new SIZE(bmp.Width, bmp.Height);
            var src = new POINT(0, 0);
            var dst = new POINT(_posX, _posY);
            var blend = new BLENDFUNCTION { BlendOp = AC_SRC_OVER, SourceConstantAlpha = 255, AlphaFormat = AC_SRC_ALPHA };
            UpdateLayeredWindow(Handle, screen, ref dst, ref size, mem, ref src, 0, ref blend, ULW_ALPHA);
        }
        finally
        {
            if (old != IntPtr.Zero) SelectObject(mem, old);
            if (hbmp != IntPtr.Zero) DeleteObject(hbmp);
            DeleteDC(mem);
            ReleaseDC(IntPtr.Zero, screen);
        }
    }

    Color Fg(int alpha = 255) => _light ? Color.FromArgb(alpha, 0, 0, 0) : Color.FromArgb(alpha, 255, 255, 255);

    void DrawTile(Graphics g, Tile t)
    {
        var box = new RectangleF(t.X + SF(2), SF(4), t.Width - SF(4), _stripH - SF(8));
        bool hot = t == _hover || t == _drag;
        bool pressed = t == _pressed && !_dragging && t == _hover;
        bool active = t.Kind == TileKind.Claude && ClaudeActive;

        Color? fill = null, border = null;
        if (t.Kind == TileKind.Claude && _attention && !active)
            fill = Color.FromArgb(_light ? 70 : 90, ClaudeOrange);
        else if (pressed)
            fill = _light ? Color.FromArgb(110, 255, 255, 255) : Color.FromArgb(10, 255, 255, 255);
        else if (hot || active)
        {
            fill = _light ? Color.FromArgb(180, 255, 255, 255) : Color.FromArgb(16, 255, 255, 255);
            border = _light ? Color.FromArgb(18, 0, 0, 0) : Color.FromArgb(14, 255, 255, 255);
        }
        if (fill is { } f)
        {
            using var path = Rounded(box, SF(4));
            using var b = new SolidBrush(f);
            g.FillPath(b, path);
            if (border is { } bc)
            {
                using var pen = new Pen(bc, Math.Max(1f, SF(1)));
                g.DrawPath(pen, path);
            }
        }

        if (t.Kind == TileKind.Claude) DrawClaude(g, t, pressed, active);
        else DrawUsage(g, t);
    }

    void DrawClaude(Graphics g, Tile t, bool pressed, bool active)
    {
        float size = SF(24) * (pressed ? 0.88f : 1f);
        float ix = t.X + (t.Width - size) / 2f, iy = (_stripH - size) / 2f;
        if (_icon != null) g.DrawImage(_icon, new RectangleF(ix, iy, size, size));
        else
        {
            using var b = new SolidBrush(ClaudeOrange);
            g.FillEllipse(b, ix, iy, size, size);
        }

        // Indicator line: grows/shrinks and fades between "running" (short, grey) and
        // "active" (long, accent colour) like Windows 11 does, instead of jumping.
        if (_indShown <= 0.01f) return;
        float a = Math.Clamp(_indActive, 0, 1);
        float w = SF(6) + (SF(15) - SF(6)) * a, h = SF(3);
        var r = new RectangleF(t.X + (t.Width - w) / 2f, _stripH - SF(5) - h, w, h);
        var grey = _light ? Color.FromArgb(128, 128, 128) : Color.FromArgb(160, 160, 160);
        var color = Color.FromArgb(
            (int)(255 * Math.Clamp(_indShown, 0, 1)),
            (int)(grey.R + (_accent.R - grey.R) * a),
            (int)(grey.G + (_accent.G - grey.G) * a),
            (int)(grey.B + (_accent.B - grey.B) * a));
        using var path = Rounded(r, h / 2);
        using var brush = new SolidBrush(color);
        g.FillPath(brush, path);
    }

    /// <summary>Moves the indicator's animated state one frame towards the real state. Returns true while moving.</summary>
    bool StepIndicator()
    {
        float targetActive = ClaudeActive ? 1 : 0, targetShown = ClaudeRunning ? 1 : 0;
        if (_indActive < 0 || _preview) { _indActive = targetActive; _indShown = targetShown; return false; }
        static bool Step(ref float v, float target)
        {
            float d = target - v;
            if (Math.Abs(d) < 0.02f) { v = target; return false; }
            v += d * 0.22f; // exponential ease-out, ~250 ms at 60 fps like Windows 11
            return true;
        }
        bool moving = Step(ref _indActive, targetActive);
        moving |= Step(ref _indShown, targetShown);
        return moving;
    }

    void DrawUsage(Graphics g, Tile t)
    {
        var u = _usage.Current;
        bool fresh = _usage.IsFresh;
        float cy = _stripH / 2f, dy = SF(6.5f);
        var now = DateTimeOffset.Now;
        double? s = u?.SessionPct, w = u?.WeekPct;
        if (u?.SessionReset is { } sr && sr < now) s = 0; // window already reset, new data on its way
        if (u?.WeekReset is { } wr && wr < now) w = 0;
        DrawRow(g, t, cy - dy, "s", s, fresh);
        DrawRow(g, t, cy + dy, "w", w, fresh);
    }

    void DrawRow(Graphics g, Tile t, float y, string label, double? pct, bool fresh)
    {
        float x = t.X + SF(UPadL);
        using (var lb = new SolidBrush(Fg(150)))
            g.DrawString(label, _fontLbl, lb, new RectangleF(x - SF(2), y - SF(9), SF(ULabelW) + SF(4), SF(18)), _center);
        x += SF(ULabelW + UGap1);

        float bw = SF(UBarW), bh = SF(UBarH);
        var track = new RectangleF(x, y - bh / 2f, bw, bh);
        using (var path = Rounded(track, bh / 2f))
        using (var tb = new SolidBrush(Config.Track ?? Fg(_light ? 34 : 46)))
            g.FillPath(tb, path);

        if (pct is { } p && p > 0)
        {
            float frac = (float)Math.Clamp(p / 100.0, 0, 1);
            var bar = new RectangleF(x, y - bh / 2f, Math.Max(bh, bw * frac), bh);
            var color = Config.ColorFor(p);
            if (!fresh) color = Color.FromArgb(150, color);
            using var path = Rounded(bar, bh / 2f);
            using var fb = new SolidBrush(color);
            g.FillPath(fb, path);
        }
        x += bw + SF(UGap2);

        string txt = pct is { } v ? $"{Math.Round(Math.Clamp(v, 0, 999)):0}%" : "–";
        using var tbrush = new SolidBrush(Fg(fresh ? 255 : 150));
        g.DrawString(txt, _fontPct, tbrush, new RectangleF(x - SF(4), y - SF(9), _textW + SF(4), SF(18)), _right);
    }

    static GraphicsPath Rounded(RectangleF r, float radius)
    {
        var p = new GraphicsPath();
        float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
        if (d < 0.5f) { p.AddRectangle(r); return p; }
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    // ---- Mouse: hover, click, drag-and-drop ---------------------------------------------------

    protected override void OnMouseDown(MouseEventArgs e)
    {
        HideTip();
        if (e.Button == MouseButtons.Left)
        {
            _pressed = HitTile(e.X);
            _downPt = e.Location;
            Render();
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (_pressed != null && (_moveKeys & MK_LBUTTON) != 0)
        {
            if (!_dragging && _tiles.Count > 1 && Math.Abs(e.X - _downPt.X) >= S(6))
            {
                _dragging = true;
                _drag = _pressed;
                _grab = _downPt.X - _drag.X;
                _anim.Start();
            }
            if (_dragging)
            {
                _drag.X = Math.Clamp(e.X - _grab, 0, _stripW - _drag.Width);
                Reorder();
                Render();
            }
            return;
        }

        var t = HitTile(e.X);
        if (t != _hover)
        {
            _hover = t;
            HideTip();
            if (t != null) _tipTimer.Start();
            Render();
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left)
        {
            var p = _pressed;
            _pressed = null;
            if (_dragging)
            {
                _dragging = false;
                _drag = null;
                LayoutTargets(snap: false);
                _anim.Start();
                _settings.Order = _tiles.Select(x => x.Id).ToList();
                _settings.Save();
            }
            else if (p != null && HitTile(e.X) == p)
            {
                OnTileClick(p);
            }
            _hover = HitTile(e.X);
            Render();
        }
        else if (e.Button == MouseButtons.Right)
        {
            ShowMenu(HitTile(e.X), new Point(_posX + e.X, _posY + e.Y));
        }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_dragging) return;
        _hover = null;
        HideTip();
        Render();
    }

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        base.OnMouseCaptureChanged(e);
        if (_dragging && (MouseButtons & MouseButtons.Left) == 0)
        {
            // Drag ended outside our window (capture lost): settle where we are.
            _dragging = false;
            _drag = null;
            _pressed = null;
            LayoutTargets(snap: false);
            _anim.Start();
            _settings.Order = _tiles.Select(x => x.Id).ToList();
            _settings.Save();
        }
    }

    /// <summary>Puts the dragged tile in the slot closest to where it is now; the others slide.</summary>
    void Reorder()
    {
        var others = _tiles.Where(t => t != _drag).ToList();
        float dragCenter = _drag.X + _drag.Width / 2f;
        int bestIndex = 0;
        float best = float.MaxValue;
        for (int i = 0; i <= others.Count; i++)
        {
            float x = others.Take(i).Sum(o => o.Width);
            float d = Math.Abs(x + _drag.Width / 2f - dragCenter);
            if (d < best) { best = d; bestIndex = i; }
        }
        others.Insert(bestIndex, _drag);
        if (others.SequenceEqual(_tiles)) return;
        _tiles.Clear();
        _tiles.AddRange(others);
        LayoutTargets(snap: false);
    }

    void Animate()
    {
        bool moving = StepIndicator();
        foreach (var t in _tiles)
        {
            if (t == _drag && _dragging) continue;
            float d = t.TargetX - t.X;
            if (Math.Abs(d) < 0.6f) t.X = t.TargetX;
            else { t.X += d * 0.3f; moving = true; }
        }
        Render();
        if (!moving && !_dragging) _anim.Stop();
    }

    void OnTileClick(Tile t)
    {
        if (t.Kind == TileKind.Claude)
        {
            _attention = false;
            if (_keeper?.TryBringHere() != true) _claude.Click(); // parked on another desktop: bring it here
            BeginInvoke(() => { _claude.Refresh(); Render(); });
        }
        else
        {
            _ = _usage.RefreshAsync();
            _hover = t;
            ShowTip();
        }
    }

    // ---- Tooltip ----------------------------------------------------------------------------

    void HideTip()
    {
        _tipTimer.Stop();
        _tipTile = null;
        if (_tip.Visible) _tip.Hide();
    }

    void ShowTip()
    {
        if (_hover == null || _dragging || _hiddenWithTaskbar) return;
        _tipTile = _hover;
        string text = _hover.Kind == TileKind.Claude ? ClaudeTip() : UsageTip();
        int cx = _posX + (int)(_hover.TargetX + _hover.Width / 2f);
        _tip.ShowAt(text, cx, _posY - S(10), _light, _scale);
    }

    string ClaudeTip()
    {
        if (!_claude.HasWindows) return "Claude";
        return _claude.IsActive ? "Claude — clic per ridurre a icona" : "Claude";
    }

    string UsageTip()
    {
        var sb = new StringBuilder();
        var u = _usage.Current;
        if (_usage.State == UsageState.NotLoggedIn && u == null)
        {
            sb.AppendLine("Limiti di utilizzo di Claude non ancora disponibili.");
            sb.Append("Clic destro → «Accedi per leggere i limiti…»");
            return sb.ToString();
        }

        sb.AppendLine("Limiti di utilizzo di Claude");
        sb.AppendLine($"s  Sessione (5 ore): {Pct(u?.SessionPct, u?.SessionReset)}{ResetText(u?.SessionReset)}");
        sb.Append($"w  Settimana: {Pct(u?.WeekPct, u?.WeekReset)}{ResetText(u?.WeekReset)}");

        if (_usage.Busy) sb.Append("\n\nAggiornamento in corso…");
        else if (_usage.State == UsageState.NotLoggedIn) sb.Append("\n\nAccesso del widget mancante: clic destro → «Accedi per leggere i limiti…»");
        else if (_usage.State == UsageState.Error) sb.Append($"\n\n⚠ Ultimo aggiornamento non riuscito: {_usage.LastError}");
        if (u != null && !_usage.Busy)
        {
            var when = u.FetchedAt.LocalDateTime;
            sb.Append($"\n\nDati delle {when.ToString(when.Date == DateTime.Today ? "HH:mm:ss" : "d MMM HH:mm", It)} · clic per aggiornare");
        }
        if (Config.Error != null) sb.Append($"\n\n⚠ config.jsonc non applicato: {Config.Error}");
        return sb.ToString();
    }

    static string Pct(double? p, DateTimeOffset? reset)
    {
        if (p == null) return "–";
        if (reset is { } r && r < DateTimeOffset.Now) return "0%";
        return $"{Math.Round(p.Value):0}%";
    }

    static string ResetText(DateTimeOffset? reset)
    {
        if (reset is not { } r) return "";
        var local = r.ToLocalTime();
        var span = local - DateTimeOffset.Now;
        if (span <= TimeSpan.Zero) return " (appena azzerato)";
        string rel = span.TotalHours >= 24 ? $"{(int)span.TotalDays} g {span.Hours} h"
                   : span.TotalMinutes >= 60 ? $"{(int)span.TotalHours} h {span.Minutes} min"
                   : $"{Math.Max(1, (int)Math.Ceiling(span.TotalMinutes))} min";
        string abs = local.Date == DateTime.Today ? local.ToString("HH:mm", It)
                   : local.Date == DateTime.Today.AddDays(1) ? "domani " + local.ToString("HH:mm", It)
                   : local.ToString("ddd d MMM, HH:mm", It);
        return $"\n     si azzera tra {rel} ({abs})";
    }

    // ---- Context menu -----------------------------------------------------------------------

    void ShowMenu(Tile t, Point screenPt)
    {
        HideTip();
        var menu = new ToolMenu { ShowImageMargin = false };

        var open = new ToolStripMenuItem("Apri Claude", null, (_, _) =>
        {
            if (_keeper?.TryBringHere() != true) _claude.Open();
        });
        if (t?.Kind == TileKind.Claude) open.Font = new Font(open.Font, FontStyle.Bold);
        menu.Items.Add(open);
        menu.Items.Add("Aggiorna i limiti ora", null, (_, _) => _ = _usage.RefreshAsync());
        menu.Items.Add("Apri la pagina «Utilizzo» su claude.ai", null, (_, _) =>
            Process.Start(new ProcessStartInfo("https://claude.ai/settings/usage") { UseShellExecute = true }));
        menu.Items.Add(new ToolStripSeparator());

        if (UsageService.HasOwnLogin)
        {
            menu.Items.Add("Ripeti l'accesso per i limiti…", null, (_, _) => StartLogin());
            menu.Items.Add("Disconnetti il widget dall'account", null, async (_, _) =>
            {
                await Task.Run(UsageService.Logout);
                await _usage.RefreshAsync();
            });
        }
        else
        {
            menu.Items.Add("Accedi per leggere i limiti…", null, (_, _) => StartLogin());
        }

        // The label says what the click will do, depending on where Claude is now.
        var moveClaude = new ToolStripMenuItem(_settings.HideNativeClaudeButton
            ? "Riporta Claude al centro della barra"
            : "Sposta Claude qui, accanto al widget")
        {
            ToolTipText = _settings.HideNativeClaudeButton
                ? "Claude torna un normale pulsante della barra, gestito da Windows."
                : "Claude sparisce dal centro della barra; il widget lo tiene sul suo desktop virtuale\n(clicca il pulsante su un altro desktop per spostarlo lì).",
        };
        moveClaude.Click += (_, _) =>
        {
            _settings.HideNativeClaudeButton = !_settings.HideNativeClaudeButton;
            _settings.Save();
            if (_settings.HideNativeClaudeButton)
            {
                _claude.Refresh();
                _claude.HideNewTabs();
                _keeper?.Tick();
            }
            else
            {
                _keeper?.ReleaseAll();
                _claude.RestoreTabs();
            }
            BuildTiles();
            Relayout(true);
        };
        menu.Items.Add(moveClaude);

        var autostart = new ToolStripMenuItem("Avvia con Windows") { Checked = Autostart.IsEnabled };
        autostart.Click += (_, _) =>
        {
            try { Autostart.Set(!Autostart.IsEnabled); }
            catch (Exception ex) { Log.Write("autostart toggle failed: " + ex.Message); }
        };
        menu.Items.Add(autostart);

        menu.Items.Add("Modifica colori e aggiornamento (config.jsonc)…", null, (_, _) => OpenConfig());

        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Chiudi il widget", null, (_, _) => BeginInvoke(_exit));

        menu.Closed += (_, _) => BeginInvoke(() => { menu.Dispose(); _pressed = null; Render(); });
        menu.Show(screenPt, ToolStripDropDownDirection.AboveLeft);
        SetForegroundWindow(menu.Handle); // so that clicking elsewhere closes the menu
    }

    /// <summary>
    /// A context menu that never gets its own taskbar button: WinForms creates dropdowns as
    /// unowned popups, which Windows shows on the taskbar once they are activated.
    /// </summary>
    sealed class ToolMenu : ContextMenuStrip
    {
        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= WS_EX_TOOLWINDOW;
                return cp;
            }
        }
    }

    void OpenConfig()
    {
        var path = Config.FilePath;
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
        {
            MessageBox.Show("Non trovo il file config.jsonc. Riesegui install.ps1 dalla cartella del progetto per ricrearlo.",
                "Widget Claude", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        Process.Start(new ProcessStartInfo("notepad.exe", $"\"{path}\"") { UseShellExecute = true });
    }

    void StartLogin()
    {
        if (!UsageService.StartLogin())
            MessageBox.Show("Non trovo Claude Code (claude.exe) su questo PC: serve per l'accesso che legge i limiti.",
                "Widget Claude", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }
}
