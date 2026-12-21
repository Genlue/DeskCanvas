using System.Text;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Layout;
using Avalonia.Media;
using Markdig;
using Markdig.Extensions.Tables;
using Markdig.Extensions.TaskLists;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using MInline = Markdig.Syntax.Inlines.Inline;

namespace DeskWidgets.Helpers;

/// <summary>
/// Explicit palette for one markdown render. Ported from the v4.14.0 Notes markdown
/// renderer but decoupled from theme resources: the widget view resolves the colors
/// (FullColor / mono glass inks) and passes them in directly.
/// </summary>
public sealed record MarkdownRenderOptions(
    Color Body,
    Color Secondary,
    Color Heading,
    Color Link,
    Color Accent,
    Color CodeBackground,
    bool IsDark,
    double FontSize = 12.0,
    FontFamily? Font = null);

/// <summary>
/// Renders a markdown document as Avalonia controls (macOS-Notes-like typography:
/// bold headings, quiet body, accent links, soft code and quote surfaces).
/// Covers the widget-relevant subset: headings, paragraphs, inline styling, links,
/// code, lists (incl. task lists), quotes, rules and simple tables. Sized to fit
/// inside small widget cards (compact spacing, scaled headings).
/// </summary>
public static class MarkdownRenderer
{
    private static readonly MarkdownPipeline Pipeline =
        new MarkdownPipelineBuilder()
            .UseAdvancedExtensions()
            .UseSoftlineBreakAsHardlineBreak()
            .Build();

    private static readonly FontFamily MonoFamily = new("Cascadia Mono, Consolas, Courier New");

    // Chinese-note-taking tolerances: markers without the trailing space, full-width
    // markers (＃ ＞ ～～ ｜), ''italic'' and U+3000 spaces — all normalized to the
    // CommonMark forms Markdig understands before parsing.
    private static readonly Regex HeadingNoSpace = new(@"^(\s{0,3})(#{1,6})(?=[^\s#])", RegexOptions.Compiled);
    private static readonly Regex BulletNoSpace = new(@"^(\s*)([-+])(?=[^\s\-])", RegexOptions.Compiled);
    private static readonly Regex StarBulletNoSpace = new(@"^(\s*)\*(?!\*)(?=[^\s*])", RegexOptions.Compiled);
    private static readonly Regex QuoteNoSpace = new(@"^(\s*)>(?=[^\s>])", RegexOptions.Compiled);
    private static readonly Regex QuoteFullWidth = new(@"^(\s*)＞", RegexOptions.Compiled);
    private static readonly Regex QuoteItalic = new(@"''(?=\S)([^'\r\n]*?\S)''", RegexOptions.Compiled);
    private static readonly Regex FenceStart = new(@"^\s*(```|~~~)", RegexOptions.Compiled);
    private static readonly Regex WhitespaceRun = new(@"\s+", RegexOptions.Compiled);

    /// <summary>
    /// Normalize common non-standard markdown spellings (see remarks) line-wise,
    /// leaving fenced code blocks untouched.
    /// </summary>
    public static string Preprocess(string? markdown)
    {
        if (string.IsNullOrEmpty(markdown)) return markdown ?? "";
        if (markdown.IndexOfAny(['#', '*', '~', '\'', '＃', '＞', '～', '｜', '　']) < 0) return markdown;

        var lines = markdown.Replace("\r\n", "\n").Split('\n');
        // The fence opener that is currently unclosed (``` or ~~~); fences only
        // close with their own marker, matching CommonMark.
        string? fence = null;
        var builder = new StringBuilder(markdown.Length + 16);

        foreach (var raw in lines)
        {
            var line = raw;

            var open = FenceStart.Match(line);
            if (open.Success)
            {
                if (fence == null) fence = open.Groups[1].Value;
                else if (fence == open.Groups[1].Value) fence = null;
            }

            if (fence == null)
            {
                line = line.Replace('＃', '#').Replace('｜', '|').Replace('　', ' ');
                line = QuoteFullWidth.Replace(line, "$1>");
                line = line.Replace("～～", "~~");
                line = HeadingNoSpace.Replace(line, "$1$2 ");
                line = BulletNoSpace.Replace(line, "$1$2 ");
                // "*text*" with a later asterisk on the line is (Chinese-style)
                // emphasis, not a space-less bullet — only convert lone stars.
                line = StarBulletNoSpace.Replace(line, m =>
                    line.IndexOf('*', m.Groups[1].Length + 1) < 0
                        ? $"{m.Groups[1].Value}* "
                        : m.Value);
                line = QuoteNoSpace.Replace(line, "$1> ");
                line = QuoteItalic.Replace(line, "*$1*");
            }

            builder.Append(line).Append('\n');
        }

        return builder.ToString();
    }

