using Jellyfin.Plugin.HappyFin.Services.Accounts;
using Jellyfin.Plugin.HappyFin.Services.Announcement;
using Jellyfin.Plugin.HappyFin.Services.Bandwidth;
using Jellyfin.Plugin.HappyFin.Services.Donate;
using Jellyfin.Plugin.HappyFin.Services.Statistics;
using Jellyfin.Plugin.HappyFin.Services.StreamLimit;
using Jellyfin.Plugin.HappyFin.Services.Subscriptions;
using Jellyfin.Plugin.HappyFin.Services.Welcome;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Plugins;
using Microsoft.AspNetCore.Mvc;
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
        serviceCollection.AddSingleton<StreamLimitNoticeStore>();
        serviceCollection.AddSingleton<StreamLimitService>();   // also injected into the controller (live overview)
        serviceCollection.AddHostedService(sp => sp.GetRequiredService<StreamLimitService>());

        // Feature 2: welcome message (state + API + web client script)
        serviceCollection.AddSingleton<WelcomeService>();
        serviceCollection.AddHostedService<WebClientInjector>();
        serviceCollection.AddHostedService<WelcomeNativeNotifier>();   // native apps such as Streamyfin

        // Feature 3: server announcements ("the server restarts soon")
        serviceCollection.AddSingleton<AnnouncementService>();

        // Feature 4: user count and statistics (counts in the background, saved locally)
        serviceCollection.AddSingleton<StatisticsService>();
        serviceCollection.AddHostedService(sp => sp.GetRequiredService<StatisticsService>());

        // Feature 5: accounts (sharing hints, inactive accounts); reports only
        serviceCollection.AddSingleton<AccountsService>();
        serviceCollection.AddHostedService(sp => sp.GetRequiredService<AccountsService>());
        serviceCollection.AddSingleton<PasswordWatchService>();
        serviceCollection.AddHostedService(sp => sp.GetRequiredService<PasswordWatchService>());

        // Feature 6: subscriptions (access until a date) and per-user streaming limit
        serviceCollection.AddSingleton<SubscriptionService>();
        serviceCollection.AddHostedService(sp => sp.GetRequiredService<SubscriptionService>());

        // Shared bandwidth (part of the stream limit): lowers the bitrate in Jellyfin's PlaybackInfo request
        serviceCollection.AddSingleton<BandwidthService>();
        serviceCollection.AddSingleton<BandwidthFilter>();
        serviceCollection.Configure<MvcOptions>(options => options.Filters.AddService<BandwidthFilter>());

        // Savings goal with a progress bar in the web client
        serviceCollection.AddSingleton<DonateService>();

        // Next features go here (each its own service in Services/<Name>/).
    }
}
