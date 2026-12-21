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

/// <summary>
/// Lightweight .NET 10 backend for DeskCanvas's 4 built-in macOS native apps:
/// Notes (备忘录), Reminders (提醒事项), Calendar + CalDAV (日历), and Clock (时钟).
/// Shares exact storage files watched by the desktop macOS widgets.
/// </summary>
public sealed partial class NativeAppsService
{
    private const string LocalCalendarId = "local";
    private const string EncryptedPrefix = "aes:";

    private static readonly JsonSerializerOptions WriteJsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    private static readonly HttpMethod PropfindMethod = new("PROPFIND");
    private static readonly HttpMethod ReportMethod = new("REPORT");

    private static readonly byte[] AesKey = SHA256.HashData(
        Encoding.UTF8.GetBytes($"{Environment.MachineName}|{Environment.UserName}|DeskCanvas.CalDAV"));

    private readonly SemaphoreSlim _notesLock = new(1, 1);
    private readonly SemaphoreSlim _remindersLock = new(1, 1);
    private readonly SemaphoreSlim _calendarLock = new(1, 1);
    private readonly SemaphoreSlim _clockLock = new(1, 1);
    private readonly SemaphoreSlim _scheduleLock = new(1, 1);
    private readonly SemaphoreSlim _weatherLock = new(1, 1);
    private static readonly HttpClient WeatherHttp = new() { Timeout = TimeSpan.FromSeconds(10) };

