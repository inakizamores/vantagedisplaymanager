using System.IO;
using System.Text.Json;
using Vantage.Core.Services;

namespace Vantage.App.Services;

/// <summary>
/// Small app-level settings, stored beside the profile store in
/// Documents\Vantage Display Manager. Versioned like everything else (BLUEPRINT P8).
/// </summary>
public sealed class AppSettings
{
    private static string FilePath => VantageDataPaths.SettingsFile;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    public int SchemaVersion { get; set; } = 1;

    /// <summary>Quiet update check against GitHub at every launch. On by default; the off
    /// switch exists for people who'd rather no app phones anywhere unprompted.</summary>
    public bool CheckForUpdatesAtStartup { get; set; } = true;

    /// <summary>Closing the window hides to the tray (default) instead of exiting.</summary>
    public bool CloseToTray { get; set; } = true;

    /// <summary>Keeps AV receivers with no screen behind them switched on and out of every
    /// profile, so their HDMI audio survives profile switches. Core reads the same key
    /// (<see cref="AudioOnlyDisplays.SettingKey"/>), so the CLI follows it too.</summary>
    public bool KeepAudioScreensConnected { get; set; } = true;

    /// <summary>Brightness sliders on the display cards and in the tray. Reading them means asking
    /// each monitor over DDC/CI; off, Vantage only talks to a monitor when a profile's monitor
    /// settings or a vantagectl command ask it to.</summary>
    public bool ShowBrightnessControls { get; set; } = true;

    /// <summary>
    /// Draw windows with the GPU instead of the CPU. Off by default: Vantage's windows are
    /// simple, and the GPU renderer makes the graphics driver hold about 80 MB for as long as
    /// the app runs, from the first time the tray menu opens. Not shown in Settings; set
    /// "gpuRendering": true in settings.json if a machine draws Vantage wrongly or slowly.
    /// </summary>
    public bool GpuRendering { get; set; }

    // Future app-level settings land here; unknown fields in older files are ignored on load.

    public static AppSettings Load()
    {
        VantageDataPaths.EnsureCreatedAndMigrated();
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), JsonOptions) ?? new AppSettings();
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            // Corrupt/locked settings are not fatal — fall back to defaults.
        }
        return new AppSettings();
    }

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        var tmp = FilePath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this, JsonOptions));
        if (File.Exists(FilePath))
            File.Replace(tmp, FilePath, null);
        else
            File.Move(tmp, FilePath);
    }
}
