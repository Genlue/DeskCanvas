using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using Avalonia;
using Avalonia.Styling;
using DeskCanvas.Core.Interfaces;
using DeskCanvas.Core.Models.Settings;
using DeskCanvas.Core.Services;
using DeskCanvas.Locales;
using DeskCanvas.Services;
using ReactiveUI;

namespace DeskCanvas.ViewModels;

/// <summary>
/// 聚焦搜索 settings page: on/off, the summon gesture, the shortcut folder, grid metrics and the
/// per-process blacklist.
/// <para>
/// Everything is written through <see cref="IAppSettingsProvider.Save"/> immediately (the same
/// contract the other settings pages follow); <see cref="SpotlightService"/> picks the change up
/// through <c>DataChanged</c> and re-registers the hotkey / re-indexes the folder, so the page
/// never talks to the registrar itself — except to <i>suspend</i> it while recording a gesture.
/// </para>
/// </summary>
public partial class SpotlightSettingsViewModel : ReactiveObject, IDisposable
{
    private readonly IAppSettingsProvider settings;
    private readonly SpotlightService? service;
    private readonly FileSearchService? files;

    private string? message;
    private bool attached;
    private double clipboardRetentionDraft;
    private string? recentStatus;
    private string? clipboardStatus;
    private Avalonia.Threading.DispatcherTimer? recentStatusTimer;
    private Avalonia.Threading.DispatcherTimer? clipboardStatusTimer;

    public SpotlightSettingsViewModel(IAppSettingsProvider settings, SpotlightService? service,
        FileSearchService? files = null)
    {
        this.settings = settings;
        this.service = service;
        this.files = files;

        var launcher = settings.Get().EffectiveLauncher;
        columnsDraft = launcher.Columns;
        webResultCountDraft = launcher.EffectiveWebResultCount;
        gapDraft = launcher.GapPercent;
        rowGapDraft = launcher.RowGapPercent;
        heightDraft = launcher.Height;
        nameLinesDraft = launcher.NameLines;
        heightDraft = launcher.Height;
        cornerRadiusDraft = launcher.CornerRadius;
        opacityDraft = launcher.OpacityLevel ?? settings.Get().Theme.OpacityLevel;
        clipboardRetentionDraft = launcher.ClipboardRetentionDays;
        spaceRecentLaunchesCountDraft = launcher.SpaceRecentLaunchesCount;
        ResetSearchPlaceholderCommand = ReactiveCommand.Create(ResetSearchPlaceholder);
        SeedGlassDrafts(launcher);

        SurfaceOptions =
        [
            new LauncherSurfaceOption(Locale.Settings_Spotlight_Appearance_FollowGlobal, null),
            new LauncherSurfaceOption(Locale.Settings_Spotlight_Appearance_LiquidGlass, SurfaceStyle.LiquidGlass),
            new LauncherSurfaceOption(Locale.Settings_Spotlight_Appearance_FullColor, SurfaceStyle.FullColor),
            new LauncherSurfaceOption("色调", SurfaceStyle.Tinted),
        ];
        selectedSurface = SurfaceOptions.FirstOrDefault(o => o.Surface == launcher.Surface) ?? SurfaceOptions[0];

        DarkModeOptions =
        [
            new LauncherDarkModeOption(Locale.Settings_Spotlight_Appearance_FollowGlobal, LauncherThemeMode.FollowGlobal),
            new LauncherDarkModeOption(Locale.Settings_Spotlight_Appearance_FollowSystem, LauncherThemeMode.FollowSystem),
            new LauncherDarkModeOption(Locale.Settings_Spotlight_Appearance_Light, LauncherThemeMode.Light),
            new LauncherDarkModeOption(Locale.Settings_Spotlight_Appearance_Dark, LauncherThemeMode.Dark),
        ];
        selectedDarkMode = DarkModeOptions.FirstOrDefault(o => o.Mode == launcher.ThemeMode) ?? DarkModeOptions[0];

        SortOptions =
        [
            new LauncherSortOption(Locale.Settings_Spotlight_Sort_Name, LauncherSortMode.Name),
            new LauncherSortOption(Locale.Settings_Spotlight_Sort_LastUsed, LauncherSortMode.LastUsed),
            new LauncherSortOption(Locale.Settings_Spotlight_Sort_MostUsed, LauncherSortMode.MostUsed),
        ];
        selectedSort = SortOptions.FirstOrDefault(o => o.Mode == launcher.SortMode) ?? SortOptions[0];

        // 网页搜索: the preset table is the host's (the 搜索 component's own list cannot be
        // referenced — it is a plugin), and 自定义… is appended so a missing engine is never a
        // dead end.
        WebEngineOptions =
        [
            .. WebSearchEngines.All.Select(engine => new LauncherWebEngineOption(engine.Name, engine.Id)),
            new LauncherWebEngineOption(Locale.Settings_Spotlight_Web_Engine_Custom, LauncherSettings.CustomSearchEngine),
        ];
        selectedWebEngine = WebEngineOptions.FirstOrDefault(o =>
            string.Equals(o.Id, launcher.EffectiveSearchEngine, StringComparison.Ordinal)) ?? WebEngineOptions[0];

        WebBrowserOptions =
        [
            new LauncherBrowserOption(Locale.Settings_Spotlight_Web_Browser_Default, null),
            .. WebBrowsers.Detect().Select(browser => new LauncherBrowserOption(browser.Name, browser.Path)),
        ];
        selectedWebBrowser = WebBrowserOptions.FirstOrDefault(o =>
            string.Equals(o.Path, launcher.EffectiveSearchBrowser, StringComparison.OrdinalIgnoreCase))
            ?? WebBrowserOptions[0];

        RefreshBlacklist();
        RefreshClipboardExcluded();
        RefreshCategoryKeys();
        RefreshOrbSlots();
        Attach();
    }

