using MediaBrowser.Controller;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.HappyFin.Services.Welcome;

/// <summary>
/// Makes sure the web client loads the welcome script: while the feature is enabled our marked script
/// tag is in <c>index.html</c>; when it is disabled the tag is removed again.
///
/// WHY editing a file: Jellyfin has no official way for a plugin to add JavaScript to the web client.
/// The edit is small, marked, reversible and redone at every start (a Jellyfin update that restores the
/// original file does not break anything). If the web folder is read-only (some Docker setups) this logs
/// a clear warning and does nothing else; the rest of the plugin keeps working.
/// </summary>
public sealed class WebClientInjector : IHostedService
{
    private readonly IServerApplicationPaths _paths;
    private readonly ILogger<WebClientInjector> _logger;
    private readonly object _lock = new();

    /// <summary>Created by dependency injection.</summary>
    public WebClientInjector(IServerApplicationPaths paths, ILogger<WebClientInjector> logger)
    {
        _paths = paths;
        _logger = logger;
    }

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        Apply();
        if (Plugin.Instance is { } plugin)
        {
            plugin.ConfigurationChanged += OnConfigurationChanged;
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken)
    {
        if (Plugin.Instance is { } plugin)
        {
            plugin.ConfigurationChanged -= OnConfigurationChanged;
        }

        return Task.CompletedTask;
    }

    private void OnConfigurationChanged(object? sender, MediaBrowser.Model.Plugins.BasePluginConfiguration e) => Apply();

    private void Apply()
    {
        lock (_lock)
        {
            try
            {
                // The script is needed for the welcome screen, the stream limit "we are full" screen, server announcements and subscription messages.
                var enabled = Plugin.Instance is { } plugin
                    && (WelcomeModes.Of(plugin.Configuration) != WelcomeMode.Off
                        || (plugin.Configuration.StreamLimitEnabled && plugin.Configuration.StreamLimitNotifyViewer)
                        || plugin.Configuration.AnnouncementsEnabled
                        || plugin.Configuration.SubscriptionsEnabled
                        || plugin.Configuration.DonateEnabled);
                var path = Path.Combine(_paths.WebPath, "index.html");
                if (!File.Exists(path))
                {
                    if (enabled)
                    {
                        _logger.LogWarning("Welcome message: web client not found at {Path}; the welcome screen cannot be shown (is the web client disabled?).", path);
                    }

                    return;
                }

                var html = File.ReadAllText(path);
                var updated = enabled ? IndexHtmlPatcher.Add(html) : IndexHtmlPatcher.Remove(html);
                if (string.Equals(html, updated, StringComparison.Ordinal))
                {
                    return;
                }

                Write(path, updated);
                _logger.LogInformation(
                    enabled ? "Welcome message: script added to the web client." : "Welcome message: script removed from the web client.");
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            {
                _logger.LogWarning(
                    ex,
                    "Welcome message: cannot edit the web client's index.html (read-only web folder?). The welcome screen will not appear until the file is writable, for example by running Jellyfin with write access to its web folder.");
            }
        }
    }

    private static void Write(string path, string content)
    {
        var temp = path + ".happyfin.tmp";
        try
        {
            File.WriteAllText(temp, content);
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            // Directory not writable but the file is: write in place (the file is small).
            if (File.Exists(temp))
            {
                File.Delete(temp);
            }

            File.WriteAllText(path, content);
        }
    }
}
