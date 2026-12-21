using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using DeskCanvas.Core.Interfaces;
using DeskCanvas.Core.Models;
using DeskWidgets.Helpers;
using DeskWidgets.Models;
using TranslatorModel = DeskWidgets.Models.TranslatorModel;
using Tools.Models;
using Tools.Services;
using Tools.Services.Translation;

namespace DeskWidgets.Views;

/// <summary>
/// macOS 27 Golden Gate Apple Translate widget (2×2, 4×2, 4×4).
/// Features interactive language pills with one-click swap, debounced auto-translation,
/// cancellation-safe async requests with automatic engine fallback, instant copy/paste,
/// and recent translation history in 4×4 mode.
/// </summary>
public sealed class TranslatorView : UserControl, IWidgetSelfRefreshing, IWidgetSurfaceHints, IDisposable
{
    public string? ColorfulBackgroundResourceKey => null;
    public bool AllowsCardOverflow => false;
    public bool UsesGlassFrameInColorful => false;

    private static readonly (string Code, string ShortLabel, string FullLabel)[] Languages =
    [
        ("auto", "自动", "自动检测"),
        ("zh", "中文", "简体中文"),
        ("en", "英文", "英语"),
        ("ja", "日文", "日语"),
        ("ko", "韩文", "韩语"),
        ("fr", "法文", "法语"),
        ("de", "德文", "德语"),
        ("es", "西文", "西班牙语"),
        ("ru", "俄文", "俄语"),
    ];

    private static readonly StreamGeometry SwapIconGeo = StreamGeometry.Parse(
        "M 4 8 L 19 8 M 15 4 L 19 8 L 15 12 M 20 16 L 5 16 M 9 12 L 5 16 L 9 20");

    private static readonly StreamGeometry TranslateGlyphGeo = StreamGeometry.Parse(
        "M 4 5 H 13 M 8.5 3 V 5 M 6 5 C 6.4 8.2 8.2 11.2 11.5 13.4 M 11 5 C 10.2 8.6 7.8 11.6 4.5 13.6 M 12.5 19 L 15.8 10.5 L 19.2 19 M 13.6 16.5 H 18.1");

    private TranslatorModel model;
    private readonly IWidgetLayoutProvider? widgetLayoutProvider;
    private readonly Border rootCard;
    private readonly Grid layoutHost;
    private readonly TextBox inputBox;
    private readonly TextBlock outputText;
    private readonly ScrollViewer outputScroll;
    private readonly TextBlock statusBadge;
    private StackPanel? historyHost;

    private readonly DispatcherTimer debounceTimer;
    private readonly DispatcherTimer toastTimer;
    private readonly List<(string Src, string Dst, string Pair)> recentHistory = [];

    private CancellationTokenSource? translateCts;
    private string currentOutput = string.Empty;
    private string currentStatus = string.Empty;
    private Color lastInkPrimary = Colors.White;
    private Color lastInkSecondary = Color.FromArgb(185, 255, 255, 255);
    private Color lastAccent = Color.Parse("#0A84FF");
    private Color lastSurfaceBg = Color.FromArgb(28, 255, 255, 255);
    private bool isTranslating;
    private bool suppressInputEvent;
    private bool disposed;
    private int lastBucket = -1;

    public TranslatorView() : this(new TranslatorModel(), null) { }

    public TranslatorView(IWidgetLayoutProvider widgetLayoutProvider)
        : this(new TranslatorModel(), widgetLayoutProvider) { }

    public TranslatorView(TranslatorModel model, IWidgetLayoutProvider? widgetLayoutProvider)
    {
        this.model = model ?? new TranslatorModel();
        this.widgetLayoutProvider = widgetLayoutProvider;

        Classes.Add("Flush");
        Margin = new Thickness(0);
        ClipToBounds = true;

        ApplyEngineConfig();

        inputBox = new TextBox
        {
            FontFamily = WidgetHelper.AppleFont,
            FontSize = 13.5,
            AcceptsReturn = false,
            TextWrapping = TextWrapping.Wrap,
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            Padding = new Thickness(0),
            PlaceholderText = "输入要翻译的内容...",
            VerticalContentAlignment = VerticalAlignment.Top,
        };
        inputBox.Classes.Add("GlassInput");
        inputBox.TextChanged += OnInputTextChanged;
        inputBox.KeyDown += OnInputKeyDown;

        outputText = new TextBlock
        {
            FontFamily = WidgetHelper.AppleFont,
            FontSize = 13.5,
            FontWeight = FontWeight.Medium,
            TextWrapping = TextWrapping.Wrap,
            Text = "译文将在此处显示",
        };

        outputScroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = outputText,
        };

