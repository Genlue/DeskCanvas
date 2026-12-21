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
    // ---- layout -------------------------------------------------------------------

    /// <summary>
    /// Apply the card size and the grid's static inputs from settings. The tile and icon sizes are
    /// NOT set here: they depend on the width the list really has, which is only known after a
    /// layout pass (<see cref="UpdateGridMetrics"/>).
    /// </summary>
    private void ApplyLayout()
    {
        var launcher = settings.Get().EffectiveLauncher;

        applyingLayout = true;
        try
        {
            // The panel is rebuilt rather than restyled: ItemWidth lives on the WrapPanel itself
            // and an ItemsPanelTemplate cannot see DynamicResource reliably (a 0 width there
            // collapses every tile). Rebuilding also re-flows correctly when Columns changes.
            GridList.ItemsPanel = new FuncTemplate<Panel?>(() =>
            {
                gridPanel = new WrapPanel
                {
                    Orientation = Avalonia.Layout.Orientation.Horizontal,
                };

                return gridPanel;
            });

            // The 最近使用 row is laid out on the same pitch, for the same reason: the tile is the
            // grid's tile, so the cell it sits in has to be the grid's cell. A WrapPanel (not a
            // UniformGrid) is what lets the row keep that pitch instead of stretching its items
            // across the card — the strip is left-aligned like the grid's first row.
            RecentItemsControl.ItemsPanel = new FuncTemplate<Panel?>(() =>
            {
                recentPanel = new WrapPanel
                {
                    Orientation = Avalonia.Layout.Orientation.Horizontal,
                    // A panel created after the last metrics pass (the row is built when the first
                    // recent arrives) still has to start at the current cell, not at "auto".
                    ItemWidth = lastCellWidth > 0 ? lastCellWidth : double.NaN,
                    ItemHeight = lastRowHeight > 0 ? lastRowHeight : double.NaN,
                };

                return recentPanel;
            });

            // A rebuilt panel starts with no ItemWidth, so the cache must forget the old one or
            // UpdateGridMetrics would decide "nothing changed" and leave the new panel unsized.
            lastCellWidth = -1;
            ApplyCardGeometry(launcher, force: true);
            SeedGridGeometry(launcher, TargetCardWidth(launcher));
        }
        finally
        {
            applyingLayout = false;
        }
    }

    /// <summary>
    /// Size the card for the current state.
    /// <para>
    /// <b>The preview column exists only while searching.</b> On the app grid it is not merely
    /// hidden: the window gives its 280 DIP back to the grid, because a phone-shaped blank strip
    /// beside a Launchpad-style grid is worse than no preview at all. Searching brings it back and
    /// the card grows around its centre, so the motion reads as "the card made room", not as a
    /// jump to the right.
    /// </para>
    /// <para>
    /// The same rule drives the search-mode summon: an empty query there is a search <b>bar</b>
    /// (one row), not a 560 DIP card with a hole in it, and it grows to full height the moment the
    /// first result arrives — that growth is the <b>height morph</b>: instant while the overlay is
    /// not on screen (and in every headless check), on the bounce spring when it is.
    /// </para>
    /// <para>
    /// A width change is the same flight, not a separate one: the preview column is what makes the
    /// card wider, and it unfolds out of the card's own growth (<see cref="ApplyPaneReveal"/>). The
    /// only difference between the materials is <b>what carries the width</b> — 液态玻璃/全彩 jump
    /// the window to its final size and animate the card inside it, 亚克力 animates the window and
    /// the card follows, re-centring on every step because the overlay is centred on the screen.
    /// </para>
    /// </summary>
    /// <param name="force">Apply the geometry even when it already matches (a settings re-layout).</param>
    /// <param name="collapse">
    /// Run the width flight on the collapse spring (<see cref="MotionTokens.CollapseMs"/>) instead
    /// of the expand one. The 分类圆钮 retract is the only caller: a surface that is giving room
    /// back is leaving, and an exit that overshoots reads as hesitation.
    /// </param>
    private void ApplyCardGeometry(LauncherSettings launcher, bool force = false, bool collapse = false)
    {
        // A collapse flight is the Alt release: the card is growing back into the room the circles
        // are standing in, and it has to keep its left edge (and its "docked" alignment) until the
        // flight lands — LandOrbFlight releases both. Every other decision drops the flag, so a
        // reveal or a mode switch mid-retract cannot leave the card pinned left for nobody.
        categoryOrbsRetracting = collapse && !categoryOrbsShown;

        var filtering = viewModel.IsFiltering;
        // PreviewBar on AND something to preview: the pane follows the result list, not the window.
        previewEnabled = launcher.PreviewBar && filtering;

        resultsColumnWidth = Math.Min(launcher.Width, MaxTotalWidth);
        morphBaseWidth = resultsColumnWidth;

        // 分类圆钮: the bar PAYS for the circles out of its own width — the card gives up the
        // room, the window keeps the width it already had, and <c>bar + circles</c> is therefore
        // exactly as long as the bar was before Alt. (The old rule added the cluster to both the
        // card and the window, which is the extra strip the user kept seeing.)
        var cluster = OrbClusterFor(resultsColumnWidth);
        orbDiameter = cluster.Diameter;
        orbRoom = categoryOrbsShown ? cluster.Room : 0;

        var cardWidth = TargetCardWidth(launcher);
        var width = cardWidth + orbRoom;

        var screen = Screens.ScreenFromWindow(this) ?? Screens.Primary;
        var scaling = screen?.Scaling ?? 1.0;
        if (scaling <= 0) scaling = 1.0;
        var screenMaxHeight = screen != null
            ? (screen.WorkingArea.Height / scaling - 30)
            : LauncherSettings.MaxHeight;
        var targetHeight = Math.Min(launcher.Height, screenMaxHeight);
        var height = summonMode == SpotlightSummonMode.Search && !filtering
            ? SearchBarHeight
            : targetHeight;

        var widthChanged = Math.Abs(Width - width) > 0.5;
        var cardWidthChanged = Math.Abs(Card.Width - cardWidth) > 0.5;
        // The window carries the card plus the headroom the summon rise travels through.
        var heightChanged = Math.Abs(Height - (height + SurfaceTopInset)) > 0.5;

        // The card keeps its own width so the preview column can unfold *inside* a window that is
        // already at its final size. Both dimensions travel on one flight: "results arrived" is a
        // single gesture (grow down, make room to the right), not a drop followed by a slide.
        // The Alt gesture is the same flight with the window standing still: the card is the only
        // thing that travels, so a card-width change alone has to start one.

        // Whether this change is a flight decides how the window's width gets set below — both the
        // centring shift and the assignment itself are the instant path's job, never both.
        var morphing = (widthChanged || heightChanged || cardWidthChanged || force)
                       && CanAnimateCardMorph(cardWidth, height);

        // 亚克力 animates the window's own width, so the shift happens per frame in
        // RecentreDuringWidthMorph. Doing it here as well would jump the window left by half the
        // growth *before* the growth starts, and then grow it back out from there.
        var windowWidthMorphs = morphing && UsesNativeBlurTheme()
                                && (widthChanged || heightChanged);
        if (widthChanged && !force && IsVisible && !windowWidthMorphs)
        {
            // Grow/shrink around the card's centre: the window is centred by PlaceOnActiveScreen,
            // and letting it grow only to the right would visibly slide the card off centre.
            // 液态玻璃/全彩 need it here because their window lands at its final width at once.
            scaling = screen?.Scaling ?? (DesktopScaling > 0 ? DesktopScaling : 1.0);
            if (scaling <= 0) scaling = 1.0;
            var delta = (int)Math.Round((width - Width) * scaling / 2);
            Position = new PixelPoint(Position.X - delta, Position.Y);
        }

        // While the circles are out the window is <c>card + circles</c> wide, so a centred card
        // would leave half the cluster's room on each side of it. The card pins itself to the
        // window's left edge for exactly as long as that room exists; at rest the two widths are
        // equal and Center is what keeps the preview column unfolding around the card's own centre.
        ApplyCardDock();

        // The width is never written here: AnimateCardMorph owns it for the flight (for 亚克力 the
        // assignment is what starts the transition — writing it first left the property already at
        // its target, so the width never animated and the card stayed narrow until the settle), and
        // ApplyCardGeometryInstant writes it on every non-animated path.
        if (widthChanged || heightChanged || cardWidthChanged || force)
        {
            if (morphing)
            {
                AnimateCardMorph(cardWidth, height, collapse);
            }
            else
            {
                ApplyCardGeometryInstant(cardWidth, height);
            }
        }

        // While a flight owns the geometry, the pane column is driven per frame by
        // SyncMorphingCardShape — writing the resting value here would snap it to the end state on
        // the first frame of the animation.
        if (!CardMorphInFlight) UpdatePreviewVisibility();

        // A width change moves the card's right edge — the preview column appearing is exactly
        // that. On the instant path the glass has to be told right here, or it keeps drawing the
        // narrow rect it was last given and the new column sits on bare desktop; mid-flight the
        // per-frame driver feeds it instead, and this call only pins the departure frame.
        SyncGlassShape();
    }

    /// <summary>
    /// Pin the card to the window's left edge for exactly as long as the circles own the strip on
    /// the right of it. At rest the two widths are equal, so Center is what keeps the preview column
    /// unfolding around the card's own centre; while the circles are out a centred card would leave
    /// half their room on each side of it.
    /// </summary>
    private void ApplyCardDock()
    {
        var docked = categoryOrbsShown || categoryOrbsRetracting;
        var alignment = docked
            ? Avalonia.Layout.HorizontalAlignment.Left
            : Avalonia.Layout.HorizontalAlignment.Center;

        if (Card.HorizontalAlignment != alignment) Card.HorizontalAlignment = alignment;
    }

    /// <summary>
    /// The card width the current mode resolves to — the single expression
    /// <see cref="ApplyCardGeometry"/> lands on and every estimate that has to describe the card
    /// <b>before</b> it gets there (<see cref="SeedGridGeometry"/>) is derived from.
    /// <para>
    /// It reads <see cref="previewEnabled"/>, so callers must let <see cref="ApplyCardGeometry"/>
    /// resolve that first. Reading the window's current <c>Width</c> instead is what makes an
    /// estimate describe the previous mode's card while the new one is already on its way.
    /// </para>
    /// </summary>
    private double TargetCardWidth(LauncherSettings launcher)
    {
        var baseWidth = BaseCardWidth(launcher);

        // The circles are out of the card's budget entirely: they take their room out of the bar
        // (<see cref="OrbClusterFor"/>), which is what keeps bar + circles at the bar's old width.
        // They are only ever out on the bare search bar, i.e. never beside the preview column, but
        // the subtraction is written unconditionally so the two rules cannot drift apart.
        var room = categoryOrbsShown ? OrbClusterFor(baseWidth).Room : 0;

        // No pane: the card is the results column, minus the circles' room.
        if (!previewEnabled) return baseWidth - room;

        // The pane's own addend obeys the cap exactly as it did before the circles existed.
        return Math.Min(baseWidth + PreviewPaneWidth, MaxTotalWidth) - room;
    }

    /// <summary>
    /// The card's width without the preview column. This is the number the pane's reveal is
    /// measured against (see <see cref="morphBaseWidth"/>), and the number the 分类圆钮's room is
    /// carved out of.
    /// </summary>
    private static double BaseCardWidth(LauncherSettings launcher)
        => Math.Min(launcher.Width, MaxTotalWidth);

    /// <summary>
    /// The room the four circles take, and the diameter they wear, for a bar of
    /// <paramref name="barWidth"/> DIP.
    /// <para>
    /// At full size the answer is <see cref="CategoryOrbClusterWidth"/> and 64 DIP. A narrow
    /// launcher cannot pay that much and still be a search field, so the bar's contribution is
    /// capped at <see cref="MinBarCardWidth"/> and the circles shrink to fit what is left — the
    /// invariant "bar + circles == the bar's own width" holds at every width, and four circles are
    /// always legible instead of four slivers clipped by the window.
    /// </para>
    /// </summary>
    private static (double Room, double Diameter) OrbClusterFor(double barWidth)
    {
        var room = Math.Clamp(barWidth - MinBarCardWidth, 0, CategoryOrbClusterWidth);
        var diameter = Math.Clamp(
            (room - CategoryOrbLeadGap - 3 * CategoryOrbGap) / 4,
            0,
            CategoryOrbDiameter);

        if (diameter < MinOrbDiameter) return (0, CategoryOrbDiameter);

        return (CategoryOrbLeadGap + 4 * diameter + 3 * CategoryOrbGap + CategoryOrbTrailGap, diameter);
    }

    /// <summary>
    /// The preview column's room for a card of <paramref name="cardWidth"/>.
    /// <para>
    /// The 分类圆钮 used to be a second addend of the same number (they were carved out of the card
    /// back then); now they live outside the card entirely, so the only thing this has to answer is
    /// how much of the card is the pane. The pane's resting room is read from the width the flight
    /// is heading for rather than from the current one, which is what keeps the split monotone
    /// while the card travels.
    /// </para>
    /// </summary>
    private double PaneRoomFor(double cardWidth)
    {
        var target = morphTargetWidth > 0 ? morphTargetWidth : cardWidth;
        var paneRest = PaneShownFor(target) ? PaneWidthFor(target, morphBaseWidth) : 0;
        return Math.Min(paneRest, Math.Max(0, cardWidth - resultsColumnWidth));
    }

    /// <summary>
    /// The preview column's width for a card of <paramref name="cardWidth"/>: the room the card has
    /// beyond <paramref name="baseWidth"/> (the width the results list owns), capped at
    /// <see cref="PreviewPaneWidth"/> and floored at 0.
    /// <para>
    /// The reveal (<see cref="ApplyPaneReveal"/>) and the settled column
    /// (<see cref="UpdatePreviewVisibility"/>) both read this. They used to disagree: the reveal
    /// clamps to the room the card actually made, while the settled column wrote
    /// <see cref="PreviewPaneWidth"/> unconditionally — with the default 820 DIP card the target is
    /// capped at <see cref="MaxTotalWidth"/>, so the animated pane could only ever be 260 DIP and
    /// the settle pass widened it to 280, moving the divider 20 DIP left at the end of the unfold.
    /// One expression means the flight's last frame and the resting state are the same number by
    /// construction.
    /// </para>
    /// </summary>
    private static double PaneWidthFor(double cardWidth, double baseWidth)
        => baseWidth <= 0
            ? PreviewPaneWidth
            : Math.Max(0, Math.Min(PreviewPaneWidth, cardWidth - baseWidth));

    /// <summary>
    /// Whether the pane's visibility rule (预览栏只在筛选时出现 + 窄窗退化) holds for a card of
    /// <paramref name="cardWidth"/>, i.e. whether <see cref="UpdatePreviewVisibility"/> would show
    /// the column for it.
    /// </summary>
    private bool PaneShownFor(double cardWidth)
        => previewEnabled && cardWidth >= MinPreviewTotalWidth;

    /// <summary>
    /// Whether the bar ↔ card height change may morph: only a visible overlay with the animation
    /// enabled. Everything else (first layout, headless checks, settings re-layouts while hidden)
    /// takes the instant path, so no check ever sees a half-way height.
    /// </summary>
    private bool CanAnimateCardMorph(double cardWidth, double height)
        => IsVisible
           && settings.Get().EffectiveLauncher.AnimateSummon
           && !applyingLayout
           && (Math.Abs(Card.Height - height) > 0.5 || Math.Abs(Card.Width - cardWidth) > 0.5);

    /// <summary>True while a geometry flight (card or window) owns the card's size.</summary>
    private bool CardMorphInFlight => cardMorphRunning || windowMorphRunning;

    /// <summary>
    /// Resize the window and the card to a height with no transition at all: the resting geometry
    /// every non-animated path (and every headless check) lands on.
    /// </summary>
    private void ApplyCardGeometryInstant(double cardWidth, double height)
    {
        morphSettleTimer?.Stop();
        morphSettleTimer = null;
        cardMorphRunning = false;
        windowMorphRunning = false;
        // An instant geometry is at rest by definition: whatever flight was in the air has been
        // replaced, so the viewport describes this card again from the next layout pass on.
        widthFlightRunning = false;
        Card.Transitions = null;
        if (Transitions != null) Transitions = null;
        ExitAcrylicMorphDegradation();

        morphTargetWidth = cardWidth;
        morphTargetHeight = height;
        morphConfigRadius = ConfiguredCardRadius();

        // The geometry is already at rest, so the circles have either landed (still shown: their
        // room stays) or given the room back (a retract): nothing is left to hold.
        LandOrbFlight();
        orbRoom = categoryOrbsShown ? orbRoom : 0;
        ApplyCardDock();

        Width = cardWidth + orbRoom;
        Height = height + SurfaceTopInset;
        Card.Width = cardWidth;
        Card.Height = height;
        var instantRadius = CardRadiusFor(height, morphConfigRadius);
        Card.CornerRadius = new CornerRadius(instantRadius);
        UpdatePreviewVisibility();
        EndPreviewReveal();
        if (GlassSurface.IsVisible)
            GlassSurface.SetAnimationFrameShape(new Rect(0, 0, cardWidth, height), instantRadius);
    }

    /// <summary>
    /// One geometry flight, split by material exactly as the material physics demand (动效交接 §5.3):
    /// <list type="bullet">
    /// <item><description><b>液态玻璃 / 全彩</b> — the window lands at its final size at once (no
    /// <c>SetWindowPos</c> storm, no region re-cut) and the <b>card</b> travels inside it; the glass
    /// follows the covered rect every frame through <see cref="GlassSurfaceBase.SetAnimationFrameShape"/>.
    /// A width change here is what makes the preview column unfold instead of appearing.</description></item>
    /// <item><description><b>亚克力</b> — the window IS the shape, so the window's own width and
    /// height animate (every step is a resize + a region re-cut in <see cref="RefreshWindowRegion"/>),
    /// the window is re-centred on every width step because the overlay is centred on the screen, and
    /// the card temporarily paints itself opaque because there is no OS blur behind a mid-resize
    /// window.</description></item>
    /// </list>
    /// </summary>
    /// <param name="collapse">
    /// Fly on the collapse spring instead of the expand one (the 分类圆钮 retract). Only the timing
    /// changes — the geometry, the per-frame drivers and the settle pass are the same flight.
    /// </param>
    private void AnimateCardMorph(double cardWidth, double height, bool collapse = false)
    {
        morphTargetWidth = cardWidth;
        morphTargetHeight = height;
        morphConfigRadius = ConfiguredCardRadius();

        // The window is <c>card + circles</c>. The Alt gesture never changes that number (the card
        // gives up exactly what the circles take), so the window stands still and the card is the
        // only thing that travels — the same flight, driven by the card alone.
        var windowWidth = cardWidth + orbRoom;

        var fromWidth = double.IsNaN(Card.Width) || Card.Width <= 0 ? cardWidth : Card.Width;
        var fromHeight = double.IsNaN(Card.Height) || Card.Height <= 0 ? Height : Card.Height;
        morphSettleTimer?.Stop();

        // Only a width that actually travels makes the viewport lie; a height-only morph keeps the
        // measurement live, which is what lets the scrollbar correction land while the card grows
        // downward. Assigned rather than OR-ed: a new flight's own width is the only one that counts.
        widthFlightRunning = Math.Abs(cardWidth - fromWidth) > 0.5;

        // An exit is shorter and never overshoots (MotionTokens: Collapse 180 ms, critically damped).
        var duration = TimeSpan.FromMilliseconds(collapse ? MotionTokens.CollapseMs : CardMorphMs);
        var easing = collapse ? CardFadeEasing : CardMorphEasing;

        // 亚克力's branch exists because the window IS the shape there: its resize is what carries
        // the geometry. When the window is not moving at all (the Alt gesture: the bar narrows
        // inside a window that keeps its width) there is nothing for the window to carry, so the
        // card takes the same transition the other two materials use.
        var windowHeight = height + SurfaceTopInset;
        var windowTravels = Math.Abs(Width - windowWidth) > 0.5 || Math.Abs(Height - windowHeight) > 0.5;
        if (UsesNativeBlurTheme() && windowTravels)
        {
            EnterAcrylicMorphDegradation();
            Card.Transitions = null;
            Card.Width = fromWidth;
            Card.Height = fromHeight;
            windowMorphRunning = true;
            cardMorphRunning = false;

            // Growing a centred window only to the right would slide the card off centre, so the
            // centre is captured once and the left edge follows every width step.
            morphCentreX = Position.X + Width * WindowScaling() / 2;

            Transitions = new Transitions
            {
                new DoubleTransition { Property = WidthProperty, Duration = duration, Easing = easing },
                new DoubleTransition { Property = HeightProperty, Duration = duration, Easing = easing },
            };
            Width = windowWidth;
            Height = windowHeight;
            SyncMorphingCardShape(fromWidth, fromHeight);
        }
        else
        {
            ExitAcrylicMorphDegradation();
            // The window is final from the first frame; only the card (and the glass) travel.
            Width = windowWidth;
            Height = windowHeight;
            windowMorphRunning = false;
            cardMorphRunning = true;
            Card.Transitions = new Transitions
            {
                new DoubleTransition { Property = WidthProperty, Duration = duration, Easing = easing },
                new DoubleTransition { Property = HeightProperty, Duration = duration, Easing = easing },
            };
            Card.Width = cardWidth;
            Card.Height = height;
            // The first frame the transition covers is still the pre-morph rect (the property's
            // animated value starts at the departure size), so that is what the glass is fed.
            SyncMorphingCardShape(fromWidth, fromHeight);
        }

        morphSettleTimer = new DispatcherTimer { Interval = duration + TimeSpan.FromMilliseconds(CardMorphSettlePadMs) };
        morphSettleTimer.Tick += (_, _) =>
        {
            morphSettleTimer?.Stop();
            morphSettleTimer = null;
            SettleCardMorph();
        };
        morphSettleTimer.Start();

        // The rows' entrance belongs to the one morph that means "results just arrived": the bar
        // growing into the card. A per-keystroke filter rebuild changes nothing here (the height
        // never moves), so the list cannot flicker on typing.
        if (fromHeight <= SearchBarHeight + 1 && height > fromHeight + 1 && viewModel.IsFiltering)
        {
            StaggerResultRows();
        }
    }

    /// <summary>Compatibility entry point for the checks and the height-only call sites.</summary>
    private void AnimateCardGeometry(double height)
        => AnimateCardMorph(Card.Width > 0 ? Card.Width : Width - orbRoom, height);

    /// <summary>The morph is over (or the window hid mid-flight): land on the resting geometry.</summary>
    private void SettleCardMorph()
    {
        morphSettleTimer = null;
        cardMorphRunning = false;
        windowMorphRunning = false;
        Card.Transitions = null;
        Transitions = null;

        // The flight is over, so the viewport finally describes the card the seed was written for.
        // One real measurement lands here — it corrects the estimate's scrollbar error and, against
        // a correct seed, moves nothing. Posted after the settle's layout pass, because the viewport
        // is only current once that pass has arranged the card at its final width.
        var remeasure = widthFlightRunning;
        widthFlightRunning = false;

        // Always land, hidden or not: a dismiss that outran the morph leaves the card on its
        // animated size, and the next summon must start from the resting geometry whatever path it
        // takes. (The glass's shape feed and the region are both no-ops while hidden.)
        // The flight has landed on the target width, so the circles' held room is the target's (0
        // after a retract) — the flag's job is done, and the window lands on <c>card + room</c>.
        LandOrbFlight();
        orbRoom = categoryOrbsShown ? orbRoom : 0;
        ApplyCardDock();

        Card.Width = morphTargetWidth;
        Card.Height = morphTargetHeight;
        Width = morphTargetWidth + orbRoom;
        Height = morphTargetHeight + SurfaceTopInset;
        var restingRadius = CardRadiusFor(morphTargetHeight, morphConfigRadius);
        Card.CornerRadius = new CornerRadius(restingRadius);
        UpdatePreviewVisibility();
        if (GlassSurface.IsVisible)
            GlassSurface.SetAnimationFrameShape(new Rect(0, 0, morphTargetWidth, morphTargetHeight), restingRadius);
        ExitAcrylicMorphDegradation();

        if (remeasure) Dispatcher.UIThread.Post(UpdateGridMetrics, DispatcherPriority.Loaded);
    }

    /// <summary>Screen scaling of the window's display, for the per-step recentring.</summary>
    private double WindowScaling()
    {
        var scaling = Screens.ScreenFromWindow(this)?.Scaling ?? (DesktopScaling > 0 ? DesktopScaling : 1.0);
        return scaling > 0 ? scaling : 1.0;
    }

    /// <summary>The card radius the settings resolve right now (the morph caches it once per flight).</summary>
    private double ConfiguredCardRadius()
        => settings.Get().EffectiveLauncher.EffectiveCornerRadius(settings.Get().Dimensions.Radius);

    /// <summary>Whether the launcher currently resolves to the OS-blurred material (亚克力).</summary>
    private bool UsesNativeBlurTheme()
        => ResolveLauncherTheme(settings.Get().EffectiveLauncher).Theme.UsesNativeBlur;

    /// <summary>
    /// The card's corner radius for a card of <paramref name="height"/> — one rule for the resting
    /// shapes and every frame of the morph between them.
    /// <para>
    /// <b>The bare search bar is a CAPSULE.</b> At <see cref="SearchBarHeight"/> its two ends are
    /// half-circles whatever 圆角 the settings ask for, because that is the shape the four 分类圆钮
    /// standing beside it wear: a bar with the configured 8 DIP corners next to four perfect circles
    /// reads as two different families of object. The configured radius belongs to the <i>panel</i>
    /// that opens below the bar.
    /// </para>
    /// <para>
    /// <b>The change between them is a transition, not a switch.</b> The radius is a pure function
    /// of the height, so the morph driver evaluates it on every frame and the ends relax as the
    /// card grows: the capsule holds at 68 DIP and travels to the configured radius over the first
    /// bar-height of growth (68 → 136 DIP), which is the stretch the eye is already watching.
    /// Without the blend a small configured radius (say 8) would snap 34 → 8 on the first frame of
    /// the expansion; with it the ends tighten continuously, and the curve is monotone in the
    /// direction of the travel. Past that stretch the rule is the old clamp
    /// (<c>min(configured, height / 2)</c>), so a short card never draws an arc taller than itself.
    /// </para>
    /// </summary>
    private static double CardRadiusFor(double height, double configured)
    {
        if (height <= 0) return Math.Max(0, configured);

        // The bar's own ends: a half-circle on a 68 DIP bar.
        var capsule = SearchBarHeight / 2;
        if (height <= SearchBarHeight + 0.01) return capsule;

        var target = Math.Min(configured, height / 2);
        var t = Math.Clamp((height - SearchBarHeight) / SearchBarHeight, 0, 1);
        return capsule + (target - capsule) * t;
    }

    /// <summary>The radius the card wears at its current height (the per-frame morph rule).</summary>
    private double MorphRadius(double height) => CardRadiusFor(height, morphConfigRadius);

    /// <summary>
    /// Feed the glass surface the rect the card covers <b>right now</b>, whatever moved it.
    /// <para>
    /// The height morph has its own per-frame driver (<see cref="SyncMorphingCardShape"/>, which
    /// also drives the width once the card's width is the thing that moves). What this answers is
    /// every path <i>outside</i> a flight: the preview column widening the card by
    /// <see cref="PreviewPaneWidth"/> DIP in a single step, with the surface still painting the
    /// rect it was last given. That is why 液态玻璃 showed the preview column over bare desktop —
    /// the window had grown, the glass had not. It is the same failure 毛玻璃 had with its native
    /// region, which <see cref="RefreshWindowRegion"/> answers by re-cutting on every resize.
    /// </para>
    /// <para>
    /// Called from <see cref="ApplyCardGeometry"/> (the width branch), <see cref="ApplyAppearance"/>
    /// (the material can resolve <i>after</i> the geometry, and a feed before the material exists is
    /// dropped) and the <c>Resized</c> handler (any other path that moves the card's edge, including
    /// a DPI change). During a morph the card's animated height is what is real, so the height is
    /// read off the card rather than from the morph target.
    /// </para>
    /// </summary>
    private void SyncGlassShape()
    {
        if (!GlassSurface.IsVisible) return;

        var height = Card.Height;
        if (double.IsNaN(height) || height <= 0) height = Height;
        if (double.IsNaN(height) || height <= 0) return;

        // The card's width, not the window's: while the preview column unfolds the window is
        // already final and only the card is narrower. Reading the window here was what left the
        // glass painting the pre-unfold rect for the whole flight.
        var width = Card.Width;
        if (double.IsNaN(width) || width <= 0) width = Width;
        if (double.IsNaN(width) || width <= 0) width = Bounds.Width;
        if (double.IsNaN(width) || width <= 0) return;

        // The card's own radius, not the settings': mid-morph it is the capsule of the animated
        // height, at rest it is the configured radius ApplyAppearance pushed onto both of them.
        var radius = Card.CornerRadius.TopLeft;
        if (radius <= 0) radius = morphConfigRadius;

        GlassSurface.SetAnimationFrameShape(new Rect(0, 0, Math.Max(1, width), Math.Max(1, height)), radius);
    }

    /// <summary>
    /// Per morph frame: keep the card's radius a capsule of its current height and feed the glass
    /// the rect that is actually covered, so the refraction follows the card's edge instead of
    /// the window's.
    /// </summary>
    private void SyncMorphingCardShape(double width, double height)
    {
        var radius = MorphRadius(height);
        if (Math.Abs(Card.CornerRadius.TopLeft - radius) > 0.01)
            Card.CornerRadius = new CornerRadius(radius);

        // The pane's reveal rides the card's width, so the column is always exactly as wide as the
        // room the card just made. That is what keeps the results column from re-wrapping mid-flight.
        ApplyPaneReveal(width);

        if (GlassSurface.IsVisible)
            GlassSurface.SetAnimationFrameShape(new Rect(0, 0, Math.Max(1, width), Math.Max(1, height)), radius);
    }

    /// <summary>
    /// Drive the preview column from the card's current width: 0 when the card is only as wide as
    /// the results list, the room it has made (up to <see cref="PreviewPaneWidth"/>) once it is
    /// wider. Reads the same <see cref="PaneWidthFor"/> the settled column does, so the last frame
    /// of the unfold and the resting state cannot disagree.
    /// </summary>
    private void ApplyPaneReveal(double cardWidth)
    {
        if (morphBaseWidth <= 0) return;

        var pane = PaneRoomFor(cardWidth);
        var shown = pane > 0.5;
        if (shown) BeginPreviewReveal(); else EndPreviewReveal();

        PreviewPane.IsVisible = shown;
        PreviewHairline.IsVisible = shown;

        var columns = CardColumns.ColumnDefinitions;
        if (columns.Count >= 3)
        {
            columns[1].Width = new GridLength(shown ? 1 : 0);
            columns[2].Width = new GridLength(pane);
        }
    }

    /// <summary>
    /// The pane's content arrives <b>after</b> the card has made room, not at the same instant: a
    /// fade plus an 8 DIP rise, delayed by <see cref="MotionTokens.PaneRevealDelayMs"/>. Without the
    /// delay the content is already there when the column starts to widen, which reads as the text
    /// being squeezed out rather than the pane unfolding.
    /// </summary>
    private void BeginPreviewReveal()
    {
        if (previewRevealStarted) return;
        previewRevealStarted = true;

        PreviewContent.Opacity = 0;
        previewRevealRise = new TranslateTransform(0, MotionTokens.PaneRevealRiseFrom);
        PreviewContent.RenderTransform = previewRevealRise;

        var rise = previewRevealRise;
        DispatcherTimer.RunOnce(() =>
        {
            // The pane may have collapsed (or been re-revealed with a new transform) inside the
            // delay: only the flight that is still installed gets to run.
            if (!previewRevealStarted || !ReferenceEquals(PreviewContent.RenderTransform, rise))
                return;

            PreviewContent.Transitions = new Transitions
            {
                new DoubleTransition { Property = Visual.OpacityProperty, Duration = ResultStaggerDuration, Easing = CardFadeEasing },
            };
            rise.Transitions = new Transitions
            {
                new DoubleTransition { Property = TranslateTransform.YProperty, Duration = ResultStaggerDuration, Easing = CardFadeEasing },
            };
            PreviewContent.Opacity = 1;
            rise.Y = 0;

            DispatcherTimer.RunOnce(() =>
            {
                PreviewContent.Transitions = null;
                rise.Transitions = null;
                if (ReferenceEquals(PreviewContent.RenderTransform, rise)) PreviewContent.RenderTransform = null;
            }, ResultStaggerDuration + TimeSpan.FromMilliseconds(40));
        }, TimeSpan.FromMilliseconds(MotionTokens.PaneRevealDelayMs));
    }

    /// <summary>The pane collapsed (or the flight was abandoned): drop the reveal state.</summary>
    private void EndPreviewReveal()
    {
        if (!previewRevealStarted) return;
        previewRevealStarted = false;
        PreviewContent.Transitions = null;
        PreviewContent.Opacity = 1;
        if (previewRevealRise != null)
        {
            previewRevealRise.Transitions = null;
            if (ReferenceEquals(PreviewContent.RenderTransform, previewRevealRise))
                PreviewContent.RenderTransform = null;
            previewRevealRise = null;
        }
    }

    private void OnCardSizeAnimated(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (!cardMorphRunning) return;
        if (e.Property != WidthProperty && e.Property != HeightProperty) return;
        SyncMorphingCardShape(Card.Width, Card.Height);

        // 毛玻璃: the native region is the card (plus the circles while they are out), and during this
        // flight the card is the only thing that moves — the window's Resized never fires, so the cut
        // has to follow the card from here or the bar would grow outside its own region.
        if (UsesNativeBlurTheme()) RefreshWindowRegion();
    }

    private void OnWindowSizeAnimated(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (!windowMorphRunning) return;

        if (e.Property == WidthProperty)
        {
            // 亚克力: the card follows the animating window (the window is the shape), the 1-bit
            // region is re-cut by the Resized handler on every step, and the window is re-centred
            // because it grows around the screen centre rather than to the right.
            Card.Width = Math.Max(0, Width - orbRoom);
            RecentreDuringWidthMorph();
        }
        else if (e.Property == HeightProperty)
        {
            Card.Height = Math.Max(0, Height - SurfaceTopInset);
        }
        else
        {
            return;
        }

        SyncMorphingCardShape(Card.Width, Card.Height);
    }

    private void RecentreDuringWidthMorph()
    {
        if (morphCentreX <= double.MinValue / 2) return;
        var x = (int)Math.Round(morphCentreX - Width * WindowScaling() / 2);
        if (Position.X != x) Position = new PixelPoint(x, Position.Y);
    }

    /// <summary>
    /// 亚克力's morph degradation: while the window itself is mid-resize there is no settled OS
    /// blur behind it, so the card paints itself opaque for the flight — "the card grows, then
    /// the glass sets" reads better than a region-edge that jitters for 320 ms.
    /// </summary>
    private void EnterAcrylicMorphDegradation()
    {
        if (acrylicMorphDegraded) return;
        acrylicMorphDegraded = true;
        if (Card.Background is ISolidColorBrush { Color: var color })
            Card.Background = new SolidColorBrush(Color.FromArgb(255, color.R, color.G, color.B));
        TransparencyLevelHint = new[] { WindowTransparencyLevel.Transparent };
    }

    /// <summary>
    /// End the morph degradation. ApplyAppearance is idempotent and the single source of the card
    /// fill, the transparency level and the native region — re-running it restores exactly the
    /// pre-degradation state, whatever changed in the meantime.
    /// </summary>
    private void ExitAcrylicMorphDegradation()
    {
        if (!acrylicMorphDegraded) return;
        acrylicMorphDegraded = false;
        ApplyAppearance();
    }

    /// <summary>Per-row delay of the results stagger (12–18 ms, ≤120 ms total — 动效交接 §5.2-3).</summary>
    private const int ResultStaggerStepMs = MotionTokens.RowStaggerStepMs;

    /// <summary>One row's stagger flight: an opacity fade-in plus a 4 DIP rise.</summary>
    private static readonly TimeSpan ResultStaggerDuration = TimeSpan.FromMilliseconds(MotionTokens.RowStaggerMs);

    /// <summary>
    /// The results' entrance: the realized rows fade in and rise 4 DIP, staggered ~14 ms apart.
    /// Runs only for the bar → card morph (the first results arriving) — never for a filter
    /// rebuild, which is what keeps "输入即筛选" flicker-free.
    /// </summary>
    private void StaggerResultRows()
    {
        var rows = ResultList.GetRealizedContainers().Take(8).ToList();
        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            row.Opacity = 0;
            var rise = new TranslateTransform(0, MotionTokens.RowRiseFrom);
            row.RenderTransform = rise;

            DispatcherTimer.RunOnce(() =>
            {
                // The list may have been rebuilt by a faster keystroke — only an attached row animates.
                if (row.Parent == null) return;
                row.Transitions = new Transitions
                {
                    new DoubleTransition { Property = Visual.OpacityProperty, Duration = ResultStaggerDuration, Easing = CardFadeEasing },
                };
                rise.Transitions = new Transitions
                {
                    new DoubleTransition { Property = TranslateTransform.YProperty, Duration = ResultStaggerDuration, Easing = CardFadeEasing },
                };
                row.Opacity = 1;
                rise.Y = 0;

                // Detach once the flight lands: a lingering opacity transition would swallow any
                // later programmatic write on the same row.
                DispatcherTimer.RunOnce(() =>
                {
                    row.Transitions = null;
                    rise.Transitions = null;
                    if (ReferenceEquals(row.RenderTransform, rise)) row.RenderTransform = null;
                }, ResultStaggerDuration + TimeSpan.FromMilliseconds(40));
            }, TimeSpan.FromMilliseconds(i * ResultStaggerStepMs));
        }
    }

    /// <summary>
    /// Show or collapse the preview column; the width rule lives with the layout.
    /// <para>
    /// The column is <see cref="PaneWidthFor"/>, the same expression the reveal drives it with, so
    /// the settled state is exactly the state the unfold ends on. A card that has no room left for
    /// the pane (the <see cref="MaxTotalWidth"/> cap reached by the card's own width) collapses the
    /// column instead of squeezing the results list by a width the flight never gave it.
    /// </para>
    /// </summary>
    private void UpdatePreviewVisibility()
    {
        // The pane is measured against the CARD, never the window: while the circles are out the
        // window is <c>card + room</c> wide, and reading that number here would give the preview a
        // strip of room the card does not have.
        var cardWidth = Card.Width > 0 ? Card.Width : Width - orbRoom;
        var pane = PaneRoomFor(cardWidth);

        previewShown = pane > 0.5;
        PreviewPane.IsVisible = previewShown;
        PreviewHairline.IsVisible = previewShown;

        var columns = CardColumns.ColumnDefinitions;
        if (columns.Count >= 3)
        {
            columns[1].Width = new GridLength(previewShown ? 1 : 0);
            columns[2].Width = new GridLength(previewShown ? pane : 0);
        }

        // Resized covers a width change, but the pane can also appear without the window's size
        // moving (a narrow card where the column was already reserved). Post once after layout:
        // the region must always describe the card that is actually on screen.
        if (IsVisible)
        {
            Dispatcher.UIThread.Post(RefreshWindowRegion, DispatcherPriority.Loaded);
        }
    }

    private void OnPreviewLayoutUpdated(object? sender, EventArgs e) => UpdatePreviewMediaMaxHeight();

    /// <summary>
    /// Cap the hero image at the room the pane has left under it.
    /// <para>
    /// The frame has no <c>Height</c> of its own: the image inside is measured Uniform against the
    /// pane's width, so the box takes the content's aspect and a portrait page is drawn as tall as
    /// it is. What a fixed height used to guarantee — a preview that never pushes the details out
    /// of the card — is now this ceiling. Everything under the hero (title, type line, detail rows,
    /// excerpt, action buttons) keeps its measured height, so the hero may take what is left of the
    /// card and no more. The card's height is the 最大高度 from settings (clamped to the screen in
    /// <see cref="ApplyCardGeometry"/>), which is exactly "settings height minus the info below".
    /// </para>
    /// <para>
    /// Runs from <c>LayoutUpdated</c> because <see cref="Layoutable.Bounds"/> of the siblings below
    /// is only current after the pass that arranged them, and because the pane's height changes
    /// with no event of its own (the card is resized from settings). Setting
    /// <see cref="Layoutable.MaxHeight"/> invalidates a measure, so the 0.5 DIP guard is what keeps
    /// the second pass from scheduling a third; <see cref="PreviewMediaCapSlack"/> is what keeps a
    /// hero that fills the pane exactly from flipping the scrollbar on and off forever.
    /// </para>
    /// </summary>
    private void UpdatePreviewMediaMaxHeight()
    {
        if (PreviewContent == null || !PreviewContent.IsVisible) return;

        var viewport = PreviewScroll.Bounds.Height;
        if (viewport <= 0) return;

        var below = 0.0;
        var gaps = 0;
        var afterHero = false;
        foreach (var child in PreviewContent.Children)
        {
            if (!afterHero)
            {
                if (!ReferenceEquals(child, PreviewMediaFrame)) continue;
                afterHero = true;
                continue;
            }

            // Collapsed children contribute neither a height nor a gap — the StackPanel skips
            // them the same way, so the sum below equals what the pane really spends.
            if (!child.IsVisible) continue;
            below += child.Bounds.Height;
            gaps++;
        }

        var available = viewport
            - PreviewContent.Margin.Top - PreviewContent.Margin.Bottom
            - below - PreviewContent.Spacing * gaps
            - PreviewMediaCapSlack;

        var cap = Math.Max(PreviewMediaBaseHeight, available);
        if (Math.Abs(PreviewMediaFrame.MaxHeight - cap) > 0.5) PreviewMediaFrame.MaxHeight = cap;
    }

    /// <summary>
    /// Derive the grid from the card width <b>before</b> the first layout pass.
    /// <para>
    /// The tiles are created by that pass, and a template reads its geometry resources once, when it
    /// is built — so without a seed the first frame is painted with the placeholder sizes and only
    /// the frame after it shows the real grid. <see cref="UpdateGridMetrics"/> refines the numbers
    /// from the list's real viewport later (the estimate is derived from the card width minus fixed
    /// margins, so it cannot see the list's vertical scrollbar and is up to a scrollbar wide);
    /// nothing here is ever the final word, it just means the panel is never left unsized.
    /// </para>
    /// <para>
    /// The 最近使用 strip makes this load-bearing rather than cosmetic: its <c>WrapPanel</c> is told
    /// the same cell as the grid, so a cell that belongs to a <b>different</b> card width lays the
    /// strip out for a host it does not have — seven cells that no longer fit wrap into a second
    /// row, and the grid below is pushed down by a row (the reported "最近使用下方空一行再跳位").
    /// Seeding for the target width is necessary but not sufficient: the refinement must also be
    /// held off for the duration of the flight (<see cref="widthFlightRunning"/>), or it overwrites
    /// this seed with a cell measured from a card that is still travelling.
    /// </para>
    /// </summary>
    /// <param name="cardWidth">
    /// The width the card is heading for — <see cref="TargetCardWidth"/>, never the window's current
    /// <c>Width</c>: during a width flight the window is already at (or still at) another size, and
    /// the strip is shown inside that very frame.
    /// </param>
    private void SeedGridGeometry(LauncherSettings launcher, double cardWidth)
    {
        // Card width minus the preview column when it will be there, minus the list's 18 px margins
        // on both sides and the 1 px hairline. (The 分类圆钮 are not part of the card at all: their
        // room is already out of <paramref name="cardWidth"/>, so there is nothing to subtract for
        // them here.) Both numbers come from the same rules the settled layout uses, on the base
        // width ApplyCardGeometry just recorded, so the seed describes the card this mode is
        // heading for. The second argument is 0: an estimate is not a measurement.
        var baseWidth = BaseCardWidth(launcher);
        var pane = PaneShownFor(cardWidth) ? PaneWidthFor(cardWidth, baseWidth) : 0;
        var contentWidth = cardWidth - (pane > 0.5 ? pane + 1 : 0);
        // The estimate has to give way to a measurement of the same content column: it is derived
        // from the card width minus fixed margins, so it cannot see the list's vertical scrollbar
        // and lands a scrollbar too wide. Re-deriving from the measured width keeps a strip that
        // already fits exactly fitting — the difference between one row and two.
        var estimated = Math.Max(1, contentWidth - 37);
        var available = lastMeasuredWidth > 0 && Math.Abs(estimated - lastMeasuredWidth) <= 2
            ? lastMeasuredWidth
            : estimated;
        ApplyMetrics(launcher.GridFor(available), available: 0);
    }

    private void OnGridLayoutUpdated(object? sender, EventArgs e) => UpdateGridMetrics();

    private void OnResultListLayoutUpdated(object? sender, EventArgs e) => ScheduleResultHighlightUpdate();

    /// <summary>
    /// Derive the cell, the icon and the row height from the width the tiles actually get.
    /// <para>
    /// The width must come from the list's <see cref="ScrollViewer.Viewport"/>: <c>GridList.Bounds</c>
    /// still contains the vertical scrollbar, so dividing it by the column count produced N tiles
    /// that did not fit — the last column stayed empty and the row overflowed into a scrollbar.
    /// </para>
    /// <para>
    /// The icon size is a <b>result</b>, not an input: <c>icon = cell − cell × gap%</c>. That is what
    /// makes "N icons, evenly spread" hold at any window width.
    /// </para>
    /// </summary>
    private void UpdateGridMetrics()
    {
        if (applyingLayout || gridPanel == null) return;

        // The viewport is only the truth while the card is at rest. Mid-flight it still describes
        // the width the flight is leaving, and a cell derived from it is wider than the card the
        // strip is being arranged in — the strip wraps, the grid below is pushed down by a row, and
        // the settle measurement pulls both back (see widthFlightRunning). The seed already
        // describes the target card; the one real measurement runs when the flight lands.
        if (widthFlightRunning) return;

        gridScroll ??= GridList.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();

        var available = gridScroll?.Viewport.Width ?? 0;
        if (available < 1) available = GridList.Bounds.Width;
        if (available < 1) return;

        ApplyMetrics(settings.Get().EffectiveLauncher.GridFor(available), available);
    }

    /// <summary>
    /// Push one derived grid onto the panel, the tile resources and the live tiles.
    /// </summary>
    /// <param name="metrics">The geometry to apply.</param>
    /// <param name="available">
    /// The width the metrics were derived from, for the trace. 0 when the caller only had an estimate
    /// (<see cref="SeedGridGeometry"/>), which must not be logged as if it were measured.
    /// </param>
    private void ApplyMetrics(LauncherGridMetrics metrics, double available)
    {
        // A measurement is the width every later estimate for the same content column defers to
        // (see lastMeasuredWidth). The seed passes 0 — an estimate must not claim to be one.
        if (available >= 1) lastMeasuredWidth = available;

        var changed = StoreMetrics(metrics);

        // Unconditional: the panel is rebuilt on every ApplyLayout and the seed runs before the
        // template has created it, so "the numbers did not change" says nothing about whether the
        // live panel has ever been told them. Same-value setters are no-ops.
        if (gridPanel != null)
        {
            gridPanel.ItemWidth = metrics.CellWidth;
            gridPanel.ItemHeight = metrics.RowHeight;
        }

        // The recents strip follows the grid's cell, not its own width: that is what makes the two
        // rows line up column for column.
        if (recentPanel != null)
        {
            recentPanel.ItemWidth = metrics.CellWidth;
            recentPanel.ItemHeight = metrics.RowHeight;
        }

        ApplyTileGeometry();
        if (!changed || available < 1) return;

        // The grid's geometry is derived, so the trace is the only place to see what it resolved
        // to: "N icons per row, each this big" is the whole contract of the new model.
        GlassDiagnostics.Event(
            $"[spotlight] grid {metrics.Columns}×{available:F0}px cell {metrics.CellWidth:F1} " +
            $"icon {metrics.IconSize:F1} row {metrics.RowHeight:F1} names {settings.Get().EffectiveLauncher.ShowNames} " +
            $"rowGap {settings.Get().EffectiveLauncher.RowGapPercent}% inset {lastSelectionInset.Left:F1},{lastSelectionInset.Top:F1}");
    }

    /// <summary>
    /// Derive the halo and remember the numbers. Returns true when anything changed, so the caller
    /// knows whether the panel and the tiles have to be touched. Deliberately free of the panel: the
    /// seed runs before the first layout pass has created it.
    /// </summary>
    private bool StoreMetrics(LauncherGridMetrics metrics)
    {
        // The selection highlight is a halo around the TILE (icon + label), not the whole cell: a
        // cell-sized box around a small icon (a 6-column grid with 45% gutters is 130 × 147 for a
        // 72 px icon) reads as a giant empty rectangle. `pad` is the air the halo keeps around the
        // content, capped by the row gutter so two neighbouring halos can never touch; the insets
        // that produce it are the leftover gutter split between the two sides.
        var rowGutter = Math.Max(0, metrics.RowHeight - metrics.ContentHeight);
        var pad = Math.Max(2.0, Math.Min(8.0, rowGutter / 2));
        var selectionInset = new Thickness(
            Math.Max(0, (metrics.CellWidth - metrics.IconSize) / 2 - pad),
            Math.Max(0, rowGutter / 2 - pad));
        var haloWidth = Math.Max(metrics.IconSize, metrics.CellWidth - 2 * selectionInset.Left);
        var nameLines = settings.Get().EffectiveLauncher.NameLines;

        var unchanged = Math.Abs(metrics.CellWidth - lastCellWidth) < 0.01
                        && Math.Abs(metrics.IconSize - lastIconSize) < 0.01
                        && Math.Abs(metrics.RowHeight - lastRowHeight) < 0.01
                        && Math.Abs(metrics.LabelHeight - lastLabelHeight) < 0.01
                        && nameLines == lastNameLines
                        && selectionInset.Equals(lastSelectionInset)
                        && Math.Abs(haloWidth - lastLabelWidth) < 0.01;
        if (unchanged) return false;

        lastCellWidth = metrics.CellWidth;
        lastIconSize = metrics.IconSize;
        lastRowHeight = metrics.RowHeight;
        lastLabelHeight = metrics.LabelHeight;
        lastNameLines = nameLines;
        lastSelectionInset = selectionInset;
        lastLabelWidth = haloWidth;

        Resources["SpotlightTileWidth"] = metrics.CellWidth;
        Resources["SpotlightIconSize"] = metrics.IconSize;
        Resources["SpotlightTileHeight"] = metrics.RowHeight;
        Resources["SpotlightTileContentHeight"] = metrics.ContentHeight;
        Resources["SpotlightLabelWidth"] = haloWidth;
        Resources["SpotlightLabelHeight"] = metrics.LabelHeight;
        return true;
    }

    /// <summary>
    /// Paint the current geometry onto every realized tile.
    /// <para>
    /// The templates read the same numbers through <c>DynamicResource</c>, but that only applies to a
    /// container created <i>after</i> the dictionary was written — a resource entry replaced at run
    /// time is not re-pushed into an already-built template on every platform/build. Since the icon,
    /// the tile width, the name's max width and the selection inset all change on the same event
    /// (a resize, a column count, a row gap), the authoritative path is this one: write the values
    /// straight onto the live visuals. The resources stay as the defaults a brand-new container
    /// starts from.
    /// </para>
    /// </summary>
    private void ApplyTileGeometry()
    {
        if (lastCellWidth < 1) return;

        foreach (var container in GridList.GetRealizedContainers())
        {
            // The grid's halo is the item's presenter: the ListBoxItem itself is the whole cell,
            // and a cell-sized highlight around a smaller icon reads as an empty rectangle.
            var presenter = container.GetVisualDescendants()
                .OfType<Avalonia.Controls.Presenters.ContentPresenter>()
                .FirstOrDefault();
            PaintTile(container, presenter);
        }

        // The recents strip carries the same tiles, so it needs the same numbers. Its halo is the
        // Button (there is no ListBoxItem to paint), which is why the inset is passed in rather
        // than assumed to be a presenter.
        foreach (var container in RecentItemsControl.GetRealizedContainers())
        {
            var button = container.GetVisualDescendants().OfType<Button>().FirstOrDefault();
            PaintTile(container, button);
        }
    }

    /// <summary>
    /// Write the current tile geometry onto one realized container, and inset
    /// <paramref name="halo"/> so the highlight hugs the tile instead of the cell.
    /// </summary>
    private void PaintTile(Control container, Control? halo)
    {
        if (halo != null) halo.Margin = lastSelectionInset;

        // The tile gets the SAME height for every app: icon + gap + the reserved label box.
        // Without that, a one-line name produced a shorter tile, the container centred it, and
        // its icon sat a few pixels lower than the two-line name next to it.
        var tile = FindNamed<StackPanel>(container, "TileRoot");
        if (tile != null)
        {
            tile.Width = lastCellWidth;
            if (lastLabelHeight > 0) tile.Height = lastIconSize + LauncherGridMetrics.LabelSpacing + lastLabelHeight;
            else tile.ClearValue(HeightProperty);
        }

        var icon = FindNamed<Avalonia.Controls.Grid>(container, "TileIcon");
        if (icon != null)
        {
            icon.Width = lastIconSize;
            icon.Height = lastIconSize;
        }

        var label = FindNamed<TextBlock>(container, "TileLabel");
        if (label != null)
        {
            label.MaxWidth = lastLabelWidth;
            // MaxLines is an int with no resource binding, so the per-tile line budget is
            // written here — it is what lets a long name wrap to the user's 应用名称行数.
            if (lastNameLines > 0) label.MaxLines = lastNameLines;
            if (lastLabelHeight > 0) label.Height = lastLabelHeight;
            else label.ClearValue(HeightProperty);
        }
    }

    private static T? FindNamed<T>(Control root, string name) where T : Control
        => root.GetVisualDescendants().OfType<T>().FirstOrDefault(control => control.Name == name);

    /// <summary>Center horizontally on the monitor under the cursor, a little above the middle.</summary>
    private void PlaceOnActiveScreen()
    {
        GetCursorPos(out var cursor);
        var screen = Screens.ScreenFromPoint(new PixelPoint(cursor.X, cursor.Y)) ?? Screens.Primary;
        if (screen == null)
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            return;
        }

        var scaling = screen.Scaling <= 0 ? 1.0 : screen.Scaling;
        var centerX = screen.Bounds.X + screen.Bounds.Width / 2.0;
        var top = screen.Bounds.Y + screen.Bounds.Height * 0.18;
        var workBottom = screen.WorkingArea.Y + screen.WorkingArea.Height;
        if (top + Height * scaling > workBottom - 10)
        {
            top = Math.Max(screen.WorkingArea.Y + 10, workBottom - Height * scaling - 10);
        }

        // The window is SurfaceTopInset taller than the card and the card sits that far down inside
        // it, so the window starts that much higher — the card lands exactly where it always did,
        // and the extra strip is the headroom above it.
        Position = new PixelPoint(
            (int)Math.Round(centerX - Width * scaling / 2.0),
            (int)Math.Round(top - SurfaceTopInset * scaling));
    }

}