    // ---- state ---------------------------------------------------------------------

    public string SearchPlaceholder
    {
        get => settings.Get().EffectiveLauncher.SearchPlaceholder ?? string.Empty;
        set
        {
            if (string.Equals(value, settings.Get().EffectiveLauncher.SearchPlaceholder, StringComparison.Ordinal)) return;
            Save(launcher => launcher with { SearchPlaceholder = string.IsNullOrWhiteSpace(value) ? null : value.Trim() });
            this.RaisePropertyChanged();
        }
    }

    public ICommand ResetSearchPlaceholderCommand { get; }

    public void ResetSearchPlaceholder()
    {
        SearchPlaceholder = string.Empty;
    }

    public bool SpaceShowsRecentLaunches
    {
        get => settings.Get().EffectiveLauncher.SpaceShowsRecentLaunches;
        set
        {
            if (value == SpaceShowsRecentLaunches) return;
            Save(launcher => launcher with { SpaceShowsRecentLaunches = value });
            this.RaisePropertyChanged();
            this.RaisePropertyChanged(nameof(IsSpaceRecentLaunchesCountEditable));
        }
    }

    public bool IsSpaceRecentLaunchesCountEditable => SpaceShowsRecentLaunches;

    private double spaceRecentLaunchesCountDraft;

    public double SpaceRecentLaunchesCount
    {
        get => spaceRecentLaunchesCountDraft;
        set
        {
            var count = Math.Clamp(
                Math.Round(value),
                LauncherSettings.MinSpaceRecentLaunchesCount,
                LauncherSettings.MaxSpaceRecentLaunchesCount);
            if (Math.Abs(count - spaceRecentLaunchesCountDraft) < 0.001) return;
            spaceRecentLaunchesCountDraft = count;
            this.RaisePropertyChanged();
        }
    }

    public void CommitSpaceRecentLaunchesCount()
    {
        var count = (int)Math.Round(spaceRecentLaunchesCountDraft);
        if (count == settings.Get().EffectiveLauncher.SpaceRecentLaunchesCount) return;
        Save(launcher => launcher with { SpaceRecentLaunchesCount = count });
    }

    public bool Enabled
    {
        get => settings.Get().EffectiveLauncher.Enabled;
        set
        {
            if (value == Enabled) return;
            Save(launcher => launcher with { Enabled = value });
            this.RaisePropertyChanged();
            RaiseStatusChanged();
        }
    }

    /// <summary>
    /// Take over combinations <c>RegisterHotKey</c> cannot own (Win+S and friends) with the
    /// low-level keyboard hook. Off by default: the hook sees every keystroke and removes the
    /// combination from the system UI, so this is an explicit, administrator-grade choice.
    /// </summary>
    public bool TakeOverSystemHotkeys
    {
        get => settings.Get().EffectiveLauncher.TakeOverSystemHotkeys;
        set
        {
            if (value == TakeOverSystemHotkeys) return;
            Save(launcher => launcher with { TakeOverSystemHotkeys = value });
            this.RaisePropertyChanged();
            RaiseStatusChanged();
        }
    }

    /// <summary>The stored gesture text ("Alt+Space"). Writing it validates and saves.</summary>
    public string HotkeyText
    {
        get => settings.Get().EffectiveLauncher.EffectiveHotkey;
        set
        {
            if (!TrySetHotkey(value)) return;
        }
    }

