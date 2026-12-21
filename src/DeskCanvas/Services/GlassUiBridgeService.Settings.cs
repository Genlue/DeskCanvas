using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using DeskCanvas.Core;
using DeskCanvas.Core.Interfaces;
using DeskCanvas.Core.Models;
using DeskCanvas.Core.Models.Attributes;
using DeskCanvas.Core.Models.Settings;
using DeskCanvas.Locales;
using GridSettings = DeskCanvas.Core.Models.Settings.Grid;
using SettingsWindow = DeskCanvas.Views.Settings;

namespace DeskCanvas.Services;

public sealed partial class GlassUiBridgeService
{
    private JsonObject BuildSettingsSnapshot()
    {
        var s = appSettingsProvider.Get();
        var t = s.Theme.NormalizeForSurface();
        var tint = t.EffectiveTint;
        var glass = t.EffectiveLiquidGlass;
        var launcher = s.EffectiveLauncher;
        var focusLink = s.FocusLink ?? FocusLinkSettings.CreateDefault(t.DarkMode, t.AutoTheme);

        var profiles = new JsonArray();
        foreach (var p in profileService.GetProfiles())
            profiles.Add(p);

        var focusWhitelist = new JsonArray();
        foreach (var proc in focusLink.EffectiveWhitelist) focusWhitelist.Add(proc);

        var appVersion = typeof(App).Assembly.GetName().Version?.ToString(3) ?? "dev";

        return new JsonObject
        {
            ["theme"] = new JsonObject
            {
                ["darkMode"] = t.DarkMode.HasValue ? JsonValue.Create(t.DarkMode.Value) : null,
                ["autoTheme"] = t.AutoTheme,
                ["widgetStyle"] = t.EffectiveWidgetStyle.ToString(),
                ["dimWidgets"] = t.EffectiveDimWidgets.ToString(),
                ["fullColorHighlight"] = t.EffectiveFullColorHighlight,
                ["hostAccentColor"] = t.AccentColor,
                ["fontFamily"] = t.FontFamily,
                ["opacityLevel"] = t.OpacityLevel,
                ["textShadowEnabled"] = t.TextShadowEnabled,
                ["textShadowStrength"] = t.TextShadowStrength,
                ["solidBackgroundDark"] = t.SolidBackgroundDark ?? Theme.DefaultSolidBackgroundDark,
                ["solidBackgroundLight"] = t.SolidBackgroundLight ?? Theme.DefaultSolidBackgroundLight,
                ["focusLink"] = new JsonObject
                {
                    ["enabled"] = focusLink.Enabled,
                    ["switchDelayMs"] = focusLink.EffectiveSwitchDelayMs,
                    ["focusedSurface"] = focusLink.FocusedSurface?.ToString() ?? "Follow",
                    ["unfocusedSurface"] = focusLink.UnfocusedSurface?.ToString() ?? "Follow",
                    ["whitelist"] = focusWhitelist,
                },
                ["tint"] = new JsonObject
                {
                    ["enabled"] = tint.Enabled,
                    ["colorHex"] = tint.ColorHex,
                    ["strength"] = tint.Strength,
                },
                ["liquidGlass"] = new JsonObject
                {
                    ["clarity"] = glass.Clarity,
                    ["faceOpacity"] = glass.FaceOpacity,
                    ["faceGain"] = glass.FaceGain,
                    ["faceFill"] = glass.FaceFill,
                    ["rimScale"] = glass.RimScale,
                    ["highlightScale"] = glass.HighlightScale,
                    ["ringScale"] = glass.RingScale,
                    ["edgeBias"] = glass.EdgeBias,
                    ["arcSpread"] = glass.ArcSpread,
                    ["liveSampling"] = glass.LiveSampling,
                    ["liveSamplingInterval"] = glass.LiveSamplingInterval,
                    ["backdropClarity"] = glass.BackdropClarity,
                    ["refractionStrength"] = glass.RefractionStrength,
                    ["lensHeight"] = glass.LensHeight,
                    ["chromaticDispersion"] = glass.ChromaticDispersion,
                    ["edgeBlurScale"] = glass.EdgeBlurScale,
                },
            },
            ["layout"] = new JsonObject
            {
                ["gridMode"] = s.Layout.GridMode.ToString(),
                ["snapSize"] = s.Layout.SnapSize,
                ["lockSize"] = s.Layout.LockSize,
                ["snapPosition"] = s.Layout.SnapPosition,
                ["lockPosition"] = s.Layout.LockPosition,
                ["prohibitOverlap"] = s.Layout.ProhibitOverlap,
            },
            ["dimensions"] = new JsonObject
            {
                ["size"] = s.Dimensions.Size,
                ["margin"] = s.Dimensions.Margin,
                ["radius"] = s.Dimensions.Radius,
            },
            ["region"] = new JsonObject
            {
                ["language"] = s.Region.Language,
                ["defaultRegionName"] = s.DefaultRegion?.Name ?? string.Empty,
            },
            ["launcher"] = new JsonObject
            {
                ["enabled"] = launcher.Enabled,
                ["hotkey"] = launcher.EffectiveHotkey,
                ["searchHotkey"] = launcher.EffectiveSearchHotkey,
                ["takeOverSystemHotkeys"] = launcher.TakeOverSystemHotkeys,
                ["searchPlaceholder"] = launcher.SearchPlaceholder ?? string.Empty,
                ["columns"] = launcher.Columns,
                ["height"] = launcher.Height,
                ["gapPercent"] = launcher.GapPercent,
                ["rowGapPercent"] = launcher.RowGapPercent,
                ["cornerRadius"] = launcher.CornerRadius,
                ["useWidgetCornerRadius"] = launcher.UseWidgetCornerRadius,
                ["fileSearch"] = launcher.FileSearch,
                ["autoStartEverything"] = launcher.AutoStartEverything,
                ["recentApps"] = launcher.RecentApps,
                ["spaceShowsRecentLaunches"] = launcher.SpaceShowsRecentLaunches,
                ["spaceRecentLaunchesCount"] = launcher.SpaceRecentLaunchesCount,
                ["sortMode"] = launcher.SortMode.ToString(),
                ["previewBar"] = launcher.PreviewBar,
                ["animateSummon"] = launcher.AnimateSummon,
                ["clipboardHistory"] = launcher.ClipboardHistory,
                ["clipboardRetentionDays"] = launcher.ClipboardRetentionDays,
                ["showNames"] = launcher.ShowNames,
                ["nameLines"] = launcher.NameLines,
                ["useGlobalTheme"] = launcher.UseGlobalTheme,
                ["glassSampleScreen"] = launcher.GlassSampleScreen,
                ["webSearch"] = launcher.WebSearch,
                ["searchEngine"] = launcher.EffectiveSearchEngine,
                ["searchEngineUrl"] = launcher.SearchEngineUrl ?? string.Empty,
                ["webResultCount"] = launcher.WebResultCount,
                ["blockFullscreen"] = launcher.BlockFullscreen,
                ["folder"] = launcher.EffectiveFolder,
            },
            ["general"] = new JsonObject
            {
                ["runOnStartup"] = s.RunOnStartup,
                ["showTrayIcon"] = s.ShowTrayIcon,
                ["fullscreenBehavior"] = (s.FullscreenBehavior ?? FullscreenBehavior.Hide).ToString(),
                ["activeProfile"] = profileService.GetActiveProfile(),
                ["profiles"] = profiles,
                ["hasCompletedOnboarding"] = s.HasCompletedOnboarding || V4MigrationService.IsSentinelCompleted(),
            },
            ["advanced"] = new JsonObject
            {
                ["httpProxy"] = s.HttpProxy ?? "auto",
                ["updateInterval"] = s.UpdateInterval.ToString(),
                ["updateUrl"] = s.EffectiveUpdateUrl,
                ["dataFolder"] = Const.DataFolder,
                ["cacheFolder"] = Const.CacheFolder,
                ["profilesFolder"] = Const.ProfilesFolder,
                ["appVersion"] = appVersion,
                ["lastUpdateStatus"] = s.LastUpdateCheckStatus ?? string.Empty,
            },
        };
    }