        statusBadge = new TextBlock
        {
            FontFamily = WidgetHelper.AppleFont,
            FontSize = 10.5,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            IsVisible = false,
        };

        layoutHost = new Grid();
        rootCard = new Border
        {
            CornerRadius = new CornerRadius(22),
            ClipToBounds = true,
            Child = layoutHost,
        };
        Content = rootCard;

        debounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(460) };
        debounceTimer.Tick += (_, _) =>
        {
            debounceTimer.Stop();
            _ = RunTranslateAsync();
        };

        toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.6) };
        toastTimer.Tick += (_, _) =>
        {
            toastTimer.Stop();
            currentStatus = string.Empty;
            UpdateStatusVisual();
        };

        Loaded += (_, _) => RebuildLayout(force: true);
        SizeChanged += OnSizeChanged;
        ActualThemeVariantChanged += (_, _) => Dispatcher.UIThread.Post(() => RebuildLayout(force: true));
        ResourcesChanged += (_, _) => Dispatcher.UIThread.Post(() => RebuildLayout(force: true));

        RebuildLayout(force: true);
    }

    public TranslatorView(IWidgetLayoutProvider widgetLayoutProvider, TranslatorModel model)
        : this(model, widgetLayoutProvider) { }

    public void Refresh(WidgetLayout layout)
    {
        if (layout.Settings.HasValue)
        {
            try
            {
                var updated = JsonSerializer.Deserialize<TranslatorModel>(
                    layout.Settings.Value.GetRawText(),
                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                if (updated != null)
                {
                    model = updated;
                    ApplyEngineConfig();
                }
            }
            catch { }
        }
        Dispatcher.UIThread.Post(() =>
        {
            if (!disposed) RebuildLayout(force: true);
        });
    }

    private void ApplyEngineConfig()
    {
        TranslationService.Instance.Configure(new Tools.Models.TranslatorModel(
            SourceLanguage: model.SourceLanguage,
            TargetLanguage: model.TargetLanguage,
            Engine: model.Engine,
            AutoTranslate: model.AutoTranslate,
            BaiduAppId: model.BaiduAppId,
            BaiduSecretKey: model.BaiduSecretKey,
            CustomUrl: model.CustomUrl));
    }

    private void OnSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        int bucket = ComputeBucket();
        if (bucket != lastBucket)
        {
            RebuildLayout(force: true);
        }
    }

    // 0 = 2x2 compact, 1 = 4x2 wide, 2 = 4x4 large
    private int ComputeBucket()
    {
        double w = Bounds.Width > 10 ? Bounds.Width : 340;
        double h = Bounds.Height > 10 ? Bounds.Height : 170;
        if (w < 250 && h < 250) return 0;
        if (h >= 270) return 2;
        return 1;
    }

    private void RebuildLayout(bool force)
    {
        if (disposed) return;
        int bucket = ComputeBucket();
        if (!force && bucket == lastBucket) return;
        lastBucket = bucket;

        var mode = WidgetHelper.ResolveVisualMode(this);
        var isDark = WidgetHelper.IsDarkMode(this);

        Color cardBg = mode == VisualMode.FullColor
            ? WidgetHelper.FullColorCardBackground(isDark)
            : Colors.Transparent;
        Color inkPrimary = mode switch
        {
            VisualMode.Tinted => WidgetHelper.ResolveTintRole(this, WidgetHelper.TintRole.Primary, Colors.White),
            VisualMode.ClearDimmed => Colors.White,
            _ => WidgetHelper.FullColorPrimaryInk(isDark),
        };
        Color inkSecondary = mode switch
        {
            VisualMode.Tinted => WidgetHelper.WithAlpha(inkPrimary, 0.68),
            VisualMode.ClearDimmed => Color.FromArgb(185, 255, 255, 255),
            _ => WidgetHelper.FullColorSecondaryInk(isDark),
        };
        Color accent = mode switch
        {
            VisualMode.Tinted => inkPrimary,
            VisualMode.ClearDimmed => Colors.White,
            _ => isDark ? Color.Parse("#0A84FF") : Color.Parse("#007AFF"),
        };
        Color surfaceBg = mode switch
        {
            VisualMode.Tinted => WidgetHelper.WithAlpha(inkPrimary, 0.11),
            VisualMode.ClearDimmed => Color.FromArgb(28, 255, 255, 255),
            _ => isDark ? Color.FromArgb(255, 40, 40, 44) : Color.FromArgb(255, 242, 242, 247),
        };
        Color resultSurfaceBg = mode switch
        {
            VisualMode.Tinted => WidgetHelper.WithAlpha(inkPrimary, 0.16),
            VisualMode.ClearDimmed => Color.FromArgb(42, 255, 255, 255),
            _ => isDark ? Color.FromArgb(38, 10, 132, 255) : Color.FromArgb(22, 0, 122, 255),
        };
        Color pillBg = mode switch
        {
            VisualMode.Tinted => WidgetHelper.WithAlpha(inkPrimary, 0.14),
            VisualMode.ClearDimmed => Color.FromArgb(36, 255, 255, 255),
            _ => isDark ? Color.FromArgb(255, 48, 48, 52) : Color.FromArgb(255, 232, 236, 244),
        };

        lastInkPrimary = inkPrimary;
        lastInkSecondary = inkSecondary;
        lastAccent = accent;
        lastSurfaceBg = surfaceBg;

        // Preserve keyboard focus & caret across genuine layout/theme rebuilds
        bool wasFocused = inputBox.IsFocused;
        int caretIndex = inputBox.CaretIndex;
        int selStart = inputBox.SelectionStart;
        int selEnd = inputBox.SelectionEnd;

        rootCard.CornerRadius = new CornerRadius(WidgetHelper.ResolveCardCornerRadius(this, 24.0));
        rootCard.Background = new SolidColorBrush(cardBg);
        rootCard.Padding = bucket == 0 ? new Thickness(12) : new Thickness(14);

        DetachReusableControls();
        historyHost = null;
        layoutHost.Children.Clear();
        layoutHost.RowDefinitions.Clear();
        layoutHost.ColumnDefinitions.Clear();

        var primaryBrush = new SolidColorBrush(inkPrimary);
        var placeholderBrush = new SolidColorBrush(inkSecondary);
        inputBox.Foreground = primaryBrush;
        inputBox.PlaceholderForeground = placeholderBrush;
        inputBox.CaretBrush = new SolidColorBrush(accent);
        inputBox.Resources["TextControlForeground"] = primaryBrush;
        inputBox.Resources["TextControlForegroundPointerOver"] = primaryBrush;
        inputBox.Resources["TextControlForegroundFocused"] = primaryBrush;
        inputBox.Resources["TextControlPlaceholderForeground"] = placeholderBrush;
        inputBox.Resources["TextControlPlaceholderForegroundPointerOver"] = placeholderBrush;
        inputBox.Resources["TextControlPlaceholderForegroundFocused"] = placeholderBrush;
        inputBox.Resources["TextControlBackground"] = Brushes.Transparent;
        inputBox.Resources["TextControlBackgroundPointerOver"] = Brushes.Transparent;
        inputBox.Resources["TextControlBackgroundFocused"] = Brushes.Transparent;
        inputBox.FontSize = bucket == 0 ? 12.5 : 13.5;
        inputBox.AcceptsReturn = bucket == 2;
        inputBox.PlaceholderText = bucket == 0 ? "输入文本..." : "输入或粘贴要翻译的内容...";

        outputText.FontSize = bucket == 0 ? 12.5 : 13.5;
        UpdateOutputVisual(accent, inkSecondary);

        statusBadge.Foreground = new SolidColorBrush(accent);
        UpdateStatusVisual();

        if (bucket == 0)
            BuildCompact2x2(inkPrimary, inkSecondary, accent, surfaceBg, resultSurfaceBg, pillBg);
        else if (bucket == 1)
            BuildWide4x2(inkPrimary, inkSecondary, accent, surfaceBg, resultSurfaceBg, pillBg);
        else
            BuildLarge4x4(inkPrimary, inkSecondary, accent, surfaceBg, resultSurfaceBg, pillBg);

        if (wasFocused)
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (disposed) return;
                inputBox.Focus();
                int maxLen = inputBox.Text?.Length ?? 0;
                inputBox.CaretIndex = Math.Clamp(caretIndex, 0, maxLen);
                inputBox.SelectionStart = Math.Clamp(selStart, 0, maxLen);
                inputBox.SelectionEnd = Math.Clamp(selEnd, 0, maxLen);
            }, DispatcherPriority.Input);
        }
    }

    private static void DetachControl(Control ctrl)
    {
        if (ctrl.Parent is ContentControl cc && ReferenceEquals(cc.Content, ctrl))
            cc.Content = null;
        else if (ctrl.Parent is Decorator d && ReferenceEquals(d.Child, ctrl))
            d.Child = null;
        else if (ctrl.Parent is Panel p)
            p.Children.Remove(ctrl);
        else if (ctrl.Parent is Avalonia.Controls.Presenters.ContentPresenter cp && ReferenceEquals(cp.Content, ctrl))
            cp.Content = null;
    }

    private void DetachReusableControls()
    {
        DetachControl(inputBox);
        DetachControl(outputScroll);
        DetachControl(statusBadge);
    }

    private void BuildCompact2x2(Color inkPrimary, Color inkSecondary, Color accent, Color surfaceBg, Color resultSurfaceBg, Color pillBg)
    {
        layoutHost.RowDefinitions = new RowDefinitions("Auto,*,*");
        layoutHost.RowSpacing = 7;

        var header = BuildLangHeader(compact: true, inkPrimary, inkSecondary, accent, pillBg);
        Grid.SetRow(header, 0);
        layoutHost.Children.Add(header);

        var inputCard = new Border
        {
            CornerRadius = new CornerRadius(11),
            Background = new SolidColorBrush(surfaceBg),
            Padding = new Thickness(9, 7),
            Child = inputBox,
        };
        Grid.SetRow(inputCard, 1);
        layoutHost.Children.Add(inputCard);

        var outputCard = new Border
        {
            CornerRadius = new CornerRadius(11),
            Background = new SolidColorBrush(resultSurfaceBg),
            Padding = new Thickness(9, 7),
            Cursor = new Cursor(StandardCursorType.Hand),
            Child = outputScroll,
        };
        ToolTip.SetTip(outputCard, "点击复制译文");
        outputCard.PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(outputCard).Properties.IsLeftButtonPressed)
                CopyOutput();
        };
        Grid.SetRow(outputCard, 2);
        layoutHost.Children.Add(outputCard);
    }

    private void BuildWide4x2(Color inkPrimary, Color inkSecondary, Color accent, Color surfaceBg, Color resultSurfaceBg, Color pillBg)
    {
        layoutHost.RowDefinitions = new RowDefinitions("Auto,*");
        layoutHost.RowSpacing = 9;

        var topBar = BuildTopToolbar(inkPrimary, inkSecondary, accent, pillBg);
        Grid.SetRow(topBar, 0);
        layoutHost.Children.Add(topBar);

        var split = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,*"),
            ColumnSpacing = 9,
        };

        var leftCard = BuildInputSurface(surfaceBg, inkSecondary);
        Grid.SetColumn(leftCard, 0);
        split.Children.Add(leftCard);

        var rightCard = BuildOutputSurface(resultSurfaceBg, accent, inkSecondary);
        Grid.SetColumn(rightCard, 1);
        split.Children.Add(rightCard);

        Grid.SetRow(split, 1);
        layoutHost.Children.Add(split);
    }

    private void BuildLarge4x4(Color inkPrimary, Color inkSecondary, Color accent, Color surfaceBg, Color resultSurfaceBg, Color pillBg)
    {
        layoutHost.RowDefinitions = new RowDefinitions("Auto,1.1*,1.1*,Auto");
        layoutHost.RowSpacing = 10;

        var topBar = BuildTopToolbar(inkPrimary, inkSecondary, accent, pillBg);
        Grid.SetRow(topBar, 0);
        layoutHost.Children.Add(topBar);

        var inputCard = BuildInputSurface(surfaceBg, inkSecondary);
        Grid.SetRow(inputCard, 1);
        layoutHost.Children.Add(inputCard);

        var outputCard = BuildOutputSurface(resultSurfaceBg, accent, inkSecondary);
        Grid.SetRow(outputCard, 2);
        layoutHost.Children.Add(outputCard);

        // Recent translations strip (updated in-place without detaching inputBox)
        historyHost = new StackPanel { Spacing = 4 };
        RefreshHistoryStrip();
        Grid.SetRow(historyHost, 3);
        layoutHost.Children.Add(historyHost);
    }

    private void RefreshHistoryStrip()
    {
        if (historyHost is null) return;
        historyHost.Children.Clear();

        var histHeader = new TextBlock
        {
            Text = recentHistory.Count > 0 ? "最近翻译" : "小提示：按 Enter 立即翻译，点击译文区一键复制",
            FontFamily = WidgetHelper.AppleFont,
            FontSize = 11,
            FontWeight = FontWeight.Medium,
            Foreground = new SolidColorBrush(lastInkSecondary),
        };
        historyHost.Children.Add(histHeader);

        foreach (var entry in recentHistory.Take(3))
        {
            var srcSnap = entry.Src;
            var dstSnap = entry.Dst;
            var row = new Border
            {
                CornerRadius = new CornerRadius(9),
                Background = new SolidColorBrush(lastSurfaceBg),
                Padding = new Thickness(9, 5),
                Cursor = new Cursor(StandardCursorType.Hand),
                Child = new Grid
                {
                    ColumnDefinitions = new ColumnDefinitions("*,Auto"),
                    ColumnSpacing = 8,
                    Children =
                    {
                        new TextBlock
                        {
                            Text = $"{srcSnap}  →  {dstSnap}",
                            FontFamily = WidgetHelper.AppleFont,
                            FontSize = 11.5,
                            Foreground = new SolidColorBrush(lastInkPrimary),
                            TextTrimming = TextTrimming.CharacterEllipsis,
                            VerticalAlignment = VerticalAlignment.Center,
                        },
                        new TextBlock
                        {
                            Text = entry.Pair,
                            FontFamily = WidgetHelper.AppleFont,
                            FontSize = 10,
                            Foreground = new SolidColorBrush(lastInkSecondary),
                            VerticalAlignment = VerticalAlignment.Center,
                            [Grid.ColumnProperty] = 1,
                        }
                    }
                }
            };
            row.PointerPressed += (_, e) =>
            {
                if (e.GetCurrentPoint(row).Properties.IsLeftButtonPressed)
                {
                    suppressInputEvent = true;
                    inputBox.Text = srcSnap;
                    suppressInputEvent = false;
                    currentOutput = dstSnap;
                    CopyOutput();
                    UpdateOutputVisual(lastAccent, lastInkSecondary);
                }
            };
            historyHost.Children.Add(row);
        }
    }

    private Grid BuildTopToolbar(Color inkPrimary, Color inkSecondary, Color accent, Color pillBg)
    {
        var bar = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
            ColumnSpacing = 8,
        };

        bool isMonochrome = accent == inkPrimary;
        var badgeFill = isMonochrome ? WidgetHelper.WithAlpha(inkPrimary, 0.22) : accent;
        var badgeStroke = isMonochrome ? inkPrimary : Colors.White;
        var copyBg = isMonochrome ? WidgetHelper.WithAlpha(inkPrimary, 0.26) : accent;
        var copyFg = isMonochrome ? inkPrimary : Colors.White;

        var appBadge = new Border
        {
            Width = 24,
            Height = 24,
            CornerRadius = new CornerRadius(7),
            Background = new SolidColorBrush(badgeFill),
            Child = new Avalonia.Controls.Shapes.Path
            {
                Data = TranslateGlyphGeo,
                Stroke = new SolidColorBrush(badgeStroke),
                StrokeThickness = 1.8,
                StrokeLineCap = PenLineCap.Round,
                StrokeJoin = PenLineJoin.Round,
                Width = 14,
                Height = 14,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            }
        };
        Grid.SetColumn(appBadge, 0);
        bar.Children.Add(appBadge);

        var langBar = BuildLangHeader(compact: false, inkPrimary, inkSecondary, accent, pillBg);
        Grid.SetColumn(langBar, 1);
        bar.Children.Add(langBar);

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 5,
            VerticalAlignment = VerticalAlignment.Center,
        };
        actions.Children.Add(statusBadge);
        actions.Children.Add(MakeActionChip("粘贴", pillBg, inkPrimary, PasteAndTranslate));
        actions.Children.Add(MakeActionChip("复制", copyBg, copyFg, CopyOutput));

        Grid.SetColumn(actions, 2);
        bar.Children.Add(actions);

        return bar;
    }

    private StackPanel BuildLangHeader(bool compact, Color inkPrimary, Color inkSecondary, Color accent, Color pillBg)
    {
        var sp = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = compact ? 4 : 6,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var srcPill = MakeActionChip(
            GetLangLabel(model.SourceLanguage, compact),
            pillBg,
            inkPrimary,
            () => CycleLanguage(isSource: true));
        sp.Children.Add(srcPill);

        var swapBtn = new Border
        {
            Width = compact ? 22 : 24,
            Height = compact ? 22 : 24,
            CornerRadius = new CornerRadius(12),
            Background = new SolidColorBrush(WidgetHelper.WithAlpha(accent, 0.16)),
            Cursor = new Cursor(StandardCursorType.Hand),
            Child = new Avalonia.Controls.Shapes.Path
            {
                Data = SwapIconGeo,
                Stroke = new SolidColorBrush(accent),
                StrokeThickness = 1.8,
                StrokeLineCap = PenLineCap.Round,
                StrokeJoin = PenLineJoin.Round,
                Width = 12,
                Height = 12,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            }
        };
        ToolTip.SetTip(swapBtn, "互换源语言与目标语言");
        swapBtn.PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(swapBtn).Properties.IsLeftButtonPressed)
            {
                e.Handled = true;
                SwapLanguages();
            }
        };
        sp.Children.Add(swapBtn);

        var dstPill = MakeActionChip(
            GetLangLabel(model.TargetLanguage, compact),
            WidgetHelper.WithAlpha(accent, 0.16),
            accent,
            () => CycleLanguage(isSource: false));
        sp.Children.Add(dstPill);

        if (compact)
        {
            sp.Children.Add(statusBadge);
        }

        return sp;
    }

    private Border BuildInputSurface(Color surfaceBg, Color inkSecondary)
    {
        var inner = new Grid { RowDefinitions = new RowDefinitions("*,Auto") };
        Grid.SetRow(inputBox, 0);
        inner.Children.Add(inputBox);

        var footer = new DockPanel { Margin = new Thickness(0, 4, 0, 0) };
        var clearBtn = new TextBlock
        {
            Text = "清空",
            FontFamily = WidgetHelper.AppleFont,
            FontSize = 10.5,
            Foreground = new SolidColorBrush(inkSecondary),
            Cursor = new Cursor(StandardCursorType.Hand),
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        clearBtn.PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(clearBtn).Properties.IsLeftButtonPressed)
            {
                e.Handled = true;
                ClearAll();
            }
        };
        DockPanel.SetDock(clearBtn, Dock.Right);
        footer.Children.Add(clearBtn);

        var hint = new TextBlock
        {
            Text = model.Engine,
            FontFamily = WidgetHelper.AppleFont,
            FontSize = 10,
            Foreground = new SolidColorBrush(inkSecondary),
            Opacity = 0.72,
            VerticalAlignment = VerticalAlignment.Center,
        };
        footer.Children.Add(hint);

        Grid.SetRow(footer, 1);
        inner.Children.Add(footer);

        return new Border
        {
            CornerRadius = new CornerRadius(12),
            Background = new SolidColorBrush(surfaceBg),
            Padding = new Thickness(11, 9),
            Child = inner,
        };
    }

    private Border BuildOutputSurface(Color resultSurfaceBg, Color accent, Color inkSecondary)
    {
        var card = new Border
        {
            CornerRadius = new CornerRadius(12),
            Background = new SolidColorBrush(resultSurfaceBg),
            Padding = new Thickness(11, 9),
            Cursor = new Cursor(StandardCursorType.Hand),
            Child = outputScroll,
        };
        ToolTip.SetTip(card, "点击复制译文");
        card.PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(card).Properties.IsLeftButtonPressed)
            {
                e.Handled = true;
                CopyOutput();
            }
        };
        return card;
    }

    private static Border MakeActionChip(string text, Color bg, Color fg, Action onClick)
    {
        var chip = new Border
        {
            CornerRadius = new CornerRadius(8),
            Background = new SolidColorBrush(bg),
            Padding = new Thickness(8, 3.5),
            Cursor = new Cursor(StandardCursorType.Hand),
            Child = new TextBlock
            {
                Text = text,
                FontFamily = WidgetHelper.AppleFont,
                FontSize = 11,
                FontWeight = FontWeight.SemiBold,
                Foreground = new SolidColorBrush(fg),
                VerticalAlignment = VerticalAlignment.Center,
            }
        };
        chip.PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(chip).Properties.IsLeftButtonPressed)
            {
                e.Handled = true;
                onClick();
            }
        };
        return chip;
    }

    private static string GetLangLabel(string code, bool compact)
    {
        foreach (var (c, shortLbl, fullLbl) in Languages)
        {
            if (string.Equals(c, code, StringComparison.OrdinalIgnoreCase))
                return compact ? shortLbl : fullLbl;
        }
        return code;
    }

    private void CycleLanguage(bool isSource)
    {
        int startIdx = isSource ? 0 : 1; // Target cannot be "auto"
        string cur = isSource ? model.SourceLanguage : model.TargetLanguage;
        int idx = startIdx;
        for (int i = startIdx; i < Languages.Length; i++)
        {
            if (string.Equals(Languages[i].Code, cur, StringComparison.OrdinalIgnoreCase))
            {
                idx = i + 1;
                break;
            }
        }
        if (idx >= Languages.Length) idx = startIdx;

        if (isSource) model.SourceLanguage = Languages[idx].Code;
        else model.TargetLanguage = Languages[idx].Code;

        SaveModel();
        RebuildLayout(force: true);
        if (!string.IsNullOrWhiteSpace(inputBox.Text))
            _ = RunTranslateAsync();
    }

    private void SwapLanguages()
    {
        string prevSrc = model.SourceLanguage;
        string prevDst = model.TargetLanguage;
        if (string.Equals(prevSrc, "auto", StringComparison.OrdinalIgnoreCase))
        {
            model.SourceLanguage = prevDst;
            model.TargetLanguage = string.Equals(prevDst, "zh", StringComparison.OrdinalIgnoreCase) ? "en" : "zh";
        }
        else
        {
            model.SourceLanguage = prevDst;
            model.TargetLanguage = prevSrc;
        }

        if (!string.IsNullOrWhiteSpace(currentOutput))
        {
            suppressInputEvent = true;
            inputBox.Text = currentOutput;
            suppressInputEvent = false;
        }

        SaveModel();
        RebuildLayout(force: true);
        if (!string.IsNullOrWhiteSpace(inputBox.Text))
            _ = RunTranslateAsync();
    }

    private void OnInputTextChanged(object? sender, TextChangedEventArgs e)
    {
        if (suppressInputEvent) return;
        debounceTimer.Stop();
        if (string.IsNullOrWhiteSpace(inputBox.Text))
        {
            translateCts?.Cancel();
            currentOutput = string.Empty;
            isTranslating = false;
            UpdateOutputVisual(lastAccent, lastInkSecondary);
            return;
        }
        if (model.AutoTranslate)
            debounceTimer.Start();
    }

    private void OnInputKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && !e.KeyModifiers.HasFlag(KeyModifiers.Shift))
        {
            e.Handled = true;
            debounceTimer.Stop();
            _ = RunTranslateAsync();
        }
    }

    private async Task RunTranslateAsync()
    {
        var text = inputBox.Text?.Trim();
        if (string.IsNullOrWhiteSpace(text)) return;

        translateCts?.Cancel();
        translateCts?.Dispose();
        var cts = new CancellationTokenSource();
        translateCts = cts;

        isTranslating = true;
        UpdateOutputVisual(lastAccent, lastInkSecondary);

        try
        {
            ApplyEngineConfig();
            var translated = await TranslationService.Instance.TranslateAsync(
                text, model.SourceLanguage, model.TargetLanguage, model.Engine, cts.Token);
            if (cts.IsCancellationRequested || disposed) return;

            currentOutput = translated?.Trim() ?? string.Empty;
            isTranslating = false;

            if (!string.IsNullOrWhiteSpace(currentOutput))
            {
                var pair = $"{GetLangLabel(model.SourceLanguage, true)}→{GetLangLabel(model.TargetLanguage, true)}";
                recentHistory.RemoveAll(h => string.Equals(h.Src, text, StringComparison.Ordinal));
                recentHistory.Insert(0, (text, currentOutput, pair));
                if (recentHistory.Count > 6) recentHistory.RemoveAt(recentHistory.Count - 1);
            }

            Dispatcher.UIThread.Post(() =>
            {
                if (disposed) return;
                UpdateOutputVisual(lastAccent, lastInkSecondary);
                RefreshHistoryStrip();
            });
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (cts.IsCancellationRequested || disposed) return;
            isTranslating = false;
            currentOutput = string.Empty;
            Dispatcher.UIThread.Post(() =>
            {
                outputText.Text = $"翻译失败：{ex.Message}";
                outputText.Opacity = 0.72;
            });
        }
    }

    private void UpdateOutputVisual(Color accent, Color inkSecondary)
    {
        if (isTranslating)
        {
            outputText.Text = "正在翻译...";
            outputText.Foreground = new SolidColorBrush(inkSecondary);
            outputText.Opacity = 0.85;
        }
        else if (!string.IsNullOrWhiteSpace(currentOutput))
        {
            outputText.Text = currentOutput;
            outputText.Foreground = new SolidColorBrush(accent);
            outputText.Opacity = 1.0;
        }
        else
        {
            outputText.Text = "译文将在此处显示";
            outputText.Foreground = new SolidColorBrush(inkSecondary);
            outputText.Opacity = 0.65;
        }
    }

    private void PasteAndTranslate()
    {
        var clip = ClipboardNative.ReadText();
        if (string.IsNullOrWhiteSpace(clip))
        {
            ShowTransientStatus("剪贴板为空");
            return;
        }
        suppressInputEvent = true;
        inputBox.Text = clip.Trim();
        suppressInputEvent = false;
        _ = RunTranslateAsync();
    }

    private void CopyOutput()
    {
        if (string.IsNullOrWhiteSpace(currentOutput)) return;
        ClipboardNative.SetText(currentOutput);
        ShowTransientStatus("已复制");
    }

    private void ClearAll()
    {
        translateCts?.Cancel();
        suppressInputEvent = true;
        inputBox.Text = string.Empty;
        suppressInputEvent = false;
        currentOutput = string.Empty;
        isTranslating = false;
        UpdateOutputVisual(lastAccent, lastInkSecondary);
        inputBox.Focus();
    }

    private void ShowTransientStatus(string msg)
    {
        currentStatus = msg;
        UpdateStatusVisual();
        toastTimer.Stop();
        toastTimer.Start();
    }

    private void UpdateStatusVisual()
    {
        statusBadge.Text = currentStatus;
        statusBadge.IsVisible = !string.IsNullOrWhiteSpace(currentStatus);
    }

    private void SaveModel()
    {
        if (widgetLayoutProvider == null) return;
        try
        {
            var current = widgetLayoutProvider.Get();
            using var doc = JsonDocument.Parse(JsonSerializer.Serialize(model));
            widgetLayoutProvider.Save(current with { Settings = doc.RootElement.Clone() });
        }
        catch { }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        debounceTimer.Stop();
        toastTimer.Stop();
        translateCts?.Cancel();
        translateCts?.Dispose();
    }
}
