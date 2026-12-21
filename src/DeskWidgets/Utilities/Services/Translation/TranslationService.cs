using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Tools.Models;

namespace Tools.Services.Translation;

public class TranslationService
{
    private static TranslationService? instance;
    public static TranslationService Instance => instance ??= new TranslationService();

    private readonly YoudaoTranslationEngine youdao = new();
    private readonly MyMemoryTranslationEngine myMemory = new();
    private readonly BaiduTranslationEngine baidu = new();
    private readonly DeepLXTranslationEngine deepLX = new();

    public IReadOnlyList<string> AvailableEngines { get; } =
    [
        "Youdao",
        "MyMemory",
        "Baidu",
        "DeepLX"
    ];

    public void Configure(TranslatorModel model)
    {
        baidu.AppId = model.BaiduAppId;
        baidu.SecretKey = model.BaiduSecretKey;
        deepLX.CustomUrl = model.CustomUrl;
    }

    public async Task<string> TranslateAsync(string text, string sourceLang, string targetLang, string engineName, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;

        ITranslationEngine primary = engineName switch
        {
            "MyMemory" => myMemory,
            "Baidu" => baidu,
            "DeepLX" => deepLX,
            _ => youdao
        };

        try
        {
            return await primary.TranslateAsync(text, sourceLang, targetLang, ct);
        }
        catch when (!ct.IsCancellationRequested && (primary == youdao || primary == myMemory))
        {
            ITranslationEngine fallback = primary == youdao ? myMemory : youdao;
            return await fallback.TranslateAsync(text, sourceLang, targetLang, ct);
        }
    }
}
