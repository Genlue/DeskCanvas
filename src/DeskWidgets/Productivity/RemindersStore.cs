using System.Text.Json;
using System.Text.Json.Nodes;
using DeskCanvas.Core;

namespace DeskWidgets.Services;

public sealed record ReminderItem(
    string Id,
    string Title,
    bool IsCompleted,
    string? DueLabel);

internal static class RemindersStore
{
    private static readonly JsonSerializerOptions WriteOpts = new() { WriteIndented = true };

    public static string GetStorePath() => Const.RemindersFile;

    public static IReadOnlyList<ReminderItem> Load(bool includeCompleted)
    {
        var path = GetStorePath();
        if (!File.Exists(path))
            return [];

        try
        {
            var json = File.ReadAllText(path);
            var node = JsonNode.Parse(json);
            if (node == null) return [];

            JsonArray? arr = node as JsonArray;
            if (arr == null && node is JsonObject obj)
            {
                arr = obj["items"] as JsonArray
                      ?? obj["Items"] as JsonArray
                      ?? obj["reminders"] as JsonArray
                      ?? obj["Reminders"] as JsonArray;
            }

            if (arr == null) return [];

            var result = new List<ReminderItem>(arr.Count);
            for (var rawIdx = 0; rawIdx < arr.Count; rawIdx++)
            {
                if (arr[rawIdx] is not JsonObject item) continue;
                var id = item["id"]?.GetValue<string>()
                         ?? item["Id"]?.GetValue<string>()
                         ?? rawIdx.ToString();
                var title = item["title"]?.GetValue<string>()
                            ?? item["Title"]?.GetValue<string>()
                            ?? item["text"]?.GetValue<string>()
                            ?? item["Text"]?.GetValue<string>()
                            ?? "";
                var done = (item["isCompleted"]?.GetValue<bool>()
                            ?? item["IsCompleted"]?.GetValue<bool>()
                            ?? item["completed"]?.GetValue<bool>()
                            ?? item["Completed"]?.GetValue<bool>()
                            ?? item["done"]?.GetValue<bool>()
                            ?? false);
                var due = item["dueDate"]?.GetValue<string>()
                          ?? item["DueDate"]?.GetValue<string>()
                          ?? item["due"]?.GetValue<string>();

                if (string.IsNullOrWhiteSpace(title)) continue;
                if (!includeCompleted && done) continue;

                result.Add(new ReminderItem(id, title, done, due));
            }

            return result;
        }
        catch
        {
            return [];
        }
    }

    public static bool ToggleCompleted(string id)
    {
        var path = GetStorePath();
        if (!File.Exists(path)) return false;

        try
        {
            var json = File.ReadAllText(path);
            var root = JsonNode.Parse(json);
            if (root == null) return false;

            JsonArray? arr = root as JsonArray;
            if (arr == null && root is JsonObject obj)
            {
                arr = obj["items"] as JsonArray
                      ?? obj["Items"] as JsonArray
                      ?? obj["reminders"] as JsonArray
                      ?? obj["Reminders"] as JsonArray;
            }
            if (arr == null) return false;

            for (var rawIdx = 0; rawIdx < arr.Count; rawIdx++)
            {
                if (arr[rawIdx] is not JsonObject item) continue;
                var curId = item["id"]?.GetValue<string>()
                            ?? item["Id"]?.GetValue<string>()
                            ?? rawIdx.ToString();
                if (string.Equals(curId, id, StringComparison.Ordinal))
                {
                    var key = item.ContainsKey("IsCompleted") ? "IsCompleted"
                        : item.ContainsKey("isCompleted") ? "isCompleted"
                        : item.ContainsKey("Completed") ? "Completed"
                        : item.ContainsKey("completed") ? "completed"
                        : item.ContainsKey("done") ? "done"
                        : "IsCompleted";
                    var current = item[key]?.GetValue<bool>() ?? false;
                    item[key] = !current;
                    File.WriteAllText(path, root.ToJsonString(WriteOpts));
                    return true;
                }
            }
        }
        catch
        {
            // Ignore write errors.
        }
        return false;
    }
}
