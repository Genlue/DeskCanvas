using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using Avalonia;
using Avalonia.Styling;
using DeskCanvas.Core.Interfaces;
using DeskCanvas.Core.Models.Settings;
using DeskCanvas.Core.Services;
using DeskCanvas.Locales;
using DeskCanvas.Services;
using ReactiveUI;

namespace DeskCanvas.ViewModels;

public partial class SpotlightSettingsViewModel
{
    // ---- appearance: independent theme / radius / liquid glass ----------------------

    private LauncherSurfaceOption selectedSurface = null!;
    private LauncherDarkModeOption selectedDarkMode = null!;
    private LauncherSortOption selectedSort = null!;
    private LauncherWebEngineOption selectedWebEngine = null!;
    private LauncherBrowserOption selectedWebBrowser = null!;

    public IReadOnlyList<LauncherSurfaceOption> SurfaceOptions { get; }

    public IReadOnlyList<LauncherDarkModeOption> DarkModeOptions { get; }

    /// <summary>Follow the application theme. Off = the fields below override it one at a time.</summary>
    public bool UseGlobalTheme
    {
        get => settings.Get().EffectiveLauncher.UseGlobalTheme;
        set
        {
            if (value == UseGlobalTheme) return;
            Save(launcher => launcher with { UseGlobalTheme = value });
            this.RaisePropertyChanged();
            RaiseAppearanceChanged();
        }
    }

    /// <summary>True when the appearance section shows its overrides.</summary>
    public bool IsAppearanceOverridden => !UseGlobalTheme;

    public LauncherSurfaceOption SelectedSurface
    {
        get => selectedSurface;
        set
        {
            if (value == null || ReferenceEquals(value, selectedSurface)) return;
            selectedSurface = value;
            Save(launcher => launcher with { Surface = value.Surface });
            this.RaisePropertyChanged();
            RaiseAppearanceChanged();
        }
    }

    public LauncherDarkModeOption SelectedDarkMode
    {
        get => selectedDarkMode;
        set
        {
            if (value == null || ReferenceEquals(value, selectedDarkMode)) return;
            selectedDarkMode = value;
            Save(launcher => launcher with { ThemeMode = value.Mode });
            this.RaisePropertyChanged();
            this.RaisePropertyChanged(nameof(BackgroundColorHint));
            RaiseAppearanceChanged();
        }
    }

    /// <summary>The app grid's order (文件夹顺序 / 名称 / 最近使用 / 使用频率).</summary>
    public IReadOnlyList<LauncherSortOption> SortOptions { get; }

    public LauncherSortOption SelectedSort
    {
        get => selectedSort;
        set
        {
            if (value == null || ReferenceEquals(value, selectedSort)) return;
            selectedSort = value;
            Save(launcher => launcher with { SortMode = value.Mode });
            this.RaisePropertyChanged();
        }
    }

    // ---- 网页搜索 (the 在浏览器中搜索 row) ------------------------------------------

    /// <summary>The preset engines, plus 自定义… as the last entry.</summary>
    public IReadOnlyList<LauncherWebEngineOption> WebEngineOptions { get; }

    /// <summary>默认浏览器 first, then every browser discovered on this machine.</summary>
    public IReadOnlyList<LauncherBrowserOption> WebBrowserOptions { get; }

    /// <summary>Show the 在浏览器中搜索 row for every query.</summary>
    public bool WebSearch
    {
        get => settings.Get().EffectiveLauncher.WebSearch;
        set
        {
            if (value == WebSearch) return;
            Save(launcher => launcher with { WebSearch = value });
            this.RaisePropertyChanged();
            this.RaisePropertyChanged(nameof(IsWebSearchEnabled));
        }
    }

    /// <summary>The engine / browser rows only matter while the web row is on.</summary>
    public bool IsWebSearchEnabled => WebSearch;

    /// <summary>
    /// How many real results the launcher lists under the 在浏览器中搜索 row (0 = only the action
    /// row). Each hit is one network request per query, so this is also the cost knob.
    /// <para>
    /// A draft while dragging, committed once — the same rule the grid sliders follow. Writing the
    /// settings file on every tick would re-run the launcher's own query dozens of times.
    /// </para>
    /// </summary>
    public double WebResultCount
    {
        get => webResultCountDraft;
        set
        {
            var count = Math.Clamp(
                Math.Round(value),
                LauncherSettings.MinWebResultCount,
                LauncherSettings.MaxWebResultCount);
            if (Math.Abs(count - webResultCountDraft) < 0.001) return;
            webResultCountDraft = count;
            this.RaisePropertyChanged();
        }
    }

