using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using DeskCanvas.Core;
using DeskCanvas.Core.Interfaces;
using DeskCanvas.Core.Models;

namespace DeskCanvas.Services;

/// <summary>
/// One-time idempotent migration from v4.14.0 modular widget assemblies (and legacy
/// <c>MacOSWidgets</c> aliases) to v5.0.0's unified <c>DeskWidgets</c> assembly, plus
/// machine-level onboarding sentinel persistence.
/// </summary>
public static class V4MigrationService
{
    public const string ReportFileName = "migration-report-v5.json";
    public const string OnboardingSentinelFileName = "onboarding.json";
    private const string TargetAssembly = "DeskWidgets";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>
    /// Exact v4.14.0 (Type, SubType) -> DeskWidgets SubType mappings verified from
    /// <c>main:src/Widgets/**/AssemblyInfo.cs</c>.
    /// </summary>
    private static readonly Dictionary<(string Type, string SubType), string> V4WidgetMap =
        new(new TupleIgnoreCaseComparer())
        {
            // Calendar
            [("Calendar", "Date")] = "CalendarDayView",
            [("Calendar", "DateTwo")] = "CalendarDayView",
            [("Calendar", "Month")] = "CalendarMonthView",
            [("Calendar", "Schedule")] = "CalendarScheduleView",

            // Clock
            [("Clock", "AnalogI")] = "ClockIView",
            [("Clock", "AnalogIII")] = "ClockIIView",
            [("Clock", "AnalogIV")] = "ClockIIIView",

            // Folders
            [("Folders", "Folder")] = "FolderView",
            [("Folders", "BigFolder")] = "BigFolderView",

            // Lifestyle
            [("Hitokoto", "HitokotoView")] = "HitokotoView",
            [("Map", "MapView")] = "MapView",
            [("Music", "Music")] = "MusicView",
            [("Picture", "PictureView")] = "PhotoView",
            [("Picture", "Picture")] = "PhotoView",

            // Productivity
            [("Notes", "Note")] = "NoteSingleView",
            [("Notes", "NotesFolder")] = "NotesFolderView",
            [("Notes", "NotesFolderView")] = "NotesFolderView",
            [("Reminders", "List")] = "RemindersView",
            [("TimeProgress", "ProgressView")] = "TimeProgressView",
            [("Timetable", "TimetableView")] = "TimetableView",

            // SystemStatus
            [("Batteries", "BatteriesView")] = "BatteriesView",
            [("ControlCenter", "ControlCenterView")] = "ControlCenterView",
            [("Monitor", "MultiDashboard")] = "MultiDashboardView",
            [("Storage", "StorageView")] = "StorageView",

            // Toolbox
            [("Toolbox", "ClipboardView")] = "ClipboardView",
            [("Toolbox", "TranslatorView")] = "TranslatorView",
            [("Toolbox", "CalculatorView")] = "CalculatorView",

            // Weather
            [("Weather", "Forecast")] = "WeatherForecastView",
            [("Weather", "FourDayForecast")] = "DailyWeatherView",
            [("Weather", "DailyWeather")] = "DailyWeatherView",
            [("Weather", "SunriseSunset")] = "SunriseSunsetView",
            [("Weather", "MoonPhase")] = "MoonPhaseView",
            [("Weather", "WeatherDetails")] = "WeatherDetailsView",
            [("Weather", "Temperature")] = "WeatherDetailsView",
            [("Weather", "UVIndex")] = "WeatherDetailsView",
            [("Weather", "Pressure")] = "WeatherDetailsView",
            [("Weather", "AirQuality")] = "WeatherDetailsView",
        };

