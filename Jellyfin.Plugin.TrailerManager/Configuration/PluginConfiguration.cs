using MediaBrowser.Model.Plugins;

namespace Jellyfin.Plugin.TrailerManager.Configuration;

/// <summary>
/// Paths used to locate the companion downloader. Credentials remain in the
/// downloader's private config.json and are never stored in plugin configuration.
/// </summary>
public sealed class PluginConfiguration : BasePluginConfiguration
{
    /// <summary>
    /// Gets or sets the folder containing trailer_manager.py and config.json.
    /// Blank by default so a new installation must select its own package folder.
    /// </summary>
    public string PackageDirectory { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the Python interpreter used to run the downloader.
    /// Blank by default so a new installation must select its own interpreter.
    /// </summary>
    public string PythonExecutable { get; set; } = string.Empty;
}
