using System.Diagnostics;
using System.IO;
using System.Text;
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
/// macOS 27 Golden Gate File Showcase widget supporting arbitrary m × n grid spans.
/// Supports drag-and-drop pinning, live watched-folder mirroring, Grid / List layouts,
/// custom display names, text wrapping options, hover zoom and web-link items.
/// </summary>
public sealed class FolderView : DeskWidgetBase<FolderModel>
{
    public override bool UsesGlassFrameInColorful => true;

    private FolderModel model { get => Model; set => Model = value; }
    private bool disposed => IsDisposed;
    private readonly IWidgetLayoutProvider? widgetLayoutProvider;
    private readonly Border rootCard;
    private readonly DockPanel rootDock;
    private readonly TextBlock headerTitleText;
    private readonly ScrollViewer scrollViewer;
    private readonly Panel itemsHost;
    private readonly Border dropOverlay;

    private IntPtr dropHandle = IntPtr.Zero;
    private FileSystemWatcher? folderWatcher;
    private string? watchedPathActive;

    private double lastBuildWidth = -1;
    private bool viewportRebuildPosted;

    public FolderView() : this(new FolderModel(), null) { }

    public FolderView(IWidgetLayoutProvider widgetLayoutProvider)
        : this(new FolderModel(), widgetLayoutProvider) { }

