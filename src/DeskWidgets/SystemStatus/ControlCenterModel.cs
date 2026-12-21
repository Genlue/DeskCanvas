namespace DeskWidgets.Models;

public enum ControlItemType
{
    Brightness = 0,
    Volume = 1,
    AudioOutput = 2,
    Microphone = 3,
    WiFi = 4,
    Bluetooth = 5,
    DarkMode = 6,
    DesktopIcons = 7,
}

public enum SliderOrientation
{
    Horizontal = 0,
    Vertical = 1,
}

public enum ControlTileShape
{
    /// <summary>Circular button (1×1) or full-pill capsule (2×1 / 1×2 / 4×1).</summary>
    Capsule = 0,
    /// <summary>Apple continuous-curvature squircle (elegant rounded rectangle).</summary>
    Squircle = 1,
}

public sealed class ControlTilePlacement
{
    public ControlItemType Type { get; set; }
    public int Column { get; set; }
    public int Row { get; set; }
    public int ColumnSpan { get; set; } = 1;
    public int RowSpan { get; set; } = 1;
    public ControlTileShape Shape { get; set; } = ControlTileShape.Capsule;

    public ControlTilePlacement Clone() => new()
    {
        Type = Type,
        Column = Column,
        Row = Row,
        ColumnSpan = ColumnSpan,
        RowSpan = RowSpan,
        Shape = Shape,
    };
}

public sealed class ControlCenterModel
{
    public int WheelStep { get; set; } = 2;

    /// <summary>Whether to render text labels under compact toggle tiles (off by default for clean macOS look).</summary>
    public bool ShowLabels { get; set; } = false;

    /// <summary>Whether to render percentage text on brightness/volume sliders (off by default).</summary>
    public bool ShowSliderPercent { get; set; } = false;

    /// <summary>Icon scale percentage (70..140, default 100).</summary>
    public int IconScalePercent { get; set; } = 100;

    // Legacy compatibility fields (still deserialized cleanly if present in older layout.json)
    public SliderOrientation MediumSliderOrientation { get; set; } = SliderOrientation.Horizontal;
    public bool ShowSlidersInSmall { get; set; } = true;

    /// <summary>Customizable 2x2 grid canvas layout.</summary>
    public List<ControlTilePlacement> Layout2x2 { get; set; } = CreateDefault2x2();

    /// <summary>Customizable 4x2 grid canvas layout.</summary>
    public List<ControlTilePlacement> Layout4x2 { get; set; } = CreateDefault4x2();

    /// <summary>Customizable 4x4 grid canvas layout.</summary>
    public List<ControlTilePlacement> Layout4x4 { get; set; } = CreateDefault4x4();

    public List<ControlTilePlacement> GetLayoutForGrid(int gridCols, int gridRows)
    {
        if (gridCols == 2 && gridRows == 2)
            return NormalizeLayout(Layout2x2 is { Count: > 0 } ? Layout2x2 : CreateDefault2x2(), 2, 2);
        if (gridCols == 4 && gridRows == 2)
            return NormalizeLayout(Layout4x2 is { Count: > 0 } ? Layout4x2 : CreateDefault4x2(), 4, 2);
        return NormalizeLayout(Layout4x4 is { Count: > 0 } ? Layout4x4 : CreateDefault4x4(), 4, 4);
    }

    public static List<ControlTilePlacement> CreateDefault2x2() =>
    [
        new() { Type = ControlItemType.WiFi, Column = 0, Row = 0, ColumnSpan = 1, RowSpan = 1 },
        new() { Type = ControlItemType.Bluetooth, Column = 1, Row = 0, ColumnSpan = 1, RowSpan = 1 },
        new() { Type = ControlItemType.DarkMode, Column = 0, Row = 1, ColumnSpan = 1, RowSpan = 1 },
        new() { Type = ControlItemType.Volume, Column = 1, Row = 1, ColumnSpan = 1, RowSpan = 1 },
    ];

    public static List<ControlTilePlacement> CreateDefault4x2() =>
    [
        new() { Type = ControlItemType.WiFi, Column = 0, Row = 0, ColumnSpan = 1, RowSpan = 1 },
        new() { Type = ControlItemType.Bluetooth, Column = 1, Row = 0, ColumnSpan = 1, RowSpan = 1 },
        new() { Type = ControlItemType.DarkMode, Column = 0, Row = 1, ColumnSpan = 1, RowSpan = 1 },
        new() { Type = ControlItemType.DesktopIcons, Column = 1, Row = 1, ColumnSpan = 1, RowSpan = 1 },
        new() { Type = ControlItemType.Brightness, Column = 2, Row = 0, ColumnSpan = 2, RowSpan = 1 },
        new() { Type = ControlItemType.Volume, Column = 2, Row = 1, ColumnSpan = 2, RowSpan = 1 },
    ];

