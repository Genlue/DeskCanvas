using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media;
using Avalonia.Styling;
using DeskCanvas.Core.Models.Settings;

namespace DeskCanvas.Services;

/// <summary>
/// Centralizes application-level and window-level theme resource updates so ThemeService and FocusThemeCoordinator
/// stay focused on resolving the active theme. The resource keys intentionally mirror Avalonia Fluent keys.
/// </summary>
public static class ThemeResourceHelper
{
    public static readonly Uri BaseAppUri = new("avares://DeskCanvas/");
    public const string ColorfulResourcesUri = "avares://DeskCanvas/Styles/ColorfulResources.axaml";
    public const string MonochromeBlackWhiteUri = "avares://DeskCanvas/Styles/MonochromeBlackWhite.axaml";
    public const string MonochromeBackgroundUri = "avares://DeskCanvas/Styles/MonochromeBackground.axaml";
    public const string MonochromeAccentUri = "avares://DeskCanvas/Styles/Monochrome.axaml";

    private static readonly string[] DarkAccentKeys =
        ["SystemAccentColorDark1", "SystemAccentColorDark2", "SystemAccentColorDark3"];

    private static readonly string[] LightAccentKeys =
        ["SystemAccentColorLight1", "SystemAccentColorLight2", "SystemAccentColorLight3"];

    public static readonly string[] AccentOverrideKeys =
    [
        "SystemAccentColor", .. DarkAccentKeys, .. LightAccentKeys,
        "MonochromeInkColor", "MonochromeBorderColor", "MonochromeDialColor", "MonochromeContrastColor",
        "WidgetTintBrush"
    ];

    private static readonly string[] ComponentSemanticKeys =
    [
        "WidgetBackground",
        "WidgetForeground",
        "WidgetCardBorderBrush",
        "CalendarHeaderBrush",
        "CalendarTodayBrush",
        "CalendarCardBackground",
        "ClockHandBrush",
        "ClockSecondHandBrush",
        "ClockCenterPinBrush",
        "ClockCardBackground",
        "ClockAnalogIIICardBackground",
        "ClockAnalogIVCardBackground",
        "FlipClockCardBackground",
        "ClockDigitalCardBackground",
        "ClockDigitalTimeBrush",
        "ClockDigitalDateBrush",
        "ClockDialBackgroundBrush",
        "ClockOpaqueDialBackgroundBrush",
        "ClockStrokesBrush",
        "FlipClockTopFlapBrush",
        "FlipClockBottomFlapBrush",
        "FlipClockFlapBorderBrush",
        "FlipClockCreaseBrush",
        "FlipClockHingeBrush",
        "RemindersCardBackground",
        "RemindersBadgeBrush",
        "RemindersCheckBrush",
        "RemindersDotOrange",
        "RemindersDotRed",
        "RemindersDotBlue",
        "RemindersDotPurple",
        "NotesCardBackground",
        "NotesAccentBrush",
        "NotesPaperBackground",
        "NotesTextBrush",
        "NotesTitleForegroundBrush",
        "NotesDividerBrush",
        "NotesUpdatedBrush",
        "MusicCardBackground",
        "MusicAccentBrush",
        "MusicScrubberTrackBrush",
        "MusicPlayButtonBackgroundBrush",
        "MusicPlayButtonHoverBrush",
        "MusicCoverPlaceholderBrush",
        "MusicCoverBorderBrush",
        "PomodoroCardBackground",
        "PomodoroPillBackgroundBrush",
        "PomodoroPillBorderBrush",
        "PomodoroButtonBackgroundBrush",
        "PomodoroButtonHoverBrush",
        "HitokotoCardBackground",
        "HitokotoWatermarkBrush",
        "HitokotoQuoteBrush",
        "HitokotoAuthorBrush",
        "HitokotoPillBackgroundBrush",
        "HitokotoPillBorderBrush",
        "HitokotoPillForegroundBrush",
        "HitokotoButtonHoverBrush",
        "HitokotoButtonPressedBrush",
        "BatteriesCardBackground",
        "BatteriesTrackBrush",
        "BatteriesIconBrush",
        "BatteriesTextBrush",
        "BatteriesNormalBrush",
        "BatteriesChargingBrush",
        "BatteriesWarningBrush",
        "BatteriesCriticalBrush",
        "MonitorCardBackground",
        "MonitorTrackBrush",
        "MonitorCpuBrush",
        "MonitorRamBrush",
        "MonitorDiskBrush",
        "MonitorNetBrush",
        "MonitorBatteryBrush",
        "StorageCardBackground",
        "StorageSubCardBackground",
        "StorageSubCardBorderBrush",
        "StorageTrackBackground",
        "StorageBadgeBackground",
        "StorageSystemBrush",
        "StorageAppsBrush",
        "StorageDocsBrush",
        "StorageMediaBrush",
        "StorageRemovableBrush",
        "StorageWarningBrush",
        "StorageCriticalBrush",
        "FoldersCardBackground",
        "FolderAccentBrush",
        "TranslatorCardBackground",
        "TranslateCardBackground",
        "TranslateAccentBrush",
        "TranslatorInputBackground",
        "TranslatorOutputBackground",
        "TranslatorOutputBorderBrush",
        "CalculatorCardBackground",
        "CalculatorDisplayBackground",
        "CalculatorAccentBrush",
        "CalculatorNumButtonBackground",
        "CalculatorFuncButtonBackground",
        "CalculatorOpButtonBackground",
        "ClipboardCardBackground",
        "ClipboardItemCardBackground",
        "ClipboardItemCardHoverBackground",
        "ClipboardBadgeTextBgBrush",
        "ClipboardBadgeTextBrush",
        "ClipboardBadgeCodeBgBrush",
        "ClipboardBadgeCodeBrush",
        "ClipboardBadgeLinkBgBrush",
        "ClipboardBadgeLinkBrush",
        "ClipboardBadgeFileBgBrush",
        "ClipboardBadgeFileBrush",
        "ControlCenterCardBackground",
        "ControlCenterCapsuleBackground",
        "ControlCenterBadgeInactiveBackground",
        "MapCardBackground",
        "MapFloatingButtonBackground",
        "ProgressCardBackground",
        "ProgressMoveBrush",
        "ProgressExerciseBrush",
        "ProgressStandBrush",
        "SearchCardBackground",
        "SearchMagnifierBrush",
        "SearchPillBackground",
        "SearchPillBorderBrush",
        "SearchEngineButtonBackground",
        "SearchDockButtonBackground",
        "SearchButtonBrush",
        "WeatherCardBackground",
        "WeatherForegroundBrush",
        "WeatherIconBrush",
        "WeatherGaugeBrush",
        "WeatherTempBarBrush",
        "MacosTealBrush",
        "TimetableCardBackground",
        "HabitsCardBackground",
        "AccentContrastColor",
        "AccentContrastForegroundBrush",
        "SystemControlForegroundAccentBrush",
        "SystemControlHighlightAccentBrush"
    ];

