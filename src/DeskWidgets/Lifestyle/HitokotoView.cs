using System.Globalization;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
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

public sealed class HitokotoView : UserControl, IFixedSizeWidget, IWidgetSelfRefreshing, IWidgetSuspendable, IWidgetSurfaceHints, IWidgetActivityConsumer, IDisposable
{
    private static readonly (int Columns, int Rows)[] SupportedSpans =
    [
        (2, 2),
        (4, 2),
        (4, 4),
    ];

    public IReadOnlyList<(int Columns, int Rows)> AllowedBaseSpans => SupportedSpans;
    public IReadOnlyList<(int Columns, int Rows)> PresetSpans => SupportedSpans;
    public bool IsAllowedSpan(int columns, int rows) => WidgetHelper.IsAllowedSpan(columns, rows, SupportedSpans);
    public (int Columns, int Rows) SnapSpan(int columns, int rows) => WidgetHelper.SnapSpan(columns, rows, SupportedSpans);

    public string? ColorfulBackgroundResourceKey => null;
    public bool AllowsCardOverflow => false;
    public bool UsesGlassFrameInColorful => false;

    private HitokotoModel model;
    private readonly IWidgetSession? session;
    private readonly DispatcherTimer refreshTimer;
    private readonly DispatcherTimer copyToastTimer;
    private readonly CancellationTokenSource lifetime = new();

    private HitokotoQuote currentQuote;
    private Rect copyBtnRect;
    private bool showCopiedBadge;
    private int fetchInFlight;
    private Point? lastDownPos;

    private bool renderActive;
    private bool isSuspended;
    private bool isAttached;
    private bool disposed;

    public HitokotoView() : this(new HitokotoModel(), null) { }

    public HitokotoView(HitokotoModel model, IWidgetSession? session = null)
    {
        this.model = model ?? new HitokotoModel();
        this.session = session;
        renderActive = session?.Activity.RenderActive ?? true;
        currentQuote = HitokotoService.GetFallbackQuote(this.model.Category);

        refreshTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(Math.Clamp(this.model.RefreshMinutes, 5, 1440)) };
        refreshTimer.Tick += (_, _) => TriggerFetch();

        copyToastTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1400) };
        copyToastTimer.Tick += (_, _) =>
        {
            copyToastTimer.Stop();
            showCopiedBadge = false;
            InvalidateVisual();
        };

        Classes.Add("Flush");
        Margin = new Thickness(0);

        AttachedToVisualTree += (_, _) =>
        {
            isAttached = true;
            UpdateTimer();
            TriggerFetch();
        };
        DetachedFromVisualTree += (_, _) =>
        {
            isAttached = false;
            UpdateTimer();
        };
        ActualThemeVariantChanged += (_, _) => InvalidateVisual();
        ResourcesChanged += (_, _) => InvalidateVisual();
    }

    public void Refresh(WidgetLayout layout)
    {
        var oldCategory = model.Category;
        if (layout.Settings is { ValueKind: JsonValueKind.Object } settings)
        {
            try
            {
                var updated = settings.Deserialize<HitokotoModel>();
                if (updated != null)
                    model = updated;
            }
            catch { }
        }

        UpdateTimer();
        InvalidateVisual();
        if (!string.Equals(oldCategory, model.Category, StringComparison.OrdinalIgnoreCase))
            TriggerFetch();
    }

    public void OnSessionActivity(ActivitySnapshot activity)
    {
        if (session == null) return;
        renderActive = activity.RenderActive;
        UpdateTimer();
    }

    public void Suspend()
    {
        isSuspended = true;
        UpdateTimer();
    }

    public void Resume()
    {
        isSuspended = false;
        UpdateTimer();
    }

    private void UpdateTimer()
    {
        var wanted = isAttached && !isSuspended && renderActive && !disposed && model.RefreshMinutes > 0;
        if (wanted)
        {
            refreshTimer.Interval = TimeSpan.FromMinutes(Math.Clamp(model.RefreshMinutes, 5, 1440));
            if (!refreshTimer.IsEnabled)
                refreshTimer.Start();
        }
        else if (refreshTimer.IsEnabled)
        {
            refreshTimer.Stop();
        }
    }

    private void TriggerFetch()
    {
        if (disposed || isSuspended || !renderActive) return;
        if (Interlocked.CompareExchange(ref fetchInFlight, 1, 0) != 0) return;

        var category = model.Category;
        _ = Task.Run(async () =>
        {
            try
            {
                var quote = await HitokotoService.FetchAsync(category, lifetime.Token).ConfigureAwait(false);
                if (disposed) return;

                Dispatcher.UIThread.Post(() =>
                {
                    if (disposed) return;
                    currentQuote = quote;
                    InvalidateVisual();
                }, DispatcherPriority.Background);
            }
            catch { }
            finally
            {
                Interlocked.Exchange(ref fetchInFlight, 0);
            }
        });
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        lastDownPos = e.GetPosition(this);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (lastDownPos is not { } down) return;
        lastDownPos = null;

        var up = e.GetPosition(this);
        if (Math.Abs(up.X - down.X) > 8 || Math.Abs(up.Y - down.Y) > 8) return;

        if (copyBtnRect.Contains(up))
        {
            _ = CopyCurrentQuoteAsync();
            e.Handled = true;
            return;
        }

        if (model.ClickToRefresh)
        {
            TriggerFetch();
            e.Handled = true;
        }
    }

    private async Task CopyCurrentQuoteAsync()
    {
        try
        {
            var top = TopLevel.GetTopLevel(this);
            if (top?.Clipboard == null) return;
            var src = currentQuote.FormattedSource;
            var full = string.IsNullOrEmpty(src) ? currentQuote.Text : $"{currentQuote.Text} —— {src}";
            await top.Clipboard.SetTextAsync(full);

            showCopiedBadge = true;
            copyToastTimer.Stop();
            copyToastTimer.Start();
            InvalidateVisual();
        }
        catch { }
    }

    public override void Render(DrawingContext context)
    {
        var width = Bounds.Width;
        var height = Bounds.Height;
        if (width <= 1 || height <= 1) return;

        var rect = new Rect(0, 0, width, height);
        var radius = WidgetHelper.ResolveCardCornerRadius(this);
        var mode = WidgetHelper.ResolveVisualMode(this);
        var isDark = WidgetHelper.IsDarkMode(this);
        var size = WidgetHelper.ResolveDiscreteSize(width, height);

        using var clip = context.PushClip(new RoundedRect(rect, radius));

        // Card surface
        if (mode == VisualMode.FullColor)
        {
            var bg = isDark ? Color.Parse("#1C1C1E") : Color.Parse("#FFFFFF");
            context.FillRectangle(new SolidColorBrush(bg), rect);
        }
        else if (mode == VisualMode.Tinted)
        {
            var tintFill = WidgetHelper.ResolveTintRole(this, WidgetHelper.TintRole.Fill, Color.FromArgb(40, 255, 255, 255));
            context.FillRectangle(new SolidColorBrush(WidgetHelper.WithAlpha(tintFill, 0.25)), rect);
        }

        var primaryInk = mode switch
        {
            VisualMode.ClearDimmed => Colors.White,
            VisualMode.Tinted => WidgetHelper.ResolveTintRole(this, WidgetHelper.TintRole.Primary, Colors.White),
            _ => WidgetHelper.FullColorPrimaryInk(isDark),
        };
        var secondaryInk = mode switch
        {
            VisualMode.ClearDimmed => Color.FromArgb(188, 255, 255, 255),
            VisualMode.Tinted => WidgetHelper.ResolveTintRole(this, WidgetHelper.TintRole.Secondary, Color.FromArgb(190, 255, 255, 255)),
            _ => WidgetHelper.FullColorSecondaryInk(isDark),
        };
        var pillFill = mode switch
        {
            VisualMode.ClearDimmed => Color.FromArgb(42, 255, 255, 255),
            VisualMode.Tinted => WidgetHelper.WithAlpha(WidgetHelper.ResolveTintRole(this, WidgetHelper.TintRole.FillStrong, Colors.White), 0.35),
            _ => isDark ? Color.FromArgb(34, 255, 255, 255) : Color.FromArgb(16, 0, 0, 0),
        };

        var pad = size == DiscreteSize.Large4x4 ? 20.0 : 14.0;
        var topRowY = pad;

        // Top-left category badge or quote mark
        var headerText = showCopiedBadge
            ? "已复制"
            : (model.ShowCategoryBadge ? HitokotoService.GetCategoryLabel(currentQuote.TypeCode) : "“");

        if (showCopiedBadge || model.ShowCategoryBadge)
        {
            var badgeFt = new FormattedText(
                headerText,
                CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.SemiBold),
                10.5,
                new SolidColorBrush(secondaryInk));
            var badgeRect = new Rect(pad, topRowY, badgeFt.Width + 14, badgeFt.Height + 6);
            context.DrawRectangle(new SolidColorBrush(pillFill), null, new RoundedRect(badgeRect, badgeRect.Height * 0.5));
            context.DrawText(badgeFt, new Point(badgeRect.Left + 7, badgeRect.Top + 3));
        }

        // Top-right copy pill button
        const double btnSize = 24;
        copyBtnRect = new Rect(width - pad - btnSize, topRowY - 1, btnSize, btnSize);
        context.DrawRectangle(new SolidColorBrush(pillFill), null, new RoundedRect(copyBtnRect, 8));
        DrawCopyIcon(context, copyBtnRect.Center, secondaryInk);

        // Bottom attribution
        var sourceText = model.ShowSource ? currentQuote.FormattedSource : string.Empty;
        double bottomReserve = pad;
        if (!string.IsNullOrEmpty(sourceText))
        {
            var srcFt = new FormattedText(
                $"— {sourceText}",
                CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.Medium),
                size == DiscreteSize.Large4x4 ? 12.5 : 11,
                new SolidColorBrush(secondaryInk))
            {
                MaxTextWidth = Math.Max(40, width - pad * 2),
                MaxLineCount = 1,
                Trimming = TextTrimming.CharacterEllipsis
            };
            context.DrawText(srcFt, new Point(width - pad - srcFt.Width, height - pad - srcFt.Height));
            bottomReserve = pad + srcFt.Height + 8;
        }

        // Main quote body (vertically centered between header and attribution)
        var bodyTop = topRowY + 28;
        var bodyHeight = Math.Max(28, height - bodyTop - bottomReserve);
        var bodyWidth = Math.Max(40, width - pad * 2);

        var baseFontSize = size switch
        {
            DiscreteSize.Large4x4 => currentQuote.Text.Length > 36 ? 18.0 : 22.0,
            DiscreteSize.Medium4x2 => currentQuote.Text.Length > 34 ? 14.5 : 17.0,
            _ => currentQuote.Text.Length > 26 ? 13.0 : 15.0,
        };

        var quoteFt = new FormattedText(
            currentQuote.Text,
            CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.Medium),
            baseFontSize,
            new SolidColorBrush(primaryInk))
        {
            MaxTextWidth = bodyWidth,
            MaxTextHeight = bodyHeight,
            Trimming = TextTrimming.CharacterEllipsis,
            LineHeight = baseFontSize * 1.42
        };

        var quoteY = bodyTop + Math.Max(0, (bodyHeight - quoteFt.Height) * 0.45);
        context.DrawText(quoteFt, new Point(pad, quoteY));

        // Subtle outer border
        var borderColor = mode == VisualMode.ClearDimmed
            ? Color.FromArgb(45, 255, 255, 255)
            : isDark ? Color.FromArgb(28, 255, 255, 255) : Color.FromArgb(18, 0, 0, 0);
        context.DrawRectangle(null, new Pen(new SolidColorBrush(borderColor), 1.0), new RoundedRect(rect.Deflate(0.5), Math.Max(0, radius - 0.5)));
    }

    private static void DrawCopyIcon(DrawingContext context, Point center, Color color)
    {
        var pen = new Pen(new SolidColorBrush(color), 1.25, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
        var front = new Rect(center.X - 4.5, center.Y - 2.5, 6.5, 7.5);
        var back = new Rect(center.X - 2.0, center.Y - 5.0, 6.5, 7.5);
        context.DrawRectangle(null, pen, new RoundedRect(back, 1.5));
        context.DrawRectangle(null, pen, new RoundedRect(front, 1.5));
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        refreshTimer.Stop();
        copyToastTimer.Stop();
        try { lifetime.Cancel(); } catch { }
        lifetime.Dispose();
    }
}
