using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace DeskCanvas.Contracts;

/// <summary>
/// Implemented by widget views that expose interactive actions from the GlassDesign
/// settings panel (refresh device list, clear clipboard history, locate now, etc.).
/// The host forwards <c>widgets.action</c> IPC calls to the live widget view.
/// </summary>
public interface IWidgetActionHandler
{
    /// <summary>
    /// Executes a widget action on the UI thread.
    /// Returns an optional JSON string payload consumed by the settings UI.
    /// </summary>
    Task<string?> ExecuteWidgetActionAsync(string action, JsonObject? args);
}
