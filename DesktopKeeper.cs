using Microsoft.Win32;
using static ClaudeTaskbar.Native;

namespace ClaudeTaskbar;

internal static class VirtualDesktops
{
    public const string KeyPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\VirtualDesktops";

    /// <summary>The desktop the user is on (Explorer updates this ~20 ms after a switch), or Empty if unknown.</summary>
    public static Guid Current()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(KeyPath);
            return k?.GetValue("CurrentVirtualDesktop") is byte[] b && b.Length == 16 ? new Guid(b) : Guid.Empty;
        }
        catch { return Guid.Empty; }
    }

    public static List<Guid> All()
    {
        var list = new List<Guid>();
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(KeyPath);
            if (k?.GetValue("VirtualDesktopIDs") is byte[] b)
                for (int i = 0; i + 16 <= b.Length; i += 16) list.Add(new Guid(b.AsSpan(i, 16)));
        }
        catch { }
        return list;
    }

    /// <summary>The desktop a window belongs to; Empty for windows Windows doesn't track (e.g. removed from the taskbar).</summary>
    public static Guid OfWindow(IntPtr hwnd)
    {
        try
        {
            var m = (IVirtualDesktopManager)new VirtualDesktopManagerCoClass();
            return m.GetWindowDesktopId(hwnd, out var id) == 0 ? id : Guid.Empty;
        }
        catch { return Guid.Empty; }
    }
}

/// <summary>
/// Removing Claude's button from the taskbar makes Windows stop tracking its window on a virtual
/// desktop (it then shows on all of them). This class emulates the missing behaviour: it remembers
/// Claude's "home" desktop, hides ("parks") Claude's window when you switch to another desktop and
/// shows it again when you come back. Opening Claude on another desktop moves it there.
/// </summary>
internal sealed class DesktopKeeper : IDisposable
{
    readonly ClaudeApp _claude;
    readonly AppSettings _settings;
    readonly SynchronizationContext _ui;
    readonly HashSet<IntPtr> _parked = new();
    readonly ManualResetEvent _stop = new(false);
    readonly System.Windows.Forms.Timer _focusTimer = new() { Interval = 350 };
    Thread _watcher;
    Guid _lastCurrent;
    DateTime _lastSelfChange = DateTime.MinValue;
    bool _restoreFocus;
    IntPtr _focusTarget;

    public event Action Changed;

    public DesktopKeeper(ClaudeApp claude, AppSettings settings)
    {
        _claude = claude;
        _settings = settings;
        if (SynchronizationContext.Current == null)
            SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
        _ui = SynchronizationContext.Current;

        // Windows we parked before a crash or restart are still hidden: take them back.
        foreach (var h in _settings.ParkedWindows ?? new List<long>())
        {
            var w = (IntPtr)h;
            if (IsWindow(w) && !IsWindowVisible(w) && _claude.IsClaudeTopLevel(w)) _parked.Add(w);
        }

        _claude.TabHiding += hwnd =>
        {
            // Last chance to learn where Windows had put the window before it stops tracking it.
            var id = VirtualDesktops.OfWindow(hwnd);
            if (id != Guid.Empty) Home = id;
        };

        _focusTimer.Tick += (_, _) =>
        {
            _focusTimer.Stop();
            if (_focusTarget != IntPtr.Zero && IsWindowVisible(_focusTarget) && VirtualDesktops.Current() == Home)
                ClaudeApp.BringToFront(_focusTarget);
            _focusTarget = IntPtr.Zero;
        };
    }

    bool Active => _settings.HideNativeClaudeButton;

    Guid Home
    {
        get => Guid.TryParse(_settings.ClaudeDesktopId, out var g) ? g : Guid.Empty;
        set
        {
            if (value == Home) return;
            _settings.ClaudeDesktopId = value == Guid.Empty ? null : value.ToString();
            _settings.Save();
        }
    }

    public void Start()
    {
        _lastCurrent = Guid.Empty;
        if (!Active) ReleaseAll(); // windows left hidden by an earlier run while the option was on
        Tick();
        _watcher = new Thread(Watch) { IsBackground = true, Name = "virtual-desktop-watch" };
        _watcher.Start();
    }

