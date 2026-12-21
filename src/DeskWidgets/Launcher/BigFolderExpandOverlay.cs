using System.Diagnostics;
using System.IO;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Folders.Services;
using DeskWidgets.Helpers;
using DeskWidgets.Models;

namespace DeskWidgets.Views;

/// <summary>
/// ≥60Hz (120Hz timer + Stopwatch) in-place smart expansion overlay for <see cref="BigFolderView"/>.
/// Detects available screen grid bounds (ignoring other desktop widgets so it expands cleanly over them),
/// automatically computes the optimal expansion size and direction so it never overflows the screen grid,
/// and smoothly morphs in-place from the widget's exact screen rect into a full macOS liquid-glass folder sheet.
/// </summary>
internal sealed class BigFolderExpandOverlay : Window
{
    private const double OpenDurationMs = 260.0;
    private const double CloseDurationMs = 200.0;
    private const double ScreenEdgeMarginDip = 16.0;

    private static BigFolderExpandOverlay? activeInstance;

    private readonly Rect originRect;
    private readonly Rect targetRect;
    private readonly double startRadius;
    private readonly double targetRadius;

    private readonly Canvas rootCanvas;
    private readonly Border morphCard;
    private readonly DockPanel contentDock;
    private readonly DispatcherTimer animTimer;
    private readonly Stopwatch animWatch = new();

    private bool isClosing;
    private bool animForward = true;

    public static void ShowInPlace(
        Window ownerWidgetWindow,
        Rect widgetRectInScreenDip,
        PixelRect screenWorkingAreaPx,
        double scaling,
        double widgetCornerRadius,
        BigFolderModel model,
        IReadOnlyList<string> paths,
        bool isDark,
        VisualMode visualMode)
    {
        if (activeInstance != null)
        {
            activeInstance.BeginSmoothClose();
            return;
        }

        double screenW = screenWorkingAreaPx.Width / Math.Max(0.5, scaling);
        double screenH = screenWorkingAreaPx.Height / Math.Max(0.5, scaling);

        var target = ComputeSmartExpandedRect(widgetRectInScreenDip, screenW, screenH, paths.Count, model);

        var overlay = new BigFolderExpandOverlay(
            screenWorkingAreaPx,
            screenW,
            screenH,
            widgetRectInScreenDip,
            target,
            widgetCornerRadius,
            model,
            paths,
            isDark,
            visualMode);

        activeInstance = overlay;
        overlay.Show();
        overlay.Activate();
    }

