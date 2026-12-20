using Jellyfin.Plugin.HappyFin.Services.StreamLimit;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Plugins;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.HappyFin;

/// <summary>
/// Meldt de achtergrond-services van de features aan bij de Jellyfin-host.
/// Elke feature = één regel hier + één map onder <c>Services/</c>.
/// </summary>
public class PluginServiceRegistrator : IPluginServiceRegistrator
{
    /// <inheritdoc />
    public void RegisterServices(IServiceCollection serviceCollection, IServerApplicationHost applicationHost)
    {
        // Feature 1: streamlimiet
        serviceCollection.AddHostedService<StreamLimitService>();

        // Volgende features komen hier (elk als eigen IHostedService), bv.:
        // serviceCollection.AddHostedService<WelcomeMessageService>();
    }
}
