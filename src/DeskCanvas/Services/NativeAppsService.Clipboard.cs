using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using DeskCanvas.Core;

namespace DeskCanvas.Services;

public sealed partial class NativeAppsService
{
    private readonly SemaphoreSlim _clipboardLock = new(1, 1);

    private static string ClipboardStorageDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Const.AppName);
    private static string ClipboardHistoryPath => Path.Combine(ClipboardStorageDir, "clipboard_history.json");
    private static string ClipboardCacheDir => Path.Combine(ClipboardStorageDir, "ClipboardCache");

    private static readonly Regex ClipboardHexColorRegex = new(@"^#(?:[0-9a-fA-F]{6}|[0-9a-fA-F]{8})$", RegexOptions.Compiled);

    private sealed class ClipboardEntryDto
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public int Type { get; set; } // 0 = Text, 1 = Image, 2 = Files
        public string? Text { get; set; }
        public string[]? FilePaths { get; set; }
        public string? ImagePath { get; set; }
        public int ImageWidth { get; set; }
        public int ImageHeight { get; set; }
        public DateTime Timestamp { get; set; } = DateTime.Now;
        public bool IsPinned { get; set; }
    }

    private List<ClipboardEntryDto> LoadClipboardEntriesUnsafe()
    {
        try
        {
            if (!File.Exists(ClipboardHistoryPath)) return [];
            var json = File.ReadAllText(ClipboardHistoryPath);
            var list = JsonSerializer.Deserialize<List<ClipboardEntryDto>>(json, WriteJsonOptions);
            return list ?? [];
        }
        catch
        {
            return [];
        }
    }

    private void SaveClipboardEntriesUnsafe(List<ClipboardEntryDto> list)
    {
        try
        {
            Directory.CreateDirectory(ClipboardStorageDir);
            var json = JsonSerializer.Serialize(list, new JsonSerializerOptions { WriteIndented = false });
            var tmp = $"{ClipboardHistoryPath}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp";
            try
            {
                File.WriteAllText(tmp, json, new UTF8Encoding(false));
                File.Move(tmp, ClipboardHistoryPath, overwrite: true);
            }
            finally
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            }
        }
        catch (Exception ex)
        {
            GlassDiagnostics.Event($"[clipboard] failed to save history: {ex.GetType().Name}: {ex.Message}");
        }
    }

    private static bool IsLinkText(string? text) =>
        !string.IsNullOrWhiteSpace(text)
        && (text.TrimStart().StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            || text.TrimStart().StartsWith("https://", StringComparison.OrdinalIgnoreCase));

    private static bool IsCodeText(string? text) =>
        !string.IsNullOrWhiteSpace(text)
        && !IsLinkText(text)
        && (text.Contains("git ") || text.Contains("npm ") || text.Contains("const ")
            || text.Contains("function") || text.Contains("class ") || text.Contains("public ")
            || text.Contains("def ") || (text.Contains('{') && text.Contains('}')));

    private static bool IsHexColorText(string? text) =>
        !string.IsNullOrWhiteSpace(text) && ClipboardHexColorRegex.IsMatch(text.Trim());

    private static string? TryLoadImageDataUrl(string? imagePath)
    {
        if (string.IsNullOrWhiteSpace(imagePath) || !File.Exists(imagePath))
            return null;
        try
        {
            var fi = new FileInfo(imagePath);
            if (fi.Length > 4 * 1024 * 1024) return null; // avoid huge IPC payloads
            var bytes = File.ReadAllBytes(imagePath);
            return "data:image/png;base64," + Convert.ToBase64String(bytes);
        }
        catch
        {
            return null;
        }
    }

    private static JsonObject ToClipboardItemJson(ClipboardEntryDto e, bool includeImageData)
    {
        var typeStr = e.Type switch
        {
            1 => "image",
            2 => "files",
            _ => "text",
        };
        var isLink = e.Type == 0 && IsLinkText(e.Text);
        var isCode = e.Type == 0 && IsCodeText(e.Text);
        var isColor = e.Type == 0 && IsHexColorText(e.Text);

        var title = e.Type switch
        {
            1 => $"图片 ({e.ImageWidth}×{e.ImageHeight})",
            2 => e.FilePaths is { Length: > 0 } ? Path.GetFileName(e.FilePaths[0]) : "文件",
            _ => string.IsNullOrWhiteSpace(e.Text) ? "(空白文本)" : Regex.Replace(e.Text.Trim(), @"\s+", " "),
        };
        if (title.Length > 120) title = title[..120] + "…";

        var filesArr = new JsonArray();
        if (e.FilePaths != null)
        {
            foreach (var p in e.FilePaths) filesArr.Add(p);
        }

        return new JsonObject
        {
            ["id"] = e.Id,
            ["type"] = typeStr,
            ["title"] = title,
            ["text"] = e.Text ?? string.Empty,
            ["filePaths"] = filesArr,
            ["imagePath"] = e.ImagePath ?? string.Empty,
            ["imageDataUrl"] = includeImageData && e.Type == 1 ? (TryLoadImageDataUrl(e.ImagePath) ?? string.Empty) : string.Empty,
            ["imageWidth"] = e.ImageWidth,
            ["imageHeight"] = e.ImageHeight,
            ["timestamp"] = e.Timestamp.ToString("yyyy/MM/dd HH:mm"),
            ["isPinned"] = e.IsPinned,
            ["isLink"] = isLink,
            ["isCode"] = isCode,
            ["isColor"] = isColor,
            ["charCount"] = e.Text?.Length ?? 0,
        };
    }

    private async Task<JsonNode?> ClipboardListAsync(CancellationToken ct)
    {
        await _clipboardLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var entries = LoadClipboardEntriesUnsafe();
            var arr = new JsonArray();
            int pinnedCount = 0, textCount = 0, imageCount = 0, filesCount = 0, linkCount = 0, codeCount = 0;

            foreach (var e in entries)
            {
                if (e.IsPinned) pinnedCount++;
                if (e.Type == 1) imageCount++;
                else if (e.Type == 2) filesCount++;
                else
                {
                    textCount++;
                    if (IsLinkText(e.Text)) linkCount++;
                    if (IsCodeText(e.Text)) codeCount++;
                }
                arr.Add(ToClipboardItemJson(e, includeImageData: true));
            }

            return new JsonObject
            {
                ["items"] = arr,
                ["totalCount"] = entries.Count,
                ["pinnedCount"] = pinnedCount,
                ["textCount"] = textCount,
                ["linkCount"] = linkCount,
                ["codeCount"] = codeCount,
                ["imageCount"] = imageCount,
                ["filesCount"] = filesCount,
            };
        }
        finally
        {
            _clipboardLock.Release();
        }
    }

    private async Task<JsonNode?> ClipboardCopyAsync(JsonObject? @params, CancellationToken ct)
    {
        var id = @params?["id"]?.GetValue<string>() ?? string.Empty;
        await _clipboardLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var entries = LoadClipboardEntriesUnsafe();
            var item = entries.FirstOrDefault(e => string.Equals(e.Id, id, StringComparison.Ordinal));
            if (item == null)
                return new JsonObject { ["copied"] = false };

            bool ok = item.Type switch
            {
                0 when !string.IsNullOrEmpty(item.Text) => TrySetClipboardUnicodeText(item.Text),
                2 when item.FilePaths is { Length: > 0 } => TrySetClipboardFiles(item.FilePaths),
                1 when !string.IsNullOrEmpty(item.ImagePath) && File.Exists(item.ImagePath) => TrySetClipboardImageFile(item.ImagePath),
                _ => false,
            };

            return new JsonObject { ["copied"] = ok };
        }
        finally
        {
            _clipboardLock.Release();
        }
    }

    private async Task<JsonNode?> ClipboardTogglePinAsync(JsonObject? @params, CancellationToken ct)
    {
        var id = @params?["id"]?.GetValue<string>() ?? string.Empty;
        await _clipboardLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var entries = LoadClipboardEntriesUnsafe();
            var item = entries.FirstOrDefault(e => string.Equals(e.Id, id, StringComparison.Ordinal));
            if (item == null) return new JsonObject { ["ok"] = false };

            item.IsPinned = !item.IsPinned;
            entries = entries.OrderByDescending(e => e.IsPinned).ThenByDescending(e => e.Timestamp).ToList();
            SaveClipboardEntriesUnsafe(entries);
            return new JsonObject { ["ok"] = true, ["isPinned"] = item.IsPinned };
        }
        finally
        {
            _clipboardLock.Release();
        }
    }

    private async Task<JsonNode?> ClipboardDeleteAsync(JsonObject? @params, CancellationToken ct)
    {
        var id = @params?["id"]?.GetValue<string>() ?? string.Empty;
        await _clipboardLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var entries = LoadClipboardEntriesUnsafe();
            var item = entries.FirstOrDefault(e => string.Equals(e.Id, id, StringComparison.Ordinal));
            if (item == null) return new JsonObject { ["deleted"] = false };

            entries.Remove(item);
            if (item.Type == 1 && !string.IsNullOrEmpty(item.ImagePath) && File.Exists(item.ImagePath))
            {
                try { File.Delete(item.ImagePath); } catch { }
            }
            SaveClipboardEntriesUnsafe(entries);
            return new JsonObject { ["deleted"] = true };
        }
        finally
        {
            _clipboardLock.Release();
        }
    }

    private async Task<JsonNode?> ClipboardClearUnpinnedAsync(CancellationToken ct)
    {
        await _clipboardLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var entries = LoadClipboardEntriesUnsafe();
            var removed = entries.Where(e => !e.IsPinned).ToList();
            var kept = entries.Where(e => e.IsPinned).ToList();
            foreach (var item in removed)
            {
                if (item.Type == 1 && !string.IsNullOrEmpty(item.ImagePath) && File.Exists(item.ImagePath))
                {
                    try { File.Delete(item.ImagePath); } catch { }
                }
            }
            SaveClipboardEntriesUnsafe(kept);
            return new JsonObject { ["cleared"] = removed.Count };
        }
        finally
        {
            _clipboardLock.Release();
        }
    }

    private async Task<JsonNode?> ClipboardAddTextAsync(JsonObject? @params, CancellationToken ct)
    {
        var text = @params?["text"]?.GetValue<string>() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(text))
            return new JsonObject { ["added"] = false };

        await _clipboardLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var entries = LoadClipboardEntriesUnsafe();
            var entry = new ClipboardEntryDto
            {
                Id = Guid.NewGuid().ToString("N"),
                Type = 0,
                Text = text,
                Timestamp = DateTime.Now,
                IsPinned = false,
            };
            entries.Insert(0, entry);
            entries = entries.OrderByDescending(e => e.IsPinned).ThenByDescending(e => e.Timestamp).ToList();
            SaveClipboardEntriesUnsafe(entries);
            return new JsonObject { ["added"] = true, ["id"] = entry.Id };
        }
        finally
        {
            _clipboardLock.Release();
        }
    }

    // ---- Lightweight Win32 clipboard helpers (reuses OpenClipboard/GlobalAlloc P/Invokes from NativeAppsService.ScheduleImport.cs) ----

    private const uint CF_HDROP = 15;
    private const uint GMEM_ZEROINIT = 0x0040;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalFree(IntPtr hMem);

    private static bool TrySetClipboardUnicodeText(string text)
    {
        for (int attempt = 0; attempt < 5; attempt++)
        {
            if (OpenClipboard(IntPtr.Zero))
            {
                try
                {
                    EmptyClipboard();
                    var bytes = Encoding.Unicode.GetBytes(text + "\0");
                    var hGlobal = GlobalAlloc(GMEM_MOVEABLE, (UIntPtr)bytes.Length);
                    if (hGlobal == IntPtr.Zero) return false;
                    var ptr = GlobalLock(hGlobal);
                    if (ptr == IntPtr.Zero)
                    {
                        GlobalFree(hGlobal);
                        return false;
                    }
                    try
                    {
                        Marshal.Copy(bytes, 0, ptr, bytes.Length);
                    }
                    finally
                    {
                        GlobalUnlock(hGlobal);
                    }
                    if (SetClipboardData(CF_UNICODETEXT, hGlobal) == IntPtr.Zero)
                    {
                        GlobalFree(hGlobal);
                        return false;
                    }
                    return true;
                }
                finally
                {
                    CloseClipboard();
                }
            }
            Thread.Sleep(20);
        }
        return false;
    }

    private static bool TrySetClipboardFiles(string[] paths)
    {
        for (int attempt = 0; attempt < 5; attempt++)
        {
            if (OpenClipboard(IntPtr.Zero))
            {
                try
                {
                    EmptyClipboard();
                    var joined = string.Join("\0", paths) + "\0\0";
                    var pathBytes = Encoding.Unicode.GetBytes(joined);
                    const int dropFilesHeaderSize = 20;
                    var totalSize = dropFilesHeaderSize + pathBytes.Length;
                    var hGlobal = GlobalAlloc(GMEM_MOVEABLE | GMEM_ZEROINIT, (UIntPtr)totalSize);
                    if (hGlobal == IntPtr.Zero) return false;
                    var ptr = GlobalLock(hGlobal);
                    if (ptr == IntPtr.Zero)
                    {
                        GlobalFree(hGlobal);
                        return false;
                    }
                    try
                    {
                        // DROPFILES struct: pFiles=20, pt=(0,0), fNC=0, fWide=1
                        Marshal.WriteInt32(ptr, 0, dropFilesHeaderSize);
                        Marshal.WriteInt32(ptr, 16, 1); // fWide = TRUE
                        Marshal.Copy(pathBytes, 0, IntPtr.Add(ptr, dropFilesHeaderSize), pathBytes.Length);
                    }
                    finally
                    {
                        GlobalUnlock(hGlobal);
                    }
                    if (SetClipboardData(CF_HDROP, hGlobal) == IntPtr.Zero)
                    {
                        GlobalFree(hGlobal);
                        return false;
                    }
                    return true;
                }
                finally
                {
                    CloseClipboard();
                }
            }
            Thread.Sleep(20);
        }
        return false;
    }

    private static bool TrySetClipboardImageFile(string imagePath)
    {
        // Put the image file path as CF_HDROP so user can paste directly into apps/chats/Explorer
        return TrySetClipboardFiles([imagePath]);
    }
}
