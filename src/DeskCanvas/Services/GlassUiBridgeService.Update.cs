using System;
using System.Diagnostics;
using System.IO;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DeskCanvas.Services;

/// <summary>
/// Software-update secondary window state and IPC surface. The GlassDesign shell page
/// (pages_update.rs) polls <c>update.getState</c> while downloading and drives every action
/// through the methods below, so the old Avalonia UpdatePopup is no longer needed.
/// </summary>
public sealed partial class GlassUiBridgeService
{
    private const string UpdatePhaseIdle = "idle";
    private const string UpdatePhaseAvailable = "available";
    private const string UpdatePhaseDownloading = "downloading";
    private const string UpdatePhaseCompleted = "completed";
    private const string UpdatePhaseError = "error";

    private readonly object updateSync = new();
    private ReleaseInfo? pendingUpdateInfo;
    private string updatePhase = UpdatePhaseIdle;
    private double updatePercent = -1;
    private long updateDownloaded;
    private long updateTotal;
    private string? updateError;
    private string? updateDownloadedFilePath;
    private CancellationTokenSource? updateDownloadCts;
    private int updateGeneration;

    /// <inheritdoc />
    public bool OpenUpdateWindow(ReleaseInfo info)
    {
        if (info is null) return false;

        CancellationTokenSource? toCancel = null;
        lock (updateSync)
        {
            var sameRelease = pendingUpdateInfo != null
                && pendingUpdateInfo.Version == info.Version
                && string.Equals(pendingUpdateInfo.DownloadUrl, info.DownloadUrl, StringComparison.Ordinal);
            pendingUpdateInfo = info;

            var keepActive = sameRelease
                && (updatePhase == UpdatePhaseDownloading
                    || (updatePhase == UpdatePhaseCompleted
                        && updateDownloadedFilePath is { } done
                        && File.Exists(done)));
            if (!keepActive)
            {
                toCancel = DetachUpdateDownloadLocked();
                updatePhase = UpdatePhaseAvailable;
                updatePercent = -1;
                updateDownloaded = 0;
                updateTotal = info.AssetFileSize > 0 ? info.AssetFileSize : 0;
                updateError = null;
                updateDownloadedFilePath = null;
            }
        }

        TryCancelUpdateDownload(toCancel);
        return TryLaunchShell("--mode update", singleInstanceKey: "update");
    }

    private JsonObject BuildUpdateState()
    {
        lock (updateSync)
            return BuildUpdateStateLocked();
    }

    private JsonObject BuildUpdateStateLocked()
    {
        var info = pendingUpdateInfo;
        var canInstall = !string.IsNullOrWhiteSpace(updateDownloadedFilePath) && File.Exists(updateDownloadedFilePath);
        return new JsonObject
        {
            ["hasUpdate"] = info is not null,
            ["version"] = info?.Version.ToString() ?? string.Empty,
            ["tagName"] = info?.TagName ?? string.Empty,
            ["title"] = info?.Title ?? string.Empty,
            ["changelog"] = info?.Changelog ?? string.Empty,
            ["releasePageUrl"] = info?.ReleasePageUrl ?? string.Empty,
            ["hasDownload"] = !string.IsNullOrWhiteSpace(info?.DownloadUrl),
            ["assetFileName"] = info?.AssetFileName ?? string.Empty,
            ["assetFileSize"] = info?.AssetFileSize ?? 0,
            ["phase"] = updatePhase,
            ["percent"] = double.IsFinite(updatePercent) ? Math.Round(updatePercent, 1) : -1,
            ["downloaded"] = updateDownloaded,
            ["total"] = updateTotal,
            ["error"] = updateError ?? string.Empty,
            ["canInstall"] = canInstall,
        };
    }

    private JsonNode StartUpdateDownload()
    {
        ReleaseInfo? info;
        CancellationTokenSource runCts;
        int generation;

        lock (updateSync)
        {
            info = pendingUpdateInfo;
            if (info is null || string.IsNullOrWhiteSpace(info.DownloadUrl))
                return BuildUpdateStateLocked();

            if (updatePhase == UpdatePhaseDownloading)
                return BuildUpdateStateLocked();

            if (updatePhase == UpdatePhaseCompleted
                && updateDownloadedFilePath is { } done
                && File.Exists(done))
            {
                return BuildUpdateStateLocked();
            }

            // Detach any stale generation (defensive) and start a fresh one.
            DetachUpdateDownloadLocked();
            generation = updateGeneration;
            runCts = new CancellationTokenSource();
            updateDownloadCts = runCts;
            updatePhase = UpdatePhaseDownloading;
            updatePercent = -1;
            updateDownloaded = 0;
            updateTotal = info.AssetFileSize > 0 ? info.AssetFileSize : 0;
            updateError = null;
            updateDownloadedFilePath = null;
        }

        _ = RunUpdateDownloadAsync(info, generation, runCts);
        return BuildUpdateState();
    }

