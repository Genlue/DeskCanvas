using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using DeskCanvas.Core.Interfaces;
using DeskCanvas.Core.Models.Settings;

namespace DeskCanvas.Services;

public class ThemeService : IThemeService
{
    private readonly IAppSettingsProvider appSettingsProvider;
    private readonly WallpaperThemeService wallpaperThemeService;

    /// <summary>
    /// Latest 失焦自动切换 settings seen by a save, so the <see cref="Apply(Theme)"/> overload
    /// (interface-compatible path) resolves the same app-level mode the snapshot save did.
    /// </summary>
    private FocusLinkSettings? pendingFocusLink;

    public ThemeService(IAppSettingsProvider appSettingsProvider, WallpaperThemeService wallpaperThemeService)
    {
        this.appSettingsProvider = appSettingsProvider;
        this.wallpaperThemeService = wallpaperThemeService;
        this.wallpaperThemeService.GetPalette();
        appSettingsProvider.DataChanged += (_, _, newSettings) =>
            Apply(newSettings);
        // Wallpaper changed: re-resolve both AutoTheme light/dark polarity and unified
        // wallpaper-tinted adaptive monochrome ink for Clear/Dimmed glass.
        this.wallpaperThemeService.DarkFlagChanged += _ =>
        {
            var settings = appSettingsProvider.Get();
            if (EffectiveAppMode(settings).AutoTheme) Apply(settings);
        };
        this.wallpaperThemeService.PaletteChanged += _ =>
        {
            lastGlobalScope = default;
            Apply(appSettingsProvider.Get());
        };
        // 跟随系统亮暗（DarkMode == null）时，系统切换深浅色既不走 DataChanged 也没有
        // 壁纸事件，但 ApplyAccent 写入的 SystemAccentColor 及整个 ramp 是按"当时的
        // ActualThemeVariant"算极性的——不重写，SystemControlHighlightAccentBrush（Fluent
        // 开关/复选/单选的选中底色取色源）等命令式键就停在旧变体的颜色上，切换后全部
        // 错乱。变体真正翻转时重跑一遍 Apply（幂等），ramp 按新变体重写。
        Application.Current!.ActualThemeVariantChanged += (_, _) =>
        {
            var settings = appSettingsProvider.Get();
            // 显式亮/暗模式的 RequestedThemeVariant 恒定，不会触发本事件；AutoTheme 的
            // 变体翻转由上面的壁纸监听处理（避免双重 Apply）。这里只接管跟随系统——
            // 「失焦自动切换」启用时以「聚焦时」模式为准。
            var mode = EffectiveAppMode(settings);
            if (mode.AutoTheme || mode.DarkMode != null) return;
            Apply(settings);
        };
        // System accent changes while the variant stays put trigger neither DataChanged nor
        // ActualThemeVariantChanged, yet the accent brush behind selected text changes — the
        // computed selection pair must follow. Post to the next dispatcher pass so the Fluent
        // accent resources have settled before re-resolving.
        if (Application.Current.PlatformSettings is { } platformSettings)
        {
            platformSettings.ColorValuesChanged += (_, _) =>
                Dispatcher.UIThread.Post(() =>
                {
                    // With 强调色偏移 / 跟随强调色 and no manual accent, the ramp and the derived
                    // background pair were computed FROM the OS accent that just changed. The
                    // tuple ApplyCore keys its cache on does not include that accent, so the
                    // unchanged settings would short-circuit and leave the old shift on screen.
                    // Drop the cache once and run the ordinary application path again; a manual
                    // accent (or a zero shift) keeps the historic selection-only refresh.
                    var settings = appSettingsProvider.Get();
                    var theme = ResolveApplicationTheme(settings);
                    var dependsOnSystemAccent = theme.AccentColor == null
                        && (theme.EffectiveAccentShift > 0 || theme.FollowAccentBackground);

                    if (dependsOnSystemAccent)
                    {
                        lastGlobalScope = default;
                        Apply(settings);
                    }
                    else
                    {
                        RefreshTextSelectionPaletteCore();
                    }

                    if (theme.AccentColor == null && theme.UsesRenderedGlass)
                    {
                        Views.Controls.LiquidGlassSurface.RefreshAll();
                    }
                }, DispatcherPriority.Background);
        }
    }
    
    private readonly StyleInclude transparentStyle = new(new Uri("avares://DeskCanvas/"))
    {
        Source = new Uri("avares://DeskCanvas/Styles/Transparent.axaml")
    };

    private readonly StyleInclude liquidGlassStyle = new(new Uri("avares://DeskCanvas/"))
    {
        Source = new Uri("avares://DeskCanvas/Styles/LiquidGlass.axaml")
    };

