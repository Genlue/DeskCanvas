namespace DeskCanvas.Core.Interfaces;

/// <summary>
/// Optional contract implemented by widgets that open a linked native app
/// (e.g. "notes", "reminders", "calendar", "clock", "weather", "clipboard", "schedule")
/// when clicked in locked mode. Eliminates hardcoded widget type-name switches in the host.
/// </summary>
public interface ILinkedNativeAppWidget
{
    /// <summary>
    /// Identifier of the native app to open when the widget is clicked in locked mode, or <c>null</c> if none.
    /// </summary>
    string? LinkedNativeAppId { get; }
}
