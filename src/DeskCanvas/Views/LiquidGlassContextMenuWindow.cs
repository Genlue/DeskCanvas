using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using DeskCanvas.Core.Models.Settings;
using DeskCanvas.Services;
using DeskCanvas.Services.GlassCapture;
using DeskCanvas.Views.Controls;
using SkiaSharp;
using Grid = Avalonia.Controls.Grid;

namespace DeskCanvas.Views;

/// <summary>
/// Pre-warmed, reusable, in-process macOS 26/27 Liquid Glass widget context menu.
/// Renders as a special Liquid Glass widget surface using the user's live widget Liquid Glass
/// optical parameters (<see cref="LiquidGlassSurface"/> + live screen sampling) and stays
/// warm in memory (<see cref="Window.Hide"/> instead of closing) for near-instantaneous (~5-10ms)
/// right-click opening.
/// </summary>
public sealed class LiquidGlassContextMenuWindow : Window
{
    private const double MenuWidth = 212;
    private const double MenuCornerRadius = 18;
    private const int DismissGraceMs = 140;

    private static LiquidGlassContextMenuWindow? instance;

    private readonly LiquidGlassSurface glassSurface;
    private readonly Border backdropTint;
    private readonly StackPanel itemsHost;
    private readonly Border rootBorder;

    private Widget? targetWidget;
    private long lastShownTick;
    private bool allowClose;

    private LiquidGlassContextMenuWindow()
    {
        Title = string.Empty;
        Width = MenuWidth;
        MinWidth = MenuWidth;
        MaxWidth = MenuWidth;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        ShowInTaskbar = false;
        Topmost = true;
        ShowActivated = true;
        WindowDecorations = WindowDecorations.None;
        Background = Brushes.Transparent;
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent];

        glassSurface = new LiquidGlassSurface
        {
            CornerRadius = new CornerRadius(MenuCornerRadius),
            IsHitTestVisible = false,
        };

        backdropTint = new Border
        {
            CornerRadius = new CornerRadius(MenuCornerRadius),
            IsHitTestVisible = false,
        };

        itemsHost = new StackPanel
        {
            Orientation = Orientation.Vertical,
            Spacing = 1,
            Margin = new Thickness(6, 7, 6, 7),
        };

        var rootGrid = new Grid();
        rootGrid.Children.Add(glassSurface);
        rootGrid.Children.Add(backdropTint);
        rootGrid.Children.Add(itemsHost);

        rootBorder = new Border
        {
            CornerRadius = new CornerRadius(MenuCornerRadius),
            ClipToBounds = true,
            Child = rootGrid,
        };

        Content = rootBorder;