    private readonly StyleInclude colorfulStyle = new(new Uri("avares://DeskCanvas/"))
    {
        Source = new Uri("avares://DeskCanvas/Styles/Colorful.axaml")
    };
    
    private readonly StyleInclude monochromeStyle = new(new Uri("avares://DeskCanvas/"))
    {
        Source = new Uri("avares://DeskCanvas/Styles/Monochrome.axaml")
    };

    private readonly StyleInclude monochromeBlackWhiteStyle = new(new Uri("avares://DeskCanvas/"))
    {
        Source = new Uri("avares://DeskCanvas/Styles/MonochromeBlackWhite.axaml")
    };

    private readonly StyleInclude monochromeBackgroundStyle = new(new Uri("avares://DeskCanvas/"))
    {
        Source = new Uri("avares://DeskCanvas/Styles/MonochromeBackground.axaml")
    };

    /// <summary>
    /// 强调色 accent foreground (widget titles / accent icons), always loaded.
    /// The monochrome styles are appended AFTER it, so they can unify this
    /// accent with the text color when monochrome is enabled.
    /// </summary>
    private readonly StyleInclude accentStyle = new(new Uri("avares://DeskCanvas/"))
    {
        Source = new Uri("avares://DeskCanvas/Styles/Accent.axaml")
    };
    
    /// <summary>
    /// Resolves the effective application-level theme (representing Settings window, dialogs,
    /// and chrome). When focus link is disabled, returns normalized settings.Theme.
    /// When focus link is enabled, returns the normalized "focused" state theme.
    /// </summary>
    public static Theme ResolveApplicationTheme(AppSettings settings)
    {
        return settings.Theme.NormalizeForSurface();
    }

    /// <summary>
    /// The light/dark pair behind the app-level variant. While 失焦自动切换 is enabled the
    /// app's own chrome (settings window, dialogs — windows without a per-window override)
    /// follows the "聚焦时" pair, the home state; the per-screen switching of the widget
    /// windows is <see cref="FocusThemeCoordinator"/>'s job.
    /// </summary>
    private static FocusMode EffectiveAppMode(AppSettings settings)
    {
        var appTheme = ResolveApplicationTheme(settings);
        return new FocusMode(appTheme.DarkMode, appTheme.AutoTheme);
    }

    /// <summary>
    /// The distinct surface materials in play: the shared theme's own surface, plus — while
    /// 失焦自动切换 is enabled — each state's override. With the feature off this is exactly
    /// the single active surface, i.e. the historic behaviour.
    /// <para>
    /// 多彩 is part of the union like any other material; it is the one surface whose
    /// <b>dictionary loading</b> is not driven by this set (the app-wide 多彩 style is only
    /// loaded while the shared theme is 多彩 — a 多彩 focus state gets the palette merged into
    /// its own window by <see cref="FocusThemeCoordinator"/> instead).
    /// </para>
    /// </summary>
    private readonly ResourceInclude colorfulResourcesInclude = new(ThemeResourceHelper.BaseAppUri)
    {
        Source = new Uri(ThemeResourceHelper.ColorfulResourcesUri)
    };

    private void AttachApplicationColorfulResources()
    {
        if (Application.Current?.Resources == null) return;
        var merged = Application.Current.Resources.MergedDictionaries;
        for (int i = 0; i < merged.Count; i++)
        {
            if (merged[i] is ResourceInclude inc
                && inc.Source?.OriginalString?.Contains("ColorfulResources.axaml", StringComparison.OrdinalIgnoreCase) == true)
            {
                return;
            }
        }
        merged.Add(colorfulResourcesInclude);
    }

    private void RemoveApplicationColorfulResources()
    {
        if (Application.Current?.Resources == null) return;
        var merged = Application.Current.Resources.MergedDictionaries;
        for (int i = merged.Count - 1; i >= 0; i--)
        {
            if (merged[i] is ResourceInclude inc
                && inc.Source?.OriginalString?.Contains("ColorfulResources.axaml", StringComparison.OrdinalIgnoreCase) == true)
            {
                merged.RemoveAt(i);
            }
        }
    }

    /// <inheritdoc />
    public void Apply(Theme theme)
    {
        var current = appSettingsProvider.Get();
        var settings = current with
        {
            Theme = theme,
            FocusLink = pendingFocusLink ?? current.FocusLink
        };
        Apply(settings);
    }

    /// <inheritdoc />
    public void Apply(AppSettings settings)
    {
        pendingFocusLink = settings.FocusLink;
        ApplyCore(settings);
    }

