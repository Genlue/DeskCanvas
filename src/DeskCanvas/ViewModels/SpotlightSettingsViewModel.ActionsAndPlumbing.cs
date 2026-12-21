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

public partial class SpotlightSettingsViewModel
{
    // ---- actions -------------------------------------------------------------------

    /// <summary>
    /// Start recording: the hotkey is unregistered first, otherwise pressing the combination being
    /// recorded would summon the launcher and pull focus out of the settings window.
    /// </summary>
    public void BeginRecording()
    {
        BeginRecording(SpotlightHotkeyTarget.Launcher);
    }

    /// <summary>Start recording one gesture. The hotkeys are unregistered while the recorder runs.</summary>
    public void BeginRecording(SpotlightHotkeyTarget target)
    {
        if (recordingTarget != null) return;

        // Set the target before the capture hook starts: the hook reports on the UI thread, and a
        // very fast key press must not arrive before the view model knows which field it belongs to.
        recordingTarget = target;
        Message = null;
        service?.BeginCapture();
        RaiseRecordingChanged();
    }

    /// <summary>Stop recording without changing the gesture.</summary>
    public void CancelRecording()
    {
        if (recordingTarget == null) return;
        recordingTarget = null;
        service?.EndCapture();
        RaiseRecordingChanged();
    }

    private void RaiseRecordingChanged()
    {
        this.RaisePropertyChanged(nameof(IsRecording));
        this.RaisePropertyChanged(nameof(IsSearchRecording));
        this.RaisePropertyChanged(nameof(RecordButtonText));
        this.RaisePropertyChanged(nameof(SearchRecordButtonText));
    }

    /// <summary>
    /// Apply a captured gesture. Returns false (with <see cref="Message"/> set) when the
    /// combination is unusable — a bare letter would swallow typing system-wide.
    /// </summary>
    public bool ApplyCapturedGesture(string? text, SpotlightHotkeyTarget target = SpotlightHotkeyTarget.Launcher)
    {
        // The hook recorder and the window's KeyDown handler are two paths to the same gesture.
        // Whichever arrives first wins; the other must not restart recording (the previous
        // defensive BeginRecording call did exactly that).
        if (recordingTarget == null) return false;

        recordingTarget = null;
        var accepted = target == SpotlightHotkeyTarget.Search
            ? TrySetSearchHotkey(text)
            : TrySetHotkey(text);
        service?.EndCapture();
        RaiseRecordingChanged();

        if (!accepted)
        {
            // TrySet* already explained why; make sure the field still shows the live value.
            this.RaisePropertyChanged(target == SpotlightHotkeyTarget.Search
                ? nameof(SearchHotkeyText)
                : nameof(HotkeyText));
        }

        return accepted;
    }

    /// <summary>Validate and store a gesture. Returns false when it cannot be registered.</summary>
    public bool TrySetHotkey(string? text)
    {
        if (!GlobalHotkeyGesture.TryParse(text, out var gesture, out var error))
        {
            Message = error switch
            {
                "modifier-required" => Locale.Settings_Spotlight_Hotkey_NeedModifier,
                "unknown-key" => Locale.Settings_Spotlight_Hotkey_UnknownKey,
                "missing-key" => Locale.Settings_Spotlight_Hotkey_MissingKey,
                "reserved" => Locale.Settings_Spotlight_Hotkey_Reserved,
                _ => Locale.Settings_Spotlight_Hotkey_Invalid,
            };
            return false;
        }

        var canonical = gesture.Text;
        if (canonical == HotkeyText)
        {
            Message = null;
            return true;
        }

        Save(launcher => launcher with { Hotkey = canonical });
        Message = null;
        this.RaisePropertyChanged(nameof(HotkeyText));
        RaiseStatusChanged();
        return true;
    }

    /// <summary>Reset the gesture to the shipped default (Alt+Space).</summary>
    public void ResetHotkey() => TrySetHotkey(LauncherSettings.DefaultHotkey);