    public static Color ParseColor(string value, string fallback)
        => Color.TryParse(value, out var color) ? color : Color.Parse(fallback);

    public static void ApplyAccent(Color accent, Color? light = null, Color? dark = null) =>
        ApplyAccent(Application.Current!.Resources, accent, light, dark);

    public static void ApplyAccent(IResourceDictionary resources, Color accent, Color? light = null, Color? dark = null)
    {
        var lightShade = light ?? accent;
        var darkShade = dark ?? accent;

        resources["SystemAccentColor"] = accent;
        foreach (var key in DarkAccentKeys)
            resources[key] = darkShade;
        foreach (var key in LightAccentKeys)
            resources[key] = lightShade;
    }

    public static void ClearAccentOverrides() =>
        ClearAccentOverrides(Application.Current!.Resources);

    public static void ClearAccentOverrides(IResourceDictionary resources)
    {
        foreach (var key in AccentOverrideKeys)
            resources.Remove(key);
    }

    public static void ClearDirectComponentColorOverrides(IResourceDictionary resources)
    {
        foreach (var key in ComponentSemanticKeys)
            resources.Remove(key);
    }

    // ---- scope card resources (single source of truth) --------------------------------------

    /// <summary>
    /// The card-material keys the material style dictionaries resolve through
    /// <c>DynamicResource</c>: <c>BackgroundOpacity</c> (the coating alpha) and
    /// <c>SolidBackgroundDark/Light</c> (the 纯色 card colours). Applied at application
    /// level for the live theme — the one theme the uniform 失焦自动切换 switch and the
    /// settings page's theme buttons both land on.
    /// <para>
    /// <paramref name="theme"/> is expected to be the theme already resolved for rendering
    /// (i.e. with 跟随强调色 baked in by <see cref="AccentPalette"/>); writing the stored pair
    /// here instead would make the 纯色 card disagree with the liquid-glass coating, which
    /// reads the same derived value off the material record.
    /// </para>
    /// </summary>
    public static void WriteScopeCardResources(IResourceDictionary resources, Theme theme)
    {
        resources["BackgroundOpacity"] = theme.IsColorful ? 1.0 : theme.OpacityLevel;

        resources["SolidBackgroundDark"] = theme.IsColorful
            ? Color.Parse("#1C1C1E")
            : ParseColor(theme.EffectiveSolidBackgroundDark, Theme.DefaultSolidBackgroundDark);
        resources["SolidBackgroundLight"] = theme.IsColorful
            ? Color.Parse("#FFFFFF")
            : ParseColor(theme.EffectiveSolidBackgroundLight, Theme.DefaultSolidBackgroundLight);
    }

