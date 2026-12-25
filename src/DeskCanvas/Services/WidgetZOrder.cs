using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Avalonia.Controls;
using Avalonia.Threading;
using static Avalonia.Controls.Win32Properties;

namespace DeskCanvas.Services;

/// <summary>
/// Desktop z-order bands, enforced through an Avalonia WndProc hook so that any
/// z-order change (click activation, Alt-Tab, ShowWindow, end of a drag…) ends up
/// in the right band:
///
///     normal application windows   (top)
///     secondary panels             (weather forecast, reminders, folder pop-over…)
///     desktop widget windows       (bottom of the band, above only the desktop)
///
/// Widgets are desktop furniture and must never float above other applications;
/// secondary panels need to stay visible next to their widget, but are "only
/// placed above" the widget band — still below ordinary application windows.
/// Panels anchor above the TOPMOST widget of the band (not just their owner):
/// they are typically larger than their widget and would otherwise slide
/// underneath the neighbouring widgets' cells.
/// </summary>
/// <remarks>
/// The z insertion of a SetWindowPos operation cannot be redirected in flight:
/// the window manager resolves HWND_TOP/HWND_BOTTOM to a concrete window and
/// decides the placement BEFORE sending WM_WINDOWPOSCHANGING, and it ignores
/// rewrites of <c>hwndInsertAfter</c> (only x/y/cx/cy are honoured). Cancelling
/// the operation's z part via SWP_NOZORDER also cannot be used — placement
/// actors verify their outcome and retry, which turns correction into an
/// infinite fight. So the hook lets every placement happen and, on
/// WM_WINDOWPOSCHANGED, re-asserts the band position with one coalesced
/// SetWindowPos whenever the window left its band. The in-band test is
/// "no visible non-widget window below me" — an idempotent predicate, so
/// corrections converge and never fight each other.
///
/// Native OWNERSHIP must be severed for both bands: Avalonia parents every
/// <c>ShowInTaskbar=false</c> window to one shared hidden offscreen window, and
/// popups to their widget (<c>Show(owner)</c>). An owned window can never rest
/// below its owner, so a bottom-pinned widget makes the window manager re-anchor
/// the whole owned group on every correction — and the group's other members
/// land on their own hooks, whose corrections re-anchor the group again: the two
/// bands fight each other forever and the UI thread spins. Widgets and panels
/// therefore drop their owner link and keep their taskbar/Alt-Tab-free behaviour
/// through WS_EX_TOOLWINDOW (which the app also applies on every activation).
/// </remarks>
public static class WidgetZOrder
{
    private const int WM_WINDOWPOSCHANGED = 0x0047;

    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_FRAMECHANGED = 0x0020;
    private const uint SWP_NOOWNERZORDER = 0x0200;
    private const uint GW_HWNDNEXT = 2;
    private const uint GW_HWNDPREV = 3;
    private const uint GW_OWNER = 4;
    private const int GWL_EXSTYLE = -20;
    private const int GWL_HWNDPARENT = -8;
    private const uint EVENT_OBJECT_REORDER = 0x8004;
    private const uint EVENT_SYSTEM_FOREGROUND = 0x0003;
    private const uint OBJID_WINDOW = 0;
    private const uint WINEVENT_OUTOFCONTEXT = 0;
    private const uint WS_EX_TOPMOST = 0x00000008;
    private const uint WS_EX_TOOLWINDOW = 0x00000080;
    private const uint WS_EX_APPWINDOW = 0x00040000;

    private static readonly IntPtr HwndTop = IntPtr.Zero;
    private static readonly IntPtr HwndBottom = new(1);
    private static readonly IntPtr HwndTopmost = new(-1);

    /// <summary>Native handles of the live desktop-widget windows (the bottom band).</summary>
    private static readonly Dictionary<IntPtr, Window> widgetHandles = new();
    private static readonly object gate = new();

    /// <summary>
    /// Watches the desktop shell while the band is alive; see <see cref="EnsureDesktopBarrierWatch"/>.
    /// </summary>
    private static DispatcherTimer? desktopBarrierTimer;
    private static IntPtr desktopReorderHook;
    private static IntPtr desktopForegroundHook;
    private static WinEventDelegate? desktopReorderCallback;
    private static int desktopRecoveryPending;
    private static volatile bool desktopRaised;

