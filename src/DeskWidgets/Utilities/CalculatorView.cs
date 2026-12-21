using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using DeskCanvas.Core.Interfaces;
using DeskCanvas.Core.Models;
using DeskWidgets.Helpers;
using DeskWidgets.Models;
using CalculatorModel = DeskWidgets.Models.CalculatorModel;
using Tools.Models;
using Tools.Services;

namespace DeskWidgets.Views;

/// <summary>
/// macOS 27 Golden Gate Apple Calculator widget (2×2, 4×2, 4×4).
/// Iconic circular/pill tactile keypad with Apple Amber-Orange operators, live expression preview,
/// smart operator replacement, auto-closing parentheses, keyboard input, memory & angle toggles,
/// and persistent calculation history synced via <see cref="CalculatorStore"/>.
/// Clicking the card surface (outside the keys) or the "打开计算器" pill opens the stock Windows
/// Calculator app: the host maps <see cref="LinkedNativeAppId"/> ("windowscalc") to calc.exe for
/// locked-desktop clicks and stationary (non-drag) clicks.
/// </summary>
public sealed class CalculatorView : FixedWidgetBase<CalculatorModel>
{
    /// <summary>Host-linked native app: clicking the card surface opens the Windows Calculator.</summary>
    public override string? LinkedNativeAppId => "windowscalc";

    private static readonly (int Columns, int Rows)[] Spans = [(2, 2), (4, 2), (4, 4)];
    protected override IReadOnlyList<(int Columns, int Rows)> SupportedSpans => Spans;

    /// <summary>24×24 calculator glyph (rounded body, screen cutout, 2×3 keypad dots) filled EvenOdd so the cutouts show the pill colour.</summary>
    private static readonly Geometry CalculatorGlyphGeo = CreateCalculatorGlyphGeo();

    private enum KeyKind { Digit, Utility, Operator, Scientific }

    private CalculatorModel model { get => Model; set => Model = value; }
    private bool disposed => IsDisposed;
    private readonly IWidgetLayoutProvider? widgetLayoutProvider;
    private readonly Border rootCard;
    private readonly Grid layoutHost;
    private readonly TextBlock exprText;
    private readonly TextBlock resultText;
    private readonly TextBlock copyToast;
    private readonly DispatcherTimer toastTimer;

    private string expression = string.Empty;
    private string displayResult = "0";
    private bool justEvaluated;
    private bool hasError;
    private int lastBucket = -1;

    public CalculatorView() : this(new CalculatorModel(), null) { }

    public CalculatorView(IWidgetLayoutProvider widgetLayoutProvider)
        : this(new CalculatorModel(), widgetLayoutProvider) { }

