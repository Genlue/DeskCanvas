namespace DeskWidgets.Models;

public sealed class MusicModel
{
    /// <summary>
    /// Backdrop style: "Dynamic" (extracts dominant color from album art like iOS Apple Music),
    /// "AppleRed" (signature #FA243C Apple Music card), or "Minimal" (clean dark/light card).
    /// </summary>
    public string ThemeStyle { get; set; } = "Dynamic";

    /// <summary>Show playback progress bar on Medium and Large sizes.</summary>
    public bool ShowProgressBar { get; set; } = true;

    /// <summary>Show active media player source badge (default off to match clean iOS Apple Music widget).</summary>
    public bool ShowPlayerBadge { get; set; } = false;

    /// <summary>Use full-bleed album cover on Small (2×2) like native iOS Apple Music widget.</summary>
    public bool FullBleedSmallArt { get; set; } = true;

    /// <summary>Draw a soft album-art colored ambient halo inside the card while a track is active.</summary>
    public bool AmbientGlow { get; set; } = true;

    /// <summary>When true, media sessions are selected by <see cref="PlayerRules"/>; when false, rules are ignored.</summary>
    public bool AutoDetect { get; set; } = true;

    /// <summary>Player matching rules (JSON array of {Name, MatchPattern, IsEnabled, Priority, ExePath}).</summary>
    public List<Music.Models.PlayerRule> PlayerRules { get; set; } = Music.Services.PresetPlayers.CreateDefaultRules();

    /// <summary>Optional local image path used as the default cover art when idle or when a track has no thumbnail.</summary>
    public string DefaultCoverPath { get; set; } = string.Empty;

    /// <summary>Custom primary line text shown when no media is playing.</summary>
    public string DefaultTitle { get; set; } = "Apple Music";

    /// <summary>Custom secondary line text shown when no media is playing.</summary>
    public string DefaultSubtitle { get; set; } = "轻点播放音乐";
}