    private static string NotesDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "DeskCanvasNotes");
    private static string NotesTrashDir => Path.Combine(NotesDir, ".trash");
    private static string NotesMetaPath => Path.Combine(NotesDir, ".deskcanvas-notes-meta.json");
    private static string RemindersPath => Const.RemindersFile;
    private static string CalendarEventsPath => Path.Combine(Const.ActiveProfileFolder, "calendar_events.json");
    private static string CalDavAccountsPath => Path.Combine(Const.ActiveProfileFolder, "caldav_accounts.json");
    private static string ClockStatePath => Path.Combine(Const.ActiveProfileFolder, "clock_state.json");
    private static string TimetablePath
    {
        get
        {
            var inCurrent = Path.Combine(Const.CurrentFolder, "timetable.json");
            return File.Exists(inCurrent) ? inCurrent : Const.TimetableFile;
        }
    }
    private static string WeatherStatePath => Path.Combine(Const.ActiveProfileFolder, "weather_state.json");

    public bool CanHandle(string method)
    {
        if (string.IsNullOrWhiteSpace(method)) return false;
        return method.StartsWith("notes.", StringComparison.OrdinalIgnoreCase)
            || method.StartsWith("reminders.", StringComparison.OrdinalIgnoreCase)
            || method.StartsWith("calendar.", StringComparison.OrdinalIgnoreCase)
            || method.StartsWith("clock.", StringComparison.OrdinalIgnoreCase)
            || method.StartsWith("schedule.", StringComparison.OrdinalIgnoreCase)
            || method.StartsWith("weather.", StringComparison.OrdinalIgnoreCase)
            || method.StartsWith("clipboard.", StringComparison.OrdinalIgnoreCase);
    }

    public Task<JsonNode?> HandleAsync(string method, JsonObject? @params, CancellationToken ct = default)
    {
        return method.Trim().ToLowerInvariant() switch
        {
            "notes.list" => NotesListAsync(ct),
            "notes.read" => NotesReadAsync(@params, ct),
            "notes.create" => NotesCreateAsync(@params, ct),
            "notes.save" => NotesSaveAsync(@params, ct),
            "notes.delete" => NotesDeleteAsync(@params, ct),
            "notes.restore" => NotesRestoreAsync(@params, ct),
            "notes.togglepin" => NotesTogglePinAsync(@params, ct),
            "notes.openfolder" => NotesOpenFolderAsync(ct),
            "notes.duplicate" => NotesDuplicateAsync(@params, ct),
            "notes.emptytrash" => NotesEmptyTrashAsync(ct),
            "notes.creategroup" => NotesCreateGroupAsync(@params, ct),
            "notes.renamegroup" => NotesRenameGroupAsync(@params, ct),
            "notes.deletegroup" => NotesDeleteGroupAsync(@params, ct),
            "notes.movetogroup" => NotesMoveToGroupAsync(@params, ct),

            "reminders.list" => RemindersListAsync(ct),
            "reminders.upsert" => RemindersUpsertAsync(@params, ct),
            "reminders.toggle" => RemindersToggleAsync(@params, ct),
            "reminders.delete" => RemindersDeleteAsync(@params, ct),
            "reminders.addlist" => RemindersAddListAsync(@params, ct),

            "calendar.listaccounts" => CalendarListAccountsAsync(ct),
            "calendar.getevents" => CalendarGetEventsAsync(@params, ct),
            "calendar.upsertevent" => CalendarUpsertEventAsync(@params, ct),
            "calendar.deleteevent" => CalendarDeleteEventAsync(@params, ct),
            "calendar.savecaldavaccount" => CalendarSaveCalDavAccountAsync(@params, ct),
            "calendar.deleteaccount" => CalendarDeleteAccountAsync(@params, ct),
            "calendar.syncnow" => CalendarSyncNowAsync(ct),

            "clock.getstate" => ClockGetStateAsync(ct),
            "clock.saveworldcities" => ClockSaveWorldCitiesAsync(@params, ct),
            "clock.savealarms" => ClockSaveAlarmsAsync(@params, ct),

            "schedule.get" => ScheduleGetAsync(ct),
            "schedule.save" => ScheduleSaveAsync(@params, ct),
            "schedule.getguide" => Task.FromResult<JsonNode?>(new JsonObject { ["prompt"] = TimetableAiPrompt }),
            "schedule.copyprompt" => ScheduleCopyPromptAsync(ct),
            "schedule.copyjson" => ScheduleCopyJsonAsync(ct),
            "schedule.validatejson" => ScheduleValidateJsonAsync(@params, ct),
            "schedule.pickjsonfile" => SchedulePickJsonFileAsync(ct),
            "schedule.exportjsonfile" => ScheduleExportJsonFileAsync(ct),

            "weather.getstate" => WeatherGetStateAsync(ct),
            "weather.fetch" => WeatherFetchAsync(@params, ct),
            "weather.searchcity" => WeatherSearchCityAsync(@params, ct),
            "weather.addcity" => WeatherAddCityAsync(@params, ct),
            "weather.removecity" => WeatherRemoveCityAsync(@params, ct),
            "weather.setunit" => WeatherSetUnitAsync(@params, ct),

            "clipboard.list" => ClipboardListAsync(ct),
            "clipboard.copy" => ClipboardCopyAsync(@params, ct),
            "clipboard.togglepin" => ClipboardTogglePinAsync(@params, ct),
            "clipboard.delete" => ClipboardDeleteAsync(@params, ct),
            "clipboard.clearunpinned" => ClipboardClearUnpinnedAsync(ct),
            "clipboard.addtext" => ClipboardAddTextAsync(@params, ct),

            _ => throw new NotSupportedException($"Unknown NativeAppsService method: {method}"),
        };
    }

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
            var pinned = LoadPinnedSet().Contains(id);
            return BuildNoteDetail(new FileInfo(path), "notes", pinned, body);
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
            var pinned = LoadPinnedSet();
            if (pinned.Remove(id)) await SavePinnedSetAsync(pinned, ct).ConfigureAwait(false);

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
        }
        catch { }
        return Task.FromResult<JsonNode?>(new JsonObject { ["ok"] = true });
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
            return BuildNoteDetail(new FileInfo(destPath), "notes", false, content);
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

    // =========================================================================
    // 2. REMINDERS (reminders.*) — compatible with MacOSRemindersStore.cs
    // =========================================================================

    private static (List<JsonObject> Lists, List<JsonObject> Items) ReadRemindersStore()
    {
        var lists = new List<JsonObject>();
        var items = new List<JsonObject>();

        if (File.Exists(RemindersPath))
        {
            try
            {
                var root = JsonNode.Parse(File.ReadAllText(RemindersPath, Encoding.UTF8));
                JsonArray? rawItems = root as JsonArray;
                if (root is JsonObject obj)
                {
                    if (obj["lists"] is JsonArray lArr)
                    {
                        foreach (var l in lArr.OfType<JsonObject>())
                        {
                            lists.Add(new JsonObject
                            {
                                ["id"] = Str(l, "id") ?? Guid.NewGuid().ToString("N")[..8],
                                ["name"] = Str(l, "name") ?? "提醒事项",
                                ["color"] = Str(l, "color") ?? "#007AFF",
                            });
                        }
                    }
                    rawItems = obj["items"] as JsonArray ?? obj["Items"] as JsonArray ?? obj["reminders"] as JsonArray;
                }

                if (rawItems != null)
                {
                    int idx = 0;
                    foreach (var entry in rawItems.OfType<JsonObject>())
                    {
                        var title = Str(entry, "title") ?? Str(entry, "Title") ?? Str(entry, "text") ?? string.Empty;
                        if (string.IsNullOrWhiteSpace(title)) continue;
                        var id = Str(entry, "id") ?? Str(entry, "Id") ?? $"rem-{idx++}";
                        var completed = Bool(entry, "isCompleted") || Bool(entry, "IsCompleted") || Bool(entry, "completed") || Bool(entry, "Completed");
                        var due = Str(entry, "dueDate") ?? Str(entry, "DueDate") ?? Str(entry, "due");
                        items.Add(new JsonObject
                        {
                            ["id"] = id,
                            ["listId"] = Str(entry, "listId") ?? "default",
                            ["title"] = title,
                            ["notes"] = Str(entry, "notes") ?? string.Empty,
                            ["isCompleted"] = completed,
                            ["flagged"] = Bool(entry, "flagged"),
                            ["priority"] = Int(entry, "priority"),
                            ["dueDate"] = string.IsNullOrWhiteSpace(due) ? null : due,
                        });
                    }
                }
            }
            catch { }
        }

        if (lists.Count == 0)
        {
            lists.Add(new JsonObject { ["id"] = "default", ["name"] = "提醒事项", ["color"] = "#007AFF" });
        }

        return (lists, items);
    }

    private static async Task<JsonObject> WriteRemindersStoreAsync(List<JsonObject> lists, List<JsonObject> items, CancellationToken ct)
    {
        var lArr = new JsonArray();
        foreach (var l in lists) lArr.Add(l.DeepClone());
        var iArr = new JsonArray();
        foreach (var i in items) iArr.Add(i.DeepClone());

        var payload = new JsonObject { ["lists"] = lArr, ["items"] = iArr };
        await AtomicWriteTextAsync(RemindersPath, payload.ToJsonString(WriteJsonOptions), ct).ConfigureAwait(false);
        return payload;
    }

    private async Task<JsonNode?> RemindersListAsync(CancellationToken ct)
    {
        await _remindersLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var (lists, items) = ReadRemindersStore();
            var lArr = new JsonArray(); foreach (var l in lists) lArr.Add(l);
            var iArr = new JsonArray(); foreach (var i in items) iArr.Add(i);
            return new JsonObject { ["lists"] = lArr, ["items"] = iArr };
        }
        finally { _remindersLock.Release(); }
    }

    private async Task<JsonNode?> RemindersUpsertAsync(JsonObject? @params, CancellationToken ct)
    {
        var incoming = @params?["item"] as JsonObject ?? @params;
        if (incoming == null) throw new ArgumentException("item is required.");

        await _remindersLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var (lists, items) = ReadRemindersStore();
            var id = Str(incoming, "id");
            if (string.IsNullOrWhiteSpace(id)) id = $"rem-{Guid.NewGuid():N}"[..16];

            var normalized = new JsonObject
            {
                ["id"] = id,
                ["listId"] = Str(incoming, "listId") ?? "default",
                ["title"] = (Str(incoming, "title") ?? string.Empty).Trim(),
                ["notes"] = Str(incoming, "notes") ?? string.Empty,
                ["isCompleted"] = Bool(incoming, "isCompleted"),
                ["flagged"] = Bool(incoming, "flagged"),
                ["priority"] = Math.Clamp(Int(incoming, "priority"), 0, 3),
                ["dueDate"] = string.IsNullOrWhiteSpace(Str(incoming, "dueDate")) ? null : Str(incoming, "dueDate"),
            };

            var idx = items.FindIndex(x => string.Equals(Str(x, "id"), id, StringComparison.Ordinal));
            if (idx >= 0) items[idx] = normalized;
            else items.Add(normalized);

            return await WriteRemindersStoreAsync(lists, items, ct).ConfigureAwait(false);
        }
        finally { _remindersLock.Release(); }
    }

    private async Task<JsonNode?> RemindersToggleAsync(JsonObject? @params, CancellationToken ct)
    {
        var id = Str(@params, "id");
        var field = (Str(@params, "field") ?? "completed").ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(id)) throw new ArgumentException("id is required.");

        await _remindersLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var (lists, items) = ReadRemindersStore();
            var target = items.FirstOrDefault(x => string.Equals(Str(x, "id"), id, StringComparison.Ordinal));
            if (target != null)
            {
                if (field == "flagged") target["flagged"] = !Bool(target, "flagged");
                else target["isCompleted"] = !Bool(target, "isCompleted");
            }
            return await WriteRemindersStoreAsync(lists, items, ct).ConfigureAwait(false);
        }
        finally { _remindersLock.Release(); }
    }

    private async Task<JsonNode?> RemindersDeleteAsync(JsonObject? @params, CancellationToken ct)
    {
        var id = Str(@params, "id");
        await _remindersLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var (lists, items) = ReadRemindersStore();
            items.RemoveAll(x => string.Equals(Str(x, "id"), id, StringComparison.Ordinal));
            return await WriteRemindersStoreAsync(lists, items, ct).ConfigureAwait(false);
        }
        finally { _remindersLock.Release(); }
    }

    private async Task<JsonNode?> RemindersAddListAsync(JsonObject? @params, CancellationToken ct)
    {
        var name = (Str(@params, "name") ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(name)) throw new ArgumentException("name is required.");
        var color = Str(@params, "color") ?? "#007AFF";

        await _remindersLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var (lists, items) = ReadRemindersStore();
            lists.Add(new JsonObject
            {
                ["id"] = $"list-{Guid.NewGuid():N}"[..12],
                ["name"] = name,
                ["color"] = color,
            });
            return await WriteRemindersStoreAsync(lists, items, ct).ConfigureAwait(false);
        }
        finally { _remindersLock.Release(); }
    }

    // =========================================================================
    // 3. CALENDAR + LIGHTWEIGHT CALDAV (calendar.*)
    // =========================================================================

    private static List<JsonObject> ReadCalendarEvents()
    {
        var list = new List<JsonObject>();
        if (!File.Exists(CalendarEventsPath)) return list;
        try
        {
            var root = JsonNode.Parse(File.ReadAllText(CalendarEventsPath, Encoding.UTF8));
            var arr = root as JsonArray ?? (root as JsonObject)?["events"] as JsonArray;
            if (arr == null) return list;
            foreach (var item in arr.OfType<JsonObject>())
                list.Add((JsonObject)item.DeepClone());
        }
        catch { }
        return list;
    }

    private static Task WriteCalendarEventsAsync(List<JsonObject> events, CancellationToken ct)
    {
        var arr = new JsonArray();
        foreach (var e in events) arr.Add(e.DeepClone());
        var root = new JsonObject { ["events"] = arr };
        return AtomicWriteTextAsync(CalendarEventsPath, root.ToJsonString(WriteJsonOptions), ct);
    }

    private static List<JsonObject> ReadCalDavAccountsRaw()
    {
        var list = new List<JsonObject>();
        if (!File.Exists(CalDavAccountsPath)) return list;
        try
        {
            var root = JsonNode.Parse(File.ReadAllText(CalDavAccountsPath, Encoding.UTF8)) as JsonObject;
            if (root?["accounts"] is JsonArray arr)
            {
                foreach (var a in arr.OfType<JsonObject>())
                    list.Add((JsonObject)a.DeepClone());
            }
        }
        catch { }
        return list;
    }

    private static Task WriteCalDavAccountsRawAsync(List<JsonObject> accounts, CancellationToken ct)
    {
        var arr = new JsonArray();
        foreach (var a in accounts) arr.Add(a.DeepClone());
        var root = new JsonObject { ["accounts"] = arr };
        return AtomicWriteTextAsync(CalDavAccountsPath, root.ToJsonString(WriteJsonOptions), ct);
    }

    private static JsonObject ToPublicAccountDto(JsonObject raw)
    {
        var copy = (JsonObject)raw.DeepClone();
        copy.Remove("encryptedPassword");
        return copy;
    }

    private static JsonObject BuildLocalAccountDto() => new()
    {
        ["id"] = LocalCalendarId,
        ["provider"] = "local",
        ["displayName"] = "本地日历",
        ["serverUrl"] = string.Empty,
        ["username"] = string.Empty,
        ["lastSyncUtc"] = null,
        ["lastError"] = null,
        ["calendars"] = new JsonArray
        {
            new JsonObject
            {
                ["id"] = LocalCalendarId,
                ["accountId"] = LocalCalendarId,
                ["name"] = "本地日历",
                ["color"] = "#007AFF",
                ["href"] = string.Empty,
                ["readOnly"] = false,
                ["enabled"] = true,
            },
        },
    };

    private async Task<JsonNode?> CalendarListAccountsAsync(CancellationToken ct)
    {
        await _calendarLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var arr = new JsonArray { BuildLocalAccountDto() };
            foreach (var raw in ReadCalDavAccountsRaw())
                arr.Add(ToPublicAccountDto(raw));
            return new JsonObject { ["accounts"] = arr };
        }
        finally { _calendarLock.Release(); }
    }

    private async Task<JsonNode?> CalendarGetEventsAsync(JsonObject? @params, CancellationToken ct)
    {
        var startStr = Str(@params, "start");
        var endStr = Str(@params, "end");
        var startDate = DateTime.TryParse(startStr, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var s)
            ? s.Date : DateTime.Today.AddDays(-35);
        var endDate = DateTime.TryParse(endStr, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var e)
            ? e.Date.AddDays(1).AddSeconds(-1) : DateTime.Today.AddDays(45);

        await _calendarLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var all = ReadCalendarEvents();
            var arr = new JsonArray();
            foreach (var ev in all)
            {
                if (!DateTime.TryParse(Str(ev, "start"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var evStart))
                    continue;
                var evEnd = DateTime.TryParse(Str(ev, "end"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var parsedEnd)
                    ? parsedEnd : evStart.AddHours(1);
                if (evEnd < startDate || evStart > endDate) continue;
                arr.Add(ev);
            }
            return new JsonObject { ["events"] = arr };
        }
        finally { _calendarLock.Release(); }
    }

    private async Task<JsonNode?> CalendarUpsertEventAsync(JsonObject? @params, CancellationToken ct)
    {
        var ev = @params?["event"] as JsonObject ?? @params;
        if (ev == null) throw new ArgumentException("event is required.");

        await _calendarLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var events = ReadCalendarEvents();
            var id = Str(ev, "id");
            if (string.IsNullOrWhiteSpace(id)) id = $"evt-{Guid.NewGuid():N}"[..16];

            var normalized = new JsonObject
            {
                ["id"] = id,
                ["calendarId"] = Str(ev, "calendarId") ?? LocalCalendarId,
                ["uid"] = Str(ev, "uid") ?? id,
                ["title"] = (Str(ev, "title") ?? "新日程").Trim(),
                ["start"] = Str(ev, "start") ?? DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture),
                ["end"] = Str(ev, "end") ?? DateTime.Now.AddHours(1).ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture),
                ["isAllDay"] = Bool(ev, "isAllDay"),
                ["accentHex"] = Str(ev, "accentHex") ?? "#007AFF",
                ["calendarName"] = Str(ev, "calendarName") ?? "本地日历",
                ["location"] = Str(ev, "location"),
                ["notes"] = Str(ev, "notes"),
                ["isHoliday"] = false,
                ["readOnly"] = false,
            };

            var idx = events.FindIndex(x => string.Equals(Str(x, "id"), id, StringComparison.Ordinal));
            if (idx >= 0) events[idx] = normalized;
            else events.Add(normalized);

            await WriteCalendarEventsAsync(events, ct).ConfigureAwait(false);
            return normalized.DeepClone();
        }
        finally { _calendarLock.Release(); }
    }

    private async Task<JsonNode?> CalendarDeleteEventAsync(JsonObject? @params, CancellationToken ct)
    {
        var id = Str(@params, "id");
        await _calendarLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var events = ReadCalendarEvents();
            events.RemoveAll(x => string.Equals(Str(x, "id"), id, StringComparison.Ordinal));
            await WriteCalendarEventsAsync(events, ct).ConfigureAwait(false);
            return new JsonObject { ["ok"] = true };
        }
        finally { _calendarLock.Release(); }
    }

    private async Task<JsonNode?> CalendarSaveCalDavAccountAsync(JsonObject? @params, CancellationToken ct)
    {
        var editId = (Str(@params, "id") ?? string.Empty).Trim();
        var provider = (Str(@params, "provider") ?? "Custom").Trim();
        var displayName = (Str(@params, "displayName") ?? provider).Trim();
        var serverUrl = (Str(@params, "serverUrl") ?? string.Empty).Trim();
        var username = (Str(@params, "username") ?? string.Empty).Trim();
        var password = Str(@params, "password") ?? string.Empty;

        if (string.IsNullOrWhiteSpace(serverUrl))
            throw new ArgumentException("服务器 URL 不能为空。");

        await _calendarLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var accounts = ReadCalDavAccountsRaw();
            JsonObject? existing = !string.IsNullOrEmpty(editId)
                ? accounts.FirstOrDefault(a => string.Equals(Str(a, "id"), editId, StringComparison.Ordinal))
                : null;

            JsonObject rawAccount;
            if (existing != null)
            {
                existing["provider"] = provider;
                existing["displayName"] = string.IsNullOrEmpty(displayName) ? provider : displayName;
                existing["serverUrl"] = serverUrl;
                existing["username"] = username;
                if (!string.IsNullOrEmpty(password))
                {
                    existing["encryptedPassword"] = EncryptSecret(password);
                }
                existing["lastError"] = null;
                rawAccount = existing;
            }
            else
            {
                var acctId = $"caldav-{Guid.NewGuid():N}"[..14];
                rawAccount = new JsonObject
                {
                    ["id"] = acctId,
                    ["provider"] = provider,
                    ["displayName"] = string.IsNullOrEmpty(displayName) ? provider : displayName,
                    ["serverUrl"] = serverUrl,
                    ["username"] = username,
                    ["encryptedPassword"] = EncryptSecret(password),
                    ["lastSyncUtc"] = null,
                    ["lastError"] = null,
                    ["calendars"] = new JsonArray(),
                };
                accounts.Add(rawAccount);
            }

            await SyncSingleAccountInternalAsync(rawAccount, ct).ConfigureAwait(false);
            await WriteCalDavAccountsRawAsync(accounts, ct).ConfigureAwait(false);
            return ToPublicAccountDto(rawAccount);
        }
        finally { _calendarLock.Release(); }
    }

    private async Task<JsonNode?> CalendarDeleteAccountAsync(JsonObject? @params, CancellationToken ct)
    {
        var id = Str(@params, "id");
        await _calendarLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var accounts = ReadCalDavAccountsRaw();
            var removed = accounts.FirstOrDefault(a => string.Equals(Str(a, "id"), id, StringComparison.Ordinal));
            var calIds = new HashSet<string>(StringComparer.Ordinal);
            if (removed?["calendars"] is JsonArray cals)
            {
                foreach (var c in cals.OfType<JsonObject>())
                {
                    var cid = Str(c, "id");
                    if (!string.IsNullOrEmpty(cid)) calIds.Add(cid);
                }
            }
            accounts.RemoveAll(a => string.Equals(Str(a, "id"), id, StringComparison.Ordinal));
            await WriteCalDavAccountsRawAsync(accounts, ct).ConfigureAwait(false);

            if (calIds.Count > 0)
            {
                var events = ReadCalendarEvents();
                events.RemoveAll(e => calIds.Contains(Str(e, "calendarId") ?? string.Empty));
                await WriteCalendarEventsAsync(events, ct).ConfigureAwait(false);
            }
            return new JsonObject { ["ok"] = true };
        }
        finally { _calendarLock.Release(); }
    }

    private async Task<JsonNode?> CalendarSyncNowAsync(CancellationToken ct)
    {
        await _calendarLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var accounts = ReadCalDavAccountsRaw();
            if (accounts.Count == 0)
            {
                return new JsonObject
                {
                    ["ok"] = true,
                    ["syncedAccounts"] = 0,
                    ["updatedEvents"] = 0,
                    ["message"] = "尚未配置 CalDAV 账户，当前仅显示本地日历。",
                };
            }

            int synced = 0, updated = 0;
            var errors = new List<string>();
            foreach (var acct in accounts)
            {
                var (ok, count, err) = await SyncSingleAccountInternalAsync(acct, ct).ConfigureAwait(false);
                if (ok) { synced++; updated += count; }
                else if (!string.IsNullOrEmpty(err)) errors.Add(err);
            }
            await WriteCalDavAccountsRawAsync(accounts, ct).ConfigureAwait(false);

            var msg = errors.Count == 0
                ? $"已同步 {synced} 个账户，更新 {updated} 条日程"
                : $"同步完成（{synced}/{accounts.Count} 成功）：{errors[0]}";
            return new JsonObject
            {
                ["ok"] = errors.Count == 0,
                ["syncedAccounts"] = synced,
                ["updatedEvents"] = updated,
                ["message"] = msg,
            };
        }
        finally { _calendarLock.Release(); }
    }

    private async Task<(bool Ok, int EventCount, string? Error)> SyncSingleAccountInternalAsync(JsonObject acct, CancellationToken ct)
    {
        var acctId = Str(acct, "id") ?? "caldav";
        var provider = (Str(acct, "provider") ?? "CalDAV").Trim();
        var displayName = (Str(acct, "displayName") ?? provider).Trim();
        var baseUrl = (Str(acct, "serverUrl") ?? string.Empty).Trim();
        if (baseUrl.StartsWith("webcal://", StringComparison.OrdinalIgnoreCase))
            baseUrl = "https://" + baseUrl["webcal://".Length..];
        var username = Str(acct, "username") ?? string.Empty;
        var password = DecryptSecret(Str(acct, "encryptedPassword") ?? string.Empty);

        try
        {
            if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var baseUri))
                throw new InvalidOperationException("服务器地址格式无效，请以 https:// 开头。");

            // Use DeskCanvas proxy settings (Auto/System/Custom/Direct — critical for iCloud, Google, Fastmail, etc.)
            using var handler = DeskCanvas.Core.Services.ProxySettings.CreateHandler();
            handler.AllowAutoRedirect = false;
            handler.AutomaticDecompression = System.Net.DecompressionMethods.All;
            using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30) };
            var authHeader = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{username}:{password}"));

            // Direct ICS / webcal subscription mode
            var isIcs = provider.Equals("ICS", StringComparison.OrdinalIgnoreCase)
                || baseUrl.EndsWith(".ics", StringComparison.OrdinalIgnoreCase)
                || baseUrl.Contains(".ics?", StringComparison.OrdinalIgnoreCase);
            if (isIcs)
            {
                using var icsHandler = DeskCanvas.Core.Services.ProxySettings.CreateHandler();
                icsHandler.AllowAutoRedirect = true;
                icsHandler.AutomaticDecompression = System.Net.DecompressionMethods.All;
                using var icsHttp = new HttpClient(icsHandler) { Timeout = TimeSpan.FromSeconds(30) };
                using var req = new HttpRequestMessage(HttpMethod.Get, baseUri);
                req.Headers.UserAgent.ParseAdd("DeskCanvas/2.2");
                if (!string.IsNullOrEmpty(username))
                    req.Headers.Authorization = new AuthenticationHeaderValue("Basic", authHeader);
                using var resp = await icsHttp.SendAsync(req, ct).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                    throw new InvalidOperationException($"订阅日历拉取失败 (HTTP {(int)resp.StatusCode})。");
                var icsText = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                var calId = $"{acctId}-ics";
                var calName = string.IsNullOrWhiteSpace(displayName) ? "订阅日历" : displayName;
                var calColor = "#34C759";
                acct["calendars"] = new JsonArray
                {
                    new JsonObject
                    {
                        ["id"] = calId,
                        ["accountId"] = acctId,
                        ["name"] = calName,
                        ["color"] = calColor,
                        ["href"] = baseUrl,
                        ["readOnly"] = true,
                        ["enabled"] = true,
                    },
                };
                var syncedIcs = new List<JsonObject>();
                ParseIcsEvents(icsText, calId, calName, calColor, syncedIcs);
                var existingIcs = ReadCalendarEvents();
                existingIcs.RemoveAll(e => string.Equals(Str(e, "calendarId"), calId, StringComparison.Ordinal));
                existingIcs.AddRange(syncedIcs);
                await WriteCalendarEventsAsync(existingIcs, ct).ConfigureAwait(false);
                acct["lastSyncUtc"] = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture);
                acct["lastError"] = null;
                return (true, syncedIcs.Count, null);
            }

            // 1. Discover principal -> calendar-home-set -> calendars
            //    Support RFC 6764 /.well-known/caldav fallback AND direct calendar URLs.
            Uri? principalUri = null;
            var discoveryCandidates = new List<Uri> { baseUri };
            var wellKnownUri = new Uri(baseUri.GetLeftPart(UriPartial.Authority) + "/.well-known/caldav");
            if (!Uri.Equals(baseUri, wellKnownUri))
                discoveryCandidates.Add(wellKnownUri);

            foreach (var cand in discoveryCandidates)
            {
                try
                {
                    principalUri = await DiscoverHrefAsync(http, cand, authHeader,
                        "<?xml version=\"1.0\" encoding=\"utf-8\"?><d:propfind xmlns:d=\"DAV:\"><d:prop><d:current-user-principal/></d:prop></d:propfind>",
                        "current-user-principal", ct).ConfigureAwait(false);
                    if (principalUri != null) break;
                }
                catch (HttpRequestException) { throw; }
                catch (InvalidOperationException ex) when (ex.Message.Contains("401")) { throw; }
                catch { /* try next candidate or treat baseUri as direct home/calendar URL */ }
            }
            principalUri ??= baseUri;

            Uri homeUri = principalUri;
            try
            {
                homeUri = await DiscoverHrefAsync(http, principalUri, authHeader,
                    "<?xml version=\"1.0\" encoding=\"utf-8\"?><d:propfind xmlns:d=\"DAV:\" xmlns:c=\"urn:ietf:params:xml:ns:caldav\"><d:prop><c:calendar-home-set/></d:prop></d:propfind>",
                    "calendar-home-set", ct).ConfigureAwait(false) ?? principalUri;
            }
            catch (InvalidOperationException ex) when (ex.Message.Contains("401")) { throw; }
            catch { homeUri = baseUri; }

            var calendars = await DiscoverCalendarsAsync(http, homeUri, authHeader, acctId, ct).ConfigureAwait(false);
            if (calendars.Count == 0 && !Uri.Equals(homeUri, baseUri))
            {
                try { calendars = await DiscoverCalendarsAsync(http, baseUri, authHeader, acctId, ct).ConfigureAwait(false); }
                catch { }
            }
            var calArray = new JsonArray();
            foreach (var c in calendars) calArray.Add(c.DeepClone());
            acct["calendars"] = calArray;

            if (calendars.Count == 0)
                throw new InvalidOperationException("已连接服务器，但未发现日历列表，请确认 CalDAV 地址与权限是否正确。");

            // 2. REPORT calendar-query for each discovered calendar (with fallback if time-range is rejected
            //    or if server omits calendar-data and requires calendar-multiget).
            var syncedEvents = new List<JsonObject>();
            var startUtc = DateTime.UtcNow.AddDays(-60).ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
            var endUtc = DateTime.UtcNow.AddDays(180).ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
            var reportXmlWithRange =
                $"<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
                $"<c:calendar-query xmlns:d=\"DAV:\" xmlns:c=\"urn:ietf:params:xml:ns:caldav\">" +
                $"<d:prop><d:getetag/><c:calendar-data/></d:prop>" +
                $"<c:filter><c:comp-filter name=\"VCALENDAR\"><c:comp-filter name=\"VEVENT\">" +
                $"<c:time-range start=\"{startUtc}\" end=\"{endUtc}\"/>" +
                $"</c:comp-filter></c:comp-filter></c:filter></c:calendar-query>";
            const string reportXmlAllEvents =
                "<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
                "<c:calendar-query xmlns:d=\"DAV:\" xmlns:c=\"urn:ietf:params:xml:ns:caldav\">" +
                "<d:prop><d:getetag/><c:calendar-data/></d:prop>" +
                "<c:filter><c:comp-filter name=\"VCALENDAR\"><c:comp-filter name=\"VEVENT\"/></c:comp-filter></c:filter></c:calendar-query>";

            var ownedCalIds = new HashSet<string>(StringComparer.Ordinal);
            var reportFailures = new List<string>();
            foreach (var cal in calendars)
            {
                var calId = Str(cal, "id") ?? acctId;
                var calName = Str(cal, "name") ?? "CalDAV";
                var calColor = Str(cal, "color") ?? "#007AFF";
                var href = Str(cal, "href") ?? string.Empty;
                ownedCalIds.Add(calId);
                if (string.IsNullOrWhiteSpace(href)) continue;

                var calUri = new Uri(href);
                var resp = await SendWebDavAsync(http, ReportMethod, calUri, authHeader, "1", reportXmlWithRange, ct).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                {
                    resp.Dispose();
                    resp = await SendWebDavAsync(http, ReportMethod, calUri, authHeader, "1", reportXmlAllEvents, ct).ConfigureAwait(false);
                }

                using (resp)
                {
                    if (!resp.IsSuccessStatusCode)
                    {
                        reportFailures.Add($"{calName}(HTTP {(int)resp.StatusCode})");
                        continue;
                    }
                    var xml = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                    var before = syncedEvents.Count;
                    ParseCalDavReportEvents(xml, calId, calName, calColor, syncedEvents);

                    // If server returned hrefs without inline calendar-data, fetch via calendar-multiget
                    if (syncedEvents.Count == before)
                    {
                        var itemHrefs = ExtractEventHrefsFromMultiStatus(xml, calUri);
                        if (itemHrefs.Count > 0)
                        {
                            var mgBody = BuildMultiGetXml(itemHrefs);
                            using var mgResp = await SendWebDavAsync(http, ReportMethod, calUri, authHeader, "1", mgBody, ct).ConfigureAwait(false);
                            if (mgResp.IsSuccessStatusCode)
                            {
                                var mgXml = await mgResp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                                ParseCalDavReportEvents(mgXml, calId, calName, calColor, syncedEvents);
                            }
                        }
                    }
                }
            }

            if (syncedEvents.Count == 0 && reportFailures.Count == calendars.Count && reportFailures.Count > 0)
                throw new InvalidOperationException($"读取日历日程失败：{string.Join("、", reportFailures)}");

            // 3. Merge into calendar_events.json preserving local events and other accounts
            var existing = ReadCalendarEvents();
            existing.RemoveAll(e => ownedCalIds.Contains(Str(e, "calendarId") ?? string.Empty));
            existing.AddRange(syncedEvents);
            await WriteCalendarEventsAsync(existing, ct).ConfigureAwait(false);

            acct["lastSyncUtc"] = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture);
            acct["lastError"] = null;
            return (true, syncedEvents.Count, null);
        }
        catch (Exception ex)
        {
            acct["lastError"] = ex.Message;
            return (false, 0, ex.Message);
        }
    }

    private static async Task<HttpResponseMessage> SendWebDavAsync(
        HttpClient http, HttpMethod method, Uri uri, string basicAuth, string depth, string xmlBody, CancellationToken ct)
    {
        var current = uri;
        for (int hop = 0; hop < 6; hop++)
        {
            using var req = new HttpRequestMessage(method, current);
            req.Headers.Authorization = new AuthenticationHeaderValue("Basic", basicAuth);
            req.Headers.TryAddWithoutValidation("Depth", depth);
            req.Headers.TryAddWithoutValidation("Accept", "application/xml, text/xml;q=0.9, */*;q=0.5");
            req.Headers.UserAgent.ParseAdd("DeskCanvas/2.2");
            req.Content = new StringContent(xmlBody, Encoding.UTF8, "application/xml");

            var resp = await http.SendAsync(req, ct).ConfigureAwait(false);
            var code = (int)resp.StatusCode;
            if (code is 301 or 302 or 303 or 307 or 308 && resp.Headers.Location != null)
            {
                var next = resp.Headers.Location.IsAbsoluteUri
                    ? resp.Headers.Location
                    : new Uri(current, resp.Headers.Location);
                resp.Dispose();
                if (current.Scheme == Uri.UriSchemeHttps && next.Scheme != Uri.UriSchemeHttps)
                    throw new InvalidOperationException("Refused insecure HTTPS-to-HTTP redirect.");
                current = next;
                continue;
            }
            return resp;
        }
        throw new InvalidOperationException("Too many CalDAV redirects.");
    }

    private static void ThrowIfWebDavError(HttpResponseMessage resp)
    {
        var code = (int)resp.StatusCode;
        if (code == 401)
            throw new InvalidOperationException("认证失败 (401)：请检查用户名与应用专用密码（iCloud 需使用 Apple 账户生成的应用专用密码）。");
        if (code == 403)
            throw new InvalidOperationException("无权访问该日历服务器 (403)。");
        if (code == 404)
            throw new InvalidOperationException("服务器路径不存在 (404)，请核对 CalDAV 地址。");
        if (!resp.IsSuccessStatusCode)
            throw new InvalidOperationException($"CalDAV 服务器返回错误 (HTTP {code})。");
    }

    private static async Task<Uri?> DiscoverHrefAsync(
        HttpClient http, Uri uri, string auth, string body, string propLocalName, CancellationToken ct)
    {
        using var resp = await SendWebDavAsync(http, PropfindMethod, uri, auth, "0", body, ct).ConfigureAwait(false);
        ThrowIfWebDavError(resp);
        var resolvedBase = resp.RequestMessage?.RequestUri ?? uri;
        var text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(text)) return null;
        var doc = XDocument.Parse(text);
        // Find the first matching prop element that actually contains a non-empty <href>
        // (ignores 404 propstats containing an empty self-closing element).
        foreach (var prop in doc.Descendants().Where(e => e.Name.LocalName.Equals(propLocalName, StringComparison.OrdinalIgnoreCase)))
        {
            var href = prop.Descendants().FirstOrDefault(e => e.Name.LocalName.Equals("href", StringComparison.OrdinalIgnoreCase))?.Value.Trim();
            if (!string.IsNullOrEmpty(href))
                return new Uri(resolvedBase, href);
        }
        return null;
    }

    private static async Task<List<JsonObject>> DiscoverCalendarsAsync(
        HttpClient http, Uri homeUri, string auth, string acctId, CancellationToken ct)
    {
        const string body =
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
            "<d:propfind xmlns:d=\"DAV:\" xmlns:c=\"urn:ietf:params:xml:ns:caldav\" xmlns:a=\"http://apple.com/ns/ical/\">" +
            "<d:prop><d:resourcetype/><d:displayname/><a:calendar-color/><c:supported-calendar-component-set/></d:prop></d:propfind>";

        var result = new List<JsonObject>();
        using var resp = await SendWebDavAsync(http, PropfindMethod, homeUri, auth, "1", body, ct).ConfigureAwait(false);
        ThrowIfWebDavError(resp);
        var resolvedBase = resp.RequestMessage?.RequestUri ?? homeUri;
        var doc = XDocument.Parse(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
        int idx = 0;

        foreach (var r in doc.Descendants().Where(e => e.Name.LocalName.Equals("response", StringComparison.OrdinalIgnoreCase)))
        {
            var isCal = r.Descendants().Any(e => e.Name.LocalName.Equals("calendar", StringComparison.OrdinalIgnoreCase));
            if (!isCal) continue;

            // Skip VTODO-only (Reminders) collections if supported-calendar-component-set is explicitly present
            var compSet = r.Descendants().FirstOrDefault(e => e.Name.LocalName.Equals("supported-calendar-component-set", StringComparison.OrdinalIgnoreCase));
            if (compSet != null)
            {
                var comps = compSet.Descendants()
                    .Where(e => e.Name.LocalName.Equals("comp", StringComparison.OrdinalIgnoreCase))
                    .Select(e => e.Attribute("name")?.Value)
                    .Where(v => !string.IsNullOrEmpty(v))
                    .ToList();
                if (comps.Count > 0 && !comps.Any(c => string.Equals(c, "VEVENT", StringComparison.OrdinalIgnoreCase)))
                    continue;
            }

            var hrefVal = r.Descendants().FirstOrDefault(e => e.Name.LocalName.Equals("href", StringComparison.OrdinalIgnoreCase))?.Value.Trim();
            if (string.IsNullOrEmpty(hrefVal)) continue;

            var name = r.Descendants().FirstOrDefault(e => e.Name.LocalName.Equals("displayname", StringComparison.OrdinalIgnoreCase))?.Value.Trim();
            var color = r.Descendants().FirstOrDefault(e => e.Name.LocalName.Equals("calendar-color", StringComparison.OrdinalIgnoreCase))?.Value.Trim();
            if (string.IsNullOrEmpty(color) || !color.StartsWith('#')) color = "#007AFF";
            else if (color.Length == 9) color = color[..7];

            var absHref = new Uri(resolvedBase, hrefVal).ToString();
            result.Add(new JsonObject
            {
                ["id"] = $"{acctId}-c{idx++}",
                ["accountId"] = acctId,
                ["name"] = string.IsNullOrWhiteSpace(name) ? "日历" : name,
                ["color"] = color,
                ["href"] = absHref,
                ["readOnly"] = true,
                ["enabled"] = true,
            });
        }
        return result;
    }

    private static List<string> ExtractEventHrefsFromMultiStatus(string xml, Uri calUri)
    {
        var hrefs = new List<string>();
        try
        {
            var doc = XDocument.Parse(xml);
            foreach (var r in doc.Descendants().Where(e => e.Name.LocalName.Equals("response", StringComparison.OrdinalIgnoreCase)))
            {
                var h = r.Descendants().FirstOrDefault(e => e.Name.LocalName.Equals("href", StringComparison.OrdinalIgnoreCase))?.Value.Trim();
                if (string.IsNullOrEmpty(h)) continue;
                var abs = new Uri(calUri, h);
                if (!Uri.Equals(abs, calUri))
                    hrefs.Add(abs.AbsolutePath);
            }
        }
        catch { }
        return hrefs;
    }

    private static string BuildMultiGetXml(List<string> hrefs)
    {
        var sb = new StringBuilder();
        sb.Append("<?xml version=\"1.0\" encoding=\"utf-8\"?>");
        sb.Append("<c:calendar-multiget xmlns:d=\"DAV:\" xmlns:c=\"urn:ietf:params:xml:ns:caldav\">");
        sb.Append("<d:prop><d:getetag/><c:calendar-data/></d:prop>");
        foreach (var h in hrefs.Take(300))
            sb.Append("<d:href>").Append(System.Security.SecurityElement.Escape(h)).Append("</d:href>");
        sb.Append("</c:calendar-multiget>");
        return sb.ToString();
    }

    private static void ParseCalDavReportEvents(
        string xml, string calId, string calName, string calColor, List<JsonObject> target)
    {
        try
        {
            var doc = XDocument.Parse(xml);
            foreach (var calData in doc.Descendants().Where(e => e.Name.LocalName.Equals("calendar-data", StringComparison.OrdinalIgnoreCase)))
            {
                var ics = calData.Value;
                if (string.IsNullOrWhiteSpace(ics)) continue;
                ParseIcsEvents(ics, calId, calName, calColor, target);
            }
        }
        catch { }
    }

    private static void ParseIcsEvents(string ics, string calId, string calName, string calColor, List<JsonObject> target)
    {
        // RFC 5545 line unfolding
        var unfolded = ics.Replace("\r\n ", "").Replace("\r\n\t", "").Replace("\n ", "").Replace("\n\t", "");
        var lines = unfolded.Replace("\r\n", "\n").Split('\n');

        bool inEvent = false;
        bool inAlarm = false;
        string? uid = null, summary = null, location = null, desc = null, dtStart = null, dtEnd = null;
        bool allDay = false;

        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (line.Equals("BEGIN:VALARM", StringComparison.OrdinalIgnoreCase))
            {
                inAlarm = true;
                continue;
            }
            if (line.Equals("END:VALARM", StringComparison.OrdinalIgnoreCase))
            {
                inAlarm = false;
                continue;
            }
            if (line.Equals("BEGIN:VEVENT", StringComparison.OrdinalIgnoreCase))
            {
                inEvent = true; inAlarm = false; uid = summary = location = desc = dtStart = dtEnd = null; allDay = false;
                continue;
            }
            if (line.Equals("END:VEVENT", StringComparison.OrdinalIgnoreCase))
            {
                if (inEvent && !string.IsNullOrWhiteSpace(summary) && TryParseIcsDate(dtStart, out var startDt, out var parsedAllDay))
                {
                    allDay = allDay || parsedAllDay;
                    if (!TryParseIcsDate(dtEnd, out var endDt, out _))
                        endDt = allDay ? startDt.AddDays(1) : startDt.AddHours(1);
                    if (allDay && endDt > startDt) endDt = endDt.AddDays(-1);

                    var evUid = string.IsNullOrWhiteSpace(uid) ? Guid.NewGuid().ToString("N")[..12] : uid;
                    target.Add(new JsonObject
                    {
                        ["id"] = $"{calId}:{evUid}",
                        ["calendarId"] = calId,
                        ["uid"] = evUid,
                        ["title"] = UnescapeIcs(summary),
                        ["start"] = allDay
                            ? startDt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                            : startDt.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture),
                        ["end"] = allDay
                            ? endDt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                            : endDt.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture),
                        ["isAllDay"] = allDay,
                        ["accentHex"] = calColor,
                        ["calendarName"] = calName,
                        ["location"] = location != null ? UnescapeIcs(location) : null,
                        ["notes"] = desc != null ? UnescapeIcs(desc) : null,
                        ["isHoliday"] = false,
                        ["readOnly"] = true,
                    });
                }
                inEvent = false;
                inAlarm = false;
                continue;
            }
            if (!inEvent || inAlarm) continue;

            var colon = line.IndexOf(':');
            if (colon <= 0) continue;
            var keyPart = line[..colon];
            var valPart = line[(colon + 1)..];
            var propName = keyPart.Split(';')[0].ToUpperInvariant();

            switch (propName)
            {
                case "UID": uid = valPart; break;
                case "SUMMARY": summary = valPart; break;
                case "LOCATION": location = valPart; break;
                case "DESCRIPTION": desc = valPart; break;
                case "DTSTART":
                    dtStart = valPart;
                    if (keyPart.Contains("VALUE=DATE", StringComparison.OrdinalIgnoreCase) && !keyPart.Contains("DATE-TIME", StringComparison.OrdinalIgnoreCase)) allDay = true;
                    break;
                case "DTEND": dtEnd = valPart; break;
            }
        }
    }

    private static bool TryParseIcsDate(string? raw, out DateTime localDt, out bool isAllDay)
    {
        localDt = default; isAllDay = false;
        if (string.IsNullOrWhiteSpace(raw)) return false;
        raw = raw.Trim();
        if (raw.Length == 8 && DateTime.TryParseExact(raw, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
        {
            localDt = d; isAllDay = true; return true;
        }
        if (raw.EndsWith('Z') && DateTime.TryParseExact(raw, "yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var utc))
        {
            localDt = utc.ToLocalTime(); return true;
        }
        if (DateTime.TryParseExact(raw, "yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var loc))
        {
            localDt = loc; return true;
        }
        return false;
    }

    private static string UnescapeIcs(string s) =>
        s.Replace("\\n", "\n").Replace("\\,", ",").Replace("\\;", ";").Replace("\\\\", "\\");

    // =========================================================================
    // 4. CLOCK (clock.*)
    // =========================================================================

    private static JsonObject ReadOrSeedClockState()
    {
        if (File.Exists(ClockStatePath))
        {
            try
            {
                if (JsonNode.Parse(File.ReadAllText(ClockStatePath, Encoding.UTF8)) is JsonObject obj)
                    return obj;
            }
            catch { }
        }

        return new JsonObject
        {
            ["worldCities"] = new JsonArray
            {
                new JsonObject { ["id"] = "america-los-angeles", ["cityName"] = "库比蒂诺", ["shortName"] = "库比蒂诺", ["ianaTimeZone"] = "America/Los_Angeles", ["utcOffsetMinutes"] = -480 },
                new JsonObject { ["id"] = "asia-tokyo", ["cityName"] = "东京", ["shortName"] = "东京", ["ianaTimeZone"] = "Asia/Tokyo", ["utcOffsetMinutes"] = 540 },
                new JsonObject { ["id"] = "australia-sydney", ["cityName"] = "悉尼", ["shortName"] = "悉尼", ["ianaTimeZone"] = "Australia/Sydney", ["utcOffsetMinutes"] = 660 },
                new JsonObject { ["id"] = "europe-paris", ["cityName"] = "巴黎", ["shortName"] = "巴黎", ["ianaTimeZone"] = "Europe/Paris", ["utcOffsetMinutes"] = 60 },
            },
            ["alarms"] = new JsonArray
            {
                new JsonObject
                {
                    ["id"] = "alm-default-1",
                    ["hour"] = 7,
                    ["minute"] = 30,
                    ["label"] = "起床",
                    ["repeatDays"] = new JsonArray { 1, 2, 3, 4, 5 },
                    ["enabled"] = false,
                },
            },
        };
    }

    private async Task<JsonNode?> ClockGetStateAsync(CancellationToken ct)
    {
        await _clockLock.WaitAsync(ct).ConfigureAwait(false);
        try { return ReadOrSeedClockState(); }
        finally { _clockLock.Release(); }
    }

    private async Task<JsonNode?> ClockSaveWorldCitiesAsync(JsonObject? @params, CancellationToken ct)
    {
        await _clockLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var state = ReadOrSeedClockState();
            if (@params?["worldCities"] is JsonArray cities)
                state["worldCities"] = cities.DeepClone();
            await AtomicWriteTextAsync(ClockStatePath, state.ToJsonString(WriteJsonOptions), ct).ConfigureAwait(false);
            return state.DeepClone();
        }
        finally { _clockLock.Release(); }
    }

    private async Task<JsonNode?> ClockSaveAlarmsAsync(JsonObject? @params, CancellationToken ct)
    {
        await _clockLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var state = ReadOrSeedClockState();
            if (@params?["alarms"] is JsonArray alarms)
                state["alarms"] = alarms.DeepClone();
            await AtomicWriteTextAsync(ClockStatePath, state.ToJsonString(WriteJsonOptions), ct).ConfigureAwait(false);
            return state.DeepClone();
        }
        finally { _clockLock.Release(); }
    }

    // =========================================================================
    // 5. SCHEDULE / TIMETABLE (schedule.*) — shares timetable.json with desktop widget
    // =========================================================================

    private static JsonObject CreateDefaultTimetableJson()
    {
        return new JsonObject
        {
            ["Version"] = 1,
            ["Name"] = "我的课程表",
            ["StartDate"] = DateTime.Today.AddDays(-(((int)DateTime.Today.DayOfWeek + 6) % 7)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ["TotalWeeks"] = 18,
            ["CurrentWeekOverride"] = 0,
            ["ShowWeekend"] = true,
            ["ShowRoom"] = true,
            ["ShowTeacher"] = false,
            ["Periods"] = new JsonArray
            {
                new JsonObject { ["Label"] = "1", ["Start"] = "08:00", ["End"] = "08:45" },
                new JsonObject { ["Label"] = "2", ["Start"] = "08:55", ["End"] = "09:40" },
                new JsonObject { ["Label"] = "3", ["Start"] = "10:00", ["End"] = "10:45" },
                new JsonObject { ["Label"] = "4", ["Start"] = "10:55", ["End"] = "11:40" },
                new JsonObject { ["Label"] = "5", ["Start"] = "14:00", ["End"] = "14:45" },
                new JsonObject { ["Label"] = "6", ["Start"] = "14:55", ["End"] = "15:40" },
                new JsonObject { ["Label"] = "7", ["Start"] = "16:00", ["End"] = "16:45" },
                new JsonObject { ["Label"] = "8", ["Start"] = "16:55", ["End"] = "17:40" },
                new JsonObject { ["Label"] = "9", ["Start"] = "19:00", ["End"] = "19:45" },
                new JsonObject { ["Label"] = "10", ["Start"] = "19:55", ["End"] = "20:40" },
            },
            ["Courses"] = new JsonArray(),
        };
    }

    private static JsonObject ReadOrSeedTimetable()
    {
        if (File.Exists(TimetablePath))
        {
            try
            {
                if (JsonNode.Parse(File.ReadAllText(TimetablePath, Encoding.UTF8)) is JsonObject obj)
                    return obj;
            }
            catch { }
        }
        return CreateDefaultTimetableJson();
    }

    private async Task<JsonNode?> ScheduleGetAsync(CancellationToken ct)
    {
        await _scheduleLock.WaitAsync(ct).ConfigureAwait(false);
        try { return ReadOrSeedTimetable(); }
        finally { _scheduleLock.Release(); }
    }

    private async Task<JsonNode?> ScheduleSaveAsync(JsonObject? @params, CancellationToken ct)
    {
        var model = @params?["model"] as JsonObject ?? @params;
        if (model == null) throw new ArgumentException("model is required.");

        await _scheduleLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var copy = (JsonObject)model.DeepClone();
            await AtomicWriteTextAsync(TimetablePath, copy.ToJsonString(WriteJsonOptions), ct).ConfigureAwait(false);
            return copy.DeepClone();
        }
        finally { _scheduleLock.Release(); }
    }

    // =========================================================================
    // 6. WEATHER (weather.*) — Open-Meteo Forecast + AQI + Pinned Cities
    // =========================================================================

    private static JsonObject ReadOrSeedWeatherState()
    {
        if (File.Exists(WeatherStatePath))
        {
            try
            {
                if (JsonNode.Parse(File.ReadAllText(WeatherStatePath, Encoding.UTF8)) is JsonObject obj)
                    return obj;
            }
            catch { }
        }

        var defaultCities = new JsonArray();
        var defaultName = "上海";
        var defaultLat = 31.2304;
        var defaultLon = 121.4737;
        try
        {
            if (App.Services?.GetService(typeof(DeskCanvas.Core.Interfaces.IAppSettingsProvider)) is DeskCanvas.Core.Interfaces.IAppSettingsProvider provider
                && provider.Get().EffectiveDefaultRegion is { } reg)
            {
                defaultName = reg.Name;
                defaultLat = reg.Latitude;
                defaultLon = reg.Longitude;
            }
        }
        catch { }

        defaultCities.Add(new JsonObject
        {
            ["id"] = "loc-default",
            ["name"] = defaultName,
            ["region"] = "默认位置",
            ["latitude"] = defaultLat,
            ["longitude"] = defaultLon,
            ["isDefault"] = true,
        });
        defaultCities.Add(new JsonObject
        {
            ["id"] = "loc-beijing",
            ["name"] = "北京",
            ["region"] = "中国",
            ["latitude"] = 39.9042,
            ["longitude"] = 116.4074,
            ["isDefault"] = false,
        });
        defaultCities.Add(new JsonObject
        {
            ["id"] = "loc-tokyo",
            ["name"] = "东京",
            ["region"] = "日本",
            ["latitude"] = 35.6762,
            ["longitude"] = 139.6503,
            ["isDefault"] = false,
        });

        return new JsonObject
        {
            ["useFahrenheit"] = false,
            ["cities"] = defaultCities,
        };
    }

    private async Task<JsonNode?> WeatherGetStateAsync(CancellationToken ct)
    {
        await _weatherLock.WaitAsync(ct).ConfigureAwait(false);
        try { return ReadOrSeedWeatherState(); }
        finally { _weatherLock.Release(); }
    }

    private async Task<JsonNode?> WeatherSetUnitAsync(JsonObject? @params, CancellationToken ct)
    {
        var useFahrenheit = Bool(@params, "useFahrenheit");
        await _weatherLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var state = ReadOrSeedWeatherState();
            state["useFahrenheit"] = useFahrenheit;
            await AtomicWriteTextAsync(WeatherStatePath, state.ToJsonString(WriteJsonOptions), ct).ConfigureAwait(false);
            return state.DeepClone();
        }
        finally { _weatherLock.Release(); }
    }

    private async Task<JsonNode?> WeatherAddCityAsync(JsonObject? @params, CancellationToken ct)
    {
        var name = (Str(@params, "name") ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("name is required.");
        var region = Str(@params, "region") ?? string.Empty;
        var lat = @params?["latitude"] is JsonValue lv && lv.TryGetValue<double>(out var la) ? la : 31.2304;
        var lon = @params?["longitude"] is JsonValue lov && lov.TryGetValue<double>(out var lo) ? lo : 121.4737;

        await _weatherLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var state = ReadOrSeedWeatherState();
            var cities = state["cities"] as JsonArray ?? new JsonArray();
            state["cities"] = cities;
            var exists = cities.OfType<JsonObject>().Any(c =>
                string.Equals(Str(c, "name"), name, StringComparison.OrdinalIgnoreCase));
            if (!exists)
            {
                cities.Add(new JsonObject
                {
                    ["id"] = $"loc-{Guid.NewGuid():N}"[..14],
                    ["name"] = name,
                    ["region"] = region,
                    ["latitude"] = lat,
                    ["longitude"] = lon,
                    ["isDefault"] = false,
                });
                await AtomicWriteTextAsync(WeatherStatePath, state.ToJsonString(WriteJsonOptions), ct).ConfigureAwait(false);
            }
            return state.DeepClone();
        }
        finally { _weatherLock.Release(); }
    }

    private async Task<JsonNode?> WeatherRemoveCityAsync(JsonObject? @params, CancellationToken ct)
    {
        var id = Str(@params, "id") ?? string.Empty;
        await _weatherLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var state = ReadOrSeedWeatherState();
            if (state["cities"] is JsonArray cities)
            {
                for (int i = cities.Count - 1; i >= 0; i--)
                {
                    if (cities[i] is JsonObject o && string.Equals(Str(o, "id"), id, StringComparison.Ordinal))
                    {
                        cities.RemoveAt(i);
                        break;
                    }
                }
            }
            await AtomicWriteTextAsync(WeatherStatePath, state.ToJsonString(WriteJsonOptions), ct).ConfigureAwait(false);
            return state.DeepClone();
        }
        finally { _weatherLock.Release(); }
    }

    private static async Task<JsonNode?> WeatherSearchCityAsync(JsonObject? @params, CancellationToken ct)
    {
        var query = (Str(@params, "query") ?? string.Empty).Trim();
        var results = new JsonArray();
        if (query.Length < 1) return new JsonObject { ["results"] = results };

        var url = $"https://geocoding-api.open-meteo.com/v1/search?name={Uri.EscapeDataString(query)}&count=8&language=zh&format=json";
        using var resp = await WeatherHttp.GetAsync(url, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode) return new JsonObject { ["results"] = results };
        var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.TryGetProperty("results", out var arr) && arr.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in arr.EnumerateArray())
            {
                var name = item.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                var admin1 = item.TryGetProperty("admin1", out var a1) ? a1.GetString() ?? "" : "";
                var country = item.TryGetProperty("country", out var co) ? co.GetString() ?? "" : "";
                var region = string.Join(" · ", new[] { admin1, country }.Where(s => !string.IsNullOrWhiteSpace(s)));
                var lat = item.TryGetProperty("latitude", out var la) ? la.GetDouble() : 0;
                var lon = item.TryGetProperty("longitude", out var lo) ? lo.GetDouble() : 0;
                results.Add(new JsonObject
                {
                    ["name"] = name,
                    ["region"] = region,
                    ["latitude"] = lat,
                    ["longitude"] = lon,
                });
            }
        }
        return new JsonObject { ["results"] = results };
    }

    private static async Task<JsonNode?> WeatherFetchAsync(JsonObject? @params, CancellationToken ct)
    {
        var lat = @params?["latitude"] is JsonValue lv && lv.TryGetValue<double>(out var la) ? la : 31.2304;
        var lon = @params?["longitude"] is JsonValue lov && lov.TryGetValue<double>(out var lo) ? lo : 121.4737;
        var useFahrenheit = Bool(@params, "useFahrenheit");
        var tempUnit = useFahrenheit ? "fahrenheit" : "celsius";

        var forecastUrl = string.Create(
            CultureInfo.InvariantCulture,
            $"https://api.open-meteo.com/v1/forecast?latitude={lat:F4}&longitude={lon:F4}&current=temperature_2m,relative_humidity_2m,apparent_temperature,is_day,precipitation,weather_code,surface_pressure,wind_speed_10m,wind_direction_10m&hourly=temperature_2m,weather_code,precipitation_probability,wind_speed_10m,uv_index,visibility&daily=weather_code,temperature_2m_max,temperature_2m_min,sunrise,sunset,uv_index_max,precipitation_probability_max,precipitation_sum,wind_speed_10m_max&temperature_unit={tempUnit}&wind_speed_unit=kmh&timezone=auto&forecast_days=10");

        var aqiUrl = string.Create(
            CultureInfo.InvariantCulture,
            $"https://air-quality-api.open-meteo.com/v1/air-quality?latitude={lat:F4}&longitude={lon:F4}&current=us_aqi,pm2_5,pm10&timezone=auto");

        var forecastTask = WeatherHttp.GetStringAsync(forecastUrl, ct);
        var aqiTask = FetchOptionalStringAsync(aqiUrl, ct);
        await Task.WhenAll((Task)forecastTask, aqiTask).ConfigureAwait(false);

        var forecastNode = JsonNode.Parse(forecastTask.Result) as JsonObject ?? new JsonObject();
        JsonObject? aqiNode = null;
        if (!string.IsNullOrWhiteSpace(aqiTask.Result))
        {
            try { aqiNode = JsonNode.Parse(aqiTask.Result) as JsonObject; } catch { }
        }

        return new JsonObject
        {
            ["forecast"] = forecastNode,
            ["airQuality"] = aqiNode,
        };
    }

    private static async Task<string?> FetchOptionalStringAsync(string url, CancellationToken ct)
    {
        try { return await WeatherHttp.GetStringAsync(url, ct).ConfigureAwait(false); }
        catch { return null; }
    }

    // =========================================================================
    // Shared Utilities
    // =========================================================================

    private static string? Str(JsonObject? obj, string key) =>
        obj?[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    private static bool Bool(JsonObject? obj, string key) =>
        obj?[key] is JsonValue v && v.TryGetValue<bool>(out var b) && b;

    private static int Int(JsonObject? obj, string key) =>
        obj?[key] is JsonValue v && v.TryGetValue<int>(out var i) ? i : 0;

    private static string SanitizeStem(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(name.Length);
        foreach (var ch in name) sb.Append(invalid.Contains(ch) ? '_' : ch);
        var s = sb.ToString().Trim().Trim('.');
        return string.IsNullOrEmpty(s) ? "新备忘录" : s[..Math.Min(s.Length, 48)];
    }

    private static async Task AtomicWriteTextAsync(string targetPath, string content, CancellationToken ct)
    {
        var dir = Path.GetDirectoryName(targetPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var tmp = $"{targetPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            await File.WriteAllTextAsync(tmp, content, new UTF8Encoding(false), ct).ConfigureAwait(false);
            File.Move(tmp, targetPath, overwrite: true);
        }
        finally
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
        }
    }

    private static string EncryptSecret(string plain)
    {
        if (string.IsNullOrEmpty(plain)) return string.Empty;
        using var aes = Aes.Create();
        aes.Key = AesKey;
        aes.GenerateIV();
        using var enc = aes.CreateEncryptor();
        var plainBytes = Encoding.UTF8.GetBytes(plain);
        var cipher = enc.TransformFinalBlock(plainBytes, 0, plainBytes.Length);
        var combined = new byte[aes.IV.Length + cipher.Length];
        Buffer.BlockCopy(aes.IV, 0, combined, 0, aes.IV.Length);
        Buffer.BlockCopy(cipher, 0, combined, aes.IV.Length, cipher.Length);
        return EncryptedPrefix + Convert.ToBase64String(combined);
    }

    private static string DecryptSecret(string stored)
    {
        if (string.IsNullOrEmpty(stored)) return string.Empty;
        if (!stored.StartsWith(EncryptedPrefix, StringComparison.Ordinal)) return stored;
        var combined = Convert.FromBase64String(stored[EncryptedPrefix.Length..]);
        using var aes = Aes.Create();
        aes.Key = AesKey;
        var iv = new byte[16];
        Buffer.BlockCopy(combined, 0, iv, 0, 16);
        aes.IV = iv;
        using var dec = aes.CreateDecryptor();
        var plain = dec.TransformFinalBlock(combined, 16, combined.Length - 16);
        return Encoding.UTF8.GetString(plain);
    }
}