    /// <summary>
    /// Build the visual tree for a markdown string with explicit colors.
    /// </summary>
    public static Control Render(string? markdown, MarkdownRenderOptions options)
    {
        var palette = new Palette(options);
        var panel = new StackPanel
        {
            Spacing = Math.Max(2, Math.Round(options.FontSize * 0.34)),
        };

        if (string.IsNullOrWhiteSpace(markdown))
            return panel;

        try
        {
            foreach (var block in Markdown.Parse(Preprocess(markdown), Pipeline))
                AppendBlock(panel, block, options.FontSize, palette, null);
        }
        catch
        {
            // Malformed markdown must never take the widget down: fall back to plain text.
            panel.Children.Add(new TextBlock
            {
                Text = markdown ?? string.Empty,
                FontFamily = palette.Font,
                FontSize = options.FontSize,
                Foreground = palette.BodyBrush,
                TextWrapping = TextWrapping.Wrap,
            });
        }

        return panel;
    }

    /// <summary>
    /// Extracts the first heading (or first paragraph) as a clean title and the next
    /// paragraph as a preview — markdown syntax (#, **, `, links, lists, …) removed.
    /// Used by the folder list and the single-note widget title band.
    /// </summary>
    public static (string Title, string Preview) ExtractTitleAndPreview(string? markdown)
    {
        if (string.IsNullOrWhiteSpace(markdown))
            return (string.Empty, string.Empty);

        try
        {
            var doc = Markdown.Parse(Preprocess(markdown), Pipeline);
            string? heading = null;
            var blocks = new List<string>();
            CollectPlainBlocks(doc, blocks, ref heading);

            string title;
            string preview;
            if (!string.IsNullOrEmpty(heading))
            {
                title = heading;
                preview = blocks.Count > 0 ? blocks[0] : string.Empty;
            }
            else
            {
                title = blocks.Count > 0 ? blocks[0] : string.Empty;
                preview = blocks.Count > 1 ? blocks[1] : string.Empty;
            }

            title = CollapseWhitespace(title);
            preview = CollapseWhitespace(preview);
            if (title.Length == 0)
                return FallbackExtract(markdown);
            return (title, preview);
        }
        catch
        {
            return FallbackExtract(markdown);
        }
    }

    /// <summary>Whole document as clean single-line-ish plain text (markdown syntax removed).</summary>
    public static string ToPlainText(string? markdown)
    {
        var (title, preview) = ExtractTitleAndPreview(markdown);
        if (title.Length == 0) return preview;
        if (preview.Length == 0) return title;
        return $"{title} {preview}";
    }

    private static void CollectPlainBlocks(ContainerBlock block, List<string> paragraphs, ref string? heading)
    {
        foreach (var child in block)
        {
            switch (child)
            {
                case HeadingBlock h when heading == null:
                    heading = InlineToText(h.Inline);
                    break;
                case ParagraphBlock p:
                {
                    var text = InlineToText(p.Inline);
                    if (!string.IsNullOrWhiteSpace(text))
                        paragraphs.Add(text);
                    break;
                }
                case QuoteBlock quote:
                    CollectPlainBlocks(quote, paragraphs, ref heading);
                    break;
                case ListBlock list:
                {
                    foreach (var item in list.OfType<ListItemBlock>())
                    {
                        foreach (var sub in item)
                        {
                            if (sub is ParagraphBlock lp)
                            {
                                var text = InlineToText(lp.Inline);
                                if (!string.IsNullOrWhiteSpace(text))
                                    paragraphs.Add(text);
                            }
                        }
                    }
                    break;
                }
            }
        }
    }

    private static (string Title, string Preview) FallbackExtract(string markdown)
    {
        var plain = StripMarkdownSyntax(markdown.Replace("\r\n", "\n"));
        var lines = plain.Split('\n')
            .Select(l => CollapseWhitespace(l))
            .Where(l => !string.IsNullOrWhiteSpace(l))
            .ToList();
        return lines.Count == 0
            ? (string.Empty, string.Empty)
            : (lines[0], lines.Count > 1 ? lines[1] : string.Empty);
    }

