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

public partial class Widget : Window, INotifyPropertyChanged, IFocusThemedWindow, IFocusMaterialTransitionPreparable
{
    private readonly IWidgetLayoutProvider widgetLayoutProvider;
    private readonly IAppSettingsProvider appSettingsProvider;
    private readonly IGridService<Widget> gridService;
    private readonly ILayoutProvider layoutProvider;
    private readonly DisplayMonitorService displayMonitor;
    private readonly Func<UserControl> userControl;
    private readonly Func<Settings> settingsWindow;
    private readonly Func<EditWidget>? editWidgetWindow;
    private readonly ProfileService profileService;
    private (int Columns, int Rows)? manualSpan;
    private bool isFrameless;

    // 多彩（全彩）卡片的固定 macOS 底色（P2 挂账，待语义键收敛后统一）。与
    // ColorfulResources.WidgetBackground 的 Dark 值同源，但不从资源解析——上面
    // WidgetCardBackground 的多彩分支是文档化的显式回退保证：per-state 多个 surface
    // 字典同时加载时，别的 material 的 WidgetBackground 可能遮蔽共享键。也不可换
    // SolidBackgroundDark/Light——那是用户可调的纯色主题底色（默认 #2E2E2E），值不同。
    private static readonly Color ColorfulCardBackgroundDark = Color.Parse("#1C1C1E");

    /// <summary>Resolved lazily: the widget is also instantiated in contexts without the app
    /// services (design-time / checks), where the 失焦自动切换 material resolution degrades to
    /// the shared theme.</summary>
    private FocusThemeCoordinator? focusCoordinator;
    private FocusThemeCoordinator? FocusCoordinator =>
        focusCoordinator ??= App.Services?.GetService(typeof(FocusThemeCoordinator)) as FocusThemeCoordinator;

    /// <summary>
    /// Reads the shared menu surface radius for Clip / native window region alignment. The XAML
    /// styles own CornerRadius; this value only keeps the acrylic popup's native clipping in sync
    /// when the design token changes. The fallback preserves the existing 12px appearance while
    /// resources are unavailable during early window construction.
    /// </summary>
    private static double ContextMenuCornerRadius
    {
        get
        {
            if (ThemeScopeResolver.TryFindResource<CornerRadius>(null, "HostSurfaceCornerRadius", null, out var radius))
                return radius.TopLeft;

            return 12;
        }
    }

    /// <summary>
    /// Set once this window is being torn down (recreate / close all). While set, the
    /// window must not write to the stored layout any more: by then the layout may
    /// already belong to a different configuration (profile switch), and a write would
    /// re-add this widget to it as a duplicate.
    /// </summary>
    private bool tornDown;
    private bool restoringDisplayMetrics;
    private bool moveCommitPending;

    /// <summary>True between WM_ENTERSIZEMOVE and WM_EXITSIZEMOVE (a native move loop is running).</summary>
    private bool moveLoopActive;

    /// <summary>
    /// The window origin Windows proposed for the current move-loop frame (WM_MOVING's RECT, in
    /// physical pixels). It is AHEAD of <see cref="Window.Position"/>, which still holds the
    /// previous frame, so the drop outline follows the proposal rather than the window.
    /// </summary>
    private PixelPoint? dragProposal;

    /// <summary>
    /// The window origin this drag started from, captured in <see cref="BeginDragVisuals"/> — i.e.
    /// on WM_ENTERSIZEMOVE, before the loop has moved anything.
    /// <para>
    /// A refused drop (禁止组件重叠 on, cell already taken) writes nothing at all, so the stored
    /// entry keeps pointing at this cell. The card has to end up there too: leaving it where the
    /// user dropped it would show two cards on one cell until something else snapped it, which is
    /// the very overlap the setting exists to prevent. The way back reuses the landing flight, so
    /// the persisted entry is never an intermediate frame of it.
    /// </para>
    /// </summary>
    private PixelPoint? dragOrigin;

