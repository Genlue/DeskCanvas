using System.Globalization;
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

public sealed class HitokotoView : FixedWidgetBase<HitokotoModel>, IFramelessWidget
{
    private static readonly (int Columns, int Rows)[] Spans = [(2, 1), (2, 2), (4, 2), (4, 4)];
    protected override IReadOnlyList<(int Columns, int Rows)> SupportedSpans => Spans;

    public bool IsFrameless => Model.IsFrameless;

    private enum QuoteStyle
    {
        ModernQuote,
        PoeticCenter,
        MinimalCard,
    }

    /// <summary>Serif stack used by the PoeticCenter style (Chinese serif first, Latin serif fallback).</summary>
    private static readonly FontFamily SerifFont =
        new("Songti SC, SimSun, Noto Serif CJK SC, Source Han Serif SC, Georgia, serif");

    // Soft two-pass drop shadow used for frameless text so it stays legible over any wallpaper.
    private static readonly IBrush FramelessShadowNear = new SolidColorBrush(Color.FromArgb(0x8A, 0, 0, 0));
    private static readonly IBrush FramelessShadowFar = new SolidColorBrush(Color.FromArgb(0x46, 0, 0, 0));

    private HitokotoModel model => Model;
    private bool disposed => IsDisposed;
    private readonly DispatcherTimer refreshTimer;
    private readonly DispatcherTimer copyToastTimer;
    private readonly CancellationTokenSource lifetime = new();

    private HitokotoQuote currentQuote;
    private Rect copyBtnRect;
    private Rect likeBtnRect;
    private bool showCopiedBadge;
    private int fetchInFlight;
    private Point? lastDownPos;
    private bool isHovered;

    public HitokotoView() : this(new HitokotoModel(), null) { }

    public HitokotoView(HitokotoModel model, IWidgetSession? session = null)
        : base(model, session)
    {
        currentQuote = HitokotoService.GetFallbackQuote(Model);

        refreshTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(Math.Clamp(Model.RefreshMinutes, 5, 1440)) };
        refreshTimer.Tick += (_, _) => TriggerFetch();

        copyToastTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1400) };
        copyToastTimer.Tick += (_, _) =>
        {
            copyToastTimer.Stop();
            showCopiedBadge = false;
            InvalidateVisual();
        };
    }

    protected override void OnAttached()
    {
        UpdateTimer();
        TriggerFetch();
    }

    protected override void OnActiveStateChanged(bool isActive) => UpdateTimer();

    protected override void OnModelUpdated(HitokotoModel previous, HitokotoModel current, WidgetLayout layout)
    {
        UpdateTimer();
        if (FilterChanged(previous, current))
            TriggerFetch();

        // Frameless mode is resolved by the host's Widget; re-evaluate it after an IsFrameless toggle.
        try
        {
            (TopLevel.GetTopLevel(this) as DeskCanvas.Views.Widget)?.RefreshFramelessState();
        }
        catch
        {
            // Host not attached (preview / design surface) — nothing to refresh.
        }
    }

    private static bool FilterChanged(HitokotoModel previous, HitokotoModel current)
    {
        if (!string.Equals(previous.Category ?? "", current.Category ?? "", StringComparison.OrdinalIgnoreCase))
            return true;
        if (previous.MinLength != current.MinLength || previous.MaxLength != current.MaxLength)
            return true;
        if (!string.Equals((previous.CustomApiUrl ?? "").Trim(), (current.CustomApiUrl ?? "").Trim(), StringComparison.Ordinal))
            return true;

        var left = NormalizeCategorySet(previous.Categories);
        var right = NormalizeCategorySet(current.Categories);
        if (left.Length != right.Length) return true;
        for (var i = 0; i < left.Length; i++)
        {
            if (!string.Equals(left[i], right[i], StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    private static string[] NormalizeCategorySet(List<string>? categories) =>
        (categories ?? new List<string>())
            .Where(c => !string.IsNullOrWhiteSpace(c))
            .Select(c => c.Trim().ToLowerInvariant())
            .Distinct(StringComparer.Ordinal)
            .OrderBy(c => c, StringComparer.Ordinal)
            .ToArray();

    private void UpdateTimer()
    {
        var wanted = IsWidgetActive && model.RefreshMinutes > 0;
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
        if (IsDisposed || IsSuspended || !IsRenderActive) return;
        if (Interlocked.CompareExchange(ref fetchInFlight, 1, 0) != 0) return;

        var requestModel = model;
        _ = Task.Run(async () =>
        {
            try
            {
                var quote = await HitokotoService.FetchAsync(requestModel, lifetime.Token).ConfigureAwait(false);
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

    protected override void OnPointerEntered(PointerEventArgs e)
    {
        base.OnPointerEntered(e);
        if (isHovered) return;
        isHovered = true;
        if (model.AutoHideActions) InvalidateVisual();
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        if (!isHovered) return;
        isHovered = false;
        InvalidateVisual();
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

        if (model.ShowLikeCount && likeBtnRect.Width > 0 && likeBtnRect.Contains(up))
        {
            ToggleCurrentLike();
            e.Handled = true;
            return;
        }

        if (copyBtnRect.Width > 0 && copyBtnRect.Contains(up))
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

    private void ToggleCurrentLike()
    {
        if (string.IsNullOrWhiteSpace(currentQuote.Uuid)) return;
        HitokotoLikeStore.ToggleLike(currentQuote.Uuid);
        InvalidateVisual();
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

        copyBtnRect = default;
        likeBtnRect = default;

        var rect = new Rect(0, 0, width, height);
        var radius = WidgetHelper.ResolveCardCornerRadius(this);
        var mode = WidgetHelper.ResolveVisualMode(this);
        var isDark = WidgetHelper.IsDarkMode(this);
        var size = WidgetHelper.ResolveDiscreteSize(width, height);

        var frameless = model.IsFrameless;
        var style = NormalizeStyle(model.StyleMode);
        var isStrip = height <= 104 && width >= height * 1.5;
        var isCompact = size == DiscreteSize.Small2x2 && !isStrip;

        // Frameless text floats directly over the desktop; a plain rectangular clip still guards the bounds.
        using var clip = context.PushClip(frameless ? new RoundedRect(rect, 0) : new RoundedRect(rect, radius));

        // Card surface (skipped in frameless mode: no rounded background plate)
        if (!frameless)
        {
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
        }

        var primaryInk = mode switch
        {
            VisualMode.ClearDimmed => WidgetHelper.ResolveMonoColor(this, Colors.White),
            VisualMode.Tinted => WidgetHelper.ResolveTintRole(this, WidgetHelper.TintRole.Primary, Colors.White),
            _ => WidgetHelper.FullColorPrimaryInk(isDark),
        };
        var secondaryInk = mode switch
        {
            VisualMode.ClearDimmed => WidgetHelper.WithAlpha(WidgetHelper.ResolveMonoColor(this, Colors.White), 0.74),
            VisualMode.Tinted => WidgetHelper.ResolveTintRole(this, WidgetHelper.TintRole.Secondary, Color.FromArgb(190, 255, 255, 255)),
            _ => WidgetHelper.FullColorSecondaryInk(isDark),
        };
        var pillFill = mode switch
        {
            VisualMode.ClearDimmed => Color.FromArgb(42, 255, 255, 255),
            VisualMode.Tinted => WidgetHelper.WithAlpha(WidgetHelper.ResolveTintRole(this, WidgetHelper.TintRole.FillStrong, Colors.White), 0.35),
            _ => isDark ? Color.FromArgb(34, 255, 255, 255) : Color.FromArgb(16, 0, 0, 0),
        };

        var pad = isStrip ? 12.0 : (size == DiscreteSize.Large4x4 ? 20.0 : 14.0);
        var topRowY = pad;

        var showActions = !model.AutoHideActions || isHovered || IsPointerOver;
        var showTopBar = !isStrip && showActions;

        // ---------------- Top action bar (category badge / copy / like) ----------------
        if (showTopBar)
        {
            if (showCopiedBadge || model.ShowCategoryBadge)
            {
                var headerText = showCopiedBadge
                    ? "已复制"
                    : HitokotoService.GetCategoryLabel(currentQuote.TypeCode);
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

            // Like pill (heart + count) sits left of the copy button
            if (model.ShowLikeCount)
                DrawLikePill(context, topRowY, pad, pillFill, secondaryInk, isDark);
        }

        // ---------------- Attribution (bottom) ----------------
        var bodyFont = ResolveBodyFont(style);
        var sourceText = model.ShowSource ? currentQuote.FormattedSource : string.Empty;
        double bottomReserve = pad;
        if (!string.IsNullOrEmpty(sourceText))
        {
            var srcSize = isStrip ? 10.0 : (size == DiscreteSize.Large4x4 ? 12.5 : 11.0);
            var maxSrcW = Math.Max(40, width - pad * 2);
            var srcFt = new FormattedText(
                $"— {sourceText}",
                CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                new Typeface(bodyFont, FontStyle.Normal, FontWeight.Medium),
                srcSize,
                new SolidColorBrush(secondaryInk))
            {
                MaxTextWidth = maxSrcW,
                MaxLineCount = 1,
                Trimming = TextTrimming.CharacterEllipsis,
            };
            var srcX = style == QuoteStyle.PoeticCenter
                ? pad + Math.Max(0, (maxSrcW - srcFt.Width) * 0.5)
                : width - pad - srcFt.Width;
            DrawTextMaybeShadow(context, srcFt, new Point(srcX, height - pad - srcFt.Height), frameless);
            bottomReserve = pad + srcFt.Height + 8;
        }

        // ---------------- Main quote body ----------------
        var bodyTop = isStrip ? pad : topRowY + 28;
        var bodyHeight = Math.Max(24, height - bodyTop - bottomReserve);
        var bodyWidth = Math.Max(40, width - pad * 2);

        var quoteLength = currentQuote.Text.Length;
        var autoFontSize = isStrip
            ? (quoteLength > 24 ? 12.0 : 13.5)
            : size switch
            {
                DiscreteSize.Large4x4 => quoteLength > 36 ? 18.0 : 22.0,
                DiscreteSize.Medium4x2 => quoteLength > 34 ? 14.5 : 17.0,
                _ => quoteLength > 26 ? 13.0 : 15.0,
            };
        var bodyFontSize = model.FontSize > 0 ? Math.Clamp(model.FontSize, 11, 32) : autoFontSize;
        var lineHeight = Math.Round(bodyFontSize * (style == QuoteStyle.PoeticCenter ? 1.6 : 1.42));

        var quoteFt = new FormattedText(
            currentQuote.Text,
            CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            new Typeface(bodyFont, FontStyle.Normal, FontWeight.Medium),
            bodyFontSize,
            new SolidColorBrush(primaryInk))
        {
            MaxTextWidth = bodyWidth,
            MaxTextHeight = bodyHeight,
            Trimming = TextTrimming.CharacterEllipsis,
            LineHeight = lineHeight,
            TextAlignment = style == QuoteStyle.PoeticCenter ? TextAlignment.Center : TextAlignment.Left,
        };

        // Style-specific decoration drawn behind the body text.
        if (style == QuoteStyle.ModernQuote && !isStrip)
        {
            var watermarkSize = size == DiscreteSize.Large4x4 ? 96.0 : (isCompact ? 58.0 : 72.0);
            var watermark = new FormattedText(
                "“",
                CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                new Typeface(SerifFont, FontStyle.Normal, FontWeight.Bold),
                watermarkSize,
                new SolidColorBrush(WidgetHelper.WithAlpha(primaryInk, mode == VisualMode.ClearDimmed ? 0.15 : 0.10)));
            context.DrawText(watermark, new Point(pad - 6, topRowY + 16));
        }

        var quoteY = style == QuoteStyle.PoeticCenter
            ? bodyTop + Math.Max(0, (bodyHeight - quoteFt.Height) * 0.5)
            : bodyTop + Math.Max(0, (bodyHeight - quoteFt.Height) * 0.42);
        DrawTextMaybeShadow(context, quoteFt, new Point(pad, quoteY), frameless);

        // Subtle outer border (not drawn when frameless)
        if (!frameless)
        {
            var borderColor = mode == VisualMode.ClearDimmed
                ? Color.FromArgb(45, 255, 255, 255)
                : isDark ? Color.FromArgb(28, 255, 255, 255) : Color.FromArgb(18, 0, 0, 0);
            context.DrawRectangle(null, new Pen(new SolidColorBrush(borderColor), 1.0), new RoundedRect(rect.Deflate(0.5), Math.Max(0, radius - 0.5)));
        }
    }

    private static QuoteStyle NormalizeStyle(string? style) => style?.Trim() switch
    {
        "PoeticCenter" => QuoteStyle.PoeticCenter,
        "MinimalCard" => QuoteStyle.MinimalCard,
        _ => QuoteStyle.ModernQuote,
    };

    private FontFamily ResolveBodyFont(QuoteStyle style)
    {
        var custom = model.FontFamily?.Trim();
        if (!string.IsNullOrEmpty(custom))
        {
            try { return new FontFamily(custom); }
            catch { }
        }
        return style == QuoteStyle.PoeticCenter ? SerifFont : WidgetHelper.AppleFont;
    }

    /// <summary>Draws text, preceded by a soft dark shadow pass when the widget is frameless.</summary>
    private static void DrawTextMaybeShadow(DrawingContext context, FormattedText ft, Point origin, bool shadow)
    {
        if (shadow)
        {
            var near = ft.BuildGeometry(new Point(origin.X, origin.Y + 1.0));
            if (near != null)
                context.DrawGeometry(FramelessShadowNear, null, near);
            var far = ft.BuildGeometry(new Point(origin.X + 0.5, origin.Y + 2.2));
            if (far != null)
                context.DrawGeometry(FramelessShadowFar, null, far);
        }
        context.DrawText(ft, origin);
    }

    private void DrawLikePill(DrawingContext context, double topRowY, double pad, Color pillFill, Color secondaryInk, bool isDark)
    {
        var liked = HitokotoLikeStore.IsLiked(currentQuote.Uuid);
        var count = Math.Max(0, currentQuote.Likes) + (liked ? 1 : 0);
        var likedColor = WidgetHelper.FullColorAccentRed(isDark);
        var ink = liked ? likedColor : secondaryInk;

        var countFt = new FormattedText(
            count.ToString(CultureInfo.InvariantCulture),
            CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            new Typeface(WidgetHelper.AppleFont, FontStyle.Normal, FontWeight.SemiBold),
            10.5,
            new SolidColorBrush(ink));

        const double heartSize = 10.5;
        const double padX = 8;
        const double gap = 4;
        const double pillH = 24;

        var pillW = padX + heartSize + gap + countFt.Width + padX;
        var pillRight = copyBtnRect.Left - 6;
        // Leave room for the left-hand badge; hide the pill on narrow cards instead of overlapping it.
        if (pillRight - pillW < pad + 44) return;

        likeBtnRect = new Rect(pillRight - pillW, topRowY - 1, pillW, pillH);
        context.DrawRectangle(new SolidColorBrush(pillFill), null, new RoundedRect(likeBtnRect, 8));

        var heartCenter = new Point(likeBtnRect.Left + padX + heartSize * 0.5, likeBtnRect.Center.Y);
        DrawHeart(context, heartCenter, heartSize, liked, ink);
        context.DrawText(countFt, new Point(likeBtnRect.Left + padX + heartSize + gap, likeBtnRect.Top + (pillH - countFt.Height) * 0.5));
    }

    private static void DrawHeart(DrawingContext context, Point center, double size, bool filled, Color color)
    {
        var s = size * 0.5;
        var x = center.X;
        var y = center.Y;
        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            ctx.BeginFigure(new Point(x, y + s * 0.95), true);
            ctx.CubicBezierTo(new Point(x - s * 1.25, y + s * 0.05), new Point(x - s * 1.25, y - s * 1.15), new Point(x - s * 0.55, y - s * 1.15));
            ctx.CubicBezierTo(new Point(x - s * 0.22, y - s * 1.15), new Point(x, y - s * 0.85), new Point(x, y - s * 0.5));
            ctx.CubicBezierTo(new Point(x, y - s * 0.85), new Point(x + s * 0.22, y - s * 1.15), new Point(x + s * 0.55, y - s * 1.15));
            ctx.CubicBezierTo(new Point(x + s * 1.25, y - s * 1.15), new Point(x + s * 1.25, y + s * 0.05), new Point(x, y + s * 0.95));
            ctx.EndFigure(true);
        }

        if (filled)
        {
            context.DrawGeometry(new SolidColorBrush(color), null, geometry);
        }
        else
        {
            var pen = new Pen(new SolidColorBrush(color), 1.15, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
            context.DrawGeometry(null, pen, geometry);
        }
    }

    private static void DrawCopyIcon(DrawingContext context, Point center, Color color)
    {
        var pen = new Pen(new SolidColorBrush(color), 1.25, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
        var front = new Rect(center.X - 4.5, center.Y - 2.5, 6.5, 7.5);
        var back = new Rect(center.X - 2.0, center.Y - 5.0, 6.5, 7.5);
        context.DrawRectangle(null, pen, new RoundedRect(back, 1.5));
        context.DrawRectangle(null, pen, new RoundedRect(front, 1.5));
    }

    protected override void OnDispose()
    {
        refreshTimer.Stop();
        copyToastTimer.Stop();
        try { lifetime.Cancel(); } catch { }
        lifetime.Dispose();
    }
}
