using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Data.Converters;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DeskCanvas.Core.Interfaces;
using DeskCanvas.Core.Models.Settings;
using DeskCanvas.Locales;
using DeskCanvas.Services;
using DeskCanvas.UI.Animation;
using DeskCanvas.ViewModels;

namespace DeskCanvas.Views;

public partial class SpotlightWindow
{
    // ---- appearance ---------------------------------------------------------------

    /// <summary>
    /// Resolve the current material and push it onto the window. Called on open, on a theme
    /// variant change and on any settings change, so 失焦自动切换 / a live material swap applies
    /// without recreating the window.
    /// </summary>
    private void ApplyAppearance()
    {
        var launcher = settings.Get().EffectiveLauncher;

        // The launcher may follow the application theme or override it field by field; either way
        // the material rule itself stays in PanelAppearanceResolver (no per-material branching here).
        // The light/dark decision comes FIRST: the card colour, the text brushes and the glass
        // coating are all resolved for it (see LauncherSettings.ResolveIsDark).
        var (global, theme, isDark) = ResolveLauncherTheme(launcher);
        var radius = launcher.EffectiveCornerRadius(settings.Get().Dimensions.Radius);
        var appearance = PanelAppearanceResolver.Resolve(theme, isDark, radius);

        // The overlay's own variant follows that decision. Everything keyed on the variant inside
        // this window — the Fluent chrome of the search field, the glass coating's light/dark
        // branch, the separator brushes — would otherwise read the widgets' mode while the card
        // paints the launcher's.
        ApplyThemeVariant(isDark);

        // The radius follows the shape that is on screen right now: a theme flip while the bare bar
        // is up must not square its ends off, and one while the panel is open must not turn the
        // panel into a capsule (see CardRadiusFor).
        var cardRadius = CardRadiusFor(Card.Height > 0 ? Card.Height : Height, radius);

        Card.CornerRadius = new CornerRadius(cardRadius);
        Card.Background = ResolveCardBackground(appearance, launcher.ResolveBackgroundColor(global, isDark));
        Card.BorderBrush = appearance.CardBorderBrush;
        // Always keep the hairline: for 液态玻璃 it is the card's own outline, and it is also the
        // safety net if the glass surface cannot sample a backdrop (the card still reads as a card
        // instead of floating text).
        Card.BorderThickness = new Thickness(1);

        // 分类圆钮 are the same piece of surface as the bar, so they wear the card's own FILL and
        // hairline — not the chip wash they used to: on 全彩 the circles were a faint white veil
        // over the wallpaper while the bar was a solid card, which is the reported "背景色不一样".
        // 液态玻璃's card brush is transparent (the live glass surface paints it), so for that
        // material the circles wear the frosted fill the material resolves to as a flat surface —
        // a 6% chip wash over bare desktop is exactly the "偏纯透明" the user kept seeing.
        //
        // The opacity is the LAUNCHER's (<c>theme.OpacityLevel</c>), not the global theme's: the
        // frosted under-layer is the fallback for the circle's own glass, and a fallback that mixed
        // the widgets' 不透明度 into 聚焦搜索's surface read as "圆钮用的是组件的参数".
        var orbFill = Card.Background is ISolidColorBrush { Color.A: > 0 } cardFill
            ? cardFill
            : FrostedOrbFill(isDark, theme.OpacityLevel);

        foreach (var orb in categoryOrbs)
        {
            orb.Background = orbFill;
            orb.BorderBrush = appearance.CardBorderBrush;
        }

        GlassSurface.Material = appearance.GlassMaterial;
        GlassSurface.CornerRadius = new CornerRadius(cardRadius);
        GlassSurface.IsVisible = appearance.UseRenderedGlass;

        // 分类圆钮 wear 聚焦搜索's OWN 液态玻璃 optics, not the widgets' (组件) record: each circle
        // carries a glass surface of its own and is handed the launcher's material, with the
        // optics pinned to <see cref="LauncherSettings.EffectiveLiquidGlass"/>. The pin is the
        // contract, not a copy — 设置 › 液态玻璃 tunes the bar and the four circles together, and
        // 设置 › 组件 › 液态玻璃 can no longer reach them through the theme they are built from.
        // The flat fill underneath stays as the fallback for devices where the surface cannot
        // render (and is invisible where it can).
        orbGlassMaterial = appearance.GlassMaterial is { } glassTheme
            ? glassTheme with { LiquidGlass = launcher.EffectiveLiquidGlass }
            : null;
        orbGlassSampleScreen = appearance.UseRenderedGlass && launcher.GlassSampleScreen;
        orbGlassVisible = appearance.UseRenderedGlass;
        foreach (var orb in categoryOrbs) ApplyOrbGlassLayer(orb);

        // 液态玻璃 has its own pipeline here: sample the live screen behind the overlay instead of
        // the wallpaper, because the launcher floats over real window content. The interval is the
        // user's (采样间隔) and is pushed into the provider here so a settings change applies to the
        // next frame without recreating anything.
        //
        // The native handle is what keeps the capture honest: with it, the provider excludes only
        // this overlay (and anything drawn above it), so the panel or page the launcher was summoned
        // from stays in the frame. Without it (before the first Show) the whole process is excluded
        // and the glass refracts whatever is behind our windows — the wallpaper — which is exactly
        // the "还是采样壁纸" report.
        var sampleScreen = appearance.UseRenderedGlass && launcher.GlassSampleScreen;
        GlassSurface.ScreenSampling = sampleScreen;
        screenSampling = sampleScreen;
        var sampler = sampleScreen ? TryGetPlatformHandle()?.Handle ?? IntPtr.Zero : IntPtr.Zero;
        ScreenSnapshotProvider.Configure(sampleScreen, launcher.GlassSampleInterval, sampler);
        UpdateScreenSampleTimer();

        // The one line that answers "why does the glass still look like the wallpaper": which
        // material resolved, whether screen sampling is on, at what interval and for which window.
        GlassDiagnostics.Event(
            $"[spotlight] material={theme.EffectiveSurface} renderedGlass={appearance.UseRenderedGlass} " +
            $"sampleScreen={sampleScreen} interval={ScreenSnapshotProvider.IntervalMs}ms " +
            $"sampler=0x{sampler:X} exclude=0x{ScreenSnapshotProvider.ExcludeWindow:X}");

        TransparencyLevelHint = appearance.TransparencyLevels;

        // A mid-morph settings change must not undo the 亚克力 morph degradation: the window is
        // mid-resize with no OS blur behind it, so the translucent level has to stay off until
        // the settle pass restores it (ExitAcrylicMorphDegradation).
        if (acrylicMorphDegraded)
            TransparencyLevelHint = new[] { WindowTransparencyLevel.Transparent };

        // Text AA follows the material (see PanelAppearanceResolver.ResolveTextRenderingMode):
        // the ClearType-class subpixel mask blends per channel assuming opaque pixels, so over
        // the translucent 毛玻璃/液态玻璃 cards — where the overlay alpha-composites with the
        // live desktop — it reads as red/green fringing (色散) and must render grayscale; the
        // opaque 全彩 card keeps subpixel, which is what keeps 11–12 px tile names crisp.
        // Applied here rather than the constructor because the material (and with 失焦自动切换
        // even the screen's state) resolves per summon and per settings change.
        SurfaceTextRendering.Apply(this, PanelAppearanceResolver.ResolveTextRenderingMode(appearance));

        // Text and selection colours are pushed into the window's resources so every template
        // (including item containers created later) reads the same rule through DynamicResource.
        // Window scope, not card scope: a DynamicResource used inside a DataTemplate resolves
        // against the dictionary that DEFINES the template (Window.Resources), not the nearest
        // ancestor in the visual tree. Card-scoped brushes reached the search field but left every
        // tile on the light-mode default, so dark mode rendered dark text on a dark card.
        if (appearance.UseRenderedGlass)
        {
            // Liquid Glass Spotlight: use luminous wallpaper-tinted white ink (白偏壁纸)
            // plus a gentle smoky scrim so typography stays razor-sharp over any wallpaper.
            var palette = WallpaperThemeService.LatestPalette;
            var (glassInk, _, _) = ThemeResourceHelper.ComputeAdaptiveGlassInk(palette, isDark);
            var scrimR = (byte)Math.Clamp((int)Math.Round(18 * 0.80 + palette.DominantColor.R * 0.20), 0, 255);
            var scrimG = (byte)Math.Clamp((int)Math.Round(20 * 0.80 + palette.DominantColor.G * 0.20), 0, 255);
            var scrimB = (byte)Math.Clamp((int)Math.Round(26 * 0.80 + palette.DominantColor.B * 0.20), 0, 255);
            Card.Background = new SolidColorBrush(Color.FromArgb(isDark ? (byte)56 : (byte)42, scrimR, scrimG, scrimB));
            Card.BorderBrush = new SolidColorBrush(Color.FromArgb(isDark ? (byte)64 : (byte)80, glassInk.R, glassInk.G, glassInk.B));

            Resources["SpotlightPrimaryText"] = new SolidColorBrush(glassInk);
            Resources["SpotlightSecondaryText"] = new SolidColorBrush(Color.FromArgb(186, glassInk.R, glassInk.G, glassInk.B));
            Resources["SpotlightPlaceholderBrush"] = new SolidColorBrush(Color.FromArgb(34, glassInk.R, glassInk.G, glassInk.B));
            Resources["SpotlightTileHoverBrush"] = new SolidColorBrush(Color.FromArgb(36, glassInk.R, glassInk.G, glassInk.B));
            Resources["SpotlightSelectionBrush"] = BuildSelectionBrush(theme, true);
            Resources["SpotlightChipRestBrush"] = new SolidColorBrush(Color.FromArgb(28, glassInk.R, glassInk.G, glassInk.B));
        }
        else
        {
            Resources["SpotlightPrimaryText"] = appearance.TitleBrush;
            Resources["SpotlightSecondaryText"] = appearance.SubtitleBrush;
            Resources["SpotlightPlaceholderBrush"] = new SolidColorBrush(
                isDark ? Color.FromArgb(26, 255, 255, 255) : Color.FromArgb(20, 0, 0, 0));
            Resources["SpotlightTileHoverBrush"] = new SolidColorBrush(
                isDark ? Color.FromArgb(24, 255, 255, 255) : Color.FromArgb(15, 0, 0, 0));
            Resources["SpotlightSelectionBrush"] = BuildSelectionBrush(theme, isDark);
            Resources["SpotlightChipRestBrush"] = BuildChipRestBrush(appearance, isDark);
        }

        ApplyWindowRegion(theme, cardRadius);

        // The geometry usually resolves before the material does (Summon: ApplyLayout → then
        // ApplyAppearance), and a shape feed is dropped while Material is still null — so the rect
        // is re-fed here, once the surface knows what to paint.
        SyncGlassShape();
    }

