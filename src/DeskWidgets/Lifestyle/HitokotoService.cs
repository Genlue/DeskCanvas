using System.Net.Http;
using System.Text;
using System.Text.Json;
using DeskCanvas.Core.Services;
using DeskWidgets.Models;

namespace DeskWidgets.Services;

internal sealed record HitokotoQuote(
    string Text,
    string From,
    string FromWho,
    string TypeCode,
    string Uuid = "",
    int Likes = 0)
{
    public string FormattedSource
    {
        get
        {
            var hasFrom = !string.IsNullOrWhiteSpace(From);
            var hasWho = !string.IsNullOrWhiteSpace(FromWho);
            if (hasWho && hasFrom)
                return $"{FromWho} ·《{From}》";
            if (hasFrom)
                return $"《{From}》";
            if (hasWho)
                return FromWho;
            return string.Empty;
        }
    }
}

internal static class HitokotoService
{
    private const string PrimaryEndpoint = "https://v1.hitokoto.cn/";
    private const string InternationalEndpoint = "https://international.v1.hitokoto.cn/";

    private static readonly Lazy<HttpClient> SharedHttp = new(() =>
    {
        var client = ProxySettings.CreateHttpClient((string?)null, TimeSpan.FromSeconds(6));
        client.DefaultRequestHeaders.UserAgent.ParseAdd("DeskCanvas-Hitokoto/1.0");
        return client;
    });

    private static readonly HitokotoQuote[] OfflineQuotes =
    [
        new("凡是过去，皆为序章。", "暴风雨", "莎士比亚", "d", "offline-0", 36),
        new("生活明朗，万物可爱，人间值得，未来可期。", "网络", "", "f", "offline-1", 58),
        new("世界上只有一种真正的英雄主义，那就是在认清生活的真相后依然热爱生活。", "米开朗琪罗传", "罗曼·罗兰", "d", "offline-2", 128),
        new("星光不问赶路人，时光不负有心人。", "大冰的小屋", "", "f", "offline-3", 74),
        new("须知少日拏云志，曾许人间第一流。", "题画", "吴庆坻", "i", "offline-4", 45),
        new("行到水穷处，坐看云起时。", "终南别业", "王维", "i", "offline-5", 92),
        new("保持热爱，奔赴山海。", "原创", "", "e", "offline-6", 63),
        new("我们都在阴沟里，但仍有人仰望星空。", "温夫人的扇子", "王尔德", "k", "offline-7", 110),
        new("慢慢来，谁还没有一个努力的过程。", "原创", "", "e", "offline-8", 27),
        new("山高路远，看世界，也找自己。", "旅行笔记", "", "d", "offline-9", 41),
    ];

    public static string GetCategoryLabel(string? code) => code?.Trim().ToLowerInvariant() switch
    {
        "a" => "动画",
        "b" => "漫画",
        "c" => "游戏",
        "d" => "文学",
        "e" => "原创",
        "f" => "网络",
        "g" => "其他",
        "h" => "影视",
        "i" => "诗词",
        "j" => "网易云",
        "k" => "哲学",
        "l" => "抖机灵",
        _ => "一言",
    };

    /// <summary>Legacy single-category offline pick (kept for compatibility).</summary>
    public static HitokotoQuote GetFallbackQuote(string? category = null)
    {
        if (!string.IsNullOrWhiteSpace(category) && !string.Equals(category, "all", StringComparison.OrdinalIgnoreCase))
        {
            var matched = OfflineQuotes.Where(q => string.Equals(q.TypeCode, category.Trim(), StringComparison.OrdinalIgnoreCase)).ToArray();
            if (matched.Length > 0)
                return matched[Random.Shared.Next(matched.Length)];
        }
        return OfflineQuotes[Random.Shared.Next(OfflineQuotes.Length)];
    }

    /// <summary>Instant offline quote respecting the model's categories and length window.</summary>
    public static HitokotoQuote GetFallbackQuote(HitokotoModel? model)
    {
        if (model == null) return GetFallbackQuote((string?)null);

        var categories = NormalizeCategories(model);
        var pool = OfflineQuotes.AsEnumerable();
        if (categories.Count > 0)
        {
            var matched = OfflineQuotes.Where(q => categories.Contains(q.TypeCode, StringComparer.OrdinalIgnoreCase)).ToArray();
            if (matched.Length > 0) pool = matched;
        }

        var min = Math.Max(0, model.MinLength);
        var max = Math.Max(0, model.MaxLength);
        var filtered = pool.Where(q => IsLengthAcceptable(q.Text.Length, min, max)).ToArray();
        var list = filtered.Length > 0 ? filtered : pool.ToArray();
        if (list.Length == 0) list = OfflineQuotes;
        return list[Random.Shared.Next(list.Length)];
    }