    /// <summary>Persist 网页结果条数 (called from the slider's ValueCommitted).</summary>
    public void CommitWebResultCount()
    {
        var count = (int)Math.Round(webResultCountDraft);
        if (count == settings.Get().EffectiveLauncher.EffectiveWebResultCount) return;
        Save(launcher => launcher with { WebResultCount = count });
    }

    public LauncherWebEngineOption SelectedWebEngine
    {
        get => selectedWebEngine;
        set
        {
            if (value == null || ReferenceEquals(value, selectedWebEngine)) return;
            selectedWebEngine = value;
            Save(launcher => launcher with { SearchEngine = value.Id });
            this.RaisePropertyChanged();
            this.RaisePropertyChanged(nameof(IsCustomWebEngine));
            RaiseWebPreviewChanged();
        }
    }

    /// <summary>True while 自定义… is the selected engine — the template box is only then relevant.</summary>
    public bool IsCustomWebEngine =>
        string.Equals(selectedWebEngine.Id, LauncherSettings.CustomSearchEngine, StringComparison.Ordinal);

    /// <summary>The custom URL template. Stored as typed; validity is reported, never silently fixed.</summary>
    public string SearchEngineUrl
    {
        get => settings.Get().EffectiveLauncher.SearchEngineUrl ?? string.Empty;
        set
        {
            if (string.Equals(value, settings.Get().EffectiveLauncher.SearchEngineUrl, StringComparison.Ordinal)) return;
            Save(launcher => launcher with { SearchEngineUrl = value });
            this.RaisePropertyChanged();
            RaiseWebPreviewChanged();
        }
    }

    public LauncherBrowserOption SelectedWebBrowser
    {
        get => selectedWebBrowser;
        set
        {
            if (value == null || ReferenceEquals(value, selectedWebBrowser)) return;
            selectedWebBrowser = value;
            Save(launcher => launcher with { SearchBrowser = value.Path });
            this.RaisePropertyChanged();
            RaiseWebPreviewChanged();
        }
    }

    /// <summary>
    /// The address the current combination would open for a sample query, spelled out. "Which
    /// engine" and "which browser" are two choices that only meet in one place, and this is where
    /// the user can see them meet before pressing Enter in the launcher.
    /// </summary>
    public string WebPreviewText
    {
        get
        {
            var launcher = settings.Get().EffectiveLauncher;
            var engine = WebSearchEngines.Resolve(launcher);
            var browser = WebBrowsers.Resolve(launcher.EffectiveSearchBrowser);
            return string.Format(
                Locale.Settings_Spotlight_Web_Preview,
                browser.Name,
                engine.UrlFor(Locale.Settings_Spotlight_Web_SampleQuery));
        }
    }

    /// <summary>
    /// A custom template that cannot carry the query. Shown only for the custom engine: a preset
    /// that does not resolve is the host's problem (it falls back), a custom one is the user's.
    /// </summary>
    public string? WebTemplateError
    {
        get
        {
            if (!IsCustomWebEngine) return null;
            var raw = settings.Get().EffectiveLauncher.SearchEngineUrl;
            if (string.IsNullOrWhiteSpace(raw)) return null;
            return settings.Get().EffectiveLauncher.EffectiveSearchEngineUrl == null
                ? Locale.Settings_Spotlight_Web_Custom_Invalid
                : null;
        }
    }

    public bool HasWebTemplateError => WebTemplateError != null;

    /// <summary>Re-render the sample line after any of the three web choices (or a custom URL) moved.</summary>
    private void RaiseWebPreviewChanged()
    {
        this.RaisePropertyChanged(nameof(WebPreviewText));
        this.RaisePropertyChanged(nameof(WebTemplateError));
        this.RaisePropertyChanged(nameof(HasWebTemplateError));
    }

    /// <summary>
    /// Play the 180 ms fade + micro-scale when the overlay opens. On by default; off is for users
    /// who summon it dozens of times a day and want the card to be there instantly.
    /// </summary>
    public bool AnimateSummon
    {
        get => settings.Get().EffectiveLauncher.AnimateSummon;
        set
        {
            if (value == AnimateSummon) return;
            Save(launcher => launcher with { AnimateSummon = value });
            this.RaisePropertyChanged();
        }
    }

    /// <summary>Follow <c>Dimensions.Radius</c> (the widget card radius) instead of the slider.</summary>
    public bool FollowWidgetRadius
    {
        get => settings.Get().EffectiveLauncher.UseWidgetCornerRadius;
        set
        {
            if (value == FollowWidgetRadius) return;
            Save(launcher => launcher with { UseWidgetCornerRadius = value });
            this.RaisePropertyChanged();
            this.RaisePropertyChanged(nameof(IsCornerRadiusEditable));
        }
    }

