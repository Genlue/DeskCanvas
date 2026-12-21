using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using DeskCanvas.Core;

namespace DeskCanvas.Services;

public sealed partial class NativeAppsService
{
    // =========================================================================
    // 1. NOTES (notes.*)
    // =========================================================================

    private static void EnsureNotesDirs()
    {
        Directory.CreateDirectory(NotesDir);
        Directory.CreateDirectory(NotesTrashDir);
    }

    private static IEnumerable<FileInfo> EnumerateNoteFiles(string dir)
    {
        if (!Directory.Exists(dir)) yield break;
        foreach (var path in Directory.EnumerateFiles(dir))
        {
            var name = Path.GetFileName(path);
            if (name.StartsWith(".", StringComparison.Ordinal)) continue;
            var ext = Path.GetExtension(path);
            if (!ext.Equals(".md", StringComparison.OrdinalIgnoreCase) &&
                !ext.Equals(".txt", StringComparison.OrdinalIgnoreCase))
                continue;
            yield return new FileInfo(path);
        }
    }

    private sealed class NotesMetaData
    {
        public HashSet<string> Pinned { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<string> Groups { get; } = [];
        public Dictionary<string, string> NoteGroups { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    private static NotesMetaData LoadNotesMeta()
    {
        var meta = new NotesMetaData();
        if (!File.Exists(NotesMetaPath)) return meta;
        try
        {
            var node = JsonNode.Parse(File.ReadAllText(NotesMetaPath)) as JsonObject;
            if (node?["pinned"] is JsonArray arr)
            {
                foreach (var x in arr)
                {
                    var s = x?.GetValue<string>();
                    if (!string.IsNullOrWhiteSpace(s)) meta.Pinned.Add(s);
                }
            }
            if (node?["groups"] is JsonArray garr)
            {
                foreach (var x in garr)
                {
                    var s = x?.GetValue<string>()?.Trim();
                    if (!string.IsNullOrWhiteSpace(s) && !meta.Groups.Contains(s, StringComparer.OrdinalIgnoreCase))
                        meta.Groups.Add(s);
                }
            }
            if (node?["noteGroups"] is JsonObject ng)
            {
                foreach (var kv in ng)
                {
                    var v = kv.Value?.GetValue<string>()?.Trim();
                    if (!string.IsNullOrWhiteSpace(kv.Key) && !string.IsNullOrWhiteSpace(v))
                        meta.NoteGroups[kv.Key] = v;
                }
            }
        }
        catch { }
        return meta;
    }

    private static Task SaveNotesMetaAsync(NotesMetaData meta, CancellationToken ct)
    {
        var pinnedArr = new JsonArray();
        foreach (var item in meta.Pinned.OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
            pinnedArr.Add(item);
        var groupsArr = new JsonArray();
        foreach (var g in meta.Groups)
            groupsArr.Add(g);
        var ngObj = new JsonObject();
        foreach (var kv in meta.NoteGroups)
            ngObj[kv.Key] = kv.Value;

        var root = new JsonObject
        {
            ["pinned"] = pinnedArr,
            ["groups"] = groupsArr,
            ["noteGroups"] = ngObj,
        };
        return AtomicWriteTextAsync(NotesMetaPath, root.ToJsonString(WriteJsonOptions), ct);
    }

    private static HashSet<string> LoadPinnedSet() => LoadNotesMeta().Pinned;

    private static Task SavePinnedSetAsync(HashSet<string> set, CancellationToken ct)
    {
        var meta = LoadNotesMeta();
        meta.Pinned.Clear();
        foreach (var s in set) meta.Pinned.Add(s);
        return SaveNotesMetaAsync(meta, ct);
    }

    private static (string Title, string Preview) ExtractTitleAndPreview(string fileName, string content)
    {
        var lines = content.Replace("\r\n", "\n").Split('\n');
        string title = string.Empty;
        string preview = string.Empty;
        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (string.IsNullOrEmpty(line)) continue;
            if (string.IsNullOrEmpty(title))
            {
                title = line.TrimStart('#').Trim();
            }
            else if (string.IsNullOrEmpty(preview))
            {
                preview = line.TrimStart('#', '-', '*', '>').Trim();
                break;
            }
        }
        if (string.IsNullOrWhiteSpace(title))
            title = Path.GetFileNameWithoutExtension(fileName);
        if (preview.Length > 80) preview = preview[..80];
        return (title, preview);
    }

    private static JsonObject BuildNoteSummary(FileInfo fi, string folder, bool pinned, string group = "")
    {
        string content = string.Empty;
        try { content = File.ReadAllText(fi.FullName, Encoding.UTF8); } catch { }
        var (title, preview) = ExtractTitleAndPreview(fi.Name, content);
        return new JsonObject
        {
            ["id"] = fi.Name,
            ["title"] = title,
            ["preview"] = preview,
            ["folder"] = folder,
            ["group"] = group,
            ["pinned"] = pinned,
            ["updatedAt"] = fi.LastWriteTime.ToString("yyyy/MM/dd HH:mm", CultureInfo.InvariantCulture),
            ["fileName"] = fi.Name,
        };
    }

    private static JsonObject BuildNoteDetail(FileInfo fi, string folder, bool pinned, string content, string group = "")
    {
        var (title, _) = ExtractTitleAndPreview(fi.Name, content);
        return new JsonObject
        {
            ["id"] = fi.Name,
            ["title"] = title,
            ["content"] = content,
            ["folder"] = folder,
            ["group"] = group,
            ["pinned"] = pinned,
            ["updatedAt"] = fi.LastWriteTime.ToString("yyyy/MM/dd HH:mm", CultureInfo.InvariantCulture),
            ["fileName"] = fi.Name,
        };
    }

    private static string SanitizeId(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return string.Empty;
        var name = Path.GetFileName(id.Trim());
        return name.Contains("..") ? string.Empty : name;
    }

    private static (string? Path, string Folder) ResolveNotePath(string id, string? preferredFolder)
    {
        var trashPath = System.IO.Path.Combine(NotesTrashDir, id);
        var normalPath = System.IO.Path.Combine(NotesDir, id);
        if (string.Equals(preferredFolder, "trash", StringComparison.OrdinalIgnoreCase))
        {
            if (File.Exists(trashPath)) return (trashPath, "trash");
            if (File.Exists(normalPath)) return (normalPath, "notes");
        }
        else
        {
            if (File.Exists(normalPath)) return (normalPath, "notes");
            if (File.Exists(trashPath)) return (trashPath, "trash");
        }
        return (null, "notes");
    }

    private async Task<JsonNode?> NotesListAsync(CancellationToken ct)
    {
        await _notesLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            EnsureNotesDirs();
            var meta = LoadNotesMeta();
            var rows = new List<(DateTime Time, bool Pinned, string Folder, JsonObject Node)>();
            int notesCount = 0, ungroupedCount = 0, trashCount = 0;
            var groupCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var g in meta.Groups) groupCounts[g] = 0;

            foreach (var fi in EnumerateNoteFiles(NotesDir))
            {
                var p = meta.Pinned.Contains(fi.Name);
                var grp = meta.NoteGroups.TryGetValue(fi.Name, out var gName) && meta.Groups.Contains(gName, StringComparer.OrdinalIgnoreCase)
                    ? meta.Groups.First(x => x.Equals(gName, StringComparison.OrdinalIgnoreCase))
                    : string.Empty;
                if (string.IsNullOrEmpty(grp)) ungroupedCount++;
                else groupCounts[grp] = groupCounts.GetValueOrDefault(grp) + 1;
                rows.Add((fi.LastWriteTimeUtc, p, "notes", BuildNoteSummary(fi, "notes", p, grp)));
                notesCount++;
            }
            foreach (var fi in EnumerateNoteFiles(NotesTrashDir))
            {
                rows.Add((fi.LastWriteTimeUtc, false, "trash", BuildNoteSummary(fi, "trash", false, "")));
                trashCount++;
            }

            rows.Sort((a, b) =>
            {
                if (a.Folder != b.Folder) return a.Folder == "notes" ? -1 : 1;
                if (a.Pinned != b.Pinned) return a.Pinned ? -1 : 1;
                return b.Time.CompareTo(a.Time);
            });

            var arr = new JsonArray();
            foreach (var r in rows) arr.Add(r.Node);

            var groupsArr = new JsonArray();
            foreach (var g in meta.Groups)
            {
                groupsArr.Add(new JsonObject
                {
                    ["name"] = g,
                    ["count"] = groupCounts.GetValueOrDefault(g),
                });
            }

            return new JsonObject
            {
                ["folderPath"] = NotesDir,
                ["notes"] = arr,
                ["groups"] = groupsArr,
                ["allCount"] = notesCount,
                ["notesCount"] = ungroupedCount,
                ["trashCount"] = trashCount,
            };
        }
        finally { _notesLock.Release(); }
    }

