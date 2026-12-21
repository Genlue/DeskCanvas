using System.Diagnostics;
using System.IO;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using DeskCanvas.Core.Interfaces;
using DeskCanvas.Core.Models;
using Folders.Services;
using DeskWidgets.Helpers;
using DeskWidgets.Models;

namespace DeskWidgets.Views;

/// <summary>
/// macOS 27 Golden Gate Big Folder widget supporting arbitrary m × n grid spans.
/// Displays crisp app/file/weblink icons in an adaptive grid; clicking the bottom-right 2×2 overflow tile
/// (or empty background) triggers a ≥60Hz in-place smooth expansion animation (<see cref="BigFolderExpandOverlay"/>)
/// that smartly expands within the screen grid boundaries right over other widgets.
/// </summary>
public sealed class BigFolderView : DeskWidgetBase<BigFolderModel>
{
    public override bool UsesGlassFrameInColorful => true;

    private BigFolderModel model { get => Model; set => Model = value; }
    private readonly IWidgetLayoutProvider? widgetLayoutProvider;
    private readonly Border rootCard;
    private readonly UniformGrid iconGrid;
    private readonly Border dropOverlay;

    private IntPtr dropHandle = IntPtr.Zero;

    public BigFolderView() : this(new BigFolderModel(), null) { }

    public BigFolderView(IWidgetLayoutProvider widgetLayoutProvider)
        : this(new BigFolderModel(), widgetLayoutProvider) { }

    public BigFolderView(BigFolderModel model, IWidgetLayoutProvider? widgetLayoutProvider)
        : base(model)
    {
        this.widgetLayoutProvider = widgetLayoutProvider;
        ClipToBounds = true;

        iconGrid = new UniformGrid
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };

        dropOverlay = new Border
        {
            IsVisible = false,
            IsHitTestVisible = false,
            CornerRadius = new CornerRadius(18),
            BorderThickness = new Thickness(2),
            BorderBrush = new SolidColorBrush(Color.Parse("#0A84FF")),
            Background = new SolidColorBrush(Color.FromArgb(42, 10, 132, 255)),
        };

        var gridLayer = new Grid();
        gridLayer.Children.Add(iconGrid);
        gridLayer.Children.Add(dropOverlay);