    public static void SwitchStyle(StyleInclude style, bool enable)
    {
        var styles = Application.Current!.Styles;
        if (enable && !styles.Contains(style))
            styles.Add(style);
        else if (!enable && styles.Contains(style))
            styles.Remove(style);
    }

    /// <summary>
    /// Applies the computed accent ramp to the target resource dictionary under the Normal color policy.
    /// Colorful policy strictly forbids calling ApplyAccentRamp and will clear overrides immediately.
    /// <para>
    /// 强调色偏移 shifts the <b>effective</b> accent: the manual colour when one is stored,
    /// otherwise the live OS accent. The no-manual-colour path therefore can no longer just clear
    /// its overrides — with a shift &gt; 0 there is a colour to write, and Fluent's own unshifted
    /// accent is exactly what the user asked to move away from. At 0% (and with no manual colour)
    /// the clear is kept byte-for-byte, so existing settings files look untouched.
    /// </para>
    /// <para>
    /// 黑白 is deliberately exempt: its accent is pure white/black by definition, and shifting
    /// either endpoint is a no-op that would only muddy the "strictly achromatic" contract.
    /// 背景色 needs no special case — it consumes the theme's already-baked background pair.
    /// </para>
    /// </summary>
    public static void ApplyAccentRamp(IResourceDictionary resources, Theme theme, bool isDarkVariant)
    {
        if (theme.IsColorful)
        {
            ClearAccentOverrides(resources);
            return;
        }

        ApplyAdaptiveMonochromeInk(resources, isDarkVariant, WallpaperThemeService.LatestPalette);
    }

    private static readonly string[] TintTokenKeys =
    [
        "WidgetTintColor",
        "WidgetTintBrush",
        "WidgetTintSecondaryColor",
        "WidgetTintSecondaryBrush",
        "WidgetTintTertiaryBrush",
        "WidgetTintAccentColor",
        "WidgetTintAccentBrush",
        "WidgetTintOnAccentBrush",
        "WidgetTintFillBrush",
        "WidgetTintFillStrongBrush",
        "WidgetTintDividerBrush",
        "WidgetTintSurfaceTintColor",
        "WidgetTintRimColor",
    ];

    /// <summary>
    /// Optical parameters for macOS 26/27 Tinted Liquid Glass: clamped body wash, chromatic specular rim,
    /// and gentle backdrop saturation attenuation so the refracted wallpaper harmonizes with the chosen hue.
    /// </summary>
    public readonly record struct TintedGlassRecipe(
        Color SurfaceTint,
        float SurfaceTintAlpha,
        Color RimColor,
        float RimAlpha,
        float SaturationScale);

    /// <summary>
    /// Resolves the base tint hue: uses the user's explicit hex when set, otherwise automatically derives
    /// the dominant chromatic hue from the desktop wallpaper (falling back to a neutral cool slate on
    /// near-grayscale wallpapers).
    /// </summary>
    public static Color ResolveEffectiveTintBaseColor(string? tintColorHex, WallpaperPalette palette)
    {
        if (!string.IsNullOrWhiteSpace(tintColorHex)
            && !string.Equals(tintColorHex.Trim(), "auto", StringComparison.OrdinalIgnoreCase)
            && Color.TryParse(tintColorHex.Trim(), out var parsed))
        {
            return parsed;
        }

        RgbToHsl(palette.DominantColor, out _, out double domS, out _);
        return domS >= 0.08 ? palette.DominantColor : Color.FromRgb(110, 143, 184); // #6E8FB8 cool slate fallback
    }

