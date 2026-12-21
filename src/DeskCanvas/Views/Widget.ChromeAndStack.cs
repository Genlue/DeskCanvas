using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DeskCanvas.Core.Interfaces;
using DeskCanvas.Core.Models;
using DeskCanvas.Core.Models.Settings;
using DeskCanvas.Contracts;
using DeskCanvas.Locales;
using DeskCanvas.Runtime;
using DeskCanvas.Services;
using DeskCanvas.UI.Animation;
using DeskCanvas.Views.Controls;

namespace DeskCanvas.Views;

public partial class Widget
{
    public bool ShowEditButton => editWidgetWindow != null;
    public string Edit => $"{Locale.Widget_Edit} \"{LocalizedDisplayName}\"";
    public string CurrentStackedChildTitle => StackWidget?.CurrentChildTitle ?? string.Empty;

    public string LocalizedDisplayName
    {
        get
        {
            var layout = widgetLayoutProvider.Get();
            var provider = App.Services?.GetService(typeof(IAssemblyProvider)) as IAssemblyProvider;
            return GlassUiBridgeService.ResolveLocalizedWidgetLabelStatic(provider, layout.Type, layout.SubType).Title;
        }
    }

    public Theme GetContextMenuGlassMaterial()
    {
        var baseTheme = GlassMaterial;
        var lg = (baseTheme.LiquidGlass ?? new LiquidGlassSettings()) with
        {
            Clarity = 100,
            FaceOpacity = 100,
        };
        return (baseTheme with
        {
            Surface = SurfaceStyle.LiquidGlass,
            WidgetStyle = WidgetStyle.Clear,
            LiquidGlass = lg,
        }).NormalizeForSurface();
    }

    public bool IsFreeformSpanWidget => ContentPresenter?.Content is not null and not IFixedSizeWidget;

    public IReadOnlyList<(int Columns, int Rows, string Label)> GetContextMenuSizeOptions()
    {
        if (IsFreeformSpanWidget)
            return [];

        var supported = new HashSet<(int, int)>();
        if (FixedSizeWidget is { } fixedWidget)
        {
            foreach (var s in fixedWidget.PresetSpans) supported.Add(s);
            foreach (var s in fixedWidget.AllowedBaseSpans) supported.Add(s);
        }
        else if (IsMapWidget)
        {
            supported.Add((2, 2));
            supported.Add((4, 2));
            supported.Add((4, 4));
        }

        var ordered = new (int C, int R, string Label)[]
        {
            (1, 1, "极小"),
            (2, 2, "小"),
            (4, 2, "中"),
            (4, 4, "大"),
            (8, 4, "超大"),
            (4, 8, "超大竖排"),
        };

        var result = new List<(int, int, string)>();
        if (supported.Count > 0)
        {
            foreach (var (c, r, label) in ordered)
            {
                if (supported.Contains((c, r)))
                    result.Add((c, r, label));
            }
            foreach (var (c, r) in supported.OrderBy(x => x.Item1 * x.Item2).ThenBy(x => x.Item1))
            {
                if (!result.Any(x => x.Item1 == c && x.Item2 == r))
                    result.Add((c, r, $"{c}×{r}"));
            }
        }
        else
        {
            result.Add((2, 2, "小"));
            result.Add((4, 2, "中"));
            result.Add((4, 4, "大"));
            result.Add((4, 8, "超大竖排"));
        }

        return result;
    }

    public bool IsStackWidget =>
        StackWidget != null
        || widgetLayoutProvider.Get().Type is "Stack" or "StackWidgets"
        || widgetLayoutProvider.Get().SubType is "WidgetStackView" or "WidgetStack";

    private static bool IsZh => System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.Equals("zh", StringComparison.OrdinalIgnoreCase);

