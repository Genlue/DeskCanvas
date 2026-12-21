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
    // ---- summon animation -----------------------------------------------------------

    /// <summary>The summon transform pair on the surface root: a micro-scale plus the downward rise.</summary>
    private sealed record SurfaceRootTransforms(ScaleTransform Scale, TranslateTransform Rise);

    /// <summary>
    /// Read the surface root's summon transforms. The pair is created by
    /// <see cref="PrepareSummonAnimationInitialState"/> (scale first, then the rise — the rise
    /// must not be scaled by the zoom, or the drop distance would shrink mid-flight).
    /// </summary>
    private SurfaceRootTransforms? SurfaceRootRenderTransforms()
        => SurfaceRoot.RenderTransform is TransformGroup { Children.Count: >= 2 } group
           && group.Children[0] is ScaleTransform scale
           && group.Children[1] is TranslateTransform rise
            ? new SurfaceRootTransforms(scale, rise)
            : null;

    /// <summary>Detach every transition on the root's summon transforms and snap them to rest.</summary>
    private void ResetSurfaceRootTransform()
    {
        if (SurfaceRootRenderTransforms() is { } transforms)
        {
            transforms.Scale.Transitions = null;
            transforms.Scale.ScaleX = 1d;
            transforms.Scale.ScaleY = 1d;
            transforms.Rise.Transitions = null;
            transforms.Rise.X = 0;
            transforms.Rise.Y = 0;
            return;
        }

        if (SurfaceRoot.RenderTransform is ScaleTransform bare)
        {
            bare.Transitions = null;
            bare.ScaleX = 1d;
            bare.ScaleY = 1d;
        }
    }

    /// <summary>
    /// The 打开动画 = off path: reset everything the animated path would have prepared to its
    /// final state, so the card is painted at full opacity and scale on the very first frame.
    /// Dismiss leaves the surface at opacity 0, so skipping this would show nothing at all.
    /// </summary>
    private void PrepareStaticSummonState()
    {
        summonAnimationCts?.Cancel();
        summonAnimationCts?.Dispose();
        summonAnimationCts = null;

        SurfaceRoot.Transitions = null;
        ResetSurfaceRootTransform();
        SurfaceRoot.Opacity = 1d;

        Card.Transitions = null;
        GlassSurface.Transitions = null;
        if (Card.RenderTransform is ScaleTransform cs) cs.Transitions = null;
        if (GlassSurface.RenderTransform is ScaleTransform gs) gs.Transitions = null;
        Card.RenderTransform = null;
        GlassSurface.RenderTransform = null;
        Card.Opacity = 1d;
        GlassSurface.Opacity = 1d;
    }

    /// <summary>
    /// Prepares the card and glass surface for the summon animation before the window becomes visible.
    /// Setting Opacity = 0 and the micro-scale + rise initial state before Show() prevents any
    /// full-opacity or un-animated initial frames from flashing on screen.
    /// </summary>
    private void PrepareSummonAnimationInitialState()
    {
        summonAnimationCts?.Cancel();
        summonAnimationCts?.Dispose();
        summonAnimationCts = null;

        // The grid mode scales out of the SEARCH BAR's centre, which sits SurfaceTopInset down
        // inside the window (the rise's headroom), not at the window's own middle.
        var barCentre = (SurfaceTopInset + SearchBarHeight / 2) / Math.Max(1.0, Height);
        var origin = summonMode == SpotlightSummonMode.Search
            ? new RelativePoint(0.5, 0.5, RelativeUnit.Relative)
            : new RelativePoint(0.5, Math.Clamp(barCentre, 0.01, 0.99), RelativeUnit.Relative);

        SurfaceRoot.RenderTransformOrigin = origin;
        SurfaceRoot.Transitions = null;

        // Micro-scale around the card's anchor plus a small rise above the resting position:
        // together they read as the card dropping in from the search bar, not as a fade.
        SurfaceRoot.RenderTransform = new TransformGroup
        {
            Children =
            {
                new ScaleTransform(SummonScaleFrom, SummonScaleFrom),
                new TranslateTransform(0, SummonRiseFrom),
            },
        };

        SurfaceRoot.Opacity = 0;

        Card.Transitions = null;
        GlassSurface.Transitions = null;
        if (Card.RenderTransform is ScaleTransform cs) cs.Transitions = null;
        if (GlassSurface.RenderTransform is ScaleTransform gs) gs.Transitions = null;
        Card.RenderTransform = null;
        GlassSurface.RenderTransform = null;
        Card.Opacity = 1;
        GlassSurface.Opacity = 1;
    }

    /// <summary>
    /// Summons the overlay on the spring vocabulary: the micro-scale and the rise land on the
    /// mod's bounce spring (the same ~3.8% overshoot the secondary panels open with), the fade
    /// stays critically damped so the alpha never overshoots past 1.
    /// </summary>
    private void PlaySummonAnimation()
    {
        summonAnimationCts?.Cancel();
        summonAnimationCts?.Dispose();
        summonAnimationCts = null;

        var fadeDuration = TimeSpan.FromMilliseconds(SummonFadeMs);
        var scaleDuration = TimeSpan.FromMilliseconds(SummonScaleMs);

        SurfaceRoot.Transitions = new Transitions
        {
            new DoubleTransition { Property = Visual.OpacityProperty, Duration = fadeDuration, Easing = CardFadeEasing }
        };

        if (SurfaceRootRenderTransforms() is { } transforms)
        {
            transforms.Scale.Transitions = new Transitions
            {
                new DoubleTransition { Property = ScaleTransform.ScaleXProperty, Duration = scaleDuration, Easing = CardMorphEasing },
                new DoubleTransition { Property = ScaleTransform.ScaleYProperty, Duration = scaleDuration, Easing = CardMorphEasing },
            };
            transforms.Rise.Transitions = new Transitions
            {
                new DoubleTransition { Property = TranslateTransform.YProperty, Duration = scaleDuration, Easing = CardMorphEasing },
            };

            transforms.Scale.ScaleX = 1d;
            transforms.Scale.ScaleY = 1d;
            transforms.Rise.Y = 0;
        }

        SurfaceRoot.Opacity = 1d;

        if (screenSampling && GlassSurface.IsVisible)
        {
            GlassSurface.RequestRender(immediate: true);
        }
    }

    // ---- interaction --------------------------------------------------------------

    private void OnQueryChanged(object? sender, TextChangedEventArgs e)
    {
        if (closed || applyingLayout) return;
        UpdateClearButton();
        viewModel.SetQuery(QueryBox.Text);
        selectedIndex = 0;
        UpdateMode();
    }

    private void OnClearQuery(object? sender, RoutedEventArgs e) => ClearQuery();

    /// <summary>The ⊗ button, Esc and Alt+Backspace share one clear path.</summary>
    private void ClearQuery()
    {
        // Leaving a browse is part of clearing: the locked category is a state the field is in, and
        // an empty field on 全部 is the app grid. EndBrowse resets the chip itself, so the
        // SetCategory below is a no-op in that case.
        if (viewModel.IsBrowsing) viewModel.EndBrowse();

        QueryBox.Text = string.Empty;
        viewModel.SetQuery(string.Empty);
        viewModel.SetCategory(0);
        UpdateClearButton();
        selectedIndex = summonMode == SpotlightSummonMode.AppList ? -1 : 0;
        UpdateMode();
    }

    private void UpdateClearButton() => ClearButton.IsVisible = !string.IsNullOrEmpty(QueryBox.Text);

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SpotlightViewModel.IsFiltering)
            or nameof(SpotlightViewModel.IsEmptyFolder)
            or nameof(SpotlightViewModel.IsEmptyResult)
            or nameof(SpotlightViewModel.Items))
        {
            UpdateMode();
        }
        else if (e.PropertyName is nameof(SpotlightViewModel.ActiveCategory))
        {
            RefreshCategoryChips();
            // The circles and the chips are the same lock, so the 当前 state has to move on both.
            UpdateCategoryOrbSelection();

            // A category switch is a new result set: its first row is the new selection, so the
            // very next ↓ moves to the second row instead of re-selecting the first one.
            selectedIndex = 0;
            SyncResultSelection();
        }
        else if (e.PropertyName is nameof(SpotlightViewModel.Categories))
        {
            // 设置 › 类别快捷键 rearranged the bar: rebuild the chips (and their key map) in place.
            BuildCategoryChips();
        }
        else if (e.PropertyName is nameof(SpotlightViewModel.Results))
        {
            // 重新筛选或网页结果后补：Results 是整体重建的，选中行必须重新落位。
            SyncResultSelection();
        }
        else if (e.PropertyName is nameof(SpotlightViewModel.GridItems))
        {
            // The category filter produced a different tile set: the bar's selected capsule
            // follows the view model, and the keyboard's current row no longer exists.
            RefreshAppCategoryChips();
            selectedIndex = -1;
            GridList.SelectedIndex = -1;
            // A different tile set starts at its first row. Without this the offset survives the
            // switch and a 6-app cluster opens scrolled halfway down (with the strip on 全部, past
            // it) — the grid would look empty until the user scrolled back up.
            GridScroller.Offset = new Vector(0, 0);
            UpdateMode();
        }
        else if (e.PropertyName is nameof(SpotlightViewModel.AppCategories))
        {
            BuildAppCategoryChips();
            UpdateMode();
        }
    }

    /// <summary>
    /// Re-seat the list's selection after the view model rebuilt <see cref="SpotlightViewModel.Results"/>.
    /// <para>
    /// Clearing the collection drops the ListBox's selection, so without this the keyboard's
    /// "current row" and what the user sees disagree — the first ↓ after a category switch used to
    /// re-select row 0 instead of moving. The previous position is kept (clamped); only a row that
    /// no longer exists falls back to the first selectable one.
    /// </para>
    /// </summary>
    private void SyncResultSelection()
    {
        if (!viewModel.IsFiltering) return;

        var items = viewModel.Results;
        if (items.Count == 0)
        {
            ResultList.SelectedIndex = -1;
            selectedIndex = -1;
            ValidateFocusZone();
            return;
        }

        var target = NearestSelectableIndex(items, Math.Clamp(selectedIndex, 0, items.Count - 1), +1);
        if (target < 0)
        {
            ResultList.SelectedIndex = -1;
            ValidateFocusZone();
            return;
        }

        selectedIndex = target;
        if (ResultList.SelectedIndex != target) ResultList.SelectedIndex = target;
        ResultList.ScrollIntoView(target);
        ValidateFocusZone();
        ScheduleResultHighlightUpdate();
    }

    /// <summary>
    /// What the results area is showing. One value, resolved by one method, from which every
    /// visibility flag and every geometry input derives.
    /// <para>
    /// The five states used to be five independent booleans computed in three methods (here, in
    /// <see cref="UpdateEmptyRows"/> and in the XAML's own bindings), which is how "grid + no-result
    /// line" and "empty category + import hint" could be on screen together, and why the keyboard
    /// had to guess the surface from whichever flag happened to be visible.
    /// </para>
    /// </summary>
    private enum SpotlightSurface
    {
        /// <summary>搜索栏式唤出 with an empty query: a bare field, no grid, no recents, no list.</summary>
        Bar,

        /// <summary>应用列表式 with an empty query: the Launchpad grid (plus 最近使用).</summary>
        Grid,

        /// <summary>The launcher folder itself is empty: the import hint.</summary>
        EmptyFolder,

        /// <summary>The grid's active app category holds no apps.</summary>
        EmptyCategory,

        /// <summary>A query or a browse with rows to show.</summary>
        Results,

        /// <summary>A query or a browse that matched nothing.</summary>
        NoResults,
    }

    /// <summary>
    /// The surface the current inputs resolve to. Order matters: a query always wins over the
    /// summon mode (a search-bar summon with results is a list), the search-bar summon wins over
    /// the folder state (a bare field says nothing about the folder), and the folder wins over a
    /// category (there is nothing to file yet).
    /// </summary>
    private SpotlightSurface ResolveSurface()
    {
        if (viewModel.IsFiltering)
            return viewModel.IsEmptyResult ? SpotlightSurface.NoResults : SpotlightSurface.Results;

        if (summonMode == SpotlightSummonMode.Search) return SpotlightSurface.Bar;
        if (viewModel.IsEmptyFolder) return SpotlightSurface.EmptyFolder;
        if (viewModel.IsEmptyAppCategory) return SpotlightSurface.EmptyCategory;
        return SpotlightSurface.Grid;
    }

    /// <summary>Switch between the surfaces and keep the selection valid.</summary>
    private void UpdateMode()
    {
        // A query owns the row. The circles are the bare bar's form of the category gesture; on a
        // filtering surface the chips already answer it, so they must not survive the transition —
        // the card would otherwise keep their room and show a second set of category controls
        // beside the chips. Leaving the Bar surface by any other route (the grid, a folder state)
        // takes them away for the same reason: the gesture belongs to one surface.
        if (categoryOrbsShown && (viewModel.IsFiltering || summonMode != SpotlightSummonMode.Search))
            RetractCategoryOrbs();

        var surface = ResolveSurface();
        currentSurface = surface;

        // The 最近使用 strip lives INSIDE this scroller (it scrolls away with the tiles), so the
        // scroller — not the list — is what has to leave the screen with it.
        GridList.IsVisible = surface == SpotlightSurface.Grid;
        GridScroller.IsVisible = GridList.IsVisible;
        ResultList.IsVisible = surface == SpotlightSurface.Results;
        EmptyState.IsVisible = surface == SpotlightSurface.EmptyFolder;
        EmptyCategoryState.IsVisible = surface == SpotlightSurface.EmptyCategory;
        NoResultState.IsVisible = surface == SpotlightSurface.NoResults;

        // Two category bars, one row, never together: the grid's clusters belong to the grid, the
        // filter chips belong to a query. Both are written here so visibility has a single owner.
        AppCategoryBar.IsVisible = surface == SpotlightSurface.Grid;
        CategoryBar.IsVisible = viewModel.IsFiltering;

        // The card's size follows the surface, not the query alone: the preview column exists only
        // while filtering, and the search-bar summon is one row tall until a result arrives.
        var launcher = settings.Get().EffectiveLauncher;
        ApplyCardGeometry(launcher);

        // Seed the grid for the width this surface is heading for, BEFORE the 最近使用 strip can be
        // shown (UpdateEmptyRows below). The strip's cell is the grid's cell, and a cell that
        // belongs to another card width wraps it into a second row for the first arranged frames;
        // the refinement that fixes it then lands only at the end of the flight, which is the
        // reported "空一行再跳位". The per-frame refinement is held off for the whole flight
        // (widthFlightRunning), so this seed is what every frame of it uses.
        if (surface == SpotlightSurface.Grid) SeedGridGeometry(launcher, TargetCardWidth(launcher));

        UpdateEmptyRows();

        var filtering = surface == SpotlightSurface.Results;
        var active = filtering ? ResultList : GridList;
        var count = filtering ? viewModel.Results.Count : viewModel.GridItems.Count;

        // Only a surface that shows a list can carry a selection. The empty states and the bare bar
        // have nothing to select — seating one there left a hidden list with a selected row that
        // the next ↓ would move, and ValidateFocusZone would then repair a zone that was never
        // really entered.
        if (surface is not (SpotlightSurface.Grid or SpotlightSurface.Results) || count == 0)
        {
            GridList.SelectedIndex = -1;
            ResultList.SelectedIndex = -1;
            ValidateFocusZone();
            return;
        }

        // The list can contain non-selectable group captions ("文件"), so "index 0" is not
        // necessarily a row the user can open.
        var target = filtering
            ? NearestSelectableIndex(viewModel.Results, Math.Clamp(selectedIndex >= 0 ? selectedIndex : 0, 0, count - 1), +1)
            : (selectedIndex >= 0 ? Math.Clamp(selectedIndex, 0, count - 1) : -1);

        if (target < 0)
        {
            active.SelectedIndex = -1;
            ValidateFocusZone();
            return;
        }

        selectedIndex = target;
        active.SelectedIndex = target;
        ScrollActiveIntoView(active, target);
        ValidateFocusZone();

        // The mode swap may have realized (or dropped) the selected row's container — the
        // highlight bar retargets after the swap, not only on selection changes.
        ScheduleResultHighlightUpdate();
    }

    /// <summary>The empty-query rows are driven by counts alone (the VM fills them per settings).</summary>
    private void UpdateEmptyRows()
    {
        // The grid's satellite row belongs to the grid surface only: a search bar that opens with
        // a "最近使用" strip is not a search bar, and a cluster is a hand-made slice of the grid —
        // a strip of "whatever you launched last across every app" would put apps the user did not
        // file into that cluster right on top of it, the one place where the row would actively
        // contradict the view. Both conditions are the surface's, not a second set of booleans.
        RecentRow.IsVisible = currentSurface == SpotlightSurface.Grid
                              && viewModel.ActiveAppCategory == 0
                              && settings.Get().EffectiveLauncher.RecentApps
                              && viewModel.RecentItems.Count > 0;
    }

    /// <summary>
    /// Scroll one list row into view: the result list owns its own scroller, the app grid does not
    /// (its scroller is shared with the 最近使用 strip, see <see cref="ScrollTileIntoView"/>).
    /// </summary>
    private void ScrollActiveIntoView(ListBox list, int index)
    {
        if (ReferenceEquals(list, GridList))
        {
            if (GridList.ContainerFromIndex(index) is Control tile) ScrollTileIntoView(tile);
            return;
        }

        list.ScrollIntoView(index);
    }

    /// <summary>
    /// Bring a tile — a grid cell or a 最近使用 tile, both live inside
    /// <see cref="GridScroller"/> — into the visible band.
    /// <para>
    /// <c>ListBox.ScrollIntoView</c> has nothing to move here: the list is measured at full height
    /// inside the shared scroller, so its own ScrollViewer has no extent to scroll. The offset is
    /// derived from the tile's position inside the scroller's CONTENT, which the scroll offset does
    /// not touch — so the comparison against <see cref="ScrollViewer.Offset"/> stays in one
    /// coordinate space even while the view is mid-scroll.
    /// </para>
    /// </summary>
    private void ScrollTileIntoView(Control tile)
    {
        if (GridScroller.Content is not Control content) return;
        if (tile.TranslatePoint(new Point(0, 0), content) is not { } origin) return;

        var viewport = GridScroller.Viewport.Height;
        if (viewport <= 0) return;

        var current = GridScroller.Offset.Y;
        var target = current;
        if (origin.Y < current)
        {
            target = origin.Y;
        }
        else if (origin.Y + tile.Bounds.Height > current + viewport)
        {
            target = origin.Y + tile.Bounds.Height - viewport;
        }

        target = Math.Max(0, target);
        if (Math.Abs(target - current) > 0.5) GridScroller.Offset = new Vector(GridScroller.Offset.X, target);
    }

    /// <summary>
    /// The first selectable row at or after <paramref name="from"/>, walking in
    /// <paramref name="direction"/> when the row itself is a header. -1 when there is none.
    /// </summary>
    private static int NearestSelectableIndex(
        System.Collections.Generic.IReadOnlyList<SpotlightItem> items, int from, int direction)
    {
        for (var i = from; i >= 0 && i < items.Count; i += direction)
        {
            if (items[i].IsSelectable) return i;
        }

        // Nothing after `from` — fall back to the other end so the selection never gets stuck.
        for (var i = from; i >= 0 && i < items.Count; i -= direction)
        {
            if (items[i].IsSelectable) return i;
        }

        return -1;
    }

    private void SyncSelectionFrom(ListBox list)
    {
        if (!list.IsVisible) return;
        if (list.SelectedIndex >= 0) selectedIndex = list.SelectedIndex;

        // The preview pane binds through the view model, so every selection change — pointer,
        // keyboard, or mode swap — has to reach SetSelected. Container content IS the row object.
        viewModel.SetSelected(list.SelectedItem as SpotlightItem);

        if (ReferenceEquals(list, ResultList)) ScheduleResultHighlightUpdate();
    }

    // ---- result-highlight spring: the integrator's first real consumer ----------------
    //
    // The results' selection is a floating bar (ResultHighlight) whose target moves with every
    // arrow press, every rebuilt result set and every scroll step. A transition would restart
    // from rest on each retarget — the bar would teleport, then animate. The Spring keeps its
    // velocity across retargets (动效交接 §5.2-3), so holding ↓ reads as one continuous glide.

    // NOT readonly: Spring is a struct, and a mutating call on a readonly field compiles to a
    // defensive copy — the spring's state would silently never move (the bar would pin at 0).
    private Spring highlightY = new();
    private Spring highlightHeight = new();
    private bool highlightDriving;
    private TimeSpan highlightLastFrame;
    private bool highlightHasFrame;

    /// <summary>
    /// Retarget the highlight bar at the currently selected row: snap on first appearance, glide
    /// afterwards, hide only when there is really nothing selectable. Idempotent — the layout and
    /// selection events that call it fire far more often than the target actually moves.
    /// </summary>
    private void ScheduleResultHighlightUpdate()
    {
        // Really no selection: the bar leaves with the selection it was following.
        if (!ResultList.IsVisible || ResultList.SelectedIndex < 0)
        {
            highlightDriving = false;
            ResultHighlight.IsVisible = false;
            return;
        }

        // The selected row's container is momentarily missing (a result-set rebuild recreating the
        // rows): HOLD the position and stop driving. ContainerPrepared and LayoutUpdated are
        // guaranteed to re-run this method once the row exists again — hiding here instead is what
        // let a mid-rebuild position survive as the "resting" one.
        if (ResultHighlightTarget() is not { } rect)
        {
            highlightDriving = false;
            return;
        }

        // The row has scrolled entirely out of the list (ResultHighlightTarget clips to it): the
        // bar goes with it instead of parking at the edge.
        if (rect.Height < 0.5)
        {
            highlightDriving = false;
            ResultHighlight.IsVisible = false;
            return;
        }

        if (!ResultHighlight.IsVisible)
        {
            // First appearance: arrive exactly on the row, no glide from nowhere.
            highlightY.SnapTo(rect.Y);
            highlightHeight.SnapTo(rect.Height);
            PositionResultHighlight(rect);
            ResultHighlight.IsVisible = true;
        }
        else
        {
            highlightY.SetTarget(rect.Y);
            highlightHeight.SetTarget(rect.Height);
        }

        // Keep driving after the snap too: the position the bar landed on may itself be a
        // mid-flight one (a scroll settling, the stagger still running), and only the loop that
        // re-reads the target every frame can walk the bar to the row's FINAL rect.
        if (!highlightDriving)
        {
            highlightDriving = true;
            highlightHasFrame = false;
            DriveResultHighlight();
        }
    }

    /// <summary>
    /// One frame of the highlight loop: re-read the target (a scroll or a rebuilt list may have
    /// moved the selected row), step both springs on the frame's dt, and re-arm the render-clock
    /// callback while either spring still moves. A headless harness only ticks this clock when a
    /// check forces it, so the loop simply parks between checks.
    /// </summary>
    private void DriveResultHighlight()
    {
        RequestAnimationFrame(frame =>
        {
            if (!highlightDriving) return;

            var dt = highlightHasFrame
                ? Math.Max(0, (frame - highlightLastFrame).TotalSeconds)
                : 1.0 / 60.0;
            highlightLastFrame = frame;
            highlightHasFrame = true;

            if (!ResultList.IsVisible || ResultList.SelectedIndex < 0)
            {
                highlightDriving = false;
                ResultHighlight.IsVisible = false;
                return;
            }

            // Container momentarily gone: park on the current position (NOT hidden — the
            // selection still exists) and let the next ContainerPrepared/LayoutUpdated restart.
            if (ResultHighlightTarget() is not { } rect)
            {
                highlightDriving = false;
                return;
            }

            // Scrolled entirely out of the list: the bar leaves with the row.
            if (rect.Height < 0.5)
            {
                highlightDriving = false;
                ResultHighlight.IsVisible = false;
                return;
            }

            highlightY.SetTarget(rect.Y);
            highlightHeight.SetTarget(rect.Height);

            var moving = highlightY.Step(dt, 0.26, SpringMotion.Lively);
            moving = highlightHeight.Step(dt, 0.26, SpringMotion.Lively) || moving;
            PositionResultHighlight(new Rect(rect.X, highlightY.Value, rect.Width, highlightHeight.Value));

            if (moving)
            {
                DriveResultHighlight();
            }
            else
            {
                highlightDriving = false;
            }
        });
    }

    /// <summary>
    /// Drop the highlight bar's carried state. A new result set is arriving (or the overlay is
    /// closing): the old position means nothing on it, and a glide from that position would sweep
    /// across unrelated rows — or die mid-sweep and strand the bar (the reported “选中框锁在
    /// 中间偏下”). The next schedule snaps afresh.
    /// </summary>
    private void ResetResultHighlight()
    {
        highlightDriving = false;
        ResultHighlight.IsVisible = false;
        highlightY.SnapTo(0);
        highlightHeight.SnapTo(0);
    }

    private void PositionResultHighlight(Rect rect)
    {
        // VerticalAlignment=Top is pinned in the XAML: Margin alone positions nothing while the
        // default Stretch centres an explicit-height child (the "stuck at the panel's middle"
        // defect). The alignments are static; only the margins and the size travel.
        ResultHighlight.Margin = new Thickness(rect.X, rect.Y, 0, 0);
        ResultHighlight.Width = Math.Max(4, rect.Width);
        ResultHighlight.Height = Math.Max(8, rect.Height);
    }

    /// <summary>
    /// The selected row's highlight rectangle in the highlight bar's own coordinate space (the
    /// panel the bar floats in), taken from the row's content presenter so the bar lands exactly
    /// where the row's own background used to.
    /// </summary>
    private Rect? ResultHighlightTarget()
    {
        if (!ResultList.IsVisible || ResultList.SelectedIndex < 0) return null;
        if (ResultList.ContainerFromIndex(ResultList.SelectedIndex) is not Control container) return null;
        if (ResultHighlight.Parent is not Control host) return null;

        var presenter = container.GetVisualDescendants()
            .OfType<Avalonia.Controls.Presenters.ContentPresenter>()
            .FirstOrDefault();
        var source = presenter ?? container;

        // A row still being laid out (its arrange has not run yet) reports a zero-height rect —
        // snapping onto that would flash the bar at the list's top edge. LayoutUpdated fires
        // again once the row has its real rect, which is when the bar may follow it.
        if (source.Bounds.Height < 1 || source.Bounds.Width < 1) return null;

        if (source.TranslatePoint(new Point(0, 0), host) is not { } topLeft) return null;
        var rect = new Rect(topLeft, source.Bounds.Size);

        // The bar belongs to the LIST, not to the row: it is clipped to the window the rows scroll
        // through. Without this a selected row that scrolls out of view kept dragging its bar out
        // of the list — an invisible row with the highlight still climbing over the search field.
        // Clipping (rather than hiding) is also what makes a half-scrolled row keep exactly the
        // visible half of its bar, like the row itself.
        if (ResultListViewport() is not { } viewport) return rect;

        var top = Math.Max(rect.Y, viewport.Y);
        var bottom = Math.Min(rect.Bottom, viewport.Bottom);
        return new Rect(rect.X, top, rect.Width, Math.Max(0, bottom - top));
    }

    /// <summary>
    /// The rect the result rows scroll through, in the highlight bar's own coordinate space (the
    /// panel the bar floats in). Read from the list's live rect rather than from a constant: the
    /// list's margins are what inset it from the card, and the bar has to be cut exactly there.
    /// </summary>
    private Rect? ResultListViewport()
    {
        if (ResultHighlight.Parent is not Control host) return null;
        if (ResultList.Bounds.Width < 1 || ResultList.Bounds.Height < 1) return null;

        return ResultList.TranslatePoint(new Point(0, 0), host) is { } origin
            ? new Rect(origin, ResultList.Bounds.Size)
            : null;
    }

    private async Task ActivateSelectedAsync(bool reveal = false)
    {
        var item = (viewModel.IsFiltering ? ResultList.SelectedItem : GridList.SelectedItem) as SpotlightItem;
        if (item == null || !item.IsSelectable) return;

        // 单空格搜索记录行：Enter 与点击一样只把查询文字填回输入框，不启动任何东西。
        if (item.Kind == SpotlightItemKind.SearchHistory)
        {
            FillQueryFromHistory(item.Name);
            return;
        }

        // RecordLaunch is the view model's job now; true means the row actually opened.
        var opened = await viewModel.ActivateAsync(item, reveal);
        if (opened) Dismiss();
    }

    /// <summary>
    /// Put the calculator's answer on the clipboard and close the overlay — the same contract the
    /// other Enter paths follow (an action happened, so the launcher gets out of the way). The
    /// number is copied without the pill's "= ", because that is what the user wants to paste.
    /// </summary>
    private async Task CopyCalculationAsync()
    {
        var value = viewModel.CalculationValue;
        if (string.IsNullOrEmpty(value)) return;

        try
        {
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
            if (clipboard != null) await clipboard.SetTextAsync(value);
        }
        catch
        {
            // A refused clipboard must not keep the overlay on screen: the query is still there
            // if the user summons it again.
        }

        Dismiss();
    }

    private async Task ActivateItemAsync(SpotlightItem? item)
    {
        if (item == null || !item.IsSelectable)
        {
            GlassDiagnostics.Event($"[spotlight] activate skipped — item={(item == null ? "null" : item.Kind.ToString())}");
            return;
        }

        // 单空格搜索记录行：点击是"把文字填进输入框"，不是打开。
        if (item.Kind == SpotlightItemKind.SearchHistory)
        {
            GlassDiagnostics.Event($"[spotlight] history fill '{item.Name}'");
            FillQueryFromHistory(item.Name);
            return;
        }

        var opened = await viewModel.ActivateAsync(item);
        GlassDiagnostics.Event($"[spotlight] activate '{item.Id}' -> {opened}");
        if (opened) Dismiss();
    }

    /// <summary>
    /// 单空格搜索记录行的"执行"：把文字填进输入框并按手动输入走完整流程（TextChanged →
    /// SetQuery → 正常搜索）。不关闭面板、不启动任何东西——记录行展示的是"你输入过什么"，
    /// 而不是一次搜索结果。
    /// </summary>
    private void FillQueryFromHistory(string text)
    {
        QueryBox.Text = text;
        QueryBox.CaretIndex = text.Length;
        QueryBox.Focus();
    }

    private void OnRecentTileClick(object? sender, RoutedEventArgs e)
        => _ = ActivateItemAsync((e.Source as Control)?.DataContext as SpotlightItem);

    private void OnPreviewOpen(object? sender, RoutedEventArgs e)
    {
        // The pane's buttons act on the bound row, not on the list's selection: a click can land
        // while the list is mid-rebind, and "nothing happened" is indistinguishable from "the
        // button was never wired" without this line.
        GlassDiagnostics.Event($"[spotlight] preview open — item={viewModel.Preview.Item?.Id ?? "null"}");
        _ = ActivateItemAsync(viewModel.Preview.Item);
    }

    private void OnPreviewReveal(object? sender, RoutedEventArgs e)
    {
        var item = viewModel.Preview.Item;
        if (item == null) return;
        _ = RunPreviewAsync(viewModel.ActivateAsync(item, reveal: true));
    }

    private void OnPreviewRun(object? sender, RoutedEventArgs e)
        => _ = ActivateItemAsync(viewModel.Preview.Item);

    private void OnPreviewCopy(object? sender, RoutedEventArgs e)
    {
        var item = viewModel.Preview.Item;
        if (item == null) return;
        // Copy stays open: closing the launcher over the user's head reads as data loss.
        _ = RunPreviewAsync(viewModel.ActivateAsync(item));
    }

    private static async Task RunPreviewAsync(Task<bool> activation)
    {
        try
        {
            await activation;
        }
        catch
        {
            // Activation failures surface through the view model; never break the UI thread.
        }
    }

}