    /// <summary>
    /// Computes clamped Light/Dark tinted glass optical parameters so refraction and specular depth survive
    /// at every user-selected tint hue and strength (0..1).
    /// </summary>
    public static TintedGlassRecipe ComputeTintedGlassRecipe(Color baseTint, double strength, bool isDark)
    {
        var t = (float)Math.Clamp(double.IsFinite(strength) ? strength : TintSettings.DefaultStrength, 0.0, 1.0);
        RgbToHsl(baseTint, out double h, out double s, out _);

        if (isDark)
        {
            var bodySat = Math.Clamp(s, 0.24, 0.68);
            var bodyLum = Math.Clamp(0.24 - t * 0.06, 0.16, 0.38);
            var surfaceTint = HslToRgb(h, bodySat, bodyLum);
            var surfaceAlpha = 0.18f + t * 0.30f; // 0.18..0.48
            var rimColor = HslToRgb(h, Math.Clamp(s, 0.34, 0.82), 0.68);
            var rimAlpha = 0.18f + t * 0.20f; // 0.18..0.38
            var satScale = 0.92f - t * 0.24f; // 0.92..0.68
            return new TintedGlassRecipe(surfaceTint, surfaceAlpha, rimColor, rimAlpha, satScale);
        }
        else
        {
            var bodySat = Math.Clamp(s, 0.20, 0.60);
            var bodyLum = Math.Clamp(0.76 - t * 0.10, 0.62, 0.88);
            var surfaceTint = HslToRgb(h, bodySat, bodyLum);
            var surfaceAlpha = 0.14f + t * 0.24f; // 0.14..0.38
            var rimColor = HslToRgb(h, Math.Clamp(s, 0.30, 0.78), 0.88);
            var rimAlpha = 0.16f + t * 0.18f; // 0.16..0.34
            var satScale = 0.95f - t * 0.23f; // 0.95..0.72
            return new TintedGlassRecipe(surfaceTint, surfaceAlpha, rimColor, rimAlpha, satScale);
        }
    }

    public static void ClearTintTokens(IResourceDictionary resources)
    {
        foreach (var key in TintTokenKeys)
            resources.Remove(key);
    }

