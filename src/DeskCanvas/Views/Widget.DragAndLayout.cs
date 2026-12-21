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
    [DllImport("user32.dll")]
    private static extern short GetKeyState(int nVirtKey);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X; public int Y; }

    /// <summary>
    /// The Win32 <c>RECT</c> carried by WM_MOVING/WM_SIZING (physical screen pixels, right and
    /// bottom exclusive).
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left; public int Top; public int Right; public int Bottom; }

    private void OnPreviewPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        var point = e.GetCurrentPoint(this);

        // Ctrl + 右键 的修饰键状态只能在这一刻取到（ContextRequestedEventArgs 不带修饰键），
        // 记下来给 OnWidgetContextRequested 用：右键按下必然先于上下文请求（松开时）到达。
        if (point.Properties.IsRightButtonPressed)
        {
            contextRequestWithControl = IsControlModifier(e.KeyModifiers);
            return;
        }

        if (!point.Properties.IsLeftButtonPressed) return;

        if (!IsControlModifier(e.KeyModifiers)) return;

        if (appSettingsProvider.Get().Layout.LockPosition) return;

        // Ignore drag if the click landed in the outer grid margin
        var margin = WidgetMargin;
        var p = e.GetPosition(this);
        var card = new Rect(margin.Left, margin.Top,
            Math.Max(0, (ClientSize.Width > 0 ? ClientSize.Width : Width) - margin.Left - margin.Right),
            Math.Max(0, (ClientSize.Height > 0 ? ClientSize.Height : Height) - margin.Top - margin.Bottom));
        if (!card.Contains(p)) return;

        ToolTip.SetIsOpen(this, false);
        e.Handled = true;
        BeginMoveDragWithCommit(e);
    }

    /// <summary>
    /// 最近一次右键按下时 Ctrl 是否按着。组件窗口从不获得焦点（ShowActivated=False），
    /// 键盘事件到不了它，所以只能在指针事件里顺手记下修饰键状态。
    /// </summary>
    private bool contextRequestWithControl;

    /// <summary>
    /// Ctrl + 右键：忽略组件交互，直接打开宿主（组件）菜单——与 Ctrl + 左键拖动同一套修饰键
    /// 语义（「按住 Ctrl，这一下不算组件的」）。
    /// <para>
    /// 为什么需要这条通道：内容视图可以自带右键菜单（单链接组件就有一个），而
    /// <see cref="InputElement.ContextRequested"/> 是冒泡事件——内容比宿主更靠近事件源，
    /// 先一步打开自己的菜单并标记 Handled，宿主的菜单便再也不会出现。图标比例调到最大时，
    /// 卡片上几乎每一寸都是内容，于是「编辑 / 尺寸 / 缩放 / 移除 / 设置」这一层彻底够不到。
    /// 这里在隧道阶段抢先处理：Ctrl 按住时吞掉这次上下文请求，改开宿主菜单，内容菜单连
    /// 打开的机会都没有。不按 Ctrl 时原样放行（内容菜单照旧）。
    /// </para>
    /// </summary>
    private void OnWidgetContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        var withControl = contextRequestWithControl || IsControlKeyHeld();
        contextRequestWithControl = false;

        // When Ctrl is NOT held and a child control explicitly defines its own ContextMenu
        // (e.g. a TextBox edit menu), let the child handle it; otherwise open the Liquid Glass menu.
        if (!withControl && e.Source is Control src && HasOwnContextMenu(src))
        {
            return;
        }

        e.Handled = true;
        PixelPoint? anchor = null;
        if (e.TryGetPosition(this, out var localPos))
        {
            anchor = this.PointToScreen(localPos);
        }

        LiquidGlassContextMenuWindow.ShowForWidget(this, anchor);
    }

    private bool HasOwnContextMenu(Control source)
    {
        Visual? cur = source;
        while (cur != null && !ReferenceEquals(cur, this))
        {
            if (cur is Control c && (c.ContextMenu != null || c.ContextFlyout != null))
                return true;
            cur = cur.GetVisualParent();
        }
        return false;
    }

    /// <summary>Ctrl 是否按着：优先取指针事件自带的修饰键，其次问系统（Windows）。</summary>
    private static bool IsControlModifier(KeyModifiers modifiers) =>
        modifiers.HasFlag(KeyModifiers.Control)
        || (OperatingSystem.IsWindows() && (GetKeyState(0x11) & 0x8000) != 0);

    /// <summary>
    /// Ctrl 是否真的按着。<see cref="ContextRequestedEventArgs"/> 不带修饰键状态，而组件窗口
    /// 从不获得焦点（ShowActivated=False），键盘事件也到不了——只能问系统，与 Ctrl + 左键
    /// 拖动那条路径用的是同一个兜底。
    /// </summary>
    private static bool IsControlKeyHeld() =>
        OperatingSystem.IsWindows() && (GetKeyState(0x11) & 0x8000) != 0;

    public void OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        // Ignore clicks that landed in the outer grid margin
        var margin = WidgetMargin;
        var p = e.GetPosition(this);
        var card = new Rect(margin.Left, margin.Top,
            Math.Max(0, (ClientSize.Width > 0 ? ClientSize.Width : Width) - margin.Left - margin.Right),
            Math.Max(0, (ClientSize.Height > 0 ? ClientSize.Height : Height) - margin.Top - margin.Bottom));
        if (!card.Contains(p)) return;

        ToolTip.SetIsOpen(this, false);
        var props = e.GetCurrentPoint(this).Properties;
        if (props.IsRightButtonPressed) return;

        if (appSettingsProvider.Get().Layout.LockPosition)
        {
            if (props.IsLeftButtonPressed) lockedClickPending = true;
            return;
        }

        // 重叠组件上中键是"按住+滚轮切换"手势的按住键：绝不能让它进入窗口移动的模态
        // 循环，否则后续滚轮事件会被移动循环吞掉，切页手势失效。（非重叠组件保持原行为。）
        if (StackWidget != null && props.IsMiddleButtonPressed) return;

        BeginMoveDragWithCommit(e);
    }

    /// <summary>
    /// Start the native move drag and commit the position deterministically when it ends.
    /// <para>
    /// Avalonia runs the native move loop inside a posted Send-priority callback (see
    /// <c>WindowImpl.BeginMoveDrag</c>), which swallows the physical mouse-up — the
    /// <see cref="OnPointerReleased"/> that is supposed to run <see cref="AfterMove"/> is
    /// synthesized afterwards at client point (0,0) and only fires if nothing in the tree
    /// handles it and the legacy mouse pipeline delivers it. The commit therefore rides
    /// <see cref="WmExitSizeMove"/> (see <see cref="OnWidgetWndProc"/>): the message the
    /// native loop itself sends when it ends, with the window already resting at the final
    /// drop position. The Background-priority job below is only a fallback for drags that
    /// never enter the loop at all — while the loop IS active it must stay inert
    /// (<see cref="CommitPendingMoveAfterLoop"/>): Background work runs whenever Win32
    /// input goes quiet, i.e. exactly when the user pauses mid-drag to aim at a grid cell;
    /// committing there consumed the pending flag and the release silently skipped the
    /// grid snap, leaving the widget where it was dropped until the next click
    /// re-committed it.
    /// </para>
    /// </summary>
    private void BeginMoveDragWithCommit(PointerPressedEventArgs e)
    {
        // A landing flight that is still running owns Position: let it stop before the native
        // move loop takes the window over, or the next frames would be written under the drag.
        StopPlacementFlight();
        clickCheckStartPosition = e.GetCurrentPoint(this).Properties.IsLeftButtonPressed ? Position : null;
        moveCommitPending = true;
        BeginMoveDrag(e);
        Dispatcher.UIThread.Post(CommitPendingMoveAfterLoop, DispatcherPriority.Background);
    }

    private const uint WmEnterSizeMove = 0x0231;
    private const uint WmExitSizeMove = 0x0232;

    /// <summary>Sent for every frame of a move loop; <c>lParam</c> is a <c>RECT*</c> with the proposed window rect.</summary>
    private const uint WmMoving = 0x0216;

    /// <summary>
    /// Native window hook: WM_ENTERSIZEMOVE / WM_EXITSIZEMOVE bracket the native move
    /// loop, and the exit message is the one deterministic end-of-drag signal — sent by
    /// the loop itself, with the window already at the final drop position, before the
    /// synthesized mouse-up. Never marks the message handled: Avalonia's own processing
    /// of the bracket must stay unaffected.
    /// <para>
    /// The bracket also drives the two things a drag owes the rest of the app: the 落点白框
    /// (shown on entry, moved on every WM_MOVING frame, dismissed on exit) and the glass
    /// pipeline's drag state (<see cref="LiquidGlassSurface.SetDragActive"/>), which turns off the
    /// position debounce so the material follows the card instead of refreshing in bursts.
    /// </para>
    /// </summary>
    private IntPtr OnWidgetWndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmEnterSizeMove)
        {
            moveLoopActive = true;
            BeginDragVisuals();
        }
        else if (msg == WmMoving)
        {
            // The proposal, not Position: the window manager sends WM_MOVING before it moves the
            // window, so Position is still the previous frame's.
            if (moveLoopActive && lParam != IntPtr.Zero)
            {
                var proposed = Marshal.PtrToStructure<NativeRect>(lParam);
                dragProposal = new PixelPoint(proposed.Left, proposed.Top);
                UpdateDropTarget();
            }
        }
        else if (msg == WmExitSizeMove)
        {
            moveLoopActive = false;
            EndDragVisuals();
            if (moveCommitPending) AfterMove();
        }
        return IntPtr.Zero;
    }

    /// <summary>
    /// Open the drag: publish the glass drag state and draw the outline for the cell the card is
    /// sitting on right now, so the target is visible from the first frame of the drag instead of
    /// from the first mouse move.
    /// </summary>
    private void BeginDragVisuals()
    {
        // Position locking means this drag cannot change anything: no outline, no render storm.
        if (appSettingsProvider.Get().Layout.LockPosition) return;
        LiquidGlassSurface.SetDragActive(true);
        // The cell to come home to if the drop is refused (see dragOrigin). Read BEFORE the loop
        // reports its first proposal, so it is the pre-drag position by construction.
        dragOrigin = Position;
        dragProposal = Position;
        UpdateDropTarget();
    }

    /// <summary>
    /// Close the drag: clear the shared drag state and dismiss the outline. Called from the exit
    /// message, from teardown and from unload — a native move loop whose window is destroyed
    /// never sends WM_EXITSIZEMOVE.
    /// </summary>
    private void EndDragVisuals()
    {
        dragProposal = null;
        LiquidGlassSurface.SetDragActive(false);
        DropTargetOverlay.Hide();
    }

    /// <summary>
    /// Draw the region the card will occupy if it is released right now: the snapped window rect
    /// inset by <see cref="WidgetMargin"/> with the card's own corner radius — the outline is the
    /// CARD, not the cell. The snapped rect comes from <see cref="IGridService{T}.ResolveDrop"/>,
    /// the same code path the commit uses, so the preview cannot disagree with where the card ends
    /// up — including whether it may land there at all: a refused cell is drawn in the red
    /// treatment instead of the white one, which is the only warning the user gets before the
    /// release.
    /// </summary>
    private void UpdateDropTarget()
    {
        if (tornDown || !moveLoopActive || dragProposal is not { } proposed
            || appSettingsProvider.Get().Layout.LockPosition)
        {
            DropTargetOverlay.Hide();
            return;
        }

        try
        {
            var drop = gridService.ResolveDrop(this, proposed.X, proposed.Y);
            var target = drop.Target;
            // The card is the window minus the margin (zero when frameless), which is exactly the
            // inset the card Border carries — at rest the outline covers the card's own edge.
            var margin = (int)Math.Round(WidgetMargin.Left * target.Scaling);
            var card = new PixelRect(
                target.X + margin,
                target.Y + margin,
                Math.Max(1, target.Width - 2 * margin),
                Math.Max(1, target.Height - 2 * margin));
            // Radius is expressed in DIP against THIS screen's scaling (see Widget.Radius), so the
            // product is the configured device-pixel radius — and the card keeps that device
            // radius on the target screen, where its DIP radius re-derives from that screen.
            var radius = (int)Math.Round(Radius.TopLeft * ScreenScaling);
            DropTargetOverlay.Show(card, radius, target.Scaling, drop.Blocked);
        }
        catch (Exception ex)
        {
            // This runs inside a native message handler: a preview failure must never take the
            // move loop down with it.
            DropTargetOverlay.Hide();
            System.Diagnostics.Debug.WriteLine($"[Widget] drop outline failed: {ex.Message}");
        }
    }

    /// <summary>
    /// Fallback commit for drags that never enter the native move loop (BeginMoveDrag
    /// failing, or a host without WM_ENTERSIZEMOVE/WM_EXITSIZEMOVE). While the loop is
    /// active this stays inert: Background-priority dispatcher work runs whenever Win32
    /// input goes quiet — exactly when the user pauses mid-drag to aim at a grid cell —
    /// and consuming the flag there left the release without a commit.
    /// </summary>
    internal void CommitPendingMoveAfterLoop()
    {
        if (!moveCommitPending || moveLoopActive) return;
        AfterMove();
    }

    private void AfterMove()
    {
        displayMonitor.Refresh();
        // Taken and cleared here, not in EndDragVisuals: the exit message clears the visuals just
        // before this runs, and only the commit knows whether the drag ended in a refusal.
        var dragStart = dragOrigin;
        dragOrigin = null;
        if (tornDown || restoringDisplayMetrics || displayMonitor.IsTopologyChanging || OwningScreen == null)
        {
            moveCommitPending = false;
            return;
        }
        var userMove = moveCommitPending;
        moveCommitPending = false;
        var clickStart = clickCheckStartPosition;
        clickCheckStartPosition = null;
        if (userMove && clickStart is { } sp
            && Math.Abs(Position.X - sp.X) <= 3 && Math.Abs(Position.Y - sp.Y) <= 3)
        {
            TryOpenLinkedNativeApp();
            return;
        }
        // If a Stack edit window is open, check if this desktop widget was dropped into it
        if (userMove && StackDropCoordinator.IsActive && !IsStackWidget)
        {
            POINT pt = default;
            var cursorValid = OperatingSystem.IsWindows() && GetCursorPos(out pt);
            var cursorPos = cursorValid ? new PixelPoint(pt.X, pt.Y) : (PixelPoint?)null;
            var scaling = ScreenScaling;
            var centerPos = new PixelPoint(Position.X + (int)(ClientSize.Width * scaling / 2),
                                           Position.Y + (int)(ClientSize.Height * scaling / 2));

            if ((cursorPos.HasValue && StackDropCoordinator.ContainsScreenPoint(cursorPos.Value))
                || StackDropCoordinator.ContainsScreenPoint(centerPos))
            {
                var layout = widgetLayoutProvider.Get();
                if (layout.Type is not "Stack" and not "StackWidgets" && StackDropCoordinator.TryAccept(layout))
                {
                    Remove();
                    return;
                }
            }
        }

        // Cross-screen move: capture the span against the ORIGINAL screen before
        // ownership transfers (after the transfer the stored size would be read
        // against the new cell and become ambiguous, e.g. 2×2 → 1×1).
        var owning = displayMonitor.FindByConfigId(widgetLayoutProvider.ScreenId);
        var current = displayMonitor.Find(this);
        var movedToAnotherScreen = userMove && current != null && owning != null && owning.Screen.Bounds != current.Screen.Bounds;
        // owning is not null whenever movedToAnotherScreen is true (see the condition above).
        var span = movedToAnotherScreen ? (manualSpan ?? ResolveSpanFor(owning!)) : (Columns: 1, Rows: 1);

        // 禁止组件重叠: the drop is refused if another widget already holds the cell it would land
        // on, and the refusal has to be decided BEFORE the ownership transfer. TransferOwnership
        // writes — it files this entry under the target screen's layout — and a refused drop must
        // leave the stored layout exactly as it was; undoing that write would also have to un-mix
        // the entry's coordinates, which are still expressed against the screen it came from.
        // The verdict is read from the screen UNDER the drop (not from this widget's ScreenConfig),
        // so on a cross-screen drag it is already the target screen's layout, pre-transfer.
        if (userMove && gridService.ResolveDrop(this, Position.X, Position.Y).Blocked)
        {
            // Nothing is stored and nothing is saved, so the entry still points at the cell the
            // drag started on: put the card back there rather than leave it parked on a cell it
            // may not have (the next snap would otherwise be the first the user hears of it).
            if (dragStart is { } origin) StartPlacementFlight(origin);
            return;
        }

        if (movedToAnotherScreen) TransferOwnership();
        
        if (movedToAnotherScreen)
        {
            manualSpan = span;
            SetMinMaxSize(false);
            gridService.SetSize(this, span.Columns, span.Rows);
            SetMinMaxSize(true);
        }

        // One resolve for the whole commit: the rect the outline previewed, the rect the landing
        // flight aims at and the rect that gets persisted are the same value by construction —
        // the stored entry can never be an intermediate frame of the animation. A user move
        // resolves against the screen the drop is on (a drag may have crossed an edge); every
        // other caller re-snaps against the widget's own screen, which is what a grid change means.
        // The occupancy verdict was already taken above, before the transfer: this is the plain
        // snap it has always been, so the rect a permitted drop lands on is unchanged.
        var target = userMove
            ? gridService.ResolveDropTarget(this, Position.X, Position.Y)
            : gridService.ResolveTarget(this, Position.X, Position.Y);
        var snapped = new PixelPoint(target.X, target.Y);
        if (userMove) StartPlacementFlight(snapped);
        else Position = snapped;
        if (movedToAnotherScreen) RefreshScreenStyle();

        var positioned = StorePosition(widgetLayoutProvider.Get(), snapped);
        if (movedToAnotherScreen)
            positioned = positioned with { Width = (int) Math.Round(Width), Height = (int) Math.Round(Height) };
        SaveLayout(positioned);
    }

    /// <summary>
    /// Glide the window from where it was dropped onto the snapped cell instead of teleporting.
    /// <para>
    /// The travel is only the last few dozen DIP — the card is already where the user put it — so
    /// the flight is short (<see cref="MotionTokens.PlacementFlightMs"/>) and rides the critically
    /// damped spring: an arrival, not an entrance. It is driven by a 16 ms
    /// <see cref="DispatcherTimer"/> stepping <see cref="Window.Position"/> rather than the native
    /// move loop, which is over by now and cannot be re-entered without a mouse button.
    /// </para>
    /// <para>
    /// The position is written per frame, but nothing reads it back for persistence: the caller
    /// stores the snapped rect explicitly, so a flight interrupted halfway (a new drag, a display
    /// change, teardown) can never leave an intermediate position in the layout.
    /// </para>
    /// </summary>
    private void StartPlacementFlight(PixelPoint target)
    {
        StopPlacementFlight();
        var from = Position;
        if (from == target) return;

        flightFrom = from;
        flightTo = target;
        flightStartedAt = Environment.TickCount64;
        flightEasing = SpringMotion.CreateEasing(SpringMotion.Smooth);
        StartCardSettle();

        placementFlight = new DispatcherTimer(
            TimeSpan.FromMilliseconds(16),
            DispatcherPriority.Render,
            OnPlacementFlightTick);
        placementFlight.Start();
    }

    private void OnPlacementFlightTick(object? sender, EventArgs e)
    {
        if (placementFlight == null) return;
        var progress = Math.Clamp(
            (Environment.TickCount64 - flightStartedAt) / (double)MotionTokens.PlacementFlightMs, 0, 1);
        var eased = flightEasing?.Ease(progress) ?? progress;
        Position = new PixelPoint(
            (int)Math.Round(flightFrom.X + (flightTo.X - flightFrom.X) * eased),
            (int)Math.Round(flightFrom.Y + (flightTo.Y - flightFrom.Y) * eased));

        if (progress < 1) return;
        // Land on the exact pixel rather than on the easing's last rounded frame.
        Position = flightTo;
        StopPlacementFlight();
    }

    /// <summary>
    /// Cancel the landing flight (a new drag, teardown, unload, a display change). The window
    /// keeps whatever position it reached — the persisted entry is already the snapped one, and
    /// the next activation re-snaps from it.
    /// </summary>
    private void StopPlacementFlight()
    {
        // Invalidate a settle that was scheduled but has not started yet.
        cardSettleToken++;
        if (placementFlight == null) return;
        placementFlight.Stop();
        placementFlight = null;
        flightEasing = null;
        // The card scale belonged to this flight: leave it at rest.
        SetCardTransforms(1.0, 0, animate: false);
    }

    /// <summary>
    /// The card's weight at the landing: it starts the flight at
    /// <see cref="MotionTokens.PlacementSettleFrom"/> and grows back to 1.0 over the tail. Starting
    /// it at the beginning would read as the card breathing while it travels; starting it when
    /// the glide is nearly over is what makes the arrival feel like it has mass.
    /// </summary>
    private void StartCardSettle()
    {
        SetCardTransforms(MotionTokens.PlacementSettleFrom, 0, animate: false);

        var token = cardSettleToken;
        var duration = (int)(MotionTokens.PlacementFlightMs * 0.40);
        DispatcherTimer.RunOnce(() =>
        {
            if (token != cardSettleToken || placementFlight == null) return;
            SetCardTransforms(1.0, 0, animate: true, TimeSpan.FromMilliseconds(duration));
        }, TimeSpan.FromMilliseconds(MotionTokens.PlacementFlightMs * 0.55));
    }

    /// <summary>
    /// Set the card's scale/rise. The transform lives on the ROOT grid, not on the card Border:
    /// the 液态玻璃 material is a sibling of that Border, so scaling the Border alone would leave
    /// the glass at full size and the settle invisible on the material this app is known for.
    /// </summary>
    /// <param name="scale">Uniform card scale (1.0 = at rest).</param>
    /// <param name="rise">Vertical offset in DIP (0 = at rest).</param>
    /// <param name="animate">Run the change on the shared spring instead of applying it now.</param>
    /// <param name="duration">Flight time when <paramref name="animate"/> is set.</param>
    private void SetCardTransforms(double scale, double rise, bool animate, TimeSpan? duration = null)
    {
        var (scaleTransform, riseTransform) = CardTransforms();
        var easing = animate ? SpringMotion.CreateEasing(SpringMotion.Smooth) : null;
        var span = duration ?? TimeSpan.FromMilliseconds(MotionTokens.ExpandMs);

        scaleTransform.Transitions = animate
            ? new Transitions
            {
                new DoubleTransition { Property = ScaleTransform.ScaleXProperty, Duration = span, Easing = easing! },
                new DoubleTransition { Property = ScaleTransform.ScaleYProperty, Duration = span, Easing = easing! },
            }
            : null;
        riseTransform.Transitions = animate
            ? new Transitions
            {
                new DoubleTransition { Property = TranslateTransform.YProperty, Duration = span, Easing = easing! },
            }
            : null;

        scaleTransform.ScaleX = scale;
        scaleTransform.ScaleY = scale;
        riseTransform.Y = rise;
    }

    /// <summary>
    /// The card's scale/rise pair, created on first use. One instance is kept so the landing
    /// settle and the gallery entrance animate the same objects instead of replacing each other's
    /// transform (a replaced transform snaps to its new value with no transition at all).
    /// </summary>
    private (ScaleTransform Scale, TranslateTransform Rise) CardTransforms()
    {
        if (CardRoot.RenderTransform is TransformGroup group
            && group.Children.Count == 2
            && group.Children[0] is ScaleTransform existingScale
            && group.Children[1] is TranslateTransform existingRise)
        {
            return (existingScale, existingRise);
        }

        var scale = new ScaleTransform(1, 1);
        var rise = new TranslateTransform(0, 0);
        CardRoot.RenderTransformOrigin = new RelativePoint(0.5, 0.5, RelativeUnit.Relative);
        CardRoot.RenderTransform = new TransformGroup { Children = { scale, rise } };
        return (scale, rise);
    }

    /// <summary>
    /// The 组件库 entrance: the card arrives from <see cref="MotionTokens.SummonScaleFrom"/> and
    /// <see cref="MotionTokens.SummonRiseFrom"/> onto its resting box over
    /// <see cref="MotionTokens.ExpandMs"/> on the shared bounce spring.
    /// <para>
    /// Exposed rather than wired: the gallery owns the moment a widget is added, and this host
    /// must not play an entrance for a card that is merely being restored from a layout (that is
    /// what <see cref="RefreshDisplayMetrics"/> is for, and it does not animate).
    /// </para>
    /// </summary>
    public void PlayPlacementEntrance()
    {
        StopPlacementFlight();
        var (scale, rise) = CardTransforms();

        // The start state is applied with no transitions, so the very first frame is the small
        // one and the transition below animates the step to rest (a transform that is replaced
        // mid-flight snaps instead of animating — hence one transform pair, reused).
        scale.Transitions = null;
        rise.Transitions = null;
        scale.ScaleX = MotionTokens.SummonScaleFrom;
        scale.ScaleY = MotionTokens.SummonScaleFrom;
        rise.Y = MotionTokens.SummonRiseFrom;

        var span = TimeSpan.FromMilliseconds(MotionTokens.ExpandMs);
        var easing = SpringMotion.CreateEasing(SpringMotion.Bounce);
        scale.Transitions = new Transitions
        {
            new DoubleTransition { Property = ScaleTransform.ScaleXProperty, Duration = span, Easing = easing },
            new DoubleTransition { Property = ScaleTransform.ScaleYProperty, Duration = span, Easing = easing },
        };
        rise.Transitions = new Transitions
        {
            new DoubleTransition { Property = TranslateTransform.YProperty, Duration = span, Easing = easing },
        };

        scale.ScaleX = 1;
        scale.ScaleY = 1;
        rise.Y = 0;
    }

    /// <summary>
    /// If the widget was dragged onto another screen, transfer its entry to that
    /// screen's configuration (its layout entry moves, positions become relative
    /// to the new screen's working area, and the widget's <see cref="IWidgetLayoutProvider.ScreenId"/>
    /// is rebound so every subsequent save lands in the right screen).
    /// </summary>
    private void TransferOwnership()
    {
        var current = displayMonitor.Find(this);
        if (current == null) return;

        var owning = displayMonitor.FindByConfigId(widgetLayoutProvider.ScreenId);
        if (owning != null && owning.Screen.Bounds == current.Screen.Bounds) return;

        var matched = current.Config ?? displayMonitor.EnsureConfig(current);
        var screens = layoutProvider.Get();
        var config = screens.FindById(matched.Id) ?? matched;
        var oldConfig = screens.FindById(widgetLayoutProvider.ScreenId);
        var widget = widgetLayoutProvider.Get();

        // Removal must go through the identity index: `item != widget` relies on record
        // value equality, which compares the Settings JsonElement by document reference
        // and therefore never matches an entry that was re-read from disk. The stale
        // entry then stayed behind AND a copy was appended to the target screen — one
        // widget rendered twice.
        if (oldConfig != null)
            screens = screens.WithScreen(oldConfig with
            {
                Layout = RemoveByIdentity(oldConfig.Layout, widget)
            });

        screens = screens.UpsertScreen(config with
        {
            Layout = [.. RemoveByIdentity(config.Layout, widget), widget]
        });

        restoringDisplayMetrics = true;
        try
        {
            widgetLayoutProvider.ScreenId = config.Id;
            layoutProvider.Save(screens);
        }
        finally
        {
            restoringDisplayMetrics = false;
        }
    }

    /// <summary>Remove this widget's entry (by reference, then by identity) from a list.</summary>
    private static List<WidgetLayout> RemoveByIdentity(List<WidgetLayout> layout, WidgetLayout widget)
    {
        var index = WidgetLayout.IndexOfIdentity(layout, widget);
        return index < 0 ? layout : [.. layout.Where((_, i) => i != index)];
    }

    /// <summary>
    /// Store the window position: absolute for the legacy "primary" entry (v1
    /// layout format), relative to the owning screen's working-area origin for
    /// per-screen entries — so display re-arrangement or replugging a screen in
    /// the same spot restores each widget on its own screen.
    /// <para>
    /// The position is passed in rather than read from <see cref="Window.Position"/> so the
    /// landing flight can animate the window while the entry is already committed at the snapped
    /// rect: what is saved is never an intermediate frame.
    /// </para>
    /// </summary>
    private WidgetLayout StorePosition(WidgetLayout settings, PixelPoint position)
    {
        if (ScreenConfig?.Key == null)
            return settings with { X = position.X, Y = position.Y };

        var workingArea = displayMonitor.FindByConfigId(widgetLayoutProvider.ScreenId)?.Screen.WorkingArea;
        return settings with
        {
            X = position.X - (workingArea?.X ?? 0),
            Y = position.Y - (workingArea?.Y ?? 0)
        };
    }

    /// <summary>
    /// Resize the widget to a whole-cell span.
    /// </summary>
    /// <param name="afterInputEvent">
    /// Apply the window size after the current input event has been fully handled. The
    /// context menu's size steppers pass <c>true</c>: laying the card out again while the
    /// menu popup still owns the pointer click dismisses the popup on Windows, which is
    /// exactly the "one click and the menu is gone" report. The span bookkeeping stays
    /// synchronous, so a burst of clicks accumulates on the right target.
    /// </param>
    private async Task Resize(int columns, int rows, bool afterInputEvent = false)
    {
        // Remember the target span while the transition runs: the animated Width/
        // Height carry intermediate values, and both the snap/lock below and the
        // children's tier resolution (SizeTiers) must see the TARGET, not the
        // mid-animation size (locking to the animated value previously made the
        // resize snap back to the old span, e.g. M → stays 2×2).
        pendingSpan = (columns, rows);
        manualSpan = (columns, rows);
        SetMinMaxSize(false);
        // Reflect the target in the context menu immediately (the steppers and the
        // "Grid size · 4×3" title read CurrentSpan, which already reports pendingSpan).
        Notify(nameof(SizeMenuTitle));
        Notify(nameof(SizeColumnsLabel));
        Notify(nameof(SizeRowsLabel));
        Notify(nameof(SizeColumnsValue));
        Notify(nameof(SizeRowsValue));

        if (afterInputEvent)
            await Dispatcher.UIThread.InvokeAsync(static () => { }, DispatcherPriority.Background);

        // The span change rides the mod's bounce spring (动效交接 §6): a restrained ~3.8%
        // overshoot before the window settles on the target span. 亚克力 re-cuts the region on
        // every step of this window-level resize; the overshoot adds no new steps beyond what
        // the old linear 300 ms already cost.
        var spanEasing = SpringMotion.CreateEasing(SpringMotion.Bounce);
        Transitions = new Transitions
        {
            new DoubleTransition { Property = WidthProperty, Duration = TimeSpan.FromMilliseconds(300), Easing = spanEasing },
            new DoubleTransition { Property = HeightProperty, Duration = TimeSpan.FromMilliseconds(300), Easing = spanEasing }
        };
        gridService.SetSize(this, columns, rows);
        await Task.Delay(320);
        Transitions = null;
        // Force the window onto the target size before any bookkeeping. The
        // transition must not be trusted to have delivered: a headless probe
        // under Avalonia 12.1.4 shows the interpolation can strand the effective
        // value a fraction above the START size (353→354, the reported "creep")
        // and that clearing Transitions does NOT reliably fall back to the local
        // value when the platform resize round-trip has been re-writing Width
        // during the animation. Re-asserting the span size after the collection
        // is cleared lands exactly on target in both environments (verified by
        // tests/_resizetransprobe) and is a no-op when the animation did finish.
        gridService.SetSize(this, columns, rows);
        AfterResize();
        SetMinMaxSize(true);
        pendingSpan = null;
    }

    private void AfterResize()
    {
        displayMonitor.Refresh();
        if (tornDown || restoringDisplayMetrics || displayMonitor.IsTopologyChanging || OwningScreen == null) return;
        
        if (FixedSizeWidget is { } fixedWidget)
        {
            // Derive the span from the LIVE window size, not from the stored layout:
            // the save below has not run yet, so GetSpan() here validated the OLD
            // entry (a no-op in the happy path) — or worse, an intermediate value
            // persisted mid-animation, which turned this check into the thing that
            // snapped the widget back to its previous span.
            var (cellPx, _, _) = GetGridMetrics();
            var scaling = ScreenScaling;
            var (c, r) = (ResolveSpan(Width, cellPx, scaling), ResolveSpan(Height, cellPx, scaling));
            var (sc, sr) = fixedWidget.SnapSpan(c, r);
            if (sc != c || sr != r)
            {
                manualSpan = (sc, sr);
                gridService.SetSize(this, sc, sr);
            }
        }
        else
        {
            gridService.SnapSize(this);
        }
        
        Scale();
        var settings = widgetLayoutProvider.Get();
        // Math.Round, not a truncating (int) cast: the truncation used to shave up
        // to 1 DIP off every save, and each ≥0.5 DIP delta then re-wrote the window
        // size through OnWidgetLayoutUpdated — the sub-pixel "creep" on every resize.
        SaveLayout(settings with { Width = (int) Math.Round(Width), Height = (int) Math.Round(Height) });
        Notify(nameof(Radius));
        UpdateContentSize();
        ApplyWidgetRegion();
        Notify(nameof(SizeMenuTitle));
        // Re-sync the context-menu size steppers with the committed span (the
        // binding does not refresh itself while the menu is open).
        Notify(nameof(SizeColumnsValue));
        Notify(nameof(SizeRowsValue));
        Notify(nameof(SizeColumnsLabel));
        Notify(nameof(SizeRowsLabel));
    }

    public void Remove()
    {
        widgetLayoutProvider.Remove();
        Close();
    }

    /// <summary>
    /// The widget's cell span (columns, rows) derived from the stored pixel size.
    /// </summary>
    private (int Columns, int Rows) GetSpan()
    {
        var (cellPx, _, _) = GetGridMetrics();
        var scaling = ScreenScaling;
        var layout = widgetLayoutProvider.Get();
        // Window sizes are DIPs while the grid metrics are physical — convert.
        return (ResolveSpan(layout.Width, cellPx, scaling), ResolveSpan(layout.Height, cellPx, scaling));
    }

    /// <summary>
    /// Resolve the widget's cell span against a SPECIFIC screen's grid (used when
    /// the widget is dragged to another screen, so the span is preserved even
    /// though the cell size differs between the screens).
    /// </summary>
    private (int Columns, int Rows) ResolveSpanFor(AttachedScreen attached)
    {
        var grid = (attached.Config is { } config ? layoutProvider.Get().FindById(config.Id) : null)?.Grid ?? appSettingsProvider.Get().Grid ?? DeskCanvas.Core.Models.Settings.Grid.Default;
        var area = attached.Screen.WorkingArea;
        var (cellPx, _, _) = GridMetrics.Resolve(grid, area.X, area.Y, area.Width, area.Height);
        var layout = widgetLayoutProvider.Get();
        var scaling = attached.Screen.Scaling;
        return (ResolveSpan(layout.Width, cellPx, scaling), ResolveSpan(layout.Height, cellPx, scaling));
    }

    /// <summary>
    /// Resolve the widget's cell span against a specific Grid configuration.
    /// </summary>
    private (int Columns, int Rows) ResolveSpanAgainstGrid(DeskCanvas.Core.Models.Settings.Grid grid)
    {
        var screen = OwningScreen;
        var area = screen?.WorkingArea;
        var scaling = screen?.Scaling ?? 1.0;
        var (cellPx, _, _) = GridMetrics.Resolve(grid, area?.X ?? 0, area?.Y ?? 0, area?.Width ?? 1920, area?.Height ?? 1080);
        var layout = widgetLayoutProvider.Get();
        return (ResolveSpan(layout.Width, cellPx, scaling), ResolveSpan(layout.Height, cellPx, scaling));
    }
    
    /// <summary>
    /// Resolve a stored pixel size into a whole number of grid cells
    /// (see <see cref="GridMetrics.ResolveSpan"/> — the gallery's occupancy test measures the
    /// same stored size in the same physical pixels, so placement and restore agree on how
    /// much of the grid a widget takes).
    /// </summary>
    private static int ResolveSpan(double size, double cellPx, double scaling)
        => GridMetrics.ResolveSpan(size, cellPx, scaling);

    /// <summary>
    /// Resolve the manual grid metrics for the current screen (fallback: primary screen).
    /// </summary>
    private (int cell, int x, int y) GetGridMetrics()
    {
        var screen = OwningScreen;
        var area = screen?.WorkingArea;
        // Per-screen manual grid (the screen the widget currently sits on),
        // falling back to the global grid, then the default.
        var grid = ScreenConfig?.Grid
                   ?? appSettingsProvider.Get().Grid
                   ?? DeskCanvas.Core.Models.Settings.Grid.Default;
        return GridMetrics.Resolve(
            grid,
            area?.X ?? 0,
            area?.Y ?? 0,
            area?.Width ?? 1920,
            area?.Height ?? 1080);
    }

    /// <summary>
    /// React to per-screen configuration changes — grid geometry, content scale
    /// or an ownership transfer from a cross-screen drag — by re-applying the
    /// grid-driven size, the content scale and the OS clipping region.
    /// </summary>
    private void OnLayoutDataUpdated(object? sender, ScreensLayout? oldScreens, ScreensLayout newScreens)
    {
        if (tornDown || restoringDisplayMetrics || displayMonitor.IsTopologyChanging || OwningScreen == null) return;
        var config = newScreens.FindById(widgetLayoutProvider.ScreenId);
        var oldConfig = oldScreens?.FindById(widgetLayoutProvider.ScreenId);
        if (config == null) return; // this widget is no longer in the layout

        if (Equals(oldConfig?.Grid, config.Grid) && Equals(oldConfig?.ContentScale, config.ContentScale)
            && oldConfig?.Margin == config.Margin && oldConfig?.Radius == config.Radius)
            return;

        if (oldConfig?.Margin != config.Margin || oldConfig?.Radius != config.Radius)
        {
            Notify(nameof(WidgetMargin));
            UpdateOverlayLayout();
            Notify(nameof(Radius));
            Notify(nameof(InnerRadius));
            Notify(nameof(PillRadius));
            UpdateContentSize();
            ApplyWidgetRegion();
        }

        if (!Equals(oldConfig?.Grid, config.Grid))
        {
            manualSpan ??= (oldConfig?.Grid != null ? ResolveSpanAgainstGrid(oldConfig.Grid) : GetSpan());
            var (columns, rows) = manualSpan.Value;

            SetMinMaxSize(false);
            gridService.SetSize(this, columns, rows);
            SetMinMaxSize(true);
            AfterResize();

            // The grid editor just saved a NEW grid: re-snap to the new cell
            // origin immediately and persist the position (before this fix the
            // widgets only re-snapped on activation, so closing the editor with
            // "完成" appeared to do nothing).
            gridService.SnapPosition(this);
            SaveLayout(StorePosition(widgetLayoutProvider.Get(), Position));
        }

        RefreshScreenStyle();
    }
}
