using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using DeskCanvas.Core;
using DeskCanvas.Core.Interfaces;
using DeskCanvas.Core.Models.Settings;
using SkiaSharp;

namespace DeskCanvas.Services;

public sealed partial class SpotlightClipboardService
{
    // ---- persistence ---------------------------------------------------------------

    private static string FilePath => Path.Combine(Const.DataFolder, FileName);

    /// <summary>Where captured bitmaps live: one PNG per image entry, named after the entry.</summary>
    private static string ImagesFolder => Path.Combine(Const.DataFolder, ImagesFolderName);

    /// <summary>Writes <paramref name="image"/> as the entry's PNG. False on any IO failure —
    /// the capture is then simply dropped rather than recorded pointing at a missing file.</summary>
    private static bool WriteImageFile(string path, CapturedClipboardImage image)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read);
            using var encoded = image.Bitmap.Encode(SKEncodedImageFormat.Png, 100);
            encoded.SaveTo(stream);
            return true;
        }
        catch (Exception ex)
        {
            GlassDiagnostics.Event($"clipboard history: image write failed ({ex.GetType().Name})");
            TryDeleteFile(path);
            return false;
        }
    }

    private static void TryDeleteFile(string? path)
    {
        if (string.IsNullOrEmpty(path)) return;
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
            // A locked PNG is retried by the next orphan sweep; never fatal.
        }
    }

    /// <summary>Deletes the PNGs that belong to entries leaving the history. Must be called
    /// <b>outside</b> the <c>gate</c> lock: the delete is IO, and holding the history lock across
    /// it would stall every reader for the duration of a disk write.</summary>
    private static void DeleteImageFiles(IEnumerable<ClipboardEntry> removed)
    {
        foreach (var entry in removed)
        {
            if (entry.Kind == ClipboardContentKind.Image) TryDeleteFile(entry.ImagePath);
        }
    }

    /// <summary>
    /// Delete PNGs no entry points at any more (an interrupted write, a hand-edited history file,
    /// a crash between capture and save). Cheap — the folder only ever holds one file per image
    /// entry — and it keeps the privacy promise honest: "clear history" must not leave pixels on
    /// disk under a name nothing lists.
    /// </summary>
    private void SweepOrphanImages()
    {
        try
        {
            var folder = ImagesFolder;
            if (!Directory.Exists(folder)) return;

            HashSet<string> live;
            lock (gate)
            {
                live = new HashSet<string>(
                    entries.Where(e => e.Kind == ClipboardContentKind.Image && e.ImagePath is { Length: > 0 })
                        .Select(e => Path.GetFileName(e.ImagePath!)),
                    StringComparer.OrdinalIgnoreCase);
            }

            foreach (var file in Directory.EnumerateFiles(folder, "*.png"))
            {
                if (live.Contains(Path.GetFileName(file))) continue;
                TryDeleteFile(file);
            }
        }
        catch (Exception ex)
        {
            GlassDiagnostics.Event($"clipboard history: image sweep failed ({ex.GetType().Name})");
        }
    }

    /// <summary>Loads the history file, dropping blank entries. Runs on Start before the listener
    /// goes live; every failure degrades to whatever is already in memory (or empty).</summary>
    private void LoadFromDisk()
    {
        try
        {
            var file = FilePath;
            if (!File.Exists(file)) return;

            var payload = JsonSerializer.Deserialize<ClipboardFile>(File.ReadAllText(file), JsonOptions);
            if (payload?.Entries == null) return;

            var retentionCutoff = DateTime.UtcNow.AddDays(-settings.Get().EffectiveLauncher.ClipboardRetentionDays);
            lock (gate)
            {
                entries.Clear();
                foreach (var dto in payload.Entries)
                {
                    if (string.IsNullOrWhiteSpace(dto.Id)) continue;

                    var kind = dto.Kind ?? ClipboardContentKind.Text;
                    var text = dto.Text ?? string.Empty;
                    var files = dto.FilePaths;
                    var imagePath = dto.ImagePath;

                    // A text entry with no text, a file entry with no paths, or an image whose PNG
                    // is gone (the user cleaned %LocalAppData%, an old build never wrote one) is
                    // not a row: drop it here rather than render an entry that cannot be copied.
                    var usable = kind switch
                    {
                        ClipboardContentKind.Image => !string.IsNullOrEmpty(imagePath) && File.Exists(imagePath),
                        ClipboardContentKind.Files => files is { Count: > 0 },
                        _ => !string.IsNullOrWhiteSpace(text),
                    };
                    if (!usable) continue;

                    entries.Add(new ClipboardEntry(
                        dto.Id,
                        kind,
                        text,
                        dto.IsLink,
                        dto.CapturedUtc,
                        dto.Source,
                        files,
                        imagePath,
                        dto.ImageWidth,
                        dto.ImageHeight,
                        dto.ImageHash));
                }
                // The file is newest-first (the order we write); trim and cap defensively in
                // case it was hand-edited or written by an older build with different limits.
                entries.RemoveAll(e => e.CapturedUtc < retentionCutoff);
                if (entries.Count > LauncherSettings.MaxClipboardEntries)
                    entries.RemoveRange(LauncherSettings.MaxClipboardEntries,
                        entries.Count - LauncherSettings.MaxClipboardEntries);

                // Same image budget as a live capture: a hand-edited file (or a v1 history that
                // somehow grew) must not load more pictures than a capture would keep.
                var images = entries.Count(e => e.Kind == ClipboardContentKind.Image);
                for (var i = entries.Count - 1; images > MaxImageEntries && i > 0; i--)
                {
                    if (entries[i].Kind != ClipboardContentKind.Image) continue;
                    entries.RemoveAt(i);
                    images--;
                }
            }

            SweepOrphanImages();
        }
        catch (Exception ex)
        {
            // A corrupt/locked history file must not disable the feature — start empty instead.
            GlassDiagnostics.Event($"clipboard history: load failed ({ex.GetType().Name})");
        }
    }

    /// <summary>Writes the whole history atomically (temp file + <c>File.Move</c>) so a crash can
    /// never leave a half-written history. Must be called while holding the <c>gate</c> lock —
    /// writes are serialized there and every failure is silent: the
    /// in-memory history stays usable and the next change retries a full rewrite. Intentionally
    /// logs nothing on failure paths with content anywhere near the message.</summary>
    private void SaveUnderGate()
    {
        var tempFile = string.Empty;
        try
        {
            var file = FilePath;
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            var payload = new ClipboardFile
            {
                // v2: entries carry a kind and a payload (text / image file / file list). The
                // reader is tolerant — v1 files simply have no "kind" and load as text.
                Version = 2,
                Entries = entries.Select(e => new ClipboardEntryDto
                {
                    Id = e.Id,
                    Kind = e.Kind,
                    Text = e.Text,
                    IsLink = e.IsLink,
                    CapturedUtc = e.CapturedUtc,
                    Source = e.SourceProcess,
                    FilePaths = e.FilePaths?.ToList(),
                    ImagePath = e.ImagePath,
                    ImageWidth = e.ImageWidth,
                    ImageHeight = e.ImageHeight,
                    ImageHash = e.ImageHash,
                }).ToList(),
            };
            tempFile = $"{file}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp";
            File.WriteAllText(tempFile, JsonSerializer.Serialize(payload, JsonOptions));
            File.Move(tempFile, file, overwrite: true);
            tempFile = string.Empty;
        }
        catch
        {
            // Silent by design (spec): persistence is best-effort, history lives on in memory.
            try { if (tempFile.Length > 0) File.Delete(tempFile); } catch { }
        }
    }

    private sealed class ClipboardFile
    {
        public int Version { get; set; }

        public List<ClipboardEntryDto> Entries { get; set; } = new();
    }

    private sealed class ClipboardEntryDto
    {
        [System.Text.Json.Serialization.JsonPropertyName("id")]
        public string Id { get; set; } = string.Empty;

        /// <summary>Null in a v1 file (written before formats existed) → text.</summary>
        [System.Text.Json.Serialization.JsonPropertyName("kind")]
        public ClipboardContentKind? Kind { get; set; }

        [System.Text.Json.Serialization.JsonPropertyName("text")]
        public string? Text { get; set; }

        [System.Text.Json.Serialization.JsonPropertyName("isLink")]
        public bool IsLink { get; set; }

        [System.Text.Json.Serialization.JsonPropertyName("capturedUtc")]
        public DateTime CapturedUtc { get; set; }

        [System.Text.Json.Serialization.JsonPropertyName("source")]
        public string? Source { get; set; }

        [System.Text.Json.Serialization.JsonPropertyName("filePaths")]
        public List<string>? FilePaths { get; set; }

        [System.Text.Json.Serialization.JsonPropertyName("imagePath")]
        public string? ImagePath { get; set; }

        [System.Text.Json.Serialization.JsonPropertyName("imageWidth")]
        public int ImageWidth { get; set; }

        [System.Text.Json.Serialization.JsonPropertyName("imageHeight")]
        public int ImageHeight { get; set; }

        [System.Text.Json.Serialization.JsonPropertyName("imageHash")]
        public string? ImageHash { get; set; }
    }

    // ---- misc ----------------------------------------------------------------------

    private void RaiseChanged()
    {
        var handlers = Changed;
        if (handlers == null) return;
        foreach (var handler in handlers.GetInvocationList().Cast<Action>())
        {
            try { handler(); }
            catch
            {
                // One bad consumer must not kill the listener thread or starve the others;
                // consumers own their dispatch to the UI thread (contract).
            }
        }
    }

    /// <summary>Link detection: an explicit scheme / <c>www.</c> prefix, or a bare domain such as
    /// <c>example.com</c> / <c>a.b.co/path</c> (letters-only TLD, no spaces, optional port).</summary>
    private static bool LooksLikeLink(string text)
    {
        var candidate = text.Trim();
        if (candidate.Length == 0) return false;
        if (candidate.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            candidate.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
            candidate.StartsWith("www.", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        // Bare domain: whitespace disqualifies; strip path/query/fragment and :port first.
        if (candidate.IndexOfAny([' ', '\t', '\n', '\r']) >= 0) return false;
        var host = candidate;
        var separator = host.IndexOfAny(['/', '?', '#']);
        if (separator >= 0) host = host[..separator];
        var colon = host.IndexOf(':');
        if (colon >= 0) host = host[..colon];

        var labels = host.Split('.');
        if (labels.Length < 2) return false;
        for (var i = 0; i < labels.Length; i++)
        {
            var label = labels[i];
            if (label.Length == 0 || label.Length > 63) return false;
            if (i == labels.Length - 1)
            {
                // TLD: at least two ASCII letters — this is what separates "example.com" from
                // "1.2" or a file name like "report.v2".
                if (label.Length < 2) return false;
                foreach (var ch in label)
                    if (!char.IsAsciiLetter(ch)) return false;
                continue;
            }
            foreach (var ch in label)
                if (!char.IsAsciiLetterOrDigit(ch) && ch != '-') return false;
        }
        return true;
    }

}
