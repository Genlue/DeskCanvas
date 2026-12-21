using System.Globalization;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using DeskCanvas.Contracts;
using DeskCanvas.Core.Interfaces;
using DeskCanvas.Core.Models;
using DeskCanvas.Runtime;
using DeskWidgets.Helpers;
using DeskWidgets.Models;
using DeskWidgets.Services;

namespace DeskWidgets.Views;

public sealed partial class StorageView : FixedWidgetBase<StorageModel>
{
    private static readonly (int Columns, int Rows)[] Spans = [(2, 2), (4, 2), (4, 4)];
    protected override IReadOnlyList<(int Columns, int Rows)> SupportedSpans => Spans;

    private StorageModel model => Model;
    private bool disposed => IsDisposed;
    private readonly string owner = $"storage-{Guid.NewGuid():N}";
    private readonly CancellationTokenSource lifetime = new();

    private IReadOnlyList<DriveEntry> drives;
    private readonly List<(Rect Bounds, string RootPath)> hitTargets = new(8);
    private string? hoveredRootPath;
    private Point? lastDownPos;
    private DateTime lastClickUtc = DateTime.MinValue;
    private string? lastClickedRootPath;
    private int pollInFlight;

    public StorageView() : this(new StorageModel(), null) { }

    public StorageView(StorageModel model, IWidgetSession? session = null)
        : base(model, session)
    {
        drives = IsPreviewMode ? StorageService.CreatePreviewDrives() : [];
        RegisterTimer(TimeSpan.FromSeconds(10), TriggerPoll);
    }

    protected override void OnActiveStateChanged(bool isActive)
    {
        if (isActive) TriggerPoll();
    }

    protected override void OnModelUpdated(StorageModel previous, StorageModel current, WidgetLayout layout)
        => TriggerPoll();

    private void TriggerPoll()
    {
        if (!IsWidgetActive) return;
        if (Interlocked.CompareExchange(ref pollInFlight, 1, 0) != 0) return;
        _ = PollAsync();
    }