    private static string StripMarkdownSyntax(string text)
    {
        text = Regex.Replace(text, @"!\[([^\]]*)\]\([^)]*\)", "$1");
        text = Regex.Replace(text, @"\[([^\]]*)\]\([^)]*\)", "$1");
        text = Regex.Replace(text, @"^\s{0,3}#{1,6}\s*", "", RegexOptions.Multiline);
        text = Regex.Replace(text, @"^\s{0,3}>\s?", "", RegexOptions.Multiline);
        text = Regex.Replace(text, @"^\s*[-*+]\s+(\[[ xX]\]\s+)?", "", RegexOptions.Multiline);
        text = Regex.Replace(text, @"^\s*\d+[.)]\s+", "", RegexOptions.Multiline);
        text = Regex.Replace(text, @"^\s*(```|~~~).*$", "", RegexOptions.Multiline);
        text = text.Replace("**", "").Replace("__", "").Replace("~~", "").Replace("`", "");
        return text;
    }

    private static string CollapseWhitespace(string text)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        return WhitespaceRun.Replace(text, " ").Trim();
    }

    private static string InlineToText(MInline? inline) => inline switch
    {
        null => "",
        LiteralInline literal => literal.Content.ToString(),
        CodeInline code => code.Content,
        AutolinkInline link => link.Url,
        HtmlEntityInline entity => entity.Transcoded.Length > 0 ? entity.Transcoded.ToString() : entity.Original.ToString(),
        LineBreakInline => " ",
        TaskList => "", // rendered as the list item marker, not inline text
        HtmlInline => "",
        ContainerInline container => string.Concat(container.Select(InlineToText)),
        _ => "",
    };

    private sealed class Palette
    {
        public Palette(MarkdownRenderOptions options)
        {
            Options = options;
            Font = options.Font ?? WidgetHelper.AppleFont;
            var body = Brush(options.Body);
            var secondary = Brush(options.Secondary);
            BodyBrush = body;
            SecondaryBrush = secondary;
            HeadingBrush = Brush(options.Heading);
            LinkBrush = Brush(options.Link);
            AccentBrush = Brush(options.Accent);
            CodeBackgroundBrush = Brush(options.CodeBackground);
        }

        public MarkdownRenderOptions Options { get; }
        public FontFamily Font { get; }
        public IBrush BodyBrush { get; }
        public IBrush SecondaryBrush { get; }
        public IBrush HeadingBrush { get; }
        public IBrush LinkBrush { get; }
        public IBrush AccentBrush { get; }
        public IBrush CodeBackgroundBrush { get; }

        private static IBrush Brush(Color color) => new SolidColorBrush(color);
    }

    private static void AppendBlock(Panel parent, Block block, double fontSize, Palette palette, IBrush? quoteBrush)
    {
        switch (block)
        {
            case HeadingBlock heading:
            {
                var scale = heading.Level switch
                {
                    1 => 1.36,
                    2 => 1.22,
                    3 => 1.10,
                    4 => 1.03,
                    5 => 0.98,
                    _ => 0.94,
                };
                var host = NewTextBlock(fontSize * scale, palette);
                host.FontWeight = heading.Level <= 2 ? FontWeight.Bold : FontWeight.SemiBold;
                host.Foreground = palette.HeadingBrush;
                AppendInline(host, heading.Inline, InlineStyle.Plain, palette);
                parent.Children.Add(host);
                break;
            }
            case ParagraphBlock paragraph:
            {
                var host = NewTextBlock(fontSize, palette);
                host.Foreground = quoteBrush ?? palette.BodyBrush;
                AppendInline(host, paragraph.Inline, InlineStyle.Plain, palette);
                parent.Children.Add(host);
                break;
            }
            case ListBlock list:
            {
                parent.Children.Add(BuildList(list, fontSize, palette, quoteBrush));
                break;
            }
            case QuoteBlock quote:
            {
                var inner = new StackPanel { Spacing = Math.Max(1, Math.Round(fontSize * 0.28)) };
                foreach (var child in quote)
                    AppendBlock(inner, child, fontSize, palette, palette.SecondaryBrush);
                inner.Opacity = 0.82;
                parent.Children.Add(new Border
                {
                    Margin = new Thickness(0, 0, 0, 1),
                    Padding = new Thickness(8, 1, 2, 1),
                    BorderThickness = new Thickness(2.5, 0, 0, 0),
                    BorderBrush = palette.AccentBrush,
                    Child = inner,
                });
                break;
            }
            case ThematicBreakBlock:
            {
                parent.Children.Add(new Border
                {
                    Height = 1,
                    Margin = new Thickness(0, 3),
                    Background = new SolidColorBrush(WidgetHelper.WithAlpha(palette.Options.Secondary, 0.35)),
                });
                break;
            }
            case CodeBlock code:
            {
                parent.Children.Add(BuildCode(code.Lines.ToString(), fontSize, palette));
                break;
            }
            case Table table:
            {
                parent.Children.Add(BuildTable(table, fontSize, palette, quoteBrush));
                break;
            }
            case ContainerBlock container:
            {
                foreach (var child in container)
                    AppendBlock(parent, child, fontSize, palette, quoteBrush);
                break;
            }
            case LeafBlock leaf when leaf.Inline != null:
            {
                // Fallback for any leaf block we do not model explicitly.
                var host = NewTextBlock(fontSize, palette);
                host.Foreground = quoteBrush ?? palette.BodyBrush;
                AppendInline(host, leaf.Inline, InlineStyle.Plain, palette);
                parent.Children.Add(host);
                break;
            }
        }
    }

    private static Control BuildList(ListBlock list, double fontSize, Palette palette, IBrush? quoteBrush)
    {
        var panel = new StackPanel { Spacing = Math.Max(1, Math.Round(fontSize * 0.16)) };
        var number = int.TryParse(list.OrderedStart, out var start) ? start : 1;

        foreach (var item in list.OfType<ListItemBlock>())
        {
            var (marker, body) = BuildItem(item, list, number, fontSize, palette, quoteBrush);
            if (list.IsOrdered) number++;

            var columns = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto, *") };
            Grid.SetColumn(marker, 0);
            Grid.SetColumn(body, 1);
            columns.Children.Add(marker);
            columns.Children.Add(body);
            panel.Children.Add(columns);
        }

        return panel;
    }

    private static (TextBlock Marker, StackPanel Body) BuildItem(
        ListItemBlock item, ListBlock list, int number, double fontSize, Palette palette, IBrush? quoteBrush)
    {
        var marker = new TextBlock
        {
            Text = list.IsOrdered ? $"{number}." : "•",
            FontFamily = palette.Font,
            FontSize = fontSize,
            Foreground = quoteBrush ?? palette.SecondaryBrush,
            Opacity = 0.75,
            Margin = new Thickness(0, 0, 5, 0),
            MinWidth = 10,
        };

        var body = new StackPanel { Spacing = list.IsLoose ? 3 : 1.5 };
        var first = true;
        var isTask = false;
        var taskChecked = false;

        foreach (var block in item)
        {
            if (first && block is ParagraphBlock paragraph && TryExtractTask(paragraph, out var checkedState))
            {
                isTask = true;
                taskChecked = checkedState;
                var host = NewTextBlock(fontSize, palette);
                host.Foreground = quoteBrush ?? palette.BodyBrush;
                AppendInline(host, paragraph.Inline, InlineStyle.Plain, palette);
                body.Children.Add(host);
                first = false;
                continue;
            }

            first = false;
            AppendBlock(body, block, fontSize, palette, quoteBrush);
        }

        if (isTask)
        {
            marker.Text = taskChecked ? "✓" : "○";
            if (taskChecked)
            {
                marker.Foreground = palette.AccentBrush;
                marker.Opacity = 1;
                body.Opacity = 0.55;
            }
        }

        return (marker, body);
    }

    /// <summary>
    /// Detect Markdig's task-list marker at the start of an item's first paragraph.
    /// </summary>
    private static bool TryExtractTask(ParagraphBlock paragraph, out bool isChecked)
    {
        isChecked = false;
        if (paragraph.Inline == null) return false;

        foreach (var inline in paragraph.Inline)
        {
            if (inline is TaskList task)
            {
                isChecked = task.Checked;
                return true;
            }

            break;
        }

        return false;
    }

    private static Control BuildCode(string code, double fontSize, Palette palette)
    {
        var text = new TextBlock
        {
            Text = code.TrimEnd('\n'),
            FontFamily = MonoFamily,
            FontSize = Math.Round(fontSize * 0.88),
            Foreground = palette.BodyBrush,
            TextWrapping = TextWrapping.Wrap,
        };
        return new Border
        {
            Background = palette.CodeBackgroundBrush,
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(8, 5, 8, 5),
            Child = text,
        };
    }

    private static Control BuildTable(Table table, double fontSize, Palette palette, IBrush? quoteBrush)
    {
        var grid = new Grid { Margin = new Thickness(0, 1, 0, 1) };
        var rows = table.OfType<TableRow>().ToList();
        var columnCount = rows.Count == 0 ? 0 : rows.Max(r => r.OfType<TableCell>().Count());
        for (var c = 0; c < columnCount; c++)
            grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        for (var r = 0; r < rows.Count; r++)
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));

        for (var r = 0; r < rows.Count; r++)
        {
            var cells = rows[r].OfType<TableCell>().ToList();
            for (var c = 0; c < cells.Count && c < columnCount; c++)
            {
                var content = string.Join(" ", cells[c]
                    .OfType<ParagraphBlock>()
                    .Select(p => InlineToText(p.Inline)));
                var text = NewTextBlock(fontSize * 0.9, palette);
                text.Text = content;
                text.Foreground = quoteBrush ?? palette.BodyBrush;
                text.Margin = new Thickness(0, 1, 10, 1);
                if (r == 0) text.FontWeight = FontWeight.SemiBold;
                Grid.SetRow(text, r);
                Grid.SetColumn(text, c);
                grid.Children.Add(text);
            }
        }

        return grid;
    }

    private static TextBlock NewTextBlock(double fontSize, Palette palette)
    {
        return new TextBlock
        {
            FontFamily = palette.Font,
            FontSize = Math.Round(fontSize * 10) / 10,
            TextWrapping = TextWrapping.Wrap,
        };
    }

    private record InlineStyle
    {
        public static readonly InlineStyle Plain = new();

        public bool Bold { get; init; }
        public bool Italic { get; init; }
        public bool Strike { get; init; }
        public bool Link { get; init; }
        public bool Code { get; init; }
    }

    private static void AppendInline(TextBlock host, MInline? inline, InlineStyle style, Palette palette)
    {
        switch (inline)
        {
            case null:
                break;
            case EmphasisInline emphasis:
            {
                var next = emphasis.DelimiterChar switch
                {
                    '~' => style with { Strike = true },
                    _ when emphasis.DelimiterCount >= 3 => style with { Bold = true, Italic = true },
                    _ when emphasis.DelimiterCount == 2 => style with { Bold = true },
                    _ => style with { Italic = true },
                };
                foreach (var child in emphasis)
                    AppendInline(host, child, next, palette);
                break;
            }
            case LinkInline link:
            {
                var next = link.IsImage ? style : style with { Link = true };
                foreach (var child in link)
                    AppendInline(host, child, next, palette);
                break;
            }
            case ContainerInline container:
            {
                foreach (var child in container)
                    AppendInline(host, child, style, palette);
                break;
            }
            case LiteralInline literal:
            {
                host.Inlines!.Add(BuildRun(literal.Content.ToString(), style, host, palette));
                break;
            }
            case CodeInline code:
            {
                host.Inlines!.Add(BuildRun(code.Content, style with { Code = true }, host, palette));
                break;
            }
            case AutolinkInline link:
            {
                host.Inlines!.Add(BuildRun(link.Url, style with { Link = true }, host, palette));
                break;
            }
            case HtmlEntityInline entity:
            {
                var transcoded = entity.Transcoded;
                host.Inlines!.Add(BuildRun(
                    transcoded.Length > 0 ? transcoded.ToString() : entity.Original.ToString(),
                    style, host, palette));
                break;
            }
            case LineBreakInline:
            {
                host.Inlines!.Add(new Run("\n"));
                break;
            }
            case TaskList:
            case HtmlInline:
                break;
        }
    }

    private static Run BuildRun(string text, InlineStyle style, TextBlock host, Palette palette)
    {
        var run = new Run(text);

        if (style.Bold) run.FontWeight = FontWeight.Bold;
        if (style.Italic) run.FontStyle = FontStyle.Italic;

        if (style.Strike && style.Link)
            run.TextDecorations = new TextDecorationCollection
            {
                new TextDecoration { Location = TextDecorationLocation.Underline },
                new TextDecoration { Location = TextDecorationLocation.Strikethrough },
            };
        else if (style.Strike)
            run.TextDecorations = TextDecorations.Strikethrough;
        else if (style.Link)
            run.TextDecorations = TextDecorations.Underline;

        // Color precedence: code > link > bold (heading ink) > italic > strikethrough.
        // Anything else inherits the host block foreground.
        if (style.Code)
        {
            run.Foreground = palette.BodyBrush;
            run.FontFamily = MonoFamily;
            run.FontSize = Math.Round(host.FontSize * 0.9 * 10) / 10;
            run.Background = palette.CodeBackgroundBrush;
        }
        else if (style.Link)
        {
            run.Foreground = palette.LinkBrush;
        }
        else if (style.Bold)
        {
            run.Foreground = palette.HeadingBrush;
        }
        else if (style.Italic)
        {
            run.Foreground = palette.BodyBrush;
        }
        else if (style.Strike)
        {
            run.Foreground = palette.SecondaryBrush;
        }

        return run;
    }
}