    /// <summary>
    /// Smartly determines the expanded card's size and position strictly inside the screen grid bounds,
    /// freely overlapping any neighboring desktop widgets while never overflowing screen edges.
    /// </summary>
    private static Rect ComputeSmartExpandedRect(
        Rect origin, double screenW, double screenH, int itemCount, BigFolderModel model)
    {
        double maxAllowedW = Math.Max(origin.Width, Math.Min(screenW - ScreenEdgeMarginDip * 2, screenW * 0.78));
        double maxAllowedH = Math.Max(origin.Height, Math.Min(screenH - ScreenEdgeMarginDip * 2, screenH * 0.78));

        double iconSize = Math.Clamp(model.ExpandedIconSize, 32, 68);
        double cellW = iconSize + 36;
        double cellH = iconSize + (model.ExpandedShowNames ? 42 : 18);
        double pad = 18;
        double headerH = 44;

        int count = Math.Max(1, itemCount);
        int idealCols = count switch
        {
            <= 4 => Math.Max(2, count),
            <= 9 => 3,
            <= 16 => 4,
            <= 25 => 5,
            _ => 6,
        };

        int maxFitCols = Math.Max(2, (int)Math.Floor((maxAllowedW - pad * 2) / cellW));
        int cols = Math.Clamp(idealCols, 2, maxFitCols);
        int rows = (int)Math.Ceiling((double)count / cols);

        double desiredW = Math.Clamp(cols * cellW + pad * 2 + 12, Math.Max(origin.Width + 40, 290), maxAllowedW);
        double desiredH = Math.Clamp(headerH + rows * cellH + pad * 2 + 10, Math.Max(origin.Height + 40, 230), maxAllowedH);

        // Smart expansion anchor: prefer expanding toward whichever side has more room inside screen bounds
        double spaceRight = screenW - ScreenEdgeMarginDip - origin.Right;
        double spaceLeft = origin.Left - ScreenEdgeMarginDip;
        double spaceBottom = screenH - ScreenEdgeMarginDip - origin.Bottom;
        double spaceTop = origin.Top - ScreenEdgeMarginDip;

        double targetX;
        if (spaceLeft < 40 && spaceRight >= desiredW - origin.Width)
            targetX = origin.Left; // anchored to left edge -> expand rightward
        else if (spaceRight < 40 && spaceLeft >= desiredW - origin.Width)
            targetX = origin.Right - desiredW; // anchored to right edge -> expand leftward
        else
            targetX = origin.Center.X - desiredW * 0.5; // centered expansion

        double targetY;
        if (spaceTop < 40 && spaceBottom >= desiredH - origin.Height)
            targetY = origin.Top; // anchored to top edge -> expand downward
        else if (spaceBottom < 40 && spaceTop >= desiredH - origin.Height)
            targetY = origin.Bottom - desiredH; // anchored to bottom edge -> expand upward
        else
            targetY = origin.Center.Y - desiredH * 0.5; // centered expansion

        // Hard clamp inside screen grid boundaries (never overflows screen)
        targetX = Math.Clamp(targetX, ScreenEdgeMarginDip, Math.Max(ScreenEdgeMarginDip, screenW - desiredW - ScreenEdgeMarginDip));
        targetY = Math.Clamp(targetY, ScreenEdgeMarginDip, Math.Max(ScreenEdgeMarginDip, screenH - desiredH - ScreenEdgeMarginDip));

        return new Rect(targetX, targetY, desiredW, desiredH);
    }

    private BigFolderExpandOverlay(
        PixelRect screenWorkingAreaPx,
        double screenW,
        double screenH,
        Rect originRect,
        Rect targetRect,
        double startRadius,
        BigFolderModel model,
        IReadOnlyList<string> paths,
        bool isDark,
        VisualMode visualMode)
    {
        this.originRect = originRect;
        this.targetRect = targetRect;
        this.startRadius = Math.Clamp(startRadius, 16, 32);
        this.targetRadius = 26.0;

        WindowDecorations = WindowDecorations.None;
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        CanResize = false;
        Topmost = true;

        Position = screenWorkingAreaPx.Position;
        Width = screenW;
        Height = screenH;

        Color cardBg = isDark
            ? Color.FromArgb(236, 28, 28, 32)
            : Color.FromArgb(242, 248, 248, 252);
        Color rimColor = isDark
            ? Color.FromArgb(72, 255, 255, 255)
            : Color.FromArgb(48, 0, 0, 0);
        Color inkPrimary = isDark ? Color.Parse("#F5F5F7") : Color.Parse("#1C1C1E");
        Color inkSecondary = isDark ? Color.Parse("#AEAEB2") : Color.Parse("#636366");
        Color hoverBg = isDark ? Color.FromArgb(44, 255, 255, 255) : Color.FromArgb(20, 0, 0, 0);

        // Header
        var titleBlock = new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(model.FolderName) ? "大文件夹" : model.FolderName,
            FontFamily = WidgetHelper.AppleFont,
            FontSize = 15,
            FontWeight = FontWeight.SemiBold,
            Foreground = new SolidColorBrush(inkPrimary),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };

        var countPill = new Border
        {
            CornerRadius = new CornerRadius(999),
            Padding = new Thickness(8, 2),
            Background = new SolidColorBrush(isDark ? Color.FromArgb(30, 255, 255, 255) : Color.FromArgb(16, 0, 0, 0)),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = $"{paths.Count} 项",
                FontFamily = WidgetHelper.AppleFont,
                FontSize = 11,
                FontWeight = FontWeight.Medium,
                Foreground = new SolidColorBrush(inkSecondary),
            }
        };

        var closeBtn = new Border
        {
            Width = 26,
            Height = 26,
            CornerRadius = new CornerRadius(13),
            Background = new SolidColorBrush(isDark ? Color.FromArgb(30, 255, 255, 255) : Color.FromArgb(16, 0, 0, 0)),
            Cursor = new Cursor(StandardCursorType.Hand),
            Child = new TextBlock
            {
                Text = "×",
                FontSize = 15,
                FontWeight = FontWeight.SemiBold,
                Foreground = new SolidColorBrush(inkSecondary),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, -1, 0, 0),
            }
        };
        closeBtn.PointerEntered += (_, _) => closeBtn.Background = new SolidColorBrush(hoverBg);
        closeBtn.PointerExited += (_, _) => closeBtn.Background = new SolidColorBrush(isDark ? Color.FromArgb(30, 255, 255, 255) : Color.FromArgb(16, 0, 0, 0));
        closeBtn.PointerPressed += (_, e) =>
        {
            e.Handled = true;
            BeginSmoothClose();
        };

        var headerLeft = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { titleBlock, countPill },
        };

        var headerGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            Margin = new Thickness(18, 14, 16, 10),
        };
        Grid.SetColumn(headerLeft, 0);
        Grid.SetColumn(closeBtn, 1);
        headerGrid.Children.Add(headerLeft);
        headerGrid.Children.Add(closeBtn);
        DockPanel.SetDock(headerGrid, Dock.Top);

        // Items grid
        double iconSize = Math.Clamp(model.ExpandedIconSize, 32, 68);
        double cellW = iconSize + 36;
        var wrap = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(14, 2, 14, 14),
        };

        foreach (var path in paths)
        {
            var bmp = FolderIconService.GetIcon(path);
            var trimmed = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var name = model.ExpandedHideExtensions && !Directory.Exists(path)
                ? Path.GetFileNameWithoutExtension(trimmed)
                : Path.GetFileName(trimmed);
            if (string.IsNullOrEmpty(name)) name = path;

            var tileStack = new StackPanel
            {
                Spacing = 6,
                HorizontalAlignment = HorizontalAlignment.Center,
            };
            if (bmp != null)
            {
                var expImg = new Image
                {
                    Source = bmp,
                    Width = iconSize,
                    Height = iconSize,
                    Stretch = Stretch.Uniform,
                    HorizontalAlignment = HorizontalAlignment.Center,
                };
                RenderOptions.SetBitmapInterpolationMode(expImg, BitmapInterpolationMode.HighQuality);
                tileStack.Children.Add(expImg);
            }
            if (model.ExpandedShowNames)
            {
                tileStack.Children.Add(new TextBlock
                {
                    Text = name,
                    FontFamily = WidgetHelper.AppleFont,
                    FontSize = 11.5,
                    Foreground = new SolidColorBrush(inkPrimary),
                    TextAlignment = TextAlignment.Center,
                    TextWrapping = TextWrapping.Wrap,
                    MaxLines = 2,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    MaxWidth = cellW - 8,
                    HorizontalAlignment = HorizontalAlignment.Center,
                });
            }

            var tile = new Border
            {
                Width = cellW,
                Padding = new Thickness(4, 8),
                CornerRadius = new CornerRadius(12),
                Background = Brushes.Transparent,
                Cursor = new Cursor(StandardCursorType.Hand),
                Child = tileStack,
            };
            ToolTip.SetTip(tile, path);
            tile.PointerEntered += (_, _) => tile.Background = new SolidColorBrush(hoverBg);
            tile.PointerExited += (_, _) => tile.Background = Brushes.Transparent;
            tile.PointerPressed += (_, e) =>
            {
                if (e.GetCurrentPoint(tile).Properties.IsLeftButtonPressed)
                {
                    e.Handled = true;
                    try { Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true }); } catch { }
                    BeginSmoothClose();
                }
            };
            wrap.Children.Add(tile);
        }

        var scroll = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = wrap,
        };

        contentDock = new DockPanel
        {
            Opacity = 0.0,
        };
        contentDock.Children.Add(headerGrid);
        contentDock.Children.Add(scroll);

        morphCard = new Border
        {
            Width = originRect.Width,
            Height = originRect.Height,
            CornerRadius = new CornerRadius(this.startRadius),
            Background = new SolidColorBrush(cardBg),
            BorderBrush = new SolidColorBrush(rimColor),
            BorderThickness = new Thickness(1),
            BoxShadow = new BoxShadows(new BoxShadow
            {
                Blur = 32,
                Spread = 0,
                OffsetX = 0,
                OffsetY = 12,
                Color = Color.FromArgb(isDark ? (byte)140 : (byte)64, 0, 0, 0),
            }),
            ClipToBounds = true,
            Child = contentDock,
        };
        Canvas.SetLeft(morphCard, originRect.X);
        Canvas.SetTop(morphCard, originRect.Y);

        // Clicking on card doesn't dismiss; clicking anywhere outside dismisses smoothly
        morphCard.PointerPressed += (_, e) => e.Handled = true;

        rootCanvas = new Canvas
        {
            Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)), // hit-testable transparent backdrop
        };
        rootCanvas.Children.Add(morphCard);
        rootCanvas.PointerPressed += (_, _) => BeginSmoothClose();

        Content = rootCanvas;

        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                BeginSmoothClose();
            }
        };
        Deactivated += (_, _) => BeginSmoothClose();
        Closed += (_, _) =>
        {
            animTimer?.Stop();
            if (ReferenceEquals(activeInstance, this))
                activeInstance = null;
        };

        // 120Hz (8ms) high-refresh-rate Stopwatch-driven smooth spring animation (≥60Hz guaranteed)
        animTimer = new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(8),
        };
        animTimer.Tick += OnAnimationTick;

        Opened += (_, _) =>
        {
            animForward = true;
            animWatch.Restart();
            animTimer.Start();
        };
    }

    private void BeginSmoothClose()
    {
        if (isClosing) return;
        isClosing = true;
        animForward = false;
        animWatch.Restart();
        if (!animTimer.IsEnabled)
            animTimer.Start();
    }

    private void OnAnimationTick(object? sender, EventArgs e)
    {
        double duration = animForward ? OpenDurationMs : CloseDurationMs;
        double rawT = Math.Clamp(animWatch.Elapsed.TotalMilliseconds / duration, 0.0, 1.0);

        // Apple-style smooth quintic/spring ease-out for opening, crisp cubic ease-in-out for closing
        double eased = animForward
            ? 1.0 - Math.Pow(1.0 - rawT, 4.0)
            : 1.0 - (1.0 - Math.Pow(1.0 - rawT, 3.0));

        double x = Lerp(originRect.X, targetRect.X, eased);
        double y = Lerp(originRect.Y, targetRect.Y, eased);
        double w = Math.Max(20, Lerp(originRect.Width, targetRect.Width, eased));
        double h = Math.Max(20, Lerp(originRect.Height, targetRect.Height, eased));
        double r = Lerp(startRadius, targetRadius, eased);

        Canvas.SetLeft(morphCard, x);
        Canvas.SetTop(morphCard, y);
        morphCard.Width = w;
        morphCard.Height = h;
        morphCard.CornerRadius = new CornerRadius(r);

        // Smooth content fade-in during open and quick fade-out during close
        contentDock.Opacity = animForward
            ? Math.Clamp((rawT - 0.12) / 0.65, 0.0, 1.0)
            : Math.Clamp(1.0 - rawT * 1.8, 0.0, 1.0);

        if (rawT >= 1.0)
        {
            animTimer.Stop();
            if (!animForward)
            {
                Close();
            }
        }
    }

    private static double Lerp(double a, double b, double t) => a + (b - a) * t;
}
