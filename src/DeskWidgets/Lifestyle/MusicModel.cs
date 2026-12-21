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
}