    /// <summary>
    /// Pin a desktop-widget window to the bottom band for its whole lifetime:
    /// clicking, activating, dragging or re-showing it keeps it below every other
    /// visible application window (and above only the desktop itself).
    /// Call once the native window exists (Window.Opened).
    /// </summary>
    public static void PinWidgetToBottom(Window window)
    {
        if (!OperatingSystem.IsWindows()) return;
        var hwnd = HwndOf(window);
        if (hwnd == IntPtr.Zero) return;

        window.Closed += (_, _) =>
        {
            lock (gate)
            {
                widgetHandles.Remove(hwnd);
                if (widgetHandles.Count > 0) return;
                desktopBarrierTimer?.Stop();
                desktopBarrierTimer = null;
                if (desktopReorderHook != IntPtr.Zero)
                {
                    UnhookWinEvent(desktopReorderHook);
                    desktopReorderHook = IntPtr.Zero;
                    desktopReorderCallback = null;
                }
                UnhookWinEvent(desktopForegroundHook);
                desktopForegroundHook = IntPtr.Zero;
                desktopRaised = false;
            }
        };

        SeverNativeOwner(window, hwnd);

        lock (gate)
        {
            PruneDeadHandles();
            widgetHandles[hwnd] = window;
        }

        AttachZOrderHook(window, () => ResolveWidgetInsertAfter(hwnd));
        EnsureDesktopBarrierWatch();
    }

    /// <summary>
    /// Pin a secondary panel just above the widget band: above every widget window,
    /// but still below ordinary application windows. Call right after Show(),
    /// before Activate() — the hook then keeps the placement for the panel's
    /// whole lifetime.
    /// </summary>
    /// <remarks>
    /// The panel must NOT be WS_EX_TOPMOST: several popups historically set
    /// Topmost="True" to float over the old unpinned widgets. With the band
    /// enforcement active that turns into a tug-of-war — the hook pulls the
    /// panel into the normal band, Avalonia's property sync pushes it back into
    /// the topmost band, and the UI thread spins forever. Clearing Topmost hands
    /// the panel over to the band mechanism, which keeps it above the widgets.
    /// </remarks>
    public static void PinPanelAboveWidgets(Window window)
    {
        if (!OperatingSystem.IsWindows()) return;
        var hwnd = HwndOf(window);
        if (hwnd == IntPtr.Zero) return;

        window.Topmost = false;
        SeverNativeOwner(window, hwnd);

        AttachZOrderHook(window, () => ResolvePanelInsertAfter(hwnd));
    }