    /// <summary>The running landing flight (null when the card is at rest).</summary>
    private DispatcherTimer? placementFlight;

    /// <summary>Flight endpoints and start time, in physical pixels / <see cref="Environment.TickCount64"/>.</summary>
    private PixelPoint flightFrom;
    private PixelPoint flightTo;
    private long flightStartedAt;

    /// <summary>Easing of the current flight, pre-computed once (see <see cref="StartPlacementFlight"/>).</summary>
    private Easing? flightEasing;

    /// <summary>
    /// Guards the delayed half of the card settle: a flight that ends (or is cancelled) before the
    /// settle starts must not leave a pending callback animating the card afterwards.
    /// </summary>
    private int cardSettleToken;

    /// <summary>Persistent ownership, independent of Windows temporarily moving this window.</summary>
    public string ScreenId => widgetLayoutProvider.ScreenId;
    public ScreenLayout? ScreenConfig => layoutProvider.Get().FindById(ScreenId);
    public Avalonia.Platform.Screen? OwningScreen => displayMonitor.FindByConfigId(ScreenId)?.Screen;

    /// <summary>
    /// This widget's own stored entry. The grid service needs it to leave this card out of the
    /// occupancy matrix while it is being dragged: its entry stays at the pre-drag cell for the
    /// whole drag, so counting it would paint the card's own cell as taken and refuse a drop that
    /// changes nothing.
    /// </summary>
    internal WidgetLayout StoredLayout => widgetLayoutProvider.Get();

    private double ScreenScaling => OwningScreen?.Scaling ?? (DesktopScaling > 0 ? DesktopScaling : 1.0);

    /// <summary>True while the host suspended the widgets (fullscreen application active).</summary>
    private bool suspended;

    /// <summary>
    /// True while the host paused ticking in the freeze-in-place mode (高级设置 → 最大化或全屏时 →
    /// 暂停): the window stays visible, nothing is released, only the updates stop.
    /// </summary>
    private bool ticksPaused;

    /// <summary>The final activity of a tearing-down widget: its display is going away.</summary>
    private static readonly ActivitySnapshot TeardownActivity = new(ActivityReason.DisplayDetached);

    public bool IsFrameless => isFrameless;

    /// <inheritdoc />
    public new event PropertyChangedEventHandler? PropertyChanged;

