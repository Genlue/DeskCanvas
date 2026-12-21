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
    // ---- file search ---------------------------------------------------------------

    /// <summary>Also search files while the user types.</summary>
    public bool FileSearch
    {
        get => settings.Get().EffectiveLauncher.FileSearch;
        set
        {
            if (value == FileSearch) return;
            Save(launcher => launcher with { FileSearch = value });
            this.RaisePropertyChanged();
            this.RaisePropertyChanged(nameof(IsFileSearchEnabled));
        }
    }

    /// <summary>The Everything sub-options only matter while file search is on.</summary>
    public bool IsFileSearchEnabled => FileSearch;

    /// <summary>Start Everything minimised when a query needs its index.</summary>
    public bool AutoStartEverything
    {
        get => settings.Get().EffectiveLauncher.AutoStartEverything;
        set
        {
            if (value == AutoStartEverything) return;
            Save(launcher => launcher with { AutoStartEverything = value });
            this.RaisePropertyChanged();
        }
    }

    /// <summary>
    /// One line about the engine that would answer right now. Read live from the services, so the
    /// page tells the truth after the user starts or closes Everything instead of caching a state.
    /// </summary>
    public string FileSearchStatusText
    {
        get
        {
            if (files == null) return string.Empty;

            // A window is not a working connection: report what the last query actually got.
            if (files.IsEverythingRunning)
            {
                return files.EverythingStatus switch
                {
                    EverythingStatus.AccessDenied => Locale.Settings_Spotlight_Files_Status_Elevated,
                    EverythingStatus.Failed => Locale.Settings_Spotlight_Files_Status_Unresponsive,
                    _ => Locale.Settings_Spotlight_Files_Status_Connected,
                };
            }

            if (files.EverythingStatus == EverythingStatus.AccessDenied)
                return Locale.Settings_Spotlight_Files_Status_Elevated;
            if (files.EverythingPath == null) return Locale.Settings_Spotlight_Files_Status_NotInstalled;
            return Locale.Settings_Spotlight_Files_Status_NotRunning;
        }
    }

    /// <summary>False when Everything is not installed — the button would do nothing.</summary>
    public bool CanStartEverything => files?.EverythingPath != null && !(files?.IsEverythingRunning ?? true);

    /// <summary>Start the Everything client (the index is only reachable while it runs).</summary>
    public void StartEverything()
    {
        if (files == null) return;

        var started = files.StartEverything();
        Message = started ? null : Locale.Settings_Spotlight_Files_Status_NotInstalled;
        this.RaisePropertyChanged(nameof(FileSearchStatusText));
        this.RaisePropertyChanged(nameof(CanStartEverything));
    }

    /// <summary>Drop the built-in folder index so the next query re-reads the folders.</summary>
    public void RefreshIndex()
    {
        files?.InvalidateIndex();
        this.RaisePropertyChanged(nameof(FileSearchStatusText));
    }

    // ---- results behaviour: recents / preview --------------------------------------

    /// <summary>Show the most recently used apps as the empty-query row.</summary>
    public bool RecentApps
    {
        get => settings.Get().EffectiveLauncher.RecentApps;
        set
        {
            if (value == RecentApps) return;
            Save(launcher => launcher with { RecentApps = value });
            this.RaisePropertyChanged();
        }
    }

    /// <summary>Show the preview pane next to the selected result.</summary>
    public bool PreviewBar
    {
        get => settings.Get().EffectiveLauncher.PreviewBar;
        set
        {
            if (value == PreviewBar) return;
            Save(launcher => launcher with { PreviewBar = value });
            this.RaisePropertyChanged();
        }
    }

    /// <summary>Transient feedback after the usage store was cleared (auto-hides after 3 s).</summary>
    public string? RecentStatusText => recentStatus;

    public bool HasRecentStatus => recentStatus != null;

    /// <summary>Wipe every usage record (launch counts, pins, quick keys).</summary>
    public void ClearUsage()
    {
        service?.Usage.Clear();
        FlashRecentStatus(Locale.Settings_Spotlight_Recent_Cleared);
    }

    private void FlashRecentStatus(string text)
    {
        recentStatus = text;
        this.RaisePropertyChanged(nameof(RecentStatusText));
        this.RaisePropertyChanged(nameof(HasRecentStatus));

        if (recentStatusTimer == null)
        {
            recentStatusTimer = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            recentStatusTimer.Tick += (_, _) =>
            {
                recentStatusTimer.Stop();
                recentStatus = null;
                this.RaisePropertyChanged(nameof(RecentStatusText));
                this.RaisePropertyChanged(nameof(HasRecentStatus));
            };
        }
        recentStatusTimer.Stop();
        recentStatusTimer.Start();
    }

    // ---- category lock keys (类别快捷键) -------------------------------------------

    /// <summary>One row per chip, in bar order (the same order the F-keys select).</summary>
    public ObservableCollection<CategoryKeyRowViewModel> CategoryKeys { get; } = [];

    /// <summary>
    /// Whether the 类别快捷键 block is unfolded. View state only, like 应用主题's optics fold: it
    /// says nothing about how the launcher behaves and is not written to the settings file.
    /// </summary>
    public bool CategoryKeysExpanded
    {
        get => categoryKeysExpanded;
        set
        {
            if (categoryKeysExpanded == value) return;
            categoryKeysExpanded = value;
            this.RaisePropertyChanged();
        }
    }

    private bool categoryKeysExpanded;

    /// <summary>
    /// Rebuild the rows from the settings: every category gets a row, bound or not, so the page
    /// always shows the complete F-key map instead of only the customized entries. The row order
    /// is the chip order the launcher draws — this list doubles as the 类别排序 editor.
    /// </summary>
    public void RefreshCategoryKeys()
    {
        var launcher = settings.Get().EffectiveLauncher;
        var hotkeys = launcher.EffectiveCategoryHotkeys;

        CategoryKeys.Clear();
        foreach (var key in launcher.EffectiveCategoryOrder)
        {
            var label = CategoryLabel(key);
            CategoryKeys.Add(new CategoryKeyRowViewModel(
                key, label, hotkeys.TryGetValue(key, out var text) ? text : string.Empty));
        }

        RefreshCategoryMoveState();
    }

    /// <summary>
    /// Move one category one slot up / down and persist the whole order. 全部 is nailed to the
    /// first slot: it is "no filter", not a category of results, and every empty-query path
    /// assumes it sits there.
    /// </summary>
    public void MoveCategory(CategoryKeyRowViewModel row, int delta)
    {
        if (string.Equals(row.CategoryKey, LauncherCategoryKeys.All, StringComparison.Ordinal)) return;

        var index = CategoryKeys.IndexOf(row);
        if (index < 0) return;

        // 1, not 0: slot 0 is 全部, which never moves.
        var target = index + delta;
        if (target < 1 || target >= CategoryKeys.Count) return;

        row.Error = null;
        CategoryKeys.Move(index, target);
        RefreshCategoryMoveState();

        // Two visible rows swapped: the whole order is written, so a later reload cannot depend on
        // the order this page happened to build its list in.
        Save(launcher => launcher.WithCategoryOrder(CategoryKeys.Select(item => item.CategoryKey)));
    }

    /// <summary>
    /// Push the arrows' enabled state. Index 0 is 全部 (never movable), so the first movable row is
    /// index 1 and it has nothing above it.
    /// </summary>
    private void RefreshCategoryMoveState()
    {
        for (var i = 0; i < CategoryKeys.Count; i++)
        {
            var row = CategoryKeys[i];
            var movable = !string.Equals(row.CategoryKey, LauncherCategoryKeys.All, StringComparison.Ordinal);
            row.SetMoveState(movable && i > 1, movable && i < CategoryKeys.Count - 1);
        }
    }

    /// <summary>
    /// Commit a recorded gesture to one category. Rejects an unparseable gesture and a duplicate
    /// binding (the overlay could only honour one of the two, and silently disabling the other
    /// would look like a lost setting), writing the error onto the row.
    /// </summary>
    public bool TrySetCategoryKey(CategoryKeyRowViewModel row, string? gesture)
    {
        var text = gesture?.Trim() ?? string.Empty;

        // Re-recording the same gesture is a no-op: saving would rebuild the row list under the
        // user's focus for nothing.
        if (string.Equals(row.GestureText, text, StringComparison.OrdinalIgnoreCase))
        {
            row.Error = null;
            return true;
        }

        if (text.Length > 0 && !GlobalHotkeyGesture.TryParse(text, out _, out _))
        {
            row.Error = Locale.Settings_Spotlight_CategoryKeys_Invalid;
            return false;
        }

        if (text.Length > 0)
        {
            var owner = CategoryKeys.FirstOrDefault(other =>
                !ReferenceEquals(other, row)
                && string.Equals(other.GestureText, text, StringComparison.OrdinalIgnoreCase));
            if (owner != null)
            {
                row.Error = string.Format(Locale.Settings_Spotlight_CategoryKeys_Taken, text, owner.Label);
                return false;
            }
        }

        row.Error = null;
        row.SetGesture(text);
        Save(launcher => launcher.WithCategoryHotkey(row.CategoryKey, text));
        return true;
    }

    /// <summary>Clear one category's key (the row's ✕).</summary>
    public void ClearCategoryKey(CategoryKeyRowViewModel row)
    {
        row.Error = null;
        row.SetGesture(string.Empty);
        Save(launcher => launcher.WithCategoryHotkey(row.CategoryKey, null));
    }

    /// <summary>Restore the F1–F7 defaults for every category.</summary>
    public void ResetCategoryKeys()
    {
        Save(launcher => launcher.WithoutCategoryHotkeys());
        RefreshCategoryKeys();
    }

    /// <summary>Localized chip label for a storage key (the same table the overlay draws from).</summary>
    private static string CategoryLabel(string key) => SpotlightCategoryVisuals.LabelForKey(key);

    // ---- 分类圆钮 (the four circles beside the field) --------------------------------

    /// <summary>One row per circle, in Alt+1..4 order — the circle's own slot, never a sortable list.</summary>
    public ObservableCollection<OrbSlotRowViewModel> OrbSlots { get; } = [];

    /// <summary>Whether the 分类圆钮 block is unfolded (view state only, like 类别快捷键).</summary>
    public bool OrbSlotsExpanded
    {
        get => orbSlotsExpanded;
        set
        {
            if (orbSlotsExpanded == value) return;
            orbSlotsExpanded = value;
            this.RaisePropertyChanged();
        }
    }

    private bool orbSlotsExpanded;

    /// <summary>
    /// Re-read the four circles from the settings. The row count never changes (it is the Alt+1..4
    /// contract), so the rows are re-seeded in place rather than rebuilt: a rebuild while a
    /// ComboBox is committing would remove the control that raised the event. The exception is the
    /// first load and a UI-language flip, where the option labels themselves change.
    /// </summary>
    public void RefreshOrbSlots()
    {
        var keys = settings.Get().EffectiveLauncher.EffectiveOrbCategories;
        var options = BuildOrbOptions();

        // A language flip leaves the KEY list intact but every label different — the rows have to
        // be rebuilt for the dropdown to speak the new language.
        var relabel = OrbSlots.Count > 0 && OrbSlots[0].Options.Count > 0
            && !string.Equals(OrbSlots[0].Options[0].Label, options[0].Label, StringComparison.Ordinal);

        if (OrbSlots.Count != keys.Count || relabel)
        {
            OrbSlots.Clear();
            for (var i = 0; i < keys.Count; i++)
                OrbSlots.Add(new OrbSlotRowViewModel(i, $"Alt+{i + 1}", options, keys[i], OnOrbSlotChanged));
            return;
        }

        for (var i = 0; i < keys.Count; i++) OrbSlots[i].SetSelection(keys[i]);
    }

    /// <summary>
    /// Commit one circle's category. Picking a category another circle already opens <b>swaps</b>
    /// the two (the settings rule), so the row that lost it is re-seeded here — the collection is
    /// not rebuilt, because this runs from inside a ComboBox's own selection change.
    /// </summary>
    private void OnOrbSlotChanged(OrbSlotRowViewModel row, string key)
    {
        Save(launcher => launcher.WithOrbCategory(row.Slot, key));

        var keys = settings.Get().EffectiveLauncher.EffectiveOrbCategories;
        for (var i = 0; i < OrbSlots.Count && i < keys.Count; i++)
        {
            if (ReferenceEquals(OrbSlots[i], row)) continue;
            OrbSlots[i].SetSelection(keys[i]);
        }
    }

    /// <summary>Back to 应用 / 文件 / 组件 / 剪贴板.</summary>
    public void ResetOrbSlots()
    {
        Save(launcher => launcher.WithoutOrbCategories());
        RefreshOrbSlots();
    }

    /// <summary>Every category a circle may open: the chip order minus 全部 ("no filter" is not a place).</summary>
    private static IReadOnlyList<OrbCategoryOption> BuildOrbOptions()
    {
        var result = new List<OrbCategoryOption>(LauncherCategoryKeys.Order.Count - 1);
        foreach (var key in LauncherCategoryKeys.Order)
        {
            if (string.Equals(key, LauncherCategoryKeys.All, StringComparison.Ordinal)) continue;
            result.Add(new OrbCategoryOption(key, SpotlightCategoryVisuals.LabelForKey(key)));
        }

        return result;
    }

    // ---- clipboard history ----------------------------------------------------------

    /// <summary>Record copied text and links into the local clipboard history.</summary>
    public bool ClipboardHistory
    {
        get => settings.Get().EffectiveLauncher.ClipboardHistory;
        set
        {
            if (value == ClipboardHistory) return;
            Save(launcher => launcher with { ClipboardHistory = value });
            this.RaisePropertyChanged();
            this.RaisePropertyChanged(nameof(ClipboardCountText));
        }
    }

    /// <summary>
    /// How many entries the history holds right now. A stopped or absent service and a switched
    /// off feature both read as 0 — the line must not advertise entries while the feature is off.
    /// </summary>
    public string ClipboardCountText
    {
        get
        {
            var count = service?.Clipboard is { } clipboard && settings.Get().EffectiveLauncher.ClipboardHistory
                ? clipboard.Entries.Count
                : 0;
            return string.Format(Locale.Settings_Spotlight_Clipboard_Count, count);
        }
    }

    /// <summary>Slider draft in days (1–30); committed on release like the other sliders.</summary>
    public double ClipboardRetentionDays
    {
        get => clipboardRetentionDraft;
        set
        {
            var days = Math.Round(value);
            if (Math.Abs(days - clipboardRetentionDraft) < 0.001) return;
            clipboardRetentionDraft = days;
            this.RaisePropertyChanged();
            this.RaisePropertyChanged(nameof(ClipboardRetentionUnit));
        }
    }

    /// <summary>The slider's unit label: the localized "{0} days" format.</summary>
    public string ClipboardRetentionUnit
        => string.Format(Locale.Settings_Spotlight_Clipboard_Days, (int)Math.Round(clipboardRetentionDraft));

    /// <summary>Persist the retention slider (from <c>ValueCommitted</c>, never the drag path).</summary>
    public void CommitClipboardRetention()
    {
        var days = Math.Clamp((int)Math.Round(clipboardRetentionDraft),
            LauncherSettings.MinClipboardRetentionDays, LauncherSettings.MaxClipboardRetentionDays);
        if (days == settings.Get().EffectiveLauncher.ClipboardRetentionDays) return;

        Save(launcher => launcher with { ClipboardRetentionDays = days });
    }

    /// <summary>Transient feedback after the history was cleared (auto-hides after 3 s).</summary>
    public string? ClipboardStatusText => clipboardStatus;

    public bool HasClipboardStatus => clipboardStatus != null;

    /// <summary>Wipe the clipboard history (memory + disk file).</summary>
    public void ClearClipboard()
    {
        service?.Clipboard.Clear();
        this.RaisePropertyChanged(nameof(ClipboardCountText));
        FlashClipboardStatus(Locale.Settings_Spotlight_Clipboard_Cleared);
    }

    private void FlashClipboardStatus(string text)
    {
        clipboardStatus = text;
        this.RaisePropertyChanged(nameof(ClipboardStatusText));
        this.RaisePropertyChanged(nameof(HasClipboardStatus));

        if (clipboardStatusTimer == null)
        {
            clipboardStatusTimer = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            clipboardStatusTimer.Tick += (_, _) =>
            {
                clipboardStatusTimer.Stop();
                clipboardStatus = null;
                this.RaisePropertyChanged(nameof(ClipboardStatusText));
                this.RaisePropertyChanged(nameof(HasClipboardStatus));
            };
        }
        clipboardStatusTimer.Stop();
        clipboardStatusTimer.Start();
    }

    public ObservableCollection<string> ClipboardExcluded { get; } = [];

    public bool IsClipboardExcludedEmpty => ClipboardExcluded.Count == 0;

    /// <summary>Add an app to the clipboard exclusion list (same rules as the blacklist).</summary>
    public void AddClipboardExclusion(string? name)
    {
        var normalized = LauncherSettings.NormalizeProcessName(name);
        if (normalized == null)
        {
            Message = Locale.Settings_Spotlight_Blacklist_Invalid;
            return;
        }

        if (settings.Get().EffectiveLauncher.IsClipboardExcluded(normalized))
        {
            Message = string.Format(Locale.Settings_Spotlight_Blacklist_Already, normalized);
            return;
        }

        Save(launcher => launcher with { ClipboardExcluded = [.. launcher.EffectiveClipboardExcluded, normalized] });
        Message = string.Format(Locale.Settings_Spotlight_Blacklist_Added, normalized);
    }

    /// <summary>Remove an app from the clipboard exclusion list.</summary>
    public void RemoveClipboardExclusion(string? name)
    {
        var normalized = LauncherSettings.NormalizeProcessName(name);
        if (normalized == null) return;

        Save(launcher =>
        {
            var remaining = launcher.EffectiveClipboardExcluded
                .Where(entry => !string.Equals(
                    LauncherSettings.NormalizeProcessName(entry), normalized, StringComparison.Ordinal))
                .ToList();
            return launcher with { ClipboardExcluded = remaining };
        });
        Message = null;
    }

    private void RefreshClipboardExcluded()
    {
        var current = settings.Get().EffectiveLauncher.EffectiveClipboardExcluded;

        if (ClipboardExcluded.SequenceEqual(current, StringComparer.Ordinal))
        {
            this.RaisePropertyChanged(nameof(IsClipboardExcludedEmpty));
            return;
        }

        ClipboardExcluded.Clear();
        foreach (var entry in current) ClipboardExcluded.Add(entry);

        this.RaisePropertyChanged(nameof(IsClipboardExcludedEmpty));
    }

}
