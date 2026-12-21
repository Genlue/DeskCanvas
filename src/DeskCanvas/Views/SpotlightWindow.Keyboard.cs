using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Data.Converters;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DeskCanvas.Core.Interfaces;
using DeskCanvas.Core.Models.Settings;
using DeskCanvas.Locales;
using DeskCanvas.Services;
using DeskCanvas.UI.Animation;
using DeskCanvas.ViewModels;

namespace DeskCanvas.Views;

public partial class SpotlightWindow
{
    // ---- keyboard: one handler, two routes ------------------------------------------

    private void OnQueryBoxTunnelKeyDown(object? sender, KeyEventArgs e) => HandleKey(e);

    private void OnQueryBoxTunnelKeyUp(object? sender, KeyEventArgs e) => HandleKeyUp(e);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        HandleKey(e);
        if (!e.Handled) base.OnKeyDown(e);
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        HandleKeyUp(e);
        if (!e.Handled) base.OnKeyUp(e);
    }

    /// <summary>
    /// The release half of the Alt gesture: the circles live exactly as long as the modifier does.
    /// <para>
    /// Marked handled for the same reason the press is: a bare Alt tap that reaches the shell is a
    /// menu gesture (and a beep on Windows), and this launcher has no menu to open. The tunnel
    /// handler on the field and this override cover both routes — a TextBox may consume a KeyUp of
    /// its own, which would otherwise leave the circles on screen forever.
    /// </para>
    /// </summary>
    private void HandleKeyUp(KeyEventArgs e)
    {
        if (e.Key is Key.LeftAlt or Key.RightAlt)
        {
            if (IsVisible) RetractCategoryOrbs();
            e.Handled = true;
            return;
        }

        // Alt was already reported up before this key was (a focus round-trip can swallow the Alt
        // KeyUp): any key released with no Alt modifier means the cluster lost its reason to be.
        if (categoryOrbsShown && !e.KeyModifiers.HasFlag(KeyModifiers.Alt)) RetractCategoryOrbs();
    }

    /// <summary>
    /// The whole keyboard contract. Reached twice by design: tunneling (ahead of the field's own key
    /// handling) while the search field holds focus, and bubbling for every other focus target.
    /// Typed characters and plain Backspace are never marked handled, so IME and editing stay
    /// untouched. Plain ←/→ stay with the field (caret movement) too; the category bar answers to
    /// <b>Ctrl+←/→</b> — in the app grid that walks the cluster capsules, while a query is up it
    /// walks the filter chips (see <see cref="StepCategory"/>).
    /// </summary>
    private void HandleKey(KeyEventArgs e)
    {
        if (!IsVisible) return;
        HandleKeyCore(e);
    }

    /// <summary>The contract itself, without the "is the window on screen" gate.</summary>
    private void HandleKeyCore(KeyEventArgs e)
    {
        var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        var alt = e.KeyModifiers.HasFlag(KeyModifiers.Alt);
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);

        // 分类圆钮: holding Alt splits the four circles out of the field's right edge. Any event that
        // merely CARRIES Alt counts too (Alt+2 is a key event with the modifier, not an Alt key
        // event), so the cluster is out before the number is read. The bare Alt press is marked
        // handled, which is what keeps Windows from beeping at it or opening a system menu.
        if (alt || e.Key is Key.LeftAlt or Key.RightAlt)
        {
            RevealCategoryOrbs();
            if (e.Key is Key.LeftAlt or Key.RightAlt)
            {
                e.Handled = true;
                return;
            }
        }

        // Alt+1..4 opens a category directly — no query needed. Checked before the rebindable
        // category gestures: the circles are the discoverable form of the same idea, and the
        // F1–F7 defaults keep their slots untouched.
        if (alt && !ctrl)
        {
            var orbIndex = OrbIndexForKey(e.Key);
            if (orbIndex >= 0)
            {
                ActivateCategoryOrb(orbIndex);
                e.Handled = true;
                return;
            }
        }

        switch (e.Key)
        {
            case Key.Escape:
                // First Esc leaves whatever the field is in — a browse, then a query — and only the
                // next one closes the overlay (the existing "Esc clears, Esc dismisses" contract,
                // with the browse state counted as a step of its own).
                if (viewModel.IsBrowsing || !string.IsNullOrEmpty(QueryBox.Text))
                {
                    ClearQuery();
                    e.Handled = true;
                    return;
                }

                Dismiss();
                e.Handled = true;
                return;

            case Key.Enter:
                // A valid expression owns Enter: the answer the user just produced is what they
                // want, and no app row could be a better target than the formula they typed.
                if (!ctrl && !shift && viewModel.HasCalculation)
                {
                    _ = CopyCalculationAsync();
                    e.Handled = true;
                    return;
                }

                // Ctrl/Shift+Enter reveals a file hit instead of opening it — Spotlight's
                // "show in Finder" gesture, and the only way to get at a file's folder.
                _ = ActivateSelectedAsync(reveal: ctrl || shift);
                e.Handled = true;
                return;

            case Key.Tab when e.KeyModifiers is KeyModifiers.None or KeyModifiers.Shift:
                MoveFocusZone(shift ? -1 : 1);
                e.Handled = true;
                return;

            case Key.Back when alt && !ctrl:
                ClearQuery();
                e.Handled = true;
                return;

            case Key.OemComma when ctrl && !alt:
                viewModel.RequestOpenSettings();
                e.Handled = true;
                return;
        }

        // Category lock (F1–F7 by default, user-rebindable). Checked before the modifier gate:
        // the gesture may legitimately carry Ctrl/Alt/Shift, and it must win over typing even
        // while the search field owns focus.
        if (TrySelectCategoryByGesture(e))
        {
            return;
        }

        // Ctrl + ←/→ walks the category bar: the app grid's clusters while the grid is up, the
        // search filter chips while a query is. Ctrl is what makes this a category gesture —
        // plain ←/→ belong to the text field again (caret movement), which is why the plain-arrow
        // branch below only steps a bar when the bar itself holds the focus.
        if (ctrl && !alt && e.Key is Key.Left or Key.Right)
        {
            if (StepCategory(e.Key == Key.Left ? -1 : 1)) e.Handled = true;
            return;
        }

        if (ctrl || alt) return;

        switch (e.Key)
        {
            case Key.Down:
                HandleDown();
                e.Handled = true;
                return;

            case Key.Up:
                HandleUp();
                e.Handled = true;
                return;

            case Key.Left:
                if (HandleLeftRight(-1)) e.Handled = true;
                return;

            case Key.Right:
                if (HandleLeftRight(1)) e.Handled = true;
                return;
        }
    }

    private void HandleDown()
    {
        switch (focusZone)
        {
            case SpotlightFocusZone.Search:
            case SpotlightFocusZone.Categories:
                EnterNextZoneDown();
                break;

            case SpotlightFocusZone.Recents:
                EnterGrid();
                break;

            case SpotlightFocusZone.List:
                MoveSelection(viewModel.IsFiltering ? 1 : GridColumns);
                break;

            case SpotlightFocusZone.Preview:
                break;
        }
    }

    private void HandleUp()
    {
        switch (focusZone)
        {
            case SpotlightFocusZone.List when viewModel.IsFiltering:
                if (ResultList.SelectedIndex <= FirstListIndex())
                {
                    focusZone = SpotlightFocusZone.Search;
                    QueryBox.Focus();
                }
                else
                {
                    MoveSelection(-1);
                }

                break;

            case SpotlightFocusZone.List:
                if (GridList.SelectedIndex < GridColumns)
                {
                    StepBackFromGrid();
                }
                else
                {
                    MoveSelection(-GridColumns);
                }

                break;

            case SpotlightFocusZone.Recents:
                focusZone = SpotlightFocusZone.Search;
                QueryBox.Focus();
                break;
        }
    }

    /// <summary>
    /// Plain ←/→. They only mean "next / previous category" when a bar itself holds the focus;
    /// everywhere else they are left alone so the search field keeps its caret movement (the
    /// category gesture is Ctrl+←/→, see <see cref="StepCategory"/>).
    /// </summary>
    /// <returns>True when the key was consumed.</returns>
    private bool HandleLeftRight(int delta)
    {
        switch (focusZone)
        {
            case SpotlightFocusZone.Categories:
                return StepCategory(delta);

            case SpotlightFocusZone.Recents:
                StepRowIndex(RecentItemsControl, ref recentIndex, delta);
                return true;

            case SpotlightFocusZone.List:
                // The results list is vertical: ←/→ have nothing to move there.
                if (viewModel.IsFiltering) return false;
                MoveSelection(delta);
                return true;
        }

        return false;
    }

    /// <summary>
    /// Move the category lock one position. The two bars share this gesture but never share the
    /// screen: while a query is up it is the search filter chips, otherwise the app grid's
    /// clusters. Both are <b>rings</b> — ← on the first chip lands on the last one — so neither end
    /// is a dead key.
    /// </summary>
    /// <returns>True when a bar was on screen and consumed the step.</returns>
    private bool StepCategory(int delta)
    {
        if (viewModel.IsFiltering)
        {
            var count = viewModel.Categories.Count;
            if (count == 0) return false;

            var next = ((viewModel.ActiveCategory + delta) % count + count) % count;
            viewModel.SetCategory(next);
            return true;
        }

        if (currentSurface != SpotlightSurface.Grid || viewModel.AppCategories.Count <= 1) return false;
        viewModel.StepAppCategory(delta);
        return true;    }

    /// <summary>Down from the search field / category bar: filtering jumps straight into the list,
    /// the empty query chains 最近 → 网格.</summary>
    private void EnterNextZoneDown()
    {
        if (viewModel.IsFiltering)
        {
            EnterListFromTop();
            return;
        }

        if (RecentRow.IsVisible)
        {
            EnterRowIndex(RecentItemsControl, ref recentIndex);
            focusZone = SpotlightFocusZone.Recents;
            return;
        }

        EnterGrid();
    }

    private void EnterListFromTop()
    {
        // ↓ means "the next row". A row is already chosen the moment a query or a category is
        // set (the top hit), so re-selecting row 0 here would swallow the first keystroke after
        // every category switch — the list would only start moving on the second ↓.
        if (ResultList.SelectedIndex >= 0)
        {
            if (ResultList.SelectedIndex + 1 < ResultList.ItemCount) MoveSelection(1);
            focusZone = SpotlightFocusZone.List;
            return;
        }

        selectedIndex = 0;
        UpdateMode();
        focusZone = SpotlightFocusZone.List;
    }

    private void EnterGrid()
    {
        if (!ActiveListVisible) return;
        if (ActiveList.SelectedIndex < 0)
        {
            selectedIndex = 0;
            UpdateMode();
        }

        focusZone = SpotlightFocusZone.List;
    }

    private void StepBackFromGrid()
    {
        if (RecentRow.IsVisible)
        {
            EnterRowIndex(RecentItemsControl, ref recentIndex);
            focusZone = SpotlightFocusZone.Recents;
        }
        else
        {
            focusZone = SpotlightFocusZone.Search;
            QueryBox.Focus();
        }
    }

    private void EnterRowIndex(ItemsControl control, ref int index)
    {
        index = 0;
        FocusRowIndex(control, index);
    }

    private void StepRowIndex(ItemsControl control, ref int index, int delta)
    {
        var count = control.ItemCount;
        if (count == 0) return;
        index = Math.Clamp(index + delta, 0, count - 1);
        FocusRowIndex(control, index);
    }

    private void FocusRowIndex(ItemsControl control, int index)
    {
        if (control.ContainerFromIndex(index) is not Control container) return;
        (container.GetVisualDescendants().OfType<Button>().FirstOrDefault() ?? container).Focus();

        // The strip scrolls with the grid now, so a row the user scrolled past is off-screen and
        // focusing it does not bring it back on its own.
        ScrollTileIntoView(container);
    }

    private int FirstListIndex() => viewModel.IsFiltering ? NearestSelectableIndex(viewModel.Results, 0, +1) : 0;

    private ListBox ActiveList => viewModel.IsFiltering ? ResultList : GridList;

    /// <summary>Whether the active list is the surface on screen and has a row to move onto.</summary>
    private bool ActiveListVisible => currentSurface switch
    {
        SpotlightSurface.Results => ResultList.ItemCount > 0,
        SpotlightSurface.Grid => GridList.ItemCount > 0,
        _ => false,
    };

    private int GridColumns => Math.Max(1, settings.Get().EffectiveLauncher.Columns);

    private void MoveSelection(int delta)
    {
        var list = viewModel.IsFiltering ? ResultList : GridList;
        var count = list.ItemCount;
        if (count == 0) return;

        var next = Math.Clamp(list.SelectedIndex + delta, 0, count - 1);

        // Group captions are not rows: step over them instead of selecting a label.
        if (viewModel.IsFiltering)
        {
            var direction = delta >= 0 ? 1 : -1;
            var resolved = NearestSelectableIndex(viewModel.Results, next, direction);
            if (resolved >= 0) next = resolved;
        }

        list.SelectedIndex = next;
        ScrollActiveIntoView(list, next);
        selectedIndex = next;
        focusZone = SpotlightFocusZone.List;
    }

    // ---- focus zones (Tab cycle) ----------------------------------------------------

    /// <summary>Tab cycle: search box → category chips → list → preview buttons → search box.</summary>
    private void MoveFocusZone(int delta)
    {
        var order = new List<SpotlightFocusZone>();
        if (CategoryBarOnScreen) order.Add(SpotlightFocusZone.Categories);
        if (ActiveListVisible) order.Add(SpotlightFocusZone.List);
        if (FirstPreviewButton() != null) order.Add(SpotlightFocusZone.Preview);

        if (order.Count == 0)
        {
            focusZone = SpotlightFocusZone.Search;
            QueryBox.Focus();
            return;
        }

        var index = order.IndexOf(focusZone);
        if (index < 0)
        {
            focusZone = delta > 0 ? order[0] : order[^1];
            FocusZoneTarget(focusZone);
            return;
        }

        var next = index + delta;
        if (next < 0 || next >= order.Count)
        {
            focusZone = SpotlightFocusZone.Search;
            QueryBox.Focus();
            return;
        }

        focusZone = order[next];
        FocusZoneTarget(focusZone);
    }

    /// <summary>
    /// True while a category bar owns row 1: the search filter chips while a query is up, or the
    /// app grid's cluster capsules while the grid is. They never share the row, and which one it is
    /// follows the surface, not a visibility flag.
    /// </summary>
    private bool CategoryBarOnScreen => currentSurface == SpotlightSurface.Grid
        ? appCategoryChips.Count > 0
        : viewModel.IsFiltering && categoryChips.Count > 0;

    /// <summary>The chips of whichever bar the surface owns.</summary>
    private List<Button> ChipsOnScreen =>
        currentSurface == SpotlightSurface.Grid ? appCategoryChips : categoryChips;

    private void FocusZoneTarget(SpotlightFocusZone zone)
    {
        switch (zone)
        {
            case SpotlightFocusZone.Categories:
                var chips = ChipsOnScreen;
                if (chips.Count == 0) break;
                var active = currentSurface == SpotlightSurface.Grid
                    ? viewModel.ActiveAppCategory
                    : viewModel.ActiveCategory;
                chips[Math.Clamp(active, 0, chips.Count - 1)].Focus();
                break;

            case SpotlightFocusZone.List:
                var list = ActiveList;
                if (list.SelectedIndex < 0)
                {
                    selectedIndex = 0;
                    UpdateMode();
                }

                if (list.ContainerFromIndex(list.SelectedIndex) is ListBoxItem container)
                {
                    container.Focus();
                    // Tab can land on a row the wheel already scrolled past: the grid's scroller is
                    // shared with the 最近使用 strip, so the list cannot bring its own row back.
                    if (ReferenceEquals(list, GridList)) ScrollTileIntoView(container);
                }

                break;

            case SpotlightFocusZone.Preview:
                FirstPreviewButton()?.Focus();
                break;
        }
    }

    private Button? FirstPreviewButton()
    {
        if (!previewShown) return null;
        return PreviewOpenButton.IsVisible ? PreviewOpenButton
            : PreviewRevealButton.IsVisible ? PreviewRevealButton
            : PreviewRunButton.IsVisible ? PreviewRunButton
            : PreviewCopyButton.IsVisible ? PreviewCopyButton
            : null;
    }

    /// <summary>A zone whose host row disappeared (query cleared, mode swap) folds back to Search.</summary>
    private void ValidateFocusZone()
    {
        if (focusZone == SpotlightFocusZone.Categories && !CategoryBarOnScreen)
        {
            focusZone = SpotlightFocusZone.Search;
        }

        if (focusZone == SpotlightFocusZone.List && !ActiveListVisible)
        {
            focusZone = SpotlightFocusZone.Search;
        }

        if (focusZone == SpotlightFocusZone.Recents && !RecentRow.IsVisible)
        {
            focusZone = SpotlightFocusZone.Search;
        }

        if (focusZone == SpotlightFocusZone.Preview && FirstPreviewButton() == null)
        {
            focusZone = SpotlightFocusZone.Search;
        }
    }

}
