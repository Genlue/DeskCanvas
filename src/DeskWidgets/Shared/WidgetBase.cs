using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using DeskCanvas.Contracts;
using DeskCanvas.Core.Interfaces;
using DeskCanvas.Core.Models;
using DeskCanvas.Runtime;

namespace DeskWidgets.Helpers;

/// <summary>
/// Unified base class for all DeskCanvas widgets.
/// Centralizes lifecycle management (visual tree attach/detach, fullscreen suspend/resume,
/// session activity gating, managed timers, theme/resource change invalidation, and typed JSON settings refresh)
/// so individual widgets only focus on rendering and domain logic.
/// </summary>
public abstract class DeskWidgetBase<TModel> :
    UserControl,
    IWidgetSelfRefreshing,
    IWidgetSuspendable,
    IWidgetActivityConsumer,
    IWidgetSurfaceHints,
    ILinkedNativeAppWidget,
    IDisposable
    where TModel : class, new()
{
    private readonly List<DispatcherTimer> managedTimers = [];
    private bool isAttached;
    private bool isSuspended;
    private bool isRenderActive;
    private bool isDisposed;
    private bool wasActive;

    protected TModel Model { get; set; }
    protected IWidgetSession? Session { get; }

    protected bool IsAttached => isAttached;
    protected bool IsSuspended => isSuspended;
    protected bool IsRenderActive => isRenderActive;
    protected bool IsDisposed => isDisposed;
    protected bool IsPreviewMode => (Session?.Activity.IsPreview ?? false) || DeskCanvas.Services.WidgetPreviewExporter.IsExporting;

    /// <summary>
    /// True only when the widget is attached to the visual tree, not suspended by fullscreen,
    /// active in its runtime session, and not disposed. Managed timers run strictly when this is true.
    /// </summary>
    protected bool IsWidgetActive => isAttached && !isSuspended && isRenderActive && !isDisposed;

    // IWidgetSurfaceHints / ILinkedNativeAppWidget defaults (override per widget when needed)
    public virtual string? ColorfulBackgroundResourceKey => null;
    public virtual bool AllowsCardOverflow => false;
    public virtual bool UsesGlassFrameInColorful => false;
    public virtual string? LinkedNativeAppId => null;

    protected DeskWidgetBase(TModel? model = null, IWidgetSession? session = null, bool flushCard = true)
    {
        Model = model ?? new TModel();
        Session = session;
        isRenderActive = session?.Activity.RenderActive ?? true;

        if (flushCard)
        {
            Classes.Add("Flush");
            Margin = new Thickness(0);
        }

        AttachedToVisualTree += OnVisualTreeAttached;
        DetachedFromVisualTree += OnVisualTreeDetached;
        ActualThemeVariantChanged += OnThemeChangedInternal;
        ResourcesChanged += OnResourcesChangedInternal;
    }

    /// <summary>
    /// Registers a managed <see cref="DispatcherTimer"/> whose Start/Stop state is automatically
    /// synchronized with <see cref="IsWidgetActive"/> (attach/detach, fullscreen suspend/resume,
    /// session activity, and disposal).
    /// </summary>
    protected DispatcherTimer RegisterTimer(TimeSpan interval, Action onTick)
    {
        var timer = new DispatcherTimer { Interval = interval };
        timer.Tick += (_, _) =>
        {
            if (IsWidgetActive)
                onTick();
        };
        managedTimers.Add(timer);
        if (IsWidgetActive)
            timer.Start();
        return timer;
    }

    private static readonly JsonSerializerOptions CaseInsensitiveJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    public void Refresh(WidgetLayout layout)
    {
        if (isDisposed) return;

        var previous = Model;
        if (layout.Settings is { ValueKind: JsonValueKind.Object } settings)
        {
            try
            {
                var updated = settings.Deserialize<TModel>(CaseInsensitiveJsonOptions);
                if (updated != null)
                    Model = updated;
            }
            catch
            {
                // Keep previous valid model on malformed settings JSON.
            }
        }

        OnModelUpdated(previous, Model, layout);
        InvalidateVisual();
    }

    public void OnSessionActivity(ActivitySnapshot activity)
    {
        if (isDisposed) return;
        isRenderActive = activity.RenderActive;
        SyncActiveState();
    }

    public void Suspend()
    {
        if (isSuspended || isDisposed) return;
        isSuspended = true;
        SyncActiveState();
        OnSuspend();
    }

    public void Resume()
    {
        if (!isSuspended || isDisposed) return;
        isSuspended = false;
        OnResume();
        SyncActiveState();
        if (IsWidgetActive)
            InvalidateVisual();
    }

    public void Dispose()
    {
        if (isDisposed) return;
        isDisposed = true;
        SyncActiveState();
        managedTimers.Clear();
        AttachedToVisualTree -= OnVisualTreeAttached;
        DetachedFromVisualTree -= OnVisualTreeDetached;
        ActualThemeVariantChanged -= OnThemeChangedInternal;
        ResourcesChanged -= OnResourcesChangedInternal;
        OnDispose();
        GC.SuppressFinalize(this);
    }

    private void OnVisualTreeAttached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        isAttached = true;
        OnAttached();
        SyncActiveState();
    }

    private void OnVisualTreeDetached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        isAttached = false;
        SyncActiveState();
        OnDetached();
    }

    private void OnThemeChangedInternal(object? sender, EventArgs e)
    {
        if (isDisposed) return;
        OnThemeOrResourcesChanged();
        InvalidateVisual();
    }

    private void OnResourcesChangedInternal(object? sender, ResourcesChangedEventArgs e)
    {
        if (isDisposed) return;
        OnThemeOrResourcesChanged();
        InvalidateVisual();
    }

    private void SyncActiveState()
    {
        var active = IsWidgetActive;
        for (var i = 0; i < managedTimers.Count; i++)
        {
            var t = managedTimers[i];
            if (active)
            {
                if (!t.IsEnabled) t.Start();
            }
            else
            {
                if (t.IsEnabled) t.Stop();
            }
        }

        if (active != wasActive)
        {
            wasActive = active;
            OnActiveStateChanged(active);
        }
    }

    protected VisualMode ResolveVisualMode() => WidgetHelper.ResolveVisualMode(this);
    protected bool IsDarkMode => WidgetHelper.IsDarkMode(this);

    protected virtual void OnAttached() { }
    protected virtual void OnDetached() { }
    protected virtual void OnThemeOrResourcesChanged() { }
    protected virtual void OnModelUpdated(TModel previous, TModel current, WidgetLayout layout) { }
    protected virtual void OnActiveStateChanged(bool isActive) { }
    protected virtual void OnSuspend() { }
    protected virtual void OnResume() { }
    protected virtual void OnDispose() { }
}

/// <summary>
/// Base class for fixed-span discrete widgets implementing <see cref="IFixedSizeWidget"/>.
/// Eliminates repetitive <c>AllowedBaseSpans</c> / <c>PresetSpans</c> / <c>IsAllowedSpan</c> / <c>SnapSpan</c> boilerplate.
/// </summary>
public abstract class FixedWidgetBase<TModel> : DeskWidgetBase<TModel>, IFixedSizeWidget
    where TModel : class, new()
{
    protected FixedWidgetBase(TModel? model = null, IWidgetSession? session = null, bool flushCard = true)
        : base(model, session, flushCard)
    {
    }

    protected abstract IReadOnlyList<(int Columns, int Rows)> SupportedSpans { get; }

    public IReadOnlyList<(int Columns, int Rows)> AllowedBaseSpans => SupportedSpans;
    public virtual IReadOnlyList<(int Columns, int Rows)> PresetSpans => SupportedSpans;
    public bool IsAllowedSpan(int columns, int rows) => WidgetHelper.IsAllowedSpan(columns, rows, SupportedSpans);
    public (int Columns, int Rows) SnapSpan(int columns, int rows) => WidgetHelper.SnapSpan(columns, rows, SupportedSpans);
}