    /// <summary>
    /// The launcher's own theme and light/dark mode, in one place: the settings resolve the mode
    /// (跟随全局 / 跟随系统 / 浅色 / 深色), then the theme is resolved <i>for</i> that mode.
    /// </summary>
    private (Theme Global, Theme Theme, bool IsDark) ResolveLauncherTheme(LauncherSettings launcher)
    {
        var global = PanelAppearanceResolver.ResolveEffectiveTheme(settings, this);
        var appIsDark = ActualThemeVariant == ThemeVariant.Dark;
        var isDark = launcher.ResolveIsDark(global, appIsDark, PanelAppearanceResolver.IsSystemDark(appIsDark));
        return (global, launcher.ResolveTheme(global, isDark), isDark);
    }

    /// <summary>
    /// Pin this window's theme variant to the launcher's mode. Guarded: setting it raises
    /// <c>ActualThemeVariantChanged</c>, which is one of the paths back into
    /// <see cref="ApplyAppearance"/>.
    /// </summary>
    private void ApplyThemeVariant(bool isDark)
    {
        var target = isDark ? ThemeVariant.Dark : ThemeVariant.Light;
        if (RequestedThemeVariant == target) return;

        applyingVariant = true;
        try
        {
            RequestedThemeVariant = target;
        }
        finally
        {
            applyingVariant = false;
        }
    }

