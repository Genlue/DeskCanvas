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

/// <summary>
/// The 聚焦搜索 overlay: a centered card that drops down over whatever the user is doing, shows
/// the shortcut folder as a Launchpad-style grid, and filters it as the user types.
/// <para>
/// <b>Why a host window and not a widget:</b> it must exist with zero widgets on the desktop,
/// must sit above any foreground app, and must not participate in the grid / bottom-band z-order.
/// See <c>docs/聚焦搜索可行性研究.md</c> §4.
/// </para>
/// <para>
/// <b>Three materials, one rule:</b> every visual decision comes from
/// <see cref="PanelAppearanceResolver"/> — the same resolver the secondary panels use. 毛玻璃 uses
/// the native acrylic backdrop under a translucent fill, 液态玻璃 hands the card to
/// <see cref="Controls.LiquidGlassSurface"/>, 全彩 paints an opaque card. Nothing here branches on
/// the material name.
/// </para>
/// <para>
/// <b>Focus zones:</b> the keyboard walks Search → (Recents →) List with the arrow keys and
/// Search → Categories → List → Preview with Tab; the zone is tracked here because the list
/// containers and the chips are focus targets the view model must not know about.
/// </para>
/// </summary>
public partial class SpotlightWindow : Window
{
    private const int WmActivate = 0x0006;
    private const int WaInactive = 0;
    private const int WaActive = 1;

    /// <summary>
    /// How long after a show an activation message is treated as "still settling". Windows tells a
    /// window that shows without taking the foreground WA_INACTIVE immediately, and releasing the
    /// summon's Alt can bounce focus back to the shell; a real click elsewhere cannot land this fast.
    /// </summary>
    private const int SummonFocusGraceMs = 500;

    /// <summary>
    /// How many times one summon may take the foreground back after a deactivation that was not
    /// the user leaving (see <see cref="ReclaimForeground"/>). Three covers the real cases — a
    /// widget being rebuilt, the shell answering the Alt release — and stops a window that keeps
    /// stealing focus from turning the handler into a loop.
    /// </summary>
    private const int MaxReclaimsPerSummon = 3;

    /// <summary>Minimum gap between two reclaims, so a burst of deactivations is one reaction.</summary>
    private const int ReclaimIntervalMs = 300;

    /// <summary>
    /// How long after a deactivation the foreground owner is read. The OS publishes the new
    /// foreground only once the activation handshake finishes, which is after this window's
    /// WM_ACTIVATE(WA_INACTIVE) has been dispatched — reading it inline reports the old owner.
    /// </summary>
    private const int DeactivationProbeMs = 90;

    /// <summary>
    /// Re-read cadence while a deactivation is still ambiguous. One read is not enough: a capture
    /// surface (Win+Shift+S 剪裁层) is created <b>after</b> the overlay was deactivated, so for the
    /// first frames the OS still names whatever was in front before — an ordinary app, which used
    /// to be read as "the user left".
    /// </summary>
    private const int DeactivationProbeStepMs = 75;

    /// <summary>
    /// Total budget for deciding a deactivation. Long enough for the slowest capture surface to
    /// appear and claim the keyboard, short enough that Alt-Tabbing away still closes the overlay
    /// without a noticeable lag.
    /// </summary>
    private const int DeactivationWatchMs = 540;

    /// <summary>Poll cadence while waiting for a capture surface to hand the keyboard back.</summary>
    private const int CaptureReturnPollMs = 140;

    /// <summary>
    /// How long to keep waiting for a capture to finish. A capture that stays open longer than this
    /// (the user left the 截图工具 up) is not going to hand the keyboard back on its own.
    /// </summary>
    private const int CaptureReturnWatchMs = 30_000;

    /// <summary>Preview column width (DIP) the settings' card width is extended by.</summary>
    private const double PreviewPaneWidth = 280;

    /// <summary>
    /// Total window width cap when the preview pane is shown. At this cap the card cannot grow by
    /// the full <see cref="PreviewPaneWidth"/>, so the pane only gets the room that is left over
    /// (<see cref="PaneWidthFor"/>) — the reveal and the settled column have to agree on that
    /// number, or the divider jumps when the flight lands.
    /// </summary>
    private const double MaxTotalWidth = 1080;

    /// <summary>Below this total width the preview pane degrades away (窄窗退化).</summary>
    private const double MinPreviewTotalWidth = 980;

    /// <summary>
    /// Diameter of one 分类圆钮 (DIP). The bar is <see cref="SearchBarHeight"/> (68) tall, so 64 is
    /// the size that makes a circle read as a sibling of the bar — the same mass, 2 DIP of air
    /// above and below — exactly as the macOS 26 reference draws the four buttons beside the field.
    /// </summary>
    private const double CategoryOrbDiameter = 64;

    /// <summary>Gutter between two circles.</summary>
    private const double CategoryOrbGap = 8;

    /// <summary>
    /// Air on the far side of the cluster — the room the hover lift needs.
    /// <para>
    /// A circle grows 4% when the pointer is over it (2 DIP of a 64 DIP disc, 1 on each side), and
    /// the rightmost one had nowhere to grow: the window ends at its edge, so the lift was clipped
    /// flat on the right. This strip is paid for out of the same budget as the lead gap, so the
    /// row still ends exactly where the bar used to.
    /// </para>
    /// </summary>
    private const double CategoryOrbTrailGap = 3;

    /// <summary>
    /// Air between the bar's right edge and the first circle. It is the only thing separating the
    /// two shapes, so it has to be visible: without it the row of circles reads as a fringe glued
    /// to the card instead of as four buttons standing next to it.
    /// </summary>
    private const double CategoryOrbLeadGap = 8;

    /// <summary>
    /// The room the four circles take <b>out of the bar</b> at full size: lead gap + four diameters
    /// + three gutters + the trailing air = 291 DIP.
    /// <para>
    /// The bar gives that room up (<see cref="TargetCardWidth"/>) so that <c>bar + circles</c> is
    /// exactly the width the bar had on its own. The window therefore keeps its width for the whole
    /// gesture and the card is the thing that travels — the previous implementation did the
    /// opposite (the card grew by the cluster, the window grew with it) and that extra strip of
    /// window is exactly what the user reported as "多出一截".
    /// </para>
    /// </summary>
    private const double CategoryOrbClusterWidth =
        CategoryOrbLeadGap + 4 * CategoryOrbDiameter + 3 * CategoryOrbGap + CategoryOrbTrailGap;

    /// <summary>
    /// The bar never gives up so much room that it stops being a search field: on a narrow launcher
    /// (设置 allows 480) the circles shrink instead of eating the field — see
    /// <see cref="OrbClusterFor"/>. The 480 minimum always leaves room for four readable circles.
    /// </summary>
    private const double MinBarCardWidth = 320;

    /// <summary>Below this a circle can no longer hold its 18 DIP mark; the gesture is a no-op.</summary>
    private const double MinOrbDiameter = 28;

    /// <summary>
    /// Floor for the preview hero image (DIP). It is the height the slot keeps while a file has no
    /// thumbnail yet (the icon state) and for an image that is wider than it is tall — the pane's
    /// 240 DIP width would otherwise give a panorama a 40 DIP letterbox strip.
    /// </summary>
    private const double PreviewMediaBaseHeight = 150;

