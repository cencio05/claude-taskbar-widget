using static ClaudeTaskbar.Native;

namespace ClaudeTaskbar;

internal static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        if (args.Length >= 3 && args[0] == "--preview") { Preview(args[1], args[2], args.Length > 3 ? int.Parse(args[3]) : 0); return; }
        if (args.Length >= 1 && args[0] == "--exit")
        {
            // Asks a running instance to close cleanly (it restores Claude's own taskbar button).
            if (EventWaitHandle.TryOpenExisting(WidgetContext.ExitEventName, out var ev)) using (ev) ev.Set();
            return;
        }
        if (args.Length >= 2 && args[0] == "--autostart")
        {
            // Used by install.ps1: --autostart on|off (exit code 1 on failure, details in widget.log).
            try { Autostart.Set(args[1] != "off"); }
            catch (Exception ex) { Log.Write("autostart setup failed: " + ex.Message); Environment.ExitCode = 1; }
            return;
        }

        using var mutex = new Mutex(true, @"Local\ClaudeTaskbarStrip", out bool first);
        if (!first) return;
        ConfigPath = ResolveConfigPath(args);

        ApplicationConfiguration.Initialize();
        Application.SetColorMode(SystemColorMode.System);
        Application.ThreadException += (_, e) => Log.Write("UI exception: " + e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Write("fatal: " + e.ExceptionObject);
        Application.Run(new WidgetContext());
    }

    public static string ConfigPath { get; private set; }

    /// <summary>
    /// config.jsonc lives in the project folder so it is easy to find and edit: install.ps1 writes
    /// its location into config-path.txt next to the installed exe. A copy next to the exe is the
    /// fallback if the project folder is moved or deleted.
    /// </summary>
    static string ResolveConfigPath(string[] args)
    {
        int i = Array.IndexOf(args, "--config");
        if (i >= 0 && i + 1 < args.Length) return Path.GetFullPath(args[i + 1]);
        var dir = AppContext.BaseDirectory;
        try
        {
            var pointer = Path.Combine(dir, "config-path.txt");
            if (File.Exists(pointer))
            {
                var p = File.ReadAllText(pointer).Trim();
                if (File.Exists(p)) return p;
            }
        }
        catch (Exception ex) { Log.Write("config-path.txt unreadable: " + ex.Message); }
        return Path.Combine(dir, "config.jsonc");
    }

    /// <summary>
    /// Renders a few states of the strip onto a taskbar screenshot (background.png), without
    /// showing anything on screen: --preview out.png background.png stripLeftX
    /// </summary>
    static void Preview(string outPath, string bgPath, int stripX)
    {
        ApplicationConfiguration.Initialize();
        using var bg = new System.Drawing.Bitmap(bgPath);
        var now = DateTimeOffset.Now;
        var cases = new (string label, double s, double w, string hover, bool running, bool active, string[] order)[]
        {
            ("normale", 37, 62, null, true, false, new[] { "claude", "usage" }),
            ("hover widget, Claude attivo", 74, 91, "usage", true, true, new[] { "claude", "usage" }),
            ("ordine invertito, hover Claude", 5, 100, "claude", false, false, new[] { "usage", "claude" }),
        };
        int scale = 2;
        using var output = new System.Drawing.Bitmap(bg.Width * scale, bg.Height * scale * cases.Length);
        using var og = System.Drawing.Graphics.FromImage(output);
        og.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.NearestNeighbor;
        og.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.Half;
        for (int i = 0; i < cases.Length; i++)
        {
            var c = cases[i];
            var usage = new UsageService();
            usage.SetPreview(new UsageSnapshot
            {
                SessionPct = c.s, SessionReset = now.AddHours(2.3),
                WeekPct = c.w, WeekReset = now.AddDays(3.2), FetchedAt = now,
            });
            using var form = new StripForm(new ClaudeApp(), usage, new AppSettings { HideNativeClaudeButton = true }, null, () => { }, IntPtr.Zero);
            using var strip = form.PreviewBitmap(1.25f, bg.Height, c.hover, c.running, c.active, c.order);
            using var frame = new System.Drawing.Bitmap(bg);
            using (var g = System.Drawing.Graphics.FromImage(frame)) g.DrawImageUnscaled(strip, stripX, 0);
            og.DrawImage(frame, new System.Drawing.Rectangle(0, i * bg.Height * scale, bg.Width * scale, bg.Height * scale));
        }
        output.Save(outPath, System.Drawing.Imaging.ImageFormat.Png);
    }
}

