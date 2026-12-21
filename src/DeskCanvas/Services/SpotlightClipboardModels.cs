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

/// <summary>
/// What a clipboard entry <b>is</b>. The three the Windows clipboard actually carries between apps,
/// and the same three the 剪贴板组件 records (文本 / 图片 / 文件) — a launcher history that only kept
/// text would silently drop half of what a user copies.
/// </summary>
public enum ClipboardContentKind
{
    /// <summary>Plain text or a link (<see cref="ClipboardEntry.Text"/>).</summary>
    Text,

    /// <summary>A bitmap, stored as a PNG under the data folder (<see cref="ClipboardEntry.ImagePath"/>).</summary>
    Image,

    /// <summary>One or more files / folders copied from Explorer (<see cref="ClipboardEntry.FilePaths"/>).</summary>
    Files,
}

/// <summary>
/// One captured clipboard entry, newest-first inside <see cref="SpotlightClipboardService.Entries"/>.
/// </summary>
/// <param name="Id">Stable identifier (<c>Guid.ToString("N")</c>), survives persistence.</param>
/// <param name="Kind">Which of the three formats this entry is.</param>
/// <param name="Text">The captured text; empty for <see cref="ClipboardContentKind.Image"/> and
/// <see cref="ClipboardContentKind.Files"/>.</param>
/// <param name="IsLink">True when the text looks like a URL or a bare domain.</param>
/// <param name="CapturedUtc">When the entry was captured from the system clipboard (or refreshed
/// by a <see cref="SpotlightClipboardService.CopyBack"/>).</param>
/// <param name="SourceProcess">Process name of the clipboard owner at capture time, when it could
/// be resolved; <c>null</c> otherwise (unreadable owners are recorded, not dropped).</param>
/// <param name="FilePaths">The copied files / folders (<see cref="ClipboardContentKind.Files"/>) —
/// absolute paths, in the order Explorer handed them over.</param>
/// <param name="ImagePath">The PNG this image was stored as (<see cref="ClipboardContentKind.Image"/>),
/// under <c>&lt;data folder&gt;\ClipboardImages</c>. Null when the file was already gone.</param>
/// <param name="ImageWidth">Pixel width of the captured bitmap (0 for other kinds).</param>
/// <param name="ImageHeight">Pixel height of the captured bitmap (0 for other kinds).</param>
/// <param name="ImageHash">
/// SHA-256 of the clipboard's DIB bytes. It is what makes "copy the same picture twice" a no-op
/// instead of a second identical entry, the way text compares by its own content — comparing the
/// decoded pixels would cost more than hashing the buffer we already hold.
/// </param>
public sealed record ClipboardEntry(
    string Id,
    ClipboardContentKind Kind,
    string Text,
    bool IsLink,
    DateTime CapturedUtc,
    string? SourceProcess,
    IReadOnlyList<string>? FilePaths = null,
    string? ImagePath = null,
    int ImageWidth = 0,
    int ImageHeight = 0,
    string? ImageHash = null);

/// <summary>
/// A bitmap just lifted off the clipboard, with the hash that identifies it.
/// <para>
/// The decoded <see cref="Bitmap"/> is owned by the caller, which encodes it to the entry's PNG and
/// disposes it — the history never holds decoded pixels, only the file. Full-screen captures are
/// scaled down to <see cref="SpotlightClipboardService.MaxImageSide"/> first, so one 8K screenshot
/// cannot turn a 100-entry history into a gigabyte folder.
/// </para>
/// </summary>
/// <param name="Bitmap">The pixels, already within the size ceiling.</param>
/// <param name="Hash">SHA-256 of the source DIB bytes (see <see cref="ClipboardEntry.ImageHash"/>).</param>
public readonly record struct CapturedClipboardImage(SKBitmap Bitmap, string Hash)
{
    public int Width => Bitmap.Width;

    public int Height => Bitmap.Height;
}