    /// <summary>
    /// Applies widget foreground/monochrome slots and hierarchical WCAG-clamped tint tokens for a resolved profile.
    /// </summary>
    public static void ApplyAccentRamp(IResourceDictionary resources, ResolvedThemeProfile profile, bool isDarkVariant)
    {
        resources["WidgetTextOpacity"] = profile.WidgetTextOpacity;
        resources["WidgetIsDimmed"] = profile.IsDimmed;
        resources["WidgetTintStrength"] = profile.TintStrength;

        if (profile.ColorPolicy == ThemeColorPolicy.ColorfulFixed)
        {
            ClearTintTokens(resources);
            ClearAccentOverrides(resources);
            return;
        }

        var palette = WallpaperThemeService.LatestPalette;

        if (profile.ColorPolicy == ThemeColorPolicy.TintedReserved)
        {
            var baseTint = ResolveEffectiveTintBaseColor(profile.TintColorHex, palette);
            var strength = Math.Clamp(double.IsFinite(profile.TintStrength) ? profile.TintStrength : TintSettings.DefaultStrength, 0.0, 1.0);
            var recipe = ComputeTintedGlassRecipe(baseTint, strength, isDarkVariant);

            RgbToHsl(baseTint, out double th, out double ts, out _);

            // Primary ink: luminous, WCAG-safe tint-harmonized ink that stays crisp over tinted glass.
            var primarySat = Math.Clamp(ts * (0.18 + strength * 0.24), 0.06, 0.34);
            var primaryLum = isDarkVariant
                ? Math.Clamp(0.95 - strength * 0.05, 0.88, 0.96)
                : Math.Clamp(0.96 - strength * 0.06, 0.88, 0.96);
            var primaryInk = LerpColor(Color.FromRgb(252, 253, 255), HslToRgb(th, primarySat, primaryLum), 0.35 + strength * 0.65);

            // Accent ink: vivid, luminous chromatic anchor for progress rings, active pills, badges, and headers.
            var accentSat = Math.Clamp(Math.Max(ts, 0.45), 0.45, 0.90);
            var accentLum = isDarkVariant ? 0.72 : 0.68;
            var accentColor = LerpColor(primaryInk, HslToRgb(th, accentSat, accentLum), 0.35 + strength * 0.65);

            // Contrast ink on top of solid Accent pills/badges.
            var accentLuma = (0.299 * accentColor.R + 0.587 * accentColor.G + 0.114 * accentColor.B) / 255.0;
            var onAccentColor = accentLuma > 0.62 ? Color.FromRgb(20, 22, 26) : Colors.White;

            var secondaryColor = Color.FromArgb(190, primaryInk.R, primaryInk.G, primaryInk.B);
            var tertiaryColor = Color.FromArgb(132, primaryInk.R, primaryInk.G, primaryInk.B);
            var dividerColor = Color.FromArgb(58, primaryInk.R, primaryInk.G, primaryInk.B);

            var fillBase = LerpColor(primaryInk, accentColor, 0.45);
            var fillAlpha = (byte)Math.Clamp((int)Math.Round((0.15 + strength * 0.09) * 255.0), 32, 68);
            var fillStrongAlpha = (byte)Math.Clamp((int)Math.Round((0.24 + strength * 0.14) * 255.0), 54, 102);

            resources["WidgetTintColor"] = primaryInk;
            resources["WidgetTintBrush"] = new SolidColorBrush(primaryInk);
            resources["WidgetTintSecondaryColor"] = secondaryColor;
            resources["WidgetTintSecondaryBrush"] = new SolidColorBrush(secondaryColor);
            resources["WidgetTintTertiaryBrush"] = new SolidColorBrush(tertiaryColor);
            resources["WidgetTintAccentColor"] = accentColor;
            resources["WidgetTintAccentBrush"] = new SolidColorBrush(accentColor);
            resources["WidgetTintOnAccentBrush"] = new SolidColorBrush(onAccentColor);
            resources["WidgetTintFillBrush"] = new SolidColorBrush(Color.FromArgb(fillAlpha, fillBase.R, fillBase.G, fillBase.B));
            resources["WidgetTintFillStrongBrush"] = new SolidColorBrush(Color.FromArgb(fillStrongAlpha, fillBase.R, fillBase.G, fillBase.B));
            resources["WidgetTintDividerBrush"] = new SolidColorBrush(dividerColor);
            resources["WidgetTintSurfaceTintColor"] = recipe.SurfaceTint;
            resources["WidgetTintRimColor"] = recipe.RimColor;

            ApplyAdaptiveMonochromeInk(resources, isDarkVariant, palette, baseTint, strength);
            return;
        }

        ClearTintTokens(resources);
        ApplyAdaptiveMonochromeInk(resources, isDarkVariant, palette, null, 0.0);
    }

    /// <summary>
    /// Computes macOS 26/27 adaptive Clear/Dimmed monochrome ink from the unified desktop wallpaper,
    /// and applies the Tinted (色调) ink harmony when Tinted mode is active:
    /// - Light Clear: crisp luminous white with a very subtle wallpaper-harmonized undertone (8–18%).
    /// - Dark Clear: pure luminous pearl white with a barely perceptible wallpaper whisper (8%).
    /// - Tinted mode: keeps ink luminous and WCAG-readable while harmonizing toward <paramref name="tintColor"/>.
    /// </summary>
    private static void ApplyAdaptiveMonochromeInk(
        IResourceDictionary resources,
        bool isDarkVariant,
        WallpaperPalette palette,
        Color? tintColor = null,
        double tintStrength = 0.0)
    {
        var (lightInk, lightBorder, lightContrast) = ComputeAdaptiveGlassInk(palette, isDarkVariant: false);
        var (darkInk, darkBorder, darkContrast) = ComputeAdaptiveGlassInk(palette, isDarkVariant: true);

        if (tintColor is { } tint && tintStrength > 0.001)
        {
            double mix = Math.Clamp(tintStrength, 0.0, 1.0);
            RgbToHsl(tint, out double th, out double ts, out _);
            var lightTintTarget = HslToRgb(th, Math.Clamp(ts * 0.42, 0.12, 0.36), 0.90);
            var darkTintTarget = HslToRgb(th, Math.Clamp(ts * 0.38, 0.10, 0.32), 0.92);
            lightInk = LerpColor(lightInk, lightTintTarget, 0.35 + mix * 0.55);
            darkInk = LerpColor(darkInk, darkTintTarget, 0.35 + mix * 0.50);
            var rimAccent = HslToRgb(th, Math.Clamp(ts, 0.30, 0.78), isDarkVariant ? 0.70 : 0.86);
            lightBorder = Color.FromArgb((byte)(58 + (int)(mix * 36)), rimAccent.R, rimAccent.G, rimAccent.B);
            darkBorder = Color.FromArgb((byte)(62 + (int)(mix * 38)), rimAccent.R, rimAccent.G, rimAccent.B);
        }

        var activeInk = isDarkVariant ? darkInk : lightInk;
        var activeBorder = isDarkVariant ? darkBorder : lightBorder;
        var activeContrast = isDarkVariant ? darkContrast : lightContrast;

        resources["MonochromeInkColor"] = activeInk;
        resources["MonochromeBorderColor"] = activeBorder;
        resources["MonochromeDialColor"] = activeInk;
        resources["MonochromeContrastColor"] = activeContrast;

        ApplyAccent(
            resources,
            activeInk,
            dark: lightInk,
            light: darkInk);
    }

