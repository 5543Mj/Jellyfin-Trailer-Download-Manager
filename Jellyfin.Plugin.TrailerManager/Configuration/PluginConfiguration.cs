using MediaBrowser.Model.Plugins;

namespace Jellyfin.Plugin.TrailerManager.Configuration;

/// <summary>
/// Optional path overrides for the companion downloader. Blank values allow
/// the service to detect common package and Python locations automatically.
/// Credentials remain in the downloader's private config.json.
/// </summary>
public sealed class PluginConfiguration : BasePluginConfiguration
{
    /// <summary>
    /// Gets or sets an optional folder containing trailer_manager.py and config.json.
    /// Blank enables automatic detection of known package locations.
    /// </summary>
    public string PackageDirectory { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets an optional Python interpreter path.
    /// Blank enables detection of the package virtual environment or system Python.
    /// </summary>
    public string PythonExecutable { get; set; } = string.Empty;
}