    public CalculatorView(CalculatorModel model, IWidgetLayoutProvider? widgetLayoutProvider)
        : base(model)
    {
        this.widgetLayoutProvider = widgetLayoutProvider;
        ClipToBounds = true;
        Focusable = true;

        ApplyStoreConfig();
        expression = CalculatorStore.Instance.CurrentExpression;
        displayResult = string.IsNullOrWhiteSpace(CalculatorStore.Instance.CurrentResult)
            ? "0"
            : CalculatorStore.Instance.CurrentResult;

        exprText = new TextBlock
        {
            FontFamily = WidgetHelper.AppleFont,
            FontSize = 11.5,
            TextAlignment = TextAlignment.Right,
            TextTrimming = TextTrimming.CharacterEllipsis,
            HorizontalAlignment = HorizontalAlignment.Right,
        };

        resultText = new TextBlock
        {
            FontFamily = WidgetHelper.AppleFont,
            FontSize = 26,
            FontWeight = FontWeight.Light,
            TextAlignment = TextAlignment.Right,
            TextTrimming = TextTrimming.CharacterEllipsis,
            HorizontalAlignment = HorizontalAlignment.Right,
            Cursor = new Cursor(StandardCursorType.Hand),
        };
        ToolTip.SetTip(resultText, "点击复制计算结果");
        resultText.PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(resultText).Properties.IsLeftButtonPressed)
            {
                e.Handled = true;
                CopyResult();
            }
        };

        copyToast = new TextBlock
        {
            FontFamily = WidgetHelper.AppleFont,
            FontSize = 10,
            FontWeight = FontWeight.SemiBold,
            Text = "已复制",
            IsVisible = false,
            VerticalAlignment = VerticalAlignment.Center,
        };

        layoutHost = new Grid();
        rootCard = new Border
        {
            CornerRadius = new CornerRadius(22),
            ClipToBounds = true,
            Child = layoutHost,
        };
        Content = rootCard;

        toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.3) };
        toastTimer.Tick += (_, _) =>
        {
            toastTimer.Stop();
            copyToast.IsVisible = false;
        };

        CalculatorStore.Instance.StateChanged += OnStoreStateChanged;
        Loaded += (_, _) => RebuildLayout(force: true);
        SizeChanged += OnSizeChanged;
        KeyDown += OnCalculatorKeyDown;

        RebuildLayout(force: true);
    }

    public CalculatorView(IWidgetLayoutProvider widgetLayoutProvider, CalculatorModel model)
        : this(model, widgetLayoutProvider) { }

    protected override void OnThemeOrResourcesChanged()
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (!disposed) RebuildLayout(force: true);
        });
    }

    protected override void OnModelUpdated(CalculatorModel previous, CalculatorModel current, WidgetLayout layout)
    {
        ApplyStoreConfig();
        Dispatcher.UIThread.Post(() =>
        {
            if (!disposed) RebuildLayout(force: true);
        });
    }

    private void ApplyStoreConfig()
    {
        CalculatorStore.Instance.Configure(new Tools.Models.CalculatorModel(
            DecimalPlaces: model.DecimalPlaces,
            UseThousandsSeparator: model.UseThousandsSeparator,
            MaxHistoryItems: model.MaxHistoryItems,
            ClickHistoryToCopy: model.ClickHistoryToCopy,
            DefaultAngleMode: model.DefaultAngleMode));
    }

    private void OnStoreStateChanged()
    {
        if (disposed) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (!disposed && lastBucket >= 1)
                RebuildLayout(force: true);
        });
    }

    private void OnSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        int bucket = ComputeBucket();
        if (bucket != lastBucket)
            RebuildLayout(force: true);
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

        // Authentic Apple Calculator palette
        Color cardBg = mode == VisualMode.FullColor
            ? (isDark ? Color.FromRgb(22, 22, 24) : Color.FromRgb(245, 245, 247))
            : Colors.Transparent;
        Color inkPrimary = mode switch
        {
            VisualMode.Tinted => WidgetHelper.ResolveTintRole(this, WidgetHelper.TintRole.Primary, Colors.White),
            VisualMode.ClearDimmed => Colors.White,
            _ => isDark ? Colors.White : Color.FromRgb(20, 20, 24),
        };
        Color inkSecondary = mode switch
        {
            VisualMode.Tinted => WidgetHelper.WithAlpha(inkPrimary, 0.66),
            VisualMode.ClearDimmed => Color.FromArgb(180, 255, 255, 255),
            _ => isDark ? Color.FromRgb(152, 152, 157) : Color.FromRgb(110, 110, 115),
        };
        Color opBg = mode switch
        {
            VisualMode.Tinted => WidgetHelper.WithAlpha(inkPrimary, 0.34),
            VisualMode.ClearDimmed => Color.FromArgb(92, 255, 255, 255),
            _ => Color.FromRgb(255, 159, 10), // Apple Calculator signature amber-orange
        };
        Color digitBg = mode switch
        {
            VisualMode.Tinted => WidgetHelper.WithAlpha(inkPrimary, 0.12),
            VisualMode.ClearDimmed => Color.FromArgb(46, 255, 255, 255),
            _ => isDark ? Color.FromRgb(51, 51, 54) : Colors.White,
        };
        Color utilBg = mode switch
        {
            VisualMode.Tinted => WidgetHelper.WithAlpha(inkPrimary, 0.22),
            VisualMode.ClearDimmed => Color.FromArgb(74, 255, 255, 255),
            _ => isDark ? Color.FromRgb(92, 92, 96) : Color.FromRgb(218, 218, 224),
        };
        Color sciBg = mode switch
        {
            VisualMode.Tinted => WidgetHelper.WithAlpha(inkPrimary, 0.08),
            VisualMode.ClearDimmed => Color.FromArgb(32, 255, 255, 255),
            _ => isDark ? Color.FromRgb(36, 36, 40) : Color.FromRgb(234, 234, 240),
        };

        rootCard.CornerRadius = new CornerRadius(WidgetHelper.ResolveCardCornerRadius(this, 24.0));
        rootCard.Background = new SolidColorBrush(cardBg);
        rootCard.Padding = bucket == 0 ? new Thickness(10) : new Thickness(12);

        DetachReusableControls();
        layoutHost.Children.Clear();
        layoutHost.RowDefinitions.Clear();
        layoutHost.ColumnDefinitions.Clear();

        exprText.Foreground = new SolidColorBrush(inkSecondary);
        resultText.Foreground = new SolidColorBrush(hasError && mode == VisualMode.FullColor ? Color.Parse("#FF453A") : inkPrimary);
        copyToast.Foreground = new SolidColorBrush(mode == VisualMode.FullColor ? opBg : inkPrimary);
        UpdateDisplayText(bucket);

        var palette = (inkPrimary, inkSecondary, opBg, digitBg, utilBg, sciBg, isDark);
        if (bucket == 0) BuildCompact2x2(palette);
        else if (bucket == 1) BuildWide4x2(palette);
        else BuildLarge4x4(palette);
    }

    private void DetachReusableControls()
    {
        if (exprText.Parent is Panel p1) p1.Children.Remove(exprText);
        if (resultText.Parent is Panel p2) p2.Children.Remove(resultText);
        if (copyToast.Parent is Panel p3) p3.Children.Remove(copyToast);
    }

    private void BuildCompact2x2((Color Ink, Color Sub, Color Op, Color Digit, Color Util, Color Sci, bool Dark) p)
    {
        layoutHost.RowDefinitions = new RowDefinitions("Auto,*");
        layoutHost.RowSpacing = 6;

        var display = new StackPanel
        {
            Spacing = 0,
            Margin = new Thickness(4, 0, 4, 2),
            Children =
            {
                BuildCompactTopLine(p),
                resultText,
            }
        };
        Grid.SetRow(display, 0);
        layoutHost.Children.Add(display);

        var pad = BuildKeyGrid(
            [
                [("AC", "AC", KeyKind.Utility), ("⌫", "BS", KeyKind.Utility), ("%", "%", KeyKind.Utility), ("÷", "÷", KeyKind.Operator)],
                [("7", "7", KeyKind.Digit), ("8", "8", KeyKind.Digit), ("9", "9", KeyKind.Digit), ("×", "×", KeyKind.Operator)],
                [("4", "4", KeyKind.Digit), ("5", "5", KeyKind.Digit), ("6", "6", KeyKind.Digit), ("−", "−", KeyKind.Operator)],
                [("1", "1", KeyKind.Digit), ("2", "2", KeyKind.Digit), ("3", "3", KeyKind.Digit), ("+", "+", KeyKind.Operator)],
                [("±", "SIGN", KeyKind.Digit), ("0", "0", KeyKind.Digit), (".", ".", KeyKind.Digit), ("=", "=", KeyKind.Operator)],
            ],
            p,
            fontSize: 13.5,
            spacing: 4);
        Grid.SetRow(pad, 1);
        layoutHost.Children.Add(pad);
    }

    private void BuildWide4x2((Color Ink, Color Sub, Color Op, Color Digit, Color Util, Color Sci, bool Dark) p)
    {
        layoutHost.ColumnDefinitions = new ColumnDefinitions("1.05*,1.35*");
        layoutHost.ColumnSpacing = 10;

        // Left: Display + Angle badge + recent history
        var left = new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,Auto,*"),
            RowSpacing = 6,
        };

        var topMeta = new DockPanel();
        var metaLeft = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
        metaLeft.Children.Add(MakeMiniPill(CalculatorStore.Instance.IsDegrees ? "DEG" : "RAD", p.Sci, p.Sub, ToggleAngleMode));
        // Compact entry point to the native Windows Calculator (icon + short label; the 2×2 card uses the icon only).
        metaLeft.Children.Add(MakeOpenCalculatorButton(p.Util, p.Ink, "计算器"));
        DockPanel.SetDock(metaLeft, Dock.Left);
        topMeta.Children.Add(metaLeft);
        DockPanel.SetDock(copyToast, Dock.Right);
        topMeta.Children.Add(copyToast);
        Grid.SetRow(topMeta, 0);
        left.Children.Add(topMeta);

        var dispStack = new StackPanel
        {
            Spacing = 2,
            Margin = new Thickness(2, 2, 2, 4),
            Children = { exprText, resultText }
        };
        Grid.SetRow(dispStack, 1);
        left.Children.Add(dispStack);

        var histStack = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Bottom };
        var history = CalculatorStore.Instance.GetHistory().Take(3).ToList();
        foreach (var h in history)
        {
            var item = h;
            var row = new Border
            {
                CornerRadius = new CornerRadius(8),
                Background = new SolidColorBrush(p.Sci),
                Padding = new Thickness(8, 4),
                Cursor = new Cursor(StandardCursorType.Hand),
                Child = new DockPanel
                {
                    Children =
                    {
                        new TextBlock
                        {
                            Text = item.Result,
                            FontFamily = WidgetHelper.AppleFont,
                            FontSize = 11.5,
                            FontWeight = FontWeight.SemiBold,
                            Foreground = new SolidColorBrush(p.Ink),
                            [DockPanel.DockProperty] = Dock.Right,
                        },
                        new TextBlock
                        {
                            Text = item.Expression,
                            FontFamily = WidgetHelper.AppleFont,
                            FontSize = 10.5,
                            Foreground = new SolidColorBrush(p.Sub),
                            TextTrimming = TextTrimming.CharacterEllipsis,
                            Margin = new Thickness(0, 0, 6, 0),
                        }
                    }
                }
            };
            row.PointerPressed += (_, e) =>
            {
                if (e.GetCurrentPoint(row).Properties.IsLeftButtonPressed)
                {
                    // Mark handled like the keypad/pill buttons: a history tap must not bubble up
                    // to the host, where a stationary press counts as "open linked native app".
                    e.Handled = true;
                    if (model.ClickHistoryToCopy)
                    {
                        ClipboardNative.SetText(item.Result);
                        ShowCopyToast();
                    }
                    else
                    {
                        expression = CalculatorEngine.FormatRawNumber(item.NumericResult, model.DecimalPlaces);
                        displayResult = item.Result;
                        justEvaluated = true;
                        hasError = false;
                        UpdateDisplayText(1);
                    }
                }
            };
            histStack.Children.Add(row);
        }
        Grid.SetRow(histStack, 2);
        left.Children.Add(histStack);

        Grid.SetColumn(left, 0);
        layoutHost.Children.Add(left);

        // Right: Compact 5x4 keypad
        var pad = BuildKeyGrid(
            [
                [("7", "7", KeyKind.Digit), ("8", "8", KeyKind.Digit), ("9", "9", KeyKind.Digit), ("÷", "÷", KeyKind.Operator), ("AC", "AC", KeyKind.Utility)],
                [("4", "4", KeyKind.Digit), ("5", "5", KeyKind.Digit), ("6", "6", KeyKind.Digit), ("×", "×", KeyKind.Operator), ("⌫", "BS", KeyKind.Utility)],
                [("1", "1", KeyKind.Digit), ("2", "2", KeyKind.Digit), ("3", "3", KeyKind.Digit), ("−", "−", KeyKind.Operator), ("(", "(", KeyKind.Scientific)],
                [("0", "0", KeyKind.Digit), (".", ".", KeyKind.Digit), ("%", "%", KeyKind.Utility), ("+", "+", KeyKind.Operator), (")", ")", KeyKind.Scientific)],
                [("±", "SIGN", KeyKind.Scientific), ("π", "π", KeyKind.Scientific), ("√", "sqrt(", KeyKind.Scientific), ("Ans", "Ans", KeyKind.Scientific), ("=", "=", KeyKind.Operator)],
            ],
            p,
            fontSize: 13,
            spacing: 4);
        Grid.SetColumn(pad, 1);
        layoutHost.Children.Add(pad);
    }

    private void BuildLarge4x4((Color Ink, Color Sub, Color Op, Color Digit, Color Util, Color Sci, bool Dark) p)
    {
        layoutHost.RowDefinitions = new RowDefinitions("Auto,Auto,Auto,*");
        layoutHost.RowSpacing = 8;

        // Top controls: DEG/RAD + Memory + Copy toast
        var topRow = new DockPanel();
        var leftPills = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        leftPills.Children.Add(MakeMiniPill(CalculatorStore.Instance.IsDegrees ? "DEG" : "RAD", p.Sci, p.Ink, ToggleAngleMode));
        leftPills.Children.Add(MakeMiniPill("M+", p.Sci, p.Sub, () =>
        {
            if (TryGetCurrentNumeric(out var v)) CalculatorStore.Instance.MemoryAdd(v);
        }));
        leftPills.Children.Add(MakeMiniPill("MR", p.Sci, p.Sub, () =>
        {
            if (CalculatorStore.Instance.TopMemory is { } m)
                AppendToken(CalculatorEngine.FormatRawNumber(m, model.DecimalPlaces));
        }));
        leftPills.Children.Add(MakeMiniPill("MC", p.Sci, p.Sub, () => CalculatorStore.Instance.MemoryClear()));
        DockPanel.SetDock(leftPills, Dock.Left);
        topRow.Children.Add(leftPills);

        DockPanel.SetDock(copyToast, Dock.Right);
        topRow.Children.Add(copyToast);

        // Top-right entry point to the native Windows Calculator, on the same row as DEG/M+/MR/MC.
        var openCalcBtn = MakeOpenCalculatorButton(p.Util, p.Ink, "打开计算器");
        DockPanel.SetDock(openCalcBtn, Dock.Right);
        topRow.Children.Add(openCalcBtn);
        Grid.SetRow(topRow, 0);
        layoutHost.Children.Add(topRow);

        // Display
        var disp = new StackPanel
        {
            Spacing = 2,
            Margin = new Thickness(4, 2, 4, 2),
            Children = { exprText, resultText }
        };
        Grid.SetRow(disp, 1);
        layoutHost.Children.Add(disp);

        // Horizontal recent history strip
        var histRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        foreach (var h in CalculatorStore.Instance.GetHistory().Take(3))
        {
            var item = h;
            histRow.Children.Add(MakeMiniPill($"{item.Expression} = {item.Result}", p.Sci, p.Sub, () =>
            {
                if (model.ClickHistoryToCopy)
                {
                    ClipboardNative.SetText(item.Result);
                    ShowCopyToast();
                }
                else
                {
                    expression = CalculatorEngine.FormatRawNumber(item.NumericResult, model.DecimalPlaces);
                    displayResult = item.Result;
                    justEvaluated = true;
                    hasError = false;
                    UpdateDisplayText(2);
                }
            }));
        }
        Grid.SetRow(histRow, 2);
        layoutHost.Children.Add(histRow);

        // Full 5x7 Scientific + Standard Apple keypad
        var pad = BuildKeyGrid(
            [
                [("sin", "sin(", KeyKind.Scientific), ("cos", "cos(", KeyKind.Scientific), ("tan", "tan(", KeyKind.Scientific), ("ln", "ln(", KeyKind.Scientific), ("log", "log(", KeyKind.Scientific)],
                [("(", "(", KeyKind.Scientific), (")", ")", KeyKind.Scientific), ("x²", "^2", KeyKind.Scientific), ("√", "sqrt(", KeyKind.Scientific), ("^", "^", KeyKind.Scientific)],
                [("AC", "AC", KeyKind.Utility), ("⌫", "BS", KeyKind.Utility), ("%", "%", KeyKind.Utility), ("π", "π", KeyKind.Scientific), ("÷", "÷", KeyKind.Operator)],
                [("7", "7", KeyKind.Digit), ("8", "8", KeyKind.Digit), ("9", "9", KeyKind.Digit), ("Ans", "Ans", KeyKind.Scientific), ("×", "×", KeyKind.Operator)],
                [("4", "4", KeyKind.Digit), ("5", "5", KeyKind.Digit), ("6", "6", KeyKind.Digit), ("e", "e", KeyKind.Scientific), ("−", "−", KeyKind.Operator)],
                [("1", "1", KeyKind.Digit), ("2", "2", KeyKind.Digit), ("3", "3", KeyKind.Digit), ("!", "!", KeyKind.Scientific), ("+", "+", KeyKind.Operator)],
                [("±", "SIGN", KeyKind.Digit), ("0", "0", KeyKind.Digit), (".", ".", KeyKind.Digit), ("1/x", "1/(", KeyKind.Scientific), ("=", "=", KeyKind.Operator)],
            ],
            p,
            fontSize: 13.5,
            spacing: 5);
        Grid.SetRow(pad, 3);
        layoutHost.Children.Add(pad);
    }

    private Grid BuildKeyGrid(
        (string Label, string Action, KeyKind Kind)[][] rows,
        (Color Ink, Color Sub, Color Op, Color Digit, Color Util, Color Sci, bool Dark) p,
        double fontSize,
        double spacing)
    {
        var grid = new Grid
        {
            RowSpacing = spacing,
            ColumnSpacing = spacing,
        };
        int rCount = rows.Length;
        int cCount = rows[0].Length;
        for (int r = 0; r < rCount; r++) grid.RowDefinitions.Add(new RowDefinition(GridLength.Star));
        for (int c = 0; c < cCount; c++) grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));

        for (int r = 0; r < rCount; r++)
        {
            for (int c = 0; c < rows[r].Length; c++)
            {
                var (label, action, kind) = rows[r][c];
                Color bg = kind switch
                {
                    KeyKind.Operator => p.Op,
                    KeyKind.Utility => p.Util,
                    KeyKind.Scientific => p.Sci,
                    _ => p.Digit,
                };
                bool isFullColorOp = p.Op.A == 255 && p.Op.R == 255 && p.Op.G == 159 && p.Op.B == 10;
                Color fg = kind switch
                {
                    KeyKind.Operator => isFullColorOp ? Colors.White : p.Ink,
                    KeyKind.Utility => isFullColorOp ? (p.Dark ? Colors.White : Color.FromRgb(24, 24, 28)) : p.Ink,
                    _ => p.Ink,
                };
                Color hoverBg = kind == KeyKind.Operator && isFullColorOp
                    ? Color.FromRgb(255, 185, 64)
                    : WidgetHelper.WithAlpha(p.Ink, kind == KeyKind.Operator ? 0.42 : 0.22);

                var btn = new Border
                {
                    CornerRadius = new CornerRadius(11),
                    Background = new SolidColorBrush(bg),
                    Cursor = new Cursor(StandardCursorType.Hand),
                    Child = new TextBlock
                    {
                        Text = label,
                        FontFamily = WidgetHelper.AppleFont,
                        FontSize = label.Length > 2 ? Math.Max(10.5, fontSize - 2.5) : fontSize,
                        FontWeight = kind == KeyKind.Operator ? FontWeight.SemiBold : FontWeight.Medium,
                        Foreground = new SolidColorBrush(fg),
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center,
                    }
                };
                btn.PointerEntered += (_, _) => btn.Background = new SolidColorBrush(hoverBg);
                btn.PointerExited += (_, _) => btn.Background = new SolidColorBrush(bg);
                var act = action;
                btn.PointerPressed += (_, e) =>
                {
                    if (e.GetCurrentPoint(btn).Properties.IsLeftButtonPressed)
                    {
                        e.Handled = true;
                        Focus();
                        HandleAction(act);
                    }
                };
                Grid.SetRow(btn, r);
                Grid.SetColumn(btn, c);
                grid.Children.Add(btn);
            }
        }
        return grid;
    }

    private static Border MakeMiniPill(string text, Color bg, Color fg, Action onClick)
    {
        var pill = new Border
        {
            CornerRadius = new CornerRadius(7),
            Background = new SolidColorBrush(bg),
            Padding = new Thickness(7, 2.5),
            Cursor = new Cursor(StandardCursorType.Hand),
            Child = new TextBlock
            {
                Text = text,
                FontFamily = WidgetHelper.AppleFont,
                FontSize = 10.5,
                FontWeight = FontWeight.Medium,
                Foreground = new SolidColorBrush(fg),
                MaxWidth = 115,
                TextTrimming = TextTrimming.CharacterEllipsis,
            }
        };
        pill.PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(pill).Properties.IsLeftButtonPressed)
            {
                e.Handled = true;
                onClick();
            }
        };
        return pill;
    }

    /// <summary>2×2 top line: icon-only "open Windows Calculator" pill on the right, copy toast on the left, expression fills the middle.</summary>
    private DockPanel BuildCompactTopLine((Color Ink, Color Sub, Color Op, Color Digit, Color Util, Color Sci, bool Dark) p)
    {
        var openCalcBtn = MakeOpenCalculatorButton(p.Util, p.Ink, label: null);
        DockPanel.SetDock(openCalcBtn, Dock.Right);
        return new DockPanel
        {
            Children = { openCalcBtn, copyToast, exprText }
        };
    }

    /// <summary>
    /// Pill-styled button that launches the native Windows Calculator. <paramref name="label"/>
    /// null/empty renders the vector glyph only (compact 2×2); otherwise glyph + short text.
    /// </summary>
    private static Border MakeOpenCalculatorButton(Color bg, Color fg, string? label)
    {
        bool iconOnly = string.IsNullOrEmpty(label);
        var content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            VerticalAlignment = VerticalAlignment.Center,
        };
        // Fully qualified: System.IO.Path is an implicit global using in this project.
        content.Children.Add(new Avalonia.Controls.Shapes.Path
        {
            Data = CalculatorGlyphGeo,
            Fill = new SolidColorBrush(fg),
            Width = 12,
            Height = 12,
            Stretch = Stretch.Uniform,
            VerticalAlignment = VerticalAlignment.Center,
        });
        if (!iconOnly)
        {
            content.Children.Add(new TextBlock
            {
                Text = label,
                FontFamily = WidgetHelper.AppleFont,
                FontSize = 10.5,
                FontWeight = FontWeight.Medium,
                Foreground = new SolidColorBrush(fg),
                VerticalAlignment = VerticalAlignment.Center,
            });
        }

        var btn = new Border
        {
            CornerRadius = new CornerRadius(7),
            Background = new SolidColorBrush(bg),
            Padding = iconOnly ? new Thickness(5, 2) : new Thickness(7, 2.5),
            Cursor = new Cursor(StandardCursorType.Hand),
            Child = content,
        };
        ToolTip.SetTip(btn, "打开 Windows 计算器");
        btn.PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(btn).Properties.IsLeftButtonPressed)
            {
                e.Handled = true;
                OpenWindowsCalculator();
            }
        };
        return btn;
    }

    private static Geometry CreateCalculatorGlyphGeo()
    {
        // EvenOdd fill turns the screen and keypad figures into cutouts, so the glyph reads on any pill colour.
        var group = new GeometryGroup { FillRule = FillRule.EvenOdd };
        group.Children.Add(StreamGeometry.Parse(
            "M 5 2 H 19 C 20.1 2 21 2.9 21 4 V 20 C 21 21.1 20.1 22 19 22 H 5 C 3.9 22 3 21.1 3 20 V 4 C 3 2.9 3.9 2 5 2 Z"));
        group.Children.Add(StreamGeometry.Parse("M 6.8 5.6 H 17.2 V 9.4 H 6.8 Z"));
        group.Children.Add(StreamGeometry.Parse("M 6.75 12.6 A 1.25 1.25 0 1 1 9.25 12.6 A 1.25 1.25 0 1 1 6.75 12.6 Z"));
        group.Children.Add(StreamGeometry.Parse("M 10.75 12.6 A 1.25 1.25 0 1 1 13.25 12.6 A 1.25 1.25 0 1 1 10.75 12.6 Z"));
        group.Children.Add(StreamGeometry.Parse("M 14.75 12.6 A 1.25 1.25 0 1 1 17.25 12.6 A 1.25 1.25 0 1 1 14.75 12.6 Z"));
        group.Children.Add(StreamGeometry.Parse("M 6.75 17 A 1.25 1.25 0 1 1 9.25 17 A 1.25 1.25 0 1 1 6.75 17 Z"));
        group.Children.Add(StreamGeometry.Parse("M 10.75 17 A 1.25 1.25 0 1 1 13.25 17 A 1.25 1.25 0 1 1 10.75 17 Z"));
        group.Children.Add(StreamGeometry.Parse("M 14.75 17 A 1.25 1.25 0 1 1 17.25 17 A 1.25 1.25 0 1 1 14.75 17 Z"));
        return group;
    }

    /// <summary>
    /// Launches the stock Windows Calculator: calc.exe first, the ms-calculator: protocol as a
    /// fallback. Best-effort — a launch failure must never crash the widget.
    /// </summary>
    private static void OpenWindowsCalculator()
    {
        try
        {
            Process.Start(new ProcessStartInfo("calc.exe") { UseShellExecute = true });
        }
        catch
        {
            try
            {
                Process.Start(new ProcessStartInfo("ms-calculator:") { UseShellExecute = true });
            }
            catch
            {
                // No calculator to launch on this machine — nothing sensible left to do.
            }
        }
    }

    private void ToggleAngleMode()
    {
        CalculatorStore.Instance.SetAngleMode(!CalculatorStore.Instance.IsDegrees);
        TryLivePreview();
        RebuildLayout(force: true);
    }

    private void HandleAction(string action)
    {
        switch (action)
        {
            case "AC":
                expression = string.Empty;
                displayResult = "0";
                justEvaluated = false;
                hasError = false;
                CalculatorStore.Instance.UpdateLiveSession(expression, displayResult);
                UpdateDisplayText(lastBucket);
                break;

            case "BS":
                if (justEvaluated || hasError)
                {
                    expression = string.Empty;
                    displayResult = "0";
                    justEvaluated = false;
                    hasError = false;
                }
                else if (expression.Length > 0)
                {
                    expression = expression[..^1];
                    if (expression.Length == 0) displayResult = "0";
                    else TryLivePreview();
                }
                UpdateDisplayText(lastBucket);
                break;

            case "SIGN":
                if (string.IsNullOrEmpty(expression))
                {
                    expression = "-";
                }
                else if (expression.StartsWith("-"))
                {
                    expression = expression[1..];
                }
                else
                {
                    expression = "-" + expression;
                }
                justEvaluated = false;
                hasError = false;
                TryLivePreview();
                UpdateDisplayText(lastBucket);
                break;

            case "=":
                EvaluateAndCommit();
                break;

            default:
                AppendToken(action);
                break;
        }
    }

    private static bool IsBinaryOp(string s) => s is "+" or "−" or "-" or "×" or "*" or "÷" or "/" or "^";

    private void AppendToken(string token)
    {
        if (hasError)
        {
            expression = string.Empty;
            hasError = false;
        }

        if (justEvaluated)
        {
            if (IsBinaryOp(token) || token is "%" or "^2" or "!")
            {
                expression = CalculatorEngine.FormatRawNumber(CalculatorStore.Instance.LastAns, model.DecimalPlaces);
            }
            else
            {
                expression = string.Empty;
            }
            justEvaluated = false;
        }

        // Replace trailing binary operator cleanly (prevent "5+×")
        if (IsBinaryOp(token) && expression.Length > 0 && IsBinaryOp(expression[^1].ToString()))
        {
            expression = expression[..^1] + token;
        }
        else if (token == "." && (expression.Length == 0 || !char.IsDigit(expression[^1])))
        {
            expression += "0.";
        }
        else
        {
            expression += token;
        }

        TryLivePreview();
        UpdateDisplayText(lastBucket);
    }

    private string AutoCloseParens(string expr)
    {
        int open = 0;
        foreach (char c in expr)
        {
            if (c == '(') open++;
            else if (c == ')') open = Math.Max(0, open - 1);
        }
        return open > 0 ? expr + new string(')', open) : expr;
    }

    private void TryLivePreview()
    {
        if (string.IsNullOrWhiteSpace(expression))
        {
            displayResult = "0";
            return;
        }
        var candidate = AutoCloseParens(expression);
        if (CalculatorEngine.TryEvaluate(candidate, CalculatorStore.Instance.IsDegrees, CalculatorStore.Instance.LastAns, out var val, out _))
        {
            displayResult = CalculatorEngine.FormatNumber(val, model.DecimalPlaces, model.UseThousandsSeparator);
            CalculatorStore.Instance.UpdateLiveSession(expression, displayResult);
        }
    }

    private void EvaluateAndCommit()
    {
        if (string.IsNullOrWhiteSpace(expression)) return;
        var candidate = AutoCloseParens(expression);
        if (CalculatorEngine.TryEvaluate(candidate, CalculatorStore.Instance.IsDegrees, CalculatorStore.Instance.LastAns, out var val, out var err))
        {
            var item = CalculatorStore.Instance.CommitCalculation(candidate, val);
            expression = candidate;
            displayResult = item.Result;
            justEvaluated = true;
            hasError = false;
            UpdateDisplayText(lastBucket);
            if (lastBucket >= 1) RebuildLayout(force: true);
        }
        else
        {
            hasError = true;
            displayResult = err ?? "错误";
            UpdateDisplayText(lastBucket);
        }
    }

    private bool TryGetCurrentNumeric(out double value)
    {
        if (justEvaluated)
        {
            value = CalculatorStore.Instance.LastAns;
            return true;
        }
        if (!string.IsNullOrWhiteSpace(expression)
            && CalculatorEngine.TryEvaluate(AutoCloseParens(expression), CalculatorStore.Instance.IsDegrees, CalculatorStore.Instance.LastAns, out value, out _))
        {
            return true;
        }
        return double.TryParse(displayResult.Replace(",", ""), NumberStyles.Float, CultureInfo.InvariantCulture, out value);
    }

    private void UpdateDisplayText(int bucket)
    {
        exprText.Text = string.IsNullOrEmpty(expression) ? " " : expression;
        resultText.Text = displayResult;
        int len = displayResult.Length;
        double baseSize = bucket == 0 ? 24 : (bucket == 1 ? 28 : 34);
        resultText.FontSize = len > 14 ? baseSize * 0.62
            : len > 10 ? baseSize * 0.78
            : baseSize;
        if (hasError)
            resultText.Foreground = new SolidColorBrush(Color.Parse("#FF453A"));
    }

    private void CopyResult()
    {
        if (string.IsNullOrWhiteSpace(displayResult) || hasError) return;
        ClipboardNative.SetText(displayResult);
        ShowCopyToast();
    }

    private void ShowCopyToast()
    {
        copyToast.IsVisible = true;
        toastTimer.Stop();
        toastTimer.Start();
    }

    private void OnCalculatorKeyDown(object? sender, KeyEventArgs e)
    {
        string? tok = e.Key switch
        {
            Key.D0 or Key.NumPad0 => "0",
            Key.D1 or Key.NumPad1 => "1",
            Key.D2 or Key.NumPad2 => "2",
            Key.D3 or Key.NumPad3 => "3",
            Key.D4 or Key.NumPad4 => "4",
            Key.D5 or Key.NumPad5 => e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? "%" : "5",
            Key.D6 or Key.NumPad6 => e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? "^" : "6",
            Key.D7 or Key.NumPad7 => "7",
            Key.D8 or Key.NumPad8 => e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? "×" : "8",
            Key.D9 or Key.NumPad9 => e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? "(" : "9",
            Key.OemPlus or Key.Add => e.KeyModifiers.HasFlag(KeyModifiers.Shift) || e.Key == Key.Add ? "+" : "=",
            Key.OemMinus or Key.Subtract => "−",
            Key.Multiply => "×",
            Key.OemQuestion or Key.Divide => "÷",
            Key.OemPeriod or Key.Decimal => ".",
            Key.Enter => "=",
            Key.Back => "BS",
            Key.Escape or Key.Delete => "AC",
            _ => null,
        };
        if (tok != null)
        {
            e.Handled = true;
            HandleAction(tok);
        }
    }

    protected override void OnDispose()
    {
        toastTimer.Stop();
        CalculatorStore.Instance.StateChanged -= OnStoreStateChanged;
    }
}