    private async Task RunUpdateDownloadAsync(ReleaseInfo info, int generation, CancellationTokenSource cts)
    {
        var progress = new UpdateDownloadProgress(this, generation);
        try
        {
            var path = await updateService.DownloadInstallerAsync(info, progress, cts.Token).ConfigureAwait(false);
            lock (updateSync)
            {
                if (generation == updateGeneration)
                {
                    updatePhase = UpdatePhaseCompleted;
                    updatePercent = 100;
                    updateDownloadedFilePath = path;
                    if (updateTotal <= 0) updateTotal = updateDownloaded;
                    updateError = null;
                    if (ReferenceEquals(updateDownloadCts, cts)) updateDownloadCts = null;
                }
            }
        }
        catch (OperationCanceledException)
        {
            lock (updateSync)
            {
                if (generation == updateGeneration)
                {
                    updatePhase = UpdatePhaseAvailable;
                    updatePercent = -1;
                    updateDownloaded = 0;
                    updateError = null;
                    if (ReferenceEquals(updateDownloadCts, cts)) updateDownloadCts = null;
                }
            }
        }
        catch (Exception ex)
        {
            lock (updateSync)
            {
                if (generation == updateGeneration)
                {
                    updatePhase = UpdatePhaseError;
                    updateError = ex.Message;
                    if (ReferenceEquals(updateDownloadCts, cts)) updateDownloadCts = null;
                }
            }
        }
        finally
        {
            cts.Dispose();
        }
    }

    private JsonNode CancelUpdateDownload()
    {
        CancellationTokenSource? toCancel = null;
        lock (updateSync)
        {
            if (updatePhase == UpdatePhaseDownloading)
            {
                toCancel = DetachUpdateDownloadLocked();
                updatePhase = UpdatePhaseAvailable;
                updatePercent = -1;
                updateDownloaded = 0;
                updateError = null;
            }
        }

        TryCancelUpdateDownload(toCancel);
        return BuildUpdateState();
    }

    private JsonNode LaterUpdate()
    {
        // "Later" only aborts an in-flight download; a completed installer stays cached so the
        // next prompt for the same release can install without downloading again.
        CancellationTokenSource? toCancel = null;
        lock (updateSync)
        {
            if (updatePhase == UpdatePhaseDownloading)
            {
                toCancel = DetachUpdateDownloadLocked();
                updatePhase = UpdatePhaseAvailable;
                updatePercent = -1;
                updateDownloaded = 0;
                updateError = null;
            }
        }

        TryCancelUpdateDownload(toCancel);
        return BuildUpdateState();
    }

    private JsonNode SkipUpdate()
    {
        CancellationTokenSource? toCancel = null;
        ReleaseInfo? info;
        lock (updateSync)
        {
            toCancel = DetachUpdateDownloadLocked();
            info = pendingUpdateInfo;
            pendingUpdateInfo = null;
            updatePhase = UpdatePhaseIdle;
            updatePercent = -1;
            updateDownloaded = 0;
            updateTotal = 0;
            updateError = null;
            updateDownloadedFilePath = null;
        }

        TryCancelUpdateDownload(toCancel);
        if (info is not null)
        {
            try { updateService.SkipVersion(info.Version); }
            catch (Exception ex) { GlassDiagnostics.Event($"[Update] failed to skip version: {ex.Message}"); }
        }
        return BuildUpdateState();
    }

    private JsonNode InstallUpdate()
    {
        string? path;
        lock (updateSync) path = updateDownloadedFilePath;

        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            lock (updateSync)
            {
                if (updatePhase != UpdatePhaseDownloading)
                {
                    updatePhase = UpdatePhaseError;
                    updateError = "安装包文件不存在，请重新下载。";
                }
            }
            return BuildUpdateState();
        }

        try
        {
            updateService.LaunchInstallerAndExit(path);
        }
        catch (Exception ex)
        {
            lock (updateSync)
            {
                updatePhase = UpdatePhaseError;
                updateError = ex.Message;
            }
        }
        return BuildUpdateState();
    }

    private JsonNode OpenUpdateInBrowser()
    {
        string? url;
        lock (updateSync) url = pendingUpdateInfo?.ReleasePageUrl;
        if (string.IsNullOrWhiteSpace(url))
            url = "https://github.com/Genlue/DeskCanvas/releases/latest";

        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            GlassDiagnostics.Event($"[Update] failed to open release page: {ex.Message}");
        }
        return BuildUpdateState();
    }

    /// <summary>Bumps the generation and detaches the active download token (caller cancels it).</summary>
    private CancellationTokenSource? DetachUpdateDownloadLocked()
    {
        updateGeneration++;
        var cts = updateDownloadCts;
        updateDownloadCts = null;
        return cts;
    }

    private static void TryCancelUpdateDownload(CancellationTokenSource? cts)
    {
        if (cts is null) return;
        try { cts.Cancel(); } catch { /* already disposed or finished */ }
    }

    private sealed class UpdateDownloadProgress(GlassUiBridgeService owner, int generation)
        : IProgress<(long downloaded, long total, double percentage)>
    {
        public void Report((long downloaded, long total, double percentage) value)
        {
            lock (owner.updateSync)
            {
                if (generation != owner.updateGeneration || owner.updatePhase != UpdatePhaseDownloading)
                    return;
                owner.updateDownloaded = value.downloaded;
                if (value.total > 0) owner.updateTotal = value.total;
                owner.updatePercent = value.percentage >= 0 ? Math.Clamp(value.percentage, 0, 100) : -1;
            }
        }
    }
}
