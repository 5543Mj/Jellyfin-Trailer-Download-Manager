using Jellyfin.Plugin.TrailerManager.Services;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Plugins;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.TrailerManager;

/// <summary>Registers services used by the plugin.</summary>
public sealed class ServiceRegistrator : IPluginServiceRegistrator
{
    public void RegisterServices(IServiceCollection serviceCollection, IServerApplicationHost applicationHost)
    {
        serviceCollection.AddSingleton<TrailerManagerService>(services =>
            new TrailerManagerService(
                services.GetRequiredService<IApplicationPaths>(),
                applicationHost));
    }
}