    public bool IsCornerRadiusEditable => !FollowWidgetRadius;

    private double cornerRadiusDraft;
    private double opacityDraft;

    /// <summary>Card corner radius in DIP (0–100). Draft while dragging; committed on release.</summary>
    public double CornerRadius
    {
        get => cornerRadiusDraft;
        set
        {
            var radius = Math.Round(value);
            if (Math.Abs(radius - cornerRadiusDraft) < 0.001) return;
            cornerRadiusDraft = radius;
            this.RaisePropertyChanged();
        }
    }

    /// <summary>Card opacity in percent. Draft while dragging; committed on release.</summary>
    public double OpacityPercent
    {
        get => opacityDraft * 100.0;
        set
        {
            var percent = Math.Round(value);
            if (Math.Abs(percent - opacityDraft * 100.0) < 0.001) return;
            opacityDraft = percent / 100.0;
            this.RaisePropertyChanged();
        }
    }

    /// <summary>Persist the radius and opacity sliders (never from the value-changed path).</summary>
    public void CommitAppearance()
    {
        var current = settings.Get().EffectiveLauncher;
        var radius = (int)Math.Round(cornerRadiusDraft);
        var opacity = Math.Round(opacityDraft, 2);

        var radiusChanged = Math.Abs(radius - current.CornerRadius) > 0.001;
        var opacityChanged = Math.Abs(opacity - (current.OpacityLevel ?? settings.Get().Theme.OpacityLevel)) > 0.001;
        if (!radiusChanged && !opacityChanged) return;

        Save(launcher => launcher with
        {
            CornerRadius = radiusChanged ? radius : launcher.CornerRadius,
            OpacityLevel = opacityChanged ? opacity : launcher.OpacityLevel,
        });
    }

    // ---- liquid glass: the launcher's own pipeline ---------------------------------

    /// <summary>Sample the live screen behind the overlay instead of the wallpaper.</summary>
    public bool GlassSampleScreen
    {
        get => settings.Get().EffectiveLauncher.GlassSampleScreen;
        set
        {
            if (value == GlassSampleScreen) return;
            Save(launcher => launcher with { GlassSampleScreen = value });
            this.RaisePropertyChanged();
            this.RaisePropertyChanged(nameof(IsGlassIntervalEditable));
        this.RaisePropertyChanged(nameof(ScreenSamplingStatusText));
        }
    }

    /// <summary>The interval slider only means anything while real-time sampling is on.</summary>
    public bool IsGlassIntervalEditable => GlassSampleScreen;

    private double glassIntervalDraft;

    /// <summary>Screen re-capture period in milliseconds (draft; committed on release).</summary>
    public double GlassSampleInterval
    {
        get => glassIntervalDraft;
        set
        {
            var interval = Math.Round(value);
            if (Math.Abs(interval - glassIntervalDraft) < 0.001) return;
            glassIntervalDraft = interval;
            this.RaisePropertyChanged();
        }
    }

    /// <summary>The liquid-glass section only matters while the effective material is glass.</summary>
    public bool IsGlassSectionVisible => EffectiveTheme().UsesRenderedGlass;

    /// <summary>
    /// Whether the 液态玻璃 block is unfolded. View state only (the same rule as 应用主题's optics
    /// fold): the section is expert tuning, and the launcher is usable without opening it once.
    /// </summary>
    public bool GlassSectionExpanded
    {
        get => glassSectionExpanded;
        set
        {
            if (glassSectionExpanded == value) return;
            glassSectionExpanded = value;
            this.RaisePropertyChanged();
        }
    }

    private bool glassSectionExpanded;

    /// <summary>
    /// Whether the screen pipeline is actually producing frames. "It still looks like the
    /// wallpaper" has exactly three causes — sampling off, no frame captured, or a frame that is
    /// genuinely the desktop — and this line tells them apart without a debugger.
    /// </summary>
    public string ScreenSamplingStatusText
    {
        get
        {
            if (!GlassSampleScreen) return Locale.Settings_Spotlight_Glass_Sample_Off;
            // CaptureCount and HasFrame are updated under the same lock, so counting frames is the
            // single honest answer to "has a screen frame ever been taken".
            if (ScreenSnapshotProvider.CaptureCount == 0) return Locale.Settings_Spotlight_Glass_Sample_None;
            return string.Format(Locale.Settings_Spotlight_Glass_Sample_Ok,
                ScreenSnapshotProvider.CaptureCount, ScreenSnapshotProvider.LastFrameMean);
        }
    }

