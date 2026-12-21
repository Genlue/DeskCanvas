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

public static partial class LiquidGlassWallpaper
{
    private static WallpaperSnapshot GetShared()
    {
        lock (Gate)
        {
            if (!OperatingSystem.IsWindows())
                return new WallpaperSnapshot(null, new SKColor(32, 38, 48));
            try
            {
                // Fullscreen suspension: the desktop capture was just released to hand its
                // memory to the covering application, and nothing that renders while covered
                // can be seen. Do NOT re-capture on demand — a resize, a theme flip or a
                // wallpaper event during a game would otherwise silently rebuild exactly what
                // SuspendAll released. Hand back whatever frame is still cached, or a flat
                // placeholder that degrades the glass to its cheap fallback; live sampling
                // restores a real frame on resume.
                if (suspended)
                {
                    if (cached is { LiveCapture: true }) return cached;
                    if (stale != null) return stale;
                    return new WallpaperSnapshot(null, new SKColor(32, 38, 48));
                }

                // Wallpaper-transition uniformity: while a settle window runs, individual surfaces
                // must NOT run their own captures — that race is what produced the "some cards show
                // the new wallpaper, some still show the old one" report. A switch is a one-to-two-
                // second cross-fade; each surface re-renders at its own moment, so per-surface
                // captures land on different fade steps (old frame, mid-fade blend, settled frame)
                // and get seeded into this shared cache at different instants. Here the window's
                // single-flight probe owns every capture instead, and each frame it publishes is
                // swept to all surfaces together; until the first publish, everyone keeps the last
                // good frame. (stale == null is a first-ever render — it must still capture.)
                if (cached == null && stale != null && SettleActive)
                    return stale;

                // Live sampling on: reuse the frame while it is fresh (so every widget samples
                // the same instant), otherwise grab a new one. Live sampling off: a slow refresh —
                // "静态材质" is a cadence, not a freeze (see below).
                if (liveSamplingEnabled)
                {
                    // A drag is the one moment live sampling switches model: the glass footprint
                    // sweeps across the desktop, so a region patch is outgrown by the card on
                    // every move and the backdrop clamps/snaps until the probe catches up. Hold
                    // one screen-anchored, full-desktop frame for the drag (re-cropped from the
                    // capture session's held texture) — the moving card then samples it in the
                    // same frame it is painted (LiquidGlassSurface.TryResolveLiveFrame), and
                    // region-limited live sampling resumes as soon as the drag ends.
                    if (LiquidGlassSurface.DragActive && !SnapshotCoversDesktop(cached))
                    {
                        var frozen = CaptureOnce(force: true);
                        if (frozen != null) return frozen;
                    }
                    if (CaptureOnce() is { } live && live.LiveCapture)
                        return live;
                }

                if (!liveSamplingEnabled)
                {
                    // Off does not mean "never sample again": a still desktop still gets a new frame
                    // every few seconds, because the wallpaper is not always as static as the switch
                    // implies (a slideshow rotation, a video wallpaper, a host that repaints late at
                    // start-up), and because the frozen patch is only valid while it holds the
                    // neighbourhood the cards sit in. That second half is the reported "关掉实时采样
                    // 后壁纸采样完全乱偏移": the first capture happens on the very first render, when
                    // exactly one surface has reported its rectangle, so the patch freezes as that one
                    // card's corner — every card that appears afterwards sits outside it and the
                    // shader clamps to the patch edge.
                    var frozen = cached is { LiveCapture: true } frozenFrame ? frozenFrame : null;
                    if (frozen == null)
                    {
                        if (CaptureOnce() is { } first) return first;
                    }
                    else
                    {
                        var now = Environment.TickCount64;
                        var interest = StaticCaptureInterest();
                        // Refresh on the slow clock, and as soon as the glass has moved outside
                        // what the last capture was asked for (a card that just appeared, a layout
                        // that grew). Tracking the requested rect — not the patch we actually got —
                        // is what keeps a monitor the host cannot cover from turning this into a
                        // capture every render.
                        if (!GlassSamplingPolicy.StaticRefreshDue(now, lastFrozenCaptureAt,
                                lastFrozenInterest, interest))
                            return frozen;

                        // One corrective attempt per cooldown, so a grab that keeps failing (or a
                        // burst of surfaces reporting their rectangles during one layout pass)
                        // cannot turn every render into a desktop copy.
                        if (!GlassSamplingPolicy.StaticRetryAllowed(now,
                                Volatile.Read(ref lastFrozenAttemptAt)))
                            return frozen;

                        if (CaptureOnce(force: true) is { } refreshed) return refreshed;

                        // The grab failed: the frozen frame is still the wallpaper the user has,
                        // so keep it instead of swapping in the static file for one bad round.
                        return frozen;
                    }
                }

                // Live sampling with a persistently unreadable host (a long MPO overlay
                // transition, a wallpaper engine restarting): the frozen last frame is the
                // wallpaper the user actually has — the static file is whatever image was last
                // set through Windows, a different picture entirely. Freezing beats swapping
                // to it.
                if (liveSamplingEnabled && stale != null)
                    return stale;

                return FromFileFallback();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                return cached ?? new WallpaperSnapshot(null, new SKColor(32, 38, 48));
            }
        }
    }

