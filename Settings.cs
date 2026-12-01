using System.Text.Json;
using Microsoft.Win32;

namespace ClaudeTaskbar;

internal static class AppPaths
{
    public static readonly string DataDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ClaudeTaskbar");

    public static string SettingsFile => Path.Combine(DataDir, "settings.json");
    public static string UsageCacheFile => Path.Combine(DataDir, "last-usage.json");
    public static string AuthDir => Path.Combine(DataDir, "auth");
    public static string LogFile => Path.Combine(DataDir, "widget.log");
}

internal sealed class AppSettings
{
    /// <summary>Order of the tiles from left to right: "claude", "usage".</summary>
    public List<string> Order { get; set; } = new() { "claude", "usage" };

    /// <summary>
    /// Option "Claude next to the widget": shows the Claude button in our strip and removes Claude's
    /// own button from the centre of the taskbar. Windows then stops tracking the window on a virtual
    /// desktop; <see cref="DesktopKeeper"/> emulates that. Off by default (Claude stays in the centre).
    /// </summary>
    public bool HideNativeClaudeButton { get; set; } = false;

    /// <summary>Virtual desktop Claude's window belongs to (kept by DesktopKeeper).</summary>
    public string ClaudeDesktopId { get; set; }

    /// <summary>Claude windows currently hidden because you are on another desktop.</summary>
    public List<long> ParkedWindows { get; set; } = new();

    public int SettingsVersion { get; set; } = CurrentVersion;
    const int CurrentVersion = 4;

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(AppPaths.SettingsFile))
            {
                var text = File.ReadAllText(AppPaths.SettingsFile);
                var s = JsonSerializer.Deserialize<AppSettings>(text) ?? new AppSettings();
                int version = text.Contains("\"SettingsVersion\"") ? s.SettingsVersion : 1;
                if (version < 4)
                {
                    // v4: Claude stays in the centre of the taskbar by default; moving it next to the widget is opt-in.
                    s.HideNativeClaudeButton = false;
                    s.SettingsVersion = CurrentVersion;
                    s.Save();
                }
                return s;
            }
        }
        catch (Exception ex) { Log.Write("settings load failed: " + ex.Message); }
        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(AppPaths.DataDir);
            File.WriteAllText(AppPaths.SettingsFile, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex) { Log.Write("settings save failed: " + ex.Message); }
    }
}

internal static class Log
{
    public static void Write(string message)
    {
        try
        {
            Directory.CreateDirectory(AppPaths.DataDir);
            var f = new FileInfo(AppPaths.LogFile);
            if (f.Exists && f.Length > 256 * 1024) f.Delete();
            File.AppendAllText(AppPaths.LogFile, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {message}\r\n");
        }
        catch { /* logging must never break the widget */ }
    }
}

/// <summary>
/// Start with Windows. A value in the Run key is not enough: Windows 11 launches it only if the
/// "Startup apps" list (StartupApproved\Run) marks it as enabled, i.e. a binary value whose first
/// byte is even (02 = enabled; 03 = disabled by the user in Settings / Task Manager).
/// </summary>
internal static class Autostart
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string ApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    const string ValueName = "ClaudeTaskbar";
    static readonly byte[] Enabled = { 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 };

    public static bool IsEnabled
    {
        get
        {
            using var run = Registry.CurrentUser.OpenSubKey(RunKey);
            if (run?.GetValue(ValueName) is not string) return false;
            using var approved = Registry.CurrentUser.OpenSubKey(ApprovedKey);
            return approved?.GetValue(ValueName) is byte[] b && b.Length > 0 && (b[0] & 1) == 0;
        }
    }

    public static void Set(bool enabled)
    {
        using var run = Registry.CurrentUser.CreateSubKey(RunKey);
        using var approved = Registry.CurrentUser.CreateSubKey(ApprovedKey);
        if (enabled)
        {
            run.SetValue(ValueName, $"\"{Environment.ProcessPath}\"");
            approved.SetValue(ValueName, Enabled, RegistryValueKind.Binary);
        }
        else
        {
            run.DeleteValue(ValueName, false);
            approved.DeleteValue(ValueName, false);
        }
    }
}
