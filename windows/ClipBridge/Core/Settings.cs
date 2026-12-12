using System.Text.Json;
using Microsoft.Win32;

namespace ClipBridge;

public sealed class AppSettings
{
    /// <summary>"system", "light" or "dark".</summary>
    public string ThemeMode { get; set; } = "system";
    public int HistoryTexts { get; set; } = History.MaxPerKind;
    public int HistoryImages { get; set; } = History.MaxPerKind;
    public bool SaveHistory { get; set; } = true;
    public bool CloseToTray { get; set; } = true;
    public bool CheckUpdates { get; set; } = true;
    public bool ShowNotifications { get; set; } = true;
    /// <summary>Clipboard secret mode: the home page leaves out the latest item.</summary>
    public bool HidePreview { get; set; }
    /// <summary>Files secret mode: the files page leaves out the list of received files, and file names stay out of status lines.</summary>
    public bool HideFiles { get; set; }
    /// <summary>Where received files are saved; null for Downloads\ClipBridge.</summary>
    public string? DownloadFolder { get; set; }
    /// <summary>Do not send what password managers and similar apps mark as sensitive.</summary>
    public bool SkipSensitive { get; set; } = true;
    public bool TrayHintShown { get; set; }
    public string? SkippedVersion { get; set; }

    static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public static AppSettings Load()
    {
        try { if (File.Exists(AppPaths.Settings)) return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(AppPaths.Settings)) ?? new(); }
        catch { }
        return new();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(AppPaths.Root);
            string temp = AppPaths.Settings + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(this, Options));
            File.Move(temp, AppPaths.Settings, true);
        }
        catch (Exception e) { AppPaths.WriteLog("설정 저장 실패: " + e.Message); }
    }

    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public static bool StartWithWindows
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue("ClipBridge") is string;
        }
        set
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (value) key.SetValue("ClipBridge", $"\"{Environment.ProcessPath}\" --minimized");
            else key.DeleteValue("ClipBridge", false);
        }
    }

    /// <summary>Keeps the startup entry pointing at the current exe after the user moves it.</summary>
    public static void RefreshStartupPath()
    {
        try { if (StartWithWindows) StartWithWindows = true; } catch { }
    }
}