    /// <summary>
    /// Legacy <c>MacOSWidgets</c> SubType aliases mirroring <c>DeskWidgets/AssemblyInfo.cs</c>.
    /// </summary>
    private static readonly Dictionary<string, string> LegacyMacOsSubTypes =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["MacOSWeatherForecastView"] = "WeatherForecastView",
            ["MacOSWeatherView"] = "WeatherForecastView",
            ["MacOSDailyWeatherView"] = "DailyWeatherView",
            ["MacOSWeatherDetailsView"] = "WeatherDetailsView",
            ["MacOSSunriseSunsetView"] = "SunriseSunsetView",
            ["MacOSMoonPhaseView"] = "MoonPhaseView",
            ["MacOSClockIView"] = "ClockIView",
            ["MacOSClockView"] = "ClockIView",
            ["MacOSClockIIView"] = "ClockIIView",
            ["MacOSClockDigitalView"] = "ClockIIView",
            ["MacOSClockIIIView"] = "ClockIIIView",
            ["MacOSClockSquareView"] = "ClockIIIView",
            ["MacOSWorldClockView"] = "WorldClockView",
            ["MacOSCalendarMonthView"] = "CalendarMonthView",
            ["MacOSCalendarDayView"] = "CalendarDayView",
            ["MacOSCalendarScheduleView"] = "CalendarScheduleView",
            ["MacOSCalendarListView"] = "CalendarListView",
            ["MacOSTimeProgressView"] = "TimeProgressView",
            ["MacOSControlCenterView"] = "ControlCenterView",
            ["MacOSMultiDashboardView"] = "MultiDashboardView",
            ["MacOSStorageView"] = "StorageView",
            ["MacOSBatteriesView"] = "BatteriesView",
            ["MacOSRemindersView"] = "RemindersView",
            ["MacOSNotesFolderView"] = "NotesFolderView",
            ["MacOSNoteSingleView"] = "NoteSingleView",
            ["MacOSTimetableView"] = "TimetableView",
            ["MacOSFolderView"] = "FolderView",
            ["MacOSBigFolderView"] = "BigFolderView",
            ["MacOSMusicView"] = "MusicView",
            ["MacOSPhotoView"] = "PhotoView",
            ["MacOSMapView"] = "MapView",
            ["MacOSHitokotoView"] = "HitokotoView",
            ["MacOSClipboardView"] = "ClipboardView",
            ["MacOSTranslatorView"] = "TranslatorView",
            ["MacOSCalculatorView"] = "CalculatorView",
        };

    public sealed record MigrationItem(
        string InstanceId,
        string OldType,
        string OldSubType,
        string? NewType = null,
        string? NewSubType = null,
        string? Reason = null);

    public sealed record MigrationReport(
        bool IsV4Upgrade,
        int MigratedCount,
        int SkippedCount,
        string? BackupPath,
        string TimestampUtc,
        List<MigrationItem> MigratedItems,
        List<MigrationItem> SkippedItems);

    private sealed record OnboardingSentinel(bool Completed, string? CompletedAtUtc = null);

    private sealed class TupleIgnoreCaseComparer : IEqualityComparer<(string Type, string SubType)>
    {
        public bool Equals((string Type, string SubType) x, (string Type, string SubType) y) =>
            string.Equals(x.Type, y.Type, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(x.SubType, y.SubType, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode((string Type, string SubType) obj) =>
            HashCode.Combine(
                StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Type),
                StringComparer.OrdinalIgnoreCase.GetHashCode(obj.SubType));
    }

    public static string ReportPath => Path.Combine(Const.ActiveProfileFolder, ReportFileName);
    public static string SentinelPath => Path.Combine(Const.DataFolder, OnboardingSentinelFileName);

    /// <summary>
    /// Runs the migration if the active layout contains any non-<c>DeskWidgets</c> entries.
    /// Returns the newly written report when a migration occurred, or <c>null</c> otherwise.
    /// </summary>
    public static MigrationReport? RunIfNeeded(ILayoutProvider layoutProvider)
    {
        try
        {
            var screens = layoutProvider.Get();
            var hasLegacy = screens.Screens.Any(s =>
                s.Layout.Any(w => !string.Equals(w.Type, TargetAssembly, StringComparison.OrdinalIgnoreCase)));

            if (!hasLegacy)
                return null;

            string? backupPath = null;
            if (File.Exists(Const.LayoutFile))
            {
                try
                {
                    var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
                    backupPath = Path.Combine(Const.ActiveProfileFolder, $"layout.v4-backup-{stamp}.json");
                    Directory.CreateDirectory(Const.ActiveProfileFolder);
                    File.Copy(Const.LayoutFile, backupPath, overwrite: true);
                    GlassDiagnostics.Event($"[V4Migration] Backed up v4 layout to '{backupPath}'");
                }
                catch (Exception ex)
                {
                    GlassDiagnostics.Event($"[V4Migration] Failed to back up v4 layout: {ex.Message}");
                }
            }

            var migratedItems = new List<MigrationItem>();
            var skippedItems = new List<MigrationItem>();
            var updatedScreens = new List<ScreenLayout>(screens.Screens.Count);

            foreach (var screen in screens.Screens)
            {
                var updatedWidgets = new List<WidgetLayout>(screen.Layout.Count);
                foreach (var widget in screen.Layout)
                {
                    if (string.Equals(widget.Type, TargetAssembly, StringComparison.OrdinalIgnoreCase))
                    {
                        updatedWidgets.Add(widget);
                        continue;
                    }

                    var targetSubType = ResolveTargetSubType(widget.Type, widget.SubType);
                    if (targetSubType != null)
                    {
                        var migrated = widget with
                        {
                            Type = TargetAssembly,
                            SubType = targetSubType,
                        };
                        updatedWidgets.Add(migrated);
                        migratedItems.Add(new MigrationItem(
                            InstanceId: widget.InstanceId.ToString(),
                            OldType: widget.Type,
                            OldSubType: widget.SubType,
                            NewType: TargetAssembly,
                            NewSubType: targetSubType));
                    }
                    else
                    {
                        // Leave unmapped v4 entries out of the live v5 layout (preserved in backup file).
                        skippedItems.Add(new MigrationItem(
                            InstanceId: widget.InstanceId.ToString(),
                            OldType: widget.Type,
                            OldSubType: widget.SubType,
                            Reason: "Removed in DeskCanvas 5.0 (preserved in backup)"));
                    }
                }

                updatedScreens.Add(screen with { Layout = updatedWidgets });
            }

            layoutProvider.Save(screens with { Screens = updatedScreens });

            var report = new MigrationReport(
                IsV4Upgrade: true,
                MigratedCount: migratedItems.Count,
                SkippedCount: skippedItems.Count,
                BackupPath: backupPath,
                TimestampUtc: DateTime.UtcNow.ToString("O"),
                MigratedItems: migratedItems,
                SkippedItems: skippedItems);

            WriteReport(report);
            GlassDiagnostics.Event(
                $"[V4Migration] Migration complete: migrated={migratedItems.Count}, skipped={skippedItems.Count}, backup={backupPath ?? "none"}");

            return report;
        }
        catch (Exception ex)
        {
            GlassDiagnostics.Event($"[V4Migration] Migration failed: {ex.Message}");
            return null;
        }
    }

    public static string? ResolveTargetSubType(string oldType, string oldSubType)
    {
        if (string.IsNullOrWhiteSpace(oldType) || string.IsNullOrWhiteSpace(oldSubType))
            return null;

        // 1. Exact v4.14.0 mapping
        if (V4WidgetMap.TryGetValue((oldType, oldSubType), out var mapped))
            return mapped;

        // 2. Any SubType under Hitokoto maps to HitokotoView
        if (string.Equals(oldType, "Hitokoto", StringComparison.OrdinalIgnoreCase))
            return "HitokotoView";

        // 3. Normalize MacOSWidgets -> DeskWidgets and strip MacOS prefix via LegacySubTypes
        if (string.Equals(oldType, "MacOSWidgets", StringComparison.OrdinalIgnoreCase))
        {
            if (LegacyMacOsSubTypes.TryGetValue(oldSubType, out var macMapped))
                return macMapped;

            if (oldSubType.StartsWith("MacOS", StringComparison.OrdinalIgnoreCase) && oldSubType.Length > 5)
                return oldSubType[5..];

            return oldSubType;
        }

        return null;
    }

    public static MigrationReport? ReadReport()
    {
        try
        {
            if (!File.Exists(ReportPath))
                return null;

            var json = File.ReadAllText(ReportPath);
            return JsonSerializer.Deserialize<MigrationReport>(json, JsonOptions);
        }
        catch (Exception ex)
        {
            GlassDiagnostics.Event($"[V4Migration] Failed to read migration report: {ex.Message}");
            return null;
        }
    }

    private static void WriteReport(MigrationReport report)
    {
        Directory.CreateDirectory(Const.ActiveProfileFolder);
        var path = ReportPath;
        var temp = $"{path}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp";
        var json = JsonSerializer.Serialize(report, JsonOptions);
        File.WriteAllText(temp, json);
        File.Move(temp, path, overwrite: true);
    }

    public static bool IsSentinelCompleted()
    {
        try
        {
            if (!File.Exists(SentinelPath))
                return false;

            using var doc = JsonDocument.Parse(File.ReadAllText(SentinelPath));
            return doc.RootElement.ValueKind == JsonValueKind.Object &&
                   doc.RootElement.TryGetProperty("completed", out var prop) &&
                   prop.ValueKind == JsonValueKind.True;
        }
        catch (Exception ex)
        {
            GlassDiagnostics.Event($"[Onboarding] Failed to read onboarding sentinel: {ex.Message}");
            return false;
        }
    }

    public static void MarkSentinelCompleted()
    {
        try
        {
            Directory.CreateDirectory(Const.DataFolder);
            var sentinel = new OnboardingSentinel(true, DateTime.UtcNow.ToString("O"));
            var path = SentinelPath;
            var temp = $"{path}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(sentinel, JsonOptions));
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception ex)
        {
            GlassDiagnostics.Event($"[Onboarding] Failed to write onboarding sentinel: {ex.Message}");
        }
    }
}