    /// <summary>Validate and store the <b>search-bar</b> gesture. Returns false when unusable.</summary>
    public bool TrySetSearchHotkey(string? text)
    {
        if (!GlobalHotkeyGesture.TryParse(text, out var gesture, out var error))
        {
            Message = error switch
            {
                "modifier-required" => Locale.Settings_Spotlight_Hotkey_NeedModifier,
                "unknown-key" => Locale.Settings_Spotlight_Hotkey_UnknownKey,
                "missing-key" => Locale.Settings_Spotlight_Hotkey_MissingKey,
                "reserved" => Locale.Settings_Spotlight_Hotkey_Reserved,
                _ => Locale.Settings_Spotlight_Hotkey_Invalid,
            };
            return false;
        }

        var canonical = gesture.Text;
        // The two gestures open two different surfaces; the same combination would only ever
        // reach one of them, so it is rejected here instead of failing registration later.
        if (string.Equals(canonical, HotkeyText, StringComparison.OrdinalIgnoreCase))
        {
            Message = Locale.Settings_Spotlight_SearchHotkey_Same;
            return false;
        }

        if (string.Equals(canonical, SearchHotkeyText, StringComparison.OrdinalIgnoreCase))
        {
            Message = null;
            return true;
        }

        Save(launcher => launcher with { SearchHotkey = canonical });
        Message = null;
        this.RaisePropertyChanged(nameof(SearchHotkeyText));
        RaiseStatusChanged();
        return true;
    }

    /// <summary>Reset the search gesture to the shipped default (Alt+Shift+Space).</summary>
    public void ResetSearchHotkey() => TrySetSearchHotkey(LauncherSettings.DefaultSearchHotkey);

    // ---- 背景色: its own follow switch, independent of 跟随全局主题 -------------------

    /// <summary>
    /// Take the card background from the global theme's 纯色背景色 pair — the half is chosen by the
    /// launcher's own 明暗模式, not by the widgets' mode.
    /// </summary>
    public bool FollowGlobalBackground
    {
        get => settings.Get().EffectiveLauncher.FollowGlobalBackground;
        set
        {
            if (value == FollowGlobalBackground) return;
            Save(launcher => launcher with { FollowGlobalBackground = value });
            this.RaisePropertyChanged();
            this.RaisePropertyChanged(nameof(IsBackgroundColorEditable));
            this.RaisePropertyChanged(nameof(BackgroundColorLight));
            this.RaisePropertyChanged(nameof(BackgroundColorDark));
            this.RaisePropertyChanged(nameof(BackgroundColorHint));
        }
    }

    /// <summary>The colour pickers only matter when the launcher paints its own background.</summary>
    public bool IsBackgroundColorEditable => !FollowGlobalBackground;

    /// <summary>
    /// What the card paints right now, spelled out: while following, the pickers are disabled, and
    /// this line is the only way to see which global colour the launcher's own mode selects.
    /// </summary>
    public string BackgroundColorHint
    {
        get
        {
            var global = PanelAppearanceResolver.ResolveEffectiveTheme(settings, window: null);
            var launcher = settings.Get().EffectiveLauncher;
            var isDark = ResolveIsDark(launcher, global);
            return string.Format(
                Locale.Settings_Spotlight_Background_Current_Hint,
                isDark ? Locale.Settings_Spotlight_Appearance_Dark : Locale.Settings_Spotlight_Appearance_Light,
                launcher.ResolveBackgroundColor(global, isDark));
        }
    }

    /// <summary>Custom light-mode card background (#RRGGBB). Alpha stays the material's job.</summary>
    public string? BackgroundColorLight
    {
        get => settings.Get().EffectiveLauncher.BackgroundColorLight;
        set
        {
            if (settings.Get().EffectiveLauncher.BackgroundColorLight == value) return;
            Save(launcher => launcher with { BackgroundColorLight = value });
            this.RaisePropertyChanged();
            this.RaisePropertyChanged(nameof(BackgroundColorHint));
        }
    }