    // The static material's cadence and the "did the glass outgrow the patch" rule live in
    // GlassSamplingPolicy (see StaticRefreshDue), so they are assertable without a desktop.

    /// <summary>When a frozen static capture last succeeded (see <see cref="GetShared"/>).</summary>
    private static long lastFrozenCaptureAt;

    /// <summary>When a frozen static capture was last attempted, successful or not.</summary>
    private static long lastFrozenAttemptAt;

    /// <summary>
    /// The sampling region the last frozen capture was taken for — the region the glass had asked
    /// for, not the patch that came back. Tracking the request keeps a host that cannot cover the
    /// whole union from turning this into a capture every render (see <see cref="GetShared"/>).
    /// </summary>
    private static CaptureRect lastFrozenInterest;

    /// <summary>Force a fresh capture (e.g. the user pressed 刷新壁纸 or the wallpaper changed).</summary>
    public static void Invalidate()
    {
        WallpaperSnapshot? previousStale;
        lock (Gate)
        {
            previousStale = stale;
            // Keep the last good frame as the mask for a run of unusable captures: the very next
            // capture is the one most likely to come back flat (a wallpaper change is exactly
            // when hosts re-composite), and masking it avoids a one-round flat flash.
            stale = cached;
            cached = null;
            cachedKey = null;
        }

        // A real invalidation means content is changing (or about to): the probe must not idle
        // through it at the backoff rate.
        Volatile.Write(ref idleRounds, 0);

        // The temporal acceptance grid described the scene being replaced. A wallpaper switch is,
        // by definition, a wild jump against that scene — leaving the grid in place made the first
        // probes after the event read the NEW wallpaper as an MPO overlay transition and reject it
        // (the reported "sometimes not a single widget updates"). Retire it here and in
        // BeginSettle so the incoming frame validates against nothing and publishes immediately.
        // lastPublishedSamples stays: it still describes what the surfaces render. The resolved
        // host is deliberately NOT forgotten — host invalidation is the capture's own self-healing
        // path (NoteUnusableCapture), not an invalidation concern.
        ResetTemporalAcceptance();
        // A wallpaper/display change is exactly the moment the capture source can change its
        // answer (a wallpaper engine starting, a monitor arriving): re-arm host capture even if the
        // last round was refused by UIPI.
        DesktopCapturer.ClearHostBlock();

        Interlocked.Exchange(ref lastRoundAt, Environment.TickCount64);
        previousStale?.Dispose();
        ReportRetainedCapture();

        NotifyInvalidated();
    }

    /// <summary>
    /// Drop the cached desktop capture and its decoded bitmap.
    /// <para>
    /// Called while every attached screen is covered by a fullscreen application: the capture is
    /// a full virtual desktop at physical resolution — the single largest allocation in the
    /// process (tens of megabytes with several monitors) — and nothing can be looking at glass
    /// right then. The next <see cref="Get"/> re-captures on demand. Releasing here only drops the
    /// cache's own reference: a render that is still holding one keeps the pixels valid until it
    /// lets go.
    /// </para>
    /// </summary>
    public static void Release()
    {
        WallpaperSnapshot? old;
        WallpaperSnapshot? oldStale;
        lock (Gate)
        {
            old = cached;
            cached = null;
            cachedKey = null;
            oldStale = stale;
            stale = null;
        }

        // Hand the capture session back too: an idle release is exactly "nobody is looking", so the
        // frame pool and the held frame should not outlive it. The next demand re-activates.
        DesktopCapturer.WallpaperBackdrop.SetActive(false);

        old?.Dispose();
        oldStale?.Dispose();
        ReportRetainedCapture();
    }