    /// <summary>
    /// Drop the native owner link (Avalonia's shared offscreen parent for
    /// taskbar-less windows, or the owning widget for popups) and pin
    /// WS_EX_TOOLWINDOW so the window stays out of the taskbar and Alt-Tab —
    /// the reason the link existed in the first place. See the type remarks for
    /// why an owned window can never rest in the bottom band.
    /// </summary>
    /// <remarks>
    /// Three rules keep the taskbar button from ever appearing. They are all needed: the shell
    /// decides on a button from the window's <i>live</i> extended style, and we are deliberately
    /// removing the owner link that would otherwise suppress the button for free.
    /// <list type="number">
    /// <item><b>WS_EX_TOOLWINDOW goes on BEFORE the owner link is severed.</b> While the window is
    /// visible, the gap between "unowned" and "tool window" is a taskbar-visible window — Explorer
    /// creates the DeskCanvas taskbar button for it and tears it down a moment later (the brief
    /// taskbar flash when a secondary panel opens).</item>
    /// <item><b>WS_EX_APPWINDOW is cleared at the same time.</b> APPWINDOW outranks TOOLWINDOW, so a
    /// single stale APPWINDOW bit re-enables the button no matter how firmly the tool-window bit is
    /// set — and Avalonia does set it: its style recomputation writes
    /// <c>exStyle |= WS_EX_APPWINDOW</c> whenever the properties it holds say <c>ShowInTaskbar</c>.
    /// Clearing it here (and in the callback below, which runs after every recomputation) makes the
    /// window ineligible instead of merely "usually ineligible".</item>
    /// <item><b>The style change is flushed with SWP_FRAMECHANGED.</b> The window manager caches
    /// extended-style data for an already-visible window, so a bit poked with SetWindowLong may not
    /// reach the state the shell reads until the window is re-evaluated — which is exactly why the
    /// flash was intermittent (it depended on which of the following placements ended up flushing
    /// the change first). SWP_FRAMECHANGED forces that evaluation immediately.</item>
    /// </list>
    /// The tool-window bit is additionally re-asserted through
    /// <see cref="Win32Properties.AddWindowStylesCallback"/>: Avalonia recomputes the whole exStyle
    /// from scratch on every style update (ShowWindow, state changes, transparency switches…) and
    /// would silently drop a bit injected once.
    /// </remarks>
    private static void SeverNativeOwner(Window window, IntPtr hwnd)
    {
        ApplyToolWindowStyle(hwnd);
        SetWindowLongPtr(hwnd, GWL_HWNDPARENT, IntPtr.Zero);

        AddWindowStylesCallback(window, (style, exStyle) =>
            (style, ForceToolWindow(desktopRaised && widgetHandles.ContainsKey(hwnd)
                ? exStyle | WS_EX_TOPMOST : exStyle)));

        SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0,
            SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
    }

    /// <summary>
    /// The exact extended style every band member must carry: WS_EX_TOOLWINDOW set — that is what
    /// keeps the window out of the taskbar and Alt-Tab once its owner link is gone — and
    /// WS_EX_APPWINDOW clear, because APPWINDOW wins over TOOLWINDOW and would bring the very
    /// taskbar button back.
    /// </summary>
    private static uint ForceToolWindow(uint exStyle) =>
        (exStyle | WS_EX_TOOLWINDOW) & ~WS_EX_APPWINDOW;

    /// <summary>Write <see cref="ForceToolWindow"/> back, but only when a bit is actually wrong.</summary>
    private static void ApplyToolWindowStyle(IntPtr hwnd)
    {
        var exStyle = unchecked((uint)GetWindowLong(hwnd, GWL_EXSTYLE));
        var wanted = ForceToolWindow(exStyle);
        if (wanted != exStyle)
            SetWindowLongPtr(hwnd, GWL_EXSTYLE, new IntPtr(unchecked((int)wanted)));
    }

    /// <summary>
    /// Drop an owner link that came back. Band members must be ownerless for their whole lifetime
    /// (see the type remarks), and something re-parenting one is not hypothetical: Avalonia's
    /// <c>UpdateWindowProperties</c> does it on every style recomputation for a
    /// <c>ShowInTaskbar=false</c> window it believes has no parent.
    /// </summary>
    private static void EnsureUnowned(IntPtr hwnd)
    {
        if (GetWindow(hwnd, GW_OWNER) != IntPtr.Zero)
            SetWindowLongPtr(hwnd, GWL_HWNDPARENT, IntPtr.Zero);
    }

    /// <summary>
    /// Insert-after handle that puts a panel directly above the widget band: the first VISIBLE non-topmost window above the topmost widget. Invisible windows
    /// are skipped as anchors (they can sit anywhere in the chain, so the panel
    /// would be parked at a nonsensical spot), topmost-band windows — taskbar,
    /// always-on-top tools — must not become the anchor either (the panel would be
    /// dragged into the topmost band), and the panel's own handle is skipped so the
    /// resolve can never yield <c>SetWindowPos(panel, panel)</c>. When the band
    /// touches the top of the desktop, HWND_TOP puts the panel at the top of the
    /// normal band; when no widget is alive, the panel falls back to the very
    /// bottom.
    /// </summary>
    private static IntPtr ResolvePanelInsertAfter(IntPtr self)
    {
        var topmost = TopmostWidgetHandle();
        if (topmost == null) return ResolveWidgetInsertAfter(self);

        for (var prev = GetWindow(topmost.Value, GW_HWNDPREV);
             prev != IntPtr.Zero;
             prev = GetWindow(prev, GW_HWNDPREV))
        {
            if (prev == self) continue;
            if (!IsWindowVisible(prev) || IsIconic(prev)) continue;
            if (!IsTopmostWindow(prev) && !IsDesktopBackdrop(prev) && !IsDesktopShell(prev)) return prev;
        }

        return HwndTop;
    }

