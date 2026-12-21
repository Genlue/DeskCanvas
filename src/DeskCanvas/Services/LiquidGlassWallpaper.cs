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
/// Resolves the wallpaper the glass samples. Primary source: a 1:1 capture of the
/// real desktop wallpaper — including animated wallpapers, which do not live in
/// Progman (see <see cref="DesktopCapturer"/>) — so the sampled background is
/// pixel-identical to what is actually behind the widget. The static-file path
/// (Windows wallpaper image + registry placement) remains as a fallback when no
/// capture is available.
/// </summary>
public static partial class LiquidGlassWallpaper
{
    /// <summary>
    /// Lower bound of the live sampling rate — effectively "as fast as possible".
    /// </summary>
    public const int MinIntervalMs = LiquidGlassSettings.MinLiveSamplingInterval;

    /// <summary>Upper bound of the live sampling rate (1 fps).</summary>
    public const int MaxIntervalMs = LiquidGlassSettings.MaxLiveSamplingInterval;

    /// <summary>Default live sampling interval (10 fps).</summary>
    public const int DefaultIntervalMs = LiquidGlassSettings.DefaultLiveSamplingInterval;

    private static readonly object Gate = new();
    private static WallpaperSnapshot? cached;
    private static string? cachedKey;

    // The last good live frame, kept alive so a failed or flat capture can be masked with it
    // instead of flashing every glass card to one flat colour. Reference counted: handing it to
    // a render only lends it, so dropping the field later cannot pull pixels from under a draw.
    private static WallpaperSnapshot? stale;

    // When the current run of unusable captures (failed or flat) began; reset by the next good one.
    private static long firstUnusableAt;

    /// <summary>How long a run of unusable captures is masked with the previous frame before the normal fallback chain takes over.</summary>
    private const int UnusableGraceMs = 250;

    /// <summary>
    /// Resolution of the identity grid the probe compares captures on. Two cells per 80 desktop
    /// pixels: any change a viewer could see through the glass spans many cells, while a change
    /// strictly inside one cell is under 0.3% of the desktop and dissolves in the backdrop blur.
    /// </summary>
    private const int IdentityColumns = 32;

    /// <summary>The row count of the identity grid; see <see cref="IdentityColumns"/>.</summary>
    private const int IdentityRows = 18;

    /// <summary>
    /// Per-channel slack of the identity comparison, in 255ths. Absorbs the sub-perceptual
    /// re-encode noise of a "paused" video wallpaper; any real animation moves cells further
    /// than this and publishes.
    /// </summary>
    private const int IdentityTolerance = 2;

    // The cadence arithmetic — the idle-stretch ceiling, the drag override, the quiet window that
    // decides whether an empty probe means "still desktop" — lives in GlassSamplingPolicy so it can
    // be asserted without a dispatcher or a capture session. See EffectiveIntervalMs below.

    // Coarse grid of the last accepted capture, and the host it came from. The grid is the
    // reference for the temporal check (a frame that replaced nearly everything at once is an
    // MPO overlay transition, not wallpaper content); the host handle lets a genuinely NEW host
    // (a wallpaper engine restarting with different content) skip the check entirely.
    private static int[]? lastAcceptedSamples;
    private static IntPtr lastAcceptedHost;

    // The desktop rectangle the accepted grid describes. A region-limited capture moves with the
    // glass, so two frames only compare meaningfully when they cover the same rectangle — without
    // this, a widget being dragged would look like an MPO overlay transition (everything "changed")
    // and every frame would be rejected.
    private static CaptureRect lastAcceptedRegion;

    // The finer identity grid of the frame that is actually published, under its own gate: the
    // probe runs on a worker outside the wallpaper Gate while CaptureOnce (under the Gate)
    // touches the same fields. The reference the identity check compares against must move
    // exactly when a new frame is published, never in between — comparing against a grid that
    // was updated without its frame being published would silently freeze the glass.
    private static readonly object SampleGate = new();
    private static int[]? lastPublishedSamples;

    // Single-flight flag for the probe: the sampler tick is async and the next pulse can arrive
    // while a capture is still running.
    private static int probing;

    // Set by the WGC FrameArrived callback when a new compositor frame lands; the next sampler
    // tick bypasses the fixed-interval wait and pulls it immediately.
    private static int frameWakeRequested;

    // Consecutive probes that found the desktop unchanged; drives the idle backoff.
    private static int idleRounds;

    private static volatile bool liveSamplingEnabled = LiquidGlassSettings.DefaultLiveSampling;
    private static int liveIntervalMs = DefaultIntervalMs;
    private static volatile bool suspended;

    // ---- live sampler pacing --------------------------------------------------------------------
    // The sampling cadence used to be a DispatcherTimer, which on Windows is a USER timer
    // (SetTimer): ~15.6 ms granularity and lowest-priority delivery, so any requested interval
    // below one system tick was silently rounded up to it and a busy UI thread stretched it
    // further. A requested 3–10 ms never reached the pipeline — the ceiling half of the "5 ms is
    // set but the frame rate is nowhere near it" report. The pacer is a dedicated background
    // thread waiting on a high-resolution waitable timer (CREATE_WAITABLE_TIMER_HIGH_RESOLUTION,
    // Windows 10 1803+; a plain waitable timer or Thread.Sleep where that is unavailable). It
    // only SCHEDULES: every pulse posts the ordinary tick to the UI thread, where all the gates
    // (active surfaces, backoff, render state) already live and must stay. Posts are coalesced
    // through a latch so a busy UI thread never accumulates a backlog — one pending tick is the
    // most that can queue, the old timer's at-most-one-pending semantics without its granularity.
    private static Thread? pacerThread;

    /// <summary>Whether ticks are currently wanted; the pacer parks itself when they are not.</summary>
    private static bool pacerWanted;

    /// <summary>Wakes the parked pacer when the wanted state flips back on.</summary>
    private static readonly AutoResetEvent pacerKick = new(false);

    /// <summary>0/1 latch: at most one tick may be queued to the UI thread at a time.</summary>
    private static int tickQueued;

    /// <summary>
    /// Waitable timer handle backing the pacer's waits; IntPtr.Zero once (or always, on
    /// non-Windows) pacing degrades to Thread.Sleep.
    /// </summary>
    private static IntPtr waitableTimer;