    public bool ShowNormalEditButton => !IsStackWidget && ShowEditButton;
    public bool ShowStackEditButton => IsStackWidget && ShowEditButton;
    public bool CanEditStackedWidgetChild => StackWidget?.CanEditCurrentChild == true;
    public string EditStackTitle => IsZh ? "编辑重叠组件…" : "Edit Widget Stack…";
    public string EditStackChildTitle => $"{Locale.Widget_Edit} \"{StackWidget?.CurrentChildTitle ?? ""}\"";

    public string Preset4x2StdTitle => IsZh ? "4×2 (标准 100%)" : "4×2 (Standard 100%)";
    public string Preset6x3ScaleTitle => IsZh ? "6×3 (等比放大 150%)" : "6×3 (Scaled 150%)";
    public string Preset8x4ScaleTitle => IsZh ? "8×4 (等比放大 200%)" : "8×4 (Scaled 200%)";
    public string Preset1x1SmallTitle => IsZh ? "1×1 (小 100%)" : "1×1 (Small 100%)";
    public string Preset2x2SquareStdTitle => IsZh ? "2×2 (标准 200%)" : "2×2 (Standard 200%)";
    public string Preset3x3MediumTitle => IsZh ? "3×3 (中 300%)" : "3×3 (Medium 300%)";
    public string Preset4x4LargeTitle => IsZh ? "4×4 (大 400%)" : "4×4 (Large 400%)";
    public string Preset2x2BaseStdTitle => IsZh ? "2×2 (标准 100%)" : "2×2 (Standard 100%)";
    public string Preset3x3ScaleTitle => IsZh ? "3×3 (等比放大 150%)" : "3×3 (Scaled 150%)";
    public string Preset4x4ScaleTitle => IsZh ? "4×4 (等比放大 200%)" : "4×4 (Scaled 200%)";
    public string PresetMap2x2Title => IsZh ? "2×2 (小号方形 200%)" : "2×2 (Small Square 200%)";
    public string PresetMap4x2Title => IsZh ? "4×2 (中号横版 400×200%)" : "4×2 (Medium Wide 400×200%)";
    public string PresetMap4x4Title => IsZh ? "4×4 (大号全景 400×400%)" : "4×4 (Large Panoramic 400×400%)";

    public void EditCurrentStackedWidget()
    {
        StackWidget?.EditCurrentChild(this);
    }

    /// <summary>
    /// Adaptively scale corner radius for widgets of different sizes.
    /// 1x1 small widgets scale to ~55% (iOS app icon style, balanced curvature).
    /// 1xN or Nx1 strip widgets scale to ~72% (prevents excessive rounding on the short edge).
    /// Standard and large widgets (2x2, 4x2, etc.) keep the full configured radius.
    /// </summary>
    private double ResolveEffectiveRadius(double baseRadius)
    {
        if (baseRadius <= 0) return 0;

        int cols = 2, rows = 2;
        if (pendingSpan.HasValue)
        {
            cols = pendingSpan.Value.Columns;
            rows = pendingSpan.Value.Rows;
        }
        else if (manualSpan.HasValue)
        {
            cols = manualSpan.Value.Columns;
            rows = manualSpan.Value.Rows;
        }
        else
        {
            try
            {
                (cols, rows) = GetSpan();
            }
            catch { }
        }

        var width = ClientSize.Width > 0 ? ClientSize.Width : Width;
        var height = ClientSize.Height > 0 ? ClientSize.Height : Height;
        var margin = WidgetMargin.Left;
        var cardW = Math.Max(1, width - 2 * margin);
        var cardH = Math.Max(1, height - 2 * margin);
        var minSide = Math.Min(cardW, cardH);

        // 1x1 small widget (single file, icon tile, or <= 90px square)
        if ((cols <= 1 && rows <= 1) || minSide <= 90)
        {
            return Math.Max(4, Math.Round(baseRadius * 0.55));
        }

        // 1xN or Nx1 strip widget (e.g. 2x1, 4x1, 1x2, 1x4, or short edge <= 125px)
        if (cols <= 1 || rows <= 1 || minSide <= 125)
        {
            return Math.Max(6, Math.Round(baseRadius * 0.72));
        }

        return baseRadius;
    }