    private double opticalClarityDraft, clarityDraft, faceOpacityDraft, faceGainDraft, highlightScaleDraft, edgeBiasDraft, ringScaleDraft;

    public double GlassOpticalClarity
    {
        get => opticalClarityDraft;
        set => SetGlassDraft(ref opticalClarityDraft, value);
    }

    public double GlassClarity
    {
        get => clarityDraft;
        set => SetGlassDraft(ref clarityDraft, value);
    }

    public double GlassFaceOpacity
    {
        get => faceOpacityDraft;
        set => SetGlassDraft(ref faceOpacityDraft, value);
    }

    public double GlassFaceGain
    {
        get => faceGainDraft;
        set => SetGlassDraft(ref faceGainDraft, value);
    }

    public double GlassHighlightScale
    {
        get => highlightScaleDraft;
        set => SetGlassDraft(ref highlightScaleDraft, value);
    }

    public double GlassEdgeBias
    {
        get => edgeBiasDraft;
        set => SetGlassDraft(ref edgeBiasDraft, value);
    }

    public double GlassRingScale
    {
        get => ringScaleDraft;
        set => SetGlassDraft(ref ringScaleDraft, value);
    }

    private void SetGlassDraft(ref double field, double value)
    {
        var rounded = Math.Round(value);
        if (Math.Abs(rounded - field) < 0.001) return;
        field = rounded;
        this.RaisePropertyChanged();
    }

    /// <summary>
    /// Persist the optics sliders as one override record. Anything the launcher has not
    /// overridden yet starts from the global glass parameters, so a single slider move never
    /// silently resets the others to their defaults.
    /// </summary>
    public void CommitGlass()
    {
        var current = settings.Get().EffectiveLauncher;
        // The baseline is the launcher's own record (or its defaults) — never the widget material,
        // so moving one slider cannot silently import the app's glass settings.
        var baseline = current.EffectiveLiquidGlass;

        var next = (baseline with
        {
            Clarity = opticalClarityDraft,
            BackdropClarity = clarityDraft,
            FaceOpacity = faceOpacityDraft,
            FaceGain = faceGainDraft,
            HighlightScale = highlightScaleDraft,
            EdgeBias = edgeBiasDraft,
            RingScale = ringScaleDraft,
        }).Normalize();

        // The sampling interval is a launcher setting (it belongs to this panel's pipeline), not
        // part of the shared optics record — but it is committed from the same release.
        var interval = (int)Math.Round(glassIntervalDraft);
        var intervalChanged = interval != current.GlassSampleInterval;

        if (next == current.LiquidGlass && !intervalChanged) return;

        Save(launcher => (launcher with
        {
            LiquidGlass = next,
            GlassSampleInterval = intervalChanged ? interval : launcher.GlassSampleInterval,
        }).Normalize());
    }

    /// <summary>The theme the launcher would render with right now (override applied).</summary>
    private Theme EffectiveTheme()
    {
        var global = PanelAppearanceResolver.ResolveEffectiveTheme(settings, window: null);
        var launcher = settings.Get().EffectiveLauncher;
        return launcher.ResolveTheme(global, ResolveIsDark(launcher, global));
    }

    /// <summary>
    /// The launcher's own light/dark mode, from the settings page (no window of its own): the app's
    /// variant stands in for "what the widgets show", and Windows' variant for 跟随系统.
    /// </summary>
    private static bool ResolveIsDark(LauncherSettings launcher, Theme global)
    {
        var appIsDark = Application.Current?.ActualThemeVariant == ThemeVariant.Dark;
        return launcher.ResolveIsDark(global, appIsDark, PanelAppearanceResolver.IsSystemDark(appIsDark));
    }

    private void SeedGlassDrafts(LauncherSettings launcher)
    {
        // The launcher's own optics, never the widget material's: an unset record means the
        // launcher defaults, so the sliders show what the card is really using.
        var glass = launcher.EffectiveLiquidGlass;
        opticalClarityDraft = glass.Clarity;
        clarityDraft = glass.BackdropClarity;
        faceOpacityDraft = glass.FaceOpacity;
        faceGainDraft = glass.FaceGain;
        highlightScaleDraft = glass.HighlightScale;
        edgeBiasDraft = glass.EdgeBias;
        ringScaleDraft = glass.RingScale;
        glassIntervalDraft = launcher.GlassSampleInterval;
    }

    private void RaiseAppearanceChanged()
    {
        this.RaisePropertyChanged(nameof(IsAppearanceOverridden));
        this.RaisePropertyChanged(nameof(IsGlassSectionVisible));
        this.RaisePropertyChanged(nameof(BackgroundColorHint));
    }

}
