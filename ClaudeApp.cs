using System.Diagnostics;
using System.Drawing;
using System.Text;
using static ClaudeTaskbar.Native;

namespace ClaudeTaskbar;

/// <summary>Finds, launches, activates and minimizes the Claude desktop app (MSIX package).</summary>
internal sealed class ClaudeApp
{
    public const string Aumid = "Claude_pzs8sxrjxfjjc!Claude";
    const string PackageFamily = "Claude_pzs8sxrjxfjjc";

    readonly Dictionary<uint, bool> _pidIsClaude = new();
    DateTime _pidCacheReset = DateTime.Now;
    readonly HashSet<IntPtr> _hiddenTabs = new();
    ITaskbarList _taskbarList;

    public List<IntPtr> Windows { get; private set; } = new();
    bool _isActive;
    public bool IsActive
    {
        get => _isActive;
        private set
        {
            if (_isActive && !value) LastDeactivated = DateTime.Now;
            _isActive = value;
        }
    }
    public DateTime LastDeactivated { get; private set; } = DateTime.MinValue;

    /// <summary>Raised right before Claude's button is removed from the taskbar.</summary>
    public event Action<IntPtr> TabHiding;
    public bool HasWindows => Windows.Count > 0;
    public string ExePath { get; private set; }

    public bool IsClaudePid(uint pid)
    {
        if ((DateTime.Now - _pidCacheReset).TotalMinutes > 5) { _pidIsClaude.Clear(); _pidCacheReset = DateTime.Now; }
        if (_pidIsClaude.TryGetValue(pid, out var cached)) return cached;

        var path = ProcessPath(pid);
        bool result = path != null
                      && path.EndsWith(@"\app\Claude.exe", StringComparison.OrdinalIgnoreCase)
                      && path.Contains("_pzs8sxrjxfjjc\\", StringComparison.OrdinalIgnoreCase);
        if (result) ExePath = path;
        _pidIsClaude[pid] = result;
        return result;
    }

    public static string ProcessPath(uint pid)
    {
        var h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (h == IntPtr.Zero) return null;
        try
        {
            var sb = new StringBuilder(1024);
            int size = sb.Capacity;
            return QueryFullProcessImageName(h, 0, sb, ref size) ? sb.ToString() : null;
        }
        finally { CloseHandle(h); }
    }

    static bool IsAppWindow(IntPtr h)
    {
        if (!IsWindowVisible(h)) return false;
        long ex = GetWindowLongPtr(h, GWL_EXSTYLE).ToInt64();
        bool appWindow = (ex & WS_EX_APPWINDOW) != 0;
        if ((ex & WS_EX_TOOLWINDOW) != 0 && !appWindow) return false;
        if (GetWindow(h, GW_OWNER) != IntPtr.Zero && !appWindow) return false;
        if (DwmGetWindowAttribute(h, DWMWA_CLOAKED, out int cloaked, 4) == 0 && cloaked != 0) return false;
        return GetWindowTextLength(h) > 0;
    }

    /// <summary>A Claude main window whatever its visibility (used for windows we hid ourselves).</summary>
    public bool IsClaudeTopLevel(IntPtr h)
    {
        if (h == IntPtr.Zero || !IsWindow(h) || GetWindow(h, GW_OWNER) != IntPtr.Zero) return false;
        if ((GetWindowLongPtr(h, GWL_EXSTYLE).ToInt64() & WS_EX_TOOLWINDOW) != 0) return false;
        GetWindowThreadProcessId(h, out var pid);
        return IsClaudePid(pid);
    }

    public bool IsClaudeAppWindow(IntPtr h)
    {
        if (h == IntPtr.Zero || !IsAppWindow(h)) return false;
        GetWindowThreadProcessId(h, out var pid);
        return IsClaudePid(pid);
    }

    /// <summary>Re-reads Claude's top-level windows. Returns true when something visible changed.</summary>
    public bool Refresh()
    {
        var list = new List<IntPtr>();
        EnumWindows((h, _) => { if (IsClaudeAppWindow(h)) list.Add(h); return true; }, IntPtr.Zero);
        var fg = GetForegroundWindow();
        bool active = list.Contains(fg) && !IsIconic(fg);
        bool changed = active != IsActive || list.Count != Windows.Count || list.Except(Windows).Any();
        Windows = list;
        IsActive = active;
        _hiddenTabs.RemoveWhere(h => !IsWindow(h));
        return changed;
    }

    /// <summary>Cheap update after a foreground change. Returns true when the active state changed.</summary>
    public bool UpdateActive()
    {
        var fg = GetForegroundWindow();
        if (!Windows.Contains(fg) && IsClaudeAppWindow(fg)) { Refresh(); return true; }
        bool active = Windows.Contains(fg) && !IsIconic(fg);
        if (active == IsActive) return false;
        IsActive = active;
        return true;
    }

    /// <summary>Behaves like a Windows 11 taskbar button: launch, bring to front, or minimize.</summary>
    public void Click()
    {
        Refresh();
        if (Windows.Count == 0) { Launch(); return; }

        var fg = GetForegroundWindow();
        if (Windows.Contains(fg) && !IsIconic(fg))
        {
            ShowWindow(fg, SW_MINIMIZE);
            return;
        }
        BringToFront(Windows[0]);
    }

