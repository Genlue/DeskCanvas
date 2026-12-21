using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DeskCanvas.Core.Interfaces;
using DeskCanvas.Core.Models;
using DeskCanvas.Core.Models.Settings;
using DeskCanvas.Contracts;
using DeskCanvas.Locales;
using DeskCanvas.Runtime;
using DeskCanvas.Services;
using DeskCanvas.UI.Animation;
using DeskCanvas.Views.Controls;

namespace DeskCanvas.Views;

public partial class Widget
{
    public void EditWidget()
    {
        var id = widgetLayoutProvider.Get().InstanceId;
        if (App.Services?.GetService(typeof(IGlassUiShellService)) is IGlassUiShellService glassShell
            && id != Guid.Empty
            && glassShell.TryOpenWidgetSettings(id.ToString()))
        {
            return;
        }
        editWidgetWindow?.Invoke().Show();
    }

    public Guid WidgetInstanceId => widgetLayoutProvider.Get().InstanceId;

    public void OpenNativeEditWidget() => editWidgetWindow?.Invoke().Show();

    public (int Columns, int Rows) ResizeFromIpc(int columns, int rows)
    {
        var c = Math.Clamp(columns, 1, 24);
        var r = Math.Clamp(rows, 1, 24);
        if (FixedSizeWidget is { } fixedWidget && !fixedWidget.IsAllowedSpan(c, r))
        {
            (c, r) = fixedWidget.SnapSpan(c, r);
        }
        ApplySpan(c, r);
        return (c, r);
    }

    public void ApplySettingsFromIpc(System.Text.Json.JsonElement settings)
    {
        var current = widgetLayoutProvider.Get();
        widgetLayoutProvider.Save(current with { Settings = settings.Clone() });
    }

    public void RemoveFromIpc()
    {
        widgetLayoutProvider.Remove();
        Close();
    }

    private IFixedSizeWidget? FixedSizeWidget => ContentPresenter.Content as IFixedSizeWidget;
    public bool IsFixedWidget => FixedSizeWidget != null;
    public bool IsFixed2x1Widget => FixedSizeWidget != null && FixedSizeWidget.AllowedBaseSpans.Contains((4, 2));
    public bool IsFixedSquareWidget => FixedSizeWidget != null && FixedSizeWidget.AllowedBaseSpans.Contains((1, 1));
    public bool IsFixed2x2SquareWidget => FixedSizeWidget != null && FixedSizeWidget.AllowedBaseSpans.Contains((2, 2));
    public bool IsMapWidget => ContentPresenter.Content?.GetType().Name == "MapView";

    public void SetFixedSpanPreset(string spanTag)
    {
        if (spanTag.Split('x') is [string cStr, string rStr]
            && int.TryParse(cStr, out var c) && int.TryParse(rStr, out var r))
        {
            _ = Resize(c, r);
        }
    }

    /// <summary>
    /// Context-menu stepper value: the widget's column span. Setting it resizes
    /// the widget to the new span (the 300 ms transition and the post-animation
    /// snap/lock happen inside <see cref="Resize"/>).
    /// </summary>
    public decimal? SizeColumnsValue
    {
        get => CurrentSpan.Columns;
        set
        {
            var (columns, rows) = CurrentSpan;
            if (value is not { } target) return;
            var next = Math.Clamp((int) Math.Round(target), 1, 999);
            if (next == columns) return;
            ApplySpan(next, rows);
        }
    }

    /// <summary>Context-menu stepper value: the widget's row span (see <see cref="SizeColumnsValue"/>).</summary>
    public decimal? SizeRowsValue
    {
        get => CurrentSpan.Rows;
        set
        {
            var (columns, rows) = CurrentSpan;
            if (value is not { } target) return;
            var next = Math.Clamp((int) Math.Round(target), 1, 999);
            if (next == rows) return;
            ApplySpan(columns, next);
        }
    }

    /// <summary>Current column span, as shown in the context menu's size row.</summary>
    public string SizeColumnsLabel => CurrentSpan.Columns.ToString(CultureInfo.InvariantCulture);

    /// <summary>Current row span, as shown in the context menu's size row.</summary>
    public string SizeRowsLabel => CurrentSpan.Rows.ToString(CultureInfo.InvariantCulture);

    // ---------- Context-menu size steppers ----------
    //
    // The size row is − / value / + instead of a NumericUpDown on purpose: a NumericUpDown
    // embeds a focusable TextBox, the only text control inside the menu popup, and clicking
    // its spinner pulled focus/pointer capture off the popup — on Windows the menu then
    // dismissed itself, so changing rows from 4 down took one menu reopen per click. Plain
    // buttons keep every click an ordinary menu-item click, which StaysOpenOnClick holds open
    // (and the popup never changes size, so nothing is re-placed under the pointer).