    /// <summary>Which gesture the recorder is currently capturing (null = idle).</summary>
    private SpotlightHotkeyTarget? recordingTarget;

    /// <summary>True while the recorder is waiting for the list gesture.</summary>
    public bool IsRecording => recordingTarget == SpotlightHotkeyTarget.Launcher;

    /// <summary>True while the recorder is waiting for the search-bar gesture.</summary>
    public bool IsSearchRecording => recordingTarget == SpotlightHotkeyTarget.Search;

    public string RecordButtonText => IsRecording
        ? Locale.Settings_Spotlight_Hotkey_Recording
        : Locale.Settings_Spotlight_Hotkey_Record;

    public string SearchRecordButtonText => IsSearchRecording
        ? Locale.Settings_Spotlight_Hotkey_Recording
        : Locale.Settings_Spotlight_Hotkey_Record;

    /// <summary>The second gesture's stored text (搜索栏式唤出).</summary>
    public string SearchHotkeyText
    {
        get => settings.Get().EffectiveLauncher.EffectiveSearchHotkey;
        set
        {
            if (!TrySetSearchHotkey(value)) return;
        }
    }

    /// <summary>Registration state of the search gesture, spelled out like <see cref="StatusText"/>.</summary>
    public string SearchStatusText => service?.SearchStatus switch
    {
        SpotlightService.HotkeyStatus.Registered =>
            string.Format(Locale.Settings_Spotlight_Status_Registered, service.SearchGesture?.Text ?? SearchHotkeyText),
        SpotlightService.HotkeyStatus.TakenOver =>
            string.Format(Locale.Settings_Spotlight_Status_TakenOver, service.SearchGesture?.Text ?? SearchHotkeyText),
        SpotlightService.HotkeyStatus.Conflict => Locale.Settings_Spotlight_Status_SearchConflict,
        SpotlightService.HotkeyStatus.InvalidGesture => Locale.Settings_Spotlight_Status_Invalid,
        SpotlightService.HotkeyStatus.Unavailable => Locale.Settings_Spotlight_Status_Unavailable,
        _ => Locale.Settings_Spotlight_Status_Disabled,
    };

    /// <summary>Registration state, spelled out so a conflict is actionable instead of silent.</summary>
    public string StatusText => service?.Status switch
    {
        SpotlightService.HotkeyStatus.Registered =>
            string.Format(Locale.Settings_Spotlight_Status_Registered, service.Gesture?.Text ?? HotkeyText),
        SpotlightService.HotkeyStatus.TakenOver =>
            string.Format(Locale.Settings_Spotlight_Status_TakenOver, service.Gesture?.Text ?? HotkeyText),
        SpotlightService.HotkeyStatus.Conflict => Locale.Settings_Spotlight_Status_Conflict,
        SpotlightService.HotkeyStatus.InvalidGesture => Locale.Settings_Spotlight_Status_Invalid,
        SpotlightService.HotkeyStatus.Unavailable => Locale.Settings_Spotlight_Status_Unavailable,
        _ => Locale.Settings_Spotlight_Status_Disabled,
    };

    /// <summary>True when the gesture is live — drives the status dot colour.</summary>
    public bool IsHotkeyLive =>
        service?.Status is SpotlightService.HotkeyStatus.Registered
            or SpotlightService.HotkeyStatus.TakenOver;

    public string FolderPath => settings.Get().EffectiveLauncher.EffectiveFolder;

    // ---- grid metrics: draft while dragging, committed once (开发规范 §3.3) --------------

    private double columnsDraft;
    private double webResultCountDraft;
    private double gapDraft;
    private double rowGapDraft;
    private double nameLinesDraft;
    private double heightDraft;

    public double Columns
    {
        get => columnsDraft;
        set
        {
            var columns = Math.Round(value);
            if (Math.Abs(columns - columnsDraft) < 0.001) return;
            columnsDraft = columns;
            this.RaisePropertyChanged();
            this.RaisePropertyChanged(nameof(GapPreview));
        }
    }

    /// <summary>
    /// 竖直方向最大高度 in DIP (320–1200).
    /// </summary>
    public double Height
    {
        get => heightDraft;
        set
        {
            var height = Math.Round(value);
            if (Math.Abs(height - heightDraft) < 0.001) return;
            heightDraft = height;
            this.RaisePropertyChanged();
        }
    }