    public FolderView(FolderModel model, IWidgetLayoutProvider? widgetLayoutProvider)
        : base(model)
    {
        this.widgetLayoutProvider = widgetLayoutProvider;
        ClipToBounds = true;

        headerTitleText = new TextBlock
        {
            FontFamily = WidgetHelper.AppleFont,
            FontSize = 14,
            FontWeight = FontWeight.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(4, 0, 4, 6),
            Background = Brushes.Transparent,
            IsVisible = false,
        };
        headerTitleText.PointerEntered += (_, _) =>
        {
            if (TryGetWatchedFolder(out _))
                headerTitleText.Opacity = 0.78;
        };
        headerTitleText.PointerExited += (_, _) => headerTitleText.Opacity = 1.0;
        headerTitleText.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(headerTitleText).Properties.IsLeftButtonPressed) return;
            if (!TryGetWatchedFolder(out var path)) return;
            e.Handled = true;
            LaunchPath(path);
        };
        DockPanel.SetDock(headerTitleText, Dock.Top);

        itemsHost = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
        };

        scrollViewer = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = itemsHost,
        };
        // The viewport width shrinks when the vertical scrollbar appears; re-run the layout with
        // the real content width so tiles always land exactly `Columns` per row.
        scrollViewer.PropertyChanged += OnScrollViewerPropertyChanged;

        rootDock = new DockPanel();
        rootDock.Children.Add(headerTitleText);
        rootDock.Children.Add(scrollViewer);

        dropOverlay = new Border
        {
            IsVisible = false,
            IsHitTestVisible = false,
            CornerRadius = new CornerRadius(18),
            BorderThickness = new Thickness(2),
            BorderBrush = new SolidColorBrush(Color.Parse("#0A84FF")),
            Background = new SolidColorBrush(Color.FromArgb(42, 10, 132, 255)),
        };

        var rootLayer = new Grid();
        rootLayer.Children.Add(rootDock);
        rootLayer.Children.Add(dropOverlay);

        rootCard = new Border
        {
            Child = rootLayer,
        };
        Content = rootCard;

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        SizeChanged += OnSizeChanged;

        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DragLeaveEvent, OnDragLeave);
        AddHandler(DragDrop.DropEvent, OnDrop);

        SyncWatcher();
        RebuildView();
    }

    public FolderView(IWidgetLayoutProvider widgetLayoutProvider, FolderModel model)
        : this(model, widgetLayoutProvider) { }

    protected override void OnThemeOrResourcesChanged()
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (!disposed) RebuildView();
        });
    }

    protected override void OnModelUpdated(FolderModel previous, FolderModel current, WidgetLayout layout)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (disposed) return;
            SyncWatcher();
            RebuildView();
        });
    }

    private void OnLoaded(object? sender, RoutedEventArgs e)
    {
        RebuildView();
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
            RebuildView();
        }
    }

    private void OnScrollViewerPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property != ScrollViewer.ViewportProperty) return;
        if (e.OldValue is not Size oldVp || e.NewValue is not Size newVp) return;
        if (Math.Abs(oldVp.Width - newVp.Width) <= 0.5) return;
        if (viewportRebuildPosted || disposed) return;

        viewportRebuildPosted = true;
        Dispatcher.UIThread.Post(() =>
        {
            viewportRebuildPosted = false;
            if (disposed) return;

            int pad = Math.Clamp(model.Padding, 4, 24);
            double hostW = Bounds.Width > 10 ? Bounds.Width : 340;
            double availW = ComputeAvailWidth(hostW, pad);
            if (Math.Abs(availW - lastBuildWidth) > 0.75)
                RebuildView();
        }, DispatcherPriority.Background);
    }

    private double ComputeAvailWidth(double hostW, int pad)
    {
        // ScrollViewer.Viewport is the real content width (it already excludes the vertical
        // scrollbar when one is shown). Before the first layout pass it reads 0 → estimate.
        double vpW = scrollViewer.Viewport.Width;
        if (vpW > 40 && vpW <= hostW - pad * 2 + 4)
            return vpW;
        return Math.Max(120, hostW - pad * 2 - 4);
    }

    private double ComputeTileWidth(double availW, int cols)
    {
        // Tile widths are floored to whole DEVICE pixels, not just whole DIPs: Avalonia's layout
        // rounding snaps every tile's explicit Width to the pixel grid, so a fractional-DPI
        // width such as 360 / 4 = 90 DIP at 125 % (112.5 px) rounds up to 113 px. `cols` tiles
        // then measure 452 px > 450 px available and the WrapPanel pushes the last tile onto
        // the next row — the "set 4 columns, still get 3" bug. Flooring in device-pixel space
        // keeps `cols × tileWidth ≤ availWidth` after rounding at every scale factor.
        int safeCols = Math.Max(1, cols);
        double scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1.0;
        if (!(scale > 0) || double.IsInfinity(scale)) scale = 1.0;

        double devicePx = Math.Floor(availW * scale / safeCols);
        double tileW = devicePx / scale;
        return Math.Max(16, tileW);
    }

    private void SyncWatcher()
    {
        var path = model.WatchFolder?.Trim();
        if (string.Equals(path, watchedPathActive, StringComparison.OrdinalIgnoreCase))
            return;

        if (folderWatcher != null)
        {
            folderWatcher.EnableRaisingEvents = false;
            folderWatcher.Dispose();
            folderWatcher = null;
        }
        watchedPathActive = path;

        if (!string.IsNullOrWhiteSpace(path) && Directory.Exists(path))
        {
            try
            {
                folderWatcher = new FileSystemWatcher(path)
                {
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite,
                    EnableRaisingEvents = true,
                };
                FileSystemEventHandler onChange = (_, _) => Dispatcher.UIThread.Post(() => { if (!disposed) RebuildView(); });
                RenamedEventHandler onRename = (_, _) => Dispatcher.UIThread.Post(() => { if (!disposed) RebuildView(); });
                folderWatcher.Created += onChange;
                folderWatcher.Deleted += onChange;
                folderWatcher.Changed += onChange;
                folderWatcher.Renamed += onRename;
            }
            catch { }
        }
    }

    private static bool IsLink(string path) => WebItemHelper.IsWebLink(path);

    private List<string> ResolvePaths()
    {
        if (!string.IsNullOrWhiteSpace(model.WatchFolder) && Directory.Exists(model.WatchFolder))
        {
            try
            {
                var dir = new DirectoryInfo(model.WatchFolder);
                IEnumerable<FileSystemInfo> entries = model.HideSubfolders
                    ? dir.EnumerateFiles()
                    : dir.EnumerateFileSystemInfos();

                if (!model.ShowHiddenFiles)
                {
                    entries = entries.Where(e =>
                        (e.Attributes & (FileAttributes.Hidden | FileAttributes.System)) == 0);
                }

                var list = entries.ToList();
                IOrderedEnumerable<FileSystemInfo> ordered = model.DirectoriesFirst
                    ? list.OrderByDescending(e => e is DirectoryInfo)
                    : list.OrderBy(e => e is DirectoryInfo);

                ordered = (model.WatchSortBy?.ToLowerInvariant(), model.SortDescending) switch
                {
                    ("modified", true) => ordered.ThenByDescending(e => e.LastWriteTime),
                    ("modified", false) => ordered.ThenBy(e => e.LastWriteTime),
                    ("created", true) => ordered.ThenByDescending(e => e.CreationTime),
                    ("created", false) => ordered.ThenBy(e => e.CreationTime),
                    (_, true) => ordered.ThenByDescending(e => e.Name, StringComparer.OrdinalIgnoreCase),
                    _ => ordered.ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase),
                };

                return ordered.Select(e => e.FullName).ToList();
            }
            catch
            {
                return [];
            }
        }

        // Pinned items: local files / folders that exist, plus http(s) web links.
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in model.Items ?? [])
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            var item = raw.Trim();
            if (!(IsLink(item) || File.Exists(item) || Directory.Exists(item))) continue;
            if (seen.Add(item)) result.Add(item);
        }
        return result;
    }

    private void RebuildView()
    {
        if (disposed) return;

        var mode = WidgetHelper.ResolveVisualMode(this);
        int pad = Math.Clamp(model.Padding, 4, 24);
        rootCard.Padding = new Thickness(pad);
        rootCard.Background = Brushes.Transparent;

        Color inkPrimary = mode switch
        {
            VisualMode.Tinted => WidgetHelper.ResolveTintRole(this, WidgetHelper.TintRole.Primary, Colors.White),
            _ => Colors.White,
        };
        Color inkSecondary = mode switch
        {
            VisualMode.Tinted => WidgetHelper.WithAlpha(inkPrimary, 0.70),
            _ => Color.FromArgb(195, 255, 255, 255),
        };
        Color tileHoverBg = mode switch
        {
            VisualMode.Tinted => WidgetHelper.WithAlpha(inkPrimary, 0.14),
            _ => Color.FromArgb(40, 255, 255, 255),
        };
        Color listCardBg = mode switch
        {
            VisualMode.Tinted => WidgetHelper.WithAlpha(inkPrimary, 0.08),
            _ => Color.FromArgb(26, 255, 255, 255),
        };

        var paths = ResolvePaths();

        var resolvedTitle = !string.IsNullOrWhiteSpace(model.Title)
            ? model.Title.Trim()
            : (!string.IsNullOrWhiteSpace(model.WatchFolder)
                ? Path.GetFileName(model.WatchFolder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
                : string.Empty);
        bool titleVisible = model.ShowTitle && !string.IsNullOrWhiteSpace(resolvedTitle);
        string watchFolderPath = string.Empty;
        bool canOpenWatchFolder = titleVisible && TryGetWatchedFolder(out watchFolderPath);
        headerTitleText.IsVisible = titleVisible;
        headerTitleText.Text = resolvedTitle;
        headerTitleText.FontFamily = WidgetHelper.AppleFont;
        headerTitleText.FontSize = 14;
        headerTitleText.FontWeight = model.BoldTitle ? FontWeight.Bold : FontWeight.Normal;
        headerTitleText.Foreground = new SolidColorBrush(inkPrimary);
        headerTitleText.Cursor = canOpenWatchFolder ? new Cursor(StandardCursorType.Hand) : Cursor.Default;
        ToolTip.SetTip(headerTitleText, canOpenWatchFolder ? watchFolderPath : null);
        if (!canOpenWatchFolder) headerTitleText.Opacity = 1.0;
        headerTitleText.RenderTransform = new TranslateTransform(ComputeTitleOffset(titleVisible, pad, resolvedTitle), 0);

        scrollViewer.VerticalScrollBarVisibility = model.ShowScrollbar
            ? ScrollBarVisibility.Auto
            : ScrollBarVisibility.Hidden;
        scrollViewer.IsVisible = paths.Count > 0;

        itemsHost.Children.Clear();
        if (paths.Count == 0)
        {
            lastBuildWidth = -1;
            return;
        }

        double hostW = Bounds.Width > 10 ? Bounds.Width : 340;
        double hostH = Bounds.Height > 10 ? Bounds.Height : 300;
        double availW = ComputeAvailWidth(hostW, pad);
        lastBuildWidth = availW;

        double iconSize = Math.Clamp(model.IconSize, 24, 72);
        double fontSize = Math.Clamp(model.FontSize, 8, 24);
        int maxLines = Math.Clamp(model.MaxNameLines, 1, 4);
        int rowSpacing = Math.Clamp(model.RowSpacing, 0, 24);
        bool isList = string.Equals(model.LayoutMode, "List", StringComparison.OrdinalIgnoreCase);

        if (isList)
        {
            double rowIcon = Math.Clamp(iconSize * 0.62, 20, 34);
            double rowW = Math.Max(100, availW - 2);
            foreach (var p in paths)
            {
                itemsHost.Children.Add(BuildListRow(p, rowW, rowIcon, rowSpacing, fontSize, inkPrimary, inkSecondary, listCardBg, tileHoverBg));
            }
            return;
        }

        int count = paths.Count;
        int cols = model.Columns > 0
            ? Math.Clamp(model.Columns, 1, 12)
            : Math.Max(2, (int)Math.Floor(availW / (iconSize + 30)));
        double tileW = ComputeTileWidth(availW, cols);
        int rows = Math.Max(1, (int)Math.Ceiling(count / (double)cols));

        double lineH = Math.Ceiling(fontSize * 1.4);
        double minRowH = Math.Ceiling(14 + iconSize + (model.ShowNames ? 5 + lineH * maxLines : 0));

        bool fixedRows = string.Equals(model.RowLayout, "Fixed", StringComparison.OrdinalIgnoreCase);
        double rowH;
        if (fixedRows)
        {
            rowH = minRowH;
        }
        else
        {
            // Auto: rows stretch so the whole grid fills the available height; when even the
            // minimum row height does not fit, the ScrollViewer scrolls instead.
            double titleH = titleVisible ? Math.Ceiling(14 * 1.45) + 6 + 2 : 0;
            double availH = Math.Max(40, hostH - pad * 2 - titleH);
            double stretched = (availH - (rows - 1) * rowSpacing) / rows;
            rowH = Math.Max(minRowH, Math.Floor(stretched));
        }

        for (int i = 0; i < count; i++)
        {
            int row = i / cols;
            bool isLastRow = row >= rows - 1;
            itemsHost.Children.Add(BuildGridTile(
                paths[i], tileW, rowH, rowSpacing, isLastRow, iconSize, fontSize,
                inkPrimary, tileHoverBg));
        }
    }

    private double ComputeTitleOffset(bool titleVisible, int pad, string title)
    {
        if (!titleVisible) return 0;
        double pct = Math.Clamp(model.TitleOffsetX, 0, 100);
        if (pct <= 0) return 0;

        double hostW = Bounds.Width > 10 ? Bounds.Width : 340;
        double contentW = Math.Max(0, hostW - pad * 2);

        // Estimated width of the 14 px title (the TextBlock also carries a 4 + 4 horizontal margin):
        // full-width glyphs count ~1 em, Latin glyphs ~0.58 em.
        double textW = 8;
        foreach (var ch in title)
            textW += ch > 0x2E7F ? 14.0 : 14.0 * 0.58;

        // 0 % = left aligned; 100 % = the title's right edge sits at the content's right edge.
        double room = Math.Max(0, contentW - textW);
        return Math.Round(room * pct / 100.0);
    }

    private Control BuildItemIcon(string path, double size)
    {
        if (IsLink(path))
            return WebItemHelper.CreateLinkIcon(path, size, () => { if (!disposed) RebuildView(); });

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

    private TextBlock BuildNameTextBlock(string displayName, double? maxWidth, double fontSize, bool center, Color inkPrimary)
    {
        int maxLines = Math.Clamp(model.MaxNameLines, 1, 4);
        int maxChars = Math.Clamp(model.MaxNameChars, 0, 40);

        double limit = double.PositiveInfinity;
        if (maxWidth is > 0) limit = maxWidth.Value;
        if (maxChars > 0)
            limit = Math.Min(limit, maxChars * fontSize * 0.62);

        var tb = new TextBlock
        {
            Text = model.CamelCaseWrap ? InsertCamelBreaks(displayName) : displayName,
            FontFamily = WidgetHelper.AppleFont,
            FontSize = fontSize,
            FontWeight = model.BoldNames ? FontWeight.Bold : FontWeight.Normal,
            Foreground = new SolidColorBrush(inkPrimary),
            TextAlignment = center ? TextAlignment.Center : TextAlignment.Left,
            TextWrapping = TextWrapping.Wrap,
            MaxLines = maxLines,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };

        if (!double.IsInfinity(limit) && limit > 0)
        {
            tb.MaxWidth = Math.Max(24, limit);
            tb.HorizontalAlignment = center ? HorizontalAlignment.Center : HorizontalAlignment.Left;
        }
        else
        {
            tb.HorizontalAlignment = center ? HorizontalAlignment.Center : HorizontalAlignment.Stretch;
        }

        if (maxChars > 0)
            tb.ClipToBounds = true;

        return tb;
    }

    /// <summary>
    /// Inserts zero-width spaces at camel-case boundaries (e.g. "myLongFileName" →
    /// "my\u200BLong\u200BFile\u200BName") so the TextBlock may wrap there without adding hyphens.
    /// </summary>
    internal static string InsertCamelBreaks(string text)
    {
        if (string.IsNullOrEmpty(text)) return text;

        var sb = new StringBuilder(text.Length + 8);
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (i > 0 && char.IsUpper(c))
            {
                char prev = text[i - 1];
                char next = i + 1 < text.Length ? text[i + 1] : '\0';
                bool boundary = char.IsLower(prev) || char.IsDigit(prev)
                    || (char.IsUpper(prev) && char.IsLower(next));
                if (boundary)
                    sb.Append('\u200B');
            }
            sb.Append(c);
        }
        return sb.ToString();
    }

    private Border BuildGridTile(
        string path, double tileW, double rowH, double rowSpacing, bool isLastRow,
        double iconSize, double fontSize, Color inkPrimary, Color hoverBg)
    {
        var displayName = FormatDisplayName(path);

        var stack = new StackPanel
        {
            Spacing = 5,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
        };
        stack.Children.Add(BuildItemIcon(path, iconSize));

        if (model.ShowNames)
        {
            stack.Children.Add(BuildNameTextBlock(displayName, Math.Max(24, tileW - 10), fontSize, true, inkPrimary));
        }

        var tile = new Border
        {
            Width = tileW,
            Height = rowH,
            Padding = new Thickness(4, 7),
            Margin = new Thickness(0, 0, 0, isLastRow ? 0 : rowSpacing),
            CornerRadius = new CornerRadius(11),
            Background = Brushes.Transparent,
            Cursor = new Cursor(StandardCursorType.Hand),
            Child = stack,
        };
        HoverZoomAnimator.CreateTransform(tile);
        ToolTip.SetTip(tile, path);

        double zoom = HoverZoomMath.ScaleOf(model.HoverZoom);
        tile.PointerEntered += (_, _) =>
        {
            tile.Background = new SolidColorBrush(hoverBg);
            if (zoom > 1.001)
            {
                tile.ZIndex = 10;
                HoverZoomAnimator.AnimateScale(tile, zoom);
            }
        };
        tile.PointerExited += (_, _) =>
        {
            tile.Background = Brushes.Transparent;
            if (zoom > 1.001)
            {
                tile.ZIndex = 0;
                HoverZoomAnimator.AnimateScale(tile, 1.0);
            }
        };
        tile.PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(tile).Properties.IsLeftButtonPressed)
            {
                e.Handled = true;
                LaunchPath(path);
            }
        };
        return tile;
    }

    private Border BuildListRow(
        string path, double rowW, double iconSize, double rowSpacing, double fontSize,
        Color inkPrimary, Color inkSecondary, Color rowBg, Color hoverBg)
    {
        bool link = IsLink(path);
        var displayName = FormatDisplayName(path);

        string subText;
        if (link)
        {
            subText = "网页链接";
        }
        else
        {
            bool isDir = Directory.Exists(path);
            subText = isDir ? "文件夹" : (Path.GetExtension(path).TrimStart('.').ToUpperInvariant() is { Length: > 0 } ext ? $"{ext} 文件" : "文件");
        }

        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
            ColumnSpacing = 10,
        };

        var icon = BuildItemIcon(path, iconSize);
        Grid.SetColumn(icon, 0);
        grid.Children.Add(icon);

        // In list mode the name stretches inside its column; MaxWidth only comes from MaxNameChars.
        var nameTb = BuildNameTextBlock(displayName, null, fontSize, false, inkPrimary);
        Grid.SetColumn(nameTb, 1);
        grid.Children.Add(nameTb);

        var subTb = new TextBlock
        {
            Text = subText,
            FontFamily = WidgetHelper.AppleFont,
            FontSize = 10.5,
            Foreground = new SolidColorBrush(inkSecondary),
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(subTb, 2);
        grid.Children.Add(subTb);

        var row = new Border
        {
            Width = Math.Max(100, rowW - 2),
            Margin = new Thickness(0, 0, 0, rowSpacing),
            Padding = new Thickness(10, 7),
            CornerRadius = new CornerRadius(10),
            Background = new SolidColorBrush(rowBg),
            Cursor = new Cursor(StandardCursorType.Hand),
            Child = grid,
        };
        HoverZoomAnimator.CreateTransform(row);
        ToolTip.SetTip(row, path);

        double zoom = HoverZoomMath.ScaleOf(model.HoverZoom);
        row.PointerEntered += (_, _) =>
        {
            row.Background = new SolidColorBrush(hoverBg);
            if (zoom > 1.001)
            {
                row.ZIndex = 10;
                HoverZoomAnimator.AnimateScale(row, zoom);
            }
        };
        row.PointerExited += (_, _) =>
        {
            row.Background = new SolidColorBrush(rowBg);
            if (zoom > 1.001)
            {
                row.ZIndex = 0;
                HoverZoomAnimator.AnimateScale(row, 1.0);
            }
        };
        row.PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(row).Properties.IsLeftButtonPressed)
            {
                e.Handled = true;
                LaunchPath(path);
            }
        };
        return row;
    }

    /// <summary>
    /// Display name of an item: custom name first (from <c>CustomNames</c>), then — for web
    /// links — the site host, otherwise the file / folder name (with the extension hidden when
    /// <c>HideExtensions</c> is on and the item is a file).
    /// </summary>
    private string FormatDisplayName(string path)
    {
        if (WebItemHelper.TryGetCustomName(model.CustomNames, path, out var custom))
            return custom;

        if (IsLink(path))
            return WebItemHelper.GetDisplayHost(path) ?? path.Trim();

        var trimmed = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var name = model.HideExtensions && !Directory.Exists(path)
            ? Path.GetFileNameWithoutExtension(trimmed)
            : Path.GetFileName(trimmed);
        return string.IsNullOrEmpty(name) ? path : name;
    }

    private bool TryGetWatchedFolder(out string path)
    {
        var raw = model.WatchFolder?.Trim();
        if (!string.IsNullOrWhiteSpace(raw) && Directory.Exists(raw))
        {
            path = raw;
            return true;
        }
        path = string.Empty;
        return false;
    }

    private static void LaunchPath(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true });
        }
        catch { }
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
            RebuildView();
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

    protected override void OnDispose()
    {
        if (folderWatcher != null)
        {
            folderWatcher.EnableRaisingEvents = false;
            folderWatcher.Dispose();
            folderWatcher = null;
        }
    }
}