    /// <summary>
    /// Fetches a random sentence for <paramref name="model"/>: custom endpoint first (when set),
    /// then the official primary and international mirrors; falls back to offline quotes.
    /// </summary>
    public static async Task<HitokotoQuote> FetchAsync(HitokotoModel model, CancellationToken ct)
    {
        var categories = NormalizeCategories(model);
        var query = BuildQueryString(model, categories);
        var min = Math.Max(0, model.MinLength);
        var max = Math.Max(0, model.MaxLength);

        var endpoints = new List<string>(3);
        var custom = model.CustomApiUrl?.Trim();
        if (!string.IsNullOrWhiteSpace(custom))
            endpoints.Add(AppendQuery(custom!, query));
        endpoints.Add(AppendQuery(PrimaryEndpoint, query));
        endpoints.Add(AppendQuery(InternationalEndpoint, query));

        foreach (var url in endpoints)
        {
            // A malformed / out-of-range sentence gets one retry on the same endpoint before
            // moving on; the last sentence returned by an endpoint is accepted as-is.
            for (var attempt = 0; attempt < 2; attempt++)
            {
                HitokotoQuote? quote;
                try
                {
                    using var resp = await SharedHttp.Value.GetAsync(url, ct).ConfigureAwait(false);
                    if (!resp.IsSuccessStatusCode) break;

                    var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                    quote = ParseQuote(json);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch
                {
                    break;
                }

                if (quote == null) break;
                if (attempt == 1 || IsLengthAcceptable(quote.Text.Length, min, max))
                    return quote;
            }
        }

        return GetFallbackQuote(model);
    }

    private static bool IsLengthAcceptable(int length, int min, int max) =>
        (min <= 0 || length >= min) && (max <= 0 || length <= max);

    /// <summary>Normalizes the multi-select codes; falls back to the legacy single category.</summary>
    private static List<string> NormalizeCategories(HitokotoModel model)
    {
        var result = new List<string>();
        if (model.Categories is { Count: > 0 })
        {
            foreach (var raw in model.Categories)
            {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                var code = raw.Trim().ToLowerInvariant();
                if (code == "all") continue;
                if (!result.Contains(code, StringComparer.Ordinal))
                    result.Add(code);
            }
        }

        if (result.Count == 0 && !string.IsNullOrWhiteSpace(model.Category))
        {
            var legacy = model.Category.Trim().ToLowerInvariant();
            if (legacy != "all")
                result.Add(legacy);
        }

        return result;
    }

    private static string BuildQueryString(HitokotoModel model, List<string> categories)
    {
        var sb = new StringBuilder("encode=json&charset=utf-8");
        // v1 API accepts repeated `c=` parameters for multi-category queries.
        foreach (var c in categories)
            sb.Append("&c=").Append(Uri.EscapeDataString(c));

        var min = Math.Max(0, model.MinLength);
        var max = Math.Max(0, model.MaxLength);
        if (min > 0) sb.Append("&min_length=").Append(min);
        if (max > 0) sb.Append("&max_length=").Append(max);
        return sb.ToString();
    }

    private static string AppendQuery(string baseUrl, string query)
    {
        if (string.IsNullOrWhiteSpace(query)) return baseUrl;
        var trimmed = baseUrl.Trim();
        var hashIndex = trimmed.IndexOf('#');
        if (hashIndex >= 0) trimmed = trimmed[..hashIndex];
        return trimmed.Contains('?', StringComparison.Ordinal)
            ? $"{trimmed}&{query}"
            : $"{trimmed}?{query}";
    }

    private static HitokotoQuote? ParseQuote(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object) return null;

        var text = GetString(root, "hitokoto");
        if (string.IsNullOrWhiteSpace(text)) return null;

        var from = GetString(root, "from") ?? string.Empty;
        var fromWho = GetString(root, "from_who") ?? string.Empty;
        var type = GetString(root, "type");
        if (string.IsNullOrWhiteSpace(type)) type = "a";
        var uuid = GetString(root, "uuid") ?? string.Empty;
        var likes = GetInt(root, "likes");

        return new HitokotoQuote(
            text.Trim(),
            from.Trim(),
            fromWho.Trim(),
            type.Trim(),
            uuid.Trim(),
            Math.Max(0, likes));
    }

    private static string? GetString(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out var prop)) return null;
        return prop.ValueKind switch
        {
            JsonValueKind.String => prop.GetString(),
            JsonValueKind.Number => prop.ToString(),
            _ => null,
        };
    }

    private static int GetInt(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out var prop)) return 0;
        if (prop.ValueKind == JsonValueKind.Number && prop.TryGetInt32(out var number))
            return number;
        if (prop.ValueKind == JsonValueKind.String && int.TryParse(prop.GetString(), out var parsed))
            return parsed;
        return 0;
    }
}