    private async Task<JsonNode?> NotesReadAsync(JsonObject? @params, CancellationToken ct)
    {
        var id = SanitizeId(Str(@params, "id"));
        if (string.IsNullOrEmpty(id)) throw new ArgumentException("Note id is required.");
        var folderHint = Str(@params, "folder");

        await _notesLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            EnsureNotesDirs();
            var (path, folder) = ResolveNotePath(id, folderHint);
            if (path == null) throw new FileNotFoundException($"Note not found: {id}");
            var content = await File.ReadAllTextAsync(path, Encoding.UTF8, ct).ConfigureAwait(false);
            var meta = LoadNotesMeta();
            var pinned = folder == "notes" && meta.Pinned.Contains(id);
            var grp = folder == "notes" && meta.NoteGroups.TryGetValue(id, out var gName) ? gName : string.Empty;
            return BuildNoteDetail(new FileInfo(path), folder, pinned, content, grp);
        }
        finally { _notesLock.Release(); }
    }

    private async Task<JsonNode?> NotesCreateAsync(JsonObject? @params, CancellationToken ct)
    {
        var title = (Str(@params, "title") ?? "新备忘录").Trim();
        if (string.IsNullOrEmpty(title)) title = "新备忘录";
        var content = Str(@params, "content") ?? string.Empty;
        var group = (Str(@params, "group") ?? string.Empty).Trim();

        await _notesLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            EnsureNotesDirs();
            var stem = SanitizeStem(title);
            var fileName = $"{stem}.md";
            int n = 1;
            while (File.Exists(Path.Combine(NotesDir, fileName)))
                fileName = $"{stem}_{n++}.md";

            var full = Path.Combine(NotesDir, fileName);
            var body = string.IsNullOrWhiteSpace(content) ? $"# {title}\n\n" : content;
            await AtomicWriteTextAsync(full, body, ct).ConfigureAwait(false);
            if (!string.IsNullOrEmpty(group))
            {
                var meta = LoadNotesMeta();
                if (!meta.Groups.Contains(group, StringComparer.OrdinalIgnoreCase))
                    meta.Groups.Add(group);
                meta.NoteGroups[fileName] = group;
                await SaveNotesMetaAsync(meta, ct).ConfigureAwait(false);
            }
            return BuildNoteDetail(new FileInfo(full), "notes", false, body, group);
        }
        finally { _notesLock.Release(); }
    }

    private async Task<JsonNode?> NotesCreateGroupAsync(JsonObject? @params, CancellationToken ct)
    {
        var name = (Str(@params, "name") ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(name)) return new JsonObject { ["ok"] = false };
        await _notesLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            EnsureNotesDirs();
            var meta = LoadNotesMeta();
            if (!meta.Groups.Contains(name, StringComparer.OrdinalIgnoreCase))
            {
                meta.Groups.Add(name);
                await SaveNotesMetaAsync(meta, ct).ConfigureAwait(false);
            }
            return new JsonObject { ["ok"] = true, ["name"] = name };
        }
        finally { _notesLock.Release(); }
    }

    private async Task<JsonNode?> NotesRenameGroupAsync(JsonObject? @params, CancellationToken ct)
    {
        var oldName = (Str(@params, "oldName") ?? string.Empty).Trim();
        var newName = (Str(@params, "newName") ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(oldName) || string.IsNullOrEmpty(newName)) return new JsonObject { ["ok"] = false };
        await _notesLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            EnsureNotesDirs();
            var meta = LoadNotesMeta();
            var idx = meta.Groups.FindIndex(g => g.Equals(oldName, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0 && !meta.Groups.Contains(newName, StringComparer.OrdinalIgnoreCase))
            {
                meta.Groups[idx] = newName;
                foreach (var key in meta.NoteGroups.Keys.ToList())
                {
                    if (meta.NoteGroups[key].Equals(oldName, StringComparison.OrdinalIgnoreCase))
                        meta.NoteGroups[key] = newName;
                }
                await SaveNotesMetaAsync(meta, ct).ConfigureAwait(false);
                return new JsonObject { ["ok"] = true, ["name"] = newName };
            }
            return new JsonObject { ["ok"] = false };
        }
        finally { _notesLock.Release(); }
    }

    private async Task<JsonNode?> NotesDeleteGroupAsync(JsonObject? @params, CancellationToken ct)
    {
        var name = (Str(@params, "name") ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(name)) return new JsonObject { ["ok"] = false };
        await _notesLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            EnsureNotesDirs();
            var meta = LoadNotesMeta();
            meta.Groups.RemoveAll(g => g.Equals(name, StringComparison.OrdinalIgnoreCase));
            foreach (var key in meta.NoteGroups.Keys.ToList())
            {
                if (meta.NoteGroups[key].Equals(name, StringComparison.OrdinalIgnoreCase))
                    meta.NoteGroups.Remove(key);
            }
            await SaveNotesMetaAsync(meta, ct).ConfigureAwait(false);
            return new JsonObject { ["ok"] = true };
        }
        finally { _notesLock.Release(); }
    }

    private async Task<JsonNode?> NotesMoveToGroupAsync(JsonObject? @params, CancellationToken ct)
    {
        var id = SanitizeId(Str(@params, "id"));
        var group = (Str(@params, "group") ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(id)) return new JsonObject { ["ok"] = false };
        await _notesLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            EnsureNotesDirs();
            var meta = LoadNotesMeta();
            if (string.IsNullOrEmpty(group))
            {
                meta.NoteGroups.Remove(id);
            }
            else
            {
                if (!meta.Groups.Contains(group, StringComparer.OrdinalIgnoreCase))
                    meta.Groups.Add(group);
                meta.NoteGroups[id] = group;
            }
            await SaveNotesMetaAsync(meta, ct).ConfigureAwait(false);
            return new JsonObject { ["ok"] = true, ["group"] = group };
        }
        finally { _notesLock.Release(); }
    }

    private async Task<JsonNode?> NotesSaveAsync(JsonObject? @params, CancellationToken ct)
    {
        var id = SanitizeId(Str(@params, "id"));
        if (string.IsNullOrEmpty(id)) throw new ArgumentException("Note id is required.");
        var title = (Str(@params, "title") ?? string.Empty).Trim();
        var content = Str(@params, "content") ?? string.Empty;

        await _notesLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            EnsureNotesDirs();
            var path = Path.Combine(NotesDir, id);
            if (!File.Exists(path)) throw new FileNotFoundException($"Note not found: {id}");

            var body = content;
            if (!string.IsNullOrEmpty(title))
            {
                var norm = content.Replace("\r\n", "\n");
                var lines = norm.Split('\n');
                if (lines.Length > 0 && lines[0].TrimStart().StartsWith('#'))
                {
                    lines[0] = $"# {title}";
                    body = string.Join("\n", lines);
                }
                else if (string.IsNullOrWhiteSpace(norm))
                {
                    body = $"# {title}\n\n";
                }
            }

            await AtomicWriteTextAsync(path, body, ct).ConfigureAwait(false);
            var meta = LoadNotesMeta();
            var pinned = meta.Pinned.Contains(id);
            var grp = meta.NoteGroups.TryGetValue(id, out var gName) ? gName : string.Empty;
            return BuildNoteDetail(new FileInfo(path), "notes", pinned, body, grp);
        }
        finally { _notesLock.Release(); }
    }

    private async Task<JsonNode?> NotesDeleteAsync(JsonObject? @params, CancellationToken ct)
    {
        var id = SanitizeId(Str(@params, "id"));
        var permanent = Bool(@params, "permanent");
        if (string.IsNullOrEmpty(id)) return new JsonObject { ["ok"] = false };

        await _notesLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            EnsureNotesDirs();
            var normal = Path.Combine(NotesDir, id);
            var trash = Path.Combine(NotesTrashDir, id);
            var meta = LoadNotesMeta();
            var metaChanged = meta.Pinned.Remove(id);
            if (permanent || !File.Exists(normal))
                metaChanged |= meta.NoteGroups.Remove(id);
            if (metaChanged) await SaveNotesMetaAsync(meta, ct).ConfigureAwait(false);

            if (permanent)
            {
                if (File.Exists(normal)) File.Delete(normal);
                if (File.Exists(trash)) File.Delete(trash);
            }
            else if (File.Exists(normal))
            {
                File.Move(normal, trash, overwrite: true);
            }
            else if (File.Exists(trash))
            {
                File.Delete(trash);
            }
            return new JsonObject { ["ok"] = true };
        }
        finally { _notesLock.Release(); }
    }

    private async Task<JsonNode?> NotesRestoreAsync(JsonObject? @params, CancellationToken ct)
    {
        var id = SanitizeId(Str(@params, "id"));
        if (string.IsNullOrEmpty(id)) return new JsonObject { ["ok"] = false };

        await _notesLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            EnsureNotesDirs();
            var trash = Path.Combine(NotesTrashDir, id);
            var dest = Path.Combine(NotesDir, id);
            if (File.Exists(trash)) File.Move(trash, dest, overwrite: true);
            return new JsonObject { ["ok"] = true };
        }
        finally { _notesLock.Release(); }
    }

    private async Task<JsonNode?> NotesTogglePinAsync(JsonObject? @params, CancellationToken ct)
    {
        var id = SanitizeId(Str(@params, "id"));
        if (string.IsNullOrEmpty(id)) return new JsonObject { ["ok"] = false };

        await _notesLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            EnsureNotesDirs();
            var pinned = LoadPinnedSet();
            if (!pinned.Add(id)) pinned.Remove(id);
            await SavePinnedSetAsync(pinned, ct).ConfigureAwait(false);
            return new JsonObject { ["ok"] = true };
        }
        finally { _notesLock.Release(); }
    }

    private Task<JsonNode?> NotesOpenFolderAsync(CancellationToken ct)
    {
        EnsureNotesDirs();
        try
        {
            Process.Start(new ProcessStartInfo { FileName = NotesDir, UseShellExecute = true });
            return Task.FromResult<JsonNode?>(new JsonObject { ["ok"] = true });
        }
        catch (Exception ex)
        {
            return Task.FromResult<JsonNode?>(new JsonObject { ["ok"] = false, ["error"] = ex.Message });
        }
    }

    private async Task<JsonNode?> NotesDuplicateAsync(JsonObject? @params, CancellationToken ct)
    {
        var id = SanitizeId(Str(@params, "id"));
        if (string.IsNullOrEmpty(id)) throw new ArgumentException("Note id is required.");

        await _notesLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            EnsureNotesDirs();
            var (srcPath, _) = ResolveNotePath(id, "notes");
            if (srcPath == null) throw new FileNotFoundException($"Note not found: {id}");
            var content = await File.ReadAllTextAsync(srcPath, Encoding.UTF8, ct).ConfigureAwait(false);
            var stem = Path.GetFileNameWithoutExtension(id);
            var fileName = $"{stem}_副本.md";
            int n = 1;
            while (File.Exists(Path.Combine(NotesDir, fileName)))
                fileName = $"{stem}_副本{n++}.md";
            var destPath = Path.Combine(NotesDir, fileName);
            await AtomicWriteTextAsync(destPath, content, ct).ConfigureAwait(false);
            var meta = LoadNotesMeta();
            var grp = string.Empty;
            if (meta.NoteGroups.TryGetValue(id, out var srcGroup) && !string.IsNullOrWhiteSpace(srcGroup))
            {
                grp = srcGroup;
                meta.NoteGroups[fileName] = grp;
                await SaveNotesMetaAsync(meta, ct).ConfigureAwait(false);
            }
            return BuildNoteDetail(new FileInfo(destPath), "notes", false, content, grp);
        }
        finally { _notesLock.Release(); }
    }

    private async Task<JsonNode?> NotesEmptyTrashAsync(CancellationToken ct)
    {
        await _notesLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            EnsureNotesDirs();
            foreach (var fi in EnumerateNoteFiles(NotesTrashDir))
            {
                try { File.Delete(fi.FullName); } catch { }
            }
            return new JsonObject { ["ok"] = true };
        }
        finally { _notesLock.Release(); }
    }

}