    public static List<ControlTilePlacement> CreateDefault4x4() =>
    [
        new() { Type = ControlItemType.WiFi, Column = 0, Row = 0, ColumnSpan = 2, RowSpan = 1 },
        new() { Type = ControlItemType.Bluetooth, Column = 0, Row = 1, ColumnSpan = 2, RowSpan = 1 },
        new() { Type = ControlItemType.DarkMode, Column = 2, Row = 0, ColumnSpan = 1, RowSpan = 1 },
        new() { Type = ControlItemType.DesktopIcons, Column = 3, Row = 0, ColumnSpan = 1, RowSpan = 1 },
        new() { Type = ControlItemType.Microphone, Column = 2, Row = 1, ColumnSpan = 2, RowSpan = 1 },
        new() { Type = ControlItemType.Brightness, Column = 0, Row = 2, ColumnSpan = 4, RowSpan = 1 },
        new() { Type = ControlItemType.Volume, Column = 0, Row = 3, ColumnSpan = 2, RowSpan = 1 },
        new() { Type = ControlItemType.AudioOutput, Column = 2, Row = 3, ColumnSpan = 2, RowSpan = 1 },
    ];

    public static List<ControlTilePlacement> NormalizeLayout(
        IEnumerable<ControlTilePlacement>? input,
        int gridCols,
        int gridRows)
    {
        var result = new List<ControlTilePlacement>();
        var occupied = new bool[gridCols, gridRows];
        var seenTypes = new HashSet<ControlItemType>();

        if (input != null)
        {
            foreach (var raw in input)
            {
                if (raw == null || !Enum.IsDefined(typeof(ControlItemType), raw.Type))
                    continue;
                if (!seenTypes.Add(raw.Type))
                    continue;

                var cs = Math.Clamp(raw.ColumnSpan, 1, gridCols);
                var rs = Math.Clamp(raw.RowSpan, 1, Math.Min(2, gridRows));
                var col = Math.Clamp(raw.Column, 0, Math.Max(0, gridCols - cs));
                var row = Math.Clamp(raw.Row, 0, Math.Max(0, gridRows - rs));

                if (!CanFit(occupied, gridCols, gridRows, col, row, cs, rs))
                {
                    if (!TryFindFirstFreeSlot(occupied, gridCols, gridRows, cs, rs, out col, out row))
                    {
                        cs = 1;
                        rs = 1;
                        if (!TryFindFirstFreeSlot(occupied, gridCols, gridRows, 1, 1, out col, out row))
                            continue;
                    }
                }

                MarkOccupied(occupied, col, row, cs, rs);
                result.Add(new ControlTilePlacement
                {
                    Type = raw.Type,
                    Column = col,
                    Row = row,
                    ColumnSpan = cs,
                    RowSpan = rs,
                    Shape = Enum.IsDefined(typeof(ControlTileShape), raw.Shape)
                        ? raw.Shape
                        : ControlTileShape.Capsule,
                });
            }
        }

        return result;
    }

    private static bool CanFit(bool[,] occupied, int gridCols, int gridRows, int col, int row, int cs, int rs)
    {
        if (col < 0 || row < 0 || col + cs > gridCols || row + rs > gridRows)
            return false;
        for (var c = col; c < col + cs; c++)
            for (var r = row; r < row + rs; r++)
                if (occupied[c, r]) return false;
        return true;
    }

    private static void MarkOccupied(bool[,] occupied, int col, int row, int cs, int rs)
    {
        for (var c = col; c < col + cs; c++)
            for (var r = row; r < row + rs; r++)
                occupied[c, r] = true;
    }

    private static bool TryFindFirstFreeSlot(
        bool[,] occupied, int gridCols, int gridRows, int cs, int rs, out int outCol, out int outRow)
    {
        for (var r = 0; r <= gridRows - rs; r++)
        {
            for (var c = 0; c <= gridCols - cs; c++)
            {
                if (CanFit(occupied, gridCols, gridRows, c, r, cs, rs))
                {
                    outCol = c;
                    outRow = r;
                    return true;
                }
            }
        }
        outCol = 0;
        outRow = 0;
        return false;
    }
}