    /// <summary>
    /// Windows flipped light/dark. 跟随系统 is the mode this exists for; the other modes resolve to
    /// the same answer, and re-applying is idempotent, so no mode test is needed here.
    /// </summary>
    private void OnPlatformColorValuesChanged(object? sender, PlatformColorValues e)
        => Dispatcher.UIThread.Post(() =>
        {
            if (IsVisible) ApplyAppearance();
        });

    /// <summary>
    /// The card fill for the background colour the launcher resolved (its own 背景色 or the global
    /// 纯色背景色 for the launcher's mode).
    /// <list type="bullet">
    /// <item><description><b>全彩</b> takes the colour as-is — that card is opaque by definition.</description></item>
    /// <item><description><b>毛玻璃</b> keeps the material's alpha and takes only the RGB: an opaque
    /// pick would hide the native blur behind a flat rectangle.</description></item>
    /// <item><description><b>液态玻璃</b> stays transparent here; its coating receives the colour
    /// through <see cref="LauncherSettings.ResolveTheme"/>, which is what the optics sample.</description></item>
    /// </list>
    /// </summary>
    private static IBrush ResolveCardBackground(PanelAppearance appearance, string hex)
    {
        if (!Color.TryParse(hex, out var color)) return appearance.CardBackground;

        return appearance.Surface switch
        {
            SurfaceStyle.FullColor => new SolidColorBrush(color),
            SurfaceStyle.LiquidGlass or SurfaceStyle.Tinted => appearance.CardBackground,
            _ => new SolidColorBrush(
                appearance.CardBackground is ISolidColorBrush { Color: var existing }
                    ? Color.FromArgb(existing.A, color.R, color.G, color.B)
                    : color),
        };
    }