    /// <summary>
    /// Room kept free below a hero that has grown to its ceiling. A hero sized to fill the pane
    /// <b>exactly</b> makes the vertical scrollbar appear; the scrollbar narrows the pane, which
    /// re-wraps the text under the hero, which lowers the ceiling, which hides the scrollbar again
    /// — a layout loop. A few DIP of slack is what makes "just filled the card" a stable state.
    /// </summary>
    private const double PreviewMediaCapSlack = 4;

    /// <summary>
    /// Height of the card while it is a bare search bar (搜索栏式唤出, empty query): <b>exactly one
    /// row</b> — the field's 14 + 34 + 10 margins plus the card's 10 DIP bottom air. Nothing else is
    /// drawn there (no hint line): the gesture already said "type", and a second line turned the
    /// strip into a small card. It grows to the configured height as results arrive.
    /// </summary>
    private const double SearchBarHeight = 68;

    /// <summary>
    /// Headroom above the card, in DIP. The summon / dismiss flight lifts the whole surface by
    /// <see cref="SummonRiseFrom"/> (7 DIP) and shrinks it around its centre, so with the window
    /// exactly as tall as the card the top of the bar was cut off by its own client area — the
    /// reported "搜索栏收起动画的上方被截断". The window is that much taller than the card and the
    /// card sits that far down inside it, so the rise has somewhere to travel.
    /// </summary>
    private const double SurfaceTopInset = 8;

    /// <summary>Crisp macOS 26/27 Spotlight summon fade duration (130 ms).</summary>
    private const int SummonFadeMs = 130;

    /// <summary>Crisp macOS 26/27 Spotlight summon micro-scale + rise duration (210 ms).</summary>
    private const int SummonScaleMs = 210;

    /// <summary>Tight starting scale so the bar snaps open effortlessly without floaty lag.</summary>
    private const double SummonScaleFrom = 0.965;

    /// <summary>Subtle drop-in offset above the resting position (-6 DIP).</summary>
    private const double SummonRiseFrom = -6.0;

    /// <summary>Bar → card height morph duration (220 ms).</summary>
    private const int CardMorphMs = 220;

    /// <summary>Padding over the morph duration so the settle pass never races the last frame.</summary>
    private const int CardMorphSettlePadMs = 24;

    /// <summary>Snappy dismiss fade + reverse morph duration (140 ms).</summary>
    private const int DismissAnimationMs = 140;

    private readonly SpotlightViewModel viewModel;
    private readonly IAppSettingsProvider settings;

    private int selectedIndex;
    private bool applyingLayout;

    /// <summary>
    /// The live tile panel. Kept so its <c>ItemWidth</c>/<c>ItemHeight</c> can follow the grid's real
    /// content width: computing the tile size from the settings' card width instead leaves a dead
    /// strip on the right whenever the control ends up wider or narrower than that number (the
    /// reported "5 icons on the left").
    /// </summary>
    private WrapPanel? gridPanel;

    /// <summary>
    /// The 最近使用 row's panel. Same pitch as the grid's (<see cref="gridPanel"/>): one row of the
    /// same cells, so a recent icon sits exactly as wide as the same icon in the grid below.
    /// </summary>
    private WrapPanel? recentPanel;

    /// <summary>
    /// The list's own scroller. Its <see cref="ScrollViewer.Viewport"/> is the only width that is
    /// actually available to the tiles — <c>GridList.Bounds.Width</c> still contains the vertical
    /// scrollbar, so dividing by it produced N tiles that did not fit and left the last column
    /// empty (the reported "right column can never be filled").
    /// </summary>
    private ScrollViewer? gridScroll;

    /// <summary>Last applied metrics, so a layout notification cannot re-enter layout forever.</summary>
    private double lastCellWidth = -1;
    private double lastIconSize = -1;
    private double lastRowHeight = -1;
    private Thickness lastSelectionInset = default;
    private double lastLabelWidth = -1;
    private double lastLabelHeight = -1;

    /// <summary>
    /// The content width the current metrics were <b>measured</b> from (<see cref="UpdateGridMetrics"/>),
    /// or -1 before the first measurement. <see cref="SeedGridGeometry"/> re-derives from it when its
    /// own estimate describes the same content column: the estimate cannot see the list's vertical
    /// scrollbar, so it is up to a scrollbar too wide, and re-seeding with it would widen every cell
    /// of a strip that already fits — enough to wrap it into a second row.
    /// </summary>
    private double lastMeasuredWidth = -1;

    /// <summary>
    /// True while a width flight owns the card (the preview column unfolding, the 分类圆钮 splitting
    /// out or retracting).
    /// <para>
    /// It gates <see cref="UpdateGridMetrics"/> for one reason: mid-flight the viewport describes the
    /// card as it was a frame ago, not the card the strip and the grid are being arranged in. Deriving
    /// a cell from it hands the 最近使用 strip a cell that belongs to the wider card, its seven tiles
    /// stop fitting one row, they wrap into a second — and the measurement that lands at the end of
    /// the flight shrinks the cell again, so the whole grid below drops a row and then teleports back
    /// up. Seeding for the target width cannot survive that: the per-frame pass overwrites the seed.
    /// While this is set the seed IS the answer; the real measurement runs once after the settle.
    /// </para>
    /// </summary>
    private bool widthFlightRunning;

    /// <summary>
    /// How many lines a tile name may use (the 应用名称行数 setting). Kept here because
    /// <c>TextBlock.MaxLines</c> is an integer and cannot come from a DynamicResource, so every
    /// realized tile gets it written by <see cref="ApplyTileGeometry"/>.
    /// </summary>
    private int lastNameLines = -1;

    /// <summary>
    /// The launcher's own screen-sampling heartbeat. The overlay samples the live screen rather than
    /// the wallpaper, and the desktop behind it can change while the card is open (a video, a
    /// window being dragged, an animating page) — sampling only once at summon froze the glass on
    /// the frame that happened to be behind it at that moment, which reads as "it only ever shows
    /// the settings page I opened it from".
    /// </summary>
    private readonly DispatcherTimer screenSampleTimer = new();

    /// <summary>One capture in flight at a time; a slow BitBlt must not stack ticks.</summary>
    private bool screenSampleBusy;

    /// <summary>Whether the current material wants live screen frames (液态玻璃 + 实时采样).</summary>
    private bool screenSampling;

    /// <summary>Bounds subscription; released on close so the window is not rooted by it.</summary>
    private IDisposable? boundsSubscription;

    private SpotlightFocusZone focusZone = SpotlightFocusZone.Search;
    private int recentIndex;
    private readonly List<Button> categoryChips = [];

    /// <summary>
    /// The app-grid bar's chips, index-aligned with <see cref="SpotlightViewModel.AppCategories"/>
    /// (0 = 全部). Kept apart from <see cref="categoryChips"/>: that one is the search filter bar,
    /// this one is the launchpad's clusters, and the two are never on screen together.
    /// </summary>
    private readonly List<Button> appCategoryChips = [];

    /// <summary>The view model subscriptions made in the constructor, detached on close.</summary>
    private readonly System.Collections.Specialized.NotifyCollectionChangedEventHandler recentItemsChanged;
    private readonly System.Collections.Specialized.NotifyCollectionChangedEventHandler resultsChanged;