    /// <summary>
    /// The topmost window of the widget band: walk the desktop z-order from the
    /// top and return the first registered widget handle.
    /// </summary>
    private static IntPtr? TopmostWidgetHandle()
    {
        lock (gate)
        {
            PruneDeadHandles();
            for (var hwnd = GetTopWindow(IntPtr.Zero); hwnd != IntPtr.Zero; hwnd = GetWindow(hwnd, GW_HWNDNEXT))
            {
                if (widgetHandles.ContainsKey(hwnd)) return hwnd;
            }
            return null;
        }
    }

    private static void PruneDeadHandles()
    {
        foreach (var hwnd in widgetHandles.Keys.Where(h => !IsWindow(h)).ToArray())
            widgetHandles.Remove(hwnd);
    }

    /// <summary>
    /// Watches for the one z-order change the band cannot absorb on its own: "Show Desktop"
    /// (Win+D, the taskbar's show-desktop button) raises the desktop above every non-topmost
    /// window. Temporarily use the topmost band until an application is activated again.
    /// </summary>
    /// <remarks>
    /// The timer is only a low-frequency fallback for shell builds that do not deliver the event;
    /// normal Win+D recovery is event driven.
    /// </remarks>
    private static void EnsureDesktopBarrierWatch()
    {
        lock (gate)
        {
            if (desktopBarrierTimer is not null) return;
            desktopReorderCallback ??= OnDesktopReorder;
            desktopReorderHook = SetWinEventHook(
                EVENT_OBJECT_REORDER,
                EVENT_OBJECT_REORDER,
                IntPtr.Zero,
                desktopReorderCallback,
                0,
                0,
                WINEVENT_OUTOFCONTEXT);
            desktopForegroundHook = SetWinEventHook(
                EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, IntPtr.Zero,
                desktopReorderCallback, 0, 0, WINEVENT_OUTOFCONTEXT);

            desktopBarrierTimer = new DispatcherTimer(
                TimeSpan.FromMilliseconds(1000),
                DispatcherPriority.Background,
                (_, _) => MaintainWidgetBand());
            desktopBarrierTimer.Start();
            Dispatcher.UIThread.Post(MaintainWidgetBand, DispatcherPriority.Send);
        }
    }

    /// <summary>
    /// Coalesce shell notifications onto the UI thread. Both entering Show Desktop and
    /// activating an application must update the temporary topmost state.
    /// </summary>
    private static void OnDesktopReorder(
        IntPtr hook,
        uint @event,
        IntPtr hwnd,
        int idObject,
        int idChild,
        uint eventThread,
        uint eventTime)
    {
        if (@event == EVENT_OBJECT_REORDER)
        {
            if (idObject != OBJID_WINDOW || idChild != 0) return;
            lock (gate)
            {
                if (!widgetHandles.ContainsKey(hwnd)) return;
            }
        }

        if (Interlocked.Exchange(ref desktopRecoveryPending, 1) != 0) return;
        Dispatcher.UIThread.Post(() =>
        {
            Interlocked.Exchange(ref desktopRecoveryPending, 0);
            MaintainWidgetBand();
        }, DispatcherPriority.Send);
    }