    private static void NotifyInvalidated()
    {
        try
        {
            if (Dispatcher.UIThread.CheckAccess()) WallpaperInvalidated?.Invoke();
            else Dispatcher.UIThread.Post(() => WallpaperInvalidated?.Invoke());
        }
        catch
        {
            try { WallpaperInvalidated?.Invoke(); } catch { }
        }
    }

    /// <summary>
    /// The region a frozen capture is taken for. With live sampling off the desktop is captured as
    /// one screen-anchored frame — the <b>whole virtual desktop</b> — instead of a patch around the
    /// glass currently on screen.
    /// <para>
    /// This is what makes dragging a widget smooth. A patch only covers where the cards were when
    /// it was taken: while a card moves across the desktop it keeps outgrowing the patch, and the
    /// period between the first outgrow and the next allowed re-capture (the static retry cooldown,
    /// plus the capture's own cost) is spent clamping every outside sample to the patch edge —
    /// the backdrop visibly judders and snaps each time a fresh patch lands. A whole-desktop frame
    /// never outgrows anything, so a drag does not capture, re-crop or rebuild the shared atlas at
    /// all: the material stays anchored to desktop coordinates and the glass simply slides over it.
    /// </para>
    /// <para>With live sampling on (animated wallpapers) the union of the glass footprints stays
    /// the sampling unit, because a whole-desktop readback per frame is not affordable there.</para>
    /// </summary>
    private static CaptureRect StaticCaptureInterest() =>
        !liveSamplingEnabled || LiquidGlassSurface.DragActive
            ? GlassInterest.VirtualScreen
            : GlassInterest.SamplingRegion();

    /// <summary>
    /// True when the shared snapshot already covers the whole virtual desktop in desktop pixels
    /// (the frame a drag freeze needs). A region patch or the static-file fallback answers false.
    /// </summary>
    private static bool SnapshotCoversDesktop(WallpaperSnapshot? snapshot)
    {
        if (snapshot is not { LiveCapture: true } || snapshot.CachedBitmap is not { } bmp) return false;
        var desktop = GlassInterest.VirtualScreen;
        return snapshot.RegionX <= desktop.Left && snapshot.RegionY <= desktop.Top
            && snapshot.RegionX + bmp.Width >= desktop.Right
            && snapshot.RegionY + bmp.Height >= desktop.Bottom;
    }