    /// <summary>
    /// Accent-tinted selection, like macOS Spotlight's highlighted row. Falls back to a neutral
    /// wash when no accent is resolvable (headless checks, very early start-up).
    /// <para>
    /// The tint is the <b>shifted</b> accent, not the raw one: 强调色偏移 belongs to
    /// <see cref="AccentPalette"/>, and a launcher that kept the unshifted accent would show a
    /// selection pill in a colour no other surface uses.
    /// </para>
    /// </summary>
    private static IBrush BuildSelectionBrush(Theme theme, bool isDark)
    {
        var accent = TryResolveAccent(theme, isDark);
        if (accent is { } color)
        {
            var alpha = (byte)(isDark ? 72 : 56);
            return new SolidColorBrush(Color.FromArgb(alpha, color.R, color.G, color.B));
        }

        return new SolidColorBrush(isDark ? Color.FromArgb(40, 255, 255, 255) : Color.FromArgb(26, 0, 0, 0));
    }

    /// <summary>
    /// The capsule bar's <b>resting</b> fill, the first of the three steps a chip can be in:
    /// 初始 (this) → 鼠标选中 (<c>SpotlightTileHoverBrush</c>) → 当前
    /// (<c>SpotlightSelectionBrush</c>). The order is the contract: each step has to read as deeper
    /// than the one before it, on every material.
    /// <para>
    /// It follows the same inputs as the other two semantic brushes — the resolved material and the
    /// launcher's light/dark mode — because a wash is only "one step above the card" relative to
    /// what is behind it. 毛玻璃/液态玻璃 sample the desktop, so the resting step stays faint; 全彩
    /// paints an opaque card the user may have given a saturated 背景色, where a faint wash would
    /// vanish, so it gets a slightly deeper one (still below the hover step, which is 15/24 alpha).
    /// </para>
    /// </summary>
    /// <summary>
    /// The fill the 分类圆钮 wear when the card has no brush to share — 液态玻璃 paints its card
    /// with a live surface, and a 64 DIP circle cannot host one.
    /// <para>
    /// It is the same frosted tone and the same 不透明度 the app's own flat glass card resolves to
    /// (the acrylic fill: a neutral tint at <c>OpacityLevel × 220</c>), which is the closest static
    /// equivalent of that material. The alternative that was there before — the 6% chip wash, tuned
    /// to sit ON a card — reads as an empty hole once it is over bare desktop.
    /// </para>
    /// </summary>
    private static IBrush FrostedOrbFill(bool isDark, double opacity)
    {
        // Deliberately heavy: this is the UNDER-layer of a glass surface, and its only job is to be
        // there when that surface cannot render. A faint veil (the old 6% chip wash, or the glass
        // control's own 40% fallback) is what read as "还是半透明" over the desktop.
        var alpha = (byte)Math.Clamp(Math.Round(120 + opacity * 190), 200, 245);
        return new SolidColorBrush(isDark
            ? Color.FromArgb(alpha, 28, 28, 32)
            : Color.FromArgb(alpha, 245, 245, 248));
    }

