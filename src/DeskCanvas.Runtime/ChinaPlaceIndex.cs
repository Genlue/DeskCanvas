using System.Reflection;
using System.Text.Json;

namespace DeskCanvas.Runtime;

/// <summary>One Chinese prefecture-level city or county-level district from the offline place index.</summary>
public sealed record ChinaPlace(
    string Name,
    string ShortName,
    string Pinyin,
    string Province,
    string City,
    string Adcode,
    int Level,
    double Longitude,
    double Latitude)
{
    public bool IsDistrict => Level >= 2;

    /// <summary>"四川省 · 成都市" for districts, "四川省 · 中国" for prefecture-level cities.</summary>
    public string RegionLabel
    {
        get
        {
            if (IsDistrict)
            {
                if (string.IsNullOrEmpty(Province) || string.Equals(Province, City, StringComparison.Ordinal))
                    return string.IsNullOrEmpty(Province) ? City : Province; // 直辖市: 北京市
                return $"{Province} · {City}";
            }
            return string.IsNullOrEmpty(Province) ? "中国" : $"{Province} · 中国";
        }
    }

    /// <summary>"郫都区 · 四川省 · 成都市" style single-line label.</summary>
    public string DisplayLabel => $"{Name} · {RegionLabel}";
}

/// <summary>
/// Offline China city / district lookup backed by an embedded JSON index generated from
/// AreaCity-JsSpider-StatsGov (MIT). Lets Open-Meteo based weather search resolve county-level
/// districts such as 郫都区 that Open-Meteo's GeoNames geocoder does not contain.
/// </summary>
public static class ChinaPlaceIndex
{
    private const string ResourceName = "DeskCanvas.Runtime.Resources.china-places.json";

    private static readonly Lazy<IReadOnlyList<ChinaPlace>> Places =
        new(Load, LazyThreadSafetyMode.ExecutionAndPublication);

    public static IReadOnlyList<ChinaPlace> All => Places.Value;

    /// <summary>
    /// Search by Chinese name ("郫都区", "郫都", "成都"), pinyin ("pidu", "chengdu") or a
    /// suffix path ("成都郫都区"). Results are ranked by match quality, then adcode.
    /// </summary>
    public static IReadOnlyList<ChinaPlace> Search(string? query, int limit = 8)
    {
        if (string.IsNullOrWhiteSpace(query) || limit <= 0 || Places.Value.Count == 0)
            return Array.Empty<ChinaPlace>();

        var q = Normalize(query);
        if (q.Length == 0)
            return Array.Empty<ChinaPlace>();

        var scored = new List<(ChinaPlace Place, int Score)>();
        foreach (var place in Places.Value)
        {
            var score = Score(place, q);
            if (score < int.MaxValue)
                scored.Add((place, score));
        }

        if (scored.Count == 0)
            return Array.Empty<ChinaPlace>();

        return scored
            .OrderBy(x => x.Score)
            .ThenBy(x => x.Place.Adcode.Length == 0 ? "999999" : x.Place.Adcode, StringComparer.Ordinal)
            .ThenBy(x => x.Place.Name, StringComparer.Ordinal)
            .Take(limit)
            .Select(x => x.Place)
            .ToArray();
    }

    /// <summary>Best local match, or null when the query is not a Chinese place.</summary>
    public static ChinaPlace? FindBest(string? query)
    {
        var hits = Search(query, 1);
        return hits.Count > 0 ? hits[0] : null;
    }

    private static int Score(ChinaPlace place, string q)
    {
        if (string.Equals(place.Name, q, StringComparison.Ordinal))
            return 0; // 郫都区
        if (string.Equals(place.ShortName, q, StringComparison.Ordinal))
            return 1; // 郫都
        if (place.Name.StartsWith(q, StringComparison.Ordinal))
            return 10;
        if (place.ShortName.StartsWith(q, StringComparison.Ordinal))
            return 11;
        if (q.Length > place.ShortName.Length && q.EndsWith(place.ShortName, StringComparison.Ordinal))
            return 14; // 成都郫都
        if (q.Length > place.Name.Length && q.EndsWith(place.Name, StringComparison.Ordinal))
            return 15; // 成都郫都区
        if (string.Equals(place.Pinyin, q, StringComparison.Ordinal))
            return 20; // pidu
        if (place.Pinyin.StartsWith(q, StringComparison.Ordinal))
            return 21; // pidu / chengd
        if (q.Length >= 2 && place.Pinyin.Length >= 2 && q.StartsWith(place.Pinyin, StringComparison.Ordinal))
            return 22; // piduqu
        if (place.Name.Contains(q, StringComparison.Ordinal))
            return 30;
        if (place.ShortName.Contains(q, StringComparison.Ordinal))
            return 31;
        return int.MaxValue;
    }

    private static string Normalize(string value)
    {
        var chars = new char[value.Length];
        var count = 0;
        foreach (var ch in value.Trim())
        {
            if (char.IsWhiteSpace(ch))
                continue;
            chars[count++] = char.ToLowerInvariant(ch);
        }
        return count == 0 ? string.Empty : new string(chars, 0, count);
    }

    private static IReadOnlyList<ChinaPlace> Load()
    {
        try
        {
            var assembly = typeof(ChinaPlaceIndex).Assembly;
            using var stream = assembly.GetManifestResourceStream(ResourceName);
            if (stream is null)
                return Array.Empty<ChinaPlace>();

            using var document = JsonDocument.Parse(stream);
            if (!document.RootElement.TryGetProperty("places", out var array) || array.ValueKind != JsonValueKind.Array)
                return Array.Empty<ChinaPlace>();

            var list = new List<ChinaPlace>(array.GetArrayLength());
            foreach (var item in array.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Array || item.GetArrayLength() < 9)
                    continue;
                var name = item[0].GetString();
                if (string.IsNullOrWhiteSpace(name))
                    continue;
                list.Add(new ChinaPlace(
                    Name: name,
                    ShortName: item[1].GetString() ?? name,
                    Pinyin: item[2].GetString() ?? string.Empty,
                    Province: item[3].GetString() ?? string.Empty,
                    City: item[4].GetString() ?? string.Empty,
                    Adcode: item[5].GetString() ?? string.Empty,
                    Level: item[6].GetInt32(),
                    Longitude: item[7].GetDouble(),
                    Latitude: item[8].GetDouble()));
            }
            return list;
        }
        catch
        {
            return Array.Empty<ChinaPlace>();
        }
    }
}