    public double EffectiveBaseRadius =>
        ScreenConfig?.Radius
        ?? appSettingsProvider.Get().Dimensions.Radius;

    public CornerRadius Radius => (isFrameless || GlassMaterial.UseNativeFrame)
        ? new(0)
        : new(ResolveEffectiveRadius(EffectiveBaseRadius) / ScreenScaling);

    /// <summary>
    /// Concentric inner corner radius for cards/boxes placed inside the widget (e.g. Translator textboxes, Clipboard item cards).
    /// Follows Apple HIG concentric curvature: R_inner ≈ round(R_outer * 0.70). If outer is square (0), inner is 0.
    /// </summary>
    public CornerRadius InnerRadius
    {
        get
        {
            var r = Radius.TopLeft;
            if (r <= 0) return new CornerRadius(0);
            return new CornerRadius(Math.Max(2, Math.Round(r * 0.70)));
        }
    }

    /// <summary>
    /// Concentric pill / button corner radius for controls placed inside the widget (e.g. language menu pills, action buttons).
    /// </summary>
    public CornerRadius PillRadius
    {
        get
        {
            var r = Radius.TopLeft;
            if (r <= 0) return new CornerRadius(0);
            return new CornerRadius(Math.Max(2, Math.Round(r * 0.40)));
        }
    }

    /// <summary>
    /// Publish dynamic corner radius resources to the widget's ResourceDictionary so child views can bind via DynamicResource.
    /// </summary>
    private void UpdateAdaptiveRadiusResources()
    {
        var cardRadius = Radius;
        var innerRadius = InnerRadius;
        var pillRadius = PillRadius;

        Resources["WidgetCardCornerRadius"] = cardRadius;
        Resources["WidgetInnerCornerRadius"] = innerRadius;
        Resources["WidgetPillCornerRadius"] = pillRadius;

        // 菜单圆角不在此处跟随卡片半径（历史教训：四处命令式覆写让 XAML 的圆角永远
        // 不生效）。菜单的 CornerRadius 只由 WidgetContextMenu 样式决定；打开时的
        // Clip / 原生区域裁剪在 OnContextMenuOpened 里按 ContextMenuCornerRadius 对齐。

        Notify(nameof(Radius));
        Notify(nameof(InnerRadius));
        Notify(nameof(PillRadius));
    }

    /// <summary>
    /// The theme this window renders with. Usually the shared theme; while 失焦自动切换 is
    /// enabled it is the shared parameters with <b>this window's own screen's</b> state
    /// substituted (light/dark pair + optional surface material) — so two screens can show
    /// two materials at once, and a window whose screen cannot be resolved falls back to the
    /// uniform state theme.
    /// </summary>
    public Theme GlassMaterial
    {
        get
        {
            var settings = appSettingsProvider.Get();
            return FocusCoordinator?.ResolveWindowTheme(settings, this) ?? settings.Theme;
        }
    }

    /// <summary>
    /// True when a FullColor widget opts into a macOS-style liquid-glass outer frame
    /// (e.g. circular Analog Clock whose 4 corners around the dial are refractive glass).
    /// </summary>
    private bool UsesColorfulGlassFrame =>
        !isFrameless
        && GlassMaterial.IsColorful
        && ContentPresenter?.Content is IWidgetSurfaceHints { UsesGlassFrameInColorful: true };

    /// <summary>
    /// Material handed to <see cref="Controls.LiquidGlassSurface"/>. When a FullColor widget
    /// requests a glass outer frame, synthesizes a LiquidGlass material inheriting the user's
    /// current optical parameters and light/dark mode.
    /// </summary>
    public Theme SurfaceGlassMaterial
    {
        get
        {
            var mat = GlassMaterial;
            if (!UsesColorfulGlassFrame || mat.UsesRenderedGlass) return mat;
            return (mat with
            {
                Surface = SurfaceStyle.LiquidGlass,
                WidgetStyle = WidgetStyle.Clear,
            }).NormalizeForSurface();
        }
    }

