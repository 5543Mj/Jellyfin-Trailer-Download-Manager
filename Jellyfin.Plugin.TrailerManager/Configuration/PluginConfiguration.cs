using MediaBrowser.Model.Plugins;

namespace Jellyfin.Plugin.TrailerManager.Configuration;

/// <summary>Plugin paths. Downloader credentials remain in its private config.json.</summary>
public sealed class PluginConfiguration : BasePluginConfiguration
{
    public string PackageDirectory { get; set; } = "/mnt/media/Trailers/trailer_manager_package";
    public string PythonExecutable { get; set; } = "/opt/trailer-manager/venv/bin/python";
}