        Deactivated += OnWindowDeactivated;
        KeyDown += OnWindowKeyDown;
        Opened += (_, _) => ApplyNativeRoundedClip();
        SizeChanged += (_, _) => ApplyNativeRoundedClip();
        Closing += (_, e) =>
        {
            if (!allowClose)
            {
                e.Cancel = true;
                Dismiss();
            }
        };
    }

    public static void ShowForWidget(Widget widget, PixelPoint? screenAnchor = null)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => ShowForWidget(widget, screenAnchor));
            return;
        }

        instance ??= new LiquidGlassContextMenuWindow();
        instance.OpenFor(widget, screenAnchor);
    }

    public static void DismissIfOpen()
    {
        if (instance is { IsVisible: true })
        {
            instance.Dismiss();
        }
    }

    public static void Shutdown()
    {
        if (instance is null) return;
        instance.glassSurface.SetFrozenBackdrop(null);
        instance.allowClose = true;
        instance.Close();
        instance = null;
    }

    private void OpenFor(Widget widget, PixelPoint? screenAnchor)
    {
        targetWidget = widget;
        var variant = widget.ActualThemeVariant;
        RequestedThemeVariant = variant;
        var isDark = variant == ThemeVariant.Dark;

        // Inherit the widget's live Liquid Glass optical parameters directly.
        var material = widget.GetContextMenuGlassMaterial();
        glassSurface.Material = material;

        var palette = WallpaperThemeService.LatestPalette;
        var (adaptiveInk, _, _) = ThemeResourceHelper.ComputeAdaptiveGlassInk(palette, isDark);
        // Keep menu text crisp near-pure white (only a 15% whisper of adaptive tint)
        var primaryInk = Color.FromArgb(
            255,
            (byte)Math.Clamp((int)Math.Round(255 * 0.85 + adaptiveInk.R * 0.15), 0, 255),
            (byte)Math.Clamp((int)Math.Round(255 * 0.85 + adaptiveInk.G * 0.15), 0, 255),
            (byte)Math.Clamp((int)Math.Round(255 * 0.85 + adaptiveInk.B * 0.15), 0, 255));

        // Higher-opacity readability veil matching max-Clarity Liquid Glass menu
        var scrimR = (byte)Math.Clamp((int)Math.Round(18 * 0.82 + palette.DominantColor.R * 0.18), 0, 255);
        var scrimG = (byte)Math.Clamp((int)Math.Round(20 * 0.82 + palette.DominantColor.G * 0.18), 0, 255);
        var scrimB = (byte)Math.Clamp((int)Math.Round(26 * 0.82 + palette.DominantColor.B * 0.18), 0, 255);
        backdropTint.Background = new SolidColorBrush(
            Color.FromArgb(isDark ? (byte)86 : (byte)72, scrimR, scrimG, scrimB));
        backdropTint.BorderBrush = new SolidColorBrush(
            Color.FromArgb(isDark ? (byte)72 : (byte)86, primaryInk.R, primaryInk.G, primaryInk.B));
        backdropTint.BorderThickness = new Thickness(1);

        BuildMenuItems(widget, primaryInk);

        // Measure desired height before positioning so we can clamp cleanly to the screen work area.
        Measure(new Size(MenuWidth, double.PositiveInfinity));
        var desiredHeight = Math.Max(120, DesiredSize.Height);
        var scaling = widget.OwningScreen?.Scaling ?? (widget.DesktopScaling > 0 ? widget.DesktopScaling : 1.0);

        var anchor = screenAnchor ?? GetCursorScreenPoint();
        var menuWidthPx = (int)Math.Ceiling(MenuWidth * scaling);
        var menuHeightPx = (int)Math.Ceiling(desiredHeight * scaling);

        var screen = Screens.ScreenFromPoint(anchor) ?? widget.OwningScreen ?? Screens.Primary;
        var posX = anchor.X + 2;
        var posY = anchor.Y + 2;
        if (screen != null)
        {
            var area = screen.WorkingArea;
            if (posX + menuWidthPx > area.Right - 8)
                posX = Math.Max(area.X + 8, anchor.X - menuWidthPx - 2);
            if (posY + menuHeightPx > area.Bottom - 8)
                posY = Math.Max(area.Y + 8, area.Bottom - menuHeightPx - 8);
            posX = Math.Clamp(posX, area.X + 4, Math.Max(area.X + 4, area.Right - menuWidthPx - 4));
            posY = Math.Clamp(posY, area.Y + 4, Math.Max(area.Y + 4, area.Bottom - menuHeightPx - 4));
        }

        // If the menu was already open (e.g. right-clicking another widget directly), hide it first
        // and wait one DWM frame so the pre-show BitBlt captures the real desktop/widgets underneath
        // without ever applying WDA_EXCLUDEFROMCAPTURE (which hides the menu from screen recorders).
        if (IsVisible)
        {
            Hide();
            if (OperatingSystem.IsWindows())
            {
                try { _ = DwmFlush(); } catch { }
            }
        }

        var marginPx = (int)Math.Ceiling(LiquidGlassSettings.SamplingMarginDips * scaling);
        var captureRect = CaptureRect.FromSize(
            posX - marginPx,
            posY - marginPx,
            menuWidthPx + marginPx * 2,
            menuHeightPx + marginPx * 2);

        WallpaperSnapshot? frozenBackdrop = null;
        try
        {
            var captured = DesktopCapturer.CaptureScreenRegionCapturable(captureRect);
            if (captured is { } frame)
            {
                frozenBackdrop = WallpaperSnapshot.FromBitmap(
                    null,
                    new SKColor(32, 38, 48),
                    frame.Bitmap,
                    live: true,
                    regionX: frame.OriginX,
                    regionY: frame.OriginY,
                    pooled: false);
            }
        }
        catch
        {
            // Wallpaper fallback inside LiquidGlassSurface handles any capture failure seamlessly.
        }
        glassSurface.SetFrozenBackdrop(frozenBackdrop);

        Position = new PixelPoint(posX, posY);
        lastShownTick = Environment.TickCount64;

        Show();
        Activate();
        ApplyNativeRoundedClip();
        glassSurface.RequestRender(immediate: true);
    }

    private void BuildMenuItems(Widget widget, Color primaryInk)
    {
        itemsHost.Children.Clear();

        // Luminous white subtly tinted toward the desktop wallpaper's dominant hue
        // (matches DeskCanvas Clear/Dimmed Liquid Glass adaptive ink).
        var primaryBrush = new SolidColorBrush(primaryInk);
        var mutedBrush = new SolidColorBrush(Color.FromArgb(208, primaryInk.R, primaryInk.G, primaryInk.B));
        var dividerBrush = new SolidColorBrush(Color.FromArgb(52, primaryInk.R, primaryInk.G, primaryInk.B));
        var hoverBrush = new SolidColorBrush(Color.FromArgb(42, primaryInk.R, primaryInk.G, primaryInk.B));
        var pressBrush = new SolidColorBrush(Color.FromArgb(68, primaryInk.R, primaryInk.G, primaryInk.B));

        // 1. Edit widget section (matches macOS 26/27: 编辑“组件名”…)
        // Always shown for every widget: EditWidget() opens the GlassShell per-widget settings view
        // (even for widgets whose legacy native editWidgetWindow is null, such as MacOSWidgets).
        if (widget.IsStackWidget)
        {
            if (widget.CanEditStackedWidgetChild)
            {
                itemsHost.Children.Add(CreateMenuRow(
                    $"编辑“{widget.CurrentStackedChildTitle}”…",
                    checkedMark: false,
                    primaryBrush, hoverBrush, pressBrush,
                    () => widget.EditCurrentStackedWidget()));
            }
            itemsHost.Children.Add(CreateMenuRow(
                "编辑重叠组件…",
                checkedMark: false,
                primaryBrush, hoverBrush, pressBrush,
                () => widget.EditWidget()));
        }
        else
        {
            itemsHost.Children.Add(CreateMenuRow(
                $"编辑“{widget.LocalizedDisplayName}”…",
                checkedMark: false,
                primaryBrush, hoverBrush, pressBrush,
                () => widget.EditWidget()));
        }

        itemsHost.Children.Add(CreateDivider(dividerBrush));

        // 2. Size section (尺寸: 小 / 中 / 大 / 超大 / 超大竖排 with ✓ on current size)
        var sizeOptions = widget.GetContextMenuSizeOptions();
        if (sizeOptions.Count > 0)
        {
            itemsHost.Children.Add(new TextBlock
            {
                Text = "尺寸",
                FontSize = 11.5,
                FontWeight = FontWeight.Medium,
                Foreground = mutedBrush,
                Margin = new Thickness(28, 3, 10, 3),
                IsHitTestVisible = false,
            });

            var (curCols, curRows) = widget.CurrentSpan;
            foreach (var (cols, rows, label) in sizeOptions)
            {
                var isActive = curCols == cols && curRows == rows;
                var spanTag = $"{cols}x{rows}";
                itemsHost.Children.Add(CreateMenuRow(
                    label,
                    checkedMark: isActive,
                    primaryBrush, hoverBrush, pressBrush,
                    () => widget.SetFixedSpanPreset(spanTag)));
            }

            itemsHost.Children.Add(CreateDivider(dividerBrush));
        }

        // 3. Remove widget
        itemsHost.Children.Add(CreateMenuRow(
            "移除此小组件",
            checkedMark: false,
            primaryBrush, hoverBrush, pressBrush,
            () => widget.Remove()));

        itemsHost.Children.Add(CreateDivider(dividerBrush));

        // 4. Open Settings (replaces macOS "编辑小组件…")
        itemsHost.Children.Add(CreateMenuRow(
            "打开设置",
            checkedMark: false,
            primaryBrush, hoverBrush, pressBrush,
            () => widget.OpenSettings()));
    }

    private Control CreateMenuRow(
        string label,
        bool checkedMark,
        IBrush foreground,
        IBrush hoverBrush,
        IBrush pressBrush,
        Action action)
    {
        var rowGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("20,*"),
            VerticalAlignment = VerticalAlignment.Center,
        };

        var textShadow = new DropShadowEffect
        {
            Color = Color.FromArgb(0x55, 0, 0, 0),
            BlurRadius = 4,
            OffsetX = 0,
            OffsetY = 1,
            Opacity = 1.0,
        };

        if (checkedMark)
        {
            var check = new TextBlock
            {
                Text = "✓",
                FontSize = 13,
                FontWeight = FontWeight.SemiBold,
                Foreground = foreground,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Effect = textShadow,
            };
            Grid.SetColumn(check, 0);
            rowGrid.Children.Add(check);
        }

        var text = new TextBlock
        {
            Text = label,
            FontSize = 13.5,
            FontWeight = FontWeight.Medium,
            Foreground = foreground,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Effect = textShadow,
        };
        Grid.SetColumn(text, 1);
        rowGrid.Children.Add(text);

        var row = new Border
        {
            Background = Brushes.Transparent,
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(6, 5, 10, 5),
            MinHeight = 29,
            Cursor = new Cursor(StandardCursorType.Hand),
            Child = rowGrid,
        };

        row.PointerEntered += (_, _) => row.Background = hoverBrush;
        row.PointerExited += (_, _) => row.Background = Brushes.Transparent;
        row.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(row).Properties.IsLeftButtonPressed) return;
            row.Background = pressBrush;
            e.Handled = true;
        };
        row.PointerReleased += (_, e) =>
        {
            if (e.InitialPressMouseButton != MouseButton.Left) return;
            e.Handled = true;
            row.Background = Brushes.Transparent;
            Dismiss();
            Dispatcher.UIThread.Post(action);
        };

        return row;
    }

    private static Border CreateDivider(IBrush brush) => new()
    {
        Height = 1,
        Background = brush,
        Margin = new Thickness(12, 4, 12, 4),
        IsHitTestVisible = false,
    };

    private void ApplyNativeRoundedClip()
    {
        var handle = TryGetPlatformHandle()?.Handle;
        if (!handle.HasValue || handle.Value == IntPtr.Zero) return;

        InteropService.DisableWindowBorder(handle.Value);
        var scaling = DesktopScaling > 0 ? DesktopScaling : 1.0;
        var w = (int)Math.Ceiling(Math.Max(ClientSize.Width, Bounds.Width) * scaling);
        var h = (int)Math.Ceiling(Math.Max(ClientSize.Height, Bounds.Height) * scaling);
        if (w <= 0 || h <= 0) return;

        var radiusPx = (int)Math.Round(MenuCornerRadius * scaling);
        InteropService.SetWindowRegion(handle.Value, 0, 0, w, h, radiusPx);
        rootBorder.Clip = new RectangleGeometry(
            new Rect(0, 0, Math.Max(ClientSize.Width, Bounds.Width), Math.Max(ClientSize.Height, Bounds.Height)),
            MenuCornerRadius, MenuCornerRadius);
    }

    private void OnWindowDeactivated(object? sender, EventArgs e)
    {
        if (Environment.TickCount64 - lastShownTick < DismissGraceMs) return;
        Dismiss();
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Dismiss();
        }
    }

    private void Dismiss()
    {
        if (!IsVisible) return;
        Hide();
        glassSurface.SetFrozenBackdrop(null);
        targetWidget = null;
    }

    private static PixelPoint GetCursorScreenPoint()
    {
        if (OperatingSystem.IsWindows() && GetCursorPos(out var pt))
        {
            return new PixelPoint(pt.X, pt.Y);
        }
        return new PixelPoint(200, 200);
    }

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("dwmapi.dll")]
    private static extern int DwmFlush();

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X; public int Y; }
}