    /// <summary>
    /// True when the card (or its outer frame in FullColor) is drawn by
    /// <see cref="Controls.LiquidGlassSurface"/>.
    /// </summary>
    public bool ShowsGlassMaterial => !isFrameless && (GlassMaterial.UsesRenderedGlass || UsesColorfulGlassFrame);

    private DeskCanvas.Core.Interfaces.IStackWidget? activeStackWidget;

    /// <summary>The decoration overlay provider for the current content (null = no overlay).</summary>
    private IWidgetOverlayProvider? overlayProvider;

    /// <summary>The overlay control handed over by the provider; one instance per host window.</summary>
    private Control? overlayControl;

    /// <summary>
    /// The hosted content's stack contract (if any). Behavior query only — kept here so the
    /// chord gesture, the edit path and the drop coordinator keep working unchanged for new
    /// providers and legacy adapters alike.
    /// </summary>
    public DeskCanvas.Core.Interfaces.IStackWidget? StackWidget =>
        activeStackWidget ?? (ContentPresenter?.Content as DeskCanvas.Core.Interfaces.IStackWidget);

    private void AttachStackWidget(object? content)
    {
        if (activeStackWidget != null)
        {
            activeStackWidget.IndicatorItemsChanged -= OnStackIndicatorsChanged;
            activeStackWidget = null;
        }

        if (content is DeskCanvas.Core.Interfaces.IStackWidget stack)
        {
            activeStackWidget = stack;
            activeStackWidget.IndicatorItemsChanged += OnStackIndicatorsChanged;
        }

        AttachOverlay();

        Notify(nameof(IsStackWidget));
        Notify(nameof(ShowNormalEditButton));
        Notify(nameof(ShowStackEditButton));
        Notify(nameof(CanEditStackedWidgetChild));
        Notify(nameof(EditStackChildTitle));
    }

    /// <summary>
    /// Wire the generic decoration overlay (W10): the content may hand over a decoration
    /// control through <see cref="IWidgetOverlayProvider"/> (the Stack widget does since its
    /// dots moved into the plugin). Content that only implements the legacy
    /// <c>IStackWidget</c> contract (deployed older DLLs) reaches the same slot through
    /// <see cref="LegacyStackOverlayAdapter"/>, so its pagination dots survive the host-side
    /// cleanup. The overlay control is created once by the provider per host instance —
    /// never here, never per getter access.
    /// </summary>
    private void AttachOverlay()
    {
        OverlayHost.Content = null;
        overlayControl = null;
        overlayProvider = null;

        var content = ContentPresenter?.Content;
        if (content == null) return;

        var provider = content switch
        {
            IWidgetOverlayProvider own => own,
            DeskCanvas.Core.Interfaces.IStackWidget legacy => new LegacyStackOverlayAdapter(legacy),
            _ => null,
        };

        if (provider?.Overlay is not { } overlay) return;

        // One visual child per window: if the control is still rooted in another window,
        // refuse to attach rather than throwing from the ContentPresenter or silently
        // stealing the child.
        if (TopLevel.GetTopLevel(overlay) is Window { } other && !ReferenceEquals(other, this)) return;

        overlayProvider = provider;
        overlayControl = overlay;
        OverlayHost.Content = overlay;
        UpdateOverlayLayout();
    }