    private static void MaintainWidgetBand()
    {
        var shell = GetShellWindow();
        if (shell == IntPtr.Zero) return;

        IntPtr[] handles;
        lock (gate)
        {
            PruneDeadHandles();
            handles = widgetHandles.Keys.ToArray();
        }

        var foreground = GetForegroundWindow();
        var applicationActive = foreground != IntPtr.Zero
            && !IsDesktopShell(foreground) && !widgetHandles.ContainsKey(foreground)
            && IsWindowVisible(foreground) && !IsIconic(foreground)
            && !IsTopmostWindow(foreground);
        var recover = desktopRaised && !applicationActive;
        foreach (var hwnd in handles)
        {
            if (!applicationActive && IsWindowVisible(hwnd) && !IsAbove(hwnd, shell))
            {
                recover = true;
                break;
            }
        }
        var wasRaised = desktopRaised;
        desktopRaised = recover;
        foreach (var hwnd in handles)
        {
            var window = widgetHandles[hwnd];
            window.Topmost = recover;
            if (!IsWindowVisible(hwnd)) continue;
            if (recover)
            {
                if (!IsTopmostWindow(hwnd) || !IsAbove(hwnd, shell))
                    SetWindowPos(hwnd, HwndTopmost, 0, 0, 0, 0,
                        SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_NOOWNERZORDER);
            }
            else if (wasRaised || IsTopmostWindow(hwnd))
                SetWindowPos(hwnd, ResolveWidgetInsertAfter(hwnd), 0, 0, 0, 0,
                    SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_NOOWNERZORDER);
        }

    }

    private static bool IsAbove(IntPtr hwnd, IntPtr other)
    {
        for (var below = GetWindow(hwnd, GW_HWNDNEXT);
             below != IntPtr.Zero;
             below = GetWindow(below, GW_HWNDNEXT))
        {
            if (below == other) return true;
        }
        return false;
    }

    private static bool IsTopmostWindow(IntPtr hwnd) =>
        (unchecked((uint)GetWindowLong(hwnd, GWL_EXSTYLE)) & WS_EX_TOPMOST) != 0;

    /// <summary>
    /// The desktop surface itself: Progman hosts the wallpaper/icons, WorkerW appears next to
    /// it (wallpaper hosts, live-wallpaper engines). They always sit below the widget band —
    /// they are the desktop, not misplaced windows — so the band predicate skips them.
    /// </summary>
    private static bool IsDesktopShell(IntPtr hwnd)
    {
        var name = new System.Text.StringBuilder(32);
        _ = GetClassName(hwnd, name, 32);
        return name.ToString() is "Progman" or "WorkerW";
    }

    /// <summary>
    /// Third-party desktop backdrop windows that sit immediately above the desktop shell
    /// (<c>Progman</c>/<c>WorkerW</c>) and below ordinary applications — e.g. MyDockFinder's
    /// <c>MyFinderAppDesktopBg</c>, which draws the top menu-bar backdrop across a band
    /// extending below the bar height.
    /// <para>
    /// Lowering a widget with raw <c>HWND_BOTTOM</c> puts it <i>below</i> such a backdrop,
    /// cleanly slicing off the top of any widget overlapping that band; keeping the widget
    /// above the contiguous desktop backdrop prevents the cut while leaving the widget below
    /// every ordinary window and secondary panel.
    /// </para>
    /// </summary>
    private static bool IsDesktopBackdrop(IntPtr hwnd)
    {
        if (IsTopmostWindow(hwnd) || GetWindow(hwnd, GW_OWNER) != IntPtr.Zero) return false;
        var name = new System.Text.StringBuilder(32);
        _ = GetClassName(hwnd, name, 32);
        return name.ToString() is "MyFinderAppDesktopBg";
    }

    /// <summary>
    /// The highest visible <see cref="IsDesktopBackdrop"/> window in the normal band, or
    /// <see cref="IntPtr.Zero"/> when none is present.
    /// <para>
    /// The backdrop is NOT required to be contiguous with the desktop shell: minimized
    /// windows keep <c>WS_VISIBLE</c> and stay in the z-order as off-screen ghost windows
    /// (a 159×27 placeholder at -25600) interleaved between the shell and the backdrop.
    /// The old shell-relative walk stopped at the first such ghost and concluded there was
    /// no backdrop, so widgets were lowered to <c>HWND_BOTTOM</c> underneath MyDockFinder's
    /// top band and had their top sliced off. Scanning the chain from the top for the first
    /// visible, non-minimized backdrop is independent of whatever interleaves below it.
    /// </para>
    /// </summary>
    private static IntPtr TopDesktopBackdrop()
    {
        for (var cur = GetTopWindow(IntPtr.Zero);
             cur != IntPtr.Zero;
             cur = GetWindow(cur, GW_HWNDNEXT))
        {
            if (!IsWindowVisible(cur) || IsIconic(cur) || IsDesktopShell(cur)) continue;
            if (IsDesktopBackdrop(cur)) return cur;
        }
        return IntPtr.Zero;
    }

