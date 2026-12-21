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

/// <summary>True while a result row is NOT broken: gates the icon slot against the 断链 overlay.</summary>
public sealed class SpotlightNotBrokenConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is false;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

/// <summary>Broken shortcuts dim their whole row to 60% instead of disappearing.</summary>
public sealed class SpotlightBrokenOpacityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is true ? 0.6 : 1.0;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

/// <summary>Non-empty string gate: the row badge and the preview's ContentText.</summary>
public sealed class SpotlightHasTextConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is string text && text.Length > 0;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

/// <summary>
/// <see cref="SpotlightGlyphKind"/> → the <b>filled</b> mark (SVG artwork). Bound to the fill Path
/// that only shows for app/file searches; the stroked twin below covers the rest.
/// </summary>
public sealed class SpotlightGlyphFillConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is SpotlightGlyphKind kind ? SpotlightGlyphs.Fill(kind) : SpotlightGlyphs.Fill(SpotlightGlyphKind.Search);

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

/// <summary><see cref="SpotlightGlyphKind"/> → the <b>stroked</b> mark (magnifier / calculator).</summary>
public sealed class SpotlightGlyphStrokeConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is SpotlightGlyphKind kind ? SpotlightGlyphs.Stroke(kind) : SpotlightGlyphs.Stroke(SpotlightGlyphKind.Search);

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

/// <summary>
/// How the overlay was summoned — the two hotkeys' contract.
/// <para>
/// <see cref="AppList"/> is the Launchpad-style surface (grid of apps, recents, quick actions).
/// <see cref="Search"/> is a bare search bar: the same card, but it opens one row tall with the
/// field focused and no grid, because the user pressed the gesture that says "I want to type".
/// </para>
/// </summary>
public enum SpotlightSummonMode
{
    /// <summary>应用列表式: the app grid first.</summary>
    AppList,

    /// <summary>搜索栏式: the field only, results grow into the card as they arrive.</summary>
    Search,
}
