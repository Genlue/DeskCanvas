using System;

namespace DeskCanvas.Services.GlassCapture;

/// <summary>
/// Translates a region of the virtual desktop into the coordinate space a capture session works
/// in, and back.
/// <para>
/// <b>One desktop-local space.</b> Every rectangle the glass capture layer exchanges is expressed
/// in <i>desktop-local</i> physical pixels: (0,0) is the top-left corner of the virtual desktop,
/// never the Win32 virtual-screen origin. Glass frames already use this space
/// (<c>GlassSamplingOrigin.FrameDesktopGeometry</c> subtracts the desktop origin from
/// <c>PointToScreen</c>), and the shader maps a card pixel with
/// <c>baseCoord = (srcOrigin + p) * srcScale</c>. Raw Win32 coordinates are shifted whenever a
/// monitor sits left of or above the primary display (<c>SM_XVIRTUALSCREEN</c>/<c>SM_YVIRTUALSCREEN</c>
/// is then negative); mixing the two spaces put every sample off by the virtual-screen origin on
/// such multi-monitor layouts. Every Win32 call that expects absolute virtual-screen coordinates
/// therefore converts here, and every rectangle that leaves this layer is desktop-local.
/// </para>
/// <para>
/// A Windows.Graphics.Capture session is created for <b>one</b> item — one monitor or one window —
/// and its frames are in that item's local pixels. Everything that crosses that boundary goes
/// through here, so the two spaces can never be confused: <c>localBox</c> is what the session is
/// asked to keep, and <c>effectiveVirtual</c> is where that box actually sits on the desktop
/// (after clamping at the monitor edges).
/// </para>
/// </summary>
internal static class CaptureSpace
{
    /// <summary>
    /// The whole virtual desktop in desktop-local physical pixels — always anchored at (0,0).
    /// The DPI context is pinned to per-monitor-v2 for the call: this runs on worker threads
    /// (capture, atlas builds) whose default awareness virtualises the metrics — a 2560×1440
    /// desktop then reads as 1920×1080, clipping a full-desktop capture and making every region
    /// in the wrong coordinate space.
    /// </summary>
    public static CaptureRect VirtualScreen()
    {
        var previous = NativeMethods.SetThreadDpiAwarenessContext(NativeMethods.DpiAwarenessPerMonitorV2);
        try
        {
            return CaptureRect.FromSize(0, 0,
                NativeMethods.GetSystemMetrics(NativeMethods.SmCxVirtualScreen),
                NativeMethods.GetSystemMetrics(NativeMethods.SmCyVirtualScreen));
        }
        finally
        {
            NativeMethods.SetThreadDpiAwarenessContext(previous);
        }
    }

    /// <summary>
    /// The Win32 virtual-screen origin in physical pixels — usually (0,0), negative when a
    /// monitor is arranged left of or above the primary display. Desktop-local coordinates are
    /// these coordinates with the origin subtracted. DPI-pinned like <see cref="VirtualScreen"/>.
    /// </summary>
    public static (int X, int Y) VirtualOrigin()
    {
        var previous = NativeMethods.SetThreadDpiAwarenessContext(NativeMethods.DpiAwarenessPerMonitorV2);
        try
        {
            return OriginMetrics();
        }
        finally
        {
            NativeMethods.SetThreadDpiAwarenessContext(previous);
        }
    }

    private static (int X, int Y) OriginMetrics() => (
        NativeMethods.GetSystemMetrics(NativeMethods.SmXVirtualScreen),
        NativeMethods.GetSystemMetrics(NativeMethods.SmYVirtualScreen));

    /// <summary>Convert an absolute Win32 virtual-screen rectangle to desktop-local pixels.</summary>
    public static CaptureRect FromAbsolute(int left, int top, int right, int bottom)
    {
        var (originX, originY) = VirtualOrigin();
        return new CaptureRect(left - originX, top - originY, right - originX, bottom - originY);
    }

    /// <summary>Convert a desktop-local rectangle back to absolute Win32 virtual-screen pixels.</summary>
    public static CaptureRect ToAbsolute(CaptureRect desktopLocal)
    {
        if (desktopLocal.IsEmpty) return desktopLocal;
        var (originX, originY) = VirtualOrigin();
        return desktopLocal.Offset(originX, originY);
    }

    /// <summary>The monitor's bounds in desktop-local physical pixels.</summary>
    public static CaptureRect MonitorBounds(IntPtr monitor)
    {
        // GetMonitorInfo returns coordinates in the calling thread's DPI context: on a secondary
        // monitor with a different scaling a virtualising worker thread gets scaled rectangles,
        // which would clip the capture box to the wrong pixels and shift every sample.
        var previous = NativeMethods.SetThreadDpiAwarenessContext(NativeMethods.DpiAwarenessPerMonitorV2);
        try
        {
            var info = new NativeMethods.MonitorInfo
            {
                Size = System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.MonitorInfo>()
            };
            if (monitor == IntPtr.Zero || !NativeMethods.GetMonitorInfo(monitor, ref info)) return default;
            var (originX, originY) = OriginMetrics();
            return new CaptureRect(
                info.Monitor.Left - originX, info.Monitor.Top - originY,
                info.Monitor.Right - originX, info.Monitor.Bottom - originY);
        }
        finally
        {
            NativeMethods.SetThreadDpiAwarenessContext(previous);
        }
    }

    /// <summary>The monitor a desktop-local rectangle's centre lands on (never null for a non-empty rect).</summary>
    public static IntPtr MonitorOf(CaptureRect region)
    {
        var previous = NativeMethods.SetThreadDpiAwarenessContext(NativeMethods.DpiAwarenessPerMonitorV2);
        try
        {
            // MonitorFromPoint takes absolute virtual-screen coordinates, not desktop-local ones.
            var (originX, originY) = OriginMetrics();
            var centre = new NativeMethods.Point(
                (region.Left + region.Right) / 2 + originX,
                (region.Top + region.Bottom) / 2 + originY);
            return NativeMethods.MonitorFromPoint(centre, NativeMethods.MonitorDefaultToNearest);
        }
        finally
        {
            NativeMethods.SetThreadDpiAwarenessContext(previous);
        }
    }

    /// <summary>
    /// Clip <paramref name="virtualRegion"/> (desktop-local) to the monitor under its centre and
    /// express it in that monitor's local pixels.
    /// </summary>
    /// <returns>False when the region is unusable (empty, or entirely outside the monitor).</returns>
    public static bool RegionToLocal(CaptureRect virtualRegion, out IntPtr monitor, out CaptureRect localBox,
        out CaptureRect effectiveVirtual)
    {
        monitor = MonitorOf(virtualRegion);
        localBox = default;
        effectiveVirtual = default;
        if (monitor == IntPtr.Zero) return false;

        var bounds = MonitorBounds(monitor);
        if (bounds.IsEmpty) return false;

        localBox = new CaptureRect(
            Math.Max(0, virtualRegion.Left - bounds.Left),
            Math.Max(0, virtualRegion.Top - bounds.Top),
            Math.Min(bounds.Width, virtualRegion.Right - bounds.Left),
            Math.Min(bounds.Height, virtualRegion.Bottom - bounds.Top));
        if (localBox.IsEmpty) return false;

        effectiveVirtual = localBox.Offset(bounds.Left, bounds.Top);
        return true;
    }
}