    /// <summary>
    /// Insert-after handle that puts a widget at the bottom of the widget band while staying
    /// above any contiguous desktop backdrop (<see cref="TopDesktopBackdrop"/>). Falls back to
    /// <c>HWND_BOTTOM</c> when no such backdrop exists.
    /// </summary>
    private static IntPtr ResolveWidgetInsertAfter(IntPtr self)
    {
        var backdrop = TopDesktopBackdrop();
        if (backdrop == IntPtr.Zero) return HwndBottom;

        for (var prev = GetWindow(backdrop, GW_HWNDPREV);
             prev != IntPtr.Zero;
             prev = GetWindow(prev, GW_HWNDPREV))
        {
            if (prev == self) continue;
            // Minimized windows stay WS_VISIBLE in the chain at their off-screen resting
            // position; anchoring on one would be harmless visually but makes the anchor
            // depend on ghost placement. Skip them like invisible windows.
            if (!IsWindowVisible(prev) || IsIconic(prev)) continue;
            if (IsTopmostWindow(prev) || IsDesktopBackdrop(prev) || IsDesktopShell(prev)) continue;
            return prev;
        }

        return HwndTop;
    }

    /// <summary>
    /// Install the z-order enforcement hook on the window and apply the initial
    /// band placement. The hook is a local function (not a lambda): C# 12 still
    /// rejects ref modifiers on lambda parameters, which the Avalonia hook
    /// delegate requires.
    /// </summary>
    private static void AttachZOrderHook(Window window, Func<IntPtr> resolveInsertAfter)
    {
        var hwnd = HwndOf(window);
        var selfPlacement = false;
        var correctionPending = false;

        void PlaceAtTarget()
        {
            correctionPending = false;
            // A correction queued before Win+D must not demote the recovered widget.
            if (desktopRaised) return;
            selfPlacement = true;
            try
            {
                // SWP_NOOWNERZORDER: move this window alone. Without it the z-insertion
                // re-anchors the whole owned group — the open context menu (and its
                // submenus, and any ComboBox dropdown) is pulled down from wherever it
                // floats to directly above this window, which for a bottom-band widget
                // visibly sinks the menu below every other window the moment a band
                // correction runs (e.g. clicking the grid-size stepper resizes the
                // widget). Owned windows must only stay ABOVE their owner, which the
                // downward correction cannot break, so leaving them untouched is safe.
                SetWindowPos(hwnd, resolveInsertAfter(), 0, 0, 0, 0,
                    SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_NOOWNERZORDER);
            }
            finally
            {
                selfPlacement = false;
            }
        }

        /// <summary>
        /// True while the window sits in its band: only widget-band windows, the desktop shell
        /// and contiguous desktop backdrops may be visible below it, and when a contiguous desktop
        /// backdrop is present the window must sit above it.
        /// </summary>
        bool InBand()
        {
            lock (gate) PruneDeadHandles();

            var backdrop = TopDesktopBackdrop();
            var seenBackdropBelow = false;
            for (var below = GetWindow(hwnd, GW_HWNDNEXT);
                 below != IntPtr.Zero;
                 below = GetWindow(below, GW_HWNDNEXT))
            {
                if (!IsWindowVisible(below)) continue;
                // Minimized application windows remain visible in the chain at their
                // off-screen ghost position; they do not cover the widget, so they are
                // not band violations (counting them made every correction re-fire).
                if (IsIconic(below)) continue;
                if (below == backdrop)
                {
                    seenBackdropBelow = true;
                    continue;
                }
                bool isBandMember;
                lock (gate) isBandMember = widgetHandles.ContainsKey(below);
                // The desktop itself (Progman / the wallpaper WorkerW) legitimately sits below
                // the whole band — it is the desktop the band is "above only" of, not a
                // misplaced window. Counting it as a violation made the predicate unsatisfiable
                // for the bottom-most widget: every placement then fired a correction that
                // could never settle, and a display-change placement storm turned that into
                // an endless correction cycle that spun the UI thread (the topology-change
                // hang). Exempting the desktop makes the predicate converge at the bottom.
                if (!isBandMember && !IsDesktopShell(below) && !IsDesktopBackdrop(below)) return false;
            }
            return backdrop == IntPtr.Zero || seenBackdropBelow;
        }

        IntPtr Hook(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg != WM_WINDOWPOSCHANGED || selfPlacement) return IntPtr.Zero;

            // Self-healing taskbar guard. Every show, activation, state or transparency change
            // lands here, and any of them can be preceded by an Avalonia style recomputation that
            // wrote WS_EX_APPWINDOW back in (see SeverNativeOwner) — the shell reads the live
            // style, so the window must not be left eligible even for one placement. One
            // GetWindowLong in the common case; the write only happens when a bit is wrong.
            ApplyToolWindowStyle(hwnd);

            // ...and the owner link, for the other half of the same problem: Avalonia's
            // UpdateWindowProperties re-parents an ownerless ShowInTaskbar=false window back onto
            // its shared offscreen window on every style recomputation, which silently undoes the
            // severing the band depends on. Setting and clearing an owner on a visible window also
            // makes the shell re-evaluate the window's taskbar presence, so this is a second route
            // by which the button used to come back. Re-severed whenever one reappears; the check
            // itself is a single GetWindow.
            EnsureUnowned(hwnd);

            // Win+D is handled by the event hook above. While Show Desktop is active the
            // widget must not run its normal HWND_BOTTOM correction, which would immediately
            // undo the placement above the desktop and recreate the hidden state.
            if (desktopRaised) return IntPtr.Zero;

            // The flags cannot be trusted as a "no z-change happened" shortcut:
            // system-initiated owned-group maintenance moves windows while carrying
            // SWP_NOZORDER, so a band violation must be detected by looking at the
            // actual chain. InBand is an idempotent chain walk — cheap enough to
            // run on every placement of the window.
            if (InBand()) return IntPtr.Zero;

            if (!correctionPending)
            {
                correctionPending = true;
                Dispatcher.UIThread.Post(PlaceAtTarget, DispatcherPriority.Send);
            }
            return IntPtr.Zero;
        }

