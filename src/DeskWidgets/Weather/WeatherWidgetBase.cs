using Avalonia.Threading;
using DeskCanvas.Contracts;
using DeskCanvas.Core.Models;
using DeskWidgets.Helpers;
using DeskWidgets.Models;
using DeskWidgets.Services;

namespace DeskWidgets.Views;

/// <summary>
/// Shared base class for all 5 Weather widgets (WeatherForecast, DailyWeather,
/// WeatherDetails, SunriseSunset, MoonPhase). Unifies fallback snapshot creation,
/// 20-minute live polling, cancellation on detach/suspend/dispose, and live settings refresh.
/// </summary>
public abstract class WeatherWidgetBase : FixedWidgetBase<WeatherModel>
{
    public override string? LinkedNativeAppId => "weather";
    private CancellationTokenSource? fetchCts;
    protected WeatherSnapshot Snapshot { get; private set; }
    protected WeatherSnapshot snapshot => Snapshot;
    protected WeatherModel model => Model;

    protected WeatherWidgetBase(WeatherModel? model = null, IWidgetSession? session = null)
        : base(model, session)
    {
        var initialCity = !string.IsNullOrWhiteSpace(Model.CityName)
            ? Model.CityName
            : (WeatherService.ReadHostDefaultRegion()?.Name ?? "当前位置");
        Snapshot = IsPreviewMode
            ? WeatherService.CreateFallbackSnapshot(initialCity)
            : WeatherService.CreateUnavailableSnapshot(initialCity, "加载中...");

        RegisterTimer(TimeSpan.FromMinutes(20), () => _ = FetchLiveAsync());
    }

    protected override void OnActiveStateChanged(bool isActive)
    {
        if (isActive && !IsPreviewMode)
        {
            _ = FetchLiveAsync();
        }
        else if (!isActive)
        {
            CancelPendingFetch();
        }
    }

    protected override void OnModelUpdated(WeatherModel previous, WeatherModel current, WidgetLayout layout)
    {
        var changed = !string.Equals(previous.CityName?.Trim(), current.CityName?.Trim(), StringComparison.OrdinalIgnoreCase)
            || previous.Latitude != current.Latitude
            || previous.Longitude != current.Longitude
            || previous.UseFahrenheit != current.UseFahrenheit;
        if (changed && !IsPreviewMode)
            _ = FetchLiveAsync();
    }

    protected override void OnDispose()
    {
        CancelPendingFetch();
    }

    private void CancelPendingFetch()
    {
        try { fetchCts?.Cancel(); } catch { }
        try { fetchCts?.Dispose(); } catch { }
        fetchCts = null;
    }

    protected async Task FetchLiveAsync()
    {
        if (IsPreviewMode) return;
        CancelPendingFetch();
        if (IsDisposed) return;

        var cts = new CancellationTokenSource();
        fetchCts = cts;
        var ct = cts.Token;

        try
        {
            var data = await WeatherService.FetchAsync(Model, ct);
            if (!ct.IsCancellationRequested && !IsDisposed)
            {
                Snapshot = data;
                Dispatcher.UIThread.Post(() =>
                {
                    if (!IsDisposed) InvalidateVisual();
                });
            }
        }
        catch (OperationCanceledException) { }
        catch { }
    }
}