/// <summary>Owns the services and (re)creates the strip whenever Explorer's taskbar is (re)created.</summary>
internal sealed class WidgetContext : ApplicationContext
{
    readonly AppSettings _settings = AppSettings.Load();
    readonly ClaudeApp _claude = new();
    readonly UsageService _usage = new();
    readonly System.Windows.Forms.Timer _guard = new() { Interval = 2000 };
    readonly EventWaitHandle _exitEvent = new(false, EventResetMode.AutoReset, ExitEventName);
    readonly DesktopKeeper _keeper;
    StripForm _strip;
    bool _exiting;
    WidgetConfig _config = WidgetConfig.Default;
    DateTime _configStamp = DateTime.MinValue;

    public const string ExitEventName = @"Local\ClaudeTaskbarStrip.Exit";

    public WidgetContext()
    {
        _keeper = new DesktopKeeper(_claude, _settings);
        _usage.LoadCache();
        CheckConfig();
        CreateStrip();
        _keeper.Start();
        _guard.Tick += (_, _) => Guard();
        _guard.Start();
        ThreadPool.RegisterWaitForSingleObject(_exitEvent, (_, _) => _strip?.BeginInvoke(Exit), null, Timeout.Infinite, true);
        Log.Write("started");
    }

    /// <summary>Re-reads config.jsonc whenever it is saved (checked every 2 seconds).</summary>
    void CheckConfig()
    {
        var path = Program.ConfigPath;
        DateTime stamp;
        try { stamp = path != null && File.Exists(path) ? File.GetLastWriteTimeUtc(path) : DateTime.MinValue; }
        catch { return; }
        if (stamp == _configStamp) return;
        _configStamp = stamp;
        _config = WidgetConfig.Load(path, _config);
        _usage.ApplyTimings(TimeSpan.FromSeconds(_config.RefreshSeconds), TimeSpan.FromMinutes(_config.MaxRetryMinutes));
        if (_strip != null && !_strip.IsDisposed) _strip.Config = _config;
        Log.Write($"config loaded from {path}: refresh {_config.RefreshSeconds}s" + (_config.Error != null ? " (with error)" : ""));
    }

    void Guard()
    {
        CheckConfig();
        var tb = FindWindow("Shell_TrayWnd", null);
        if (_strip != null && !_strip.IsDisposed && _strip.IsHandleCreated && tb == _strip.TaskbarHandle) return;
        if (tb == IntPtr.Zero) return; // Explorer is restarting: wait
        Log.Write("taskbar changed: recreating strip");
        try { _strip?.Dispose(); } catch { }
        _strip = null;
        _claude.ResetAfterExplorerRestart();
        CreateStrip();
    }

    void CreateStrip()
    {
        var tb = FindWindow("Shell_TrayWnd", null);
        if (tb == IntPtr.Zero) return;
        _strip = new StripForm(_claude, _usage, _settings, _keeper, Exit, tb) { Config = _config };
        _strip.Show();
    }

    void Exit()
    {
        if (_exiting) return;
        _exiting = true;
        _guard.Stop();
        try { _keeper.ReleaseAll(); _keeper.Dispose(); } catch { } // show Claude again before giving it back to Windows
        try { _claude.RestoreTabs(); } catch { }
        try { _strip?.Dispose(); } catch { }
        Log.Write("exit");
        ExitThread();
    }
}
