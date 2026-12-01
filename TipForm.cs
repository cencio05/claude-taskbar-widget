using System.Drawing;
using static ClaudeTaskbar.Native;

namespace ClaudeTaskbar;

/// <summary>Small Windows 11 style tooltip shown above the taskbar.</summary>
internal sealed class TipForm : Form
{
    string _text = "";
    Font _font;
    float _scale;
    bool _light;
    Padding _pad;

    public TipForm()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;
        DoubleBuffered = true;
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TOPMOST;
            return cp;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int round = 2; // DWMWCP_ROUND
        DwmSetWindowAttribute(Handle, DWMWA_WINDOW_CORNER_PREFERENCE, ref round, 4);
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_MOUSEACTIVATE) { m.Result = MA_NOACTIVATE; return; }
        if (m.Msg == WM_NCHITTEST) { m.Result = HTTRANSPARENT; return; }
        base.WndProc(ref m);
    }

    public void ShowAt(string text, int centerX, int bottomY, bool light, float scale)
    {
        _text = text;
        _light = light;
        if (_font == null || Math.Abs(scale - _scale) > 0.01f)
        {
            _font?.Dispose();
            _font = new Font("Segoe UI", 12f * scale, FontStyle.Regular, GraphicsUnit.Pixel);
            _scale = scale;
        }
        _pad = new Padding((int)(11 * scale), (int)(7 * scale), (int)(11 * scale), (int)(8 * scale));

        if (!IsHandleCreated) CreateHandle();
        int dark = light ? 0 : 1;
        DwmSetWindowAttribute(Handle, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, 4);

        var size = TextRenderer.MeasureText(text, _font, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPrefix);
        int w = size.Width + _pad.Horizontal, h = size.Height + _pad.Vertical;
        var screen = Screen.FromPoint(new Point(centerX, bottomY)).Bounds;
        int x = Math.Clamp(centerX - w / 2, screen.Left + 4, screen.Right - w - 4);
        int y = bottomY - h;

        BackColor = light ? Color.FromArgb(249, 249, 249) : Color.FromArgb(44, 44, 44);
        ForeColor = light ? Color.FromArgb(26, 26, 26) : Color.FromArgb(255, 255, 255);
        SetBounds(x, y, w, h);
        Invalidate();
        if (!Visible) Show();
        SetWindowPos(Handle, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(BackColor);
        if (_font == null) return;
        var r = new Rectangle(_pad.Left, _pad.Top, Width - _pad.Horizontal, Height - _pad.Vertical);
        TextRenderer.DrawText(e.Graphics, _text, _font, r, ForeColor, TextFormatFlags.NoPrefix | TextFormatFlags.Left | TextFormatFlags.Top);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _font?.Dispose();
        base.Dispose(disposing);
    }
}