    private async Task<JsonNode> ApplySettingsPatchAsync(JsonObject? patch)
    {
        if (patch == null) return BuildSettingsSnapshot();

        var current = appSettingsProvider.Get();
        var theme = current.Theme;
        var layout = current.Layout;
        var dimensions = current.Dimensions;
        var region = current.Region;
        var launcher = current.EffectiveLauncher;
        var runOnStartup = current.RunOnStartup;
        var showTrayIcon = current.ShowTrayIcon;
        var fullscreen = current.FullscreenBehavior;
        var hasCompletedOnboarding = current.HasCompletedOnboarding;
        var httpProxy = current.HttpProxy;
        var updateInterval = current.UpdateInterval;
        var updateUrl = current.UpdateUrl;

        if (patch["theme"] is JsonObject t)
        {
            if (t["themeMode"] is JsonValue modeVal)
            {
                theme = (modeVal.GetValue<string>() ?? string.Empty).ToLowerInvariant() switch
                {
                    "auto" => theme with { AutoTheme = true },
                    "light" => theme with { AutoTheme = false, DarkMode = false },
                    "dark" => theme with { AutoTheme = false, DarkMode = true },
                    "system" => theme with { AutoTheme = false, DarkMode = null },
                    _ => theme,
                };
            }
            else
            {
                if (t.ContainsKey("darkMode"))
                    theme = theme with { DarkMode = t["darkMode"] is JsonValue dmVal ? dmVal.GetValue<bool>() : (bool?)null };
                if (t["autoTheme"] is JsonValue autoVal)
                    theme = theme with { AutoTheme = autoVal.GetValue<bool>() };
            }
            if (t["widgetStyle"] is JsonValue wsVal && Enum.TryParse<WidgetStyle>(wsVal.GetValue<string>(), true, out var ws))
            {
                var mappedSurface = ws switch
                {
                    WidgetStyle.Clear => SurfaceStyle.LiquidGlass,
                    WidgetStyle.Tinted => SurfaceStyle.Tinted,
                    _ => SurfaceStyle.FullColor,
                };
                theme = theme with { WidgetStyle = ws, Surface = mappedSurface };
            }
            if (t["dimWidgets"] is JsonValue dwVal && Enum.TryParse<DimWidgetsMode>(dwVal.GetValue<string>(), true, out var dw))
                theme = theme with { DimWidgets = dw };
            if (t.ContainsKey("hostAccentColor"))
                theme = theme with { AccentColor = t["hostAccentColor"]?.GetValue<string?>() };
            if (t["fontFamily"] is JsonValue ffVal)
                theme = theme with { FontFamily = ffVal.GetValue<string>() };
            if (t["opacityLevel"] is JsonValue opVal)
                theme = theme with { OpacityLevel = opVal.GetValue<double>() };
            if (t["textShadowEnabled"] is JsonValue tsVal)
                theme = theme with { TextShadowEnabled = tsVal.GetValue<bool>() };
            if (t["textShadowStrength"] is JsonValue tssVal)
                theme = theme with { TextShadowStrength = tssVal.GetValue<double>() };
            if (t["fullColorHighlight"] is JsonValue fchVal)
                theme = theme with { FullColorHighlight = Math.Clamp(fchVal.GetValue<double>(), 0.0, 200.0) };
            if (t["tint"] is JsonObject tintObj)
            {
                var curTint = theme.EffectiveTint;
                string? nextColorHex = curTint.ColorHex;
                if (tintObj["clearColor"]?.GetValue<bool>() == true)
                {
                    nextColorHex = null;
                }
                else if (tintObj.ContainsKey("colorHex"))
                {
                    var rawNode = tintObj["colorHex"];
                    var parsed = rawNode == null ? null : rawNode.GetValue<string?>();
                    nextColorHex = string.IsNullOrWhiteSpace(parsed) ? null : parsed.Trim();
                }

                theme = theme with
                {
                    Tint = new TintSettings(
                        ColorHex: nextColorHex,
                        Strength: tintObj["strength"]?.GetValue<double>() ?? curTint.Strength,
                        Enabled: tintObj["enabled"]?.GetValue<bool>() ?? curTint.Enabled).Normalize(),
                };
            }
            if (t.ContainsKey("solidBackgroundDark"))
                theme = theme with { SolidBackgroundDark = t["solidBackgroundDark"]?.GetValue<string?>() };
            if (t.ContainsKey("solidBackgroundLight"))
                theme = theme with { SolidBackgroundLight = t["solidBackgroundLight"]?.GetValue<string?>() };
            if (t["liquidGlass"] is JsonObject lgObj)
            {
                var curGlass = theme.EffectiveLiquidGlass;
                theme = theme with
                {
                    LiquidGlass = (curGlass with
                    {
                        Clarity = lgObj["clarity"]?.GetValue<double>() ?? curGlass.Clarity,
                        FaceOpacity = lgObj["faceOpacity"]?.GetValue<double>() ?? curGlass.FaceOpacity,
                        FaceGain = lgObj["faceGain"]?.GetValue<double>() ?? curGlass.FaceGain,
                        FaceFill = lgObj["faceFill"]?.GetValue<double>() ?? curGlass.FaceFill,
                        RimScale = lgObj["rimScale"]?.GetValue<double>() ?? curGlass.RimScale,
                        HighlightScale = lgObj["highlightScale"]?.GetValue<double>() ?? curGlass.HighlightScale,
                        RingScale = lgObj["ringScale"]?.GetValue<double>() ?? curGlass.RingScale,
                        EdgeBias = lgObj["edgeBias"]?.GetValue<double>() ?? curGlass.EdgeBias,
                        ArcSpread = lgObj["arcSpread"]?.GetValue<double>() ?? curGlass.ArcSpread,
                        LiveSampling = lgObj["liveSampling"]?.GetValue<bool>() ?? curGlass.LiveSampling,
                        LiveSamplingInterval = lgObj["liveSamplingInterval"]?.GetValue<int>() ?? curGlass.LiveSamplingInterval,
                        BackdropClarity = lgObj["backdropClarity"]?.GetValue<double>() ?? curGlass.BackdropClarity,
                        RefractionStrength = lgObj["refractionStrength"]?.GetValue<double>() ?? curGlass.RefractionStrength,
                        LensHeight = lgObj["lensHeight"]?.GetValue<double>() ?? curGlass.LensHeight,
                        ChromaticDispersion = lgObj["chromaticDispersion"]?.GetValue<double>() ?? curGlass.ChromaticDispersion,
                        EdgeBlurScale = lgObj["edgeBlurScale"]?.GetValue<double>() ?? curGlass.EdgeBlurScale,
                    }).Normalize(),
                };
            }
        }

        var focusLink = current.FocusLink ?? FocusLinkSettings.CreateDefault(theme.DarkMode, theme.AutoTheme);
        if (patch["theme"] is JsonObject tFocus && tFocus["focusLink"] is JsonObject flObj)
        {
            SurfaceStyle? ParseSurfaceOpt(string? raw) =>
                string.IsNullOrWhiteSpace(raw) || string.Equals(raw, "Follow", StringComparison.OrdinalIgnoreCase)
                    ? null
                    : Enum.TryParse<SurfaceStyle>(raw, true, out var parsed) ? parsed : null;

            string[]? parsedWhitelist = focusLink.Whitelist;
            if (flObj["whitelist"] is JsonArray wlArr)
            {
                var dedup = new List<string>();
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var item in wlArr)
                {
                    var raw = item?.GetValue<string>()?.Trim();
                    if (string.IsNullOrWhiteSpace(raw)) continue;
                    if (raw.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                        raw = raw[..^4];
                    if (raw.Length > 0 && seen.Add(raw))
                        dedup.Add(raw);
                }
                parsedWhitelist = dedup.ToArray();
            }

            focusLink = focusLink with
            {
                Enabled = flObj["enabled"]?.GetValue<bool>() ?? focusLink.Enabled,
                SwitchDelayMs = Math.Clamp(flObj["switchDelayMs"]?.GetValue<int>() ?? focusLink.EffectiveSwitchDelayMs, 0, 1000),
                FocusedSurface = flObj.ContainsKey("focusedSurface") ? ParseSurfaceOpt(flObj["focusedSurface"]?.GetValue<string?>()) : focusLink.FocusedSurface,
                UnfocusedSurface = flObj.ContainsKey("unfocusedSurface") ? ParseSurfaceOpt(flObj["unfocusedSurface"]?.GetValue<string?>()) : focusLink.UnfocusedSurface,
                Whitelist = parsedWhitelist,
            };
        }

        if (patch["layout"] is JsonObject l)
        {
            layout = layout with
            {
                GridMode = l["gridMode"] is JsonValue gm && Enum.TryParse<GridMode>(gm.GetValue<string>(), true, out var parsedGm) ? parsedGm : layout.GridMode,
                SnapSize = l["snapSize"]?.GetValue<bool>() ?? layout.SnapSize,
                LockSize = l["lockSize"]?.GetValue<bool>() ?? layout.LockSize,
                SnapPosition = l["snapPosition"]?.GetValue<bool>() ?? layout.SnapPosition,
                LockPosition = l["lockPosition"]?.GetValue<bool>() ?? layout.LockPosition,
                ProhibitOverlap = l["prohibitOverlap"]?.GetValue<bool>() ?? layout.ProhibitOverlap,
            };
        }

        if (patch["dimensions"] is JsonObject d)
        {
            dimensions = dimensions with
            {
                Size = Math.Clamp(d["size"]?.GetValue<int>() ?? dimensions.Size, 40, 140),
                Margin = Math.Clamp(d["margin"]?.GetValue<int>() ?? dimensions.Margin, 0, 48),
                Radius = Math.Clamp(d["radius"]?.GetValue<int>() ?? dimensions.Radius, 0, 64),
            };
        }

        if (patch["region"] is JsonObject r && r["language"] is JsonValue langVal)
        {
            region = region with { Language = langVal.GetValue<string>() };
        }

        if (patch["launcher"] is JsonObject ln)
        {
            launcher = (launcher with
            {
                Enabled = ln["enabled"]?.GetValue<bool>() ?? launcher.Enabled,
                Hotkey = ln["hotkey"] is JsonValue hk ? hk.GetValue<string>() : launcher.Hotkey,
                SearchHotkey = ln["searchHotkey"] is JsonValue shk ? shk.GetValue<string>() : launcher.SearchHotkey,
                TakeOverSystemHotkeys = ln["takeOverSystemHotkeys"]?.GetValue<bool>() ?? launcher.TakeOverSystemHotkeys,
                SearchPlaceholder = ln.ContainsKey("searchPlaceholder") ? ln["searchPlaceholder"]?.GetValue<string?>() : launcher.SearchPlaceholder,
                Columns = ln["columns"]?.GetValue<int>() ?? launcher.Columns,
                Height = ln["height"]?.GetValue<int>() ?? launcher.Height,
                GapPercent = ln["gapPercent"]?.GetValue<int>() ?? launcher.GapPercent,
                RowGapPercent = ln["rowGapPercent"]?.GetValue<int>() ?? launcher.RowGapPercent,
                CornerRadius = ln["cornerRadius"]?.GetValue<int>() ?? launcher.CornerRadius,
                UseWidgetCornerRadius = ln["useWidgetCornerRadius"]?.GetValue<bool>() ?? launcher.UseWidgetCornerRadius,
                FileSearch = ln["fileSearch"]?.GetValue<bool>() ?? launcher.FileSearch,
                AutoStartEverything = ln["autoStartEverything"]?.GetValue<bool>() ?? launcher.AutoStartEverything,
                RecentApps = ln["recentApps"]?.GetValue<bool>() ?? launcher.RecentApps,
                SpaceShowsRecentLaunches = ln["spaceShowsRecentLaunches"]?.GetValue<bool>() ?? launcher.SpaceShowsRecentLaunches,
                SpaceRecentLaunchesCount = ln["spaceRecentLaunchesCount"]?.GetValue<int>() ?? launcher.SpaceRecentLaunchesCount,
                SortMode = ln["sortMode"] is JsonValue sm && Enum.TryParse<LauncherSortMode>(sm.GetValue<string>(), true, out var parsedSm) ? parsedSm : launcher.SortMode,
                PreviewBar = ln["previewBar"]?.GetValue<bool>() ?? launcher.PreviewBar,
                AnimateSummon = ln["animateSummon"]?.GetValue<bool>() ?? launcher.AnimateSummon,
                ClipboardHistory = ln["clipboardHistory"]?.GetValue<bool>() ?? launcher.ClipboardHistory,
                ClipboardRetentionDays = ln["clipboardRetentionDays"]?.GetValue<int>() ?? launcher.ClipboardRetentionDays,
                ShowNames = ln["showNames"]?.GetValue<bool>() ?? launcher.ShowNames,
                NameLines = ln["nameLines"]?.GetValue<int>() ?? launcher.NameLines,
                UseGlobalTheme = ln["useGlobalTheme"]?.GetValue<bool>() ?? launcher.UseGlobalTheme,
                GlassSampleScreen = ln["glassSampleScreen"]?.GetValue<bool>() ?? launcher.GlassSampleScreen,
                WebSearch = ln["webSearch"]?.GetValue<bool>() ?? launcher.WebSearch,
                SearchEngine = ln["searchEngine"] is JsonValue se ? se.GetValue<string>() : launcher.SearchEngine,
                SearchEngineUrl = ln.ContainsKey("searchEngineUrl") ? ln["searchEngineUrl"]?.GetValue<string?>() : launcher.SearchEngineUrl,
                WebResultCount = ln["webResultCount"]?.GetValue<int>() ?? launcher.WebResultCount,
                BlockFullscreen = ln["blockFullscreen"]?.GetValue<bool>() ?? launcher.BlockFullscreen,
            }).Normalize();
        }

        if (patch["general"] is JsonObject g)
        {
            if (g["runOnStartup"] is JsonValue ros) runOnStartup = ros.GetValue<bool>();
            if (g["showTrayIcon"] is JsonValue sti) showTrayIcon = sti.GetValue<bool>();
            if (g["fullscreenBehavior"] is JsonValue fb && Enum.TryParse<FullscreenBehavior>(fb.GetValue<string>(), true, out var parsedFb))
                fullscreen = parsedFb;
            if (g["hasCompletedOnboarding"] is JsonValue hco)
            {
                hasCompletedOnboarding = hco.GetValue<bool>();
                if (hasCompletedOnboarding)
                    V4MigrationService.MarkSentinelCompleted();
            }
        }

        if (patch["advanced"] is JsonObject adv)
        {
            if (adv["httpProxy"] is JsonValue hp)
                httpProxy = hp.GetValue<string>();
            if (adv["updateInterval"] is JsonValue ui && Enum.TryParse<UpdateCheckInterval>(ui.GetValue<string>(), true, out var parsedUi))
                updateInterval = parsedUi;
            if (adv.ContainsKey("updateUrl"))
                updateUrl = adv["updateUrl"]?.GetValue<string?>();
        }

        var normalizedTheme = theme.NormalizeForSurface();
        var updated = current.WithThemeForSurface(normalizedTheme.EffectiveSurface, normalizedTheme) with
        {
            Theme = normalizedTheme,
            FocusLink = focusLink,
            Layout = layout,
            Dimensions = dimensions,
            Region = region,
            Launcher = launcher,
            RunOnStartup = runOnStartup,
            ShowTrayIcon = showTrayIcon,
            FullscreenBehavior = fullscreen,
            HasCompletedOnboarding = hasCompletedOnboarding,
            HttpProxy = httpProxy,
            UpdateInterval = updateInterval,
            UpdateUrl = updateUrl,
        };

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            appSettingsProvider.Save(updated);
            if (!string.Equals(current.Region.Language, updated.Region.Language, StringComparison.OrdinalIgnoreCase))
            {
                localeService.SetCulture(updated.Region.Language);
            }
            themeService.Apply(updated);
        });

        return BuildSettingsSnapshot();
    }

    /// <summary>
    /// Manual "check for updates" action triggered from the settings shell (About page).
    /// Queries the configured update source with the current proxy settings, persists the
    /// outcome summary so the status badge refreshes, and opens the update popup when a
    /// newer release is found.
    /// </summary>
    private async Task<JsonNode> CheckForUpdatesForShellAsync()
    {
        var (info, result) = await updateService.CheckForUpdatesDetailedAsync(isManual: true).ConfigureAwait(false);
        if (result == UpdateCheckResult.UpdateAvailable && info != null)
        {
            await Dispatcher.UIThread.InvokeAsync(() => new global::DeskCanvas.Views.UpdatePopup(info, updateService).Show());
        }

        return new JsonObject
        {
            ["status"] = result.ToString(),
            ["latestVersion"] = info?.Version.ToString() ?? string.Empty,
            ["settings"] = BuildSettingsSnapshot(),
        };
    }

}
