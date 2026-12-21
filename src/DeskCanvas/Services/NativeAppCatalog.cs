using System;
using System.Collections.Generic;
using System.IO;

namespace DeskCanvas.Services;

/// <summary>
/// Descriptor for a DeskCanvas native app that runs as its own dedicated Windows executable
/// (with its own process name, VersionInfo FileDescription, and macOS-style app icon) while
/// still communicating with the DeskCanvas host over the GlassUi named pipe.
/// </summary>
public sealed record NativeAppDescriptor(
    string Id,
    string ExeFileName,
    string DisplayName,
    string AppUserModelId);

/// <summary>
/// Single source of truth for all 7 DeskCanvas native apps.
/// </summary>
public static class NativeAppCatalog
{
    public const string NativeAppsFolderName = "NativeApps";

    public static readonly IReadOnlyList<NativeAppDescriptor> All =
    [
        new("notes",     "DeskCanvas.Notes.exe",     "备忘录",   "DeskCanvas.App.Notes"),
        new("reminders", "DeskCanvas.Reminders.exe", "提醒事项", "DeskCanvas.App.Reminders"),
        new("calendar",  "DeskCanvas.Calendar.exe",  "日历",     "DeskCanvas.App.Calendar"),
        new("clock",     "DeskCanvas.Clock.exe",     "时钟",     "DeskCanvas.App.Clock"),
        new("weather",   "DeskCanvas.Weather.exe",   "天气",     "DeskCanvas.App.Weather"),
        new("maps",      "DeskCanvas.Maps.exe",      "地图",     "DeskCanvas.App.Maps"),
        new("schedule",  "DeskCanvas.Schedule.exe",  "课程表",   "DeskCanvas.App.Schedule"),
        new("clipboard", "DeskCanvas.Clipboard.exe", "剪贴板",   "DeskCanvas.App.Clipboard"),
    ];

    private static readonly Dictionary<string, NativeAppDescriptor> ById = BuildLookup();

    private static Dictionary<string, NativeAppDescriptor> BuildLookup()
    {
        var map = new Dictionary<string, NativeAppDescriptor>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in All) map[item.Id] = item;
        return map;
    }

    public static bool TryGet(string? appId, out NativeAppDescriptor descriptor)
    {
        if (string.IsNullOrWhiteSpace(appId))
        {
            descriptor = null!;
            return false;
        }
        return ById.TryGetValue(appId.Trim(), out descriptor!);
    }

    /// <summary>
    /// Locates the dedicated per-app executable if built/staged next to DeskCanvas or in GlassShell target output.
    /// Returns <c>null</c> when not present so the caller can fall back to the shared GlassShell executable.
    /// </summary>
    public static string? FindExecutable(NativeAppDescriptor app)
    {
        var baseDir = AppContext.BaseDirectory;
        var candidates = new[]
        {
            Path.Combine(baseDir, NativeAppsFolderName, app.ExeFileName),
            Path.Combine(baseDir, app.ExeFileName),
            Path.Combine(baseDir, "..", "..", "..", "..", "DeskCanvas.GlassShell", "target", "release", NativeAppsFolderName, app.ExeFileName),
            Path.Combine(baseDir, "..", "..", "..", "..", "DeskCanvas.GlassShell", "target", "debug", NativeAppsFolderName, app.ExeFileName),
        };

        foreach (var path in candidates)
        {
            try
            {
                var full = Path.GetFullPath(path);
                if (File.Exists(full)) return full;
            }
            catch
            {
                // Ignore invalid probe paths.
            }
        }

        return null;
    }
}
