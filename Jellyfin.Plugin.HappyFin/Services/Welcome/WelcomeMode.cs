using Jellyfin.Plugin.HappyFin.Configuration;

namespace Jellyfin.Plugin.HappyFin.Services.Welcome;

/// <summary>When the welcome message is shown.</summary>
public enum WelcomeMode
{
    /// <summary>Never. The script is removed from the web client.</summary>
    Off,

    /// <summary>Once per user, only for accounts created after the feature was first used.</summary>
    NewUsers,

    /// <summary>Once per user, for everybody (existing users too).</summary>
    Everyone,

    /// <summary>Every time a user opens the web client or logs in; closing it is never remembered.</summary>
    Always
}

/// <summary>Reads the visibility setting, including settings saved by versions that had two checkboxes.</summary>
public static class WelcomeModes
{
    /// <summary>The values stored in <see cref="PluginConfiguration.WelcomeVisibility"/>.</summary>
    public static string ToValue(WelcomeMode mode) => mode switch
    {
        WelcomeMode.NewUsers => "new",
        WelcomeMode.Everyone => "everyone",
        WelcomeMode.Always => "always",
        _ => "off"
    };

    /// <summary>
    /// The mode that applies. An empty setting means "saved by an older version": derive it from the old
    /// checkboxes. An unknown value counts as Off (a typo can never make the message appear for everyone).
    /// </summary>
    public static WelcomeMode Of(PluginConfiguration config)
    {
        return config.WelcomeVisibility?.Trim().ToLowerInvariant() switch
        {
            "off" => WelcomeMode.Off,
            "new" => WelcomeMode.NewUsers,
            "everyone" => WelcomeMode.Everyone,
            "always" => WelcomeMode.Always,
            null or "" => config.WelcomeEnabled
                ? (config.WelcomeOnlyNewUsers ? WelcomeMode.NewUsers : WelcomeMode.Everyone)
                : WelcomeMode.Off,
            _ => WelcomeMode.Off
        };
    }
}