    /// <summary>
    /// Category index → its parsed lock gesture, rebuilt from settings. Parsing happens once per
    /// settings change instead of on every key press; an unparseable entry is simply absent, so a
    /// hand-edited settings file can never make a keystroke throw.
    /// </summary>
    private Dictionary<int, GlobalHotkeyGesture> categoryGestures = [];
    private bool previewEnabled;
    private bool previewShown;

    /// <summary>
    /// Whether the four 分类圆钮 are out, i.e. Alt is down on the bare search bar. It is a
    /// <b>width input</b> as much as a visual state: <see cref="TargetCardWidth"/> subtracts the
    /// cluster's room while it is true, which is what pays for the circles without widening the
    /// overlay.
    /// </summary>
    private bool categoryOrbsShown;

    /// <summary>The four circles, index-aligned with <see cref="CategoryOrbDefs"/> (Alt+1..4).</summary>
    private readonly List<Button> categoryOrbs = [];

    /// <summary>
    /// True between an Alt release and the moment the card lands. The cluster no longer asks for
    /// room (<see cref="categoryOrbsShown"/> is false, so the width target gives it back), but the
    /// window keeps the room the card is still growing back into — that is what stops the bar from
    /// being clipped by a window that narrowed before the card widened.
    /// </summary>
    private bool categoryOrbsRetracting;

    /// <summary>
    /// The diameter the circles wear for the current gesture. It follows the bar's width
    /// (<see cref="OrbClusterFor"/>): at 64 DIP they are the bar's own mass, and on a narrow
    /// launcher they shrink so the bar never has to give up more than it can spare.
    /// </summary>
    private double orbDiameter = CategoryOrbDiameter;

    /// <summary>
    /// The room the window currently holds to the right of the card for the circles, in DIP —
    /// <b>not</b> part of the card. Zero while they are away, so <c>window == card</c> at rest;
    /// during the gesture the window is <c>card + orbRoom</c>, which is the width the bar had
    /// before Alt was pressed.
    /// </summary>
    private double orbRoom;

    /// <summary>The material the circles' glass layers wear, cached for the late template.</summary>
    private Theme? orbGlassMaterial;

    /// <summary>Whether those layers sample the live screen (the card's own mode).</summary>
    private bool orbGlassSampleScreen;

    /// <summary>Whether the circles are on the glass material at all.</summary>
    private bool orbGlassVisible;

    /// <summary>
    /// Bumped on every reveal / retract. The circles settle on a 30 ms stagger, and a queued step
    /// from a flight that is already over must not restart a circle's stretch (Alt tapped twice
    /// quickly).
    /// </summary>
    private int orbFlight;

    /// <summary>
    /// Width the results column owns: the settings' card width, capped by
    /// <see cref="MaxTotalWidth"/>. The card is <c>resultsColumn + pane</c> (the 分类圆钮 are not
    /// part of it — they live in the window beside it), so this is also
    /// <see cref="morphBaseWidth"/>, the number the pane's reveal measures against.
    /// </summary>
    private double resultsColumnWidth;

    /// <summary>
    /// How this summon started. 应用列表式 opens on the grid; 搜索栏式 opens as a bare search field
    /// (no grid, no recents) that grows into the results the moment something is typed. The two are
    /// separate hotkeys (see <c>LauncherSettings.SearchHotkey</c>), and the mode survives until the
    /// next summon — it is a property of the gesture, not of the query.
    /// </summary>
    private SpotlightSummonMode summonMode = SpotlightSummonMode.AppList;

    /// <summary>
    /// The surface <see cref="UpdateMode"/> last resolved. Every later question about "what is on
    /// screen" reads this instead of re-deriving it from a visibility flag (which is one layout
    /// pass behind) — that second derivation is what let the keyboard and the view disagree.
    /// </summary>
    private SpotlightSurface currentSurface = SpotlightSurface.Bar;

    private bool transitionsDisabled;

    /// <summary>
    /// Set by <c>Closed</c>. A TextBox raises <c>TextChanged</c> through a posted dispatcher
    /// operation, so a field written in the same tick the window is torn down can still call
    /// <see cref="OnQueryChanged"/> after the platform implementation is gone — and that path ends
    /// in <c>Screens.ScreenFromWindow</c>, which throws on a disposed window. The same rule the
    /// constructor applies to the view model's collections, applied to the field.
    /// </summary>
    private bool closed;

    /// <summary>
    /// Set while <see cref="ApplyThemeVariant"/> writes the window's variant, so the resulting
    /// <c>ActualThemeVariantChanged</c> does not re-enter <see cref="ApplyAppearance"/>.
    /// </summary>
    private bool applyingVariant;

    /// <summary>
    /// The platform settings this window listens to while 跟随系统 is in play. The window's own
    /// variant is pinned to the launcher's mode, so an OS flip never reaches
    /// <c>ActualThemeVariantChanged</c> — this is the only signal that Windows changed.
    /// </summary>
    private IPlatformSettings? platformSettings;

    private CancellationTokenSource? summonAnimationCts;

    // ---- card-height morph (动效交接 §5): the shared easing pair, the in-flight flags and the
    // settle timer that re-arms the resting geometry once the flight lands. ----
    private static readonly SpringEasing CardMorphEasing = SpringMotion.CreateEasing(SpringMotion.Bounce);
    private static readonly SpringEasing CardFadeEasing = SpringMotion.CreateEasing(SpringMotion.Smooth);

    /// <summary>True while the card's own height morph is in flight (液态玻璃 / 全彩).</summary>
    private bool cardMorphRunning;

    /// <summary>True while the window-height morph is in flight (亚克力 — the window IS the shape).</summary>
    private bool windowMorphRunning;

    /// <summary>The size the running morph is heading for; the settle pass lands on it.</summary>
    private double morphTargetHeight;

    /// <summary>Width counterpart of <see cref="morphTargetHeight"/> (the preview column unfolds into it).</summary>
    private double morphTargetWidth;

    /// <summary>
    /// The card's width without the preview column, i.e. the width the results list owns. The pane's
    /// revealed width is <c>cardWidth - morphBaseWidth</c>, so the results column never reflows as
    /// the pane opens — it is the card that grows, not the list that shrinks.
    /// </summary>
    private double morphBaseWidth;

    /// <summary>Screen-space centre the window is re-centred on during a 亚克力 width morph.</summary>
    private double morphCentreX = double.MinValue / 2;

    /// <summary>True once the revealed preview content has started its fade/rise.</summary>
    private bool previewRevealStarted;

    /// <summary>The rise transform the revealed preview content travels on (null before first use).</summary>
    private TranslateTransform? previewRevealRise;

    /// <summary>The configured card radius cached at morph start (never re-read per frame).</summary>
    private double morphConfigRadius;

    /// <summary>The settle timer that follows a morph and re-arms the resting card geometry.</summary>
    private DispatcherTimer? morphSettleTimer;

    /// <summary>
    /// True while 亚克力 temporarily degraded to an opaque card for a window-height morph: the
    /// OS blur is a property of the HWND, so while the window itself is mid-resize the card must
    /// paint itself instead of relying on the backdrop (动效交接 §5.3 — “卡片长出来之后玻璃才凝住”).
    /// </summary>
    private bool acrylicMorphDegraded;

    /// <summary>Whether this summon ever owned the foreground (see <see cref="OnWindowMessage"/>).</summary>
    private bool activatedSinceSummon;

    /// <summary>When the current summon showed; bounds the activation grace window.</summary>
    private long summonedAt;

