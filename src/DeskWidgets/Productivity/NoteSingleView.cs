using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using DeskCanvas.Contracts;
using DeskCanvas.Core.Models;
using DeskWidgets.Helpers;
using DeskWidgets.Models;

namespace DeskWidgets.Views;

public sealed class NoteSingleView : FixedWidgetBase<NotesModel>
{
    public override string? LinkedNativeAppId => "notes";
    private static readonly (int Columns, int Rows)[] Spans = [(2, 2)];
    protected override IReadOnlyList<(int Columns, int Rows)> SupportedSpans => Spans;
    private NotesModel model => Model;

    private NoteEntry? pinnedNote;
    private string pinnedMarkdown = string.Empty;
    private int markdownRevision;

    // Markdown body hosted as a clipped, hit-test-transparent child below the yellow header.
    private readonly Border markdownHost;
    private string? markdownRenderKey;
    private bool markdownHostSyncPosted;

    public NoteSingleView() : this(new NotesModel(), null) { }

    public NoteSingleView(NotesModel model, IWidgetSession? session = null) : base(model, session)
    {
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
        markdownHost = new Border
        {
            IsHitTestVisible = false,
            ClipToBounds = true,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            IsVisible = false,
        };
        Content = markdownHost;

        RegisterTimer(TimeSpan.FromSeconds(30), ReloadPinned);
        PointerPressed += OnPointerPressedHandler;
    }

    protected override void OnAttached() => ReloadPinned();

    protected override void OnModelUpdated(NotesModel previous, NotesModel current, WidgetLayout layout) => ReloadPinned();

    private void ReloadPinned()
    {
        NoteEntry? entry = null;
        var markdown = string.Empty;

        if (!string.IsNullOrWhiteSpace(model.PinnedNoteFile) && File.Exists(model.PinnedNoteFile))
        {
            try
            {
                var fi = new FileInfo(model.PinnedNoteFile);
                markdown = File.ReadAllText(fi.FullName);
                var (title, preview) = MarkdownRenderer.ExtractTitleAndPreview(markdown);
                if (string.IsNullOrWhiteSpace(title))
                    title = Path.GetFileNameWithoutExtension(fi.Name);
                entry = new NoteEntry(fi.FullName, title, preview, fi.LastWriteTime);
            }
            catch
            {
                entry = null;
            }
        }

        if (entry == null)
        {
            var all = NotesLoader.LoadNotes(model.FolderPath, 1);
            entry = all.Count > 0 ? all[0] : null;
            if (entry != null)
            {
                try
                {
                    markdown = File.ReadAllText(entry.FilePath);
                }
                catch
                {
                    markdown = string.Empty;
                }
            }
        }

        pinnedNote = entry;
        pinnedMarkdown = markdown ?? string.Empty;
        markdownRevision++;
        markdownRenderKey = null;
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
            HideMarkdownHost();
            var barBrush = new SolidColorBrush(mode == VisualMode.FullColor
                ? (isDark ? Color.Parse("#38383A") : Color.Parse("#E9E9EC"))
                : WidgetHelper.WithAlpha(monoFg, 0.16));
            var barW = Math.Max(40, w - padX * 2);
            context.DrawRectangle(barBrush, null, new RoundedRect(new Rect(padX, bodyTop, barW, 10), 4));
            context.DrawRectangle(barBrush, null, new RoundedRect(new Rect(padX, bodyTop + 18, barW, 10), 4));
            context.DrawRectangle(barBrush, null, new RoundedRect(new Rect(padX, h - padX - 10, barW * 0.42, 10), 4));
            return;
        }

        // 4. Markdown body (default rendering path)
        if (!string.IsNullOrWhiteSpace(pinnedMarkdown))
        {
            // Render() draws the card surface; the markdown itself lives in the child host.
            // Its size/visibility/content can only be computed here (theme, scale, bounds),
            // but mutating the visual tree during a render pass throws
            // "Visual was invalidated during the render pass" and crashes the whole app.
            // Compare the target state here and hand the mutation to the dispatcher, which
            // runs after the render pass; the next layout tick applies it.
            var bottomPad = Math.Clamp(h * 0.045, 8, 12);
            var margin = new Thickness(padX, bodyTop, padX, bottomPad);
            var fontSize = Math.Clamp(w * 0.058, 10.5, 12.5);
            var key = $"{markdownRevision}|{mode}|{isDark}|{fontSize:F1}";
            if (!markdownHost.IsVisible || markdownHost.Margin != margin || markdownRenderKey != key)
                ScheduleMarkdownHostSync();
            return;
        }