    /// <summary>
    /// Turn continuous desktop sampling on or off. Switching it off is the static-wallpaper
    /// mode: the last captured frame becomes the material's source and is refreshed on a slow
    /// clock (see <see cref="GlassSamplingPolicy.StaticRefreshMs"/>), so a still desktop still
    /// converges on the current wallpaper without running the live cadence.
    /// </summary>
    public static void ConfigureLiveSampling(bool enabled, int intervalMs)
    {
        liveSamplingEnabled = enabled;
        liveIntervalMs = Math.Clamp(intervalMs, MinIntervalMs, MaxIntervalMs);
        Volatile.Write(ref idleRounds, 0);

        if (!OperatingSystem.IsWindows()) return;
        try
        {
            // The capture session is the frame SOURCE: unless its own production cadence matches
            // the interval, the system hands over one frame per DefaultCadenceMs and every faster
            // probe is guaranteed to come back empty — which the idle backoff then reads as "the
            // desktop is still" and stretches to 500 ms. The screen chain has always done this
            // (ScreenSnapshotProvider.Configure); the wallpaper chain was missing it, so a 10 ms
            // setting never reached the compositor at all.
            DesktopCapturer.WallpaperBackdrop.SetCadence(
                GlassSamplingPolicy.CaptureCadence(liveSamplingEnabled, liveIntervalMs));
            UpdateTimerState();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Live glass sampling unavailable: {ex.Message}");
        }
    }

    /// <summary>
    /// Stop asking for new frames — every screen is covered by a fullscreen application and
    /// nobody can see the glass. Unrelated to the user's 实时采样 switch.
    /// </summary>
    public static void SuspendLiveSampling()
    {
        suspended = true;
        // Nothing that renders while covered can be seen, so the session (and its frame pool) is
        // handed back instead of being kept warm.
        DesktopCapturer.WallpaperBackdrop.SetActive(false);
        UpdateTimerState();
    }

    /// <summary>Resume asking for frames after a fullscreen application went away.</summary>
    public static void ResumeLiveSampling()
    {
        suspended = false;
        DesktopCapturer.WallpaperBackdrop.SetActive(true);
        UpdateTimerState();
    }

    /// <summary>True while the desktop is covered by a fullscreen/maximized application (SuspendLiveSampling).</summary>
    public static bool IsSuspended => suspended;

    /// <summary>True when the user's 实时采样 switch is on.</summary>
    public static bool LiveSamplingEnabled => liveSamplingEnabled;

    /// <summary>True when the sampler is actually ticking (switch on, glass on screen, not covered).</summary>
    public static bool LiveSamplingActive =>
        liveSamplingEnabled && !suspended && pacerWanted;

    /// <summary>The effective sampling interval in milliseconds.</summary>
    public static int LiveSamplingIntervalMs => liveIntervalMs;

    /// <summary>
    /// Re-evaluate whether the sampler should be ticking. Called when glass surfaces attach or
    /// detach — the sampler is pointless while no widget is on screen, and starting it lazily
    /// also means a theme switch made before any widget existed still begins sampling later.
    /// </summary>
    internal static void RefreshSamplerState() => UpdateTimerState();

    /// <summary>
    /// A widget drag just started: forget the idle backoff and probe immediately.
    /// <para>
    /// The backoff is what makes a still desktop cheap (the interval stretches towards
    /// <see cref="GlassSamplingPolicy.MaxIdleIntervalMs"/> while nothing changes), but the moment a card is picked up
    /// its sampling region starts moving, and a probe that is still waiting out a 500 ms idle
    /// stretch leaves the material sampling a rectangle the card has already left. Resetting the
    /// round clock makes the first drag frame capture at the user's own cadence; the published
    /// frame resets the backoff for the rest of the drag on its own.
    /// </para>
    /// </summary>
    /// <summary>
    /// Called on the WGC FrameArrived thread when a new live frame has just been produced. Wakes
    /// the sampler immediately (coalesced through the dispatcher latch); only live sampling with
    /// visible glass uses this fast path, while the pacer remains the fallback for static refreshes.
    /// </summary>
    internal static void NotifyExternalFrame()
    {
        // Runs on the WGC callback thread: touch only volatile flags and the coalescing tick
        // latch, never the UI thread's Active-surface set.
        if (!liveSamplingEnabled || suspended) return;
        if (!Volatile.Read(ref pacerWanted)) return;
        Interlocked.Exchange(ref frameWakeRequested, 1);
        QueueTick();
    }

    internal static void WakeForDrag()
    {
        Volatile.Write(ref idleRounds, 0);
        // Zeroed, not nudged: the next tick must not be told "a round just ran".
        Interlocked.Exchange(ref lastRoundAt, 0);
        UpdateTimerState();
    }