    private void OnSizeColumnsDecrease(object? sender, RoutedEventArgs e) { e.Handled = true; StepSpan(rows: false, delta: -1); }

    private void OnSizeColumnsIncrease(object? sender, RoutedEventArgs e) { e.Handled = true; StepSpan(rows: false, delta: 1); }

    private void OnSizeRowsDecrease(object? sender, RoutedEventArgs e) { e.Handled = true; StepSpan(rows: true, delta: -1); }

    private void OnSizeRowsIncrease(object? sender, RoutedEventArgs e) { e.Handled = true; StepSpan(rows: true, delta: 1); }

    /// <summary>One −/+ step on the given axis.</summary>
    private void StepSpan(bool rows, int delta)
    {
        var (columns, currentRows) = CurrentSpan;
        ApplySpan(
            rows ? columns : columns + delta,
            rows ? currentRows + delta : currentRows,
            afterInputEvent: true);
    }

    private async void OnSizeColumnsEdit(object? sender, RoutedEventArgs e) => await PromptForSpan(rows: false);

    private async void OnSizeRowsEdit(object? sender, RoutedEventArgs e) => await PromptForSpan(rows: true);

    /// <summary>Exact entry behind the size row's value: a typed span instead of many clicks.</summary>
    private async Task PromptForSpan(bool rows)
    {
        var (columns, currentRows) = CurrentSpan;
        var current = rows ? currentRows : columns;

        var text = await InputDialog.PromptAsync(
            this,
            rows ? Locale.Widget_Size_Rows : Locale.Widget_Size_Columns,
            "1 – 999",
            current.ToString(CultureInfo.InvariantCulture));

        if (text is null) return;
        if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var target)) return;

        ApplySpan(rows ? columns : target, rows ? target : currentRows, afterInputEvent: true);
    }

    /// <summary>
    /// Resize to a whole-cell span, honouring a fixed-size widget's snap lattice (the same
    /// rule the preset items and the grid use, so the steppers cannot produce a span the
    /// widget would immediately snap back from).
    /// </summary>
    private void ApplySpan(int columns, int rows, bool afterInputEvent = false)
    {
        var (currentColumns, currentRows) = CurrentSpan;
        columns = Math.Clamp(columns, 1, 999);
        rows = Math.Clamp(rows, 1, 999);

        if (FixedSizeWidget is { } fixedWidget)
        {
            (int Columns, int Rows) snapped;
            if (fixedWidget.IsAllowedSpan(columns, rows))
            {
                snapped = (columns, rows);
            }
            else
            {
                var isSquareOnly = fixedWidget.AllowedBaseSpans.Count > 0
                                   && fixedWidget.AllowedBaseSpans.All(s => s.Columns == s.Rows);
                snapped = isSquareOnly
                    ? fixedWidget.SnapSpan(columns, columns)
                    : fixedWidget.SnapSpan(columns, rows);
            }
            if (snapped.Columns == currentColumns && snapped.Rows == currentRows) return;
            _ = Resize(snapped.Columns, snapped.Rows, afterInputEvent);
            return;
        }

        if (columns == currentColumns && rows == currentRows) return;
        _ = Resize(columns, rows, afterInputEvent);
    }

    public void OpenSettings()
    {
        if (App.Services?.GetService(typeof(IGlassUiShellService)) is IGlassUiShellService glassShell)
        {
            glassShell.OpenAppSettings();
        }
    }

    /// <summary>
    /// Tray icon visibility. The tray menu can hide the icon, so this widget menu item is the
    /// escape hatch that brings it back — hiding it is never a dead end.
    /// </summary>
    public bool TrayIconVisible
    {
        get => appSettingsProvider.Get().ShowTrayIcon;
        set
        {
            var settings = appSettingsProvider.Get();
            if (settings.ShowTrayIcon == value) return;
            appSettingsProvider.Save(settings with { ShowTrayIcon = value });
        }
    }

    private PixelPoint? clickCheckStartPosition;
    private bool lockedClickPending;

    private void OnPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (lockedClickPending)
        {
            lockedClickPending = false;
            if (!e.Handled) TryOpenLinkedNativeApp();
        }
        if (moveCommitPending) AfterMove();
    }

    private void TryOpenLinkedNativeApp()
    {
        var viewName = ContentPresenter?.Content?.GetType().Name;
        var appId = viewName switch
        {
            "NotesFolderView" or "NoteSingleView" or "MacOSNotesFolderView" or "MacOSNoteSingleView" => "notes",
            "RemindersView" or "MacOSRemindersView" => "reminders",
            "CalendarDayView" or "CalendarMonthView" or "CalendarListView" or "CalendarScheduleView"
                or "MacOSCalendarDayView" or "MacOSCalendarMonthView" or "MacOSCalendarListView" or "MacOSCalendarScheduleView" => "calendar",
            "ClockIView" or "ClockIIView" or "ClockIIIView" or "WorldClockView"
                or "MacOSClockIView" or "MacOSClockIIView" or "MacOSClockIIIView" or "MacOSWorldClockView" => "clock",
            "WeatherForecastView" or "DailyWeatherView" or "WeatherDetailsView" or "SunriseSunsetView" or "MoonPhaseView"
                or "MacOSWeatherForecastView" or "MacOSDailyWeatherView" or "MacOSWeatherDetailsView" or "MacOSSunriseSunsetView" or "MacOSMoonPhaseView" => "weather",
            "ClipboardView" or "MacOSClipboardView" => "clipboard",
            "Timetable" or "TimetableView" or "MacOSTimetableView" => "schedule",
            _ => null,
        };
        if (appId == null) return;
        if (App.Services?.GetService(typeof(IGlassUiShellService)) is IGlassUiShellService glassShell)
            glassShell.TryOpenNativeApp(appId);
    }

    private void Scale()
    {
        // Content scale only: the card (Border) keeps the size the grid and the
        // widget margin dictate (cell span × cell size − 2×margin). The scale is
        // a render transform on the content inside the card, centered:
        // 1.0 = the content fills the card, 0.5 = half the card (centered),
        // 2.0 = twice the card (clipped by the card's ClipToBounds).
        UpdateContentSize();
        var contentScale = EffectiveContentScale;

        if (Math.Abs(contentScale - 1.0) < 0.001)
        {
            ContentPresenter.RenderTransform = null;
            return;
        }

        ContentPresenter.RenderTransform = new ScaleTransform(contentScale, contentScale);
        ContentPresenter.RenderTransformOrigin = new RelativePoint(0.5, 0.5, RelativeUnit.Relative);
    }

    /// <summary>
    /// The widget's effective content scale: its own choice (context menu),
    /// then the per-screen default, then 1.0.
    /// </summary>
    private double EffectiveContentScale =>
        widgetLayoutProvider.Get().ContentScale
        ?? ScreenConfig?.ContentScale
        ?? 1.0;

    /// <summary>Context-menu scale entry, showing the current effective ratio.</summary>
    public string ScaleMenuTitle => $"{Locale.Widget_Scale} · {EffectiveContentScale:0.##}×";

    /// <summary>Open the free-form scale input dialog for this widget.</summary>
    public void OpenScaleDialog() =>
        new ScaleDialog(EffectiveContentScale, ApplyContentScale).ShowDialog(this);

    private void ApplyContentScale(double? value)
    {
        var settings = widgetLayoutProvider.Get();
        if (settings.ContentScale == value) return;

        SaveLayout(settings with { ContentScale = value });
        Scale();
        Notify(nameof(ScaleMenuTitle));
    }

    private void OnProfilesChanged(object? sender, EventArgs e) => Notify(nameof(ProfileMenuItems));

    private static readonly StreamGeometry CheckmarkGeometry =
        StreamGeometry.Parse("M9 16.17L4.83 12l-1.42 1.41L9 19 21 7l-1.41-1.41z");

    /// <summary>
    /// Dynamic sub-menu items for 1-click profile switching from the context menu.
    /// </summary>
    public IReadOnlyList<Control> ProfileMenuItems
    {
        get
        {
            var list = new List<Control>();
            var profiles = profileService.GetProfiles();
            var active = profileService.GetActiveProfile();

            foreach (var p in profiles)
            {
                var isActive = string.Equals(p, active, StringComparison.OrdinalIgnoreCase);
                var item = new MenuItem
                {
                    Header = p,
                    Icon = isActive ? new PathIcon { Data = CheckmarkGeometry, Width = 12, Height = 12 } : null
                };
                var targetName = p;
                item.Click += (_, _) =>
                {
                    if (!isActive)
                    {
                        profileService.SwitchProfile(targetName);
                    }
                };
                list.Add(item);
            }

            list.Add(new Separator());

            var manageItem = new MenuItem
            {
                Header = Locale.Profiles_Manage ?? "管理方案…"
            };
            manageItem.Click += (_, _) =>
            {
                var win = settingsWindow();
                win.Show();
                win.Activate();
            };
            list.Add(manageItem);

            return list;
        }
    }

}