    /// <summary>How many times this summon has taken the foreground back (see ReclaimForeground).</summary>
    private int reclaimsSinceSummon;

    /// <summary>When the last reclaim happened; throttles two reactions into one.</summary>
    private long lastReclaimAt;

    /// <summary>Id of the pending deactivation probe; a newer one supersedes the older.</summary>
    private long deactivationProbe;

    /// <summary>
    /// Id of the pending "wait for the capture to finish" watch; a newer one supersedes the older,
    /// and a dismiss/summon cancels it.
    /// </summary>
    private long captureWatch;

    private enum SpotlightFocusZone
    {
        Search,
        Categories,
        Recents,
        List,
        Preview,
    }

    /// <summary>
    /// One circle's job: the category it opens, the mark it wears and the label its tooltip shows.
    /// Built from the settings (<see cref="LauncherSettings.EffectiveOrbCategories"/>), never a
    /// constant table: which four categories sit beside the field is the user's choice
    /// (设置 › 分类圆钮), and only the <b>order</b> is fixed — it is the Alt+1..4 contract.
    /// </summary>
    private readonly record struct OrbDefinition(
        string Key, SpotlightCategoryKind Kind, SpotlightGlyphKind Glyph, string Label);

    /// <summary>
    /// The four circles in Alt+1..4 order. Rebuilt from the settings, so a category the user points
    /// a circle at takes effect on the next reveal without recreating the overlay.
    /// </summary>
    private OrbDefinition[] orbDefs = [];

    public SpotlightWindow(SpotlightViewModel viewModel, IAppSettingsProvider settings)
    {
        InitializeComponent();

        this.viewModel = viewModel;
        this.settings = settings;

        DataContext = viewModel;

        // The lists are fed from the view model's collections directly (not through bindings):
        // the window owns the grid/list swap, and the view model stays binding-agnostic.
        // The handlers are named so Closed can detach them: the view model outlives this window
        // (it is the service's, not the window's), and a closed window still reacting to a result
        // change means UpdateMode → ScreenFromWindow on a disposed platform implementation.
        GridList.ItemsSource = viewModel.GridItems;
        ResultList.ItemsSource = viewModel.Results;
        RecentItemsControl.ItemsSource = viewModel.RecentItems;

        recentItemsChanged = (_, _) => UpdateEmptyRows();
        resultsChanged = (_, e) =>
        {
            // A wholesale rebuild (Clear, i.e. Reset) means the rows the highlight bar is
            // sitting on are about to be replaced: drop the carried position so the new list
            // gets a fresh snap instead of a glide sweeping across unrelated rows (or worse,
            // a glide that dies mid-flight and leaves the bar stranded).
            if (e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Reset)
                ResetResultHighlight();
            if (viewModel.IsFiltering) UpdateMode();
        };
        viewModel.RecentItems.CollectionChanged += recentItemsChanged;
        viewModel.Results.CollectionChanged += resultsChanged;
        BuildCategoryChips();
        BuildAppCategoryChips();
        BuildCategoryOrbs();

        WindowRoles.Register(this, WindowRole.Spotlight);

        // Live screen sampling: the interval is the user's 采样间隔, so it is re-read on every
        // settings change (UpdateScreenSampleTimer) rather than fixed here.
        screenSampleTimer.Tick += OnScreenSampleTick;

        // Focus loss is the primary dismissal path (click the desktop, switch apps). The hook
        // must run before Avalonia handles the message so a hidden window never keeps focus.
        Win32Properties.AddWndProcHookCallback(this, OnWindowMessage);

        // The TextBox swallows the arrow keys for caret movement, so navigation keys are picked
        // up on the tunneling route before it can mark them handled. Everything the field needs
        // (typing, caret Left/Right, Backspace) is left untouched.
        QueryBox.AddHandler(KeyDownEvent, OnQueryBoxTunnelKeyDown, RoutingStrategies.Tunnel);
        // The Alt <b>release</b> is the retract gesture, and a TextBox may consume a KeyUp of its
        // own; the same tunneling seam that carries the key-down contract carries the release too,
        // so the circles can never outlive the modifier that called them.
        QueryBox.AddHandler(KeyUpEvent, OnQueryBoxTunnelKeyUp, RoutingStrategies.Tunnel);
        QueryBox.GotFocus += (_, _) => focusZone = SpotlightFocusZone.Search;

        QueryBox.TextChanged += OnQueryChanged;
        GridList.SelectionChanged += (_, _) => SyncSelectionFrom(GridList);

        // Bounds (not SizeChanged): the grid's width can change without its size event firing, e.g.
        // when the window is re-arranged at a different width by the host. Every change recomputes
        // the tile width, which is what keeps N tiles exactly filling the row.
        boundsSubscription = GridList.GetObservable(BoundsProperty).Subscribe(_ => UpdateGridMetrics());
        // The height morph drives three things per frame — the capsule radius, the glass's covered
        // rect and (亚克力) the card that follows the animating window — off the two properties
        // that actually animate, so everything stays in phase with the visible transition.
        Card.PropertyChanged += OnCardSizeAnimated;
        PropertyChanged += OnWindowSizeAnimated;
        // 毛玻璃 clips the HWND to the card's rounded rectangle (ApplyWindowRegion). That region
        // is measured from ClientSize, so a width change — the preview column growing the card by
        // 280 DIP is the one that matters — must re-cut it or the new column stays outside the
        // window and never appears. Resized fires after the layout pass, i.e. with the new size.
        Resized += (_, _) =>
        {
            RefreshWindowRegion();
            // Same reason for the glass: its draw rect is state the surface holds, and a resize is
            // the one event that says that state is stale. Covers every width path that does not
            // go through ApplyCardGeometry (a DPI change, the host re-arranging the window).
            SyncGlassShape();
        };
        // A container realized after the last metrics pass (a scroll, a reload) still has to be
        // painted with the current tile geometry — templates alone only resolve it at creation.
        GridList.ContainerPrepared += (_, _) => ApplyTileGeometry();
        // Same rule for the recents strip: it usually appears *after* the last metrics pass (the
        // first launch is what fills it), so its buttons would otherwise keep the template defaults
        // and lose the halo inset the grid's tiles have.
        RecentItemsControl.ContainerPrepared += (_, _) => ApplyTileGeometry();
        // LayoutUpdated is the safety net for the two widths that are only known after a layout
        // pass (the scroll viewport, and a scrollbar appearing). The metric guard makes it a no-op
        // when nothing moved, so this stays cheap on scroll.
        GridList.LayoutUpdated += OnGridLayoutUpdated;
        // The preview hero follows its image's aspect, so its ceiling has to be recomputed on every
        // pane layout: both inputs (the pane's own height, the height of everything under the hero)
        // are only current after a pass. Same guard — a value that did not move sets nothing.
        PreviewScroll.LayoutUpdated += OnPreviewLayoutUpdated;
        Closed += (_, _) =>
        {
            closed = true;
            boundsSubscription?.Dispose();
            Card.PropertyChanged -= OnCardSizeAnimated;
            PropertyChanged -= OnWindowSizeAnimated;
            morphSettleTimer?.Stop();
            morphSettleTimer = null;
            cardMorphRunning = false;
            windowMorphRunning = false;
            highlightDriving = false;
            ResultList.LayoutUpdated -= OnResultListLayoutUpdated;
            GridList.LayoutUpdated -= OnGridLayoutUpdated;
            PreviewScroll.LayoutUpdated -= OnPreviewLayoutUpdated;
            summonAnimationCts?.Cancel();
            summonAnimationCts?.Dispose();
            summonAnimationCts = null;
            screenSampleTimer.Stop();
            if (platformSettings != null)
            {
                platformSettings.ColorValuesChanged -= OnPlatformColorValuesChanged;
                platformSettings = null;
            }

            // The view model belongs to the service and keeps running after this window closes.
            // Everything the constructor subscribed has to come back off, or a later keystroke
            // reaches a window whose platform implementation is gone (UpdateMode → ScreenFromWindow).
            viewModel.RecentItems.CollectionChanged -= recentItemsChanged;
            viewModel.Results.CollectionChanged -= resultsChanged;
            viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            settings.DataChanged -= OnSettingsChanged;
        };
        ResultList.SelectionChanged += (_, _) => SyncSelectionFrom(ResultList);
        // The highlight bar has to follow the SELECTED ROW, not just the selection index: a
        // scroll or a late-realized container moves the row under a constant index. Both events
        // are cheap to satisfy — the schedule call is idempotent and no-ops at rest.
        ResultList.LayoutUpdated += OnResultListLayoutUpdated;
        ResultList.ContainerPrepared += (_, _) => ScheduleResultHighlightUpdate();
        // 应用网格: ONE click opens the app (Launchpad's semantics, and what a grid of icons
        // promises). The search results keep the double-click: that list is a selection surface
        // first — a single click there is how you preview a row — while a tile has no such job.
        // handledEventsToo: a ListBoxItem may consume the gesture for its own selection, and the
        // tile's own click must still reach the window.
        GridList.AddHandler(InputElement.TappedEvent, OnGridTileTapped, RoutingStrategies.Bubble, handledEventsToo: true);
        ResultList.DoubleTapped += (_, _) => _ = ActivateSelectedAsync();
        // Right-click a tile: file it into one of the app categories (the only editor for them —
        // the overlay deliberately avoids modal dialogs, which would deactivate and dismiss it).
        GridList.AddHandler(ContextRequestedEvent, OnGridContextRequested, RoutingStrategies.Tunnel);
        OpenFolderButton.Click += (_, _) => LauncherCatalog.OpenFolder(viewModel.Folder);

        viewModel.PropertyChanged += OnViewModelPropertyChanged;

        settings.DataChanged += OnSettingsChanged;
        // The app's variant changed (system flip, 失焦自动切换, a settings save): re-resolve. A
        // variant this window pinned itself is skipped — ApplyAppearance is already running.
        ActualThemeVariantChanged += (_, _) =>
        {
            if (!applyingVariant) ApplyAppearance();
        };
        if (Application.Current?.PlatformSettings is { } platform)
        {
            platformSettings = platform;
            platform.ColorValuesChanged += OnPlatformColorValuesChanged;
        }

        Opened += (_, _) =>
        {
            // First moment the native handle exists — this is where Alt-Tab membership can be
            // dropped (a launcher must not occupy an Alt-Tab slot).
            InteropService.RemoveWindowFromAltTab(this);
            var handle = TryGetPlatformHandle()?.Handle;
            if (handle.HasValue && handle.Value != IntPtr.Zero)
            {
                transitionsDisabled = true;
                InteropService.DisableWindowTransitions(handle.Value);
            }

            // Re-apply appearance now that native handle exists so native window region and sampler can be bound
            ApplyAppearance();

            // The overlay is on screen from here on, so the live loop can start.
            UpdateScreenSampleTimer();
        };
    }

