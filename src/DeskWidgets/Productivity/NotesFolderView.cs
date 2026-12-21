using System.Diagnostics;
using System.Globalization;
using Avalonia;
using Avalonia.Input;
using Avalonia.Media;
using DeskCanvas.Contracts;
using DeskCanvas.Core.Models;
using DeskWidgets.Helpers;
using DeskWidgets.Models;

namespace DeskWidgets.Views;

internal sealed record NoteEntry(string FilePath, string Title, string Preview, DateTime ModifiedAt);

internal static class NotesLoader
{
    public static string ResolveFolder(string? customPath)
    {
        if (!string.IsNullOrWhiteSpace(customPath) && Directory.Exists(customPath))
            return customPath;

        var docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        return Path.Combine(docs, "DeskCanvasNotes");
    }

    public static IReadOnlyList<NoteEntry> LoadNotes(string? customPath, int maxCount = 16)
    {
        var folder = ResolveFolder(customPath);
        if (!Directory.Exists(folder))
            return [];

        try
        {
            var files = Directory.EnumerateFiles(folder, "*.*", SearchOption.TopDirectoryOnly)
                .Where(f => f.EndsWith(".md", StringComparison.OrdinalIgnoreCase)
                            || f.EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
                .Select(f => new FileInfo(f))
                .OrderByDescending(fi => fi.LastWriteTime)
                .Take(maxCount)
                .ToList();

            var list = new List<NoteEntry>(files.Count);
            foreach (var fi in files)
            {
                string title = Path.GetFileNameWithoutExtension(fi.Name);
                string preview = string.Empty;
                try
                {
                    // Notes are rendered as markdown everywhere: derive the list title /
                    // preview from the parsed document so syntax (#, **, `, links…) is gone.
                    var raw = File.ReadAllText(fi.FullName);
                    var (mdTitle, mdPreview) = MarkdownRenderer.ExtractTitleAndPreview(raw);
                    if (!string.IsNullOrWhiteSpace(mdTitle)) title = mdTitle;
                    preview = mdPreview;
                }
                catch
                {
                    // Keep filename as title.
                }
                list.Add(new NoteEntry(fi.FullName, title, preview, fi.LastWriteTime));
            }
            return list;
        }
        catch
        {
            return [];
        }
    }

    public static void OpenFile(string filePath)
    {
        try
        {
            Process.Start(new ProcessStartInfo(filePath) { UseShellExecute = true });
        }
        catch
        {
            // Non-fatal.
        }
    }
}

public sealed class NotesFolderView : FixedWidgetBase<NotesModel>
{
    public override string? LinkedNativeAppId => "notes";
    private static readonly (int Columns, int Rows)[] Spans = [(2, 2), (4, 2), (4, 4), (4, 8)];
    protected override IReadOnlyList<(int Columns, int Rows)> SupportedSpans => Spans;
    private NotesModel model => Model;

    private IReadOnlyList<NoteEntry> notes = [];
    private readonly List<(Rect HitRect, string FilePath)> hitTargets = [];

    public NotesFolderView() : this(new NotesModel(), null) { }

    public NotesFolderView(NotesModel model, IWidgetSession? session = null) : base(model, session)
    {
        RegisterTimer(TimeSpan.FromSeconds(30), ReloadNotes);
        PointerPressed += OnPointerPressedHandler;
    }

    protected override void OnAttached() => ReloadNotes();

    protected override void OnModelUpdated(NotesModel previous, NotesModel current, WidgetLayout layout) => ReloadNotes();

    private void ReloadNotes()
    {
        notes = NotesLoader.LoadNotes(model.FolderPath, 16);
        InvalidateVisual();
    }

    private void OnPointerPressedHandler(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;

        var pt = e.GetPosition(this);
        foreach (var (rect, path) in hitTargets)
        {
            if (rect.Contains(pt))
            {
                NotesLoader.OpenFile(path);
                e.Handled = true;
                return;
            }
        }
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        hitTargets.Clear();

        var w = Bounds.Width;
        var h = Bounds.Height;
        if (w <= 4 || h <= 4) return;

        var mode = WidgetHelper.ResolveVisualMode(this);
        var isDark = WidgetHelper.IsDarkMode(this);
        var size = WidgetHelper.ResolveDiscreteSize(w, h);
        var radius = WidgetHelper.ResolveCardCornerRadius(this, 24.0);
        var rect = new Rect(0, 0, w, h);

        using var clip = context.PushClip(new RoundedRect(rect, radius));

        var monoFg = mode == VisualMode.Tinted
            ? WidgetHelper.ResolveTintColor(this, Colors.White)
            : WidgetHelper.ResolveMonoColor(this, Colors.White);

        // 1. Card body in FullColor (Light / Dark)
        if (mode == VisualMode.FullColor)
        {
            context.FillRectangle(new SolidColorBrush(WidgetHelper.FullColorCardBackground(isDark)), rect);
        }

        // 2. Signature Apple Notes yellow vertical gradient top header bar
        var headerH = size == DiscreteSize.Small2x2 ? 36.0 : 40.0;
        IBrush headerBrush = mode == VisualMode.FullColor
            ? new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0.5, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(0.5, 1, RelativeUnit.Relative),
                GradientStops =
                [
                    new GradientStop(isDark ? Color.Parse("#E2AC00") : Color.Parse("#FFDC30"), 0.0),
                    new GradientStop(isDark ? Color.Parse("#C48B00") : Color.Parse("#F5B800"), 1.0),
                ],
            }
            : new SolidColorBrush(WidgetHelper.WithAlpha(monoFg, 0.14));

        context.FillRectangle(headerBrush, new Rect(0, 0, w, headerH));