        rootCard = new Border
        {
            Child = gridLayer,
        };
        Content = rootCard;

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        SizeChanged += OnSizeChanged;

        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DragLeaveEvent, OnDragLeave);
        AddHandler(DragDrop.DropEvent, OnDrop);

        RebuildGrid();
    }

    public BigFolderView(IWidgetLayoutProvider widgetLayoutProvider, BigFolderModel model)
        : this(model, widgetLayoutProvider) { }

    protected override void OnThemeOrResourcesChanged()
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (!IsDisposed) RebuildGrid();
        });
    }

    protected override void OnModelUpdated(BigFolderModel previous, BigFolderModel current, WidgetLayout layout)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (IsDisposed) return;
            RebuildGrid();
            RefreshOverlayIfOpen();
        });
    }

    private void RefreshOverlayIfOpen()
    {
        if (!BigFolderExpandOverlay.HasActiveFor(this)) return;
        bool isDark = WidgetHelper.IsDarkMode(this);
        var visualMode = WidgetHelper.ResolveVisualMode(this);
        BigFolderExpandOverlay.RefreshActiveFor(this, model, GetValidPaths(), isDark, visualMode);
    }

    private void OnLoaded(object? sender, RoutedEventArgs e)
    {
        RebuildGrid();
        if (TopLevel.GetTopLevel(this) is TopLevel topLevel)
        {
            DragDrop.SetAllowDrop(topLevel, true);
            TryRegisterDropTarget(topLevel);
        }
    }

    private void TryRegisterDropTarget(TopLevel topLevel)
    {
        if (topLevel.TryGetPlatformHandle()?.Handle is { } handle && handle != IntPtr.Zero)
        {
            dropHandle = handle;
            WidgetOleDropTarget.Register(handle, OnOleDrop, OnOleDragActive);
            WidgetOleDropTarget.RegisterWmDropFiles(handle, OnOleDrop, OnOleDragActive);
            return;
        }
        Dispatcher.UIThread.Post(() =>
        {
            if (!IsLoaded || dropHandle != IntPtr.Zero) return;
            if (TopLevel.GetTopLevel(this) is not TopLevel root) return;
            if (root.TryGetPlatformHandle()?.Handle is not { } late || late == IntPtr.Zero) return;
            dropHandle = late;
            WidgetOleDropTarget.Register(late, OnOleDrop, OnOleDragActive);
            WidgetOleDropTarget.RegisterWmDropFiles(late, OnOleDrop, OnOleDragActive);
        }, DispatcherPriority.Loaded);
    }

    private void OnUnloaded(object? sender, RoutedEventArgs e)
    {
        if (dropHandle != IntPtr.Zero)
        {
            WidgetOleDropTarget.Unregister(dropHandle);
            WidgetOleDropTarget.UnregisterWmDropFiles(dropHandle);
            dropHandle = IntPtr.Zero;
        }
    }

    private void OnSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        if (Math.Abs(e.NewSize.Width - e.PreviousSize.Width) > 2
            || Math.Abs(e.NewSize.Height - e.PreviousSize.Height) > 2)
        {
            RebuildGrid();
        }
    }

    private List<string> GetValidPaths() =>
        (model.Items ?? [])
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(p => p.Trim())
            .Where(p => WebItemHelper.IsWebLink(p) || File.Exists(p) || Directory.Exists(p))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    private void RebuildGrid()
    {
        var mode = WidgetHelper.ResolveVisualMode(this);
        int pad = Math.Clamp(model.Padding, 6, 28);
        int spacing = Math.Clamp(model.Spacing, 4, 24);

        rootCard.Padding = new Thickness(pad);
        rootCard.Background = Brushes.Transparent;

        Color miniCardBg = mode switch
        {
            VisualMode.Tinted => WidgetHelper.WithAlpha(
                WidgetHelper.ResolveTintRole(this, WidgetHelper.TintRole.Primary, Colors.White), 0.15),
            _ => Color.FromArgb(44, 255, 255, 255),
        };
        Color hoverBg = Color.FromArgb(42, 255, 255, 255);

        var paths = GetValidPaths();
        iconGrid.IsVisible = paths.Count > 0;
        iconGrid.Children.Clear();
        if (paths.Count == 0) return;

        var layout = widgetLayoutProvider?.Get();
        double w = Bounds.Width > 10 ? Bounds.Width : (layout?.Width > 10 ? layout.Width : (layout?.Width ?? 2) * 95.0);
        double h = Bounds.Height > 10 ? Bounds.Height : (layout?.Height > 10 ? layout.Height : (layout?.Height ?? 2) * 95.0);

        int spanCols = layout?.Width is > 0 and <= 24 ? layout.Width : Math.Max(1, (int)Math.Round(w / 95.0));
        int spanRows = layout?.Height is > 0 and <= 24 ? layout.Height : Math.Max(1, (int)Math.Round(h / 95.0));

        int cols, rows;
        if (string.Equals(model.Density, "Custom", StringComparison.OrdinalIgnoreCase))
        {
            cols = Math.Clamp(model.CustomColumns, 1, 10);
            rows = Math.Clamp(model.CustomRows, 1, 10);
        }
        else
        {
            bool dense = string.Equals(model.Density, "Dense", StringComparison.OrdinalIgnoreCase);
            cols = dense ? Math.Max(2, (int)Math.Round(spanCols * 1.6)) : Math.Max(2, (int)Math.Round(spanCols * 1.25));
            rows = dense ? Math.Max(2, (int)Math.Round(spanRows * 1.6)) : Math.Max(2, (int)Math.Round(spanRows * 1.25));
        }

        iconGrid.Columns = cols;
        iconGrid.Rows = rows;

        double availW = Math.Max(24, w - pad * 2);
        double availH = Math.Max(24, h - pad * 2);
        double cellSize = Math.Floor(Math.Min((availW - (cols - 1) * spacing) / cols, (availH - (rows - 1) * spacing) / rows));
        cellSize = Math.Clamp(cellSize, 18, 96);

        iconGrid.Width = cols * cellSize + (cols - 1) * spacing;
        iconGrid.Height = rows * cellSize + (rows - 1) * spacing;

        int capacity = cols * rows;
        double halfGap = spacing * 0.5;
        double imgSize = Math.Max(14, cellSize - 6);

        if (paths.Count <= capacity)
        {
            foreach (var p in paths)
            {
                iconGrid.Children.Add(BuildIconCell(p, cellSize, imgSize, halfGap, hoverBg));
            }
        }
        else
        {
            int directCount = Math.Max(0, capacity - 1);
            for (int i = 0; i < directCount; i++)
            {
                iconGrid.Children.Add(BuildIconCell(paths[i], cellSize, imgSize, halfGap, hoverBg));
            }
            var overflow = paths.Skip(directCount).ToList();
            iconGrid.Children.Add(BuildOverflowExpandCell(overflow, paths, cellSize, halfGap, miniCardBg, hoverBg));
        }
    }

    /// <summary>Display name of an item: custom name first, then (for links) the site host, else the file name.</summary>
    private string ResolveItemName(string path)
    {
        if (WebItemHelper.TryGetCustomName(model.CustomNames, path, out var custom))
            return custom;
        if (WebItemHelper.IsWebLink(path))
            return WebItemHelper.GetDisplayHost(path) ?? path.Trim();
        var name = Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        return string.IsNullOrEmpty(name) ? path : name;
    }

    /// <summary>Icon control for a grid cell: cached file icon, or a link icon for web links.</summary>
    private Control BuildIconContent(string path, double size)
    {
        if (WebItemHelper.IsWebLink(path))
        {
            return WebItemHelper.CreateLinkIcon(path, size, () => { if (!IsDisposed) RebuildGrid(); });
        }

        var bmp = FolderIconService.GetIcon(path);
        if (bmp == null)
            return new Border { Width = size, Height = size, Background = Brushes.Transparent };

        var img = new Image
        {
            Source = bmp,
            Width = size,
            Height = size,
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        RenderOptions.SetBitmapInterpolationMode(img, BitmapInterpolationMode.HighQuality);
        return img;
    }

    private Border BuildIconCell(string path, double cellSize, double imgSize, double halfGap, Color hoverBg)
    {
        var cell = new Border
        {
            Width = cellSize,
            Height = cellSize,
            Margin = new Thickness(halfGap),
            CornerRadius = new CornerRadius(Math.Clamp(cellSize * 0.22, 6, 14)),
            Background = Brushes.Transparent,
            Cursor = new Cursor(StandardCursorType.Hand),
            Child = BuildIconContent(path, imgSize),
        };
        ToolTip.SetTip(cell, ResolveItemName(path));

        AttachHoverZoom(cell, cellSize, hoverBg, Colors.Transparent);

        cell.PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(cell).Properties.IsLeftButtonPressed)
            {
                e.Handled = true;
                Launch(path);
            }
        };
        return cell;
    }

    /// <summary>
    /// Hover highlight + spring scale for a collapsed grid cell. The zoom is a render transform
    /// about the tile centre; it is capped by the room between the icon grid and the widget
    /// window edge (the hard boundary) and is never folded into the resting tile size.
    /// </summary>
    private void AttachHoverZoom(Border cell, double itemSize, Color hoverBg, Color restingBg)
    {
        HoverZoomAnimator.CreateTransform(cell);
        double requested = HoverZoomMath.ScaleOf(model.HoverZoom);

        cell.PointerEntered += (_, _) =>
        {
            cell.Background = new SolidColorBrush(hoverBg);
            if (requested > 1.001)
            {
                cell.ZIndex = 10;
                HoverZoomAnimator.AnimateScale(cell, ResolveHoverScale(itemSize, requested));
            }
        };
        cell.PointerExited += (_, _) =>
        {
            cell.Background = restingBg.A == 0 ? Brushes.Transparent : new SolidColorBrush(restingBg);
            if (requested > 1.001)
            {
                cell.ZIndex = 0;
                HoverZoomAnimator.AnimateScale(cell, 1.0);
            }
        };
    }

    private double ResolveHoverScale(double itemSize, double requestedScale)
    {
        try
        {
            double room = CardOverflowRoom.Around(iconGrid);
            return HoverZoomMath.ScaleWithin(itemSize, requestedScale, room);
        }
        catch
        {
            return requestedScale;
        }
    }

    private static void Launch(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true });
        }
        catch { }
    }

    private Border BuildOverflowExpandCell(
        List<string> overflowPaths, List<string> allPaths, double cellSize, double halfGap, Color bg, Color hoverBg)
    {
        var miniGrid = new UniformGrid { Columns = 2, Rows = 2 };
        double miniPad = Math.Clamp(cellSize * 0.10, 3, 6);
        double miniIconSize = Math.Max(8, (cellSize - miniPad * 2 - 4) * 0.5);

        for (int i = 0; i < 4; i++)
        {
            if (i < overflowPaths.Count)
            {
                var mini = WebItemHelper.IsWebLink(overflowPaths[i])
                    ? WebItemHelper.CreateLinkIcon(overflowPaths[i], miniIconSize)
                    : BuildMiniFileIcon(overflowPaths[i], miniIconSize);
                miniGrid.Children.Add(mini);
            }
            else
            {
                miniGrid.Children.Add(new Border());
            }
        }

        var cell = new Border
        {
            Width = cellSize,
            Height = cellSize,
            Margin = new Thickness(halfGap),
            Padding = new Thickness(miniPad),
            CornerRadius = new CornerRadius(Math.Clamp(cellSize * 0.24, 7, 15)),
            Background = new SolidColorBrush(bg),
            Cursor = new Cursor(StandardCursorType.Hand),
            Child = miniGrid,
        };
        ToolTip.SetTip(cell, $"展开全部 {allPaths.Count} 项");

        AttachHoverZoom(cell, cellSize, hoverBg, bg);

        cell.PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(cell).Properties.IsLeftButtonPressed)
            {
                e.Handled = true;
                TriggerInPlaceExpand(allPaths);
            }
        };
        return cell;
    }

    private static Control BuildMiniFileIcon(string path, double size)
    {
        var bmp = FolderIconService.GetIcon(path);
        if (bmp == null)
            return new Border { Width = size, Height = size, Background = Brushes.Transparent };

        var miniImg = new Image
        {
            Source = bmp,
            Width = size,
            Height = size,
            Margin = new Thickness(1),
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        RenderOptions.SetBitmapInterpolationMode(miniImg, BitmapInterpolationMode.HighQuality);
        return miniImg;
    }

    private void TriggerInPlaceExpand(List<string> allPaths)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner) return;
        var screen = owner.Screens.ScreenFromWindow(owner) ?? owner.Screens.Primary;
        if (screen == null) return;

        double scaling = owner.RenderScaling > 0 ? owner.RenderScaling : 1.0;
        var workArea = screen.WorkingArea;

        // Compute exact screen-relative DIP rect of this widget card
        var topLeftPx = this.PointToScreen(new Point(0, 0));
        double originX = (topLeftPx.X - workArea.X) / scaling;
        double originY = (topLeftPx.Y - workArea.Y) / scaling;
        var originRect = new Rect(originX, originY, Math.Max(40, Bounds.Width), Math.Max(40, Bounds.Height));

        double radius = WidgetHelper.ResolveCardCornerRadius(this, 24.0);
        bool isDark = WidgetHelper.IsDarkMode(this);
        var visualMode = WidgetHelper.ResolveVisualMode(this);

        BigFolderExpandOverlay.ShowInPlace(
            owner,
            originRect,
            workArea,
            scaling,
            radius,
            model,
            allPaths,
            isDark,
            visualMode,
            this);
    }

    private void OnOleDragActive(bool active) => dropOverlay.IsVisible = active;

    private void OnOleDrop(List<string> paths)
    {
        dropOverlay.IsVisible = false;
        AddDroppedPaths(paths);
    }

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = DragDropEffects.Copy;
        dropOverlay.IsVisible = true;
    }

    private void OnDragLeave(object? sender, DragEventArgs e) => dropOverlay.IsVisible = false;

    private void OnDrop(object? sender, DragEventArgs e)
    {
        dropOverlay.IsVisible = false;
        var files = e.DataTransfer.TryGetFiles();
        if (files == null) return;
        var paths = files.Select(f => f.TryGetLocalPath()).Where(p => !string.IsNullOrWhiteSpace(p)).Cast<string>().ToList();
        AddDroppedPaths(paths);
    }

    private void AddDroppedPaths(List<string> dropped)
    {
        if (dropped.Count == 0) return;
        model.Items ??= [];
        bool changed = false;
        foreach (var p in dropped)
        {
            if ((File.Exists(p) || Directory.Exists(p))
                && !model.Items.Contains(p, StringComparer.OrdinalIgnoreCase))
            {
                model.Items.Add(p);
                changed = true;
            }
        }
        if (changed)
        {
            SaveModel();
            RebuildGrid();
            RefreshOverlayIfOpen();
        }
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
}
