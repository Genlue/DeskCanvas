using System.Net.Http;
using System.Text.Json;
using DeskCanvas.Core.Services;

namespace DeskWidgets.Services;

internal sealed record HitokotoQuote(
    string Text,
    string From,
    string FromWho,
    string TypeCode)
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
        new("凡是过去，皆为序章。", "暴风雨", "莎士比亚", "d"),
        new("生活明朗，万物可爱，人间值得，未来可期。", "网络", "", "f"),
        new("世界上只有一种真正的英雄主义，那就是在认清生活的真相后依然热爱生活。", "米开朗琪罗传", "罗曼·罗兰", "d"),
        new("星光不问赶路人，时光不负有心人。", "大冰的小屋", "", "f"),
        new("须知少日拏云志，曾许人间第一流。", "题画", "吴庆坻", "i"),
        new("行到水穷处，坐看云起时。", "终南别业", "王维", "i"),
        new("保持热爱，奔赴山海。", "原创", "", "e"),
        new("我们都在阴沟里，但仍有人仰望星空。", "温夫人的扇子", "王尔德", "k"),
        new("慢慢来，谁还没有一个努力的过程。", "原创", "", "e"),
        new("山高路远，看世界，也找自己。", "旅行笔记", "", "d"),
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

    public static HitokotoQuote GetFallbackQuote(string? category = null)
    {
        if (!string.IsNullOrWhiteSpace(category) && !string.Equals(category, "all", StringComparison.OrdinalIgnoreCase))
        {
            var matched = OfflineQuotes.Where(q => string.Equals(q.TypeCode, category, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (matched.Length > 0)
                return matched[Random.Shared.Next(matched.Length)];
        }
        return OfflineQuotes[Random.Shared.Next(OfflineQuotes.Length)];
    }

    public static async Task<HitokotoQuote> FetchAsync(string? category, CancellationToken ct)
    {
        var query = string.IsNullOrWhiteSpace(category) || string.Equals(category, "all", StringComparison.OrdinalIgnoreCase)
            ? "?encode=json"
            : $"?encode=json&c={Uri.EscapeDataString(category.Trim().ToLowerInvariant())}";

        foreach (var endpoint in new[] { PrimaryEndpoint, InternationalEndpoint })
        {
            try
            {
                using var resp = await SharedHttp.Value.GetAsync(endpoint + query, ct).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode) continue;

                var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;
                var text = root.TryGetProperty("hitokoto", out var h) ? h.GetString() : null;
                if (string.IsNullOrWhiteSpace(text)) continue;

                var from = root.TryGetProperty("from", out var f) ? f.GetString() ?? string.Empty : string.Empty;
                var fromWho = root.TryGetProperty("from_who", out var fw) ? fw.GetString() ?? string.Empty : string.Empty;
                var type = root.TryGetProperty("type", out var t) ? t.GetString() ?? "a" : "a";

                return new HitokotoQuote(text.Trim(), from.Trim(), fromWho.Trim(), type.Trim());
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch { }
        }

        return GetFallbackQuote(category);
    }
}