        Win32Properties.AddWndProcHookCallback(window, Hook);
        PlaceAtTarget();
    }

    private static IntPtr HwndOf(Window window) =>
        window.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint flags);

    [DllImport("user32.dll")]
    private static extern IntPtr GetTopWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetShellWindow();

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hwnd);

    private delegate void WinEventDelegate(
        IntPtr hook,
        uint @event,
        IntPtr hwnd,
        int idObject,
        int idChild,
        uint eventThread,
        uint eventTime);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWinEventHook(
        uint eventMin,
        uint eventMax,
        IntPtr hmodWinEventProc,
        WinEventDelegate lpfnWinEventProc,
        uint idProcess,
        uint idThread,
        uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnhookWinEvent(IntPtr hWinEventHook);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr hWnd, uint cmd);

    [DllImport("user32.dll")]
    private static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hWnd, System.Text.StringBuilder name, int maxCount);

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtr", SetLastError = true)]
    private static extern IntPtr SetWindowLongPtr64(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [DllImport("user32.dll", EntryPoint = "SetWindowLong", SetLastError = true)]
    private static extern int SetWindowLong32(IntPtr hWnd, int nIndex, int dwNewLong);

    /// <summary>SetWindowLongPtr that falls back to SetWindowLong on 32-bit.</summary>
    private static IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong) =>
        IntPtr.Size == 8
            ? SetWindowLongPtr64(hWnd, nIndex, dwNewLong)
            : new IntPtr(SetWindowLong32(hWnd, nIndex, unchecked((int)dwNewLong.ToInt64())));
}
