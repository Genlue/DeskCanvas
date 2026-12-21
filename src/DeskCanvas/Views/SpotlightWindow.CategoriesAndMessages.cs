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
    // ---- category chips -------------------------------------------------------------

    private void BuildCategoryChips()
    {
        CategoryBar.Children.Clear();
        categoryChips.Clear();

        foreach (var category in viewModel.Categories)
        {
            var chip = new Button
            {
                Classes = { "category-chip" },
                Content = new TextBlock { Text = category.Label },
            };
            var index = categoryChips.Count;
            chip.Click += (_, _) => viewModel.SetCategory(index);
            CategoryBar.Children.Add(chip);
            categoryChips.Add(chip);
        }

        RefreshCategoryChips();
        RebuildCategoryGestures();
    }

    /// <summary>
    /// Parse the configured category gestures once per settings change. The chip tooltip is the
    /// only place the binding is visible, so it is written in the same pass.
    /// </summary>
    private void RebuildCategoryGestures()
    {
        var hotkeys = settings.Get().EffectiveLauncher.EffectiveCategoryHotkeys;
        var parsed = new Dictionary<int, GlobalHotkeyGesture>();

        for (var index = 0; index < viewModel.Categories.Count; index++)
        {
            var key = CategoryKey(viewModel.Categories[index].Kind);
            if (!hotkeys.TryGetValue(key, out var text) || string.IsNullOrWhiteSpace(text)) continue;
            if (!GlobalHotkeyGesture.TryParse(text, out var gesture, out _)) continue;

            // Duplicate bindings are resolved by bar order: the first chip owns the key, exactly
            // as LauncherSettings.Normalize resolved them in storage.
            if (parsed.Values.Any(existing => existing == gesture)) continue;
            parsed[index] = gesture;
        }

        categoryGestures = parsed;

        for (var index = 0; index < categoryChips.Count; index++)
        {
            ToolTip.SetTip(categoryChips[index],
                parsed.TryGetValue(index, out var gesture)
                    ? gesture.Text
                    : Locale.Spotlight_Category_NoHotkey);
        }
    }

    /// <summary>Storage key of a category (must match <see cref="LauncherCategoryKeys"/>).</summary>
    private static string CategoryKey(SpotlightCategoryKind kind) => kind switch
    {
        SpotlightCategoryKind.All => LauncherCategoryKeys.All,
        SpotlightCategoryKind.Apps => LauncherCategoryKeys.Apps,
        SpotlightCategoryKind.Images => LauncherCategoryKeys.Images,
        SpotlightCategoryKind.Files => LauncherCategoryKeys.Files,
        SpotlightCategoryKind.Folders => LauncherCategoryKeys.Folders,
        SpotlightCategoryKind.Widgets => LauncherCategoryKeys.Widgets,
        SpotlightCategoryKind.Web => LauncherCategoryKeys.Web,
        _ => LauncherCategoryKeys.Clipboard,
    };

    /// <summary>Lock the search to the category whose gesture was pressed. Returns true when one matched.</summary>
    private bool TrySelectCategoryByGesture(KeyEventArgs e)
    {
        foreach (var (index, gesture) in categoryGestures)
        {
            if (!gesture.Matches(e.Key, e.KeyModifiers)) continue;

            viewModel.SetCategory(index);
            e.Handled = true;
            return true;
        }

        return false;
    }

    private void RefreshCategoryChips()
    {
        for (var i = 0; i < categoryChips.Count; i++)
        {
            categoryChips[i].Classes.Set("selected", i == viewModel.ActiveCategory);
        }
    }

    // ---- 分类圆钮: four circles beside the search bar --------------------------------------
    //
    // macOS 26 Spotlight's category buttons, as a hold-Alt gesture: four <b>independent circles</b>
    // in the strip of window to the RIGHT of the bar — never four holes punched in the bar itself.
    //   · the bar pays for them. TargetCardWidth gives up the cluster's room, so <c>bar + circles</c>
    //     is exactly the width the bar had before Alt and the overlay never grows a strip on the
    //     right (the reported "多出一截");
    //   · the window stands still for the whole gesture — the card is the thing that travels, which
    //     is also why the bar's left edge never moves while the circles split out of its right one;
    //   · the cluster is right-aligned in the room the card released and drawn BEHIND the card, so
    //     while the bar is still wide it covers them: the split reads as the bar tearing open
    //     rather than as four buttons popping in;
    //   · each circle lands on its own 30 ms beat from slightly small, so the row is read left to
    //     right instead of arriving as one blob.
    // Alt+1..4 (or a click) opens that category with no query at all; the release pulls them back
    // on the collapse spring. The gesture belongs to the BARE SEARCH BAR only: the app grid has its
    // own capsule bar and a query has the filter chips, so on those surfaces Alt reveals nothing
    // (RevealCategoryOrbs) — while Alt+1..4 keeps working everywhere.

    /// <summary>Hover lift of one circle. 1.04, because 64 DIP is already a target, not a tile.</summary>
    private const double OrbHoverScale = 1.04;

    /// <summary>
    /// Where a circle starts its landing: 92% of its size, fading in. It settles to 1/1 at its own
    /// place — the circle is the resting shape, not the starting one.
    /// </summary>
    private const double OrbEnterScale = 0.92;

    /// <summary>
    /// The four circles in the order the settings ask for. A category this build does not know
    /// (a key from a newer release, a hand-edited file) is simply absent — the list is exactly as
    /// long as what resolved, and <see cref="ActivateCategoryOrb"/> ignores the rest.
    /// </summary>
    private OrbDefinition[] ResolveOrbDefs()
    {
        IReadOnlyList<string> keys;
        try
        {
            keys = settings.Get().EffectiveLauncher.EffectiveOrbCategories;
        }
        catch
        {
            keys = LauncherSettings.DefaultOrbCategories;
        }

        var result = new List<OrbDefinition>(LauncherSettings.OrbCount);
        foreach (var key in keys)
        {
            if (SpotlightCategoryVisuals.KindForKey(key) is not { } kind) continue;
            result.Add(new OrbDefinition(
                LauncherCategoryKeys.Match(key) ?? key,
                kind,
                SpotlightCategoryVisuals.GlyphFor(kind),
                SpotlightCategoryVisuals.LabelFor(kind)));
        }

        return [.. result];
    }

    /// <summary>
    /// Build the four circles once. They are Buttons (the pointer half of the gesture) but
    /// <b>not focusable</b>: the keyboard belongs to the search field, and a Tab stop that only
    /// exists while Alt is held would be a trap.
    /// </summary>
    private void BuildCategoryOrbs()
    {
        CategoryOrbCluster.Children.Clear();
        categoryOrbs.Clear();
        CategoryOrbCluster.Spacing = CategoryOrbGap;

        orbDefs = ResolveOrbDefs();

        for (var i = 0; i < orbDefs.Length; i++)
        {
            var def = orbDefs[i];
            var index = i;

            // The mark is the whole face, centred: the circle is one shape, and anything under the
            // glyph would turn it back into a labelled button.
            var orb = new Button
            {
                Classes = { "category-orb" },
                Content = CreateOrbGlyph(def.Glyph),
                Focusable = false,
                Width = orbDiameter,
                Height = orbDiameter,
                RenderTransformOrigin = RelativePoint.Center,
                RenderTransform = new ScaleTransform(1, 1),
            };

            // The number used to be printed under the mark; with it gone the shortcut has to live
            // somewhere, and the tooltip is the only place left. The label still leads, because
            // that is what the circle is.
            ToolTip.SetTip(orb, $"{def.Label} · Alt+{index + 1}");
            orb.Click += (_, _) => ActivateCategoryOrb(index);
            orb.PointerEntered += (_, _) => AnimateOrbScale(orb, OrbHoverScale);
            orb.PointerExited += (_, _) => AnimateOrbScale(orb, 1);

            // The template arrives with the style system (on attach), which is after the first
            // ApplyAppearance — replay the cached material once the pass that built it is over
            // (posting, not calling inline: the handler runs inside the style application).
            orb.TemplateApplied += (_, _) => Dispatcher.UIThread.Post(
                () => ApplyOrbGlassLayer(orb), DispatcherPriority.Background);

            CategoryOrbCluster.Children.Add(orb);
            categoryOrbs.Add(orb);
        }

        UpdateCategoryOrbSelection();
    }

    /// <summary>
    /// Repaint the circles in place when 设置 › 分类圆钮 points one at another category. Only the
    /// face and the tooltip change (the count is the Alt+1..4 contract, so it never does), which is
    /// why this updates the existing buttons instead of rebuilding the cluster: a rebuild would
    /// drop the reveal flight if the overlay happens to be open while the settings page is used.
    /// </summary>
    private void RefreshCategoryOrbs()
    {
        var next = ResolveOrbDefs();
        if (next.Length != orbDefs.Length)
        {
            // Only reachable when a hand-edited settings file names fewer categories than the
            // count allows. New buttons carry no fill yet — the appearance pass that paints them
            // already ran in this settings change, so it is replayed (and it cannot re-enter here:
            // the definitions now match).
            BuildCategoryOrbs();
            ApplyAppearance();
            return;
        }

        var changed = false;
        for (var i = 0; i < next.Length; i++)
        {
            if (next[i] == orbDefs[i]) continue;
            changed = true;
            break;
        }

        if (!changed) return;

        orbDefs = next;

        for (var i = 0; i < orbDefs.Length && i < categoryOrbs.Count; i++)
        {
            var def = orbDefs[i];
            categoryOrbs[i].Content = CreateOrbGlyph(def.Glyph);
            ToolTip.SetTip(categoryOrbs[i], $"{def.Label} · Alt+{i + 1}");
        }

        // The mark's size is the circle's, not the artwork's, so the new face lands on the pitch
        // the current gesture already paid for.
        ApplyOrbClusterGeometry();
        UpdateCategoryOrbSelection();
    }

    /// <summary>
    /// The glass surface inside one circle (the template's material layer), or null until the
    /// template has been applied. A pure lookup on purpose: forcing <c>ApplyTemplate()</c> from the
    /// appearance pass built the template mid-flight and re-entered layout.
    /// </summary>
    private static DeskCanvas.Views.Controls.LiquidGlassSurface? OrbGlassLayer(Button orb)
        => orb.GetVisualDescendants().OfType<DeskCanvas.Views.Controls.LiquidGlassSurface>().FirstOrDefault();

    /// <summary>
    /// Push the current material onto one circle's glass layer.
    /// <para>
    /// The three values are cached by <see cref="ApplyAppearance"/> and replayed from here, because
    /// the layer does not exist yet on the first pass: the orb's template is applied by the style
    /// system when the window is attached, which is <i>after</i> the appearance resolves. Missing
    /// that window left the layer with a null Material — it painted nothing and the flat fill under
    /// it showed through as "还是半透明". <see cref="Button.TemplateApplied"/> is what closes it.
    /// </para>
    /// </summary>
    private void ApplyOrbGlassLayer(Button orb)
    {
        if (OrbGlassLayer(orb) is not { } glass) return;

        // Order matters: the material is what kicks a prepare, and the prepare reads the sampling
        // mode — so the shape and the sampling source are in place before it.
        //
        // No RequestRender here. Asking four surfaces for an immediate frame at summon time made
        // each of them capture the desktop at once, and the overlay froze on its own first frame.
        // The sampler paces them like every other glass surface (frames are dropped under load, not
        // queued), so the circles fill in on the first tick instead of all at the same instant.
        glass.CornerRadius = new CornerRadius(orbDiameter / 2);
        glass.ScreenSampling = orbGlassSampleScreen;
        glass.Material = orbGlassMaterial;
        glass.IsVisible = orbGlassVisible;
    }

    /// <summary>
    /// Give the circles the diameter the current bar pays for. Called before every reveal (and on a
    /// settings/theme pass, so the hairline brush follows): a narrow launcher gives up less room and
    /// gets smaller circles instead of a squeezed search field.
    /// </summary>
    private void ApplyOrbClusterGeometry()
    {
        CategoryOrbCluster.Spacing = CategoryOrbGap;

        // The circles are centred on the BAR, not on the window: the window is SurfaceTopInset
        // taller than the card (the summon rise's headroom), so the offset is the inset plus half
        // the bar's leftover air. The trailing margin is the room the hover lift grows into — the
        // rightmost circle used to be cut flat by the window's edge.
        CategoryOrbCluster.Margin = new Thickness(
            0,
            SurfaceTopInset + Math.Max(0, (SearchBarHeight - orbDiameter) / 2),
            CategoryOrbTrailGap,
            0);

        // The mark follows the circle: 18 DIP inside 64 is the resting proportion, and a narrow
        // launcher's 32 DIP circle gets a 10 DIP mark instead of one that fills it edge to edge.
        var glyph = Math.Clamp(orbDiameter * 0.28, 10, 18);

        foreach (var orb in categoryOrbs)
        {
            if (Math.Abs(orb.Width - orbDiameter) > 0.01) orb.Width = orbDiameter;
            if (Math.Abs(orb.Height - orbDiameter) > 0.01) orb.Height = orbDiameter;

            if (orb.Content is Panel face)
            {
                if (Math.Abs(face.Width - glyph) > 0.01) face.Width = glyph;
                if (Math.Abs(face.Height - glyph) > 0.01) face.Height = glyph;
            }

            // A capsule of half the diameter is a circle; the glass layer draws its own outline.
            if (OrbGlassLayer(orb) is { } glass)
            {
                var radius = new CornerRadius(orbDiameter / 2);
                if (Math.Abs(glass.CornerRadius.TopLeft - radius.TopLeft) > 0.01) glass.CornerRadius = radius;
            }
        }
    }

    /// <summary>
    /// One circle's mark, from the same <see cref="SpotlightGlyphs"/> geometry the search field
    /// paints: a filled Path for the SVG artwork, a stroked Path (1.7, round caps/joins) for the
    /// marks that are drawn. Never a bitmap — the ink is the theme's brush, so the circles follow
    /// light/dark and all three materials exactly like the field's own glyph.
    /// </summary>
    private static Panel CreateOrbGlyph(SpotlightGlyphKind kind)
    {
        var filled = SpotlightGlyphs.IsFilled(kind);
        var panel = new Panel
        {
            Width = 18,
            Height = 18,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
        };

        panel.Children.Add(new Avalonia.Controls.Shapes.Path
        {
            Data = SpotlightGlyphs.Fill(kind),
            Stretch = Stretch.Uniform,
            Classes = { "orb-filled" },
            IsVisible = filled,
        });
        panel.Children.Add(new Avalonia.Controls.Shapes.Path
        {
            Data = SpotlightGlyphs.Stroke(kind),
            Stretch = Stretch.Uniform,
            Classes = { "orb-stroked" },
            IsVisible = !filled,
        });

        return panel;
    }

    /// <summary>
    /// Alt down: the bar gives up the room, then the four circles land in it, one beat apart.
    /// <para>
    /// The width goes through <see cref="ApplyCardGeometry"/> — the very call a query makes when the
    /// preview column opens — so the bar narrowing is one flight on one easing. The circles are not
    /// faded in where they stand: they are drawn <b>behind</b> the card, so the narrowing bar
    /// uncovers them from left to right, and their own entrance (0.92 → 1 with a fade, 30 ms apart)
    /// only supplies the beat.
    /// </para>
    /// <para>
    /// <b>The bare bar owns the gesture.</b> On the app grid the capsule bar already answers "pick a
    /// category", and a query has the filter chips; on both, Alt must do nothing at all — no
    /// circles, no width change (the reported "应用网格页面不应该弹圆圈"). Alt+1..4 still opens the
    /// category directly (see the keyboard contract), because that shortcut is the discoverable half
    /// of the same idea and costs no room.
    /// </para>
    /// </summary>
    private void RevealCategoryOrbs()
    {
        if (categoryOrbsShown) return;

        // 搜索栏式 with an empty query is the only surface with room for the gesture.
        if (ResolveSurface() != SpotlightSurface.Bar) return;

        // A launcher too narrow to pay for four readable circles keeps them away rather than
        // eating the field.
        if (OrbClusterFor(BaseCardWidth(settings.Get().EffectiveLauncher)).Room <= 0) return;

        categoryOrbsShown = true;
        orbFlight++;
        UpdateCategoryOrbSelection();
        CategoryOrbCluster.IsVisible = true;

        // Replay the cached material in case a layer's template landed after the last appearance
        // pass. Property writes only — the first frame comes from the sampler's next tick.
        var configured = 0;
        foreach (var orb in categoryOrbs)
        {
            ApplyOrbGlassLayer(orb);
            if (OrbGlassLayer(orb)?.Material is not null) configured++;
        }

        // "the circles are not glass" is otherwise unanswerable from the outside: this records what
        // the four layers were actually given, in the same trace the card writes to.
        GlassDiagnostics.Event(
            $"[spotlight] orbs: glass={orbGlassVisible} surface={orbGlassMaterial?.EffectiveSurface} " +
            $"sample={orbGlassSampleScreen} d={orbDiameter:F0} layers={configured}/{categoryOrbs.Count}");

        // The geometry resolves both numbers this gesture needs — the room the bar gives up and the
        // diameter the circles wear for it — so the cluster is sized from its answer, never from the
        // previous bar's.
        ApplyCardGeometry(settings.Get().EffectiveLauncher);
        ApplyOrbClusterGeometry();

        var flight = orbFlight;
        var animate = IsVisible && settings.Get().EffectiveLauncher.AnimateSummon;
        var duration = TimeSpan.FromMilliseconds(MotionTokens.CollapseMs);

        for (var i = 0; i < categoryOrbs.Count; i++)
        {
            var orb = categoryOrbs[i];
            if (orb.RenderTransform is not ScaleTransform scale) continue;

            scale.Transitions = null;
            orb.Transitions = null;

            if (!animate)
            {
                // 打开动画 off: land on the resting circle, no entrance to unwind.
                orb.Opacity = 1;
                scale.ScaleX = 1;
                scale.ScaleY = 1;
                continue;
            }

            orb.Opacity = 0;
            scale.ScaleX = OrbEnterScale;
            scale.ScaleY = OrbEnterScale;

            DispatcherTimer.RunOnce(() =>
            {
                // A retract (or a newer reveal) owns the circles by now: its state must win.
                if (flight != orbFlight || !categoryOrbsShown) return;

                orb.Transitions = new Transitions
                {
                    new DoubleTransition { Property = Visual.OpacityProperty, Duration = duration, Easing = CardFadeEasing },
                };
                scale.Transitions = new Transitions
                {
                    new DoubleTransition { Property = ScaleTransform.ScaleXProperty, Duration = duration, Easing = CardMorphEasing },
                    new DoubleTransition { Property = ScaleTransform.ScaleYProperty, Duration = duration, Easing = CardMorphEasing },
                };
                orb.Opacity = 1;
                scale.ScaleX = 1;
                scale.ScaleY = 1;

                // The flight is over: drop the transitions, or the next hover would be swallowed by
                // them (the same cleanup the summon and the row stagger do).
                DispatcherTimer.RunOnce(() =>
                {
                    if (flight != orbFlight || !categoryOrbsShown) return;
                    orb.Transitions = null;
                    scale.Transitions = null;
                }, duration + TimeSpan.FromMilliseconds(MotionTokens.SettlePadMs));
            }, TimeSpan.FromMilliseconds(i * MotionTokens.OrbStaggerStepMs));
        }
    }

    /// <summary>
    /// Alt up: the bar takes the room back on the collapse spring and the circles leave under it.
    /// <para>
    /// There is no separate exit geometry. The card grows back over them (they are drawn behind it)
    /// while they fade on the same collapse spring, so by the time the bar is whole again the last
    /// circle is already gone — the reverse of the reveal, on the same numbers.
    /// </para>
    /// </summary>
    private void RetractCategoryOrbs()
    {
        if (!categoryOrbsShown) return;

        categoryOrbsShown = false;
        orbFlight++;

        var animate = IsVisible && settings.Get().EffectiveLauncher.AnimateSummon;
        var duration = TimeSpan.FromMilliseconds(MotionTokens.CollapseMs);

        foreach (var orb in categoryOrbs)
        {
            if (orb.RenderTransform is not ScaleTransform scale) continue;
            scale.Transitions = null;
            orb.Transitions = null;
            scale.ScaleX = 1;
            scale.ScaleY = 1;

            if (!animate)
            {
                orb.Opacity = 0;
                continue;
            }

            orb.Transitions = new Transitions
            {
                new DoubleTransition { Property = Visual.OpacityProperty, Duration = duration, Easing = CardFadeEasing },
            };
            orb.Opacity = 0;
        }

        // The room goes back through the same morph, on the collapse spring, so the bar widening and
        // the circles leaving are one gesture. The cluster stays in the tree for the flight (the
        // growing card hides it) and is switched off when the geometry lands — LandOrbFlight.
        ApplyCardGeometry(settings.Get().EffectiveLauncher, collapse: true);
    }

    /// <summary>
    /// The geometry has landed: if the circles were leaving, they are gone now. Their room is no
    /// longer part of the window either, so nothing of the gesture survives into the next summon.
    /// </summary>
    private void LandOrbFlight()
    {
        categoryOrbsRetracting = false;
        if (categoryOrbsShown) return;

        CategoryOrbCluster.IsVisible = false;
        foreach (var orb in categoryOrbs)
        {
            // Drop the fade first: an opacity transition left attached would animate this reset back
            // to 1 and be inherited by whatever the next reveal writes.
            orb.Transitions = null;
            orb.Opacity = 1;
        }
    }

    /// <summary>Hover lift: a short critically damped scale on the same transform the reveal uses.</summary>
    private static void AnimateOrbScale(Button orb, double scale)
    {
        if (orb.RenderTransform is not ScaleTransform transform) return;
        var duration = TimeSpan.FromMilliseconds(MotionTokens.FadeMs);
        transform.Transitions = new Transitions
        {
            new DoubleTransition { Property = ScaleTransform.ScaleXProperty, Duration = duration, Easing = CardFadeEasing },
            new DoubleTransition { Property = ScaleTransform.ScaleYProperty, Duration = duration, Easing = CardFadeEasing },
        };
        transform.ScaleX = scale;
        transform.ScaleY = scale;
    }

    /// <summary>Paint the locked category's circle as the selected one (the chips' 当前 state).</summary>
    private void UpdateCategoryOrbSelection()
    {
        var active = viewModel.ActiveKind;
        for (var i = 0; i < categoryOrbs.Count && i < orbDefs.Length; i++)
        {
            categoryOrbs[i].Classes.Set("selected", orbDefs[i].Kind == active);
        }
    }

    /// <summary>Drop the cluster's state with no flight (a dismiss, a fresh summon).</summary>
    private void ResetCategoryOrbs()
    {
        categoryOrbsShown = false;
        categoryOrbsRetracting = false;
        orbFlight++;
        orbRoom = 0;
        CategoryOrbCluster.IsVisible = false;
        Card.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center;

        foreach (var orb in categoryOrbs)
        {
            if (orb.RenderTransform is not ScaleTransform scale) continue;
            scale.Transitions = null;
            orb.Transitions = null;
            scale.ScaleX = 1;
            scale.ScaleY = 1;
            orb.Opacity = 1;
        }

        UpdateCategoryOrbSelection();
    }

    /// <summary>
    /// Alt+1..4 or a click on a circle: enter that category's browse. The circles retract (the user
    /// is inside the category now), the query is cleared, and the list shows everything the
    /// category can list — see <see cref="SpotlightViewModel.BeginBrowse"/>.
    /// </summary>
    private void ActivateCategoryOrb(int index)
    {
        if (index < 0 || index >= orbDefs.Length || index >= categoryOrbs.Count) return;

        // Retract first: the browse's own geometry (list + preview column) then becomes the single
        // destination, instead of the bar giving its room back and taking it away again.
        RetractCategoryOrbs();

        QueryBox.Text = string.Empty;
        UpdateClearButton();
        // OpenCategory, not BeginBrowse: 图片 / 文件夹 / 网页 have no query-free list to browse, so a
        // circle pointed at one of them locks the filter instead of doing nothing at all.
        viewModel.OpenCategory(orbDefs[index].Kind);
        selectedIndex = 0;
        UpdateMode();
        QueryBox.Focus();
    }

    /// <summary>Alt+1..4 → the circle's index; -1 for every other key (numpad included, for laptops).</summary>
    private static int OrbIndexForKey(Key key) => key switch
    {
        Key.D1 or Key.NumPad1 => 0,
        Key.D2 or Key.NumPad2 => 1,
        Key.D3 or Key.NumPad3 => 2,
        Key.D4 or Key.NumPad4 => 3,
        _ => -1,
    };

    // ---- app-grid categories: the capsule bar under the search field ----------------------
    //
    // macOS Launchpad's clusters, expressed as a filter: 全部, then the user's own categories, then
    // a trailing ＋ capsule. The bar owns no dialogs — opening a modal from inside the overlay
    // deactivates it, and the deactivation probe would either dismiss the launcher or yank the
    // keyboard back out of the dialog. Naming therefore happens inline (the chip turns into a
    // TextBox) and every other action is a right-click menu.

    private void BuildAppCategoryChips()
    {
        AppCategoryBar.Children.Clear();
        appCategoryChips.Clear();

        var categories = viewModel.AppCategories;
        for (var i = 0; i < categories.Count; i++)
        {
            var index = i;
            var chip = new Button
            {
                Classes = { "category-chip" },
                Content = new TextBlock { Text = categories[i].Name },
            };
            chip.Click += (_, _) => viewModel.SetAppCategory(index);
            // 全部 is synthetic: it cannot be renamed or deleted, and its menu would only offer
            // actions that must fail.
            if (index > 0) chip.ContextMenu = BuildAppCategoryMenu(categories[index]);
            AppCategoryBar.Children.Add(chip);
            appCategoryChips.Add(chip);
        }

        var add = new Button
        {
            Classes = { "category-chip", "add-category" },
            Content = new TextBlock { Text = "+" },
        };
        ToolTip.SetTip(add, Locale.Spotlight_AppCategory_New);
        add.Click += (_, _) => CreateAppCategory();
        AppCategoryBar.Children.Add(add);

        RefreshAppCategoryChips();
    }

    private void RefreshAppCategoryChips()
    {
        for (var i = 0; i < appCategoryChips.Count; i++)
        {
            appCategoryChips[i].Classes.Set("selected", i == viewModel.ActiveAppCategory);
        }
    }

    /// <summary>Right-click menu of a category capsule: rename / delete.</summary>
    private ContextMenu BuildAppCategoryMenu(LauncherAppCategory category)
    {
        var menu = new ContextMenu();

        var rename = new MenuItem { Header = Locale.Spotlight_AppCategory_Rename };
        rename.Click += (_, _) => BeginRenameAppCategory(IndexOfAppCategory(category.Id));
        menu.Items.Add(rename);

        var delete = new MenuItem { Header = Locale.Spotlight_AppCategory_Delete };
        delete.Click += (_, _) => viewModel.DeleteAppCategory(category.Id);
        menu.Items.Add(delete);

        return menu;
    }

    private int IndexOfAppCategory(string id) =>
        viewModel.AppCategories.ToList().FindIndex(category => category.Id == id);

    /// <summary>Create a category and put its chip straight into rename mode (its name is a placeholder).</summary>
    private void CreateAppCategory()
    {
        var created = viewModel.CreateAppCategory(null);
        BeginRenameAppCategory(IndexOfAppCategory(created.Id));
    }

    /// <summary>
    /// Edit a category's name in place: the chip is swapped for a TextBox for the duration, so the
    /// overlay never has to open a window. Enter commits, Esc cancels, losing focus commits (the
    /// same contract an inline rename has everywhere else).
    /// </summary>
    private void BeginRenameAppCategory(int index)
    {
        if (index <= 0 || index >= viewModel.AppCategories.Count || index >= appCategoryChips.Count) return;

        var category = viewModel.AppCategories[index];
        var chip = appCategoryChips[index];
        var position = AppCategoryBar.Children.IndexOf(chip);
        if (position < 0) return;

        var box = new TextBox
        {
            Text = category.Name,
            MinWidth = 96,
            MaxLength = SpotlightAppCategoryStore.MaxNameLength,
            PlaceholderText = Locale.Spotlight_AppCategory_RenameHint,
            Classes = { "category-rename" },
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
        };

        var done = false;
        void Finish(bool commit)
        {
            // Guards the Enter → rebuild → LostFocus cascade: only the first call acts.
            if (done) return;
            done = true;

            if (commit) viewModel.RenameAppCategory(category.Id, box.Text);
            BuildAppCategoryChips();
            QueryBox.Focus();
        }

        box.KeyDown += (_, e) =>
        {
            switch (e.Key)
            {
                case Key.Enter:
                    e.Handled = true;
                    Finish(true);
                    break;
                case Key.Escape:
                    e.Handled = true;
                    Finish(false);
                    break;
            }
        };
        box.LostFocus += (_, _) => Finish(true);

        AppCategoryBar.Children[position] = box;
        Dispatcher.UIThread.Post(() =>
        {
            box.Focus();
            box.SelectAll();
        });
    }

    /// <summary>
    /// One click on a tile opens it. The search results keep their double-click (a click there is
    /// how you preview a row); a grid tile has no second job, so a single click is the whole
    /// gesture — Launchpad's semantics.
    /// </summary>
    private void OnGridTileTapped(object? sender, TappedEventArgs e)
    {
        // Empty space between tiles must not launch whatever happens to be selected.
        if (TileUnder(e.Source as Control) is not { } item) return;
        _ = ActivateItemAsync(item);
    }

    /// <summary>Right-click on a tile: file it into a category (or create one on the spot).</summary>
    private void OnGridContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (TileUnder(e.Source as Control) is not { Entry: { } entry } item) return;

        var current = viewModel.CategoryOfEntry(entry.Key);
        var menu = new ContextMenu();

        menu.Items.Add(new MenuItem
        {
            Header = Locale.Spotlight_AppCategory_MoveTo,
            IsEnabled = false,
        });

        var none = new MenuItem
        {
            Header = Locale.Spotlight_AppCategory_None,
            ToggleType = MenuItemToggleType.Radio,
            IsChecked = current == null,
        };
        none.Click += (_, _) => viewModel.MoveToAppCategory(entry.Key, null);
        menu.Items.Add(none);

        foreach (var category in viewModel.AppCategories.Where(category => category.Id.Length > 0))
        {
            var id = category.Id;
            var option = new MenuItem
            {
                Header = category.Name,
                ToggleType = MenuItemToggleType.Radio,
                IsChecked = current?.Id == id,
            };
            option.Click += (_, _) => viewModel.MoveToAppCategory(entry.Key, id);
            menu.Items.Add(option);
        }

        menu.Items.Add(new Separator());

        var create = new MenuItem { Header = Locale.Spotlight_AppCategory_New };
        create.Click += (_, _) =>
        {
            var created = viewModel.CreateAppCategory(null);
            viewModel.MoveToAppCategory(entry.Key, created.Id);
            // A fresh category is called "分类 N": let the user name it without a second trip.
            BeginRenameAppCategory(IndexOfAppCategory(created.Id));
        };
        menu.Items.Add(create);

        menu.Open(GridList);
        e.Handled = true;
    }

    /// <summary>
    /// The tile a pointer event came from: walks up from the hit control to its
    /// <see cref="ListBoxItem"/>, and returns null once it reaches the list itself (a click on the
    /// empty area between tiles).
    /// </summary>
    private static SpotlightItem? TileUnder(Control? source)
    {
        for (var visual = source as Visual; visual != null; visual = visual.GetVisualParent())
        {
            if (visual is ListBoxItem { DataContext: SpotlightItem item }) return item;
            if (visual is ListBox) return null;
        }

        return null;
    }

    /// <summary>
    /// Checks-only seam: the tile a click at <paramref name="source"/> resolves to. The single-click
    /// gesture must launch a tile and must NOT launch the selected app when the click landed on the
    /// empty area of the grid.
    /// </summary>
    public static SpotlightItem? TileUnderForChecks(Control? source) => TileUnder(source);

    // ---- window messages / settings ------------------------------------------------

    private IntPtr OnWindowMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (!transitionsDisabled && hwnd != IntPtr.Zero)
        {
            transitionsDisabled = true;
            InteropService.DisableWindowTransitions(hwnd);
        }

        if (message != WmActivate) return IntPtr.Zero;

        var state = wParam.ToInt64() & 0xFFFF;
        if (state == WaActive)
        {
            // The overlay really owns the keyboard now; from here on losing it means "clicked away".
            activatedSinceSummon = true;
            return IntPtr.Zero;
        }

        if (state != WaInactive || !IsReallyVisible()) return IntPtr.Zero;

        // Every deactivation inside the grace window is the aftermath of the summon itself, not a
        // dismissal: a show refused the foreground is told WA_INACTIVE immediately, and releasing
        // the summon's Alt can bounce focus back to the shell (the Alt+Space system-menu dance).
        // A real click elsewhere cannot land this fast, so both cases just wait the window out.
        if (Environment.TickCount64 - summonedAt < SummonFocusGraceMs)
        {
            GlassDiagnostics.Event(
                "[spotlight] ignored a deactivation inside the summon grace window");
            return IntPtr.Zero;
        }

        // Past the grace window but never activated: the window is on screen yet cannot take
        // input, so leaving it up would be a dead panel — close it and say why.
        if (!activatedSinceSummon)
        {
            GlassDiagnostics.Event(
                "[spotlight] no foreground could be taken (foreground lock) — closing instead of " +
                "leaving an unusable strip");
            Dismiss("no-foreground");
            return IntPtr.Zero;
        }

        // WA_INACTIVE alone is not proof that the user left: on this desktop the launcher was
        // killed again and again by deactivations it could not explain (a widget window shown
        // while the overlay was open, the shell answering the Alt release, a display rebuild
        // re-showing furniture). Decide by *who* took the keyboard over — but one hop later:
        // while this message is being dispatched the OS has not published the new foreground yet
        // (measured: GetForegroundWindow still names this window), so asking now answers with the
        // old owner. The click evidence, in contrast, only exists right now.
        ScheduleDeactivationProbe(clickInProgress: IsMouseButtonDown());
        return IntPtr.Zero;
    }

    /// <summary>
    /// Watch the foreground for a short while after a deactivation and decide once the evidence is
    /// in. A newer deactivation supersedes a pending watch, and a watch never acts on a closed
    /// overlay.
    /// <para>
    /// This is a <b>watch</b>, not a single read, because the window that takes the keyboard is not
    /// necessarily the window the user went to. A capture is created asynchronously: Win+Shift+S
    /// deactivates the overlay first and the 剪裁层 appears a few hundred milliseconds later, so a
    /// single read at 90 ms still saw whatever was in front before and closed the panel — the
    /// reported 截图时面板消失. Re-reading until <see cref="DeactivationWatchMs"/> is what lets the
    /// capture surface show up and claim the deactivation it caused.
    /// </para>
    /// </summary>
    private void ScheduleDeactivationProbe(bool clickInProgress)
    {
        var token = ++deactivationProbe;
        var elapsed = DeactivationProbeMs;

        void Step()
        {
            if (token != deactivationProbe) return;
            if (!IsReallyVisible()) return;

            if (ResolveDeactivation(clickInProgress, lastChance: elapsed >= DeactivationWatchMs)) return;

            elapsed += DeactivationProbeStepMs;
            DispatcherTimer.RunOnce(
                Step, TimeSpan.FromMilliseconds(DeactivationProbeStepMs), DispatcherPriority.Background);
        }

        DispatcherTimer.RunOnce(
            Step, TimeSpan.FromMilliseconds(DeactivationProbeMs), DispatcherPriority.Background);
    }

    /// <summary>
    /// Decide what one deactivation meant, from whoever holds the keyboard now.
    /// </summary>
    /// <param name="clickInProgress">Whether a mouse button was held when the deactivation arrived.</param>
    /// <param name="lastChance">Whether the watch is out of time and must commit to a decision.</param>
    /// <returns><c>true</c> once the decision is made and the watch can stop.</returns>
    private bool ResolveDeactivation(bool clickInProgress, bool lastChance)
    {
        var handle = TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
        var foreground = GetForegroundWindow();

        // A capture surface taking the keyboard is never "the user went somewhere else" — the
        // overlay is very often exactly what the user is trying to capture (截图时面板不要消失).
        // Checked FIRST because a capture can also be started by clicking a toolbar button
        // (clickInProgress). Stay open and do NOT reclaim the foreground: the tool needs the
        // input for its region selection, and a tug-of-war would break the capture.
        if (IsCaptureOverlay(foreground))
        {
            GlassDiagnostics.Event("[spotlight] kept open across a deactivation caused by a capture surface");
            ArmCaptureReturnWatch();
            return true;
        }

        // A held mouse button at the moment of deactivation is a click: on another window, on
        // the taskbar, or on one of our own widget cards. Whatever the foreground says by now,
        // the user clicked away — close, exactly like Spotlight. No waiting: a click is already
        // unambiguous, and delaying it would make every dismissal feel sluggish.
        if (clickInProgress)
        {
            Dismiss("deactivated (click)");
            return true;
        }

        if (foreground == IntPtr.Zero || foreground == handle)
        {
            // No new owner (a window was destroyed, a display rebuild is in flight) or we hold it
            // again: a transient state, not navigation.
            GlassDiagnostics.Event("[spotlight] ignored a deactivation that named no other window");
            return true;
        }

        // Our own windows activating themselves (a widget shown after a display change) is
        // programmatic, not the user leaving — take the keyboard back and stay open.
        if (BelongsToThisProcess(foreground))
        {
            GlassDiagnostics.Event("[spotlight] kept open across a deactivation caused by our own window");
            ReclaimForeground();
            return true;
        }

        // The shell is what the Alt release bounces to, and landing on the bare desktop is not
        // navigation either. Get the keyboard back instead of vanishing.
        if (IsShellWindow(foreground))
        {
            GlassDiagnostics.Event("[spotlight] kept open across a deactivation caused by the shell");
            ReclaimForeground();
            return true;
        }

        // An ordinary window owns the keyboard — most likely the user switching apps. Wait the
        // rest of the watch out before committing: a capture surface is created asynchronously,
        // so the app that was in front a moment ago is exactly what this branch sees while one is
        // starting. The wait costs a no-click dismissal at most DeactivationWatchMs.
        if (!lastChance) return false;

        GlassDiagnostics.Event(
            $"[spotlight] deactivation to another app 0x{foreground:X} ({DescribeWindow(foreground)})");
        Dismiss("deactivated");
        return true;
    }

    /// <summary>
    /// Whether the window that took the keyboard is a <b>capture surface</b> — Windows' own capture
    /// stack (Win+Shift+S 剪裁层, 截图和草图, Win11 截图工具) or a third-party capture tool.
    /// <para>
    /// Two tests, because neither is complete on its own. The <b>process name</b> is exact and
    /// cheap, but it only covers the tools someone thought to list, and it misses the capture modes
    /// built into other programs. The <b>window shape</b> — a borderless, composition-painted
    /// window covering its monitor — is what every one of those overlays has in common and what no
    /// window the user "went to" has. That is also why the name list can stay closed: a chat client
    /// that merely <i>offers</i> a 截图 hotkey still closes the overlay when the user switches to its
    /// main window, while its capture mode is recognised by shape.
    /// </para>
    /// </summary>
    private static bool IsCaptureOverlay(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return false;
        return IsCaptureProcess(hwnd) || IsBorderlessMonitorCover(hwnd);
    }

    /// <summary>
    /// Capture tools by process name. Matched case-insensitively: the exe name is the vendor's
    /// spelling, not a contract — Windows' own capture ships as <c>SnippingTool</c> on Win11 and as
    /// <c>ScreenSketch</c> / <c>ScreenClippingHost</c> on other builds.
    /// </summary>
    private static bool IsCaptureProcess(IntPtr hwnd)
    {
        try
        {
            GetWindowThreadProcessId(hwnd, out var processId);
            if (processId == 0) return false;

            using var process = System.Diagnostics.Process.GetProcessById((int)processId);
            var name = process.ProcessName;
            foreach (var candidate in CaptureProcessNames)
            {
                if (string.Equals(candidate, name, StringComparison.OrdinalIgnoreCase)) return true;
            }
        }
        catch
        {
            // A process that already exited (some capture layers are transient) must not break
            // the deactivation decision.
        }

        return false;
    }

    /// <summary>
    /// The shape fallback: a visible, caption-less top-level window, painted through composition,
    /// covering (nearly) the monitor it sits on. Every capture overlay looks like this; a normal
    /// application window does not, because it keeps <c>WS_CAPTION</c> even when maximized and
    /// paints through the normal redirection bitmap even when full-screen.
    /// </summary>
    private static bool IsBorderlessMonitorCover(IntPtr hwnd)
    {
        // Never our own furniture (a widget, the canvas) or the desktop itself — both are
        // borderless and can cover a monitor.
        if (BelongsToThisProcess(hwnd) || IsShellWindow(hwnd)) return false;
        if (!IsWindowVisible(hwnd)) return false;

        var style = unchecked((uint)GetWindowLong(hwnd, GwlStyle));
        if ((style & WsCaption) != 0) return false;   // an ordinary window, maximized or not
        if ((style & WsChild) != 0) return false;     // a control, not a top-level surface

        // Composition-painted: layered (per-pixel alpha) or redirection-bitmap-less (DWM only).
        // A full-screen video or a F11 browser is neither, which is what keeps them from being
        // mistaken for a capture surface.
        var exStyle = unchecked((uint)GetWindowLong(hwnd, GwlExStyle));
        if ((exStyle & (WsExLayered | WsExNoRedirectionBitmap)) == 0) return false;

        if (!GetWindowRect(hwnd, out var bounds)) return false;
        var width = bounds.Right - bounds.Left;
        var height = bounds.Bottom - bounds.Top;
        if (width <= 0 || height <= 0) return false;

        var monitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
        if (monitor == IntPtr.Zero) return false;

        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(monitor, ref info)) return false;

        var monitorWidth = info.Monitor.Right - info.Monitor.Left;
        var monitorHeight = info.Monitor.Bottom - info.Monitor.Top;
        if (monitorWidth <= 0 || monitorHeight <= 0) return false;

        // 90%: an overlay covers the monitor exactly, and the slack absorbs a DPI-virtualized
        // GetWindowRect on a scaled display.
        return width >= monitorWidth * 0.9 && height >= monitorHeight * 0.9;
    }

    /// <summary>
    /// Wait for a capture to hand the keyboard back.
    /// <para>
    /// The overlay stayed open on purpose, but it is unfocused now. Without this the user takes the
    /// shot, looks at the panel that is still on screen and finds that typing does nothing — which
    /// reads as "it closed anyway". Bounded and conditional: it reclaims only when the capture
    /// surface is gone <b>and</b> nothing else claimed the keyboard (nothing, us, or the bare
    /// desktop). A user who moved on to another app keeps that app; the overlay simply stays open
    /// behind it.
    /// </para>
    /// </summary>
    private void ArmCaptureReturnWatch()
    {
        var token = ++captureWatch;
        var waited = 0;

        void Step()
        {
            if (token != captureWatch) return;
            if (!IsReallyVisible()) return;

            var foreground = GetForegroundWindow();
            if (IsCaptureOverlay(foreground))
            {
                waited += CaptureReturnPollMs;
                if (waited < CaptureReturnWatchMs)
                {
                    DispatcherTimer.RunOnce(
                        Step, TimeSpan.FromMilliseconds(CaptureReturnPollMs), DispatcherPriority.Background);
                }

                return;
            }

            var handle = TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
            if (foreground == handle) return;   // the keyboard came back on its own

            if (foreground == IntPtr.Zero || IsShellWindow(foreground))
            {
                GlassDiagnostics.Event("[spotlight] capture finished — taking the keyboard back");
                ReclaimForeground();
            }
        }

        DispatcherTimer.RunOnce(
            Step, TimeSpan.FromMilliseconds(CaptureReturnPollMs), DispatcherPriority.Background);
    }

    /// <summary>Process names that are a capture surface on sight (see <see cref="IsCaptureOverlay"/>).</summary>
    private static readonly string[] CaptureProcessNames =
    {
        // Windows' own capture stack.
        "ScreenClipping", "ScreenClippingHost", "ScreenSketch", "SnippingTool", "SnipAndSketch",
        // Third-party capture tools.
        "Snipaste", "PixPin", "ShareX", "Greenshot", "FSCapture", "FastStoneCapture",
        "PicPick", "Lightshot", "Screenpresso",
    };

    /// <summary>For the log only: <c>process/window-class</c>, so an unexpected dismissal is traceable.</summary>
    private static string DescribeWindow(IntPtr hwnd)
    {
        try
        {
            var className = new StringBuilder(64);
            GetClassName(hwnd, className, className.Capacity);
            GetWindowThreadProcessId(hwnd, out var processId);
            var name = "?";
            try
            {
                using var process = System.Diagnostics.Process.GetProcessById((int)processId);
                name = process.ProcessName;
            }
            catch
            {
                // Exited already — the class name is still worth logging.
            }

            return $"{name}/{className}";
        }
        catch
        {
            return "?";
        }
    }

    /// <summary>
    /// Take the foreground back after a deactivation that was not the user leaving, so a stolen
    /// focus cannot leave the overlay on screen but unable to receive a keystroke.
    /// <para>
    /// Bounded twice: at most <see cref="MaxReclaimsPerSummon"/> times per summon, and never more
    /// often than once per <see cref="ReclaimIntervalMs"/>. A window that keeps fighting for the
    /// foreground must not turn into a tug-of-war on the UI thread — if the steals continue, the
    /// overlay simply stays put and the next real click closes it.
    /// </para>
    /// </summary>
    private void ReclaimForeground()
    {
        var now = Environment.TickCount64;
        if (reclaimsSinceSummon >= MaxReclaimsPerSummon) return;
        if (now - lastReclaimAt < ReclaimIntervalMs) return;

        reclaimsSinceSummon++;
        lastReclaimAt = now;
        BringToForeground();
    }

    /// <summary>Whether any mouse button is physically down right now (a click is in progress).</summary>
    private static bool IsMouseButtonDown()
    {
        const int VkLeftButton = 0x01, VkRightButton = 0x02, VkMiddleButton = 0x04;
        const int VkXButton1 = 0x05, VkXButton2 = 0x06;

        // The high bit is "currently down"; the low bit (pressed since the last call) is
        // deliberately ignored — a stale press is not a click in progress.
        return (GetAsyncKeyState(VkLeftButton) & 0x8000) != 0
            || (GetAsyncKeyState(VkRightButton) & 0x8000) != 0
            || (GetAsyncKeyState(VkMiddleButton) & 0x8000) != 0
            || (GetAsyncKeyState(VkXButton1) & 0x8000) != 0
            || (GetAsyncKeyState(VkXButton2) & 0x8000) != 0;
    }

    /// <summary>Whether the window belongs to this process (our widgets, our panels).</summary>
    private static bool BelongsToThisProcess(IntPtr hwnd)
    {
        GetWindowThreadProcessId(hwnd, out var processId);
        return processId == (uint)Environment.ProcessId;
    }

    /// <summary>
    /// Whether the window is the shell itself (taskbar, secondary taskbars, desktop). A shell
    /// activation is never "the user opened another app" in a way that should close the overlay.
    /// </summary>
    private static bool IsShellWindow(IntPtr hwnd)
    {
        var buffer = new StringBuilder(64);
        if (GetClassName(hwnd, buffer, buffer.Capacity) <= 0) return false;

        return buffer.ToString() is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "Progman" or "WorkerW";
    }

    /// <summary>
    /// Take the foreground the way the shell does, since <see cref="Window.Activate"/> alone is
    /// refused while another process owns the foreground.
    /// </summary>
    private void BringToForeground()
    {
        var handle = TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
        if (handle == IntPtr.Zero) return;

        var foreground = GetForegroundWindow();
        if (foreground == handle) return;

        var targetThread = foreground == IntPtr.Zero ? 0 : GetWindowThreadProcessId(foreground, out _);
        var ourThread = GetCurrentThreadId();
        var attached = targetThread != 0 && targetThread != ourThread
                       && AttachThreadInput(ourThread, targetThread, true);
        try
        {
            SetForegroundWindow(handle);
            BringWindowToTop(handle);
            SetActiveWindow(handle);
        }
        finally
        {
            if (attached) AttachThreadInput(ourThread, targetThread, false);
        }
    }

    /// <summary>
    /// Visibility as the operating system sees it. Avalonia's <see cref="Visual.IsVisible"/> is its
    /// own bookkeeping; a show refused by the platform leaves it <c>true</c> over a hidden HWND.
    /// </summary>
    private bool IsReallyVisible()
    {
        var handle = TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
        return handle != IntPtr.Zero ? IsWindowVisible(handle) : IsVisible;
    }

    private void OnSettingsChanged(object? sender, AppSettings? oldData, AppSettings newData)
    {
        ApplyLayout();
        ApplyAppearance();
        // The category bindings are local keystrokes, so a settings save is the only moment they
        // can change — rebuild before the next key press, not lazily inside the handler.
        RebuildCategoryGestures();
        // 设置 › 分类圆钮: which four categories the circles open. Same reasoning as the gestures
        // above — the Alt+1..4 contract must be right before the next reveal, not after it.
        RefreshCategoryOrbs();

        if (IsVisible)
        {
            UpdateMode();
            if (screenSampling)
            {
                ScreenSnapshotProvider.Capture();
                GlassSurface.RequestSampledFrame();
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT point);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool BringWindowToTop(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern IntPtr SetActiveWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool AttachThreadInput(uint attach, uint attachTo, bool doAttach);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hwnd, StringBuilder buffer, int maxCount);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int virtualKey);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hwnd, int index);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd, out NativeRect rect);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [DllImport("user32.dll")]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    // Window-style bits the capture-surface test reads (IsBorderlessMonitorCover).
    private const int GwlStyle = -16;
    private const int GwlExStyle = -20;
    private const uint WsCaption = 0x00C00000;
    private const uint WsChild = 0x40000000;
    private const uint WsExLayered = 0x00080000;
    private const uint WsExNoRedirectionBitmap = 0x00200000;
    private const uint MonitorDefaultToNearest = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public NativeRect Monitor;
        public NativeRect Work;
        public uint Flags;
    }
}