    /// <summary>
    /// (Re-)apply the overlay placement from the provider's <see cref="WidgetOverlayHints"/>:
    /// outside-card strips sit in the rightmost margin (1 DIP off the grid line);
    /// inside-card strips (and out-of-card strips the provider refuses to relocate during
    /// native-blur clipping) sit over the card's right edge. Native acrylic moves any
    /// <see cref="WidgetOverlayHints.InsetOnNativeBlur"/> strip inside the card — the historic
    /// StackIndicatorsMargin semantics, now expressed as a contract instead of a host-side
    /// Stack branch. Region merging itself stays here (ApplyWidgetRegion / InteropService).
    /// </summary>
    private void UpdateOverlayLayout()
    {
        if (overlayControl == null) return;

        var theme = GlassMaterial;
        var hints = overlayProvider!.OverlayHints;

        var nativeBlurClip = !isFrameless && theme.UsesNativeBlur && !theme.UseNativeFrame;
        // An out-of-card strip would be clipped/flooded by the native blur region: honour the
        // provider's inset hint, and fall back to the inset when the provider asks for a
        // region merge the single-rect GDI region cannot express.
        var inset = nativeBlurClip && (hints.InsetOnNativeBlur
            || (hints.MergeBoundsIntoWindowRegion && hints.Placement == WidgetOverlayPlacement.OutsideCardRight));
        var inside = inset || hints.Placement == WidgetOverlayPlacement.InsideCardRight;

        OverlayHost.Margin = inside
            ? new Thickness(0, 0, WidgetMargin.Right + 1, 0)
            : new Thickness(0, 0, 1, 0);
        if (!double.IsNaN(hints.HitAreaHeight))
            OverlayHost.MinHeight = hints.HitAreaHeight;

        var width = ClientSize.Width > 0 ? ClientSize.Width : Width;
        var height = ClientSize.Height > 0 ? ClientSize.Height : Height;
        overlayProvider.OnOverlayLayoutChanged(new WidgetOverlayLayoutContext(
            Math.Max(0, width - 2 * WidgetMargin.Left),
            Math.Max(0, height - 2 * WidgetMargin.Top),
            WidgetMargin,
            ScreenScaling,
            NativeBlurActive: nativeBlurClip,
            Frameless: isFrameless,
            InsetApplied: inset));
    }

    private void OnStackIndicatorsChanged(object? sender, EventArgs e)
    {
        try
        {
            Notify(nameof(CanEditStackedWidgetChild));
            Notify(nameof(EditStackChildTitle));
            ApplyWidgetRegion();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[Widget] OnStackIndicatorsChanged error: {ex.Message}");
        }
    }

    // ---- 重叠组件的切页手势（中键 + 滚轮） ----

    /// <summary>True while the middle button is held over this widget (the switch chord's held state).</summary>
    private bool stackMiddleButtonChord;

    private void OnStackChordPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (StackWidget == null) return;