    private async Task PollAsync()
    {
        try
        {
            var result = await StorageService
                .QueryDrivesAsync(model, owner, lifetime.Token)
                .ConfigureAwait(false);

            if (disposed) return;

            Dispatcher.UIThread.Post(() =>
            {
                if (disposed) return;
                drives = result;
                InvalidateVisual();
            }, DispatcherPriority.Background);
        }
        catch (OperationCanceledException) { }
        catch { }
        finally
        {
            Interlocked.Exchange(ref pollInFlight, 0);
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (!model.DoubleClickToOpen)
        {
            if (hoveredRootPath != null)
            {
                hoveredRootPath = null;
                Cursor = Cursor.Default;
                InvalidateVisual();
            }
            return;
        }

        var pos = e.GetPosition(this);
        string? hit = null;
        for (var i = 0; i < hitTargets.Count; i++)
        {
            if (hitTargets[i].Bounds.Contains(pos))
            {
                hit = hitTargets[i].RootPath;
                break;
            }
        }

        if (!string.Equals(hoveredRootPath, hit, StringComparison.OrdinalIgnoreCase))
        {
            hoveredRootPath = hit;
            Cursor = hit != null ? new Cursor(StandardCursorType.Hand) : Cursor.Default;
            InvalidateVisual();
        }
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        if (hoveredRootPath != null)
        {
            hoveredRootPath = null;
            Cursor = Cursor.Default;
            InvalidateVisual();
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!model.DoubleClickToOpen) return;
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            lastDownPos = e.GetPosition(this);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (!model.DoubleClickToOpen || lastDownPos is null) return;

        var pos = e.GetPosition(this);
        var dx = pos.X - lastDownPos.Value.X;
        var dy = pos.Y - lastDownPos.Value.Y;
        lastDownPos = null;

        if (dx * dx + dy * dy >= 36.0)
        {
            lastClickedRootPath = null;
            return;
        }

        string? hit = null;
        for (var i = 0; i < hitTargets.Count; i++)
        {
            if (hitTargets[i].Bounds.Contains(pos))
            {
                hit = hitTargets[i].RootPath;
                break;
            }
        }

        if (hit == null)
        {
            lastClickedRootPath = null;
            return;
        }

        var now = DateTime.UtcNow;
        if (string.Equals(lastClickedRootPath, hit, StringComparison.OrdinalIgnoreCase) &&
            (now - lastClickUtc).TotalMilliseconds <= 450)
        {
            lastClickedRootPath = null;
            StorageService.TryOpenInExplorer(hit);
            e.Handled = true;
        }
        else
        {
            lastClickedRootPath = hit;
            lastClickUtc = now;
        }
    }

    private static readonly Color[] SegmentPalette =
    [
        Color.Parse("#0A84FF"), // Apple Blue
        Color.Parse("#5E5CE6"), // Apple Indigo
        Color.Parse("#32ADE6"), // Apple Cyan
        Color.Parse("#30D158"), // Apple Green
        Color.Parse("#FF9F0A"), // Apple Orange
        Color.Parse("#BF5AF2"), // Apple Purple
    ];

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        hitTargets.Clear();

        var w = Bounds.Width;
        var h = Bounds.Height;
        if (w <= 4 || h <= 4) return;

        var mode = WidgetHelper.ResolveVisualMode(this);
        var isDark = WidgetHelper.IsDarkMode(this);
        var size = WidgetHelper.ResolveDiscreteSize(w, h);
        var radius = WidgetHelper.ResolveCardCornerRadius(this, 24.0);

        // Match host Widget.Radius pixel-for-pixel (same RoundedRect as SpecularHighlight & LiquidGlassSurface)
        var cardRect = new RoundedRect(new Rect(0, 0, w, h), radius);
        using var cardClip = context.PushClip(cardRect);
        if (mode == VisualMode.FullColor)
        {
            var cardBg = WidgetHelper.FullColorCardBackground(isDark);
            context.DrawRectangle(new SolidColorBrush(cardBg), null, cardRect);
        }

        var fgColor = mode switch
        {
            VisualMode.ClearDimmed => WidgetHelper.ResolveMonoColor(this, Colors.White),
            VisualMode.Tinted => WidgetHelper.ResolveTintColor(this, Colors.White),
            _ => WidgetHelper.FullColorPrimaryInk(isDark),
        };
        IBrush fgBrush = new SolidColorBrush(fgColor);
        var trackColor = mode == VisualMode.FullColor
            ? WidgetHelper.FullColorTrack(isDark)
            : WidgetHelper.WithAlpha(fgColor, 0.20);

        if (drives.Count == 0)
        {
            RenderEmptyState(context, w, h, fgColor, fgBrush);
            return;
        }

        if (model.DisplayMode == StorageDisplayMode.RingDashboard)
        {
            switch (size)
            {
                case DiscreteSize.Small2x2:
                    if (drives.Count == 1)
                        RenderRingSmallSingle(context, w, h, drives[0], mode, fgColor, fgBrush, trackColor);
                    else
                        RenderRingSmallGrid(context, w, h, mode, isDark, fgColor, fgBrush, trackColor);
                    break;
                case DiscreteSize.Medium4x2:
                    RenderRingMediumRow(context, w, h, mode, isDark, fgColor, fgBrush, trackColor);
                    break;
                default:
                    RenderRingLargeList(context, w, h, mode, isDark, fgColor, fgBrush, trackColor);
                    break;
            }
            return;
        }

        switch (size)
        {
            case DiscreteSize.Small2x2:
                if (drives.Count == 1)
                    RenderBarSmallHero(context, w, h, drives[0], mode, isDark, fgColor, fgBrush, trackColor);
                else
                    RenderBarSmallStack(context, w, h, mode, isDark, fgColor, fgBrush, trackColor);
                break;
            case DiscreteSize.Medium4x2:
                RenderBarMedium(context, w, h, mode, isDark, fgColor, fgBrush, trackColor);
                break;
            default:
                RenderBarLarge(context, w, h, mode, isDark, fgColor, fgBrush, trackColor);
                break;
        }
    }

}