    private static void UpdateTimerState()
    {
        // Live sampling samples the Windows desktop; elsewhere there is nothing to capture.
        if (!OperatingSystem.IsWindows()) return;
        // Active-surface state is UI-thread-bound and must be read there.
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(UpdateTimerState);
            return;
        }
        // Two demand sources: the user's live-sampling switch — gated on glass actually being on
        // screen, because the sampler is pointless while no widget is on screen — and the
        // wallpaper-change settle window, which must also keep probing for consumers that draw
        // their own material from the published frame (the frameless clock) even with live
        // sampling off. With live sampling off the pacer still runs while glass is on screen: that
        // is the static material's slow refresh (see EffectiveIntervalMs).
        var shouldRun = !suspended && (liveSamplingEnabled
            ? LiquidGlassSurface.HasActiveSurfaces
            : LiquidGlassSurface.HasActiveSurfaces || (SettleActive && HasFrameConsumers));
        if (shouldRun)
        {
            EnsurePacer();
            Volatile.Write(ref pacerWanted, true);
            pacerKick.Set();
        }
        else
        {
            Volatile.Write(ref pacerWanted, false);
            Interlocked.Exchange(ref tickQueued, 0);
        }
    }

    private static void EnsurePacer()
    {
        if (pacerThread != null) return;
        waitableTimer = TryCreateWaitableTimer();
        pacerThread = new Thread(PacerLoop)
        {
            IsBackground = true,
            Name = "DeskCanvas.GlassSamplingPacer",
        };
        pacerThread.Start();
    }

    private static IntPtr TryCreateWaitableTimer()
    {
        // CREATE_WAITABLE_TIMER_HIGH_RESOLUTION (Windows 10 1803+): wakes are not rounded to the
        // system tick, which is the whole point — the sampler's 3–10 ms requests must be real.
        // A plain waitable timer keeps the old ~15.6 ms behaviour rather than failing outright.
        var timer = CreateWaitableTimerEx(IntPtr.Zero, null, 0x00000002, TimerAllAccess);
        if (timer == IntPtr.Zero)
            timer = CreateWaitableTimerEx(IntPtr.Zero, null, 0, TimerAllAccess);
        return timer;
    }

    private static void PacerLoop()
    {
        while (true)
        {
            if (!Volatile.Read(ref pacerWanted))
            {
                pacerKick.WaitOne();
                continue;
            }

            var intervalMs = EffectiveIntervalMs;
            if (!liveSamplingEnabled)
            {
                // 实时采样 off: the wait is seconds long (the static material's slow refresh) and
                // must be interruptible — a render or a wallpaper-change settle window can ask for
                // an earlier look, and the high-resolution timer cannot be woken. The tick re-checks
                // its own interval, so a kick costs a cheap round rather than a capture.
                pacerKick.WaitOne(intervalMs);
            }
            else if (waitableTimer != IntPtr.Zero)
            {
                // One-shot relative wait, re-armed per pulse: the effective interval moves with
                // the idle backoff, and re-reading it every round keeps the pacer in step without
                // cancelling and re-programming a periodic timer.
                var due = -(intervalMs * 10_000L); // 100 ns units; negative = relative to now
                if (!SetWaitableTimer(waitableTimer, ref due, 0, IntPtr.Zero, IntPtr.Zero, false)
                    || WaitForSingleObject(waitableTimer, WaitInfinite) != WaitObject0)
                {
                    // The timer died (handle invalid, session teardown): degrade quietly.
                    waitableTimer = IntPtr.Zero;
                    Thread.Sleep(intervalMs);
                }
            }
            else
            {
                Thread.Sleep(intervalMs);
            }

            if (Volatile.Read(ref pacerWanted)) QueueTick();
        }
    }

    private static void QueueTick()
    {
        // Coalesce: while the UI thread is busy, pulses keep arriving but the pending one has not
        // run yet — posting more of them would only queue identical ticks behind it.
        if (Interlocked.CompareExchange(ref tickQueued, 1, 0) != 0) return;
        try
        {
            Dispatcher.UIThread.Post(OnLiveSamplingTick);
        }
        catch
        {
            // The dispatcher is gone (shutdown): park the pacer instead of spinning on failures.
            Volatile.Write(ref pacerWanted, false);
            Interlocked.Exchange(ref tickQueued, 0);
        }
    }

    private const uint TimerAllAccess = 0x1F0003;
    private const uint WaitObject0 = 0x00000000;
    private const uint WaitInfinite = 0xFFFFFFFF;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateWaitableTimerEx(IntPtr lpTimerAttributes, string? lpTimerName, uint dwFlags, uint dwDesiredAccess);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetWaitableTimer(IntPtr hTimer, ref long liDueTime, int lPeriod, IntPtr pfnCompletionRoutine, IntPtr lpArgToCompletionRoutine, bool fResume);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(IntPtr hHandle, uint dwMilliseconds);

    /// <summary>
    /// One sampling tick: capture one probe frame off the UI thread and refresh the glass surfaces
    /// only when its pixels actually differ from what they are already showing.
    /// <para>
    /// The glass is a pure function of the captured frame, the widget geometry and the optics —
    /// republishing an identical frame re-runs the whole pipeline (a full desktop capture, a
    /// full-desktop blur, one prepare per card, a GPU draw each) for zero visual change, and at a
    /// 5 ms interval that is what the tick used to demand unconditionally: ~20 captures and ~180
    /// card publishes per second on a desktop that had not moved a pixel. The probe inverts the
    /// cost: an unchanged frame is the cheapest outcome (the capture buffer is reused, nothing is
    /// republished, and consecutive idle rounds stretch the period out to
    /// <see cref="GlassSamplingPolicy.MaxIdleIntervalMs"/>), while the first changed frame publishes exactly as before
    /// and snaps the interval back. A static wallpaper therefore idles at a few captures per
    /// second and an animated one runs at the full pipeline rate, identical visuals either way.
    /// </para>
    /// <para>
    /// The capture does not run on the UI thread — the tick awaits it on a worker, single-flighted
    /// through <see cref="probing"/> so a slow capture cannot stack ticks.
    /// </para>
    /// <para>
    /// The staleness guard is the safety net: if nothing has been captured for a long time while
    /// widgets are still asking, the tick forces a round anyway, so a surface that somehow never
    /// reports itself idle cannot stall live sampling permanently.
    /// </para>
    /// </summary>
    private static async void OnLiveSamplingTick()
    {
        // The pacer coalesces pulses through this latch; consuming it here lets the next pulse
        // queue a fresh tick even while this one is still probing on a worker.
        Interlocked.Exchange(ref tickQueued, 0);
        var externalWake = Interlocked.Exchange(ref frameWakeRequested, 0) == 1;

        // Settle deadline expiry (RC1): a window that ran to its deadline must never just die.
        // Detection reads the raw deadline instead of SettleActive — the window is expired
        // exactly when settleUntil is in the past and not yet cleaned, a state SettleActive
        // reports as "inactive" and the early-outs below would silently park the pacer on
        // (the zero-publish death this exists to prevent). Zero publications → force the
        // fallback publish; anything else → close (with the close-out sweep) and move on.
        var now0 = Environment.TickCount64;
        var until0 = Volatile.Read(ref settleUntil);
        if (until0 != 0 && now0 >= until0)
        {
            if (Volatile.Read(ref settlePublished) == 0 && !suspended)
                RunSettleDeadlineFallback();
            else
                CloseSettle();
            return;
        }

        var settle = SettleActive;
        if (suspended) { UpdateTimerState(); return; }
        if (!LiquidGlassSurface.HasActiveSurfaces && !settle) { UpdateTimerState(); return; }

        var now = Environment.TickCount64;
        // The period is measured from the start of the previous round, not from its capture. A
        // capture lands a few milliseconds after the round begins, so measuring from it made every
        // other tick arrive "too early" and halved the rate — 30 publishes/s instead of 60 at a
        // 100 ms interval. While the desktop sits still the period is the backoff-stretched one.
        if (!externalWake && now - Interlocked.Read(ref lastRoundAt) < EffectiveIntervalMs) return;
        // The stall guard lets the surfaces digest a publish before the next capture. During a
        // drag the surfaces are digesting almost continuously by design, so applying it here would
        // hold the CAPTURE REGION behind the moving card for up to StallGuardMs — and the region
        // moving is the one thing the drag path needs from the sampler. The round is still
        // single-flighted and coalesced, so this cannot stack captures.
        if (!externalWake && (liveSamplingEnabled || settle) && !LiquidGlassSurface.DragActive
            && LiquidGlassSurface.AnySurfaceRendering && now - Interlocked.Read(ref lastCaptureAt) < StallGuardMs)
            return;

        Interlocked.Exchange(ref lastRoundAt, now);
        if (Interlocked.Exchange(ref probing, 1) == 1)
        {
            // Another probe is in flight. Keep the wake latched so its completion queues the
            // follow-up tick, otherwise the newest WGC frame would wait for the next timer pulse.
            if (externalWake) Interlocked.Exchange(ref frameWakeRequested, 1);
            return;
        }
        try
        {
            // 实时采样 off is the static material: the pacer's job here is the slow refresh, not
            // a live probe. CaptureOnce is the path that actually grabs a frame for the current
            // interest and publishes it, so a patch frozen before the layout settled is replaced
            // by one that covers the glass — whether the desktop moved or not.
            if (!liveSamplingEnabled && !settle)
            {
                // The pacer is a demand source in this mode, exactly like a render: an idle
                // release may have handed the capture session back while nothing was rendering,
                // and a refresh must bring it back rather than silently capturing nothing.
                DesktopCapturer.WallpaperBackdrop.SetActive(true);
                var refreshed = await Task.Run(() => CaptureOnce(force: true));
                if (refreshed != null)
                {
                    Volatile.Write(ref idleRounds, 0);
                    LiquidGlassSurface.RefreshAllImmediate();
                }
                return;
            }

            var outcome = await Task.Run(ProbeCapture);
            if (outcome == ProbeOutcome.Published)
            {
                Volatile.Write(ref idleRounds, 0);
                // A published frame restarts the settle window's stability count and marks the
                // window as having delivered a new frame: the desktop just moved (another step of
                // the fade), so "settled" must be re-established by fresh unchanged rounds rather
                // than inherited from before the move.
                if (SettleActive)
                {
                    Volatile.Write(ref settlePublished, 1);
                    Volatile.Write(ref settleStable, 0);
                    GlassDiagnostics.Event("settle window published a transition frame");
                }
                // Immediate: the interval can be shorter than the surface's move/resize debounce,
                // and a debounce restarted on every tick would never elapse — freezing the glass.
                LiquidGlassSurface.RefreshAllImmediate();
            }
            else if (outcome is ProbeOutcome.Unchanged or ProbeOutcome.Silent)
            {
                // Only a verified-identical frame may stretch the interval. A failed, flat or
                // wild-jumped capture says nothing about whether the desktop moved; counting it
                // as idle walked the interval toward its 500 ms ceiling on hosts with transient
                // capture hiccups (MPO overlay transitions, a busy shell), so the glass
                // stuttered even though the wallpaper never stopped animating.
                //
                // An empty round gets the same treatment, for the same reason seen from the other
                // side: the source being slow to produce is not the desktop being still. A session
                // that handed over a frame within the quiet window is alive and merely outrun by
                // the poll (a 25 fps scene, a host that coalesces updates, an OS that ignores
                // MinUpdateInterval), and stretching for it drove a 10 ms request down to ~3 fps
                // until the next drag bypassed the backoff. See GlassSamplingPolicy.CountsAsIdle.
                var idle = outcome == ProbeOutcome.Unchanged
                           || GlassSamplingPolicy.CountsAsIdle(
                               DesktopCapturer.WallpaperBackdrop.SourceSilenceMs, EffectiveIntervalMs);
                if (idle) Interlocked.Increment(ref idleRounds);

                // The wallpaper has settled once the desktop verifiably shows what the surfaces
                // show for consecutive rounds — but only after the window has published at least
                // one new frame. Without that, an early "unchanged" reading (the capture still
                // seeing the old scene while the host re-composites) would close the window before
                // the transition was ever observed and freeze every surface on the old wallpaper;
                // such a window runs to its deadline instead. Both kinds of quiet count here: the
                // settle window's own cadence matches the session's, so an empty round inside it
                // is the fade having stopped, not the poll outrunning the source.
                if (SettleActive && Volatile.Read(ref settlePublished) == 1
                    && Interlocked.Increment(ref settleStable) >= SettleStableRounds)
                    CloseSettle();
            }
            else
            {
                if (SettleActive)
                {
                    // An unusable capture says nothing about stability — a run of failures must not
                    // accumulate towards closing the window.
                    Volatile.Write(ref settleStable, 0);
                }

                // A latched source (every host refused: UIPI) has nothing to publish until an event
                // clears the latch, so probing it at the configured rate is pure churn. Walk the
                // interval to its idle ceiling instead; a wallpaper/display change re-arms the
                // source and resets idleRounds through Invalidate.
                if (DesktopCapturer.HostBlocked) Interlocked.Increment(ref idleRounds);
            }
        }
        catch (Exception ex)
        {
            // A failing capture must not kill the sampler's async tick; the next one retries.
            GlassDiagnostics.Failure(ex);
        }
        finally
        {
            Volatile.Write(ref probing, 0);
            if (Volatile.Read(ref frameWakeRequested) == 1) QueueTick();
        }
    }

    /// <summary>The period the pacer actually waits for: the configured interval, stretched while the desktop stays unchanged.</summary>
    private static int EffectiveIntervalMs
    {
        get
        {
            // 实时采样 off is the static material: the pacer still runs (see UpdateTimerState),
            // but on its own slow clock instead of the live cadence.
            if (!liveSamplingEnabled && !SettleActive)
                return FrozenRefreshIntervalMs();

            return GlassSamplingPolicy.EffectiveInterval(
                liveIntervalMs,
                Volatile.Read(ref idleRounds),
                LiquidGlassSurface.DragActive,
                SettleActive && !liveSamplingEnabled);
        }
    }

    /// <summary>
    /// The static material's next look: <see cref="GlassSamplingPolicy.StaticRefreshMs"/> once the
    /// frozen frame covers the glass, the short retry cooldown while it does not.
    /// </summary>
    private static int FrozenRefreshIntervalMs()
    {
        long lastCapture;
        CaptureRect requested;
        CaptureRect interest;
        lock (Gate)
        {
            lastCapture = lastFrozenCaptureAt;
            requested = lastFrozenInterest;
            interest = GlassInterest.SamplingRegion();
        }

        var now = Environment.TickCount64;
        if (!GlassSamplingPolicy.StaticRefreshDue(now, lastCapture, requested, interest))
            return GlassSamplingPolicy.StaticRefreshMs;

        // Due: wait out the short cooldown rather than spinning while a previous attempt (or the
        // first frame of this layout pass) is still inside it.
        return GlassSamplingPolicy.StaticRetryMs;
    }

    /// <summary>When the desktop was last captured; the stall guard is measured from here.</summary>
    private static long lastCaptureAt;

    /// <summary>When the current sampling round began; the interval is measured from here.</summary>
    private static long lastRoundAt;

    /// <summary>Captures taken since the process started, for the rate diagnostic.</summary>
    private static int captureCount;

    /// <summary>Total desktop captures; the achieved sharing is the publish rate divided by this.</summary>
    internal static int CaptureCount => Volatile.Read(ref captureCount);

    /// <summary>
    /// Longest a new round may be held off by busy surfaces before the tick forces through anyway,
    /// measured from the last capture. Scaled to the requested interval: the old flat 1000 ms let
    /// one mid-prepare card hold the whole sampler hostage for a full second — an invisible
    /// ceiling on the achieved frame rate that grew with every widget on screen, so a 5 ms
    /// request landed far below one publish per 150 ms even on an animated wallpaper. The 150 ms
    /// floor keeps tiny intervals from forcing captures faster than the pipeline digests them
    /// (the pre-probe 3 ms pathology: more captures than the surfaces can consume, each reaching
    /// whoever happens to be free and latching the rest); the 1000 ms cap keeps slow intervals'
    /// behaviour unchanged.
    /// </summary>
    private static int StallGuardMs => GlassSamplingPolicy.StallGuard(
        EffectiveIntervalMs, SettleActive && !liveSamplingEnabled);

    // ---- wallpaper-change settle window ---------------------------------------------------------
    // A wallpaper switch is not an instant: Windows cross-fades the desktop over up to a couple of
    // seconds, and a capture taken mid-fade is a blend of the old and the new wallpaper. The
    // event-driven watcher knows only that a switch STARTED; with live sampling off (the default
    // static material) the refresh used to end at two fixed delays and whatever the fade happened
    // to be at those instants became the frozen frame — glass could sit on the old wallpaper or on
    // a half-faded blend until the next unrelated event re-rendered it.
    //
    // The settle window is that missing confirmation. After a wallpaper-change event the probe
    // keeps running even with live sampling off: every fade step that differs from what the
    // surfaces show is published (glass trails the desktop through the transition exactly like it
    // does for an animated wallpaper), and the window closes only once it has published at least
    // one new frame AND two consecutive probes find the desktop identical to it — the settled
    // wallpaper. A window that has published nothing no longer merely runs to its deadline: the
    // real trace showed the whole 6 s being spent without a publish (the switch reads as a wild
    // jump against the replaced scene, so early probes are rejected, while slow captures and busy
    // surfaces eat the budget) and then dying with every surface still on the old wallpaper. The
    // deadline now triggers a bounded forced-publish fallback (see
    // RunSettleDeadlineFallback), and Invalidate/BeginSettle retire the temporal acceptance grid
    // at the source so the misclassification cannot happen in the first place. Two more guards
    // make the transition uniform, not just convergent: per-surface captures are disabled for the
    // window (see GetShared — the probe owns every capture and each publish sweeps all surfaces
    // together, so no widget can freeze on its own private fade step), and the published frame is,
    // by construction, the settled one. Closing the window runs the close-out sweep
    // (SweepSettleCloseOut) so a surface that dropped the final publish is dragged onto it even on
    // a desktop that never changes again. Cost: a handful of captures over ~1–2 s on the probe's
    // pooled buffer (no allocation once it is warm); when the window closes the pacer parks and the
    // pooled buffer is given back with the sampler's idle state, so a desktop that merely changed
    // its wallpaper pays nothing afterwards.

    /// <summary>How long a settle window may run before giving up (a host that never stabilises).</summary>
    private const int SettleDeadlineMs = 6000;

    /// <summary>Consecutive unchanged probes that close a settle window (see the section comment).</summary>
    private const int SettleStableRounds = 2;

    /// <summary>Absolute end of the current settle window; 0 = none. See <see cref="BeginSettle"/>.</summary>
    private static long settleUntil;

    /// <summary>Consecutive probes that found the desktop identical to the published frame while the settle window runs.</summary>
    private static int settleStable;

    /// <summary>1 once the current settle window has published a new frame. A window that never publishes may not close early (see the section comment).</summary>
    private static int settlePublished;

    /// <summary>True while the wallpaper-change settle window is running (see the section comment).</summary>
    internal static bool SettleActive
    {
        get
        {
            var until = Volatile.Read(ref settleUntil);
            return until != 0 && Environment.TickCount64 < until;
        }
    }

    /// <summary>
    /// Whether anything renders from the published frame: the glass surfaces, or through
    /// <see cref="WallpaperInvalidated"/> the widgets that draw their own material from it (the
    /// frameless clock). The settle window probes for these consumers, so a layout with only
    /// those on screen still converges after a wallpaper switch.
    /// </summary>
    internal static bool HasFrameConsumers => LiquidGlassSurface.HasActiveSurfaces || WallpaperInvalidated != null;

    /// <summary>
    /// A wallpaper change was announced (the watcher's debounce elapsed): keep probing until the
    /// desktop settles, so the frame the glass freezes on is the settled wallpaper rather than
    /// wherever a fixed delay happened to land mid-fade. Idempotent — consecutive switches simply
    /// restart the window. With live sampling on the probe already runs at the user's cadence and
    /// publishes each fade step, so the window adds no cadence of its own there; it still re-arms
    /// the demand in case the user switches live sampling off while the fade is running.
    /// </summary>
    public static void BeginSettle()
    {
        if (!OperatingSystem.IsWindows()) return;
        Volatile.Write(ref settleUntil, Environment.TickCount64 + SettleDeadlineMs);
        Volatile.Write(ref settleStable, 0);
        Volatile.Write(ref settlePublished, 0);
        // Fresh budget for the zero-publish deadline fallback (see RunSettleDeadlineFallback) and
        // a retired acceptance grid — the frame arriving after this event replaces the scene the
        // grid describes, exactly as in Invalidate.
        Volatile.Write(ref settleFallbacks, 0);
        ResetTemporalAcceptance();
        // A wallpaper change is one of the two moments the capture source can legitimately change
        // its answer (the other is a display change, see Invalidate) — re-arm a UIPI latch.
        DesktopCapturer.ClearHostBlock();
        GlassDiagnostics.Event($"settle window opened (deadline {SettleDeadlineMs}ms, live sampling {(liveSamplingEnabled ? "on" : "off")})");
        UpdateTimerState();
    }

    /// <summary>Close the settle window and re-evaluate whether the pacer still has a reason to tick.</summary>
    private static void CloseSettle()
    {
        Volatile.Write(ref settleUntil, 0);
        Volatile.Write(ref settleStable, 0);
        UpdateTimerState();
        SweepSettleCloseOut();
    }

    /// <summary>
    /// Settle close-out verification (RC3): when the window closes, every frame-demanding surface
    /// must be rendering the frame the window ended on. A surface that was mid-prepare during the
    /// final publish dropped that frame by design, and a static desktop never publishes again —
    /// without this sweep that surface froze on the old wallpaper until an unrelated event
    /// re-rendered it ("统一发放后部分组件更新失败"). Idempotent: surfaces already built on the
    /// final snapshot are skipped, so a normal close where everyone converged costs nothing.
    /// </summary>
    private static void SweepSettleCloseOut()
    {
        long finalId;
        lock (Gate)
        {
            finalId = cached?.CaptureId ?? 0;
        }
        if (finalId == 0) return;
        var corrected = LiquidGlassSurface.SweepStaleMaterials(finalId);
        if (corrected > 0)
            GlassDiagnostics.Event($"settle close-out: {corrected} surface(s) forced onto the final published frame");
    }

    /// <summary>Short confirmation window reopened by the settle deadline fallback.</summary>
    private const int SettleRecoveryMs = 1500;

    /// <summary>Forced fallback publish attempts one zero-publish window may spend before giving up.</summary>
    private const int MaxSettleFallbacks = 3;

    /// <summary>Fallback publish attempts spent by the current settle window (reset by BeginSettle).</summary>
    private static int settleFallbacks;

    /// <summary>
    /// The deadline fallback for a settle window that is about to die having published nothing
    /// (RC1): retire the temporal acceptance grid and force one publish attempt past every guard.
    /// <para>
    /// The old behaviour let such a window simply expire — by design, per the section comment —
    /// but the real trace showed a window CAN spend its whole 6 s without a publish: a wallpaper
    /// switch is a wild jump against the replaced scene, so the first probes were rejected as
    /// "overlay transition", and with slow captures plus busy surfaces (2 rejected rounds + 1
    /// published round ≈ 3×750 ms of surface prepares each) the deadline arrived first. The
    /// surfaces then sat on the old wallpaper until an unrelated event — "sometimes not a single
    /// widget updates after changing the wallpaper". Invalidate/BeginSettle now retire the grid at
    /// the source, and this fallback guarantees the window can never end without an attempt.
    /// </para>
    /// </summary>
    private static async void RunSettleDeadlineFallback()
    {
        var attempt = Interlocked.Increment(ref settleFallbacks);
        if (attempt > MaxSettleFallbacks)
        {
            GlassDiagnostics.Event("settle window expired with nothing published — fallback budget exhausted, giving up");
            CloseSettle();
            return;
        }

        // Retire the stale scene reference BEFORE probing: with the grid present the forced round
        // would be rejected by the very misclassification this fallback exists to bypass.
        ResetTemporalAcceptance();
        GlassDiagnostics.Event(
            $"settle window expired with nothing published — forcing fallback publish attempt {attempt}/{MaxSettleFallbacks}");

        if (Interlocked.Exchange(ref probing, 1) == 1)
        {
            // A round is already in flight — forcing a second concurrent capture would race it.
            // Give it a short window to land (its outcome handling runs the same publish path).
            Volatile.Write(ref settleUntil, Environment.TickCount64 + SettleRecoveryMs);
            Volatile.Write(ref settleStable, 0);
            UpdateTimerState();
            return;
        }

        try
        {
            var outcome = await Task.Run(() => ProbeCapture(forced: true));
            switch (outcome)
            {
                case ProbeOutcome.Published:
                    Volatile.Write(ref settlePublished, 1);
                    Volatile.Write(ref settleStable, 0);
                    LiquidGlassSurface.RefreshAllImmediate();
                    // The refresh just dropped frames on any busy surface; the close-out sweep
                    // arms their catch-up flags so the forced frame is still guaranteed.
                    SweepSettleCloseOut();
                    // A short confirmation window lets the normal stability rounds verify the
                    // settled frame and close on their own terms.
                    Volatile.Write(ref settleUntil, Environment.TickCount64 + SettleRecoveryMs);
                    Volatile.Write(ref settleStable, 0);
                    UpdateTimerState();
                    break;
                case ProbeOutcome.Unchanged:
                case ProbeOutcome.Silent when GlassSamplingPolicy.CountsAsIdle(
                    DesktopCapturer.WallpaperBackdrop.SourceSilenceMs, EffectiveIntervalMs):
                    // The desktop verifiably equals what the surfaces render — the "missing"
                    // update never existed. Close for good. An empty round only counts when the
                    // source itself has gone quiet; a source that is merely slower than the poll
                    // says nothing, so it falls through to the retry below.
                    CloseSettle();
                    break;
                default:
                    // Still nothing usable: retry within the bounded budget, then give up.
                    if (attempt >= MaxSettleFallbacks)
                    {
                        CloseSettle();
                    }
                    else
                    {
                        Volatile.Write(ref settleUntil, Environment.TickCount64 + SettleRecoveryMs);
                        Volatile.Write(ref settleStable, 0);
                        UpdateTimerState();
                    }
                    break;
            }
        }
        catch (Exception ex)
        {
            // Same contract as the tick: a failing probe must not kill the async path.
            GlassDiagnostics.Failure(ex);
            Volatile.Write(ref settleUntil, Environment.TickCount64 + SettleRecoveryMs);
            UpdateTimerState();
        }
        finally
        {
            Volatile.Write(ref probing, 0);
            if (Volatile.Read(ref frameWakeRequested) == 1) QueueTick();
        }
    }

    // ---- idle capture release ------------------------------------------------------------------
    // The desktop capture is the single largest allocation in the process — a full virtual desktop
    // in physical pixels, tens of MB on a large desktop — and with live sampling off nothing needs
    // it between renders: the blurred backdrops the glass actually samples are already built and
    // cached. Handing the capture (with its stale mask and probe buffer) back after a quiet spell
    // is what keeps a desktop that is merely *decorated* by widgets from paying for the sampling
    // pipeline forever. The next render re-captures on demand — the same path a fullscreen resume
    // already takes — and because the surface keeps drawing its previous material until the new
    // one publishes, the recapture is never visible as a flash.
    /// <summary>
    /// True when the user pinned the grace explicitly with DESKCANVAS_GLASS_IDLE_RELEASE_MS.
    /// An explicit configuration wins: pressure observation then never intervenes in the idle
    /// release timing (only the default grace is pressure-aware).
    /// </summary>
    private static readonly bool IdleReleaseGraceUserLocked = HasExplicitIdleReleaseEnv();

    /// <summary>How long the capture is kept after the last render demand. Overridable for checks.</summary>
    private static readonly int IdleReleaseGraceMs = ReadIdleReleaseGrace();

    private static bool HasExplicitIdleReleaseEnv()
    {
        var raw = Environment.GetEnvironmentVariable("DESKCANVAS_GLASS_IDLE_RELEASE_MS");
        return int.TryParse(raw, out var ms) && ms >= 0;
    }

    private static int ReadIdleReleaseGrace()
    {
        var raw = Environment.GetEnvironmentVariable("DESKCANVAS_GLASS_IDLE_RELEASE_MS");
        return int.TryParse(raw, out var ms) && ms >= 0 ? ms : 3 * 60_000;
    }

    /// <summary>When the last render demand arrived; drives the idle release.</summary>
    private static long lastFrameDemandAt = Environment.TickCount64;

    /// <summary>0/1 latch: at most one idle-release check is waiting at any time.</summary>
    private static int idleReleaseCheckArmed;

    // Pressure-aware grace (§14.3, first graded tier): under High pressure the default idle
    // grace shortens to a quarter so the largest single allocation is handed back sooner.
    // Hysteresis is consumer-local (two consecutive rounds of the same level before the
    // effective grace changes) — EvaluateIdleRelease runs only on the UI thread, so plain
    // fields need no lock. This only retimes the idle hand-back of the capture; sampling
    // cadence, rendering and every visible default stay untouched.
    private static DeskCanvas.Contracts.ResourcePressureLevel idlePressureLevel =
        DeskCanvas.Contracts.ResourcePressureLevel.None;
    private static DeskCanvas.Contracts.ResourcePressureLevel idlePressurePending =
        DeskCanvas.Contracts.ResourcePressureLevel.None;
    private static int idlePressureStreak;

    /// <summary>Raised whenever the wallpaper is invalidated (system wallpaper change, display change, or manual refresh).</summary>
    public static event Action? WallpaperInvalidated;

    public static WallpaperSnapshot Get()
    {
        // Every render — and the settings previews — passes through here, so this is the one place
        // that needs to know the capture is still wanted.
        NoteFrameDemand();

        // The cache owns one reference and the caller gets another; the caller releases it with
        // WallpaperSnapshot.Dispose. Nothing here is kept alive by the sampler — a capture is a full
        // desktop bitmap and live sampling replaces it ten times a second.
        // The AddRef happens under the Gate on purpose: Invalidate / DropStale run on other
        // threads and free the snapshot the moment the cache lets go, so between GetShared's
        // return and an AddRef here a concurrent swap could dispose the pixels under us.
        lock (Gate)
        {
            var snapshot = GetShared();
            snapshot.AddRef();
            return snapshot;
        }
    }

    /// <summary>
    /// Record that a render is about to sample the capture and make sure the idle check is armed.
    /// Called from <see cref="Get"/> — the single entry every glass render goes through.
    /// </summary>
    private static void NoteFrameDemand()
    {
        Volatile.Write(ref lastFrameDemandAt, Environment.TickCount64);
        // A render is about to sample the desktop, so the capture chain must be live. Activation is
        // idempotent and cheap; deactivation happens when the sampler releases the capture (idle
        // release, fullscreen suspension), and the next demand brings it straight back.
        DesktopCapturer.WallpaperBackdrop.SetActive(true);
        // Arm at the shortest grace a pressure round can shorten the default to, so a
        // High-pressure round actually releases the capture at the shortened time instead of
        // waiting out the full default grace before the first evaluation. With no pressure the
        // early check simply re-arms itself out to the full grace (one extra cheap tick).
        ScheduleIdleReleaseCheck(ShortestIdleGraceMs() + 500);
    }

    /// <summary>
    /// The shortest grace any pressure round can produce: an explicit env override is never
    /// shortened, otherwise the High tier's quarter of the default (floored at one second).
    /// </summary>
    private static int ShortestIdleGraceMs() =>
        IdleReleaseGraceUserLocked ? IdleReleaseGraceMs : Math.Max(1000, IdleReleaseGraceMs / 4);

    private static void ScheduleIdleReleaseCheck(int delayMs)
    {
        if (Interlocked.CompareExchange(ref idleReleaseCheckArmed, 1, 0) != 0) return;
        var delay = Math.Clamp(delayMs, 1000, IdleReleaseGraceMs + 500);
        _ = Task.Delay(delay).ContinueWith(_ => RunIdleReleaseCheck());
    }

    /// <summary>
    /// Hand the desktop capture back once nothing has asked for a frame for the effective idle
    /// grace (<see cref="EffectiveIdleReleaseGraceMs"/>: the configured grace, shortened under
    /// High ledger pressure unless the user pinned it via env). Runs on the UI thread: the
    /// decision reads surface state that only the UI thread may enumerate, and the release
    /// itself is thread-safe by design. Live sampling (when the user enabled it) owns the
    /// capture lifecycle, and a demand that arrives while the check waits simply re-arms it.
    /// </summary>
    private static void RunIdleReleaseCheck()
    {
        try
        {
            Interlocked.Exchange(ref idleReleaseCheckArmed, 0);
            if (Dispatcher.UIThread.CheckAccess()) EvaluateIdleRelease();
            else Dispatcher.UIThread.Post(EvaluateIdleRelease);
        }
        catch
        {
            // Idle maintenance must never surface as a widget failure.
        }
    }

    private static void EvaluateIdleRelease()
    {
        try
        {
            // The live sampler drives its own capture cadence, and a fullscreen suspension has
            // already released everything on purpose; releasing under either would only force an
            // immediate re-capture.
            if (liveSamplingEnabled || suspended)
                return;

            var grace = EffectiveIdleReleaseGraceMs();
            var idleFor = Environment.TickCount64 - Volatile.Read(ref lastFrameDemandAt);
            if (idleFor < grace || LiquidGlassSurface.AnySurfaceRendering)
            {
                ScheduleIdleReleaseCheck((int)Math.Max(1000, grace - idleFor));
                return;
            }

            if (!HasCachedCapture) return;

            Release();
            GlassDiagnostics.Event(
                $"idle release: desktop capture handed back after {idleFor / 1000}s without a render");
        }
        catch
        {
            // See RunIdleReleaseCheck.
        }
    }

    /// <summary>
    /// The idle grace this round actually honours. An explicit DESKCANVAS_GLASS_IDLE_RELEASE_MS
    /// always wins; otherwise the ledger-derived pressure level may shorten the default grace
    /// to a quarter under High pressure (Watch and None keep the default). Observation failure
    /// degrades to the configured grace — a failing snapshot must never lengthen or disable the
    /// idle release.
    /// </summary>
    private static int EffectiveIdleReleaseGraceMs()
    {
        if (IdleReleaseGraceUserLocked) return IdleReleaseGraceMs;
        try
        {
            var snapshot = DeskCanvas.Runtime.ResourceLedger.Instance.Snapshot();
            // Middle experimental budget tier as the observation cap (see MemoryTrimmerService).
            var cap = DeskCanvas.Contracts.ResourceBudget.Tiers[1].SoftCapBytes;
            var candidate = DeskCanvas.Contracts.ResourcePressureEvaluator.Evaluate(
                new DeskCanvas.Contracts.ResourcePressureState(
                    DeskCanvas.Contracts.ResourcePressureEvaluator.TotalReclaimableBytes(snapshot),
                    cap,
                    Rising: false));
            return AdvanceIdlePressureHysteresis(candidate) == DeskCanvas.Contracts.ResourcePressureLevel.High
                ? Math.Max(1000, IdleReleaseGraceMs / 4)
                : IdleReleaseGraceMs;
        }
        catch
        {
            return IdleReleaseGraceMs;
        }
    }

    /// <summary>
    /// Consumer-local hysteresis for the pressure level stream: a level change is adopted only
    /// after two consecutive rounds agree, so a metric hovering on a threshold cannot make the
    /// idle grace oscillate. UI-thread only (called from <see cref="EvaluateIdleRelease"/>).
    /// </summary>
    private static DeskCanvas.Contracts.ResourcePressureLevel AdvanceIdlePressureHysteresis(
        DeskCanvas.Contracts.ResourcePressureLevel candidate)
    {
        if (candidate == idlePressureLevel)
        {
            idlePressurePending = candidate;
            idlePressureStreak = 0;
            return idlePressureLevel;
        }
        if (candidate != idlePressurePending)
        {
            idlePressurePending = candidate;
            idlePressureStreak = 1;
            return idlePressureLevel;
        }
        idlePressureStreak++;
        if (idlePressureStreak >= 2)
        {
            idlePressureLevel = candidate;
            idlePressureStreak = 0;
        }
        return idlePressureLevel;
    }

    /// <summary>True while a capture (or its stale mask) is retained for rendering (diagnostics and checks).</summary>
    public static bool HasCachedCapture
    {
        get
        {
            lock (Gate)
            {
                return cached != null || stale != null;
            }
        }
    }

    /// <summary>Real capture bytes retained right now (diagnostics and checks).</summary>
    public static long RetainedCaptureBytes
    {
        get
        {
            lock (Gate)
            {
                long bytes = 0;
                if (cached?.CachedBitmap is { } cachedBitmap)
                    bytes += (long)cachedBitmap.RowBytes * cachedBitmap.Height;
                if (stale?.CachedBitmap is { } staleBitmap)
                    bytes += (long)staleBitmap.RowBytes * staleBitmap.Height;
                return bytes;
            }
        }
    }

    /// <summary>
    /// Reports the retained capture frames (<see cref="cached"/> plus the <see cref="stale"/>
    /// mask) to the shared resource ledger. Observation only; reentrant on <see cref="Gate"/>
    /// because Monitor locks are, so callers may hold the gate already.
    /// </summary>
    private static void ReportRetainedCapture()
    {
        lock (Gate)
        {
            var count = 0;
            long bytes = 0;
            if (cached?.CachedBitmap is { } cachedFrame) { count++; bytes += (long)cachedFrame.RowBytes * cachedFrame.Height; }
            if (stale?.CachedBitmap is { } staleFrame) { count++; bytes += (long)staleFrame.RowBytes * staleFrame.Height; }
            DeskCanvas.Runtime.ResourceLedger.Instance.Report("glass.wallpaper",
                DeskCanvas.Contracts.ResourceKind.GlassCapture, count, bytes,
                Environment.CurrentManagedThreadId.ToString());
        }
    }

}
