using System.Diagnostics;
using System.Security;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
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
/// Start with Windows through a per-user logon task in Task Scheduler (\ClaudeTaskbar).
/// The Run key is not used: on the author's PC Explorer skipped that entry at every sign-in, with
/// no error and even with the "Startup apps" approval (StartupApproved\Run = 02) in place, while
/// other Run entries started. A logon task does not depend on Explorer's startup-app filtering.
/// Creating a task that runs as yourself, at your own sign-in, needs no administrator rights.
/// </summary>
internal static class Autostart
{
    const string TaskName = "ClaudeTaskbar";
    // Used by earlier versions; removed whenever the setting changes.
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string ApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";

    /// <summary>The task exists and is not disabled (e.g. in the Task Scheduler window).</summary>
    public static bool IsEnabled
    {
        get
        {
            var (code, xml) = Schtasks("/query", "/tn", TaskName, "/xml");
            if (code != 0) return false;
            try
            {
                var root = XDocument.Parse(xml.Trim().TrimStart('﻿')).Root;
                var ns = root.Name.Namespace;
                return root.Element(ns + "Settings")?.Element(ns + "Enabled")?.Value.Trim() != "false";
            }
            catch { return true; }
        }
    }

    public static void Set(bool enabled)
    {
        RemoveRunEntry();
        if (!enabled)
        {
            Schtasks("/delete", "/tn", TaskName, "/f");
            Log.Write("autostart: off");
            return;
        }
        var file = Path.Combine(Path.GetTempPath(), $"ClaudeTaskbar-task-{Environment.ProcessId}.xml");
        try
        {
            File.WriteAllText(file, TaskXml(Environment.ProcessPath), Encoding.Unicode);
            var (code, output) = Schtasks("/create", "/tn", TaskName, "/xml", file, "/f");
            if (code != 0) throw new InvalidOperationException($"schtasks exit {code}: {output.Trim()}");
        }
        finally { try { File.Delete(file); } catch { } }
        Log.Write("autostart: on (logon task)");
    }

    static void RemoveRunEntry()
    {
        try
        {
            using (var run = Registry.CurrentUser.OpenSubKey(RunKey, true)) run?.DeleteValue(TaskName, false);
            using (var approved = Registry.CurrentUser.OpenSubKey(ApprovedKey, true)) approved?.DeleteValue(TaskName, false);
        }
        catch (Exception ex) { Log.Write("old Run entry not removed: " + ex.Message); }
    }

    /// <summary>
    /// Runs as you, only while you are signed in (it needs your desktop), with no time limit, also
    /// on battery, at normal priority (tasks default to below normal), a few seconds after sign-in.
    /// </summary>
    static string TaskXml(string exe)
    {
        string sid = WindowsIdentity.GetCurrent().User!.Value;
        string Esc(string s) => SecurityElement.Escape(s);
        return $"""
<?xml version="1.0" encoding="UTF-16"?>
<Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
  <RegistrationInfo>
    <Description>Claude Taskbar: starts the usage widget when you sign in.</Description>
  </RegistrationInfo>
  <Triggers>
    <LogonTrigger>
      <Enabled>true</Enabled>
      <UserId>{sid}</UserId>
      <Delay>PT5S</Delay>
    </LogonTrigger>
  </Triggers>
  <Principals>
    <Principal id="Author">
      <UserId>{sid}</UserId>
      <LogonType>InteractiveToken</LogonType>
      <RunLevel>LeastPrivilege</RunLevel>
    </Principal>
  </Principals>
  <Settings>
    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
    <Priority>5</Priority>
  </Settings>
  <Actions Context="Author">
    <Exec>
      <Command>"{Esc(exe)}"</Command>
      <WorkingDirectory>{Esc(Path.GetDirectoryName(exe))}</WorkingDirectory>
    </Exec>
  </Actions>
</Task>
""";
    }

    static (int code, string output) Schtasks(params string[] args)
    {
        var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "schtasks.exe"))
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var err = p.StandardError.ReadToEndAsync();
        var output = p.StandardOutput.ReadToEnd();
        if (!p.WaitForExit(15000)) { try { p.Kill(); } catch { } return (-1, "timeout"); }
        return (p.ExitCode, output + err.Result);
    }
}