    private static IBrush BuildChipRestBrush(PanelAppearance appearance, bool isDark)
    {
        var alpha = appearance.Surface switch
        {
            SurfaceStyle.FullColor => isDark ? (byte)18 : (byte)11,
            _ => isDark ? (byte)14 : (byte)9,
        };

        return new SolidColorBrush(
            isDark ? Color.FromArgb(alpha, 255, 255, 255) : Color.FromArgb(alpha, 0, 0, 0));
    }

    /// <summary>
    /// The selection accent: the base accent resolved by <see cref="AccentPalette.ResolveBaseAccent"/>
    /// (the user's own colour first, the system accent second), then moved by the stored
    /// <see cref="Theme.EffectiveAccentShift"/>.
    /// <para>
    /// The base comes from <see cref="AccentPalette.TryGetSystemAccent"/> rather than the
    /// <c>SystemAccentColor</c> resource when one is available: the accent ramp has already baked
    /// the shift into that resource, so shifting it here would apply the user's 偏移 twice. The
    /// resource is the fallback for a host with no platform settings (headless checks), where it is
    /// the only accent there is.
    /// </para>
    /// <para>
    /// The direction is the ramp's own (<c>ThemeResourceHelper.ApplyAccentRamp</c>): toward white on
    /// a dark card, toward black on a light one. The accent is being lifted <i>off</i> its card, so
    /// the pill has to travel the same way the accent it is tinted with travelled — the opposite
    /// direction would put the selection in a shade that exists nowhere else in the app.
    /// </para>
    /// <para>
    /// 0% is a no-op by construction — <see cref="AccentPalette.Shift"/> returns the input colour
    /// itself — so every settings file written before 强调色偏移 existed resolves to exactly the
    /// tint it had before.
    /// </para>
    /// </summary>
    private static Color? TryResolveAccent(Theme theme, bool isDark)
    {
        var manual = string.IsNullOrWhiteSpace(theme.AccentColor) ? null : theme.AccentColor;
        if (AccentPalette.ResolveBaseAccent(manual, SystemAccentBase()) is not { } baseAccent)
            return null;

        return AccentPalette.Shift(baseAccent, towardWhite: isDark, theme.EffectiveAccentShift);
    }

    /// <summary>
    /// The unshifted system accent: the live OS colour when there is a platform, otherwise the
    /// <c>SystemAccentColor</c> resource a host (or a check) provided.
    /// </summary>
    private static Color? SystemAccentBase()
    {
        if (AccentPalette.TryGetSystemAccent() is { } live) return live;

        try
        {
            if (Application.Current?.Resources.TryGetResource("SystemAccentColor", null, out var value) == true
                && value is Color systemAccent)
            {
                return systemAccent;
            }
        }
        catch
        {
            // Accent is decorative; never let its lookup break the open path.
        }

        return null;
    }

    /// <summary>
    /// Checks-only seam: the selection brush a theme resolves to, so a check can prove the pill
    /// follows 强调色偏移 (and that 0% is the same colour it always was) without a rendered window.
    /// </summary>
    public static IBrush SelectionBrushForChecks(Theme theme, bool isDark)
        => BuildSelectionBrush(theme, isDark);