    /// <summary>Custom dark-mode card background (#RRGGBB). Alpha stays the material's job.</summary>
    public string? BackgroundColorDark
    {
        get => settings.Get().EffectiveLauncher.BackgroundColorDark;
        set
        {
            if (settings.Get().EffectiveLauncher.BackgroundColorDark == value) return;
            Save(launcher => launcher with { BackgroundColorDark = value });
            this.RaisePropertyChanged();
            this.RaisePropertyChanged(nameof(BackgroundColorHint));
        }
    }

    /// <summary>
    /// Add several processes at once (the process picker is multi-select). One save for the whole
    /// batch — the picker can return a dozen names and each <c>Save</c> rewrites the file.
    /// </summary>
    public void AddProcesses(IEnumerable<string>? names)
    {
        if (names == null) return;

        var current = settings.Get();
        var launcher = current.EffectiveLauncher;

        var added = 0;
        var skipped = 0;

        foreach (var name in names)
        {
            var normalized = LauncherSettings.NormalizeProcessName(name);
            if (normalized == null) continue;

            if (launcher.IsBlacklisted(normalized))
            {
                skipped++;
                continue;
            }

            launcher = launcher.WithProcessAdded(normalized);
            added++;
        }

        if (added == 0)
        {
            Message = skipped > 0
                ? Locale.Settings_Spotlight_Blacklist_AlreadyAll
                : Locale.Settings_Spotlight_Blacklist_Invalid;
            return;
        }

        settings.Save(current with { Launcher = launcher });
        Message = string.Format(Locale.Settings_Spotlight_Blacklist_AddedMany, added);
    }

    public void AddProcess(string? name)
    {
        var normalized = LauncherSettings.NormalizeProcessName(name);
        if (normalized == null)
        {
            Message = Locale.Settings_Spotlight_Blacklist_Invalid;
            return;
        }

        if (settings.Get().EffectiveLauncher.IsBlacklisted(normalized))
        {
            Message = string.Format(Locale.Settings_Spotlight_Blacklist_Already, normalized);
            return;
        }

        Save(launcher => launcher.WithProcessAdded(normalized));
        Message = string.Format(Locale.Settings_Spotlight_Blacklist_Added, normalized);
    }

    public void RemoveProcess(string? name)
    {
        var normalized = LauncherSettings.NormalizeProcessName(name);
        if (normalized == null) return;

        Save(launcher => launcher.WithProcessRemoved(normalized));
        Message = null;
    }

    public void OpenFolder() => LauncherCatalog.OpenFolder(FolderPath);

    /// <summary>Point the launcher at another folder (called by the page's folder picker).</summary>
    public void SetFolder(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;

        var trimmed = path.Trim();
        if (string.Equals(trimmed, FolderPath, StringComparison.OrdinalIgnoreCase)) return;

        Save(launcher => launcher with { Folder = trimmed });
        this.RaisePropertyChanged(nameof(FolderPath));
    }

    /// <summary>Summon the overlay once, bypassing the blacklist (a preview from the settings page).</summary>
    public void Preview() => service?.Toggle(bypassBlacklist: true);

    // ---- plumbing -------------------------------------------------------------------

    public void Attach()
    {
        if (attached) return;
        attached = true;

        settings.DataChanged += OnSettingsChanged;
        if (service != null)
        {
            service.StateChanged += OnServiceStateChanged;
            service.GestureCaptured += OnGestureCaptured;
            service.GestureCaptureCancelled += OnGestureCaptureCancelled;
            // Clipboard events may fire on any thread; the handler marshals to the UI thread
            // itself (same contract as StateChanged below).
            service.Clipboard.Changed += OnClipboardChanged;
        }
    }

    public void Dispose()
    {
        if (!attached) return;
        attached = false;

        settings.DataChanged -= OnSettingsChanged;
        if (service != null)
        {
            service.StateChanged -= OnServiceStateChanged;
            service.GestureCaptured -= OnGestureCaptured;
            service.GestureCaptureCancelled -= OnGestureCaptureCancelled;
            service.Clipboard.Changed -= OnClipboardChanged;
        }

        // A page closed mid-recording must not leave the gestures unregistered.
        if (IsRecording || IsSearchRecording)
        {
            recordingTarget = null;
            service?.EndCapture();
            RaiseRecordingChanged();
        }

        // The transient "cleared" lines must not resurrect themselves on a stale tick.
        recentStatusTimer?.Stop();
        clipboardStatusTimer?.Stop();
    }

