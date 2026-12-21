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

/// <summary>A material choice in the launcher's appearance section (null = follow the global theme).</summary>
public record LauncherSurfaceOption(string Label, SurfaceStyle? Surface)
{
    public override string ToString() => Label;
}

/// <summary>Which of the two summon gestures a recorder is capturing.</summary>
public enum SpotlightHotkeyTarget
{
    /// <summary>应用列表式唤出 (Alt+Space).</summary>
    Launcher,

    /// <summary>搜索栏式唤出 (Alt+Shift+Space).</summary>
    Search,
}

/// <summary>One entry of the 明暗模式 list (跟随全局 / 跟随系统 / 浅色 / 深色).</summary>
public record LauncherDarkModeOption(string Label, LauncherThemeMode Mode)
{
    public override string ToString() => Label;
}

/// <summary>One entry of the 应用排序 list (文件夹顺序 / 名称 / 最近使用 / 使用频率).</summary>
public record LauncherSortOption(string Label, LauncherSortMode Mode)
{
    public override string ToString() => Label;
}

/// <summary>One entry of the 搜索引擎 list; <see cref="Id"/> is the storage key ("google", "custom").</summary>
public record LauncherWebEngineOption(string Label, string Id)
{
    public override string ToString() => Label;
}

/// <summary>One entry of the 浏览器 list; <see cref="Path"/> null = the Windows default browser.</summary>
public record LauncherBrowserOption(string Label, string? Path)
{
    public override string ToString() => Label;
}

/// <summary>One category a 分类圆钮 can be pointed at; <see cref="Key"/> is the storage key.</summary>
public record OrbCategoryOption(string Key, string Label)
{
    public override string ToString() => Label;
}

/// <summary>
/// One row of the 分类圆钮 editor: which circle (Alt+1..4) it is, the category it currently opens
/// and the full list to pick from. Choosing a category the other three already use swaps the two
/// (see <see cref="LauncherSettings.WithOrbCategory"/>) instead of rejecting the choice, so the
/// four circles always name four different destinations.
/// </summary>
public sealed class OrbSlotRowViewModel : INotifyPropertyChanged
{
    private readonly Action<OrbSlotRowViewModel, string> onSelected;
    private OrbCategoryOption selected;
    private bool silent;

    public OrbSlotRowViewModel(
        int slot,
        string label,
        IReadOnlyList<OrbCategoryOption> options,
        string key,
        Action<OrbSlotRowViewModel, string> onSelected)
    {
        Slot = slot;
        Label = label;
        Options = options;
        this.onSelected = onSelected;
        selected = options.FirstOrDefault(option => option.Key == key) ?? options[0];
    }

    /// <summary>0-based position, i.e. Alt+<see cref="Slot"/>+1.</summary>
    public int Slot { get; }

    /// <summary>The circle this row edits ("Alt+1").</summary>
    public string Label { get; }

    /// <summary>Every category a circle may open (全部 is not one: it is "no filter").</summary>
    public IReadOnlyList<OrbCategoryOption> Options { get; }

    /// <summary>The category in force. Writing it commits the choice; a programmatic re-seed is silent.</summary>
    public OrbCategoryOption SelectedOption
    {
        get => selected;
        set
        {
            if (value == null || selected.Key == value.Key) return;
            selected = value;
            OnPropertyChanged();
            if (!silent) onSelected(this, value.Key);
        }
    }

    /// <summary>Re-seed the row from the settings without firing the commit callback.</summary>
    public void SetSelection(string key)
    {
        var option = Options.FirstOrDefault(candidate => candidate.Key == key);
        if (option == null || option.Key == selected.Key) return;

        silent = true;
        try
        {
            SelectedOption = option;
        }
        finally
        {
            silent = false;
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}

/// <summary>
/// One row of the category-lock editor: the chip it binds, its current gesture and a row-local
/// error. The error lives on the row (not on the shared <c>Message</c>) so a rejected key does
/// not move the user away from the box they are working in.
/// </summary>
public sealed class CategoryKeyRowViewModel : INotifyPropertyChanged
{
    private string gestureText;
    private string? error;

    public CategoryKeyRowViewModel(string categoryKey, string label, string gestureText)
    {
        CategoryKey = categoryKey;
        Label = label;
        this.gestureText = gestureText;
    }

    /// <summary>Storage key (<see cref="LauncherCategoryKeys"/>).</summary>
    public string CategoryKey { get; }

    /// <summary>Localized chip label (全部 / 应用 / 图片 …).</summary>
    public string Label { get; }

    /// <summary>The gesture in force; empty means "this category has no key".</summary>
    public string GestureText
    {
        get => gestureText;
        private set
        {
            if (gestureText == value) return;
            gestureText = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(DisplayText));
        }
    }

    /// <summary>What the box shows: the gesture, or the localized "未设置" for an unbound row.</summary>
    public string DisplayText => gestureText.Length == 0
        ? Locale.Settings_Spotlight_CategoryKeys_None
        : gestureText;

    /// <summary>Row-local error ("已用于…" / "需要修饰键…"); cleared on the next successful commit.</summary>
    public string? Error
    {
        get => error;
        set
        {
            if (error == value) return;
            error = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasError));
        }
    }

    public bool HasError => !string.IsNullOrEmpty(error);

    /// <summary>
    /// Whether the ↑ button is live. 全部 never moves (it is the "no filter" entry and stays
    /// first), and the first movable row has nothing above it.
    /// </summary>
    public bool CanMoveUp
    {
        get => canMoveUp;
        private set
        {
            if (canMoveUp == value) return;
            canMoveUp = value;
            OnPropertyChanged();
        }
    }

    /// <summary>Whether the ↓ button is live (false for the last row).</summary>
    public bool CanMoveDown
    {
        get => canMoveDown;
        private set
        {
            if (canMoveDown == value) return;
            canMoveDown = value;
            OnPropertyChanged();
        }
    }

    private bool canMoveUp;
    private bool canMoveDown;

    /// <summary>
    /// The row's arrow state, recomputed by the page after every reorder. Position is the only
    /// thing it depends on, so it is pushed in rather than computed from the collection (the row
    /// has no idea where it sits).
    /// </summary>
    public void SetMoveState(bool up, bool down)
    {
        CanMoveUp = up;
        CanMoveDown = down;
    }

    /// <summary>Apply a committed gesture to the row (the settings page calls this after Save).</summary>
    public void SetGesture(string text) => GestureText = text;

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}