    /// <summary>
    /// Clip the native window to the card's rounded rectangle for the materials that rely on the
    /// OS backdrop (毛玻璃). The other two composite with 32-bit alpha, where a 1-bit region would
    /// only add aliased corners. Mirrors <c>SecondaryPanelWindow.ApplyWindowRegion</c>.
    /// </summary>
    private void ApplyWindowRegion(Theme theme, double radiusDip)
    {
        var handle = TryGetPlatformHandle()?.Handle;
        if (handle == null || handle.Value == IntPtr.Zero) return;

        if (!theme.UsesNativeBlur)
        {
            InteropService.ClearWindowRegion(handle.Value);
            return;
        }

        var scaling = Screens.ScreenFromWindow(this)?.Scaling ?? (DesktopScaling > 0 ? DesktopScaling : 1.0);
        if (scaling <= 0) scaling = 1.0;

        var width = Math.Max(1, (int)Math.Round(ClientSize.Width * scaling));
        var height = Math.Max(1, (int)Math.Round(ClientSize.Height * scaling));
        var radius = Math.Clamp((int)Math.Round(radiusDip * scaling), 0, Math.Min(width, height) / 2);

        // 分类圆钮: while they are out the window is wider than the card, and this material paints
        // its backdrop strictly inside the region — a card-only region would delete the circles from
        // the screen, a window-only one would leave a blurred slab behind them. The region is the
        // union of the card's rounded rect and the four discs, cut from the same numbers the layout
        // uses (the cluster is right-aligned in the window, the card sits at the left edge).
        var circles = OrbRegionDiscs(scaling, ClientSize);
        var cardWidth = Math.Max(1, (int)Math.Round(Math.Min(Card.Width > 0 ? Card.Width : ClientSize.Width, ClientSize.Width) * scaling));
        var cardHeight = Math.Max(1, (int)Math.Round(Math.Min(Card.Height > 0 ? Card.Height : ClientSize.Height, ClientSize.Height) * scaling));
        var cardTop = (int)Math.Round(SurfaceTopInset * scaling);

        if (circles.Count > 0)
        {
            InteropService.SetWindowRegionUnion(handle.Value, 0, cardTop, cardWidth, cardHeight, radius, circles);
            return;
        }

        // The card, not the window: the strip above it is the summon rise's headroom and must stay
        // outside the region or 毛玻璃 would paint a blurred band over the desktop there.
        InteropService.SetWindowRegion(handle.Value, 0, cardTop, cardWidth, cardHeight, radius);
    }

    /// <summary>
    /// The four discs the 分类圆钮 cover, in device pixels, for the native region — empty while they
    /// are away. Read from the layout's own numbers (a right-aligned cluster of four diameters and
    /// three gutters, vertically centred) rather than from the controls' bounds, because this also
    /// runs on frames where the card is mid-flight and the circles have not been re-arranged yet.
    /// </summary>
    private List<(int X, int Y, int Size)> OrbRegionDiscs(double scaling, Size client)
    {
        var discs = new List<(int X, int Y, int Size)>();
        if (orbRoom <= 0.5 || orbDiameter <= 0 || client.Width <= 0 || client.Height <= 0) return discs;

        var size = Math.Max(1, (int)Math.Round(orbDiameter * scaling));
        // Same numbers as ApplyOrbClusterGeometry: centred on the BAR (which starts SurfaceTopInset
        // down), right-aligned with the trailing air left out.
        var top = (int)Math.Round(
            (SurfaceTopInset + Math.Max(0, (SearchBarHeight - orbDiameter) / 2)) * scaling);
        var left = client.Width - CategoryOrbTrailGap - (4 * orbDiameter + 3 * CategoryOrbGap);

        for (var i = 0; i < 4; i++)
        {
            var x = (int)Math.Round((left + i * (orbDiameter + CategoryOrbGap)) * scaling);
            discs.Add((x, top, size));
        }

        return discs;
    }

    /// <summary>
    /// Re-cut the native region for the window's CURRENT client size. Called on every resize:
    /// the 毛玻璃 region is a bitmap of the card at one size, and a window that grew for the
    /// preview column while keeping the old region renders that column outside the HWND — the
    /// reported "亚克力主题下预览栏无法弹出".
    /// </summary>
    private void RefreshWindowRegion()
    {
        if (!IsVisible) return;

        var launcher = settings.Get().EffectiveLauncher;
        var (_, theme, _) = ResolveLauncherTheme(launcher);

        // The card's own radius, not the configured one: on the bare bar that is the capsule, and
        // mid-morph it is whatever the last frame drew. The region and the shape must agree, or the
        // OS backdrop pokes out of the bar's rounded ends.
        var radius = Card.CornerRadius.TopLeft > 0
            ? Card.CornerRadius.TopLeft
            : launcher.EffectiveCornerRadius(settings.Get().Dimensions.Radius);
        ApplyWindowRegion(theme, radius);
    }

}
