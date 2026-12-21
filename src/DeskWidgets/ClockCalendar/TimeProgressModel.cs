namespace DeskWidgets.Models;

public enum TimeProgressMode
{
    Year = 0,
    Month = 1,
    Week = 2,
    Day = 3,
    Life = 4,
}

public enum DayGranularity
{
    Minutes10 = 0, // 144 dots (12x12)
    Minutes15 = 1, // 96 dots
    Minutes30 = 2, // 48 dots
    Hour1 = 3,     // 24 dots
    Minutes5 = 4,  // 288 dots (24x12)
}

public enum DotShape
{
    Circle = 0,
    Square = 1,
    RoundedSquare = 2,
    Squircle = 3,
}

public enum TimeProgressColorTheme
{
    Default = 0,
    Ocean = 1,
    Sunset = 2,
    Lavender = 3,
    Mint = 4,
    Rose = 5,
    Custom = 6,
}

public sealed record TimeProgressModel(
    TimeProgressMode Mode = TimeProgressMode.Year,
    DayGranularity DayGranularity = DayGranularity.Minutes10,
    DotShape DotShape = DotShape.Circle,
    bool ShowHeader = true,
    bool ShowPercentage = true,
    bool ShowCount = true,
    string? CustomTitle = null,
    int LifeExpectancyYears = 80,
    string? BirthDate = null,
    TimeProgressColorTheme ColorTheme = TimeProgressColorTheme.Default,
    string? PassedColorHex = "#30D158",
    string? CurrentColorHex = "#FF375F",
    bool UseCustomRemainingColor = false,
    string? RemainingColorHex = "#48484A",
    bool ApplyColorInGlass = false,
    bool FollowAccentColor = false,
    int RemainingOpacityPercent = 100)
{
    public TimeProgressModel() : this(TimeProgressMode.Year) { }
}