    /// <summary>Show the overlay (or hide it when already open). Bound to the global hotkey.</summary>
    /// <param name="mode">
    /// Which surface this gesture opens: the app grid (<see cref="SpotlightSummonMode.AppList"/>)
    /// or a bare search bar. Ignored when the overlay is already open — the same hotkey then just
    /// dismisses it.
    /// </param>
    public void Toggle(SpotlightSummonMode mode = SpotlightSummonMode.AppList)
    {
        // IsVisible alone is not enough: Avalonia's flag and the HWND's WS_VISIBLE can drift apart
        // (a hide that reached the HWND without going through Hide(), a failed first show). Toggling
        // on a stale flag is what made the overlay answer "already open" to a hotkey while nothing
        // was on screen — the second press then "closed" a window the user never saw.
        // Both must agree on "open": a disagreement is repaired by re-showing (see Summon).
        if (IsReallyVisible() && IsVisible)
        {
            // Open already. The gesture that opened it closes it (Spotlight's toggle); the other
            // gesture switches the surface instead — pressing "search" while the app grid is up
            // should hand you the search bar, not an empty desktop.
            if (summonMode == mode)
            {
                Dismiss("toggle");
                return;
            }

            Summon(mode);
            return;
        }

        Summon(mode);
    }

    /// <summary>
    /// The one place a summon's initial state is decided.
    /// <para>
    /// Every entry point — the two global hotkeys, the <c>--spotlight</c> development flag, the
    /// settings page's 预览 button, and a surface switch while the overlay is already open — ends up
    /// in <see cref="Summon"/>, and every one of them needs exactly this reset: no query, no browse,
    /// no cluster, no stale category, and a selection/focus zone that matches the surface the
    /// gesture asked for. It lives here rather than in each caller because a half-initialised
    /// overlay (a browse left over from the last summon, a category the user never picked) is
    /// invisible in code review and obvious to the user.
    /// </para>
    /// </summary>
    private void PrepareSummon(SpotlightSummonMode mode)
    {
        // Only the app grid wears the App Store artwork; 搜索栏式唤出's empty field is a search.
        SetSummonMode(mode);

        // A browse and the circle cluster belong to one summon, like the query and the cluster
        // filter: a fresh summon must never open onto a category the user did not ask for. The
        // browse is dropped BEFORE the query reset below, or that reset would re-route a browse.
        viewModel.ResetBrowse();
        ResetCategoryOrbs();

        // Reset query and view-model state FIRST, before laying out and positioning the window:
        // the window must never be shown with stale dimensions (the preview pane from a previous
        // search, full height in search-bar mode), which is what made it resize/jump on show.
        QueryBox.Text = string.Empty;
        viewModel.SetQuery(string.Empty);
        viewModel.SetCategory(0);
        // A cluster filter belongs to one summon, not to the grid: coming back to a grid that
        // silently hides most of the apps reads as "my shortcuts are gone".
        viewModel.SetAppCategory(0);
        UpdateClearButton();
        selectedIndex = mode == SpotlightSummonMode.AppList ? -1 : 0;
        recentIndex = 0;
        focusZone = SpotlightFocusZone.Search;
    }

    /// <summary>
    /// Point the overlay at one summon mode: the mode itself plus the only view-model flag that
    /// follows it (the grid's artwork). The single place both <see cref="PrepareSummon"/> and the
    /// checks seam go through, so a new mode cannot teach one caller and not the other.
    /// </summary>
    private void SetSummonMode(SpotlightSummonMode mode)
    {
        summonMode = mode;
        viewModel.SetAppGridVisible(mode == SpotlightSummonMode.AppList);
    }