    private void Save(Func<LauncherSettings, LauncherSettings> mutate)
    {
        var current = settings.Get();
        var next = mutate(current.EffectiveLauncher);
        if (next == current.EffectiveLauncher) return;

        settings.Save(current with { Launcher = next });
    }

    private void OnSettingsChanged(object? sender, AppSettings? oldData, AppSettings newData)
    {
        RefreshBlacklist();
        RefreshClipboardExcluded();
        RefreshCategoryKeys();
        RefreshOrbSlots();

        var launcher = settings.Get().EffectiveLauncher;
        cornerRadiusDraft = launcher.CornerRadius;
        opacityDraft = launcher.OpacityLevel ?? settings.Get().Theme.OpacityLevel;
        columnsDraft = launcher.Columns;
        webResultCountDraft = launcher.EffectiveWebResultCount;
        gapDraft = launcher.GapPercent;
        rowGapDraft = launcher.RowGapPercent;
        clipboardRetentionDraft = launcher.ClipboardRetentionDays;
        SeedGlassDrafts(launcher);
        selectedSurface = SurfaceOptions.FirstOrDefault(o => o.Surface == launcher.Surface) ?? SurfaceOptions[0];
        selectedDarkMode = DarkModeOptions.FirstOrDefault(o => o.Mode == launcher.ThemeMode) ?? DarkModeOptions[0];
        selectedSort = SortOptions.FirstOrDefault(o => o.Mode == launcher.SortMode) ?? SortOptions[0];
        selectedWebEngine = WebEngineOptions.FirstOrDefault(o =>
            string.Equals(o.Id, launcher.EffectiveSearchEngine, StringComparison.Ordinal)) ?? WebEngineOptions[0];
        selectedWebBrowser = WebBrowserOptions.FirstOrDefault(o =>
            string.Equals(o.Path, launcher.EffectiveSearchBrowser, StringComparison.OrdinalIgnoreCase))
            ?? WebBrowserOptions[0];

        this.RaisePropertyChanged(nameof(SearchPlaceholder));
        this.RaisePropertyChanged(nameof(SpaceShowsRecentLaunches));
        this.RaisePropertyChanged(nameof(IsSpaceRecentLaunchesCountEditable));
        this.RaisePropertyChanged(nameof(SpaceRecentLaunchesCount));
        this.RaisePropertyChanged(nameof(Enabled));
        this.RaisePropertyChanged(nameof(TakeOverSystemHotkeys));
        this.RaisePropertyChanged(nameof(BlockFullscreen));
        this.RaisePropertyChanged(nameof(HotkeyText));
        this.RaisePropertyChanged(nameof(FolderPath));
        this.RaisePropertyChanged(nameof(UseGlobalTheme));
        this.RaisePropertyChanged(nameof(SelectedSurface));
        this.RaisePropertyChanged(nameof(SelectedDarkMode));
        this.RaisePropertyChanged(nameof(SelectedSort));
        this.RaisePropertyChanged(nameof(SelectedWebEngine));
        this.RaisePropertyChanged(nameof(SelectedWebBrowser));
        this.RaisePropertyChanged(nameof(WebSearch));
        this.RaisePropertyChanged(nameof(IsWebSearchEnabled));
        this.RaisePropertyChanged(nameof(IsCustomWebEngine));
        this.RaisePropertyChanged(nameof(SearchEngineUrl));
        RaiseWebPreviewChanged();
        this.RaisePropertyChanged(nameof(AnimateSummon));
        this.RaisePropertyChanged(nameof(FollowGlobalBackground));
        this.RaisePropertyChanged(nameof(IsBackgroundColorEditable));
        this.RaisePropertyChanged(nameof(BackgroundColorLight));
        this.RaisePropertyChanged(nameof(BackgroundColorDark));
        this.RaisePropertyChanged(nameof(BackgroundColorHint));
        this.RaisePropertyChanged(nameof(FollowWidgetRadius));
        this.RaisePropertyChanged(nameof(IsCornerRadiusEditable));
        this.RaisePropertyChanged(nameof(CornerRadius));
        this.RaisePropertyChanged(nameof(OpacityPercent));
        this.RaisePropertyChanged(nameof(ShowNames));
        this.RaisePropertyChanged(nameof(Columns));
        this.RaisePropertyChanged(nameof(WebResultCount));
        this.RaisePropertyChanged(nameof(Height));
        this.RaisePropertyChanged(nameof(GapPercent));
        this.RaisePropertyChanged(nameof(RowGapPercent));
        this.RaisePropertyChanged(nameof(GapPreview));
        this.RaisePropertyChanged(nameof(GlassSampleScreen));
        this.RaisePropertyChanged(nameof(IsGlassIntervalEditable));
        this.RaisePropertyChanged(nameof(GlassSampleInterval));
        this.RaisePropertyChanged(nameof(FileSearch));
        this.RaisePropertyChanged(nameof(IsFileSearchEnabled));
        this.RaisePropertyChanged(nameof(AutoStartEverything));
        this.RaisePropertyChanged(nameof(FileSearchStatusText));
        this.RaisePropertyChanged(nameof(CanStartEverything));
        this.RaisePropertyChanged(nameof(RecentApps));
        this.RaisePropertyChanged(nameof(PreviewBar));
        this.RaisePropertyChanged(nameof(ClipboardHistory));
        this.RaisePropertyChanged(nameof(ClipboardCountText));
        this.RaisePropertyChanged(nameof(ClipboardRetentionDays));
        this.RaisePropertyChanged(nameof(ClipboardRetentionUnit));
        this.RaisePropertyChanged(nameof(GlassOpticalClarity));
        this.RaisePropertyChanged(nameof(GlassClarity));
        this.RaisePropertyChanged(nameof(GlassFaceOpacity));
        this.RaisePropertyChanged(nameof(GlassFaceGain));
        this.RaisePropertyChanged(nameof(GlassHighlightScale));
        this.RaisePropertyChanged(nameof(GlassEdgeBias));
        this.RaisePropertyChanged(nameof(GlassRingScale));
        RaiseAppearanceChanged();
        RaiseStatusChanged();
    }