    public void Open()
    {
        Refresh();
        if (Windows.Count == 0) Launch();
        else BringToFront(Windows[0]);
    }

    public static void BringToFront(IntPtr w)
    {
        if (IsIconic(w)) ShowWindow(w, SW_RESTORE);
        SetForegroundWindow(w);
        if (GetForegroundWindow() != w) SwitchToThisWindow(w, true);
    }

    public static void Launch()
    {
        try
        {
            var mgr = (IApplicationActivationManager)new ApplicationActivationManager();
            int hr = mgr.ActivateApplication(Aumid, null, 0, out _);
            if (hr >= 0) return;
            Log.Write($"ActivateApplication failed: 0x{hr:X8}");
        }
        catch (Exception ex) { Log.Write("ActivateApplication threw: " + ex.Message); }
        Process.Start(new ProcessStartInfo("explorer.exe", "shell:AppsFolder\\" + Aumid) { UseShellExecute = true });
    }

    // ---- Claude's own button in the main part of the taskbar -------------------------------

    ITaskbarList TaskbarList
    {
        get
        {
            if (_taskbarList == null)
            {
                // Kept only once initialised: at sign-in the taskbar may not exist yet and HrInit fails.
                var list = (ITaskbarList)new TaskbarListCoClass();
                list.HrInit();
                _taskbarList = list;
            }
            return _taskbarList;
        }
    }

    public void HideTab(IntPtr hwnd)
    {
        try { TabHiding?.Invoke(hwnd); } catch (Exception ex) { Log.Write("TabHiding handler failed: " + ex.Message); }
        try { TaskbarList.DeleteTab(hwnd); _hiddenTabs.Add(hwnd); }
        catch (Exception ex) { Log.Write("DeleteTab failed: " + ex.Message); }
    }

    /// <summary>Hides the native button of every Claude window not hidden yet.</summary>
    public void HideNewTabs()
    {
        foreach (var w in Windows)
            if (!_hiddenTabs.Contains(w)) HideTab(w);
    }

    public void RestoreTabs()
    {
        foreach (var h in _hiddenTabs)
        {
            if (!IsWindow(h)) continue;
            try { TaskbarList.AddTab(h); } catch (Exception ex) { Log.Write("AddTab failed: " + ex.Message); }
        }
        _hiddenTabs.Clear();
    }

    /// <summary>After Explorer restarts every button is rebuilt, so our bookkeeping is stale.</summary>
    public void ResetAfterExplorerRestart()
    {
        _hiddenTabs.Clear();
        _taskbarList = null;
    }

    // ---- Icon -------------------------------------------------------------------------------

    public string FindPackagePath()
    {
        if (ExePath != null)
        {
            var root = Path.GetDirectoryName(Path.GetDirectoryName(ExePath));
            if (root != null && Directory.Exists(root)) return root;
        }
        try
        {
            uint count = 0, len = 0;
            int rc = GetPackagesByPackageFamily(PackageFamily, ref count, null, ref len, null);
            if (rc != 122 || count == 0) return null; // ERROR_INSUFFICIENT_BUFFER
            var names = new IntPtr[count];
            var buffer = new char[len];
            if (GetPackagesByPackageFamily(PackageFamily, ref count, names, ref len, buffer) != 0) return null;
            var fullName = new string(buffer).Split('\0', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
            if (fullName == null) return null;
            uint pathLen = 0;
            GetPackagePathByFullName(fullName, ref pathLen, null);
            var sb = new StringBuilder((int)pathLen + 1);
            return GetPackagePathByFullName(fullName, ref pathLen, sb) == 0 ? sb.ToString() : null;
        }
        catch (Exception ex) { Log.Write("package lookup failed: " + ex.Message); return null; }
    }

    static readonly int[] IconSizes = { 16, 20, 24, 30, 32, 36, 40, 48, 60, 64, 72, 80, 96, 256 };

    /// <summary>Loads the app's own taskbar ("unplated") icon at the closest size to <paramref name="px"/>.</summary>
    public Bitmap LoadIcon(int px)
    {
        try
        {
            var pkg = FindPackagePath();
            if (pkg != null)
            {
                int size = IconSizes.FirstOrDefault(s => s >= px);
                if (size == 0) size = 256;
                foreach (var candidate in new[] { size, 256 })
                {
                    var file = Path.Combine(pkg, "Assets", $"Square44x44Logo.targetsize-{candidate}_altform-unplated.png");
                    if (!File.Exists(file)) continue;
                    using var ms = new MemoryStream(File.ReadAllBytes(file));
                    using var img = Image.FromStream(ms);
                    return new Bitmap(img);
                }
            }
            if (ExePath != null)
            {
                using var ico = Icon.ExtractAssociatedIcon(ExePath);
                if (ico != null) return ico.ToBitmap();
            }
        }
        catch (Exception ex) { Log.Write("icon load failed: " + ex.Message); }
        return null;
    }
}