    /// <summary>Background thread: wakes up as soon as Explorer writes the current desktop.</summary>
    void Watch()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(VirtualDesktops.KeyPath);
            if (key == null) return;
            using var changed = new AutoResetEvent(false);
            while (true)
            {
                if (NativeRegistry.RegNotifyChangeKeyValue(key.Handle, false, NativeRegistry.REG_NOTIFY_CHANGE_LAST_SET,
                        changed.SafeWaitHandle, true) != 0) return;
                if (WaitHandle.WaitAny(new WaitHandle[] { changed, _stop }) == 1) return;
                _ui.Post(_ => Tick(), null);
            }
        }
        catch (Exception ex) { Log.Write("desktop watcher stopped: " + ex.Message); }
    }

    /// <summary>Called on every registry change and once a second as a fallback.</summary>
    public void Tick()
    {
        if (!Active) return;
        var cur = VirtualDesktops.Current();
        if (cur != _lastCurrent) { OnDesktopChanged(cur); return; }
        if (cur == Guid.Empty || cur == Home) return;

        // Claude is visible on a desktop that isn't its home: it was opened here (Start menu,
        // notification, ...), so this becomes its desktop.
        if ((DateTime.Now - _lastSelfChange).TotalMilliseconds < 800) return;
        _claude.Refresh();
        if (_claude.HasWindows) MoveHomeHere(cur);
    }

    /// <summary>The shell reports a Claude window becoming visible.</summary>
    public void OnClaudeShown()
    {
        if (!Active || (DateTime.Now - _lastSelfChange).TotalMilliseconds < 800) return;
        var cur = VirtualDesktops.Current();
        if (cur != Guid.Empty && cur != Home) MoveHomeHere(cur);
    }

    void MoveHomeHere(Guid cur)
    {
        Home = cur;
        _lastCurrent = cur;
        Unpark(restoreFocus: false);
        Log.Write("Claude moved to the current virtual desktop");
    }

    void OnDesktopChanged(Guid cur)
    {
        _lastCurrent = cur;
        if (cur == Guid.Empty) return;
        var home = Home;
        if (home == Guid.Empty || !VirtualDesktops.All().Contains(home)) Home = home = cur; // first run, or desktop closed
        if (cur == home) Unpark(restoreFocus: true);
        else Park();
    }

    void Park()
    {
        _claude.Refresh();
        var visible = _claude.Windows.ToList();
        if (visible.Count == 0) return;
        _restoreFocus = _claude.IsActive || (DateTime.Now - _claude.LastDeactivated).TotalMilliseconds < 500;
        foreach (var w in visible)
        {
            ShowWindow(w, SW_HIDE);
            _parked.Add(w);
        }
        _lastSelfChange = DateTime.Now;
        AfterChange();
    }

    void Unpark(bool restoreFocus)
    {
        if (_parked.Count == 0) return;
        IntPtr first = IntPtr.Zero;
        foreach (var w in _parked)
        {
            if (!IsWindow(w)) continue;
            ShowWindow(w, SW_SHOWNA); // shown in its previous state (minimized stays minimized), not activated
            if (first == IntPtr.Zero) first = w;
        }
        _parked.Clear();
        _lastSelfChange = DateTime.Now;
        if (restoreFocus && _restoreFocus && first != IntPtr.Zero)
        {
            // Windows activates its own choice right after the switch: give Claude the focus back after that.
            _focusTarget = first;
            _focusTimer.Stop();
            _focusTimer.Start();
        }
        _restoreFocus = false;
        AfterChange();
    }

    void AfterChange()
    {
        _settings.ParkedWindows = _parked.Select(h => (long)h).ToList();
        _settings.Save();
        _claude.Refresh();
        Changed?.Invoke();
    }

    /// <summary>Tile click / "Apri Claude" while Claude is parked on another desktop: bring it here.</summary>
    public bool TryBringHere()
    {
        if (!Active || _parked.Count == 0) return false;
        var cur = VirtualDesktops.Current();
        if (cur == Guid.Empty) return false;
        var target = _parked.FirstOrDefault(IsWindow);
        if (target == IntPtr.Zero) { _parked.Clear(); return false; }
        Home = cur;
        _lastCurrent = cur;
        Unpark(restoreFocus: false);
        ClaudeApp.BringToFront(target);
        return true;
    }

    /// <summary>Feature turned off or widget closing: make every parked window visible again.</summary>
    public void ReleaseAll() => Unpark(restoreFocus: false);

    public void Dispose()
    {
        _stop.Set();
        _focusTimer.Dispose();
    }
}