    public static (Color Ink, Color Border, Color Contrast) ComputeAdaptiveGlassInk(WallpaperPalette palette, bool isDarkVariant)
    {
        RgbToHsl(palette.DominantColor, out double h, out double s, out _);
        bool hasChroma = s >= 0.08;

        if (isDarkVariant)
        {
            // Smoky dark glass: crisp luminous white with a subtle (8%) wallpaper highlight whisper.
            Color tintHighlight = hasChroma
                ? HslToRgb(h, Math.Clamp(s * 0.30, 0.06, 0.18), 0.94)
                : Color.FromRgb(248, 250, 252);
            Color darkInk = LerpColor(Color.FromRgb(252, 253, 255), tintHighlight, 0.08);
            Color darkBorder = Color.FromArgb(48, 255, 255, 255);
            return (darkInk, darkBorder, Color.FromRgb(22, 24, 28));
        }

        // Light liquid glass (over subtly darkened glass surface):
        // Predominantly crisp luminous white with only a light, refined wallpaper undertone
        // so text never looks muddy or heavily dyed by the wallpaper.
        Color softWallpaperTint = hasChroma
            ? HslToRgb(h, Math.Clamp(s * 0.26, 0.06, 0.18), 0.84)
            : Color.FromRgb(236, 240, 246);

        double luma01 = Math.Clamp(palette.AverageLuma / 255.0, 0.0, 1.0);
        double shift = Math.Clamp(0.08 + luma01 * 0.10, 0.08, 0.18);
        Color lightInk = LerpColor(Color.FromRgb(252, 253, 255), softWallpaperTint, shift);
        Color lightBorder = Color.FromArgb(52, 255, 255, 255);
        double inkLuma = (299 * lightInk.R + 587 * lightInk.G + 114 * lightInk.B) / 1000.0;
        Color lightContrast = inkLuma > 152.0 ? Color.FromRgb(24, 28, 34) : Colors.White;
        return (lightInk, lightBorder, lightContrast);
    }

    private static Color LerpColor(Color a, Color b, double t)
    {
        t = Math.Clamp(t, 0.0, 1.0);
        byte r = (byte)Math.Clamp(Math.Round(a.R + (b.R - a.R) * t), 0, 255);
        byte g = (byte)Math.Clamp(Math.Round(a.G + (b.G - a.G) * t), 0, 255);
        byte bl = (byte)Math.Clamp(Math.Round(a.B + (b.B - a.B) * t), 0, 255);
        return Color.FromRgb(r, g, bl);
    }