        var point = e.GetCurrentPoint(this);
        if (point.Properties.IsMiddleButtonPressed)
            stackMiddleButtonChord = true;
        else if (point.Properties.IsLeftButtonPressed || point.Properties.IsRightButtonPressed)
            stackMiddleButtonChord = false;
    }

    private void OnStackChordPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (e.InitialPressMouseButton == MouseButton.Middle)
            stackMiddleButtonChord = false;
    }

    /// <summary>
    /// Whether the switch chord's button is held right now.
    /// <para>
    /// The live state from the event is the primary signal. The cached flag is only a fallback:
    /// an inner control (Button, ScrollViewer content, a drag-aware child) captures the pointer
    /// on press, and a capture makes the window see a spurious "pointer left" — the cached flag
    /// was cleared there while the middle button was still down, so every subsequent wheel tick
    /// over that control was ignored ("only the non-interactive padding switches pages").
    /// </para>
    /// </summary>
    private bool IsMiddleButtonChordHeld(PointerEventArgs e) =>
        stackMiddleButtonChord || e.GetCurrentPoint(this).Properties.IsMiddleButtonPressed;

    /// <summary>
    /// 中键+滚轮切换重叠组件: hold the middle button anywhere over the widget and roll the
    /// wheel to page through the stack — no aiming for the dots strip required. Runs on the
    /// tunnel route ahead of every inner control, and marks the wheel handled so neither the
    /// stacked children's ScrollViewers nor the dots strip react to the same tick (no double
    /// switch). The dots strip's own wheel handler (inside the decoration overlay) stays in
    /// charge when the middle button is up, exactly as before.
    /// </summary>
    private void OnStackChordWheelChanged(object? sender, PointerWheelEventArgs e)
    {
        if (StackWidget is not { } stack || stack.IndicatorItems is not { Count: > 1 } list) return;
        if (!IsMiddleButtonChordHeld(e)) return;

        try
        {
            // Re-arm the cached flag from the live state: a capture-induced exit may have
            // cleared it mid-gesture, and the following wheel ticks should keep working even
            // on platforms that only report the button state on the press.
            if (e.GetCurrentPoint(this).Properties.IsMiddleButtonPressed)
                stackMiddleButtonChord = true;

            if (stack.IsTransitionActive)
            {
                e.Handled = true;
                return;
            }

            var currentIndex = list.FirstOrDefault(i => i.IsActive)?.Index ?? 0;
            var nextIndex = e.Delta.Y > 0
                ? (currentIndex - 1 + list.Count) % list.Count
                : (currentIndex + 1) % list.Count;
            stack.SwitchToIndex(nextIndex);
            e.Handled = true;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[Widget] OnStackChordWheelChanged error: {ex.Message}");
        }
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        // The chord is a press-and-scroll gesture inside the widget: leaving the window ends it
        // (a release outside would otherwise leave the flag stuck on). Never end it while the
        // middle button is still down — an inner control's pointer capture raises the same
        // "pointer exited" on the window even though the pointer never left the card.
        if (!e.GetCurrentPoint(this).Properties.IsMiddleButtonPressed)
            stackMiddleButtonChord = false;
    }

    /// <summary>
    /// True when the card should draw the specular outline itself instead of leaving it to the
    /// wallpaper-sampled renderer: every material except 液态玻璃, on the rounded card, with no
    /// native frame. 毛玻璃 (OS acrylic) and 全彩 (solid fill) have no shader to light their rim,
    /// so the host overlays the same highlight they used to get from 描边.
    /// </summary>
    public bool ShowsSpecularHighlight =>
        !isFrameless && !IsStackWidget && !GlassMaterial.UsesRenderedGlass && !UsesColorfulGlassFrame && !GlassMaterial.UseNativeFrame;

    /// <summary>Independent FullColor top/bottom edge glow strength (0–200%, 100% = 1.0× reference).</summary>
    public double HighlightStrength => GlassMaterial.EffectiveFullColorHighlight;

    /// <summary>Rim light direction in degrees, shared with the liquid-glass shader.</summary>
    public double HighlightAngle => GlassMaterial.EffectiveLiquidGlass.HighlightAngle;

    /// <summary>
    /// Margin between the widget content and the grid lines (manual grid mode).
    /// </summary>
    public double EffectiveMargin =>
        ScreenConfig?.Margin
        ?? appSettingsProvider.Get().Dimensions.Margin;

    public Thickness WidgetMargin => isFrameless ? new Thickness(0) : new Thickness(EffectiveMargin);

    private static readonly IBrush DefaultColorfulLightBrush = new LinearGradientBrush
    {
        StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
        EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
        GradientStops =
        {
            new GradientStop(Color.Parse("#FFFFFF"), 0.0),
            new GradientStop(Color.Parse("#F4F5F7"), 1.0),
        }
    };

    private static readonly IBrush DefaultColorfulDarkBrush = new LinearGradientBrush
    {
        StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
        EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
        GradientStops =
        {
            new GradientStop(Color.Parse("#242428"), 0.0),
            new GradientStop(Color.Parse("#1A1A1D"), 1.0),
        }
    };

    public IBrush WidgetCardBackground
    {
        get
        {
            if (isFrameless || IsStackWidget) return Brushes.Transparent;
            if (_holdColorfulBackdrop && _heldColorfulBrush != null) return _heldColorfulBrush;
            var theme = GlassMaterial;
            var variant = ActualThemeVariant;
            if (theme.IsColorful)
            {
                // macOS-style partial liquid glass in FullColor (e.g. circular clock corners):
                // keep card background transparent so LiquidGlassSurface shows around the dial.
                if (UsesColorfulGlassFrame) return Brushes.Transparent;

                // 可选外观提示（W10 §9.1）：内容视图通过 IWidgetSurfaceHints 声明自己的
                // Colorful 卡片画刷资源键，宿主从该组件自己的资源上下文按明暗变体解析；
                // 不再按视图类型名（Forecast/ProgressView…）分支。键解析不到（或内容
                // 未实现接口，包括旧版 DLL）自然退回下方通用 macOS 细腻质感渐变。
                if (ContentPresenter?.Content is IWidgetSurfaceHints hints)
                {
                    if (hints.ColorfulBackgroundResourceKey is { Length: > 0 } key
                        && ContentPresenter.Content is Control hintedHost
                        && ThemeScopeResolver.TryFindResource<IBrush>(hintedHost, key, variant, out var hintedBrush)
                        && hintedBrush != null)
                    {
                        return hintedBrush;
                    }

                    // Full-bleed self-painted Flush cards (e.g. macOS widgets) draw their own
                    // rounded background inside Render(). Returning Transparent here prevents a
                    // white host Border behind them from bleeding out as a 1px white AA halo.
                    if (hints.ColorfulBackgroundResourceKey == null
                        && ContentPresenter.Content is Control flushHost
                        && flushHost.Classes.Contains("Flush"))
                    {
                        return Brushes.Transparent;
                    }
                }

                return variant == Avalonia.Styling.ThemeVariant.Dark
                    ? DefaultColorfulDarkBrush
                    : DefaultColorfulLightBrush;
            }

            // Rendered glass (液态玻璃 / 新液态玻璃): the card stays transparent — the
            // LiquidGlassSurface layer draws the material (see ShowsGlassMaterial).
            if (theme.UsesRenderedGlass) return Brushes.Transparent;

            // 毛玻璃 / 纯色: the card is the user's background color coated with the shared
            // opacity. Computed here — instead of the surface dictionaries' WidgetBackground
            // resource — so a per-state surface selection can differ per window (the resource
            // is app-wide and would show whichever dictionary was loaded last).
            var dark = variant == Avalonia.Styling.ThemeVariant.Dark;
            var hex = dark ? theme.EffectiveSolidBackgroundDark : theme.EffectiveSolidBackgroundLight;
            var fallback = dark
                ? DeskCanvas.Core.Models.Settings.Theme.DefaultSolidBackgroundDark
                : DeskCanvas.Core.Models.Settings.Theme.DefaultSolidBackgroundLight;
            return new SolidColorBrush(ThemeResourceHelper.ParseColor(hex, fallback), theme.OpacityLevel);
        }
    }

    /// <summary>
    /// Context-menu size section title: "Grid size", with the current cell span.
    /// </summary>
    public string SizeMenuTitle
    {
        get
        {
            var (columns, rows) = CurrentSpan;
            return $"{Locale.Widget_Size_Grid} · {columns}×{rows}";
        }
    }

    /// <summary>The widget's current cell span for the active grid.</summary>
    public (int Columns, int Rows) CurrentSpan
    {
        get
        {
            // During a preset resize animation the pixel size carries intermediate
            // values — report the target span until it settles.
            if (pendingSpan is { } target) return target;

            manualSpan ??= GetSpan();
            return manualSpan.Value;
        }
    }

    /// <summary>Target span of an in-flight preset resize animation (null when idle).</summary>
    private (int Columns, int Rows)? pendingSpan;

    public WindowDecorations WidgetSystemDecorations => GlassMaterial.UseNativeFrame
        ? WindowDecorations.BorderOnly
        : WindowDecorations.None;

    public bool WidgetExtendClientArea => GlassMaterial.UseNativeFrame;
}