    private void OnClipboardChanged()
        => Avalonia.Threading.Dispatcher.UIThread.Post(
            () => this.RaisePropertyChanged(nameof(ClipboardCountText)));

    /// <summary>A combination captured by the service's hook recorder.</summary>
    private void OnGestureCaptured(string text)
    {
        if (recordingTarget is not { } target) return;
        ApplyCapturedGesture(text, target);
    }

    /// <summary>Escape pressed while the hook recorder was waiting.</summary>
    private void OnGestureCaptureCancelled()
    {
        if (recordingTarget == null) return;
        CancelRecording();
    }

    private void OnServiceStateChanged()
        => Avalonia.Threading.Dispatcher.UIThread.Post(RaiseStatusChanged);

    private void RaiseStatusChanged()
    {
        this.RaisePropertyChanged(nameof(StatusText));
        this.RaisePropertyChanged(nameof(SearchStatusText));
        this.RaisePropertyChanged(nameof(IsHotkeyLive));
        this.RaisePropertyChanged(nameof(RecordButtonText));
        this.RaisePropertyChanged(nameof(SearchRecordButtonText));
    }

    private void RefreshBlacklist()
    {
        var current = settings.Get().EffectiveLauncher.EffectiveBlacklist;

        if (Blacklist.SequenceEqual(current, StringComparer.Ordinal))
        {
            this.RaisePropertyChanged(nameof(IsBlacklistEmpty));
            return;
        }

        Blacklist.Clear();
        foreach (var entry in current) Blacklist.Add(entry);

        this.RaisePropertyChanged(nameof(IsBlacklistEmpty));
    }
}
