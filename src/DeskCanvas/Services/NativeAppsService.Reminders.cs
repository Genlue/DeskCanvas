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

}