    /// <summary>Draw the app name under each grid icon.</summary>
    public bool ShowNames
    {
        get => settings.Get().EffectiveLauncher.ShowNames;
        set
        {
            if (value == ShowNames) return;
            Save(launcher => launcher with { ShowNames = value });
            this.RaisePropertyChanged();
            this.RaisePropertyChanged(nameof(GapPreview));
        }
    }

    /// <summary>
    /// The gutter between cells, as a percentage of a cell. There is deliberately no icon-size
    /// setting: the icon is the cell minus this gutter, so the grid always divides the row exactly.
    /// </summary>
    public double GapPercent
    {
        get => gapDraft;
        set
        {
            var gap = Math.Round(value);
            if (Math.Abs(gap - gapDraft) < 0.001) return;
            gapDraft = gap;
            this.RaisePropertyChanged();
            this.RaisePropertyChanged(nameof(GapPreview));
        }
    }

    /// <summary>
    /// The vertical gutter between rows, as a percentage of a cell. Separate from
    /// <see cref="GapPercent"/> on purpose: with 应用名称 on, the label block already makes a row
    /// taller, and the vertical gutter on top of it is the one thing that decides whether the grid
    /// reads as "breathing" or "stretched".
    /// </summary>
    public double RowGapPercent
    {
        get => rowGapDraft;
        set
        {
            var rowGap = Math.Round(value);
            if (Math.Abs(rowGap - rowGapDraft) < 0.001) return;
            rowGapDraft = rowGap;
            this.RaisePropertyChanged();
            this.RaisePropertyChanged(nameof(GapPreview));
        }
    }

    /// <summary>
    /// How many lines a tile name may occupy (1–3). Every tile reserves this many lines, so the
    /// icons of a row stay on one baseline whatever the names do.
    /// </summary>
    public double NameLines
    {
        get => nameLinesDraft;
        set
        {
            var lines = Math.Round(value);
            if (Math.Abs(lines - nameLinesDraft) < 0.001) return;
            nameLinesDraft = lines;
            this.RaisePropertyChanged();
            this.RaisePropertyChanged(nameof(GapPreview));
        }
    }

    /// <summary>
    /// What the two sliders currently produce, spelled out: the user cannot see the derived icon
    /// size anywhere else, and "18%" alone does not say what a tile will look like.
    /// </summary>
    public string GapPreview
    {
        get
        {
            var launcher = settings.Get().EffectiveLauncher;
            var metrics = LauncherGridMetrics.Compute(
                launcher.Width - 36, (int)Math.Round(columnsDraft), (int)Math.Round(gapDraft),
                launcher.ShowNames, (int)Math.Round(rowGapDraft), (int)Math.Round(nameLinesDraft));
            return string.Format(Locale.Settings_Spotlight_Gap_Preview,
                metrics.IconSize, metrics.Gap, metrics.CellWidth, metrics.RowHeight);
        }
    }

    /// <summary>
    /// Persist the grid sliders together. Called from the sliders' <c>ValueCommitted</c>, never
    /// from the value-changed path: a drag would otherwise write the settings file on every tick.
    /// </summary>
    public void CommitGridMetrics()
    {
        var current = settings.Get().EffectiveLauncher;
        var columns = (int)Math.Round(columnsDraft);
        var gap = (int)Math.Round(gapDraft);
        var rowGap = (int)Math.Round(rowGapDraft);
        var nameLines = (int)Math.Round(nameLinesDraft);
        var height = Math.Round(heightDraft);

        if (columns == current.Columns && gap == current.GapPercent
            && rowGap == current.RowGapPercent && nameLines == current.NameLines
            && Math.Abs(height - current.Height) < 0.001) return;

        Save(launcher => launcher with
        {
            Columns = columns,
            GapPercent = gap,
            RowGapPercent = rowGap,
            NameLines = nameLines,
            Height = height,
        });
    }

    public ObservableCollection<string> Blacklist { get; } = [];

    public bool IsBlacklistEmpty => Blacklist.Count == 0;

    public bool BlockFullscreen
    {
        get => settings.Get().EffectiveLauncher.BlockFullscreen;
        set
        {
            if (value == BlockFullscreen) return;
            Save(launcher => launcher with { BlockFullscreen = value });
            this.RaisePropertyChanged();
        }
    }

    /// <summary>Transient feedback line ("added chrome", "already listed", "no process found").</summary>
    public string? Message
    {
        get => message;
        private set
        {
            if (message == value) return;
            message = value;
            this.RaisePropertyChanged();
            this.RaisePropertyChanged(nameof(HasMessage));
        }
    }

    public bool HasMessage => !string.IsNullOrEmpty(message);

}