    private static void RgbToHsl(Color c, out double h, out double s, out double l)
    {
        double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b));
        double min = Math.Min(r, Math.Min(g, b));
        double d = max - min;
        l = (max + min) * 0.5;
        if (d < 1e-6)
        {
            h = 0;
            s = 0;
            return;
        }
        s = l > 0.5 ? d / (2.0 - max - min) : d / (max + min);
        if (max == r) h = ((g - b) / d + (g < b ? 6.0 : 0.0)) / 6.0;
        else if (max == g) h = ((b - r) / d + 2.0) / 6.0;
        else h = ((r - g) / d + 4.0) / 6.0;
    }

    private static Color HslToRgb(double h, double s, double l)
    {
        if (s < 1e-6)
        {
            byte v = (byte)Math.Clamp(Math.Round(l * 255.0), 0, 255);
            return Color.FromRgb(v, v, v);
        }
        double q = l < 0.5 ? l * (1.0 + s) : l + s - l * s;
        double p = 2.0 * l - q;
        static double HueToRgb(double p, double q, double t)
        {
            if (t < 0) t += 1;
            if (t > 1) t -= 1;
            if (t < 1.0 / 6.0) return p + (q - p) * 6.0 * t;
            if (t < 0.5) return q;
            if (t < 2.0 / 3.0) return p + (q - p) * (2.0 / 3.0 - t) * 6.0;
            return p;
        }
        byte r = (byte)Math.Clamp(Math.Round(HueToRgb(p, q, h + 1.0 / 3.0) * 255.0), 0, 255);
        byte g = (byte)Math.Clamp(Math.Round(HueToRgb(p, q, h) * 255.0), 0, 255);
        byte b = (byte)Math.Clamp(Math.Round(HueToRgb(p, q, h - 1.0 / 3.0) * 255.0), 0, 255);
        return Color.FromRgb(r, g, b);
    }

    /// <summary>
    /// Applies the monochrome (Clear / Dimmed / TintedReserved) color scope to a window.
    /// </summary>
    public static void ApplyNormalColorScope(Window window, ResolvedThemeProfile profile, bool isDarkVariant)
    {
        RemoveColorfulResourcesInclude(window);
        window.Resources.Remove("ColorfulActive");
        ClearDirectComponentColorOverrides(window.Resources);
        ClearAccentOverrides(window.Resources);

        ApplyAccentRamp(window.Resources, profile, isDarkVariant);
        SyncMonochromeStyle(window, MonochromeStyle.BlackWhite);

        window.Resources["ThemeScopePolicy"] = profile.ColorPolicy;
    }

    public static void ApplyNormalColorScope(Window window, Theme theme, bool isDarkVariant)
    {
        var variant = isDarkVariant ? ThemeVariant.Dark : ThemeVariant.Light;
        var profile = ThemeProfileResolver.Resolve(theme, variant);
        ApplyNormalColorScope(window, profile, isDarkVariant);
    }

    /// <summary>
    /// Applies the FullColor (active, un-dimmed) color scope to a window.
    /// </summary>
    public static void ApplyColorfulColorScope(Window window, ResolvedThemeProfile profile)
    {
        SyncMonochromeStyle(window, null);
        ClearAccentOverrides(window.Resources);
        ClearDirectComponentColorOverrides(window.Resources);

        AttachColorfulResourcesInclude(window);

        window.Resources["WidgetTextOpacity"] = profile.WidgetTextOpacity;
        window.Resources["WidgetIsDimmed"] = false;
        window.Resources["ThemeScopePolicy"] = ThemeColorPolicy.ColorfulFixed;
        window.Resources["ColorfulActive"] = true;
    }

    public static void ApplyColorfulColorScope(Window window, Theme theme)
    {
        var profile = ThemeProfileResolver.Resolve(theme, ThemeVariant.Default);
        ApplyColorfulColorScope(window, profile);
    }

    /// <summary>
    /// Completely clears all color scope overrides and attached style/resource includes from a window.
    /// </summary>
    public static void ClearWindowColorScope(Window window)
    {
        RemoveColorfulResourcesInclude(window);
        SyncMonochromeStyle(window, null);
        ClearAccentOverrides(window.Resources);
        ClearDirectComponentColorOverrides(window.Resources);
        window.Resources.Remove("ColorfulActive");
        window.Resources.Remove("ThemeScopePolicy");
        window.Resources.Remove("WidgetTextOpacity");
        window.Resources.Remove("WidgetIsDimmed");
        window.Resources.Remove("WidgetTintColor");
        window.Resources.Remove("WidgetTintStrength");
    }

    public static void AttachColorfulResourcesInclude(Window window)
    {
        var merged = window.Resources.MergedDictionaries;
        for (int i = 0; i < merged.Count; i++)
        {
            if (merged[i] is ResourceInclude inc
                && inc.Source?.OriginalString?.Contains("ColorfulResources.axaml", StringComparison.OrdinalIgnoreCase) == true)
            {
                return;
            }
        }

        var include = new ResourceInclude(BaseAppUri)
        {
            Source = new Uri(ColorfulResourcesUri)
        };
        merged.Add(include);
    }

    public static void RemoveColorfulResourcesInclude(Window window)
    {
        var merged = window.Resources.MergedDictionaries;
        for (int i = merged.Count - 1; i >= 0; i--)
        {
            if (merged[i] is ResourceInclude inc
                && inc.Source?.OriginalString?.Contains("ColorfulResources.axaml", StringComparison.OrdinalIgnoreCase) == true)
            {
                merged.RemoveAt(i);
            }
        }
    }

    public static void SyncMonochromeStyle(Window window, MonochromeStyle? desiredVariant)
    {
        // 单色变体已收敛为统一的 MonochromeBlackWhite（含壁纸自适应墨色与 Tinted 混色）
        string? targetUri = desiredVariant.HasValue ? MonochromeBlackWhiteUri : null;

        bool alreadyAttached = false;
        for (int i = window.Styles.Count - 1; i >= 0; i--)
        {
            if (window.Styles[i] is StyleInclude styleInc
                && styleInc.Source?.OriginalString?.Contains("Monochrome", StringComparison.OrdinalIgnoreCase) == true)
            {
                if (targetUri != null
                    && string.Equals(styleInc.Source?.OriginalString, targetUri, StringComparison.OrdinalIgnoreCase))
                {
                    alreadyAttached = true;
                }
                else
                {
                    window.Styles.RemoveAt(i);
                }
            }
        }

        if (targetUri != null && !alreadyAttached)
        {
            var newInclude = new StyleInclude(BaseAppUri)
            {
                Source = new Uri(targetUri)
            };
            window.Styles.Add(newInclude);
        }
    }

    // ---- text selection pair (W1) --------------------------------------------------------

    public const string TextSelectionBackgroundKey = "TextSelectionBackgroundBrush";
    public const string TextSelectionForegroundKey = "TextSelectionForegroundBrush";

    /// <summary>
    /// Writes the computed selection pair into the ThemeDictionaries of the merged
    /// InteractionResources dictionary — Default (light) and Dark separately, so a dark window
    /// never inherits the light result. Only the two paired keys are touched; the current
    /// variant dictionary is never bulk-replaced. Writes happen only when a colour actually
    /// changed, so a refresh triggered by ResourcesChanged can not loop back into itself.
    /// </summary>
    public static void UpdateTextSelectionResources(TextSelectionPalette light, TextSelectionPalette dark)
    {
        var dictionary = FindInteractionDictionary();
        if (dictionary is null) return;
        WriteSelectionPair(dictionary, ThemeVariant.Default, light);
        WriteSelectionPair(dictionary, ThemeVariant.Dark, dark);
    }

    private static void WriteSelectionPair(ResourceDictionary dictionary, ThemeVariant variant, TextSelectionPalette palette)
    {
        if (!dictionary.ThemeDictionaries.TryGetValue(variant, out var provider)) return;
        if (provider is not ResourceDictionary themed) return;
        UpdateBrush(themed, TextSelectionBackgroundKey, palette.Background);
        UpdateBrush(themed, TextSelectionForegroundKey, palette.Foreground);
    }

    private static void UpdateBrush(ResourceDictionary themed, string key, Color color)
    {
        if (themed.TryGetValue(key, out var existing)
            && existing is ISolidColorBrush brush
            && brush.Color == color
            && Math.Abs(brush.Opacity - 1.0) < 0.001)
        {
            return;
        }

        themed[key] = new SolidColorBrush(color);
    }

    /// <summary>
    /// Locates the InteractionResources dictionary among the application's merged dictionaries
    /// by probing for the selection key in its theme dictionaries (the include may be either a
    /// raw dictionary or a ResourceInclude).
    /// </summary>
    private static ResourceDictionary? FindInteractionDictionary()
    {
        var app = Application.Current;
        if (app is null) return null;

        foreach (var provider in app.Resources.MergedDictionaries)
        {
            var dictionary = provider as ResourceDictionary
                ?? (provider as ResourceInclude)?.Loaded as ResourceDictionary;
            if (dictionary is null) continue;

            foreach (var themed in dictionary.ThemeDictionaries.Values)
            {
                if (themed is ResourceDictionary themedDictionary
                    && themedDictionary.ContainsKey(TextSelectionBackgroundKey))
                {
                    return dictionary;
                }
            }
        }

        return null;
    }
}