    /// <summary>Open the overlay on the monitor that owns the cursor and focus the search field.</summary>
    public void Summon(SpotlightSummonMode mode = SpotlightSummonMode.AppList)
    {
        PrepareSummon(mode);

        viewModel.Reload();
        UpdateMode();

        ApplyLayout();
        PlaceOnActiveScreen();
        ApplyAppearance();

        // Refresh the live screen frame while the overlay is still hidden, so the first glass
        // prepare does not pay for a capture and cannot sample a frame that predates this summon.
        var launcher = settings.Get().EffectiveLauncher;
        if (launcher.GlassSampleScreen && ResolveLauncherTheme(launcher).Theme.UsesRenderedGlass)
        {
            ScreenSnapshotProvider.Capture();
        }

        // A fresh summon starts "not yet activated": Windows sends WA_INACTIVE to a window that
        // never got the foreground (the foreground-lock refuses SetForegroundWindow for a process
        // the user did not just click), and treating that as "the user clicked away" dismissed the
        // overlay inside its own Show(). See OnWindowMessage.
        activatedSinceSummon = false;
        summonedAt = Environment.TickCount64;
        reclaimsSinceSummon = 0;
        deactivationProbe++;   // a probe from the previous summon must not act on this one
        captureWatch++;        // nor a capture watch armed by the previous summon

        var handle = TryGetPlatformHandle()?.Handle;
        if (handle.HasValue && handle.Value != IntPtr.Zero)
        {
            transitionsDisabled = true;
            InteropService.DisableWindowTransitions(handle.Value);
        }

        // Prepare the summon's first frame before Show() so no full-opacity or un-animated frame
        // ever paints. 打开动画 off skips straight to the final state instead.
        var animateSummon = settings.Get().EffectiveLauncher.AnimateSummon;
        if (animateSummon)
        {
            PrepareSummonAnimationInitialState();
        }
        else
        {
            PrepareStaticSummonState();
        }

        var wasVisible = IsVisible;
        if (!IsVisible)
        {
            Show();
        }
        else if (!IsReallyVisible())
        {
            // Avalonia says visible, the OS says hidden (a hide that never reached the HWND, or a
            // show the platform refused). Re-show instead of activating a window nobody can see —
            // this drift is what makes the hotkey answer "already open" to an invisible overlay.
            Hide();
            Show();
        }

        Activate();
        BringToForeground();

        if (screenSampling && GlassSurface.IsVisible)
        {
            GlassSurface.RequestRender(immediate: true);
        }

        GlassDiagnostics.Event(
            $"[spotlight] summon mode={mode} wasVisible={wasVisible} avaloniaVisible={IsVisible} " +
            $"hwndVisible={IsReallyVisible()}");

        // The template applies on the first layout pass; focusing before that is a no-op.
        Dispatcher.UIThread.Post(() => QueryBox.Focus(), DispatcherPriority.Loaded);

        UpdateScreenSampleTimer();
        if (animateSummon)
        {
            Dispatcher.UIThread.Post(PlaySummonAnimation, DispatcherPriority.Render);
        }
    }

    /// <summary>
    /// Hide without tearing the window down — the next summon reuses it.
    /// <para>
    /// The hide itself is <b>deferred</b> behind the exit animation (reverse morph + fade, on the
    /// spring vocabulary): the overlay folds back toward the search bar instead of vanishing. The
    /// four call sites (hotkey, deactivation, Enter, Escape) keep their meaning — only the moment
    /// of <see cref="Hide"/> moves. A summon during the flight cancels the pending hide through
    /// <see cref="summonAnimationCts"/> (the same gate the summon animation uses), so
    /// "收起中再唤出" interrupts cleanly instead of stacking two animations.
    /// </para>
    /// </summary>
    /// <param name="reason">
    /// Why it closed. Recorded because "the overlay vanished on its own" is otherwise untraceable:
    /// the four paths (hotkey, deactivation, Enter, Escape) look identical from the outside.
    /// </param>
    public void Dismiss(string reason = "api")
    {
        if (!IsVisible && !IsReallyVisible()) return;

        summonAnimationCts?.Cancel();
        summonAnimationCts?.Dispose();
        var cts = new CancellationTokenSource();
        summonAnimationCts = cts;
        var token = cts.Token;

        var animate = settings.Get().EffectiveLauncher.AnimateSummon;
        var delayMs = 0;
        if (animate)
        {
            delayMs = DismissAnimationMs + CardMorphSettlePadMs;
            PlayDismissAnimation();
        }
        else
        {
            // 打开动画 off: the overlay disappears at once, exactly as before.
            SurfaceRoot.Transitions = null;
            ResetSurfaceRootTransform();
            SurfaceRoot.Opacity = 0;
        }

        DispatcherTimer.RunOnce(() =>
        {
            if (token.IsCancellationRequested) return;
            FinishDismiss(reason);
        }, TimeSpan.FromMilliseconds(delayMs));
    }

    /// <summary>
    /// The exit flight: the card folds back down-and-smaller while fading out on the critically
    /// damped spring, and — when the bar ever grew into the card (搜索栏式 with results) — the
    /// height morphes back toward the search bar first, so the leave reads as the summon reversed.
    /// </summary>
    private void PlayDismissAnimation()
    {
        var fadeDuration = TimeSpan.FromMilliseconds(DismissAnimationMs);

        SurfaceRoot.Transitions = new Transitions
        {
            new DoubleTransition { Property = Visual.OpacityProperty, Duration = fadeDuration, Easing = CardFadeEasing }
        };

        if (SurfaceRootRenderTransforms() is { } transforms)
        {
            var scaleDuration = TimeSpan.FromMilliseconds(SummonScaleMs);
            transforms.Rise.Transitions = null;
            transforms.Scale.Transitions = new Transitions
            {
                new DoubleTransition { Property = ScaleTransform.ScaleXProperty, Duration = scaleDuration, Easing = CardMorphEasing },
                new DoubleTransition { Property = ScaleTransform.ScaleYProperty, Duration = scaleDuration, Easing = CardMorphEasing },
            };

            transforms.Scale.ScaleX = SummonScaleFrom;
            transforms.Scale.ScaleY = SummonScaleFrom;
            transforms.Rise.Y = SummonRiseFrom;
        }

        SurfaceRoot.Opacity = 0;

        if (summonMode == SpotlightSummonMode.Search && Card.Height > SearchBarHeight + 1)
        {
            AnimateCardGeometry(SearchBarHeight);
        }
    }

    /// <summary>The real hide, plus every piece of teardown the old synchronous Dismiss did.</summary>
    private void FinishDismiss(string reason)
    {
        // Snap any still-armed morph to rest so the next summon starts from a clean geometry.
        morphSettleTimer?.Stop();
        morphSettleTimer = null;
        cardMorphRunning = false;
        windowMorphRunning = false;
        widthFlightRunning = false;
        categoryOrbsRetracting = false;
        Card.Transitions = null;
        Transitions = null;

        SurfaceRoot.Transitions = null;
        ResetSurfaceRootTransform();
        if (Card.RenderTransform is ScaleTransform cs) cs.Transitions = null;
        if (GlassSurface.RenderTransform is ScaleTransform gs) gs.Transitions = null;
        Card.Opacity = 1;
        GlassSurface.Opacity = 1;
        ResetResultHighlight();
        // The circles never survive a dismiss: the next summon opens with no locked category, and a
        // stale "shown" flag would keep the bar short by their room for a card nobody is holding
        // Alt for.
        ResetCategoryOrbs();
        Hide();
        activatedSinceSummon = false;
        deactivationProbe++;
        captureWatch++;
        screenSampleTimer.Stop();
        GlassDiagnostics.Event($"[spotlight] dismissed ({reason})");

        // Drop the full-desktop frame while the overlay is closed: the next summon captures a fresh
        // one before it shows (see <see cref="Summon"/>), so nothing is lost but an idle ~14 MiB
        // bitmap that keeps the screen of a minute ago alive. The morph degradation is released
        // here too — AFTER the hide, so the glass never samples through a torn-down capture.
        ScreenSnapshotProvider.Release();
        ExitAcrylicMorphDegradation();
    }

