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
using Avalonia.Media.Imaging;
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
    /// <summary>
    /// Size the content presenter to the card's inner area (the grid cell minus the
    /// widget margin). Without an explicit size the presenter measures the widget
    /// view with an unbounded width: views whose layout depends on their width
    /// (e.g. the monitor's left-aligned ring and percentage text) collapse to their
    /// natural content width, so the whole card no longer fills the cell and the
    /// icon position shifts with the text width.
    /// </summary>
    private void UpdateContentSize()
    {
        // ClientSize is only available once the native window exists; before that
        // the window size properties carry the same value (client == window with
        // WindowDecorations.None, which is the widget's normal mode).
        var width = ClientSize.Width > 0 ? ClientSize.Width : Width;
        var height = ClientSize.Height > 0 ? ClientSize.Height : Height;
        if (width <= 0 || height <= 0) return;

        if (isFrameless)
        {
            Border.Width = width;
            Border.Height = height;
            Border.Margin = new Thickness(0);
            Border.BorderThickness = new Thickness(0);
            Border.CornerRadius = new CornerRadius(0);
            Border.BorderBrush = null;
            Border.Background = Brushes.Transparent;

            ContentPresenter.Width = width;
            ContentPresenter.Height = height;
            ContentPresenter.Clip = null;

            UpdateAdaptiveRadiusResources();
            return;
        }

        var margin = WidgetMargin.Left;
        var cardW = Math.Max(1, width - 2 * margin);
        var cardH = Math.Max(1, height - 2 * margin);

        Border.Width = cardW;
        Border.Height = cardH;
        if (SpecularRimLayer != null)
        {
            SpecularRimLayer.Width = cardW;
            SpecularRimLayer.Height = cardH;
        }

        if (IsStackWidget)
        {
            ContentPresenter.Width = cardW;
            ContentPresenter.Height = cardH;
            ContentPresenter.Clip = null;
            UpdateAdaptiveRadiusResources();
            return;
        }

        ContentPresenter.Width = cardW;
        ContentPresenter.Height = cardH;

        UpdateAdaptiveRadiusResources();
        var r = Radius.TopLeft;
        // The rounded clip keeps every ordinary view's artwork inside the card. A view that
        // paints past the edge on purpose (the launchers' hover zoom — see
        // IWidgetSurfaceHints.AllowsCardOverflow) opts out: this clip, not the card Border, is
        // what cut a zoomed icon at the card edge. Under OS blur the native 1-bit region is the
        // real clip and cannot express a bleed, so those materials keep the rounded clip.
        ContentPresenter.Clip = ContentPaintsOutsideCard && !GlassMaterial.UsesNativeBlur
            ? null
            : new RectangleGeometry(new Rect(0, 0, cardW, cardH), r, r);
    }

    /// <summary>
    /// True when the hosted view declared that it draws outside the card's rounded edge
    /// (<see cref="IWidgetSurfaceHints.AllowsCardOverflow"/>). Read from the presenter's content
    /// rather than cached, so a view swapped at runtime is honoured on the next size pass.
    /// </summary>
    private bool ContentPaintsOutsideCard =>
        ContentPresenter?.Content is IWidgetSurfaceHints { AllowsCardOverflow: true };

    /// <summary>
    /// Smallest window that fits the content's measured minimum: the content
    /// DesiredSize already includes the view's own margin, so the window just adds
    /// the card margin. Kept side-effect-free so <c>WidgetAdaptiveChecks</c> can pin
    /// the math via reflection.
    /// </summary>
    internal static (double Width, double Height) ComputeContentMinWindowSize(
        Size contentDesired, Thickness windowMargin, double floor = 48)
    {
        var w = Math.Ceiling(contentDesired.Width + windowMargin.Left + windowMargin.Right);
        var h = Math.Ceiling(contentDesired.Height + windowMargin.Top + windowMargin.Bottom);
        return (Math.Max(floor, w), Math.Max(floor, h));
    }

    private (int x, int y, int cw, int ch, int cr)? lastAppliedRegion;

    /// <summary>
    /// True while a 1-bit rounded region is actually set on the HWND. Deliberately kept
    /// apart from <see cref="lastAppliedRegion"/> (pure geometry bookkeeping): forgetting the
    /// key must never be mistaken for "the native clip is already gone". The old single-field
    /// design made exactly that mistake on a material switch — the key was cleared before
    /// <see cref="ApplyWidgetRegion"/> ran, so its non-clipping branch skipped
    /// <c>ClearWidgetRegion</c> and left the acrylic clip (and the missing bottom rim edge)
    /// on screen until something rebuilt the window.
    /// </summary>
    private bool regionApplied;

    /// <summary>Remove the native clip if one is applied. Cheap and idempotent: it never
    /// touches the HWND when no region is set, so it can be called from any path without
    /// rebuilding the backdrop on every settings save.</summary>
    private void ClearWidgetClip()
    {
        lastAppliedRegion = null;
        if (!regionApplied) return;
        InteropService.ClearWidgetRegion(this);
        regionApplied = false;
    }

    /// <summary>
    /// Clip the native window (and therefore the OS-level acrylic backdrop) to the
    /// card rectangle: the grid cell inset by the widget margin, with the corner
    /// radius. Outside the card the window becomes fully transparent and
    /// click-through; the frosted glass never covers the empty grid cells.
    /// </summary>
    private void ApplyWidgetRegion()
    {
        // Frameless widgets manage their own window region and glyph clipping;
        // never clear or overwrite their region externally.
        if (isFrameless) return;

        // Native frame: no custom clipping.
        if (GlassMaterial.UseNativeFrame)
        {
            ClearWidgetClip();
            return;
        }

        // Only frosted glass (acrylic) needs native window clipping because OS DWM
        // applies acrylic blur to the entire HWND.
        // Liquid glass and solid surfaces do NOT use native blur; their transparent
        // margins and anti-aliased rounded corners composite via 32-bit per-pixel alpha,
        // so applying a 1-bit GDI region truncates the anti-aliased curved edge and creates jaggedness.
        bool needsClipping = GlassMaterial.UsesNativeBlur;

        if (!needsClipping)
        {
            ClearWidgetClip();
            return;
        }

        var scaling = ScreenScaling;
        // The region is a 1-bit GDI mask in whole device pixels. Derive its edges from the
        // card's own device rectangle once: rounding the client size and the margin apart
        // can leave the card's last row/column — exactly where the 1 px rim hairline sits —
        // outside the mask. Floor the near edges and ceil the far ones so the card's
        // anti-aliased boundary pixel is inside the clip as well, and note that
        // InteropService.SetWindowRegion adds the extra row/column CreateRoundRectRgn
        // silently drops — without that the mask ends one pixel above the card's bottom
        // edge and cuts the bottom hairline away (top survives because the near edge is
        // inclusive).
        var left = (int)Math.Floor(WidgetMargin.Left * scaling);
        var top = (int)Math.Floor(WidgetMargin.Top * scaling);
        var right = (int)Math.Ceiling((ClientSize.Width - WidgetMargin.Right) * scaling);
        var bottom = (int)Math.Ceiling((ClientSize.Height - WidgetMargin.Bottom) * scaling);

        var cardWidth = Math.Max(1, right - left);
        var cardHeight = Math.Max(1, bottom - top);
        // Same radius source as the card border/rim: Radius is already expressed in DIP so
        // that Radius × scaling is the configured device-pixel radius.
        var cardRadius = (int)Math.Round(Radius.TopLeft * scaling);

        // The decoration overlay (IWidgetOverlayProvider, e.g. the Stack pagination dots that
        // moved into the plugin) is placed inside the card on this surface per its
        // InsetOnNativeBlur hint — exactly because an out-of-card strip in the native region
        // would flood with the OS blur, and no fill for it works there: a translucent one
        // reads as frosted glass, an opaque one as a slab of a different material (see
        // UpdateOverlayLayout). The card rectangle alone therefore also covers the dots;
        // no extra strip is ever OR-ed in, and the region work stays entirely host-side.
        var key = (left, top, cardWidth, cardHeight, cardRadius);
        if (regionApplied && lastAppliedRegion == key) return;

        // Only remember the geometry when the OS actually took the region: before the HWND
        // exists (early layout passes) the call fails, and caching the key anyway would make
        // every later pass skip the clip until the size happened to change.
        var applied = InteropService.SetWidgetRegion(
            this,
            left,
            top,
            cardWidth,
            cardHeight,
            cardRadius);
        lastAppliedRegion = applied ? key : null;
        regionApplied = applied;
    }

    private void OnAppSettingsUpdated(object sender, AppSettings? oldData, AppSettings newData)
    {
        if (tornDown) return;
        // The tray icon can also be switched from the tray menu itself.
        Notify(nameof(TrayIconVisible));

        // Grid geometry changed → re-apply the grid-driven size and
        // re-snap the position while keeping the cell span.
        if (oldData?.Grid != newData.Grid)
        {
            manualSpan ??= GetSpan();
            var (columns, rows) = manualSpan.Value;

            SetMinMaxSize(false);
            gridService.SetSize(this, columns, rows);
            SetMinMaxSize(true);
            AfterMove();
            AfterResize();
            Notify(nameof(SizeMenuTitle));
        }

        if (oldData?.Dimensions != newData.Dimensions)
        {
            AfterMove();
            AfterResize();
        }

        // Make bound properties reactive so style changes apply immediately
        // (margin from grid lines, corner radius, context menu, and the
        // 高光 specular rim…).
        if (oldData?.Dimensions != newData.Dimensions || oldData?.Theme != newData.Theme)
        {
            // Never write _lastWasColorful from oldData here: FocusThemeCoordinator already
            // poked this window for the same save before DataChanged reaches us, and that
            // first RefreshThemeVisuals already advanced the "last rendered material" state
            // and started the FullColor→glass hold. Rewinding the flag to the old theme made
            // this second refresh look like another transition and hit CancelColorfulHold(),
            // dropping the overlay before the glass frame existed — the brief disappearance.
            RefreshThemeVisuals();
        }
    }

    /// <summary>
    /// The refresh set shared by the manual path (a settings save that touched the theme)
    /// and the focus path (<see cref="OnFocusThemeChanged"/>) — kept as one method so a
    /// focus-state material swap re-resolves exactly what switching the same theme by
    /// hand re-resolves: the native transparency hint, the card brush, the glass layer,
    /// the specular rim, the overlay placement, the content size and the native window region.
    /// </summary>
    private bool _lastWasColorful;
    private RenderTargetBitmap? _heldColorfulSnapshot;
    private RenderTargetBitmap? _pendingColorfulSnapshot;
    private DispatcherTimer? _colorfulToGlassHoldTimer;
    private bool _waitingForGlassPublish;
    /// <summary>
    /// True from the moment the frozen FullColor card is put over the glass until the glass
    /// surface has published a real frame (or the fallback timeout fired). A settings save
    /// refreshes every widget twice — once from <see cref="OnFocusThemeChanged"/> (the focus
    /// coordinator's poke) and once from <see cref="OnAppSettingsUpdated"/> — so the hold must
    /// survive any number of refreshes while the target material is still glass. Only leaving
    /// the glass material, publishing, or timing out may end it.
    /// </summary>
    private bool _colorfulHoldActive;

    /// <summary>Generous fallback for the hold: the glass frame is the normal release signal,
    /// this only covers a render that never publishes (failed capture, unsupported GPU).
    /// Long enough that a busy first GPU prepare (capture + backdrop build + shader compile)
    /// finishes while the FullColor card is still on screen.</summary>
    private static readonly TimeSpan ColorfulToGlassHoldTimeout = TimeSpan.FromMilliseconds(2000);

    /// <summary>
    /// True when the hosted view opts into the FullColor glass outer frame (e.g. the circular
    /// clock): its card stays transparent in both materials, the glass layer is already visible
    /// before the switch and only the content changes. A held card snapshot would therefore be
    /// a transparent copy of that content drawn over the live content — double exposure — so
    /// these widgets switch without a hold.
    /// </summary>
    private bool ContentUsesGlassFrame =>
        ContentPresenter?.Content is IWidgetSurfaceHints { UsesGlassFrameInColorful: true };

    private bool CanHoldColorfulCard => !isFrameless && !IsStackWidget && !ContentUsesGlassFrame;

    /// <summary>
    /// Capture the still-live FullColor card before the settings provider commits the new theme.
    /// <para>
    /// The hold used to render its snapshot from <c>RefreshThemeVisuals</c>, i.e. <b>after</b>
    /// <c>DataChanged</c>: by then the provider already reports the LiquidGlass theme, so
    /// Flush widgets (they self-paint their rounded card from the live theme) re-rendered into
    /// the snapshot with no background at all. The overlay was then a transparent copy of the
    /// new content on top of the live content — the transient double exposure / duplicated,
    /// offset text when switching away from FullColor. <c>DataChanging</c> fires before the
    /// commit, while provider, styles and content still render the old FullColor card, so the
    /// captured pixels are the card actually on screen.
    /// </para>
    /// </summary>
    private void OnAppSettingsChanging(object? sender, AppSettings? oldData, AppSettings newData)
    {
        if (tornDown) return;

        DiscardPendingColorfulSnapshot();

        // Focus-link driven swaps do not pass through a settings save; they simply skip the
        // hold (no stale snapshot can be captured after the theme already changed).
        var capture = oldData?.Theme.IsColorful == true
            && newData.Theme.UsesRenderedGlass
            && CanHoldColorfulCard
            && GlassMaterial.IsColorful
            && Dispatcher.UIThread.CheckAccess();
        if (!capture) return;

        _pendingColorfulSnapshot = CaptureColorfulSnapshot();
    }

    private void DiscardPendingColorfulSnapshot()
    {
        if (_pendingColorfulSnapshot == null) return;
        try { _pendingColorfulSnapshot.Dispose(); } catch { }
        _pendingColorfulSnapshot = null;
    }

    private RenderTargetBitmap? CaptureColorfulSnapshot()
    {
        if (Border == null) return null;
        var w = Border.Bounds.Width > 0 ? Border.Bounds.Width : Border.Width;
        var h = Border.Bounds.Height > 0 ? Border.Bounds.Height : Border.Height;
        if (!double.IsFinite(w) || !double.IsFinite(h) || w < 2 || h < 2) return null;

        try
        {
            var scale = RenderScaling > 0 ? RenderScaling : 1.0;
            var pxW = Math.Max(1, (int)Math.Ceiling(w * scale));
            var pxH = Math.Max(1, (int)Math.Ceiling(h * scale));
            var snapshot = new RenderTargetBitmap(new PixelSize(pxW, pxH), new Vector(96 * scale, 96 * scale));
            snapshot.Render(Border);
            return snapshot;
        }
        catch
        {
            return null;
        }
    }

    public void RefreshFromIpc()
    {
        RefreshThemeVisuals();
        RefreshHostedContentAndVisual();
    }

    private void RefreshHostedContentAndVisual()
    {
        if (ContentPresenter?.Content is IWidgetSelfRefreshing refreshing)
        {
            try { refreshing.Refresh(widgetLayoutProvider.Get()); } catch { }
        }
        if (ContentPresenter?.Content is Visual contentVisual)
        {
            contentVisual.InvalidateVisual();
        }
    }

    private void OnColorfulToGlassHoldElapsed(object? sender, EventArgs e)
    {
        // 兜底：正常情况下 MaterialPublished 会早早撤掉快照。只有渲染确实不发布帧时才会走到这里。
        if (_colorfulHoldActive && GlassSurface is { IsMaterialReady: true })
        {
            OnGlassMaterialPublishedForHold(GlassSurface, EventArgs.Empty);
            return;
        }
        CancelColorfulHold();
    }

    private void OnGlassMaterialPublishedForHold(object? sender, EventArgs e)
    {
        if (!_waitingForGlassPublish) return;
        // 等当前这一帧把刚发布的液态玻璃光栅真正合成到画面上，再原子撤掉全彩快照，杜绝单帧闪烁。
        Dispatcher.UIThread.Post(CancelColorfulHold, DispatcherPriority.Render);
    }

    private void CancelColorfulHold()
    {
        _colorfulToGlassHoldTimer?.Stop();
        _colorfulHoldActive = false;
        if (_waitingForGlassPublish)
        {
            _waitingForGlassPublish = false;
            if (GlassSurface != null)
                GlassSurface.MaterialPublished -= OnGlassMaterialPublishedForHold;
        }
        if (ColorfulHoldOverlay != null)
        {
            ColorfulHoldOverlay.IsVisible = false;
            ColorfulHoldOverlay.Source = null;
            ColorfulHoldOverlay.Clip = null;
        }
        if (_heldColorfulSnapshot != null)
        {
            try { _heldColorfulSnapshot.Dispose(); } catch { }
            _heldColorfulSnapshot = null;
        }
        DiscardPendingColorfulSnapshot();
    }

    private bool TryBeginColorfulHold()
    {
        if (Border == null || ColorfulHoldOverlay == null) return false;
        var snapshot = _pendingColorfulSnapshot;
        _pendingColorfulSnapshot = null;
        if (snapshot == null) return false;

        var w = Border.Bounds.Width > 0 ? Border.Bounds.Width : Border.Width;
        var h = Border.Bounds.Height > 0 ? Border.Bounds.Height : Border.Height;
        if (!double.IsFinite(w) || !double.IsFinite(h) || w < 2 || h < 2)
        {
            try { snapshot.Dispose(); } catch { }
            return false;
        }

        try
        {
            CancelColorfulHold();
            _heldColorfulSnapshot = snapshot;
            var r = Radius.TopLeft;
            ColorfulHoldOverlay.Width = w;
            ColorfulHoldOverlay.Height = h;
            ColorfulHoldOverlay.Clip = new RectangleGeometry(new Rect(0, 0, w, h), r, r);
            ColorfulHoldOverlay.Source = snapshot;
            ColorfulHoldOverlay.IsVisible = true;
            return true;
        }
        catch
        {
            if (ReferenceEquals(_heldColorfulSnapshot, snapshot)) _heldColorfulSnapshot = null;
            ColorfulHoldOverlay.IsVisible = false;
            ColorfulHoldOverlay.Source = null;
            ColorfulHoldOverlay.Clip = null;
            try { snapshot.Dispose(); } catch { }
            return false;
        }
    }

    /// <summary>
    /// Capture the currently displayed FullColor card right before a focus-driven material swap.
    /// Called by <see cref="FocusThemeCoordinator"/> while the old focus state (and therefore the
    /// old FullColor pixels) is still live, mirroring what <see cref="OnAppSettingsChanging"/> does
    /// for a settings save. Consumed by the hold in the next <see cref="RefreshThemeVisuals"/>.
    /// </summary>
    public void PrepareForFocusMaterialTransition()
    {
        if (tornDown || _colorfulHoldActive) return;
        void Capture()
        {
            if (tornDown || _colorfulHoldActive) return;
            DiscardPendingColorfulSnapshot();
            if (CanHoldColorfulCard && GlassMaterial.IsColorful)
                _pendingColorfulSnapshot = CaptureColorfulSnapshot();
        }

        // Synchronous on the UI thread: the coordinator commits the new focus state right
        // after this call, and the snapshot must be rendered from the still-old FullColor pixels.
        if (Dispatcher.UIThread.CheckAccess()) Capture();
        else Dispatcher.UIThread.Invoke(Capture);
    }

    private void RefreshThemeVisuals()
    {
        var curTheme = GlassMaterial;
        bool isNowColorful = curTheme.IsColorful;
        bool isNowGlass = curTheme.UsesRenderedGlass;
        bool wasColorful = _lastWasColorful;
        _lastWasColorful = isNowColorful;

        bool colorfulToGlass = wasColorful && isNowGlass && CanHoldColorfulCard;

        // 全彩 → 液态玻璃：先留住全彩卡片的真实像素，再切换绑定并立刻启动玻璃渲染；玻璃发布
        // 首帧后才撤掉全彩，期间界面一直看到全彩（见 OnGlassMaterialPublishedForHold）。
        // 注意：同一次设置保存会进两次 RefreshThemeVisuals（焦点协调器 poke 一次、本窗口
        // DataChanged 再刷新一次）。第二次进来时 _lastWasColorful 已是玻璃，不能再当作新的
        // 过渡去 CancelColorfulHold —— 那正是之前“全彩快照刚盖上就被撤掉、玻璃未算完时卡片
        // 短暂消失”的根因。只要目标材质仍是玻璃，已激活的 hold 就保持到发布/超时/离开玻璃。
        bool holdStarted = false;
        if (colorfulToGlass && !_colorfulHoldActive && TryBeginColorfulHold())
        {
            _colorfulHoldActive = true;
            holdStarted = true;
            if (GlassSurface != null)
            {
                _waitingForGlassPublish = true;
                GlassSurface.MaterialPublished -= OnGlassMaterialPublishedForHold;
                GlassSurface.MaterialPublished += OnGlassMaterialPublishedForHold;
            }

            if (_colorfulToGlassHoldTimer == null)
            {
                _colorfulToGlassHoldTimer = new DispatcherTimer { Interval = ColorfulToGlassHoldTimeout };
                _colorfulToGlassHoldTimer.Tick += OnColorfulToGlassHoldElapsed;
            }
            _colorfulToGlassHoldTimer.Stop();
            _colorfulToGlassHoldTimer.Start();
        }
        else if (_colorfulHoldActive && !isNowGlass)
        {
            // 过渡途中目标又切回了非玻璃材质（如快速来回切换）：撤掉快照让新材质正常显示。
            CancelColorfulHold();
        }
        else if (!_colorfulHoldActive && !colorfulToGlass)
        {
            // A snapshot captured ahead of a predicted transition that did not happen after all
            // must not linger and be mistaken for a later switch.
            DiscardPendingColorfulSnapshot();
        }

        ApplyTransparencyHint();
        ApplyTextRenderingMode();
        Notify(nameof(GlassMaterial));
        Notify(nameof(SurfaceGlassMaterial));
        Notify(nameof(ShowsGlassMaterial));
        Notify(nameof(WidgetMargin));
        UpdateOverlayLayout();
        Notify(nameof(WidgetCardBackground));
        Notify(nameof(Radius));
        Notify(nameof(InnerRadius));
        Notify(nameof(PillRadius));
        Notify(nameof(SizeMenuTitle));
        Notify(nameof(ShowsSpecularHighlight));
        Notify(nameof(HighlightStrength));
        Notify(nameof(HighlightAngle));
        UpdateContentSize();
        ApplyWidgetRegion();

        // Immediately re-render / re-sync hosted widget content when switching between
        // Liquid Glass, Tinted, and FullColor so widgets drawing their own FullColor
        // background never flash or lose their background surface.
        RefreshHostedContentAndVisual();

        // The rim's geometry can be unchanged across a material swap (all the acrylic/solid
        // materials share one 高光 angle), so the layer may still hold the previous surface's
        // raster. Repaint it explicitly once the native clip for the new material is applied.
        SpecularRimLayer?.InvalidateVisual();

        // 过渡期间（以及刚开始切到玻璃时）跳过 90ms 防抖立刻求帧；LiquidGlassSurface 会在
        // 布局拿到真实 Bounds 后马上开算，全彩快照一直盖在上面直到真实玻璃首帧发布。
        if (isNowGlass && (holdStarted || colorfulToGlass) && GlassSurface is { IsMaterialReady: false })
        {
            GlassSurface.RequestRender(immediate: true);
            // The bindings/layout of this pass normally commit synchronously, but if they land
            // on a later dispatcher tick the immediate request above hits the visibility guard
            // and is lost. One deferred retry picks that case up; it is a no-op once the
            // prepare is already running or the frame has already arrived.
            Dispatcher.UIThread.Post(() =>
            {
                if (tornDown) return;
                if ((_colorfulHoldActive || colorfulToGlass) && GlassSurface is { IsMaterialReady: false, IsPreparing: false })
                    GlassSurface.RequestRender(immediate: true);
            }, DispatcherPriority.Loaded);
        }
    }

    /// <summary>
    /// (Re-)resolve the window's text antialiasing from the live card material, per
    /// <see cref="PanelAppearanceResolver.ResolveTextRenderingMode(DeskCanvas.Core.Models.Settings.Theme)"/>:
    /// the ClearType-class subpixel mask is only correct over opaque pixels, so translucent
    /// materials (毛玻璃 native blur, 液态玻璃 rendered glass) must render grayscale — a subpixel
    /// mask alpha-composited with the live desktop reads as red/green fringing (色散), while the
    /// opaque 多彩 card keeps subpixel, which is what keeps 11–12 px labels crisp. Re-run by
    /// <see cref="RefreshThemeVisuals"/> (settings saves, 失焦自动切换 material swaps) and
    /// <see cref="RefreshFramelessState"/> so a runtime switch re-resolves with the material.
    /// </summary>
    private void ApplyTextRenderingMode()
    {
        // Frameless widgets paint their own glyph geometry (FramelessGlyphGeometry's own SK
        // pipeline, tuned separately) — keep their historic explicit subpixel untouched.
        var mode = isFrameless
            ? TextRenderingMode.SubpixelAntialias
            : PanelAppearanceResolver.ResolveTextRenderingMode(GlassMaterial);
        SurfaceTextRendering.Apply(this, mode);
    }

    /// <summary>
    /// Native window transparency: <see cref="WindowTransparencyLevel.AcrylicBlur"/>
    /// for glass surfaces (OS-level live blur, per-frame desktop sampling) and
    /// <see cref="WindowTransparencyLevel.Transparent"/> for solid surfaces
    /// (per-pixel alpha, no blur — the opacity slider blends the card with the
    /// desktop without a frosted look). Applied as a local value so runtime
    /// surface switches always reconfigure the existing native window.
    /// </summary>
    private void ApplyTransparencyHint()
    {
        if (isFrameless) return;

        WindowTransparencyLevel[] target = GlassMaterial.UsesNativeBlur
            ? [WindowTransparencyLevel.AcrylicBlur]
            : [WindowTransparencyLevel.Transparent];

        if (TransparencyLevelHint == null || !TransparencyLevelHint.SequenceEqual(target))
        {
            TransparencyLevelHint = target;

            // The hint swap reconfigures the native backdrop, so the native clip is removed
            // and the remembered key dropped: ApplyWidgetRegion re-applies it when the new
            // material still needs one. For 毛玻璃 → 全彩 / 液态玻璃 the removal is the actual
            // fix — leaving the old 1-bit rounded region on the HWND kept cutting the card
            // (and its bottom/right rim hairline) until something rebuilt the window.
            ClearWidgetClip();
        }
    }

    private void SetMinMaxSize(bool lockSize)
    {
        // Grid-driven size: lock to the current size
        // (unlock temporarily while the span changes via the context menu).
        if (lockSize)
        {
            MinWidth = MaxWidth = Width;
            MinHeight = MaxHeight = Height;
        }
        else
        {
            MinWidth = MinHeight = 1;
            MaxWidth = MaxHeight = double.PositiveInfinity;
        }
    }

    private static void ApplyContextMenuPopupRegion(ContextMenu cm)
    {
        if (TopLevel.GetTopLevel(cm) is not WindowBase wb) return;
        var handle = wb.TryGetPlatformHandle()?.Handle;
        if (!handle.HasValue || handle.Value == IntPtr.Zero) return;
        InteropService.DisableWindowBorder(handle.Value);
        var scaling = wb.DesktopScaling > 0 ? wb.DesktopScaling : 1.0;
        var w = (int)Math.Ceiling(Math.Max(wb.ClientSize.Width, cm.Bounds.Width) * scaling);
        var h = (int)Math.Ceiling(Math.Max(wb.ClientSize.Height, cm.Bounds.Height) * scaling);
        if (w <= 0 || h <= 0) return;
        var radiusPx = (int)Math.Round(ContextMenuCornerRadius * scaling);
        InteropService.SetWindowRegion(handle.Value, 0, 0, w, h, radiusPx);
    }

    /// <summary>
    /// Refresh the profile entries of the context menu right before it opens. Wired as a named
    /// handler (not a lambda) so it can be detached on unload — a lambda subscribed to the
    /// window's own context menu would root the closed window through it.
    private void OnContextMenuOpened(object? sender, RoutedEventArgs e)
    {
        Notify(nameof(ProfileMenuItems));
        Notify(nameof(IsStackWidget));
        Notify(nameof(ShowNormalEditButton));
        Notify(nameof(ShowStackEditButton));
        Notify(nameof(CanEditStackedWidgetChild));
        Notify(nameof(EditStackTitle));
        Notify(nameof(EditStackChildTitle));
        Notify(nameof(Edit));
        Notify(nameof(SizeMenuTitle));
        Notify(nameof(ScaleMenuTitle));
        Notify(nameof(Preset4x2StdTitle));
        Notify(nameof(Preset6x3ScaleTitle));
        Notify(nameof(Preset8x4ScaleTitle));
        Notify(nameof(Preset1x1SmallTitle));
        Notify(nameof(Preset2x2SquareStdTitle));
        Notify(nameof(Preset3x3MediumTitle));
        Notify(nameof(Preset4x4LargeTitle));
        Notify(nameof(Preset2x2BaseStdTitle));
        Notify(nameof(Preset3x3ScaleTitle));
        Notify(nameof(Preset4x4ScaleTitle));
        Notify(nameof(PresetMap2x2Title));
        Notify(nameof(PresetMap4x2Title));
        Notify(nameof(PresetMap4x4Title));
        if (sender is ContextMenu cm)
        {
            // 圆角完全交给 XAML 样式（见 WidgetContextMenu）——此前这里按组件卡片
            // 半径覆写 CornerRadius，正是样式修改永远不生效的根因。代码只负责两件样式
            // 做不到的事：毛玻璃 Popup 的原生窗口区域按同一 ContextMenuCornerRadius 圆角裁剪，以及 Clip
            // 兜底（亚克力模糊背景下菜单内容的圆角裁切）。
            if (cm.Bounds.Width > 0 && cm.Bounds.Height > 0)
            {
                cm.Clip = new RectangleGeometry(
                    new Rect(0, 0, cm.Bounds.Width, cm.Bounds.Height),
                    ContextMenuCornerRadius, ContextMenuCornerRadius);
            }

            Dispatcher.UIThread.Post(() =>
            {
                if (cm.Bounds.Width > 0 && cm.Bounds.Height > 0)
                {
                    cm.Clip = new RectangleGeometry(
                        new Rect(0, 0, cm.Bounds.Width, cm.Bounds.Height),
                        ContextMenuCornerRadius, ContextMenuCornerRadius);
                }
                ApplyContextMenuPopupRegion(cm);
            }, DispatcherPriority.Render);
        }
    }

    private void OnUnloaded(object? sender, RoutedEventArgs e)
    {
        // A window that leaves the visual tree without the teardown pass (tray hide, a display
        // replacement) must not leave the shared drag state or a flight timer behind either.
        EndDragVisuals();
        StopPlacementFlight();
        PointerPressed -= OnPointerPressed;
        RemoveHandler(PointerPressedEvent, OnPreviewPointerPressed);
        RemoveHandler(PointerReleasedEvent, OnPointerReleased);
        RemoveHandler(PointerPressedEvent, OnStackChordPointerPressed);
        RemoveHandler(PointerReleasedEvent, OnStackChordPointerReleased);
        RemoveHandler(PointerWheelChangedEvent, OnStackChordWheelChanged);
        Resized -= OnResized;
        Activated -= OnActivated;
        Opened -= OnOpened;
        Unloaded -= OnUnloaded;

        if (ContextMenu != null)
            ContextMenu.Opened -= OnContextMenuOpened;
        CancelColorfulHold();
        widgetLayoutProvider.DataChanged -= OnWidgetLayoutUpdated;
        appSettingsProvider.DataChanging -= OnAppSettingsChanging;
        appSettingsProvider.DataChanged -= OnAppSettingsUpdated;
        layoutProvider.DataChanged -= OnLayoutDataUpdated;
        profileService.ActiveProfileChanged -= OnProfilesChanged;
        profileService.ProfilesListChanged -= OnProfilesChanged;
        ActualThemeVariantChanged -= OnActualThemeVariantChanged;
        AttachStackWidget(null);

        // Off the desktop (A0 wiring). On the normal close path the session entry was already
        // released by PrepareForTeardown, so this report is a no-op; it only matters for a
        // window that leaves the visual tree without the teardown pass.
        ReportSessionActivity(ActivityReason.TrayHidden);
    }

    private void OnActualThemeVariantChanged(object? sender, EventArgs e)
    {
        Notify(nameof(WidgetCardBackground));
    }

    /// <inheritdoc />
    /// <remarks>
    /// Called by <see cref="FocusThemeCoordinator"/> when the 失焦自动切换 state changes this
    /// window's effective theme — the light/dark variant may stay put while the surface
    /// material is swapped, so the material paths are re-resolved here (the same set the
    /// shared-theme path notifies). Content that resolves its own colours (the Stack widget)
    /// is poked through <see cref="IFocusThemedContent"/>.
    /// </remarks>
    public void OnFocusThemeChanged()
    {
        if (tornDown) return;

        try
        {
            RefreshThemeVisuals();
            (ContentPresenter.Content as IFocusThemedContent)?.OnFocusThemeChanged();
        }
        finally
        {
            // If the predicted FullColor→glass transition was consumed by TryBeginColorfulHold
            // this is a no-op; otherwise drop the unneeded pre-captured snapshot.
            DiscardPendingColorfulSnapshot();
        }
    }

    private void OnWidgetLayoutUpdated(object? sender, WidgetLayout? oldLayout, WidgetLayout newLayout)
    {
        // While a context-menu resize is animating this callback fires from this
        // window's own intermediate SaveLayout (the provider does not dedupe saves):
        // writing the stored size back re-targets the running transition and the
        // nested AfterResize re-persists the intermediate value — a feedback loop
        // that stalls the animation at a half-way size. The Resize tail owns the
        // window until pendingSpan clears and unifies the stored entry then.
        if (oldLayout != null && pendingSpan == null
            && (Math.Abs(oldLayout.Width - newLayout.Width) > 0.5 || Math.Abs(oldLayout.Height - newLayout.Height) > 0.5))
        {
            Width = newLayout.Width;
            Height = newLayout.Height;
            AfterResize();
        }

        if (!JsonSettingsEqual(oldLayout?.Settings, newLayout.Settings))
        {
            // Views that manage their own state (Reminders, Notes) refresh in
            // place so the editing session survives their own saves and the
            // per-widget settings dialog. Stateless views over their model are
            // recreated, which is also how they pick up external changes.
            if (ContentPresenter.Content is IWidgetSelfRefreshing selfRefreshing)
                selfRefreshing.Refresh(newLayout);
            else
            {
                var newCtrl = userControl();
                ContentPresenter.Content = newCtrl;
                AttachStackWidget(newCtrl);
            }

            RefreshFramelessState();
        }

        if (oldLayout?.ContentScale != newLayout.ContentScale)
        {
            Scale();
            Notify(nameof(ScaleMenuTitle));
        }
    }

    private static bool JsonSettingsEqual(System.Text.Json.JsonElement? left, System.Text.Json.JsonElement? right)
    {
        bool leftEmpty = left is null || left.Value.ValueKind == System.Text.Json.JsonValueKind.Undefined;
        bool rightEmpty = right is null || right.Value.ValueKind == System.Text.Json.JsonValueKind.Undefined;
        if (leftEmpty && rightEmpty) return true;
        if (leftEmpty || rightEmpty) return false;
        return string.Equals(left!.Value.GetRawText(), right!.Value.GetRawText(), StringComparison.Ordinal);
    }

    /// <summary>
    /// Re-evaluate whether the hosted control is in frameless mode after its settings
    /// refresh, updating the card border, glass surface, margins and native window region.
    /// </summary>
    public void RefreshFramelessState()
    {
        if (ContentPresenter.Content is UserControl ctrl)
            WidgetContentHost.Prepare(ctrl);

        var next = ContentPresenter.Content is IFramelessWidget { IsFrameless: true };
        if (isFrameless == next) return;
        isFrameless = next;

        if (isFrameless) ClearWidgetClip();

        if (isFrameless)
        {
            TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
        }
        else
        {
            ApplyTransparencyHint();
            Border.ClearValue(Border.MarginProperty);
            Border.ClearValue(Border.BorderThicknessProperty);
            Border.ClearValue(Border.CornerRadiusProperty);
            Border.ClearValue(Border.BorderBrushProperty);
            Border.ClearValue(Border.BackgroundProperty);
        }

        // The frameless flip changes which pipeline paints the card, so the text AA the
        // constructor resolved for the old mode no longer matches the material.
        ApplyTextRenderingMode();

        Notify(nameof(IsFrameless));
        Notify(nameof(SurfaceGlassMaterial));
        Notify(nameof(ShowsGlassMaterial));
        Notify(nameof(WidgetMargin));
        UpdateOverlayLayout();
        Notify(nameof(WidgetCardBackground));
        Notify(nameof(Radius));
        Notify(nameof(InnerRadius));
        Notify(nameof(PillRadius));
        Notify(nameof(ShowsSpecularHighlight));
        Notify(nameof(HighlightStrength));
        Notify(nameof(HighlightAngle));
        UpdateContentSize();
        ApplyWidgetRegion();
    }

}