    /// <summary>Raised on the UI thread after a global scope application actually ran (not
    /// <summary>
    /// The focus lens the 失焦自动切换 coordinator installs: given the settings it answers
    /// <c>true</c> (desktop focused), <c>false</c> (unfocused) or <c>null</c> (feature off —
    /// apply the shared theme). Every global application — settings saves, the variant and
    /// wallpaper listeners, the coordinator's own flips — resolves the live state's theme
    /// <b>once</b> through this lens; there is no second, corrective pass, so a colour drag
    /// (which saves on every pointer move) costs exactly one global application.
    /// </summary>
    internal Func<AppSettings, bool?>? FocusLensResolver { get; set; }

    /// <summary>
    /// The global scope the 失焦自动切换 flips: resolves the state's theme (its light/dark
    /// pair + optional surface material over the shared parameters) and runs the very same
    /// application-level switch the settings page's theme buttons run — one code path, so a
    /// focus flip is a real theme switch, not a per-window imitation. Returns whether the
    /// application actually ran (an unchanged state short-circuits to <c>false</c>).
    /// </summary>
    /// <param name="force">
    /// Run the application even when the last pass already applied the very same tuple. The
    /// 失焦自动切换 master switch needs it: flipping the switch changes nothing in the tuple the
    /// application is keyed on (every widget window keeps resolving its own material), so without
    /// a forced pass the windows are never told to re-resolve and stay on the previous theme.
    /// </param>
    public bool ApplyFocusState(AppSettings settings, bool focused, bool force = false)
    {
        return ApplyCoreWithTheme(settings, scopeTheme: null, force: force, explicitFocused: focused);
    }

    /// <summary>What the last <see cref="ApplyCoreWithTheme"/> actually applied — an unchanged
    /// tuple skips the run entirely (focus flips, settings saves and wallpaper events all land here).</summary>
    private (AppSettings? Settings, ThemeVariant Variant, Theme? ScopeTheme, bool IsDesktopFocused) lastGlobalScope;

    private void ApplyCore(AppSettings settings)
    {
        var isFocused = FocusLensResolver?.Invoke(settings)
            ?? (settings.Theme.EffectiveDimWidgets != DimWidgetsMode.Always);
        ApplyCoreWithTheme(settings, scopeTheme: null, force: false, explicitFocused: isFocused);
    }

