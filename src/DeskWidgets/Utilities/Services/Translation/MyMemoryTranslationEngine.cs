using System;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Tools.Services.Translation;

public class MyMemoryTranslationEngine : ITranslationEngine
{
    public string Name => "MyMemory";

    private static readonly HttpClient httpClient = new()
    {
        Timeout = TimeSpan.FromSeconds(8)
    };

    public async Task<string> TranslateAsync(string text, string sourceLang, string targetLang, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;

        var (s, t) = ResolveLangPair(sourceLang, targetLang, text);
        if (string.Equals(s, t, StringComparison.OrdinalIgnoreCase)) return text;
        string langPair = $"{s}|{t}";

        string url = $"https://api.mymemory.translated.net/get?q={Uri.EscapeDataString(text)}&langpair={langPair}";

        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Add("User-Agent", "DeskCanvas/2.0");

        using var response = await httpClient.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();

        var json = await response.Content.ReadAsStringSafeAsync(cancellationToken);
        using var doc = JsonDocument.Parse(json);

        if (doc.RootElement.TryGetProperty("responseData", out var respData) &&
            respData.TryGetProperty("translatedText", out var transText))
        {
            var result = transText.GetString();
            if (!string.IsNullOrEmpty(result)
                && !result.Contains("PLEASE SELECT TWO DISTINCT LANGUAGES", StringComparison.OrdinalIgnoreCase))
            {
                return result;
            }
        }

        bool isZh = System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.Equals("zh", StringComparison.OrdinalIgnoreCase);
        throw new InvalidOperationException(isZh ? "MyMemory 未返回有效翻译结果" : "MyMemory did not return a valid translation result");
    }

    private static (string Source, string Target) ResolveLangPair(string sourceLang, string targetLang, string text)
    {
        string s = NormalizeLang(sourceLang, isSource: true);
        string t = NormalizeLang(targetLang, isSource: false);

        if (s == "autodetect")
        {
            bool hasJapanese = System.Text.RegularExpressions.Regex.IsMatch(text, @"[\u3040-\u30ff]");
            bool hasKorean = System.Text.RegularExpressions.Regex.IsMatch(text, @"[\uac00-\ud7af]");
            bool hasRussian = System.Text.RegularExpressions.Regex.IsMatch(text, @"[\u0400-\u04ff]");
            bool hasArabic = System.Text.RegularExpressions.Regex.IsMatch(text, @"[\u0600-\u06ff]");
            bool hasThai = System.Text.RegularExpressions.Regex.IsMatch(text, @"[\u0e00-\u0e7f]");
            bool hasChinese = System.Text.RegularExpressions.Regex.IsMatch(text, @"[\u4e00-\u9fa5]");

            s = hasJapanese ? "ja"
                : hasKorean ? "ko"
                : hasRussian ? "ru"
                : hasArabic ? "ar"
                : hasThai ? "th"
                : hasChinese ? "zh-CN"
                : "en";

            if (string.Equals(s, t, StringComparison.OrdinalIgnoreCase))
            {
                t = s == "zh-CN" ? "en" : "zh-CN";
            }
        }

        return (s, t);
    }

    private static string NormalizeLang(string lang, bool isSource) => lang.ToLowerInvariant() switch
    {
        "auto" => isSource ? "autodetect" : "zh-CN",
        "zh" or "zh-cn" or "zh-hans" or "zh-chs" => "zh-CN",
        "zh-tw" or "zh-hk" or "zh-hant" or "zh-cht" => "zh-TW",
        "en" => "en",
        "ja" => "ja",
        "ko" => "ko",
        "fr" => "fr",
        "de" => "de",
        "es" => "es",
        "pt" => "pt",
        "it" => "it",
        "ru" => "ru",
        "ar" => "ar",
        "nl" => "nl",
        "pl" => "pl",
        "vi" => "vi",
        "th" => "th",
        "id" => "id",
        "tr" => "tr",
        _ => lang
    };
}