        // Empty note: keep the lightweight title placeholder instead of an empty markdown panel.
        HideMarkdownHost();
        var inkBrush = new SolidColorBrush(mode == VisualMode.FullColor ? WidgetHelper.FullColorPrimaryInk(isDark) : monoFg);
        var titleFt = new FormattedText(
            pinnedNote.Title,
            System.Globalization.CultureInfo.CurrentUICulture,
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
    }

    private void HideMarkdownHost()
    {
        if (!markdownHost.IsVisible && markdownRenderKey == null) return;
        ScheduleMarkdownHostSync();
    }

    /// <summary>
    /// Queue a markdown-host sync after the current render pass. The host's margin,
    /// visibility and child content are visual-tree mutations and are illegal inside
    /// <see cref="Render"/> (Avalonia throws "Visual was invalidated during the render pass").
    /// </summary>
    private void ScheduleMarkdownHostSync()
    {
        if (markdownHostSyncPosted) return;
        markdownHostSyncPosted = true;
        Dispatcher.UIThread.Post(SyncMarkdownHost, DispatcherPriority.Normal);
    }

    private void SyncMarkdownHost()
    {
        markdownHostSyncPosted = false;
        if (IsDisposed || !IsAttached) return;

        if (pinnedNote == null || string.IsNullOrWhiteSpace(pinnedMarkdown))
        {
            if (markdownHost.IsVisible)
                markdownHost.IsVisible = false;
            markdownRenderKey = null;
            return;
        }

        var w = Bounds.Width;
        var h = Bounds.Height;
        if (w <= 4 || h <= 4) return;

        var mode = WidgetHelper.ResolveVisualMode(this);
        var isDark = WidgetHelper.IsDarkMode(this);
        var monoFg = mode == VisualMode.Tinted
            ? WidgetHelper.ResolveTintColor(this, Colors.White)
            : WidgetHelper.ResolveMonoColor(this, Colors.White);

        var headerH = Math.Clamp(h * 0.25, 34, 46);
        var dotY = headerH + 6.5;
        var padX = Math.Clamp(w * 0.085, 14, 18);
        var bodyTop = dotY + 12.0;
        var bottomPad = Math.Clamp(h * 0.045, 8, 12);
        var margin = new Thickness(padX, bodyTop, padX, bottomPad);
        if (markdownHost.Margin != margin)
            markdownHost.Margin = margin;
        if (!markdownHost.IsVisible)
            markdownHost.IsVisible = true;

        var fontSize = Math.Clamp(w * 0.058, 10.5, 12.5);
        var key = $"{markdownRevision}|{mode}|{isDark}|{fontSize:F1}";
        if (markdownRenderKey == key)
            return;
        markdownRenderKey = key;

        var options = ResolveMarkdownOptions(mode, isDark, monoFg, fontSize);
        markdownHost.Child = MarkdownRenderer.Render(pinnedMarkdown, options);
    }

    private static MarkdownRenderOptions ResolveMarkdownOptions(
        VisualMode mode, bool isDark, Color monoFg, double fontSize)
    {
        if (mode == VisualMode.FullColor)
        {
            var body = WidgetHelper.FullColorPrimaryInk(isDark);
            var secondary = WidgetHelper.FullColorSecondaryInk(isDark);
            var accent = WidgetHelper.FullColorAccentBlue(isDark);
            return new MarkdownRenderOptions(
                Body: body,
                Secondary: secondary,
                Heading: body,
                Link: accent,
                Accent: accent,
                CodeBackground: isDark ? Color.Parse("#2C2C2E") : Color.Parse("#F2F2F7"),
                IsDark: isDark,
                FontSize: fontSize,
                Font: WidgetHelper.AppleFont);
        }

        return new MarkdownRenderOptions(
            Body: monoFg,
            Secondary: WidgetHelper.WithAlpha(monoFg, 0.70),
            Heading: monoFg,
            Link: monoFg,
            Accent: monoFg,
            CodeBackground: WidgetHelper.WithAlpha(monoFg, 0.12),
            IsDark: isDark,
            FontSize: fontSize,
            Font: WidgetHelper.AppleFont);
    }

}