    /// <summary>
    /// Start/stop the launcher's own screen-sampling loop, and re-apply the user's 采样间隔.
    /// <para>
    /// The launcher is the one surface that samples the <b>live screen</b>; the shared wallpaper
    /// pacer only publishes when the wallpaper itself changes, so on a still wallpaper an open
    /// launcher would never re-render — it kept refracting whatever was behind it at summon time.
    /// This timer is that missing heartbeat, throttled again inside
    /// <see cref="ScreenSnapshotProvider.RefreshIfDue"/> so the settings' interval stays authoritative.
    /// </para>
    /// </summary>
    private void UpdateScreenSampleTimer()
    {
        var wanted = IsVisible && screenSampling && GlassSurface.IsVisible;
        if (!wanted)
        {
            screenSampleTimer.Stop();
            return;
        }

        // A 3 ms request is honoured by the provider's own clock; the dispatcher tick only has to
        // be fast enough not to be the limit, and never so fast that it starves the UI thread.
        var interval = Math.Clamp(ScreenSnapshotProvider.IntervalMs, 16, LauncherSettings.MaxGlassSampleInterval);
        screenSampleTimer.Interval = TimeSpan.FromMilliseconds(interval);
        if (!screenSampleTimer.IsEnabled) screenSampleTimer.Start();
    }

    /// <summary>
    /// One live tick: re-capture the desktop and repaint the glass only when its pixels actually
    /// changed. The capture runs on a worker — a 2560×1440 BitBlt on the UI thread would stutter
    /// the caret and the tile hover.
    /// </summary>
    private async void OnScreenSampleTick(object? sender, EventArgs e)
    {
        if (screenSampleBusy || !IsVisible || !screenSampling) return;

        screenSampleBusy = true;
        try
        {
            var changed = await Task.Run(ScreenSnapshotProvider.RefreshIfDue).ConfigureAwait(true);
            if (!changed || !IsVisible || !screenSampling) return;

            // Sampling a newer frame invalidates the prepared material, not the window's geometry —
            // RequestSampledFrame is the path that repaints without bumping the revision (which
            // would throw away an in-flight prepare on every tick).
            //
            // Every screen-sampling surface, not just the card's: the four 分类圆钮 carry their own
            // glass and would otherwise keep the frame captured before they were revealed — the
            // reported "圆钮采样的是壁纸" (their rectangle was outside that frame's patch).
            Controls.LiquidGlassSurface.RefreshScreenSamplingSurfaces();
        }
        catch
        {
            // A refused capture is already traced by the provider; the loop keeps ticking.
        }
        finally
        {
            screenSampleBusy = false;
        }
    }

    /// <summary>
    /// Checks-only seam: resolve and apply the material without opening the window, so a visual
    /// check can render all three surfaces headlessly. Production code opens through
    /// <see cref="Summon"/>, which calls this on <c>Opened</c>.
    /// </summary>
    public void ApplyAppearanceForChecks()
    {
        ApplyLayout();
        ApplyAppearance();
        UpdateMode();
    }

    /// <summary>
    /// Checks-only seam: apply a summon mode without opening the window. Production reaches the
    /// same state through <see cref="Toggle"/>, which needs a real Show this harness cannot do.
    /// </summary>
    public void ApplySummonModeForChecks(SpotlightSummonMode mode)
    {
        SetSummonMode(mode);
        UpdateMode();
    }

    /// <summary>Checks-only seam: the named card part, for pixel / property assertions.</summary>
    public Border CardForChecks => Card;

    /// <summary>
    /// Checks-only seam: pre-select a result row <b>before</b> the first layout pass. A detached
    /// window only lays its list out once, so a row picked after that pass is selected in the view
    /// model but never realised in the list — the screenshot would show an empty list beside a
    /// filled pane.
    /// </summary>
    public void PreSelectResultForChecks(int index)
    {
        // Only the row index: moving the focus zone would make the next focus pass "repair" an
        // unrealised list (SelectedIndex still -1 before layout) by selecting row 0 instead.
        selectedIndex = index;
    }

    /// <summary>
    /// Checks-only seam: type into the field the way a keystroke does. A headless TextBox does not
    /// raise <c>TextChanged</c>, so the view model is told directly — but the box and the mode pass
    /// are updated too, otherwise a screenshot shows an empty field over the results it is meant
    /// to explain.
    /// </summary>
    public void SetQueryForChecks(string? text)
    {
        var value = text ?? string.Empty;
        QueryBox.Text = value;
        UpdateClearButton();

        // The view model may already hold this query (a shot prepared its state before the window
        // existed). Re-running it would clear the results — and the selection — for no reason.
        if (!string.Equals(viewModel.Query, value, StringComparison.Ordinal)) viewModel.SetQuery(value);

        if (value.Length == 0) selectedIndex = -1;
        UpdateMode();
    }

    /// <summary>
    /// Checks-only seam: push one key through the real keyboard contract (the same path the WndProc
    /// and the field's tunnel handler take), so arrow keys can be asserted without an input device.
    /// The window is never shown in the checks harness, so this skips the "on screen" gate the same
    /// way a shown window would have already passed it.
    /// </summary>
    /// <returns>Whether the contract claimed the key.</returns>
    public bool HandleKeyForChecks(Key key, KeyModifiers modifiers = KeyModifiers.None)
    {
        var args = new KeyEventArgs
        {
            RoutedEvent = InputElement.KeyDownEvent,
            Key = key,
            KeyModifiers = modifiers,
        };

        HandleKeyCore(args);
        return args.Handled;
    }

    /// <summary>Checks-only seam: the liquid-glass layer, for visibility assertions.</summary>
    public Control GlassSurfaceForChecks => GlassSurface;

    /// <summary>Checks-only seam: run the Alt reveal (width flight + staggered circles) without a keyboard.</summary>
    public void RevealCategoryOrbsForChecks() => RevealCategoryOrbs();

    /// <summary>Checks-only seam: run the Alt release.</summary>
    public void RetractCategoryOrbsForChecks() => RetractCategoryOrbs();

    /// <summary>
    /// Checks-only seam: the room the circles own to the right of the card right now (0 while they
    /// are away). It is the window's width minus the card's — never a slice of the card.
    /// </summary>
    public double CategoryOrbRoomForChecks => orbRoom;

    /// <summary>Checks-only seam: whether the cluster is on screen at all.</summary>
    public bool CategoryOrbClusterVisibleForChecks => CategoryOrbCluster.IsVisible;

    /// <summary>Checks-only seam: the four circles in Alt+1..4 order.</summary>
    public IReadOnlyList<Button> CategoryOrbsForChecks => categoryOrbs;

    /// <summary>Checks-only seam: the strip of window the circles are laid out in.</summary>
    public Rect CategoryOrbClusterBoundsForChecks => CategoryOrbCluster.Bounds;

