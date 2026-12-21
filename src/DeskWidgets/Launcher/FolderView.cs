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
/// macOS 27 Golden Gate File Showcase widget supporting arbitrary m × n grid spans.
/// Supports drag-and-drop pinning, live watched-folder mirroring, and Grid / List layouts.
/// </summary>
public sealed class FolderView : UserControl, IWidgetSelfRefreshing, IWidgetSurfaceHints, IDisposable
{
    public string? ColorfulBackgroundResourceKey => null;
    public bool AllowsCardOverflow => false;
    public bool UsesGlassFrameInColorful => true;

    private FolderModel model;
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
    private bool disposed;

    public FolderView() : this(new FolderModel(), null) { }

    public FolderView(IWidgetLayoutProvider widgetLayoutProvider)
        : this(new FolderModel(), widgetLayoutProvider) { }

    public FolderView(FolderModel model, IWidgetLayoutProvider? widgetLayoutProvider)
    {
        this.model = model ?? new FolderModel();
        this.widgetLayoutProvider = widgetLayoutProvider;

        Classes.Add("Flush");
        Margin = new Thickness(0);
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
            IsVisible = false,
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
        ActualThemeVariantChanged += (_, _) => Dispatcher.UIThread.Post(RebuildView);
        ResourcesChanged += (_, _) => Dispatcher.UIThread.Post(RebuildView);

        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DragLeaveEvent, OnDragLeave);
        AddHandler(DragDrop.DropEvent, OnDrop);

        SyncWatcher();
        RebuildView();
    }

    public FolderView(IWidgetLayoutProvider widgetLayoutProvider, FolderModel model)
        : this(model, widgetLayoutProvider) { }

    public void Refresh(WidgetLayout layout)
    {
        if (layout.Settings.HasValue)
        {
            try
            {
                var updated = JsonSerializer.Deserialize<FolderModel>(
                    layout.Settings.Value.GetRawText(),
                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                if (updated != null)
                    model = updated;
            }
            catch { }
        }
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

        return (model.Items ?? [])
            .Where(p => !string.IsNullOrWhiteSpace(p) && (File.Exists(p) || Directory.Exists(p)))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private void RebuildView()
    {
        if (disposed) return;

        var mode = WidgetHelper.ResolveVisualMode(this);
        int pad = Math.Clamp(model.Padding, 6, 28);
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
        headerTitleText.IsVisible = model.ShowTitle && !string.IsNullOrWhiteSpace(resolvedTitle);
        headerTitleText.Text = resolvedTitle;
        headerTitleText.Foreground = new SolidColorBrush(inkPrimary);

        scrollViewer.IsVisible = paths.Count > 0;

        itemsHost.Children.Clear();
        if (paths.Count == 0) return;

        double availW = Math.Max(120, (Bounds.Width > 0 ? Bounds.Width : 340) - pad * 2 - 4);
        double iconSize = Math.Clamp(model.IconSize, 24, 72);
        bool isList = string.Equals(model.LayoutMode, "List", StringComparison.OrdinalIgnoreCase);

        if (isList)
        {
            double rowIcon = Math.Clamp(iconSize * 0.62, 20, 34);
            foreach (var p in paths)
            {
                itemsHost.Children.Add(BuildListRow(p, availW, rowIcon, inkPrimary, inkSecondary, listCardBg, tileHoverBg));
            }
        }
        else
        {
            int cols = model.Columns > 0
                ? Math.Clamp(model.Columns, 1, 12)
                : Math.Max(2, (int)Math.Floor(availW / (iconSize + 30)));
            double tileW = Math.Floor(availW / cols);
            foreach (var p in paths)
            {
                itemsHost.Children.Add(BuildGridTile(p, tileW, iconSize, inkPrimary, tileHoverBg));
            }
        }
    }

    private Border BuildGridTile(string path, double tileW, double iconSize, Color inkPrimary, Color hoverBg)
    {
        var bmp = FolderIconService.GetIcon(path);
        var displayName = FormatDisplayName(path);

        var stack = new StackPanel
        {
            Spacing = 5,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
        };

        if (bmp != null)
        {
            var img = new Image
            {
                Source = bmp,
                Width = iconSize,
                Height = iconSize,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center,
            };
            RenderOptions.SetBitmapInterpolationMode(img, BitmapInterpolationMode.HighQuality);
            stack.Children.Add(img);
        }

        if (model.ShowNames)
        {
            stack.Children.Add(new TextBlock
            {
                Text = displayName,
                FontFamily = WidgetHelper.AppleFont,
                FontSize = 11.5,
                Foreground = new SolidColorBrush(inkPrimary),
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                MaxLines = 2,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = Math.Max(36, tileW - 10),
                HorizontalAlignment = HorizontalAlignment.Center,
            });
        }

        var tile = new Border
        {
            Width = tileW,
            Padding = new Thickness(4, 7),
            CornerRadius = new CornerRadius(11),
            Background = Brushes.Transparent,
            Cursor = new Cursor(StandardCursorType.Hand),
            Child = stack,
        };
        ToolTip.SetTip(tile, path);

        tile.PointerEntered += (_, _) => tile.Background = new SolidColorBrush(hoverBg);
        tile.PointerExited += (_, _) => tile.Background = Brushes.Transparent;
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

    private Border BuildListRow(string path, double rowW, double iconSize, Color inkPrimary, Color inkSecondary, Color rowBg, Color hoverBg)
    {
        var bmp = FolderIconService.GetIcon(path);
        var displayName = FormatDisplayName(path);
        bool isDir = Directory.Exists(path);
        string subText = isDir ? "文件夹" : (Path.GetExtension(path).TrimStart('.').ToUpperInvariant() is { Length: > 0 } ext ? $"{ext} 文件" : "文件");

        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
            ColumnSpacing = 10,
        };

        if (bmp != null)
        {
            var img = new Image
            {
                Source = bmp,
                Width = iconSize,
                Height = iconSize,
                Stretch = Stretch.Uniform,
                VerticalAlignment = VerticalAlignment.Center,
            };
            RenderOptions.SetBitmapInterpolationMode(img, BitmapInterpolationMode.HighQuality);
            Grid.SetColumn(img, 0);
            grid.Children.Add(img);
        }

        var nameTb = new TextBlock
        {
            Text = displayName,
            FontFamily = WidgetHelper.AppleFont,
            FontSize = 12.5,
            FontWeight = FontWeight.Medium,
            Foreground = new SolidColorBrush(inkPrimary),
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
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
            Margin = new Thickness(0, 0, 0, 6),
            Padding = new Thickness(10, 7),
            CornerRadius = new CornerRadius(10),
            Background = new SolidColorBrush(rowBg),
            Cursor = new Cursor(StandardCursorType.Hand),
            Child = grid,
        };
        ToolTip.SetTip(row, path);

        row.PointerEntered += (_, _) => row.Background = new SolidColorBrush(hoverBg);
        row.PointerExited += (_, _) => row.Background = new SolidColorBrush(rowBg);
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

    private string FormatDisplayName(string path)
    {
        var trimmed = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var name = model.HideExtensions && !Directory.Exists(path)
            ? Path.GetFileNameWithoutExtension(trimmed)
            : Path.GetFileName(trimmed);
        return string.IsNullOrEmpty(name) ? path : name;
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

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        if (folderWatcher != null)
        {
            folderWatcher.EnableRaisingEvents = false;
            folderWatcher.Dispose();
            folderWatcher = null;
        }
    }
}