    private static WallpaperSnapshot? CaptureOnce(bool force = false)
    {
        // A captured frame stays valid until something explicitly invalidates it — the live sampler
        // on its next tick, a wallpaper change, a display change or a fullscreen transition. It is
        // deliberately NOT expired on a timer: keying the life of the frame to the sampling interval
        // meant that at a small interval the widgets stopped sharing one capture (and one shared
        // backdrop build) and each paid for its own, which is exactly backwards.
        // `force` is the one exception: with live sampling off the frozen frame is only valid while
        // it still covers the glass, and re-freezing for a layout that outgrew it has to look past
        // the cache (see GetShared).
        if (!force && cached is { LiveCapture: true }) return cached;

        // The region this capture is honouring, read before the grab. The frozen frame is valid for
        // what the glass ASKED for, not for whatever the layout had grown to by the time the grab
        // returned — recording it afterwards is how a patch stayed "covered" while the layout had
        // already outgrown it.
        var interest = StaticCaptureInterest();
        Volatile.Write(ref lastFrozenAttemptAt, Environment.TickCount64);

        // Two attempts: a wallpaper host can vanish mid-transition (monitor hot-plug, a
        // wallpaper engine restarting) and re-resolving usually succeeds on the second try.
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var bmp = DesktopCapturer.CaptureBitmap(out var flat, out var region, out var unchanged,
                freshOnly: true, out var pooled, fullDesktop: !liveSamplingEnabled || LiquidGlassSurface.DragActive);
            if (unchanged)
            {
                // Nothing new arrived from the capture source and the region did not move: the
                // frame already in hand still covers what this round was asked for. Re-arming the
                // slow clock is the whole cost of the round — no GPU copy, no readback, no atlas
                // rebuild, so the periodic static refresh cannot hitch a moving card.
                WallpaperSnapshot? kept = null;
                lock (Gate)
                {
                    if (cached is { LiveCapture: true })
                    {
                        MarkFrozenCaptureLocked(interest);
                        kept = cached;
                    }
                }
                if (kept != null) return kept;
                continue;
            }
            var jumped = false;

            if (bmp != null && !flat)
            {
                var identity = DesktopCapturer.SampleGrid(bmp, IdentityColumns, IdentityRows);
                if (MatchesLastPublished(identity)
                    && (cached is { LiveCapture: true } || stale is { LiveCapture: true }))
                {
                    // The desktop is pixel-identical to the frame the surfaces already render
                    // from. Publishing a replacement would look exactly the same yet force every
                    // card to rebuild its atlas and re-upload the backdrop, so keep the snapshot
                    // that is already shared (promoting stale when an invalidation parked the
                    // outgoing frame there).
                    PatchBitmapPool.Release(bmp, pooled);
                    firstUnusableAt = 0;
                    WallpaperSnapshot? kept;
                    lock (Gate)
                    {
                        // Also reached off the Gate by the static pacer, so the swap is locked like
                        // the publish below.
                        kept = cached is { LiveCapture: true } ? cached : stale;
                        if (cached == null && stale != null)
                        {
                            cached = stale;
                            stale = null;
                            cachedKey = null;
                        }
                        if (kept != null) MarkFrozenCaptureLocked(interest);
                    }
                    Interlocked.Exchange(ref lastCaptureAt, Environment.TickCount64);
                    if (kept != null) return kept;
                }

                var samples = DesktopCapturer.SampleGrid(bmp);
                if (lastAcceptedSamples != null
                    && lastAcceptedHost == DesktopCapturer.ResolvedHost
                    && lastAcceptedRegion == region
                    && DesktopCapturer.IsWildJump(samples, lastAcceptedSamples))
                {
                    // Almost nothing this frame shows matches the last accepted frame: an MPO
                    // overlay transition handed us the bare redirection surface instead of the
                    // wallpaper. Publish it and every glass card blinks to a solid colour.
                    PatchBitmapPool.Release(bmp, pooled);
                    bmp = null;
                    jumped = true;
                }
                else
                {
                    lock (SampleGate)
                    {
                        lastAcceptedSamples = samples;
                        lastAcceptedRegion = region;
                        lastPublishedSamples = identity;
                    }
                }
            }
            else if (bmp != null && flat)
            {
                PatchBitmapPool.Release(bmp, pooled);
                bmp = null;
            }

            if (bmp == null)
            {
                // Nothing usable this attempt. Mask with the last good frame for a short grace
                // instead of flashing the glass to a flat card / the static file for a round —
                // the usual cause clears within a few sampling rounds. Once the failure outlives
                // the grace, the normal fallback chain takes over; a persistently unusable host
                // is also forgiven so it is re-resolved with full validation instead of trusted.
                NoteUnusableCapture(flat, jumped);
                var now = Environment.TickCount64;
                if (now - firstUnusableAt < UnusableGraceMs && stale != null)
                    return stale;
                continue;
            }

            firstUnusableAt = 0;
            lastAcceptedHost = DesktopCapturer.ResolvedHost;

            var snapshot = WallpaperSnapshot.FromBitmap(null, new SKColor(32, 38, 48), bmp, live: true,
                regionX: region.Left, regionY: region.Top, pooled: pooled);
            WallpaperSnapshot? old;
            lock (Gate)
            {
                old = cached;
                cached = snapshot;
                cachedKey = null;
                DropStale();
                MarkFrozenCaptureLocked(interest);
            }

            // Frame coherence: every surface asked for a frame from now on samples this one, so a
            // round costs one desktop grab and one backdrop build however many widgets are on screen.
            Interlocked.Exchange(ref lastCaptureAt, Environment.TickCount64);
            Interlocked.Increment(ref captureCount);
            // Only the cache's reference goes; a render still using the previous frame keeps it.
            old?.Dispose();
            ReportRetainedCapture();
            return snapshot;
        }
        return null;
    }

    /// <summary>
    /// Record that a frozen capture succeeded and what region it was asked for. Callers must hold
    /// <see cref="Gate"/>: the frozen refresh rules read both fields while deciding whether the
    /// patch still covers the glass.
    /// </summary>
    private static void MarkFrozenCaptureLocked(CaptureRect interest)
    {
        lastFrozenCaptureAt = Environment.TickCount64;
        lastFrozenInterest = interest;
    }

    /// <summary>
    /// What one probe round established. Drives the idle backoff in the tick: only
    /// <see cref="Unchanged"/> is evidence that the desktop is standing still — the other
    /// non-publishing outcome observed nothing and must not stretch the interval. Internal
    /// because the deadline fallback's check seam (<see cref="ForcedProbeOverride"/>) is typed
    /// on it.
    /// </summary>
    internal enum ProbeOutcome
    {
        /// <summary>New wallpaper content was published; the surfaces were refreshed.</summary>
        Published,
        /// <summary>A frame arrived and is pixel-identical to the published one — the desktop really is still.</summary>
        Unchanged,
        /// <summary>
        /// The capture source produced <b>no frame at all</b> this round and the region did not
        /// move. Says nothing on its own about whether the desktop is still: a session that is
        /// merely slower than the poll looks exactly like this. The tick decides with
        /// <see cref="GlassSamplingPolicy.CountsAsIdle"/> before treating it as idle.
        /// </summary>
        Silent,
        /// <summary>Nothing was observed: the capture failed, was flat or was an overlay transition.</summary>
        Unusable,
    }

    /// <summary>
    /// One live-sampling probe: capture the wallpaper host and publish the frame only when its
    /// pixels differ from the one every glass surface is already showing. Returns
    /// <see cref="ProbeOutcome.Published"/> when a new frame went out (the caller refreshes the
    /// surfaces), <see cref="ProbeOutcome.Unchanged"/> when a frame arrived and is pixel-identical
    /// to what is already showing, <see cref="ProbeOutcome.Silent"/> when the source produced
    /// nothing at all this round (which the tick must not read as "still desktop" on its own), and
    /// <see cref="ProbeOutcome.Unusable"/> when the capture produced nothing usable (masked by the
    /// previous frame as before).
    /// <para>
    /// Runs on a worker outside the wallpaper Gate and single-flighted by the tick; the only
    /// shared mutable state it touches is swap-under-lock (the published snapshot, the sample
    /// grids) and the atomics the rest of the class already uses.
    /// </para>
    /// </summary>
    /// <summary>
    /// Whether a probe round is wanted at all: the user's live-sampling switch, or a running
    /// wallpaper-change settle window — which must keep probing even with live sampling off,
    /// because the watcher path has no other publisher (see <see cref="BeginSettle"/>). Extracted
    /// so the guard is assertable without capturing a real desktop.
    /// </summary>
    internal static bool ProbeWanted => !suspended && (liveSamplingEnabled || SettleActive);

    /// <summary>
    /// Check seam: stands in for a forced probe round so the settle deadline fallback is drivable
    /// without a real desktop. Holds the <see cref="ProbeOutcome"/> value to return (cast from
    /// int to keep the field reflection-friendly without generics over the nested enum); null in
    /// the app and never set by production code.
    /// </summary>
    internal static int? ForcedProbeOverride = null;

    private static ProbeOutcome ProbeCapture()
    {
        return ProbeCapture(forced: false);
    }

    /// <summary>
    /// Last probe outcome that was traced, so the live sampler's behaviour is observable without
    /// logging ten times a second: "is it running, and what does it see" is otherwise only inferable
    /// from the absence of publishes.
    /// </summary>
    private static int lastTracedProbe = -1;

    private static void TraceProbe(ProbeOutcome outcome, string detail)
    {
        var value = (int)outcome;
        if (value == lastTracedProbe) return;
        lastTracedProbe = value;
        GlassDiagnostics.Event($"[sample] probe → {outcome} ({detail})");
    }

    private static ProbeOutcome ProbeCapture(bool forced)
    {
        // The enabled/suspended state is re-checked here: the tick queued this probe a moment ago
        // and a fullscreen transition may have landed in between. A settle window probes even with
        // live sampling off — this guard used to reject those probes outright, which silently
        // disabled the whole wallpaper-change convergence: the change-instant capture (mid-fade or
        // an MPO overlay artifact) froze on every glass card until an unrelated event re-rendered.
        // The deadline fallback (RunSettleDeadlineFallback) probes with forced: true — its window
        // has already expired, so SettleActive is false and the ordinary guard would refuse the
        // very round the fallback exists to run.
        if (ForcedProbeOverride is { } forcedOutcome) return (ProbeOutcome)forcedOutcome;
        if (!forced && !ProbeWanted) return ProbeOutcome.Unusable;

        if (liveSamplingEnabled && LiquidGlassSurface.DragActive)
        {
            // The drag freeze owns the shared snapshot (see GetShared): a probe publishing a
            // region patch would tear the full-desktop frame the moving cards sample from.
            TraceProbe(ProbeOutcome.Silent, "drag freeze — screen-anchored frame held");
            return ProbeOutcome.Silent;
        }

        SKBitmap? bmp = null;
        var pooled = false;
        var published = false;
        try
        {
            bmp = DesktopCapturer.CaptureBitmap(out var flat, out var region, out var unchanged, freshOnly: true,
                out pooled, fullDesktop: !liveSamplingEnabled);

            if (unchanged)
            {
                // No new frame and the region did not move. The still-desktop fast path — one
                // TryGetNextFrame, no copy, no allocation — but "no frame" is not by itself proof
                // that the desktop is still (see ProbeOutcome.Silent), so the tick, not this
                // method, decides whether the idle stretch may grow.
                firstUnusableAt = 0;
                TraceProbe(ProbeOutcome.Silent, "no new frame from the capture source");
                return ProbeOutcome.Silent;
            }

            if (bmp == null)
            {
                NoteUnusableCapture(flat: false, jumped: false);
                TraceProbe(ProbeOutcome.Unusable, "capture produced no pixels");
                return ProbeOutcome.Unusable;
            }
            if (flat)
            {
                PatchBitmapPool.Release(bmp, pooled);
                NoteUnusableCapture(flat: true, jumped: false);
                TraceProbe(ProbeOutcome.Unusable, "flat frame");
                return ProbeOutcome.Unusable;
            }

            var identity = DesktopCapturer.SampleGrid(bmp, IdentityColumns, IdentityRows);
            if (MatchesLastPublished(identity))
            {
                // Pixel-identical to the published frame: publish nothing. The buffer goes back to
                // the pool it came from — at the live cadence this branch runs many times between
                // two publishes, and disposing it instead would hand the allocator a 14 MB block per
                // round.
                firstUnusableAt = 0;
                var unchangedSize = $"{bmp.Width}x{bmp.Height}";
                PatchBitmapPool.Release(bmp, pooled);
                TraceProbe(ProbeOutcome.Unchanged, $"{unchangedSize} identical to the published frame");
                return ProbeOutcome.Unchanged;
            }

            var samples = DesktopCapturer.SampleGrid(bmp);
            bool jumped;
            lock (SampleGate)
            {
                jumped = lastAcceptedSamples != null
                         && lastAcceptedHost == DesktopCapturer.ResolvedHost
                         && lastAcceptedRegion == region
                         && DesktopCapturer.IsWildJump(samples, lastAcceptedSamples);
            }
            if (jumped)
            {
                PatchBitmapPool.Release(bmp, pooled);
                NoteUnusableCapture(flat: false, jumped: true);
                TraceProbe(ProbeOutcome.Unusable, "wild jump (overlay transition?)");
                return ProbeOutcome.Unusable;
            }

            // Genuinely new content: publish it exactly as CaptureOnce would.
            var snapshot = WallpaperSnapshot.FromBitmap(null, new SKColor(32, 38, 48), bmp, live: true,
                regionX: region.Left, regionY: region.Top, pooled: pooled);
            // Ownership has moved into the snapshot, and this has to be recorded *before* anything
            // else runs: every step below (a replaced frame's Dispose, the ledger, the invalidation
            // event raised into widget code) can throw, and the catch above releases the buffer when
            // it still believes the capture owns it. Releasing a buffer that `cached` is already
            // publishing puts those pixels back in the pool, and the next capture overwrites them —
            // which the glass renders as a wallpaper sampled from the wrong region.
            published = true;

            WallpaperSnapshot? old;
            lock (Gate)
            {
                old = cached;
                cached = snapshot;
                cachedKey = null;
                DropStale();
            }
            lock (SampleGate)
            {
                lastAcceptedSamples = samples;
                lastPublishedSamples = identity;
                lastAcceptedHost = DesktopCapturer.ResolvedHost;
                lastAcceptedRegion = region;
            }
            firstUnusableAt = 0;
            Interlocked.Exchange(ref lastCaptureAt, Environment.TickCount64);
            Interlocked.Increment(ref captureCount);
            // Only the cache's reference goes; a render still using the previous frame keeps it.
            old?.Dispose();
            ReportRetainedCapture();
            // The glyph glass (the clock) and the popups re-render against the newer frame; the
            // live tick used to raise this every round through Invalidate, so this keeps their
            // contract while only real change raises it now.
            NotifyInvalidated();
            // The origin is part of the identity of a published frame: a patch whose content does
            // not sit where this says it does is the whole "sampling is offset" family of reports,
            // and it is invisible in a trace that only names the size.
            TraceProbe(ProbeOutcome.Published,
                $"{bmp.Width}x{bmp.Height} @ ({region.Left},{region.Top}) new content");
            return ProbeOutcome.Published;
        }
        catch
        {
            // Ownership by stage: nothing was published → the capture bitmap (pooled or fresh) is
            // still ours; once published the snapshot owns the pixels and the buffer is gone.
            if (!published) PatchBitmapPool.Release(bmp, pooled);
            throw;
        }
    }

    /// <summary>
    /// Shared bookkeeping for a capture that produced nothing usable: the grace window, the
    /// diagnostics event and, once the failure persists, forgiving the remembered host so it is
    /// re-resolved with full validation. Reentrant on <see cref="Gate"/>: CaptureOnce calls this
    /// holding the wallpaper Gate, the probe does not.
    /// </summary>
    private static void NoteUnusableCapture(bool flat, bool jumped)
    {
        lock (Gate)
        {
            var now = Environment.TickCount64;
            if (firstUnusableAt == 0)
            {
                firstUnusableAt = now;
                GlassDiagnostics.Event(flat ? "wallpaper capture flat — masking with the previous frame"
                    : jumped ? "wallpaper capture jumped (overlay transition?) — masking with the previous frame"
                    : "wallpaper capture failed — masking with the previous frame");
            }
            else if (now - firstUnusableAt >= UnusableGraceMs)
            {
                DesktopCapturer.ForgetResolvedHost();
                // Forgiving the host alone cannot unstick a genuinely new wallpaper: the temporal
                // check would keep comparing every incoming frame against the OLD scene's grid and
                // rejecting it as an overlay transition — a wallpaper switch IS a wild jump against
                // the scene it replaced, and unlike a transition it never settles back to the old
                // content. Retire the acceptance reference too, so the next capture validates
                // against nothing and publishes; the grids re-arm from the current scene then.
                // lastPublishedSamples stays: it still describes what the surfaces render.
                // (The branch deliberately covers plain capture FAILURES too, not only flat/jumped
                // frames: a run of null captures — every host refusing to print, a GDI failure —
                // used to never reach any recovery at all, because there was no frame to classify.)
                lock (SampleGate)
                {
                    lastAcceptedSamples = null;
                    lastAcceptedHost = IntPtr.Zero;
                    lastAcceptedRegion = default;
                }
                GlassDiagnostics.Event("unusable wallpaper capture persisted — re-resolving the wallpaper host");
            }
        }
    }

    /// <summary>
    /// Retire the temporal acceptance grid (<c>lastAcceptedSamples</c>/<c>lastAcceptedHost</c>).
    /// Two call sites share the invariant: the capture source itself changing (window host ⇄
    /// screen BitBlt, see <see cref="DesktopCapturer"/>) — the two sources look very different for
    /// the same desktop and the wild-jump check would read the first frame from the new source as
    /// an overlay transition — and every wallpaper-change entry point
    /// (<see cref="Invalidate"/>/<see cref="BeginSettle"/>, see the doc there): a new wallpaper is,
    /// against the scene the grid describes, a wild jump by definition. With nothing to compare
    /// against, the next frame validates as fresh and publishes. Internal because
    /// <see cref="DesktopCapturer"/>'s source transitions (the diagnostic screen override leaving)
    /// call it too (same source-change rationale).
    /// </summary>
    internal static void ResetTemporalAcceptance()
    {
        lock (SampleGate)
        {
            lastAcceptedSamples = null;
            lastAcceptedHost = IntPtr.Zero;
            lastAcceptedRegion = default;
        }
    }

    /// <summary>
    /// True when <paramref name="samples"/> matches the identity grid of the frame that is already
    /// published — every cell within <see cref="IdentityTolerance"/> per channel. A match means
    /// the desktop has not visibly moved since the surfaces last rendered: the glass they show is
    /// still exactly what a fresh render would produce.
    /// </summary>
    private static bool MatchesLastPublished(int[] samples)
    {
        lock (SampleGate)
        {
            var previous = lastPublishedSamples;
            if (previous == null || previous.Length != samples.Length) return false;
            for (var i = 0; i < samples.Length; i++)
            {
                var a = samples[i];
                var b = previous[i];
                if (Math.Abs(((a >> 16) & 255) - ((b >> 16) & 255)) > IdentityTolerance
                    || Math.Abs(((a >> 8) & 255) - ((b >> 8) & 255)) > IdentityTolerance
                    || Math.Abs((a & 255) - (b & 255)) > IdentityTolerance)
                {
                    return false;
                }
            }
            return true;
        }
    }

    /// <summary>Drop the masking frame. Callers must hold <see cref="Gate"/>; in-flight renders keep their own references.</summary>
    private static void DropStale()
    {
        var old = stale;
        stale = null;
        old?.Dispose();
        ReportRetainedCapture();
    }

    /// <summary>
    /// How often the wallpaper file is re-validated while it is the active source. The image on
    /// disk only changes through the shell — <see cref="WallpaperWatcherService"/> invalidates the
    /// cache for that — so re-reading the registry and the file timestamp on every surface prepare
    /// (dozens per frame) would be pure overhead.
    /// </summary>
    private const int FileProbeIntervalMs = 1000;

    private static long lastFileProbeAt;

    /// <summary>
    /// The wallpaper image itself (Windows' transcoded copy + the registry placement), used
    /// whenever the live host cannot be read — live sampling off, or every host refused by UIPI.
    /// This is the wallpaper by definition: no windows, no icons, no compositor content.
    /// </summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static WallpaperSnapshot FromFileFallback()
    {
        if (cached is { LiveCapture: false }
            && Environment.TickCount64 - Volatile.Read(ref lastFileProbeAt) < FileProbeIntervalMs)
            return cached;
        Volatile.Write(ref lastFileProbeAt, Environment.TickCount64);

        var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            @"Microsoft\Windows\Themes\TranscodedWallpaper");
        if (!File.Exists(path)) path = InteropService.GetWallpaperPath();
        using var desktop = Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop");
        using var colors = Registry.CurrentUser.OpenSubKey(@"Control Panel\Colors");
        var style = desktop?.GetValue("WallpaperStyle") as string ?? "10";
        var tile = desktop?.GetValue("TileWallpaper") as string == "1";
        var rgb = (colors?.GetValue("Background") as string ?? "32 38 48").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var background = rgb.Length == 3 && byte.TryParse(rgb[0], out var r) && byte.TryParse(rgb[1], out var g) && byte.TryParse(rgb[2], out var b)
            ? new SKColor(r, g, b) : new SKColor(32, 38, 48);
        var exists = File.Exists(path);
        var key = $"{path}|{(exists ? File.GetLastWriteTimeUtc(path).Ticks : 0)}|{style}|{tile}|{background}";
        if (cachedKey == key && cached is { LiveCapture: false }) return cached;
        var bytes = exists ? File.ReadAllBytes(path) : null;
        SKBitmap? bmp = null;
        if (bytes != null)
        {
            try
            {
                bmp = SKBitmap.Decode(bytes);
                bmp?.SetImmutable();
            }
            catch { }
        }
        var old = cached;
        cached = WallpaperSnapshot.FromBitmap(bytes, background, bmp, style, tile);
        cachedKey = key;
        old?.Dispose();
        // The static file is the source of truth now, so the last live frame no longer masks
        // anything — release it.
        DropStale();
        ReportRetainedCapture();
        return cached;
    }
}