    /// <summary>Checks-only seam: the search field's rect inside the card, for edge comparisons.</summary>
    public Rect QueryBoxBoundsForChecks => QueryBox.Bounds;

    /// <summary>Checks-only seam: the diameter the circles are wearing for this gesture.</summary>
    public double CategoryOrbDiameterForChecks => orbDiameter;

    /// <summary>Checks-only seam: whether the card is pinned to the window's left edge.</summary>
    public bool CardDockedLeftForChecks => Card.HorizontalAlignment == Avalonia.Layout.HorizontalAlignment.Left;

    /// <summary>
    /// Checks-only seam: the headroom the window keeps above the card (the summon rise travels
    /// through it). The window is <c>card + inset</c> tall, never the card's height alone.
    /// </summary>
    public static double SurfaceTopInsetForChecks => SurfaceTopInset;

    /// <summary>Checks-only seam: the card's explicit height, for morph-geometry assertions.</summary>
    public double CardHeightForChecks => Card.Height;

    /// <summary>The card's own width (the window's is final during a preview unfold).</summary>
    public double CardWidthForChecks => Card.Width;

    /// <summary>Whether the pane's own visibility rule wants it right now (预览栏只在筛选时出现).</summary>
    public bool PreviewPaneShownForChecks => previewShown;

    /// <summary>Width of the preview column as it currently stands (0…280).</summary>
    public double PreviewColumnWidthForChecks => CardColumns.ColumnDefinitions.Count >= 3
        ? CardColumns.ColumnDefinitions[2].Width.Value
        : 0;

    /// <summary>Start a geometry flight with both dimensions, for the unfold checks.</summary>
    public void AnimateCardMorphForChecks(double width, double height) => AnimateCardMorph(width, height);

    /// <summary>Checks-only seam: the card's current radius, for morph-geometry assertions.</summary>
    public double CardRadiusForChecks => Card.CornerRadius.TopLeft;

    /// <summary>
    /// Checks-only seam: the radius rule itself, at an arbitrary height. The bar→panel transition is
    /// a pure function of the height (see <see cref="CardRadiusFor"/>), so the harness can walk it
    /// frame by frame without a render clock.
    /// </summary>
    public static double CardRadiusAtForChecks(double height, double configured)
        => CardRadiusFor(height, configured);

    /// <summary>Checks-only seam: whether a height morph is in flight.</summary>
    public bool CardMorphRunningForChecks => cardMorphRunning || windowMorphRunning;

    /// <summary>
    /// Checks-only seam: run the height morph without the "overlay is visible" gate a headless
    /// harness cannot pass. The transition itself needs a render clock, so a check follows this
    /// with <see cref="SettleCardMorphForChecks"/> to land on the resting geometry.
    /// </summary>
    public void AnimateCardGeometryForChecks(double height) => AnimateCardGeometry(height);

    /// <summary>Checks-only seam: land the morph's resting geometry synchronously.</summary>
    public void SettleCardMorphForChecks() => SettleCardMorph();

    /// <summary>
    /// Checks-only seam: put the surface in the state the summon / dismiss flight starts from (the
    /// micro-scale plus the rise). What it exists to prove is the window's headroom: with the window
    /// exactly as tall as the card, this state drew the bar's top edge outside the client area.
    /// </summary>
    public void PrepareSummonInitialStateForChecks() => PrepareSummonAnimationInitialState();

    /// <summary>Checks-only seam: the summon flight's transform, as (scale, rise in DIP).</summary>
    public (double Scale, double Rise) SummonTransformForChecks
        => SurfaceRootRenderTransforms() is { } t ? (t.Scale.ScaleY, t.Rise.Y) : (1, 0);

    /// <summary>
    /// Checks-only seam: one frame of the bar ↔ panel height flight — the card at an intermediate
    /// height, driven through the same per-frame shape sync the render clock would call. The radius
    /// it lands on is the transition under test (see <see cref="CardRadiusFor"/>).
    /// </summary>
    public void StepCardHeightForChecks(double height)
    {
        Card.Height = height;
        SyncMorphingCardShape(Card.Width, height);
    }

    /// <summary>
    /// Checks-only seam: enter the state a width flight leaves behind, without a render clock.
    /// Production sets <see cref="widthFlightRunning"/> inside <see cref="AnimateCardMorph"/>; the
    /// headless harness has no clock to run a transition, so it has to declare the flight and then
    /// step the card's width itself — which is exactly the sequence the guard exists for.
    /// </summary>
    public void BeginWidthFlightForChecks(double targetWidth)
    {
        widthFlightRunning = true;
        morphTargetWidth = targetWidth;
    }

    /// <summary>Checks-only seam: one frame of a width flight — the card at an intermediate width.</summary>
    public void StepCardWidthForChecks(double cardWidth)
    {
        Card.Width = cardWidth;

        // The window is already at the width the flight is heading for: without the 分类圆钮 that is
        // the card itself, and with them it is the target card plus their room — the window never
        // moves during that gesture, which is the whole point of the frame under test.
        Width = orbRoom > 0 ? morphTargetWidth + orbRoom : cardWidth;
    }

    /// <summary>Checks-only seam: land the flight on the width it was heading for.</summary>
    public void EndWidthFlightForChecks() => SettleCardMorph();

    /// <summary>
    /// Checks-only seam: the 最近使用 strip as it is arranged right now — how many rows its tiles
    /// occupy, the panel's height and the cell it was told. A width flight must never change any of
    /// them (see <see cref="widthFlightRunning"/>).
    /// </summary>
    public (int Rows, double PanelHeight, double ItemWidth, double ItemHeight) RecentStripForChecks
    {
        get
        {
            var panel = RecentItemsControl.GetVisualDescendants().OfType<WrapPanel>().FirstOrDefault();
            if (panel == null) return (0, 0, 0, 0);

            var rows = RecentItemsControl.GetRealizedContainers()
                .Select(container => container.TranslatePoint(new Point(0, 0), panel)?.Y ?? double.NaN)
                .Where(y => !double.IsNaN(y))
                .Distinct()
                .Count();
            return (rows, panel.Bounds.Height, panel.ItemWidth, panel.ItemHeight);
        }
    }

    /// <summary>
    /// Checks-only seam: where the grid's first tile sits inside the scroller it shares with the
    /// strip — the number that teleports when the strip takes a second row.
    /// </summary>
    public double FirstGridTileOffsetForChecks
    {
        get
        {
            if (GridList.ContainerFromIndex(0) is not Control tile) return -1;
            return GridScroller.Content is Control content
                   && tile.TranslatePoint(new Point(0, 0), content) is { } origin
                ? origin.Y
                : -1;
        }
    }

    /// <summary>Checks-only seam: whether the results' floating highlight bar is shown.</summary>
    public bool ResultHighlightVisibleForChecks => ResultHighlight.IsVisible;

    /// <summary>Checks-only seam: the selected row's rect the highlight is currently aiming at (null when
    /// there is no selection or no realized container) — the oracle the bar must converge on.
    /// </summary>
    public Rect? ResultHighlightTargetForChecks => ResultHighlightTarget();

    /// <summary>
    /// Checks-only seam: the highlight bar's rect in its host panel (x/y from the margin, plus
    /// the explicit size), for asserting it lands on the selected row.
    /// </summary>
    public Rect ResultHighlightRectForChecks => ResultHighlight.Bounds;

}