    private bool ApplyCoreWithTheme(AppSettings settings, Theme? scopeTheme, bool force = false, bool? explicitFocused = null)
    {
        var appTheme = AccentPalette.ApplyDerivedBackgrounds(
            (scopeTheme ?? ResolveApplicationTheme(settings)).NormalizeForSurface(),
            AccentPalette.TryGetSystemAccent());
        var mode = new FocusMode(appTheme.DarkMode, appTheme.AutoTheme);
        var wallpaperPalette = wallpaperThemeService.GetPalette();
        var darkMode = mode.AutoTheme ? wallpaperPalette.IsDark : mode.DarkMode;
        var appVariant = darkMode switch
        {
            null => ThemeVariant.Default,
            false => ThemeVariant.Light,
            _ => ThemeVariant.Dark,
        };
        var isDesktopFocused = explicitFocused
            ?? FocusLensResolver?.Invoke(settings)
            ?? (settings.Theme.EffectiveDimWidgets != DimWidgetsMode.Always);

        if (!force
            && lastGlobalScope.Settings?.Equals(settings) == true
            && lastGlobalScope.Variant == appVariant
            && lastGlobalScope.ScopeTheme == appTheme
            && lastGlobalScope.IsDesktopFocused == isDesktopFocused)
        {
            return false;
        }
        lastGlobalScope = (settings, appVariant, appTheme, isDesktopFocused);

        Application.Current!.RequestedThemeVariant = appVariant;

        var isDarkVariant = darkMode ?? Application.Current.ActualThemeVariant == ThemeVariant.Dark;
        var appProfile = ThemeProfileResolver.Resolve(appTheme, isDarkVariant ? ThemeVariant.Dark : ThemeVariant.Light, settings, isDesktopFocused);
        var effectiveTheme = appProfile.Theme;

        Application.Current.Resources["FontFamily"] = settings.Theme.FontFamily == "Inter"
            ? new FontFamily("avares://Avalonia.Fonts.Inter#Inter")
            : new FontFamily(settings.Theme.FontFamily);

        WidgetTextShadow.Update(settings.Theme);

        Application.Current.Resources["BackgroundOpacity"] = effectiveTheme.IsColorful ? 1.0 : effectiveTheme.OpacityLevel;
        Application.Current.Resources["WidgetTextOpacity"] = appProfile.WidgetTextOpacity;
        Application.Current.Resources["WidgetIsDimmed"] = appProfile.IsDimmed;

        if (effectiveTheme.UsesRenderedGlass)
        {
            var glass = effectiveTheme.EffectiveGlass;
            LiquidGlassWallpaper.ConfigureLiveSampling(glass.LiveSampling, glass.LiveSamplingInterval);
        }
        else
        {
            LiquidGlassWallpaper.ConfigureLiveSampling(false, LiquidGlassWallpaper.DefaultIntervalMs);
            LiquidGlassSourceCache.Clear();
        }

        ThemeResourceHelper.WriteScopeCardResources(Application.Current.Resources, effectiveTheme);
        ThemeResourceHelper.SwitchStyle(accentStyle, true);

        if (appProfile.ColorPolicy == ThemeColorPolicy.ColorfulFixed)
        {
            ThemeResourceHelper.SwitchStyle(monochromeBlackWhiteStyle, false);
            ThemeResourceHelper.SwitchStyle(monochromeBackgroundStyle, false);
            ThemeResourceHelper.SwitchStyle(monochromeStyle, false);

            ThemeResourceHelper.ClearAccentOverrides(Application.Current.Resources);
            ThemeResourceHelper.ClearDirectComponentColorOverrides(Application.Current.Resources);

            ThemeResourceHelper.SwitchStyle(colorfulStyle, true);
            AttachApplicationColorfulResources();

            Application.Current.Resources["ThemeScopePolicy"] = ThemeColorPolicy.ColorfulFixed;
            Application.Current.Resources["ColorfulActive"] = true;
        }
        else
        {
            ThemeResourceHelper.SwitchStyle(colorfulStyle, false);
            RemoveApplicationColorfulResources();
            Application.Current.Resources.Remove("ColorfulActive");
            ThemeResourceHelper.ClearDirectComponentColorOverrides(Application.Current.Resources);
            ThemeResourceHelper.ClearAccentOverrides(Application.Current.Resources);

            // Pure black/white monochrome ink (and reserved Tinted tokens); never widget accent color.
            ThemeResourceHelper.ApplyAccentRamp(Application.Current.Resources, appProfile, isDarkVariant);

            ThemeResourceHelper.SwitchStyle(monochromeBlackWhiteStyle, true);
            ThemeResourceHelper.SwitchStyle(monochromeBackgroundStyle, false);
            ThemeResourceHelper.SwitchStyle(monochromeStyle, false);

            Application.Current.Resources["ThemeScopePolicy"] = appProfile.ColorPolicy;
        }

        // Acrylic / Transparent native blur style is permanently disabled.
        ThemeResourceHelper.SwitchStyle(transparentStyle, false);
        ThemeResourceHelper.SwitchStyle(liquidGlassStyle, effectiveTheme.UsesRenderedGlass);

        RefreshTextSelectionPalette();
        return true;
    }

    /// <summary>
    /// Recomputes the paired text-selection brushes (background + readable foreground) for
    /// both variants. Must run on the UI thread; off-thread callers are coalesced onto the
    /// next dispatcher pass so pending resource updates settle first.
    /// </summary>
    private static void RefreshTextSelectionPalette()
    {
        if (Dispatcher.UIThread.CheckAccess())
        {
            RefreshTextSelectionPaletteCore();
        }
        else
        {
            Dispatcher.UIThread.Post(RefreshTextSelectionPaletteCore, DispatcherPriority.Background);
        }
    }

    private static void RefreshTextSelectionPaletteCore()
    {
        var light = TextSelectionPaletteResolver.Resolve(ThemeVariant.Light, TextSelectionPaletteResolver.LightFallback);
        var dark = TextSelectionPaletteResolver.Resolve(ThemeVariant.Dark, TextSelectionPaletteResolver.DarkFallback);
        ThemeResourceHelper.UpdateTextSelectionResources(light, dark);
    }
    /// <summary>
    /// Applies the computed accent ramp to the target resource dictionary (either Application.Resources
    /// or a specific Window.Resources for focus-linked scoped styling).
    /// </summary>
    public static void ApplyAccentRamp(Avalonia.Controls.IResourceDictionary resources, Theme theme, bool isDarkVariant)
        => ThemeResourceHelper.ApplyAccentRamp(resources, theme, isDarkVariant);

    public static void ApplyAccentRamp(Avalonia.Controls.IResourceDictionary resources, ResolvedThemeProfile profile, bool isDarkVariant)
        => ThemeResourceHelper.ApplyAccentRamp(resources, profile, isDarkVariant);
}
