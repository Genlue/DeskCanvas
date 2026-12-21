namespace DeskWidgets.Models;

public sealed class TranslatorModel
{
    public string SourceLanguage { get; set; } = "auto";
    public string TargetLanguage { get; set; } = "zh";
    public string Engine { get; set; } = "Youdao";
    public bool AutoTranslate { get; set; } = true;
    public string BaiduAppId { get; set; } = string.Empty;
    public string BaiduSecretKey { get; set; } = string.Empty;
    public string CustomUrl { get; set; } = "http://127.0.0.1:1188/translate";
}
