using System;
using System.Collections.Generic;
using System.IO;
using Jellyfin.Plugin.TrailerManager.Services;
using Jellyfin.Plugin.TrailerManager.Configuration;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;

namespace Jellyfin.Plugin.TrailerManager;

/// <summary>Jellyfin Trailer Download Manager plugin.</summary>
public sealed class Plugin : BasePlugin<PluginConfiguration>, IHasWebPages
{
    public static readonly Guid PluginId = Guid.Parse("a74d6279-7e2f-48d5-8ca8-4d7a8dd4c7a1");

    public Plugin(IApplicationPaths applicationPaths, IXmlSerializer xmlSerializer)
        : base(applicationPaths, xmlSerializer)
    {
        Instance = this;
    }

    public static Plugin? Instance { get; private set; }
    public override string Name => "Trailer Manager";
    public override Guid Id => PluginId;

    /// <summary>Removes private downloader data and plugin settings on actual uninstall.</summary>
    public override void OnUninstalling()
    {
        TrailerManagerService.Current?.StopForUninstall();

        var managedDataDirectory = Path.Combine(ApplicationPaths.DataPath, "trailer-manager");
        if (Directory.Exists(managedDataDirectory))
        {
            Directory.Delete(managedDataDirectory, recursive: true);
        }

        if (File.Exists(ConfigurationFilePath))
        {
            File.Delete(ConfigurationFilePath);
        }

        Instance = null;
        base.OnUninstalling();
    }

    public IEnumerable<PluginPageInfo> GetPages()
    {
        return
        [
            new PluginPageInfo
            {
                Name = Name,
                EmbeddedResourcePath = "Jellyfin.Plugin.TrailerManager.Configuration.configPage.html"
            }
        ];
    }
}