        // Header folder icon + title (use dark ink on bright yellow FullColor Light header)
        IBrush headerFg = mode == VisualMode.FullColor
            ? new SolidColorBrush(isDark ? Colors.White : Color.Parse("#1C1C1E"))
            : new SolidColorBrush(monoFg);
        var padX = Math.Clamp(w * 0.075, 14, 18);
        var headerX = padX + 3.0;
        var headerOffsetY = 2.5;
        DrawFolderGlyph(ctx: context, new Point(headerX, headerH * 0.5 - 6.5 + headerOffsetY), 15.0, headerFg);

        var folderName = string.IsNullOrWhiteSpace(model.FolderName) ? "备忘录" : model.FolderName;
        var headerFt = new FormattedText(
            folderName,
            CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.Bold),
            13.5,
            headerFg);
        context.DrawText(headerFt, new Point(headerX + 21, (headerH - headerFt.Height) * 0.5 + headerOffsetY));

        // 3. Signature perforated dotted line directly below header
        var dotY = headerH + 6.5;
        var dotBrush = new SolidColorBrush(mode == VisualMode.FullColor
            ? (isDark ? Color.Parse("#48484A") : Color.Parse("#D6D6DA"))
            : WidgetHelper.WithAlpha(monoFg, 0.25));
        for (var x = 8.0; x < w - 8.0; x += 5.5)
        {
            context.DrawEllipse(dotBrush, null, new Point(x, dotY), 0.95, 0.95);
        }

        // 4. Body content
        var inkBrush = new SolidColorBrush(mode == VisualMode.FullColor ? WidgetHelper.FullColorPrimaryInk(isDark) : monoFg);
        var mutedBrush = new SolidColorBrush(mode == VisualMode.FullColor
            ? WidgetHelper.FullColorSecondaryInk(isDark)
            : WidgetHelper.WithAlpha(monoFg, 0.62));
        var divPen = new Pen(new SolidColorBrush(mode == VisualMode.FullColor
            ? (isDark ? Color.Parse("#38383A") : Color.Parse("#ECECEF"))
            : WidgetHelper.WithAlpha(monoFg, 0.16)), 0.8);

        var bodyTop = dotY + 8.0;
        var bodyH = Math.Max(30, h - bodyTop - 10);

        if (notes.Count == 0)
        {
            var emptyFt = new FormattedText(
                "无备忘录",
                CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.Medium),
                12.5,
                mutedBrush);

            // Exact match to 1797752913774_d.jpg: top-left in 2×2, centered in 4×2 / 4×4 / 4×8
            var emptyPt = size == DiscreteSize.Small2x2
                ? new Point(padX, bodyTop + 6)
                : new Point((w - emptyFt.Width) * 0.5, bodyTop + (bodyH - emptyFt.Height) * 0.45);
            context.DrawText(emptyFt, emptyPt);
            return;
        }

        var maxRows = size switch
        {
            DiscreteSize.Small2x2 => 3,
            DiscreteSize.Medium4x2 => 3,
            DiscreteSize.Large4x4 => 6,
            _ => 12,
        };

        var rowH = Math.Clamp(bodyH / Math.Max(1, Math.Min(maxRows, Math.Max(3, notes.Count))), 34, 48);
        var visible = Math.Min(maxRows, Math.Min(notes.Count, Math.Max(1, (int)(bodyH / rowH))));

        for (var i = 0; i < visible; i++)
        {
            var note = notes[i];
            var rTop = bodyTop + i * rowH;

            var tFt = new FormattedText(
                note.Title,
                CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.SemiBold),
                13.0,
                inkBrush)
            {
                MaxTextWidth = Math.Max(40, w - padX * 2),
                MaxTextHeight = 20.0,
                Trimming = TextTrimming.CharacterEllipsis,
            };
            context.DrawText(tFt, new Point(padX, rTop + 4));

            var subText = string.IsNullOrWhiteSpace(note.Preview)
                ? note.ModifiedAt.ToString("MM/dd HH:mm", CultureInfo.InvariantCulture)
                : $"{note.ModifiedAt:MM/dd}  {note.Preview}";
            var sFt = new FormattedText(
                subText,
                CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.Regular),
                11.5,
                mutedBrush)
            {
                MaxTextWidth = Math.Max(40, w - padX * 2),
                MaxTextHeight = 18.0,
                Trimming = TextTrimming.CharacterEllipsis,
            };
            context.DrawText(sFt, new Point(padX, rTop + 21));

            hitTargets.Add((new Rect(padX, rTop, w - padX * 2, rowH), note.FilePath));

            if (i < visible - 1)
            {
                context.DrawLine(divPen, new Point(padX, rTop + rowH), new Point(w - padX, rTop + rowH));
            }
        }
    }

    internal static void DrawFolderGlyph(DrawingContext ctx, Point origin, double size, IBrush brush)
    {
        var pen = new Pen(brush, 1.45, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
        var w = size;
        var h = size * 0.80;
        var g = new StreamGeometry();
        using (var gc = g.Open())
        {
            gc.BeginFigure(new Point(origin.X, origin.Y + h * 0.22), false);
            gc.LineTo(new Point(origin.X, origin.Y + h));
            gc.LineTo(new Point(origin.X + w, origin.Y + h));
            gc.LineTo(new Point(origin.X + w, origin.Y + h * 0.25));
            gc.LineTo(new Point(origin.X + w * 0.48, origin.Y + h * 0.25));
            gc.LineTo(new Point(origin.X + w * 0.36, origin.Y + h * 0.08));
            gc.LineTo(new Point(origin.X, origin.Y + h * 0.08));
            gc.EndFigure(true);
        }
        ctx.DrawGeometry(null, pen, g);
    }

}