    private void Notify(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    /// <summary>
    /// Stop this window from observing or writing the stored layout. Called by the
    /// factory right before it closes the window as part of a layout replacement.
    /// </summary>
    public void PrepareForTeardown()
    {
        tornDown = true;
        CancelColorfulHold();
        // The drag bracket may never deliver its exit message to a window that is being destroyed:
        // clear the shared drag state and drop the outline here, or the glass pipeline keeps
        // rendering every position change at full rate and the white frame stays on the desktop.
        EndDragVisuals();
        StopPlacementFlight();
        displayMonitor.ScreensChanged -= RestoreWhenScreenReady;
        widgetLayoutProvider.DataChanged -= OnWidgetLayoutUpdated;
        appSettingsProvider.DataChanging -= OnAppSettingsChanging;
        appSettingsProvider.DataChanged -= OnAppSettingsUpdated;
        layoutProvider.DataChanged -= OnLayoutDataUpdated;
        profileService.ActiveProfileChanged -= OnProfilesChanged;
        profileService.ProfilesListChanged -= OnProfilesChanged;

        // Session teardown (A0): record the detach on the session and drop its registry entry.
        // Both run fire-and-forget inside the registry — the close sequence must never await.
        var instanceId = new WidgetInstanceId(widgetLayoutProvider.Get().InstanceId);
        if (!instanceId.IsEmpty)
        {
            (ContentPresenter.Content as IWidgetActivityConsumer)?.OnSessionActivity(TeardownActivity);
            WidgetSessionRegistry.Remove(instanceId, TeardownActivity);
        }
    }

    /// <summary>
    /// Release the resources the widget content opts to release (pre-rendered material
    /// caches, decoded frames, background render queues). Widgets that do not implement
    /// <see cref="IWidgetSuspendable"/> simply keep their state while hidden.
    /// </summary>
    public void SuspendContent()
    {
        if (suspended) return;
        suspended = true;
        (ContentPresenter.Content as IWidgetSuspendable)?.Suspend();
        ReportSessionActivity(ActivityReason.ScreenCovered);
    }

    /// <summary>Rebuild whatever <see cref="SuspendContent"/> released.</summary>
    public void ResumeContent()
    {
        if (!suspended) return;
        suspended = false;
        (ContentPresenter.Content as IWidgetSuspendable)?.Resume();
        ReportSessionActivity(ActivityReason.DesktopVisible);
    }

    /// <summary>
    /// Freeze-in-place cover handling (高级设置 → 最大化或全屏时 → 暂停): the window keeps
    /// showing its last frame, but the hosted content is told the desktop is covered so its
    /// own timers and data polling gate themselves. Unlike <see cref="SuspendContent"/> nothing
    /// is hidden and no cache is released — the widget is meant to be seen again unchanged the
    /// moment the covering window moves. Widgets that are hidden-suspended are skipped: their
    /// sessions already report the covered reason.
    /// </summary>
    public void PauseTicks()
    {
        if (suspended || ticksPaused) return;
        ticksPaused = true;
        ReportSessionActivity(ActivityReason.ScreenCovered);
    }

    /// <summary>Undo <see cref="PauseTicks"/> (no-op when inactive).</summary>
    public void ResumeTicks()
    {
        if (!ticksPaused) return;
        ticksPaused = false;
        ReportSessionActivity(ActivityReason.DesktopVisible);
    }

    /// <summary>
    /// Push a host activity transition into this widget's session and to the hosted content.
    /// Widgets on legacy layout entries without a stable identity have no session and are
    /// skipped here, exactly like the session-less preview.
    /// </summary>
    private void ReportSessionActivity(ActivityReason reason)
    {
        var instanceId = new WidgetInstanceId(widgetLayoutProvider.Get().InstanceId);
        if (instanceId.IsEmpty) return;
        var snapshot = new ActivitySnapshot(reason);
        WidgetSessionRegistry.ReportActivity(instanceId, snapshot);
        (ContentPresenter.Content as IWidgetActivityConsumer)?.OnSessionActivity(snapshot);
    }

    /// <summary>
    /// Single write path for this widget's stored entry. Saves are dropped once the
    /// window is being torn down (see <see cref="tornDown"/>) — the layout is no longer
    /// ours to modify at that point.
    /// </summary>
    private void SaveLayout(WidgetLayout layout)
    {
        if (tornDown || restoringDisplayMetrics || displayMonitor.IsTopologyChanging) return;
        widgetLayoutProvider.Save(layout);
    }

    public Widget(IAppSettingsProvider appSettingsProvider, IWidgetLayoutProvider widgetLayoutProvider, 
        IGridService<Widget> gridService, ILayoutProvider layoutProvider, DisplayMonitorService displayMonitor,
        ProfileService profileService,
        Func<UserControl> userControl, Func<Settings> settingsWindow, 
        Func<EditWidget>? editWidgetWindow = null)
    {
        this.settingsWindow = settingsWindow;
        this.editWidgetWindow = editWidgetWindow;
        this.widgetLayoutProvider = widgetLayoutProvider;
        this.userControl = userControl;
        this.appSettingsProvider = appSettingsProvider;
        this.gridService = gridService;
        this.layoutProvider = layoutProvider;
        this.displayMonitor = displayMonitor;
        this.profileService = profileService;
        
        InitializeComponent();

        var control = userControl();
        isFrameless = control is IFramelessWidget { IsFrameless: true };
        // Host-owned class markers only (Frameless / Flush). The content inset itself is NOT
        // set here — it comes from the .widget-content-host styles in App.axaml, which the
        // card Border below carries, and which the 组件库 preview carries as well so both
        // hosts inset a widget identically (see WidgetContentHost).
        WidgetContentHost.Prepare(control);
        ContentPresenter.Content = control;
        AttachStackWidget(control);
        
        // The native transparency level is a LOCAL value, not a style: a runtime
        // surface switch then deterministically reconfigures the existing window
        // (style-based switching could leave the OS blur backdrop behind, making
        // a translucent solid card look like frosted glass).
        ApplyTransparencyHint();

        Height = widgetLayoutProvider.Get().Height;
        Width = widgetLayoutProvider.Get().Width;
        Title = $"{widgetLayoutProvider.Get().Type} {widgetLayoutProvider.Get().SubType}";
        DataContext = this;
        // Seed the material-transition tracker from the material actually rendered first, so
        // the very first FullColor→LiquidGlass refresh (even before any focus poke or another
        // settings save) is recognised as a transition and gets the FullColor hold.
        _lastWasColorful = GlassMaterial.IsColorful;
        
        SetMinMaxSize(false);
        // Text AA follows the card material (see ApplyTextRenderingMode): subpixel over the
        // opaque 多彩 card — the historic "grey mush" guard for 11–12 px labels — grayscale
        // over the translucent 毛玻璃/液态玻璃 materials, whose alpha compositing turns a
        // subpixel mask into red/green fringing.
        ApplyTextRenderingMode();
        UpdateContentSize();
        
        // Manual grid: the span (size steppers / occupancy) is derived from the stored
        // pixel size, but the window size IS the stored size. The grid must not re-derive
        // the size against the current DPI: span × cell ÷ scaling keeps the physical
        // footprint DPI-invariant while the rest of the desktop scales with DPI, so a
        // scaling change (or a restart under a changed one) rewrote every widget's size —
        // the reported "组件放弃原尺寸去适应 DPI" defect. The size only ever changes
        // through the user paths (size steppers, grid editor, cross-screen drag, grid
        // settings) and is re-asserted from storage on topology events.
        manualSpan = GetSpan();
        SetMinMaxSize(true);
        
        Activated += OnActivated;
        Opened += OnOpened;
        Resized += OnResized;
        PointerPressed += OnPointerPressed;
        AddHandler(PointerPressedEvent, OnPreviewPointerPressed, RoutingStrategies.Tunnel);
        // Ctrl + 右键 = 组件菜单（见 OnWidgetContextRequested）。必须走隧道：内容视图自己的
        // 右键菜单在冒泡阶段比宿主更靠近事件源，晚一步就只能看着它先打开。
        AddHandler(ContextRequestedEvent, OnWidgetContextRequested, RoutingStrategies.Tunnel, handledEventsToo: true);
        // handledEventsToo: an inner control that marks the release as handled (Button,
        // ToggleSwitch, a drag-aware view…) used to stop the route before the window and
        // silently skip the position commit — the widget then jumped back to its stored
        // position on the next activation. AfterMove is idempotent, so a second call from
        // the deterministic post-drag commit below costs nothing.
        AddHandler(PointerReleasedEvent, OnPointerReleased, RoutingStrategies.Bubble, handledEventsToo: true);
        // 重叠组件的"中键+滚轮"切页手势 (see OnStackChordWheelChanged): tunnel handlers see
        // every press/release/wheel before the inner controls do, and handledEventsToo keeps
        // the chord alive over TextBoxes and drag-aware children that routinely mark the
        // press handled. The reveal state of the auto-hidden dots rides on the same enter/
        // exit edges.
        AddHandler(PointerPressedEvent, OnStackChordPointerPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerReleasedEvent, OnStackChordPointerReleased, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerWheelChangedEvent, OnStackChordWheelChanged, RoutingStrategies.Tunnel, handledEventsToo: true);
        // Native move-loop bracket (WM_ENTERSIZEMOVE / WM_EXITSIZEMOVE, see OnWidgetWndProc):
        // the deterministic end-of-drag commit rides WM_EXITSIZEMOVE, the message the native
        // loop itself sends when it ends — with the window already resting at the final drop
        // position and before the synthesized mouse-up. Windows-only: the hook is a native
        // wndproc callback; other platforms (and the headless host) have no native move loop
        // and rely on the Background-priority fallback in BeginMoveDragWithCommit.
        if (OperatingSystem.IsWindows())
            Win32Properties.AddWndProcHookCallback(this, OnWidgetWndProc);
        widgetLayoutProvider.DataChanged += OnWidgetLayoutUpdated;
        appSettingsProvider.DataChanging += OnAppSettingsChanging;
        appSettingsProvider.DataChanged += OnAppSettingsUpdated;
        layoutProvider.DataChanged += OnLayoutDataUpdated;
        profileService.ActiveProfileChanged += OnProfilesChanged;
        profileService.ProfilesListChanged += OnProfilesChanged;
        if (ContextMenu != null)
        {
            // 菜单外壳圆角只由 XAML 样式决定（WidgetContextMenu = 12px，与菜单项高亮同
            // 圆度）。这里曾按组件卡片半径（可达 36+）命令式覆写——样式改了也白改，
            // 每次打开菜单都被写回大圆角，就是"圆角怎么改都不变小"的元凶。代码只保留
            // 裁剪职责：Clip 与原生窗口区域仍需要跟着菜单的圆角走（ContextMenuCornerRadius）。
            ContextMenu.Opened += OnContextMenuOpened;
            ContextMenu.GetObservable(Visual.BoundsProperty).Subscribe(bounds =>
            {
                if (bounds.Width > 0 && bounds.Height > 0)
                {
                    ContextMenu.Clip = new RectangleGeometry(
                        new Rect(0, 0, bounds.Width, bounds.Height),
                        ContextMenuCornerRadius, ContextMenuCornerRadius);
                    ApplyContextMenuPopupRegion(ContextMenu);
                }
            });
        }
        ActualThemeVariantChanged += OnActualThemeVariantChanged;
        Unloaded += OnUnloaded;
    }

    private void OnOpened(object? sender, EventArgs e)
    {
        // The native window exists now — size the card and clip the OS acrylic backdrop.
        displayMonitor.Attach(this);
        // 失焦自动切换: the widget is desktop furniture — the focus watcher must recognise it
        // as such (clicking a widget never flips the theme), and the coordinator assigns this
        // window's per-screen light/dark variant.
        DesktopFurniture.Attach(this);
        WindowRoles.Register(this, WindowRole.DesktopWidget);
        ApplyTransparencyHint();

        // Restore the stored geometry HERE, not only on activation. A widget added from
        // the 组件库 is opened while the settings window owns the foreground, and this
        // very handler pins it to the bottom band — Windows then routinely never
        // activates it, so the activation path (OnActivated → RefreshDisplayMetrics)
        // never ran: the new window kept the OS cascade position instead of the free
        // cell Gallery.ComputePlacement had picked, so the card showed up outside the
        // grid (upper middle of the screen) and SnapPosition never ran either.
        // Restoring on every open is idempotent — ApplyPosition reads the stored entry,
        // SnapPosition lands on the same cell, and ClampRestoredPosition only pulls a
        // stranded window back onto its own working area.
        RefreshDisplayMetrics();
        if (OwningScreen == null)
        {
            // The owning screen is not resolvable yet (a display change is still settling):
            // RefreshDisplayMetrics bailed out, so the window kept the OS default position —
            // the card shows up in the middle of the screen instead of its stored cell.
            // Restoring on the next activation is what made it jump the moment the user
            // started dragging it; restore as soon as the display set is committed instead.
            // (-= first: Opened fires again every time a hidden widget is shown again.)
            displayMonitor.ScreensChanged -= RestoreWhenScreenReady;
            displayMonitor.ScreensChanged += RestoreWhenScreenReady;
        }

        UpdateContentSize();
        ApplyWidgetRegion();

        // Desktop furniture: the widget lives at the bottom of the z-order for its
        // whole lifetime — clicking, activating, dragging or re-showing it must not
        // raise it above ordinary application windows. Secondary panels (weather
        // forecast & co.) are pinned just above the widget band instead.
        WidgetZOrder.PinWidgetToBottom(this);

        // The window's "loaded" signal: the widget is visible on the desktop (A0 wiring).
        ReportSessionActivity(ActivityReason.DesktopVisible);

        // Build the shared 落点白框 now, while no move loop is running. Creating a top-level
        // window inside WM_ENTERSIZEMOVE would be the one moment Windows is least willing to
        // show a new window (and the one moment an activation would end the drag), so the first
        // drag after startup must not be the one that constructs it.
        DropTargetOverlay.Prepare();
    }

    /// <summary>
    /// One-shot companion to the <c>OwningScreen == null</c> branch in <see cref="OnOpened"/>:
    /// while the display set is still settling the widget cannot resolve its screen, so it is
    /// shown wherever the OS puts it. Restore the stored geometry as soon as the screen set is
    /// committed, instead of leaving it to the next activation (which is exactly when the user
    /// grabs the card, so the correction reads as "the card teleports the moment I drag it").
    /// </summary>
    private void RestoreWhenScreenReady(object? sender, EventArgs e)
    {
        if (tornDown || OwningScreen == null) return;
        displayMonitor.ScreensChanged -= RestoreWhenScreenReady;
        RefreshDisplayMetrics();
    }

    private void OnResized(object? sender, WindowResizedEventArgs e)
    {
        if (tornDown || displayMonitor.IsTopologyChanging) return;
        UpdateContentSize();
        ApplyWidgetRegion();
        // Native-frame mode re-runs the resize tail on EVERY frame of a span
        // transition: that persisted the animated intermediate size and fed the
        // post-animation snap with dirty data, which made the final AfterResize
        // actively SetSize back to the previous span. The Resize tail owns the
        // window until pendingSpan clears.
        if (GlassMaterial.UseNativeFrame && pendingSpan == null)
            AfterResize();
    }

    private void OnActivated(object? sender, EventArgs e)
    {
        if (tornDown || displayMonitor.IsTopologyChanging || OwningScreen == null) return;
        RefreshDisplayMetrics();
        InteropService.RemoveWindowFromAltTab(this);
    }

    /// <summary>
    /// Place the window from the stored position. The legacy "primary" entry keeps
    /// absolute coordinates (v1 layout format); per-screen entries store positions
    /// relative to that screen's working-area origin, so re-arranging the desktop
    /// (or replugging at the same spot) restores widgets on the right screen.
    /// </summary>
    private void ApplyPosition()
    {
        if (displayMonitor.IsTopologyChanging || OwningScreen == null) return;
        var settings = widgetLayoutProvider.Get();

        if (ScreenConfig?.Key == null)
        {
            Position = new PixelPoint(settings.X, settings.Y);
            return;
        }

        var workingArea = displayMonitor.FindByConfigId(widgetLayoutProvider.ScreenId)?.Screen.WorkingArea;
        Position = new PixelPoint((workingArea?.X ?? 0) + settings.X, (workingArea?.Y ?? 0) + settings.Y);
    }

    /// <summary>
    /// Snap the window back onto its own screen when it was left stranded: Windows keeps
    /// windows wherever they were when a display disappeared (a remote-control tool's virtual
    /// screen, an unplugged monitor), which can be coordinates that no attached screen covers.
    /// The window then sits on dead desktop space — invisible, unclickable — until it is
    /// repositioned. Called after display-topology changes; a window that is still on any
    /// attached screen is left exactly where it is.
    /// </summary>
    public void EnsureOnScreen()
    {
        if (displayMonitor.Attached.Count == 0) return;

        var scaling = ScreenScaling;
        var topLeft = Position;
        var bottomRight = new PixelPoint(
            Position.X + (int)(Width * scaling),
            Position.Y + (int)(Height * scaling));

        var visible = displayMonitor.Attached.Any(attached =>
            attached.Screen.Bounds.Contains(topLeft) || attached.Screen.Bounds.Contains(bottomRight));
        if (visible) return;

        ApplyPosition();
    }

    /// <summary>
    /// Restore owning display geometry and styling without changing saved layout: the
    /// stored position and the <b>stored size</b> are re-asserted (a scaling change makes
    /// Windows keep the window's physical size, which silently rewrites its DIP size),
    /// then the position is re-snapped to the screen's grid and clamped onto the working
    /// area.
    /// <para>
    /// The size is deliberately NOT re-derived from the grid: span × cell ÷ scaling
    /// would re-fit the widget to the new DPI — abandoning the size the user set — while
    /// every DIP-sized neighbour (fonts, controls, other windows) scales with the DPI.
    /// The widget keeps its stored DIP size across scaling changes and scales physically
    /// like any other desktop window. The grid keeps governing size only through the user
    /// paths (size steppers, grid editor, cross-screen drag, grid settings).
    /// </para>
    /// </summary>
    public void RefreshDisplayMetrics()
    {
        if (tornDown || displayMonitor.IsTopologyChanging || OwningScreen == null) return;
        // A span change from the context menu is still animating: the stored layout
        // still carries the OLD size, so re-asserting it here snaps the window back
        // mid-transition (the 300ms transition re-targets the old size — the reported
        // "size creeps a little then instantly reverts") and the unconditional
        // manualSpan reset below turns the steppers into a no-op afterwards. Skip
        // and let the next poller tick / activation re-run this once it settled.
        if (pendingSpan != null) return;
        // A display change (or an activation during a flight) ends the landing animation: the
        // stored geometry is authoritative from here, and a timer writing Position would fight
        // the restore below.
        StopPlacementFlight();
        restoringDisplayMetrics = true;
        try
        {
            var layout = widgetLayoutProvider.Get();
            ApplyPosition();
            SetMinMaxSize(false);
            Width = layout.Width;
            Height = layout.Height;
            manualSpan = GetSpan();
            gridService.SnapPosition(this);
            ClampRestoredPosition();
            SetMinMaxSize(true);
            RefreshScreenStyle();
        }
        finally
        {
            restoringDisplayMetrics = false;
        }
    }

    private void RefreshScreenStyle()
    {
        Notify(nameof(EffectiveMargin));
        Notify(nameof(EffectiveBaseRadius));
        Notify(nameof(WidgetMargin));
        UpdateOverlayLayout();
        Notify(nameof(ScaleMenuTitle));
        Notify(nameof(SizeMenuTitle));
        Notify(nameof(SizeColumnsValue));
        Notify(nameof(SizeRowsValue));
        Scale();
        UpdateAdaptiveRadiusResources();
        ApplyWidgetRegion();
    }

    private void ClampRestoredPosition()
    {
        if (OwningScreen is not { } screen) return;
        var area = screen.WorkingArea;
        var width = (int) Math.Ceiling(Width * screen.Scaling);
        var height = (int) Math.Ceiling(Height * screen.Scaling);
        // Clamp presentation only: keep the saved relative position for when a
        // reduced desktop returns to its previous resolution or working area.
        Position = new PixelPoint(
            Math.Clamp(Position.X, area.X, area.X + Math.Max(0, area.Width - width)),
            Math.Clamp(Position.Y, area.Y, area.Y + Math.Max(0, area.Height - height)));
    }

}
