using System.Text.Json;
using DeskCanvas.Core;

namespace DeskWidgets.Services;

/// <summary>
/// Lightweight persistence for locally liked Hitokoto sentences.
/// Stored as a JSON array of sentence UUIDs in <c>hitokoto-likes.json</c> under the data folder.
/// </summary>
internal static class HitokotoLikeStore
{
    private static readonly object Gate = new();
    private static readonly HashSet<string> Liked = new(StringComparer.OrdinalIgnoreCase);
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private static bool loaded;

    private static string FilePath => Path.Combine(Const.DataFolder, "hitokoto-likes.json");

    private static void EnsureLoaded()
    {
        lock (Gate)
        {
            if (loaded) return;
            loaded = true;
            try
            {
                var path = FilePath;
                if (!File.Exists(path)) return;
                var json = File.ReadAllText(path);
                var list = JsonSerializer.Deserialize<List<string>>(json);
                if (list == null) return;
                foreach (var uuid in list)
                {
                    if (!string.IsNullOrWhiteSpace(uuid))
                        Liked.Add(uuid.Trim());
                }
            }
            catch
            {
                // A corrupt / unreadable file falls back to an empty like set.
            }
        }
    }

    public static bool IsLiked(string? uuid)
    {
        if (string.IsNullOrWhiteSpace(uuid)) return false;
        EnsureLoaded();
        lock (Gate)
        {
            return Liked.Contains(uuid.Trim());
        }
    }

    /// <summary>Toggles the local like state for <paramref name="uuid"/> and persists the change.</summary>
    /// <returns>The new liked state (<c>true</c> when now liked).</returns>
    public static bool ToggleLike(string? uuid)
    {
        if (string.IsNullOrWhiteSpace(uuid)) return false;
        var key = uuid.Trim();
        EnsureLoaded();

        bool nowLiked;
        string[] snapshot;
        lock (Gate)
        {
            if (Liked.Remove(key))
            {
                nowLiked = false;
            }
            else
            {
                Liked.Add(key);
                nowLiked = true;
            }
            snapshot = Liked.ToArray();
        }

        Save(snapshot);
        return nowLiked;
    }

    private static void Save(string[] uuids)
    {
        try
        {
            var path = FilePath;
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            File.WriteAllText(path, JsonSerializer.Serialize(uuids, JsonOptions));
        }
        catch
        {
            // Persistence is best-effort; the in-memory set stays authoritative for this session.
        }
    }
}
