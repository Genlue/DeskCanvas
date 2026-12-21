using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using Microsoft.Win32;
using SkiaSharp;
using DeskCanvas.Core.Models.Settings;
using DeskCanvas.Services.GlassCapture;
using DeskCanvas.Views.Controls;

namespace DeskCanvas.Services;

/// <summary>
/// Captures the live desktop wallpaper — exactly what the user sees behind the widgets —
/// including animated wallpapers.
/// <para>
/// A static wallpaper is painted by <c>Progman</c>, so <c>PrintWindow(Progman)</c> is enough.
/// Every wallpaper <i>engine</i> instead reparents its own render window into a <c>WorkerW</c>
/// that sits between the desktop icons and the wallpaper: Wallpaper Engine in its default
/// "desktop" mode does this, and its frames never reach Progman at all. The host is located the
/// documented way — the wallpaper <c>WorkerW</c> is the top-level <c>WorkerW</c> that follows the
/// one owning <c>SHELLDLL_DefView</c> — and the first candidate that yields a plausible
/// wallpaper is remembered, so the source only has to be resolved once.
/// </para>
/// <para>
/// When <i>no</i> host can be printed — UIPI refuses every cross-process <c>PrintWindow</c>
/// because the shell or the wallpaper engine runs at a higher integrity level — this returns
/// <c>null</c> and the sampler uses the wallpaper image itself. It never substitutes a screen
/// BitBlt: the screen is the composited desktop (other windows, desktop icons), not the wallpaper.
/// </para>
/// </summary>
public static class DesktopCapturer
{
    private const uint PwRenderFullContent = 0x00000002;

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    /// <summary>
    /// <c>DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2</c>. Set on the capturing thread so the
    /// virtual-desktop metrics and the BitBlt agree on physical pixels — see
    /// <see cref="CaptureScreenSnapshot"/>.
    /// </summary>
    private static readonly IntPtr DpiAwarenessPerMonitorV2 = new(-4);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr extraData);

    [DllImport("user32.dll")]
    private static extern bool EnumChildWindows(IntPtr parent, EnumWindowsProc callback, IntPtr extraData);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hwnd);



    [DllImport("user32.dll")]
    private static extern bool IsWindow(IntPtr hwnd);

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowRect
    {
        public int Left, Top, Right, Bottom;
    }

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd, out WindowRect rect);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hwnd, StringBuilder buffer, int maxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindow(string? className, string? windowName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string? className, string? windowName);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr GetDC(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hwnd, IntPtr hdc);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern IntPtr CreateCompatibleDC(IntPtr hdc);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern IntPtr CreateCompatibleBitmap(IntPtr hdc, int width, int height);

    [DllImport("gdi32.dll")]
    private static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr obj);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern int GetDIBits(IntPtr hdc, IntPtr hbmp, uint start, uint lines,
        IntPtr bits, ref BitmapInfo info, uint usage);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern bool BitBlt(IntPtr destination, int x, int y, int width, int height,
        IntPtr source, int sourceX, int sourceY, uint rop);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowDisplayAffinity(IntPtr hwnd, uint affinity);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetWindowDisplayAffinity(IntPtr hwnd, out uint affinity);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr hwnd, uint command);

    /// <summary>GW_HWNDPREV: the window immediately <b>above</b> this one in z-order.</summary>
    private const uint GwHwndPrev = 0x0003;

    /// <summary>
    /// Safety stop for the z-order walk. A top-level chain is a few dozen windows long; anything
    /// near this bound means the handle we started from was not in the chain at all.
    /// </summary>
    private const int MaxZOrderWalk = 512;

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr extraData);

    // SM_* virtual desktop metrics (physical pixels; the process is DPI aware).
    private const int SmXVirtualScreen = 76, SmYVirtualScreen = 77, SmCXVirtualScreen = 78, SmCYVirtualScreen = 79;

    /// <summary>BitBlt raster op that copies the source pixels verbatim.</summary>
    private const uint SrcCopy = 0x00CC0020;

    /// <summary>WDA_NONE: the window appears in captures again (the default affinity).</summary>
    private const uint WdaNone = 0x00000000;

    /// <summary>
    /// WDA_EXCLUDEFROMCAPTURE (Windows 10 2004+): the window is omitted from every capture
    /// source at the DWM level — capture reads show the pixels behind it instead.
    /// </summary>
    private const uint WdaExcludeFromCapture = 0x00000011;

    /// <summary>
    /// Amortization window of the capture-affinity pass: a window created moments ago is
    /// excluded by the next pass, so the steady state costs no enumeration per capture.
    /// </summary>
    private const int ExclusionPassIntervalMs = 250;

    /// <summary>
    /// Capture-source override for diagnostics and support: <c>screen</c> pins the screen source
    /// (so that path can be exercised even where window printing works). Unset — the only
    /// production setting — never samples the screen; see <see cref="CaptureBitmap"/>.
    /// </summary>
    private static readonly string? CaptureOverride =
        Environment.GetEnvironmentVariable("DESKCANVAS_GLASS_CAPTURE")?.Trim().ToLowerInvariant();

    /// <summary>
    /// <c>DESKCANVAS_GLASS_CAPTURABLE=1</c> keeps this process's windows inside screen captures.
    /// A diagnostics switch only: it makes the overlay visible in screenshots at the cost of the
    /// self-sampling feedback the capture affinity normally prevents.
    /// </summary>
    private static readonly bool StayCapturable =
        Environment.GetEnvironmentVariable("DESKCANVAS_GLASS_CAPTURABLE") == "1";

    /// <summary>
    /// 1 while captures come from the screen BitBlt instead of a wallpaper host window — pinned by
    /// <c>DESKCANVAS_GLASS_CAPTURE=screen</c> for diagnostics only. UIPI no longer switches the
    /// source: a screen frame is the composited desktop, not the wallpaper (see
    /// <see cref="CaptureBitmap"/>).
    /// </summary>
    private static int screenFallback = CaptureOverride == "screen" ? 1 : 0;

    /// <summary>Tick of the last capture-affinity pass; see <see cref="EnsureCaptureVisibilityExclusion"/>.</summary>
    private static long lastExclusionPassAt;

    /// <summary>
    /// The window the current affinity pass was computed for (0 = "exclude everything of ours").
    /// A different sampler must take effect immediately instead of waiting out the throttle: the
    /// caller just opened its overlay and is about to draw the frame built from this capture.
    /// </summary>
    private static IntPtr lastExclusionSampler;

    /// <summary>
    /// Sampler whose own affinity has already been set. Separate from
    /// <see cref="lastExclusionSampler"/> because that one is only written by the throttled
    /// enumeration pass, while the sampler's own exclusion must land on the very first capture —
    /// the one the open animation draws.
    /// </summary>
    private static IntPtr affinitySampler;

    /// <summary>Last "excluded:included:mode" signature written to the trace.</summary>
    private static string lastExclusionSignature = string.Empty;

    /// <summary>1 once <see cref="EnsureCaptureVisibilityExclusion"/> actually excluded a window.</summary>
    private static int exclusionApplied;

    /// <summary>
    /// Win32 error of the most recent PrintWindow refusal (0 when the last print succeeded).
    /// 5 (ERROR_ACCESS_DENIED) is the UIPI signature of a host at a higher integrity level; a
    /// transient refusal (err 87 and friends) must NOT latch the capture source, because the window
    /// path retries those and wallpaper-only content is the only content the material wants.
    /// </summary>
    private static int lastPrintError;

    /// <summary>Capture outcomes already written to the trace, so a novel one is never dropped.</summary>
    private static readonly HashSet<string> seenCaptureTraces = new();

    private static long lastCaptureTraceAt;

    /// <summary>
    /// How long a already-seen outcome may be repeated in the trace.
    /// </summary>
    private const int CaptureTraceRepeatMs = 5000;

    /// <summary>
    /// Record how a capture died, in the glass trace. Without this a dead capture is invisible:
    /// <see cref="CaptureWindow"/>'s exception only reached <c>Debug.WriteLine</c>, and the slow
    /// path quietly skips a candidate it rejects — so "captured but not a wallpaper" and "the
    /// capture call itself failed" both surfaced as one bare <c>wallpaper capture failed</c> line
    /// with no HWND, no stage and no reason, which is not diagnosable from a user's report.
    /// <para>
    /// <paramref name="key"/> is what deduplicates; <paramref name="message"/> is what is written.
    /// Throttling on the message alone does not work here: a single failed resolution walks the
    /// candidate list, so the messages <i>alternate</i> and every one of them looks new — that
    /// filled 1216 of the trace's 2400 lines in one run. A novel key is still written immediately,
    /// so the first occurrence of any new failure mode is never lost.
    /// </para>
    /// </summary>
    private static void TraceCapture(string key, string message)
    {
        var now = Environment.TickCount64;
        var novel = seenCaptureTraces.Add(key);
        if (!novel && now - lastCaptureTraceAt < CaptureTraceRepeatMs) return;
        lastCaptureTraceAt = now;
        GlassDiagnostics.Event("[capture] " + message);
    }

    /// <summary>Which window the current capture comes from — surfaced for diagnostics.</summary>
    public static string CaptureSourceDescription
    {
        get
        {
            if (ScreenFallbackActive) return "screen BitBlt (diagnostic override — not the wallpaper)";
            return WallpaperBackdrop.HostDescription;
        }
    }

    /// <summary>
    /// True while captures come from the screen instead of a wallpaper host window — pinned by the
    /// <c>DESKCANVAS_GLASS_CAPTURE=screen</c> diagnostic override only. Material-visible in that
    /// the sampled content is the composited desktop (windows, icons) rather than the wallpaper.
    /// </summary>
    public static bool ScreenFallbackActive => Volatile.Read(ref screenFallback) == 1;

    public static SKBitmap? CaptureBitmap() => CaptureBitmap(out _);

    /// <summary>
    /// Capture the resolved wallpaper host, or <c>null</c> when nothing usable was captured.
    /// <paramref name="flat"/> is true when a frame came back but is one uniform colour — the
    /// transiently empty surface <c>PrintWindow</c> hands out while the host re-composites. The
    /// caller masks it with the previous frame instead of re-resolving here: falling through to
    /// the next source on every flat frame would flip a genuinely dark animated scene back to
    /// Progman, a visible jump the fast path exists to avoid.
    /// <para>
    /// When every candidate is refused with ERROR_ACCESS_DENIED — UIPI against a shell at a higher
    /// integrity level — the result is <c>null</c>, and the caller samples the wallpaper image
    /// itself (<see cref="LiquidGlassWallpaper"/>'s file fallback). It deliberately does not switch
    /// to a screen BitBlt: that frame is the composited desktop, i.e. whatever windows happen to be
    /// behind the widget plus the desktop icons, which is the wrong sampling object for glass that
    /// is supposed to sit on the wallpaper.
    /// </para>
    /// </summary>
    /// <param name="reuse">
    /// Optional bitmap to capture into instead of allocating a new one; it must already be the
    /// virtual-screen size (verified below) and is never disposed here. The identity probe uses
    /// this so its steady state — the same unchanged desktop captured over and over — costs no
    /// allocation. A successful capture hands the buffer to the caller; a failure leaves it
    /// untouched for the next attempt.
    /// </param>
    public static SKBitmap? CaptureBitmap(out bool flat, SKBitmap? reuse = null) =>
        CaptureBitmap(out flat, out _, out _, freshOnly: false, out _, reuse);

    /// <summary>
    /// Capture the wallpaper behind <paramref name="interest"/> (virtual-desktop physical pixels)
    /// through the shared <see cref="WallpaperBackdropSource"/> chain.
    /// <para>
    /// The chain — capture the wallpaper host window, else the static wallpaper image, else nothing —
    /// lives in <see cref="WallpaperBackdropSource"/>; this method is the adapter that keeps the
    /// sampler's historic contract (a bitmap plus a "flat frame" flag) while adding the piece the
    /// region-limited capture needs: <paramref name="region"/>, where that bitmap's (0,0) sits on
    /// the desktop.
    /// </para>
    /// <para>
    /// The returned bitmap is <b>region-sized</b>, not desktop-sized. Callers that place it in
    /// desktop coordinates must use <paramref name="region"/> as the origin — see
    /// <see cref="WallpaperSnapshot.FromBitmap(byte[]?, SKColor, SKBitmap?, string, bool, bool, int, int)"/>.
    /// </para>
    /// </summary>
    /// <param name="flat">True when the frame came back as one uniform colour (a host that is
    /// mid-recomposite). The caller masks it with the previous frame instead of publishing it.</param>
    /// <param name="region">Desktop-space origin and size of the returned bitmap.</param>
    /// <param name="pooled">True when the returned bitmap is rented from
    /// <see cref="PatchBitmapPool"/>: the caller must publish it through a pooled snapshot lease (or
    /// release it with <see cref="PatchBitmapPool.Release"/>) instead of disposing it, and it must
    /// stay writable — a pooled buffer is rewritten on every rent.</param>
    internal static SKBitmap? CaptureBitmap(out bool flat, out CaptureRect region, out bool unchanged,
        bool freshOnly, out bool pooled, SKBitmap? reuse = null, bool fullDesktop = false)
    {
        flat = false;
        region = default;
        unchanged = false;
        pooled = false;

        // Static material and the live drag freeze sample one screen-anchored frame of the whole
        // desktop; live sampling over a moving wallpaper or a screen overlay keeps the union of
        // the glass footprints so a per-frame readback stays small.
        var interest = fullDesktop ? GlassInterest.VirtualScreen : GlassInterest.SamplingRegion();
        if (interest.IsEmpty) return null;

        // Screen capture stays a pinned diagnostic source only (DESKCANVAS_GLASS_CAPTURE=screen): a
        // screen frame is the composited desktop — every window and every desktop icon — and the
        // material is defined as glass over the *wallpaper*, so it can never be the automatic
        // answer to "the host would not print".
        if (ScreenFallbackActive)
        {
            var screen = TryScreenCapture(interest.Width, interest.Height, reuse);
            if (screen == null) return null;
            if (!LooksLikeWallpaper(screen)) flat = true;
            else screen.SetImmutable();

            // The diagnostic source reads the virtual desktop from its top-left corner, which is
            // (0,0) in the glass layer's desktop-local coordinate space.
            region = CaptureRect.FromSize(0, 0, interest.Width, interest.Height);
            return screen;
        }

        var frame = WallpaperBackdrop.Acquire(interest, freshOnly);

        // The live sampler's probe only needs pixels when they changed; "nothing new" is a fact the
        // caller reports as Unchanged, not a capture failure.
        if (frame.IsCurrent)
        {
            unchanged = true;
            return null;
        }

        if (!frame.HasPixels || frame.Bitmap == null) return null;

        pooled = frame.Pooled;

        if (!LooksLikeWallpaper(frame.Bitmap))
        {
            // A frame came back but shows nothing (a uniform or pure-black surface — including the
            // empty one a host hands out while it re-composites). Reporting it as flat is what lets
            // the caller mask it instead of publishing a blank card.
            flat = true;
            return frame.Bitmap;
        }

        // A pooled patch must stay writable: it is handed out again on the next rent, and an
        // immutable SKBitmap can never be written. Its generation id is bumped in CopyLatest instead,
        // which is what Skia's caches key on.
        if (!pooled) frame.Bitmap.SetImmutable();
        region = CaptureRect.FromSize(frame.OriginX, frame.OriginY, frame.Bitmap.Width, frame.Bitmap.Height);
        return frame.Bitmap;
    }

    /// <summary>The shared wallpaper backdrop chain (created on first use).</summary>
    internal static WallpaperBackdropSource WallpaperBackdrop { get; } = new();

    /// <summary>
    /// Drop the remembered host so the next capture re-discovers it from scratch. Called when the
    /// remembered window keeps producing unusable frames: it either died without its handle going
    /// invalid or a genuinely uniform wallpaper took over, and in both cases trusting it again
    /// needs full validation.
    /// <para>
    /// Discovery is throttled inside the chain (<see cref="WallpaperBackdropSource.DiscoveryIntervalMs"/>),
    /// so this only marks it dirty — it does not force an enumeration on the next capture, which is
    /// what keeps a persistently broken host from costing a window walk per round.
    /// </para>
    /// </summary>
    public static void ForgetResolvedHost()
    {
        WallpaperBackdrop.InvalidateStatic();

        // Full re-validation includes the capture source itself: drop back to the window path
        // (the next capture re-discovers it).
        LeaveScreenFallback();
    }

    /// <summary>
    /// Re-arm host capture after a refusal latch, without forgetting the host. Called on events that
    /// can legitimately change the answer — a wallpaper change, a display change, a fresh settle
    /// window — so a session that was fixed recovers on the next round instead of after the retry
    /// delay.
    /// </summary>
    internal static void ClearHostBlock() => WallpaperBackdrop.InvalidateStatic();

    /// <summary>
    /// True while the capture chain has no live source — the glass is sampling the static wallpaper
    /// image (or nothing), so a probe at the configured rate is pure churn until an event re-arms it.
    /// This replaces the old UIPI latch: the chain now degrades source-by-source instead of refusing
    /// outright, so "blocked" is simply "the window capture has never produced a frame".
    /// </summary>
    internal static bool HostBlocked => !WallpaperBackdrop.WindowChainLive;

    /// <summary>The host the current capture comes from, for cross-checking capture coherence.</summary>
    public static IntPtr ResolvedHost => WallpaperBackdrop.Host;

    /// <summary>Human-readable description of the current capture source (diagnostics).</summary>
    public static string CaptureSourceDetail => WallpaperBackdrop.HostDescription;

    /// <summary>
    /// Sample a coarse grid of the bitmap as RGB ints, as the validity check uses. Cheap enough to
    /// run once per sampled frame; the identity probe samples a finer grid with explicit
    /// <paramref name="columns"/> / <paramref name="rows"/>.
    /// </summary>
    public static int[] SampleGrid(SKBitmap bmp, int columns = 16, int rows = 9)
    {
        var stepX = Math.Max(1, bmp.Width / columns);
        var stepY = Math.Max(1, bmp.Height / rows);
        var cols = Math.Max(1, (bmp.Width + stepX - 1) / stepX);
        var gridRows = Math.Max(1, (bmp.Height + stepY - 1) / stepY);
        var samples = new int[gridRows * cols];
        var index = 0;
        for (var y = stepY / 2; y < bmp.Height; y += stepY)
        for (var x = stepX / 2; x < bmp.Width; x += stepX)
        {
            var c = bmp.GetPixel(x, y);
            samples[index++] = (c.Red << 16) | (c.Green << 8) | c.Blue;
        }
        return samples;
    }

    /// <summary>
    /// True when a frame replaced nearly everything the last accepted one showed. Real wallpaper
    /// content never does that between two rounds; what does is the MPO overlay transition —
    /// while the wallpaper's hardware plane is promoted or demoted, PrintWindow reads the bare
    /// redirection surface: the desktop colour, sometimes with slivers of real content. Such a
    /// frame is unusable no matter how non-uniform it is.
    /// </summary>
    public static bool IsWildJump(int[] samples, int[] previous)
    {
        if (samples.Length != previous.Length || samples.Length == 0) return false;
        var changed = 0;
        for (var i = 0; i < samples.Length; i++)
        {
            var a = samples[i];
            var b = previous[i];
            var dr = Math.Abs(((a >> 16) & 255) - ((b >> 16) & 255));
            var dg = Math.Abs(((a >> 8) & 255) - ((b >> 8) & 255));
            var db = Math.Abs((a & 255) - (b & 255));
            if ((dr + dg + db) / 3 >= 35) changed++;
        }
        return changed >= samples.Length * 0.85;
    }

    /// <summary>Encode a one-off capture as PNG (diagnostics only).</summary>
    public static byte[] Capture()
    {
        using var bmp = CaptureBitmap(out _);
        if (bmp == null) return [];
        using var img = SKImage.FromBitmap(bmp);
        using var data = img.Encode(SKEncodedImageFormat.Png, 90);
        return data.ToArray();
    }

    private static string ClassNameOf(IntPtr hwnd)
    {
        var buffer = new StringBuilder(256);
        GetClassName(hwnd, buffer, buffer.Capacity);
        return buffer.ToString();
    }

    internal static SKBitmap? CaptureWindow(IntPtr hwnd, int width, int height, SKBitmap? reuse = null)
    {
        var screenDc = GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero)
        {
            var err = Marshal.GetLastWin32Error();
            TraceCapture($"getdc:{err}", $"GetDC(screen) failed (err {err}) — no capture possible");
            return null;
        }
        var memDc = CreateCompatibleDC(screenDc);
        var bitmap = CreateCompatibleBitmap(screenDc, width, height);
        if (memDc == IntPtr.Zero || bitmap == IntPtr.Zero)
        {
            // A GDI failure here is silent otherwise: SelectObject on a null DC, PrintWindow fails,
            // and the caller only ever sees "the capture failed".
            var err = Marshal.GetLastWin32Error();
            TraceCapture($"gdi:{err}", $"CreateCompatibleDC/Bitmap failed for {ClassNameOf(hwnd)} " +
                         $"{width}x{height} (memDc=0x{memDc:X} bmp=0x{bitmap:X} err {err})");
            if (bitmap != IntPtr.Zero) DeleteObject(bitmap);
            if (memDc != IntPtr.Zero) DeleteDC(memDc);
            ReleaseDC(IntPtr.Zero, screenDc);
            return null;
        }
        var previous = SelectObject(memDc, bitmap);
        try
        {
            // Windows refuses this outright when it cannot reach the window (UIPI against a
            // higher-integrity host) and otherwise hands back a frame that may have nothing drawn
            // on it — the two are indistinguishable to the caller without this. The last error is
            // cleared first: PrintWindow does not set it on every failure, and a stale 5 from an
            // unrelated call would latch the capture source as UIPI-blocked.
            Marshal.SetLastPInvokeError(0);
            if (!PrintWindow(hwnd, memDc, PwRenderFullContent))
            {
                var err = Marshal.GetLastWin32Error();
                Volatile.Write(ref lastPrintError, err);
                var hint = err == 5
                    ? " — ERROR_ACCESS_DENIED: the window belongs to a process at a HIGHER integrity " +
                      "level (an elevated shell), so UIPI blocks the cross-process print. The glass " +
                      "then samples the wallpaper image itself (never the screen)."
                    : "";
                TraceCapture($"printwindow:{ClassNameOf(hwnd)}:{err}",
                    $"{ClassNameOf(hwnd)}: PrintWindow(PW_RENDERFULLCONTENT) returned false (err {err}){hint}");
                return null;
            }
            Volatile.Write(ref lastPrintError, 0);
            return ReadBitmap(memDc, bitmap, width, height, reuse);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Wallpaper capture failed for {ClassNameOf(hwnd)}: {ex.Message}");
            TraceCapture($"throw:{ClassNameOf(hwnd)}:{ex.GetType().Name}",
                $"{ClassNameOf(hwnd)}: {ex.GetType().Name}: {ex.Message}");
            return null;
        }
        finally
        {
            SelectObject(memDc, previous);
            DeleteObject(bitmap);
            DeleteDC(memDc);
            ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    /// <summary>
    /// Capture the composited virtual desktop as a glass source — the 聚焦搜索 pipeline.
    /// <para>
    /// Deliberately different from <see cref="Get"/>: that one answers "what wallpaper is under the
    /// card", this one answers "what is actually on screen behind the card". A Spotlight-style
    /// overlay floats over real window content, so refracting the wallpaper would show a desktop
    /// that is not there.
    /// </para>
    /// <para>
    /// <paramref name="excludeWindow"/> is the overlay that will sample this frame: it — and any of
    /// our windows drawn above it — is excluded from the capture so the glass cannot feed back a
    /// copy of itself (<see cref="EnsureCaptureVisibilityExclusion"/>). Everything else, including
    /// this process's own panels and widgets <i>behind</i> the overlay, stays in the frame: that is
    /// the screen the user is looking at.
    /// </para>
    /// <para>
    /// Same virtual-desktop geometry as the wallpaper captures: the bitmap is the desktop at
    /// physical pixels from <c>(SM_XVIRTUALSCREEN, SM_YVIRTUALSCREEN)</c>, which is exactly the
    /// space the renderer's live-capture placement expects. The caller owns the returned snapshot
    /// and must dispose it; the bitmap is reference counted through its lease.
    /// </para>
    /// </summary>
    public static WallpaperSnapshot? CaptureScreenSnapshot(IntPtr excludeWindow = default)
    {
        // Pin the DPI context for the whole capture. GDI virtualises the desktop for a thread whose
        // awareness differs from the process's: a per-monitor-aware app can get a *scaled* frame
        // (2560×1440 requested, 2048×1152 returned) when the call lands on a thread with another
        // context. That frame is then drawn into desktop space at the wrong size, so the shader
        // samples a region of the desktop that is not behind the card — which reads exactly as
        // "the glass is sampling the wallpaper".
        var previousContext = SetThreadDpiAwarenessContext(DpiAwarenessPerMonitorV2);
        try
        {
            var width = GetSystemMetrics(SmCXVirtualScreen);
            var height = GetSystemMetrics(SmCYVirtualScreen);
            if (width < 1 || height < 1) return null;

            var bitmap = TryScreenCapture(width, height, null, excludeWindow);
            if (bitmap == null) return null;

            // Same flags the diagnostic screen source uses: "live" marks a composited-desktop frame
            // rather than a wallpaper image, and style "10" fills the desktop rect.
            return WallpaperSnapshot.FromBitmap(null, new SKColor(32, 38, 48), bitmap, live: true);
        }
        finally
        {
            // A null/zero previous context means "no per-thread context was set"; restoring it is
            // still valid (SetThreadDpiAwarenessContext accepts the NULL handle).
            SetThreadDpiAwarenessContext(previousContext);
        }
    }

    /// <summary>
    /// GDI fallback for the wallpaper chain: <c>PrintWindow</c> the host and return only
    /// <paramref name="localRegion"/> of it (host-local pixels).
    /// <para>
    /// <c>PrintWindow</c> always renders the window from its own origin, so the region is blitted
    /// out of the full render into a small DC before the pixels are read back — the readback, which
    /// is the expensive half, is then region-sized. Used only when Windows.Graphics.Capture is
    /// unavailable; on a machine where it works this path is never entered.
    /// </para>
    /// </summary>
    internal static SKBitmap? CaptureWindowRegion(IntPtr hwnd, CaptureRect localRegion)
    {
        if (localRegion.IsEmpty) return null;

        // GetWindowRect/GetSystemMetrics are virtualised for a non-per-monitor-aware worker thread;
        // on a mixed-DPI multi-screen desktop that yields scaled window sizes and wrong blits.
        var previousDpi = SetThreadDpiAwarenessContext(DpiAwarenessPerMonitorV2);
        try
        {
            return CaptureWindowRegionPinned(hwnd, localRegion);
        }
        finally
        {
            SetThreadDpiAwarenessContext(previousDpi);
        }
    }

    private static SKBitmap? CaptureWindowRegionPinned(IntPtr hwnd, CaptureRect localRegion)
    {
        var desktopWidth = GetSystemMetrics(SmCXVirtualScreen);
        var desktopHeight = GetSystemMetrics(SmCYVirtualScreen);
        if (desktopWidth <= 0 || desktopHeight <= 0) return null;

        // PrintWindow needs a DC at least as large as the window it renders.
        if (!GetWindowRect(hwnd, out var bounds)) return null;
        var windowWidth = Math.Max(1, bounds.Right - bounds.Left);
        var windowHeight = Math.Max(1, bounds.Bottom - bounds.Top);
        var renderWidth = Math.Max(windowWidth, Math.Min(desktopWidth, localRegion.Right));
        var renderHeight = Math.Max(windowHeight, Math.Min(desktopHeight, localRegion.Bottom));

        var screenDc = GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero) return null;

        var memDc = CreateCompatibleDC(screenDc);
        var bitmap = CreateCompatibleBitmap(screenDc, renderWidth, renderHeight);
        if (memDc == IntPtr.Zero || bitmap == IntPtr.Zero)
        {
            if (bitmap != IntPtr.Zero) DeleteObject(bitmap);
            if (memDc != IntPtr.Zero) DeleteDC(memDc);
            ReleaseDC(IntPtr.Zero, screenDc);
            return null;
        }

        var previous = SelectObject(memDc, bitmap);
        try
        {
            Marshal.SetLastPInvokeError(0);
            if (!PrintWindow(hwnd, memDc, PwRenderFullContent))
            {
                var err = Marshal.GetLastWin32Error();
                Volatile.Write(ref lastPrintError, err);
                TraceCapture($"printwindow:region:{ClassNameOf(hwnd)}:{err}",
                    $"{ClassNameOf(hwnd)}: PrintWindow for region capture returned false (err {err})");
                return null;
            }
            Volatile.Write(ref lastPrintError, 0);

            // Crop: a second, region-sized DC that only ever receives the part we read back.
            var cropDc = CreateCompatibleDC(screenDc);
            var cropBitmap = CreateCompatibleBitmap(screenDc, localRegion.Width, localRegion.Height);
            if (cropDc == IntPtr.Zero || cropBitmap == IntPtr.Zero)
            {
                if (cropBitmap != IntPtr.Zero) DeleteObject(cropBitmap);
                if (cropDc != IntPtr.Zero) DeleteDC(cropDc);
                return null;
            }

            var cropPrevious = SelectObject(cropDc, cropBitmap);
            try
            {
                if (!BitBlt(cropDc, 0, 0, localRegion.Width, localRegion.Height, memDc,
                        localRegion.Left, localRegion.Top, SrcCopy))
                    return null;
                return ReadBitmap(cropDc, cropBitmap, localRegion.Width, localRegion.Height);
            }
            finally
            {
                SelectObject(cropDc, cropPrevious);
                DeleteObject(cropBitmap);
                DeleteDC(cropDc);
            }
        }
        catch (Exception ex)
        {
            TraceCapture($"printwindow:region:throw:{ex.GetType().Name}", $"{ClassNameOf(hwnd)}: {ex.Message}");
            return null;
        }
        finally
        {
            SelectObject(memDc, previous);
            DeleteObject(bitmap);
            DeleteDC(memDc);
            ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    /// <summary>
    /// Grab <b>only</b> <paramref name="region"/> of the composited screen, as the fallback the
    /// capture layer uses when Windows.Graphics.Capture is unavailable.
    /// <para>
    /// Region-limited on purpose: the old fallback copied the whole virtual desktop (14.7 MB at
    /// 2560×1440) for a card neighbourhood that is a tenth of that. The DPI context is pinned for
    /// the whole call for the same reason it is in
    /// <see cref="CaptureScreenSnapshot(IntPtr)"/> — GDI virtualises the desktop for a thread whose
    /// awareness differs from the process's, and a scaled frame is then placed at the wrong size.
    /// </para>
    /// </summary>
    internal static SKBitmap? CaptureScreenRegion(IntPtr excludeWindow, CaptureRect region)
    {
        if (region.IsEmpty) return null;

        var previousContext = SetThreadDpiAwarenessContext(DpiAwarenessPerMonitorV2);
        try
        {
            // The overlay that is about to sample this frame must not appear in it.
            EnsureCaptureVisibilityExclusion(excludeWindow);

            var screenDc = GetDC(IntPtr.Zero);
            if (screenDc == IntPtr.Zero)
            {
                TraceCapture("blt:region:getdc", $"screen region capture: GetDC(screen) failed (err {Marshal.GetLastWin32Error()})");
                return null;
            }

            var memDc = CreateCompatibleDC(screenDc);
            var bitmap = CreateCompatibleBitmap(screenDc, region.Width, region.Height);
            if (memDc == IntPtr.Zero || bitmap == IntPtr.Zero)
            {
                var err = Marshal.GetLastWin32Error();
                TraceCapture("blt:region:gdi", $"screen region capture: DC/bitmap {region.Width}x{region.Height} failed (err {err})");
                if (bitmap != IntPtr.Zero) DeleteObject(bitmap);
                if (memDc != IntPtr.Zero) DeleteDC(memDc);
                ReleaseDC(IntPtr.Zero, screenDc);
                return null;
            }

            // The region arrives in desktop-local pixels; BitBlt against the screen DC takes
            // absolute virtual-screen coordinates (offset when a monitor sits left of/above the
            // primary display).
            var absolute = CaptureSpace.ToAbsolute(region);
            var previous = SelectObject(memDc, bitmap);
            try
            {
                if (!BitBlt(memDc, 0, 0, region.Width, region.Height, screenDc,
                        absolute.Left, absolute.Top, SrcCopy))
                {
                    TraceCapture("blt:region:copy", $"screen region capture: BitBlt failed (err {Marshal.GetLastWin32Error()})");
                    return null;
                }

                return ReadBitmap(memDc, bitmap, region.Width, region.Height);
            }
            finally
            {
                SelectObject(memDc, previous);
                DeleteObject(bitmap);
                DeleteDC(memDc);
                ReleaseDC(IntPtr.Zero, screenDc);
            }
        }
        catch (Exception ex)
        {
            TraceCapture($"blt:region:throw:{ex.GetType().Name}", $"screen region capture: {ex.GetType().Name}: {ex.Message}");
            return null;
        }
        finally
        {
            SetThreadDpiAwarenessContext(previousContext);
        }
    }

    /// <summary>
    /// Grab a clamped screen region directly without touching <c>SetWindowDisplayAffinity</c>.
    /// Used by transient surfaces (such as the widget context menu) that capture their backdrop
    /// while hidden before <c>Show()</c>, so the visible window stays <c>WDA_NONE</c> and remains
    /// fully capturable by screen recorders and screenshot tools.
    /// </summary>
    internal static (SKBitmap Bitmap, int OriginX, int OriginY)? CaptureScreenRegionCapturable(CaptureRect region)
    {
        if (region.IsEmpty) return null;

        var previousContext = SetThreadDpiAwarenessContext(DpiAwarenessPerMonitorV2);
        try
        {
            var vx = GetSystemMetrics(SmXVirtualScreen);
            var vy = GetSystemMetrics(SmYVirtualScreen);
            var vw = GetSystemMetrics(SmCXVirtualScreen);
            var vh = GetSystemMetrics(SmCYVirtualScreen);
            if (vw <= 0 || vh <= 0) return null;

            var left = Math.Clamp(region.Left, vx, vx + vw);
            var top = Math.Clamp(region.Top, vy, vy + vh);
            var right = Math.Clamp(region.Right, vx, vx + vw);
            var bottom = Math.Clamp(region.Bottom, vy, vy + vh);
            var width = right - left;
            var height = bottom - top;
            if (width <= 0 || height <= 0) return null;

            var screenDc = GetDC(IntPtr.Zero);
            if (screenDc == IntPtr.Zero) return null;

            var memDc = CreateCompatibleDC(screenDc);
            var bitmap = CreateCompatibleBitmap(screenDc, width, height);
            if (memDc == IntPtr.Zero || bitmap == IntPtr.Zero)
            {
                if (bitmap != IntPtr.Zero) DeleteObject(bitmap);
                if (memDc != IntPtr.Zero) DeleteDC(memDc);
                ReleaseDC(IntPtr.Zero, screenDc);
                return null;
            }

            var previous = SelectObject(memDc, bitmap);
            try
            {
                if (!BitBlt(memDc, 0, 0, width, height, screenDc, left, top, SrcCopy))
                    return null;

                var skBitmap = ReadBitmap(memDc, bitmap, width, height);
                // Return the origin in desktop-local pixels: callers store it as the snapshot's
                // RegionX/Y, which the glass shader subtracts from desktop-local frame positions.
                return skBitmap != null ? (skBitmap, left - vx, top - vy) : null;
            }
            finally
            {
                SelectObject(memDc, previous);
                DeleteObject(bitmap);
                DeleteDC(memDc);
                ReleaseDC(IntPtr.Zero, screenDc);
            }
        }
        catch (Exception ex)
        {
            TraceCapture($"blt:capturable:throw:{ex.GetType().Name}",
                $"capturable screen region: {ex.GetType().Name}: {ex.Message}");
            return null;
        }
        finally
        {
            SetThreadDpiAwarenessContext(previousContext);
        }
    }

    private static SKBitmap? TryScreenCapture(int width, int height, SKBitmap? reuse, IntPtr excludeWindow = default)
    {
        var previousDpi = SetThreadDpiAwarenessContext(DpiAwarenessPerMonitorV2);
        try
        {
            return TryScreenCapturePinned(width, height, reuse, excludeWindow);
        }
        finally
        {
            SetThreadDpiAwarenessContext(previousDpi);
        }
    }

    private static SKBitmap? TryScreenCapturePinned(int width, int height, SKBitmap? reuse, IntPtr excludeWindow = default)
    {
        EnsureCaptureVisibilityExclusion(excludeWindow);

        var screenDc = GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero)
        {
            var err = Marshal.GetLastWin32Error();
            TraceCapture($"blt:getdc:{err}", $"screen capture: GetDC(screen) failed (err {err})");
            return null;
        }
        var memDc = CreateCompatibleDC(screenDc);
        var bitmap = CreateCompatibleBitmap(screenDc, width, height);
        if (memDc == IntPtr.Zero || bitmap == IntPtr.Zero)
        {
            var err = Marshal.GetLastWin32Error();
            TraceCapture($"blt:gdi:{err}",
                $"screen capture: CreateCompatibleDC/Bitmap failed ({width}x{height}, err {err})");
            if (bitmap != IntPtr.Zero) DeleteObject(bitmap);
            if (memDc != IntPtr.Zero) DeleteDC(memDc);
            ReleaseDC(IntPtr.Zero, screenDc);
            return null;
        }

        var previous = SelectObject(memDc, bitmap);
        try
        {
            var x = GetSystemMetrics(SmXVirtualScreen);
            var y = GetSystemMetrics(SmYVirtualScreen);
            if (!BitBlt(memDc, 0, 0, width, height, screenDc, x, y, SrcCopy))
            {
                var err = Marshal.GetLastWin32Error();
                TraceCapture($"blt:copy:{err}", $"screen capture: BitBlt failed (err {err})");
                return null;
            }
            return ReadBitmap(memDc, bitmap, width, height, reuse);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Screen capture failed: {ex.Message}");
            TraceCapture($"blt:throw:{ex.GetType().Name}", $"screen capture: {ex.GetType().Name}: {ex.Message}");
            return null;
        }
        finally
        {
            SelectObject(memDc, previous);
            DeleteObject(bitmap);
            DeleteDC(memDc);
            ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    /// <summary>
    /// Leave the pinned screen source and put this process's windows back into captures. Only the
    /// diagnostic override ever pins it now — no capture failure switches the source on its own
    /// (see <see cref="CaptureBitmap"/>), so this is a no-op in production.
    /// </summary>
    private static void LeaveScreenFallback()
    {
        // The capture override pins the source for diagnostics; nothing else may leave it.
        if (CaptureOverride == "screen") return;
        if (Interlocked.Exchange(ref screenFallback, 0) == 0) return;
        LiquidGlassWallpaper.ResetTemporalAcceptance();
        RestoreCaptureVisibility();
        TraceCapture("screenfallback:leave", "screen source released — back to window captures");
    }

    /// <summary>
    /// Keep the sampler's own pixels out of the screen capture — and nothing else of ours.
    /// <para>
    /// Feeding a glass card its own pixels is a feedback loop: the card would refract a slightly
    /// stale copy of itself, visibly echoing. WDA_EXCLUDEFROMCAPTURE removes a window from every
    /// capture source at the DWM level, so what shows through is the content behind it. Only a
    /// window's own process may set it; every candidate here is ours.
    /// </para>
    /// <para>
    /// <b>Which windows:</b> only <paramref name="sampler"/> and whatever of ours is drawn
    /// <i>above</i> it in z-order. Excluding the whole process was the reason the launcher "still
    /// sampled the wallpaper": the overlay is summoned from the settings page (or drifts over a
    /// panel) — that window is ours, was excluded too, and the capture at the card's position
    /// therefore contained the wallpaper behind it. A window <i>below</i> the overlay is exactly
    /// what the user sees behind the glass, so it must stay in the frame; that is the whole point
    /// of sampling the screen. Windows above the sampler are excluded because they can be drawn
    /// over the card, and their pixels would then be fed back into it.
    /// </para>
    /// <para>
    /// <paramref name="sampler"/> = 0 means "exclude every own window" — the diagnostic
    /// <c>DESKCANVAS_GLASS_CAPTURE=screen</c> source, where widgets themselves sample the screen
    /// and every one of them is potential feedback.
    /// </para>
    /// <para>
    /// <b>Call it from the capture path, not from one of its fallbacks.</b> The affinity has to be
    /// in place <i>before</i> a frame is produced; a WGC session produces frames on its own
    /// schedule, so a pass that only ran inside the GDI fallback never ran at all once WGC was
    /// available — and the overlay spent the session refracting a copy of itself.
    /// </para>
    /// <para>
    /// Throttled and best-effort. The pass re-enumerates instead of tracking handles, so new
    /// widgets, popups and the settings window are covered without a call site each — a window
    /// created moments ago is handled within <see cref="ExclusionPassIntervalMs"/>. A failure
    /// (an OS build without WDA_EXCLUDEFROMCAPTURE, a window that refuses the affinity) costs
    /// one call per window per pass and leaves that window merely included, as before.
    /// </para>
    /// </summary>
    internal static void EnsureCaptureVisibilityExclusion(IntPtr sampler)
    {
        // Diagnostics switch: keep every window in captures so the overlay itself shows up in a
        // screenshot (bug reports, visual review). The price is exactly the feedback loop this
        // method exists to prevent — the card samples its own previous frame — so the material
        // it produces is for inspecting the LAYOUT, never for judging the glass.
        if (StayCapturable) return;

        // 0 (or a handle that no longer exists) keeps the historic "everything of ours" mode.
        var targeted = sampler != IntPtr.Zero && IsWindow(sampler);

        // The sampler itself is the one window that must never appear in its own frame, and it has
        // to be excluded *before it is visible*: the capture starts on the same tick as the summon,
        // so a pass that skipped it for being hidden leaves the frames the open animation draws
        // refracting the overlay. This is per handle, not per call — the enumeration below is what
        // is throttled.
        if (targeted && Interlocked.Exchange(ref affinitySampler, sampler) != sampler)
        {
            var set = SetWindowDisplayAffinity(sampler, WdaExcludeFromCapture);
            var readback = GetWindowDisplayAffinity(sampler, out var affinity) && affinity == WdaExcludeFromCapture;
            // A readback of "excluded" is the API agreeing, not the capture honouring it — if the
            // material still deepens, the frame is being produced by a path that ignores the
            // affinity and the answer is to stop sampling the screen while the overlay is up.
            GlassDiagnostics.Event(
                $"[capture] overlay affinity 0x{sampler:X}: set={(set ? "ok" : "refused")} " +
                $"readback={(readback ? "excluded" : "in capture")}");
        }

        var now = Environment.TickCount64;
        // A new sampler (first summon, a re-summon on another screen) must not wait out the
        // throttle: the very next capture is the one its overlay is about to be drawn from.
        var samplerChanged = Interlocked.Exchange(ref lastExclusionSampler, sampler) != sampler;
        if (!samplerChanged && now - Interlocked.Read(ref lastExclusionPassAt) < ExclusionPassIntervalMs) return;
        Interlocked.Exchange(ref lastExclusionPassAt, now);

        var above = targeted ? OwnWindowsAtOrAbove(sampler) : null;

        var excluded = 0;
        var restored = 0;
        EnumWindows((hwnd, _) =>
        {
            // The sampler is let through while hidden (its affinity is already set above); every
            // other window only matters once it is on screen.
            if (!IsOwnWindow(hwnd)) return true;
            if (hwnd != sampler && !IsWindowVisible(hwnd)) return true;

            var role = WindowRoles.GetRole(hwnd);
            var isExcludedRole = role is WindowRole.Settings or WindowRole.Dialog or WindowRole.Spotlight or WindowRole.Anchor;
            var shouldExclude = isExcludedRole || above == null || above.Contains(hwnd);
            if (shouldExclude)
            {
                if (SetWindowDisplayAffinity(hwnd, WdaExcludeFromCapture)) excluded++;
                return true;
            }

            // Below the sampler: this is content the user actually sees behind the glass, so a
            // window left excluded by an earlier pass has to be put back into captures.
            if (SetWindowDisplayAffinity(hwnd, WdaNone)) restored++;
            return true;
        }, IntPtr.Zero);

        if (excluded > 0) Volatile.Write(ref exclusionApplied, 1);

        // Written when the split CHANGES, not on every pass: "how much of the desktop is ours,
        // and how much of it survives into the sample" is the first thing to check when a capture
        // looks emptier than the screen, and it is exactly what a support report needs.
        var signature = $"{excluded}:{restored}:{(targeted ? "targeted" : "all")}";
        if (signature != lastExclusionSignature)
        {
            lastExclusionSignature = signature;
            GlassDiagnostics.Event(
                $"[capture] screen sampling: {excluded} own window(s) excluded, {restored} restored " +
                $"({(targeted ? $"only window 0x{sampler:X} and windows above it" : "every own window")})");
        }
    }

    /// <summary>
    /// The sampler plus every own top-level window drawn above it. GW_HWNDPREV walks up the
    /// z-order chain, so the result is exactly "what could paint over the sampling surface".
    /// </summary>
    private static HashSet<IntPtr> OwnWindowsAtOrAbove(IntPtr sampler)
    {
        var set = new HashSet<IntPtr> { sampler };

        var cursor = sampler;
        for (var step = 0; step < MaxZOrderWalk; step++)
        {
            cursor = GetWindow(cursor, GwHwndPrev);
            if (cursor == IntPtr.Zero) break;
            if (IsWindowVisible(cursor) && IsOwnWindow(cursor)) set.Add(cursor);
        }

        return set;
    }

    /// <summary>Undo <see cref="EnsureCaptureVisibilityExclusion"/>: the windows capture again.</summary>
    private static void RestoreCaptureVisibility()
    {
        if (Interlocked.Exchange(ref exclusionApplied, 0) == 0) return;
        // The per-handle guard has to forget too, or the next summon would skip re-applying the
        // sampler's affinity and sample itself until some other pass happened to run.
        Interlocked.Exchange(ref affinitySampler, IntPtr.Zero);
        EnumWindows((hwnd, _) =>
        {
            if (IsWindowVisible(hwnd) && IsOwnWindow(hwnd)) SetWindowDisplayAffinity(hwnd, WdaNone);
            return true;
        }, IntPtr.Zero);
    }

    private static bool IsOwnWindow(IntPtr hwnd) =>
        GetWindowThreadProcessId(hwnd, out var owner) != 0 && owner == (uint)Environment.ProcessId;

    /// <summary>A valid wallpaper capture has meaningful content: not uniform, not black.</summary>
    private static bool LooksLikeWallpaper(SKBitmap bmp)
    {
        var width = bmp.Width;
        var height = bmp.Height;
        var seen = new HashSet<uint>();
        var stepX = Math.Max(1, width / 16);
        var stepY = Math.Max(1, height / 9);

        for (var y = stepY / 2; y < height; y += stepY)
        for (var x = stepX / 2; x < width; x += stepX)
        {
            var color = bmp.GetPixel(x, y);
            seen.Add(((uint)color.Red << 16) | ((uint)color.Green << 8) | color.Blue);
        }
        if (seen.Count < 3) return false;

        double sum = 0;
        foreach (var c in seen)
        {
            var r = (c >> 16) & 0xFF; var g = (c >> 8) & 0xFF; var b = c & 0xFF;
            sum += (299 * r + 587 * g + 114 * b) / 1000.0;
        }
        return sum / seen.Count > 4; // not a pure-black capture
    }

    private static SKBitmap? ReadBitmap(IntPtr memDc, IntPtr bitmap, int width, int height, SKBitmap? reuse = null)
    {
        var info = CreateHeader(width, height);
        // Reuse is only honoured at the exact size the desktop reports — anything else decodes
        // into a fresh allocation, and the caller retires the mismatched buffer.
        SKBitmap? skBitmap = reuse is { Width: var rw, Height: var rh } && rw == width && rh == height
            ? reuse
            : new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque));
        var pixels = skBitmap.GetPixels();
        if (pixels == IntPtr.Zero)
        {
            TraceCapture("nopixels", "the capture bitmap has no pixels (SKBitmap allocation failed)");
            if (!ReferenceEquals(skBitmap, reuse)) skBitmap.Dispose();
            return null;
        }

        var lines = GetDIBits(memDc, bitmap, 0, (uint)height, pixels, ref info, 0);
        if (lines != height)
        {
            var err = Marshal.GetLastWin32Error();
            TraceCapture($"getdibits:{lines}:{err}",
                $"GetDIBits copied {lines} of {height} rows (err {err})");
            if (!ReferenceEquals(skBitmap, reuse)) skBitmap.Dispose();
            return null;
        }

        return skBitmap;
    }

    private static BitmapInfo CreateHeader(int width, int height) => new()
    {
        Header = new BitmapInfoHeader
        {
            Size = Marshal.SizeOf<BitmapInfoHeader>(),
            Width = width,
            Height = -height, // top-down rows
            Planes = 1,
            BitCount = 32,
            Compression = 0 // BI_RGB
        }
    };

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        public int Size;
        public int Width;
        public int Height;
        public short Planes;
        public short BitCount;
        public int Compression;
        public int SizeImage;
        public int XPelsPerMeter;
        public int YPelsPerMeter;
        public int ClrUsed;
        public int ClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfo
    {
        public BitmapInfoHeader Header;
        public int Colors;
    }
}
