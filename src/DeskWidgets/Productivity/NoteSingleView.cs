using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using DeskCanvas.Core.Interfaces;
using DeskCanvas.Core.Models;
using DeskWidgets.Helpers;
using DeskWidgets.Models;

namespace DeskWidgets.Views;

public sealed class NoteSingleView : UserControl, IFixedSizeWidget, IWidgetSelfRefreshing, IWidgetSurfaceHints, IDisposable
{
    private static readonly (int Columns, int Rows)[] SupportedSpans = [(2, 2)];

    public IReadOnlyList<(int Columns, int Rows)> AllowedBaseSpans => SupportedSpans;
    public IReadOnlyList<(int Columns, int Rows)> PresetSpans => SupportedSpans;
    public bool IsAllowedSpan(int columns, int rows) => WidgetHelper.IsAllowedSpan(columns, rows, SupportedSpans);
    public (int Columns, int Rows) SnapSpan(int columns, int rows) => WidgetHelper.SnapSpan(columns, rows, SupportedSpans);

    public string? ColorfulBackgroundResourceKey => null;
    public bool AllowsCardOverflow => false;
    public bool UsesGlassFrameInColorful => false;

    private readonly NotesModel model;
    private NoteEntry? pinnedNote;
    private readonly DispatcherTimer pollTimer;
    private bool disposed;

    public NoteSingleView() : this(new NotesModel()) { }

    public NoteSingleView(NotesModel model)
    {
        this.model = model ?? new NotesModel();
        pollTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        pollTimer.Tick += (_, _) => ReloadPinned();

        Classes.Add("Flush");
        Margin = new Thickness(0);
        AttachedToVisualTree += (_, _) =>
        {
            ReloadPinned();
            pollTimer.Start();
        };
        DetachedFromVisualTree += (_, _) => pollTimer.Stop();
        PointerPressed += OnPointerPressedHandler;
        ActualThemeVariantChanged += (_, _) => InvalidateVisual();
        ResourcesChanged += (_, _) => InvalidateVisual();
    }

    public void Refresh(WidgetLayout layout) => ReloadPinned();

    private void ReloadPinned()
    {
        if (!string.IsNullOrWhiteSpace(model.PinnedNoteFile) && File.Exists(model.PinnedNoteFile))
        {
            var fi = new FileInfo(model.PinnedNoteFile);
            var lines = File.ReadLines(fi.FullName)
                .Select(l => l.Trim().TrimStart('#').Trim())
                .Where(l => !string.IsNullOrWhiteSpace(l))
                .Take(5)
                .ToList();
            pinnedNote = new NoteEntry(
                fi.FullName,
                lines.Count > 0 ? lines[0] : Path.GetFileNameWithoutExtension(fi.Name),
                lines.Count > 1 ? string.Join("\n", lines.Skip(1)) : string.Empty,
                fi.LastWriteTime);
        }
        else
        {
            var all = NotesLoader.LoadNotes(model.FolderPath, 1);
            pinnedNote = all.Count > 0 ? all[0] : null;
        }
        InvalidateVisual();
    }

    private void OnPointerPressedHandler(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || pinnedNote == null)
            return;

        NotesLoader.OpenFile(pinnedNote.FilePath);
        e.Handled = true;
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var w = Bounds.Width;
        var h = Bounds.Height;
        if (w <= 4 || h <= 4) return;

        var mode = WidgetHelper.ResolveVisualMode(this);
        var isDark = WidgetHelper.IsDarkMode(this);
        var radius = WidgetHelper.ResolveCardCornerRadius(this, 24.0);
        var rect = new Rect(0, 0, w, h);

        using var clip = context.PushClip(new RoundedRect(rect, radius));

        var monoFg = mode == VisualMode.Tinted
            ? WidgetHelper.ResolveTintColor(this, Colors.White)
            : WidgetHelper.ResolveMonoColor(this, Colors.White);

        // 1. Card surface in FullColor (Light / Dark)
        if (mode == VisualMode.FullColor)
        {
            context.FillRectangle(new SolidColorBrush(WidgetHelper.FullColorCardBackground(isDark)), rect);
        }

        // 2. Clean yellow vertical gradient top band
        var headerH = Math.Clamp(h * 0.25, 34, 46);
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

        // 3. Signature perforated dotted line
        var dotY = headerH + 6.5;
        var dotBrush = new SolidColorBrush(mode == VisualMode.FullColor
            ? (isDark ? Color.Parse("#48484A") : Color.Parse("#D6D6DA"))
            : WidgetHelper.WithAlpha(monoFg, 0.25));
        for (var x = 8.0; x < w - 8.0; x += 5.5)
        {
            context.DrawEllipse(dotBrush, null, new Point(x, dotY), 0.95, 0.95);
        }

        var padX = Math.Clamp(w * 0.085, 14, 18);
        var bodyTop = dotY + 12.0;

        if (pinnedNote == null)
        {
            var barBrush = new SolidColorBrush(mode == VisualMode.FullColor
                ? (isDark ? Color.Parse("#38383A") : Color.Parse("#E9E9EC"))
                : WidgetHelper.WithAlpha(monoFg, 0.16));
            var barW = Math.Max(40, w - padX * 2);
            context.DrawRectangle(barBrush, null, new RoundedRect(new Rect(padX, bodyTop, barW, 10), 4));
            context.DrawRectangle(barBrush, null, new RoundedRect(new Rect(padX, bodyTop + 18, barW, 10), 4));
            context.DrawRectangle(barBrush, null, new RoundedRect(new Rect(padX, h - padX - 10, barW * 0.42, 10), 4));
            return;
        }

        var inkBrush = new SolidColorBrush(mode == VisualMode.FullColor ? WidgetHelper.FullColorPrimaryInk(isDark) : monoFg);
        var mutedBrush = new SolidColorBrush(mode == VisualMode.FullColor
            ? WidgetHelper.FullColorSecondaryInk(isDark)
            : WidgetHelper.WithAlpha(monoFg, 0.70));

        var titleFt = new FormattedText(
            pinnedNote.Title,
            CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.Bold),
            14.0,
            inkBrush)
        {
            MaxTextWidth = Math.Max(40, w - padX * 2),
            MaxTextHeight = 38.0,
            Trimming = TextTrimming.CharacterEllipsis,
        };
        context.DrawText(titleFt, new Point(padX, bodyTop));

        if (!string.IsNullOrWhiteSpace(pinnedNote.Preview))
        {
            var bodyFt = new FormattedText(
                pinnedNote.Preview,
                CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.Regular),
                12.0,
                mutedBrush)
            {
                MaxTextWidth = Math.Max(40, w - padX * 2),
                MaxTextHeight = Math.Max(20, h - (bodyTop + titleFt.Height + 6) - padX),
                Trimming = TextTrimming.CharacterEllipsis,
            };
            context.DrawText(bodyFt, new Point(padX, bodyTop + titleFt.Height + 6));
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        pollTimer.Stop();
    }
}
