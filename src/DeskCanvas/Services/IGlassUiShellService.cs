using System;

namespace DeskCanvas.Services;

/// <summary>
/// Unified entry point for all non-widget host UI (App Settings, Widget Settings,
/// Widget Context Menu, Tray Context Menu), backed by the GlassDesign Tauri 2 shell
/// over Named Pipe IPC.
/// </summary>
public interface IGlassUiShellService : IDisposable
{
    /// <summary>Starts the Named Pipe IPC server so the GlassDesign shell can connect.</summary>
    void Start();

    /// <summary>Opens or focuses the GlassDesign App Settings window.</summary>
    void OpenAppSettings(string? initialPage = null);

    /// <summary>Opens the GlassDesign Widget Settings editor for a specific widget instance.</summary>
    bool TryOpenWidgetSettings(string instanceId);

    /// <summary>Opens the floating GlassDesign Context Menu for a desktop widget.</summary>
    bool TryOpenWidgetContextMenu(string instanceId, double screenX, double screenY);

    /// <summary>Opens the floating GlassDesign Context Menu for the system tray.</summary>
    bool TryOpenTrayContextMenu(double screenX, double screenY);

    /// <summary>Opens a lightweight macOS-style GlassDesign native app in its own standalone window.</summary>
    bool TryOpenNativeApp(string appId);

    /// <summary>Opens the v5.0 onboarding wizard in GlassDesign shell.</summary>
    void OpenOnboarding(bool migrated = false);

    /// <summary>
    /// Opens the GlassDesign secondary window for software updates, showing the given release's
    /// notes and download/install controls. Returns false when the shell executable is unavailable.
    /// </summary>
    bool OpenUpdateWindow(ReleaseInfo info);
}
