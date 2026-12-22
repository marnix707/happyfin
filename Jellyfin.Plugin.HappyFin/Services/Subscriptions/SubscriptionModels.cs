using System.Text.Json.Serialization;

namespace Jellyfin.Plugin.HappyFin.Services.Subscriptions;

/// <summary>The rights of an account that a subscription can take away (and give back).</summary>
public sealed record AccountAccess(
    bool IsDisabled,
    bool Playback,
    bool Downloading,
    bool AllFolders,
    Guid[] Folders,
    bool AllChannels,
    Guid[] Channels,
    bool LiveTv);

/// <summary>An account as this feature sees it.</summary>
/// <param name="Id">User id.</param>
/// <param name="Name">User name.</param>
/// <param name="IsAdmin">Administrators are never blocked.</param>
/// <param name="Access">Current rights.</param>
/// <param name="BitrateLimit">Jellyfin's own per-user streaming limit for outside connections, bits per second, 0 = none.</param>
public sealed record SubscriberAccount(Guid Id, string Name, bool IsAdmin, AccountAccess Access, int BitrateLimit);

/// <summary>What we remember per account with an end date.</summary>
public sealed class SubscriptionRecord
{
    /// <summary>Access ends at this moment; null = no end (only kept while rights still have to be given back).</summary>
    public DateTimeOffset? ExpiresAt { get; set; }

    /// <summary>How the account is blocked right now: "access", "disable" or null (not blocked by us).</summary>
    public string? Blocked { get; set; }

    /// <summary>The rights as they were before we blocked the account.</summary>
    public AccountAccess? Saved { get; set; }
}

/// <summary>One account on the settings page (JSON names fixed lowercase on purpose).</summary>
public sealed record SubscriptionRow(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("user")] string User,
    [property: JsonPropertyName("admin")] bool Admin,
    [property: JsonPropertyName("state")] string State,
    [property: JsonPropertyName("expiresAt")] string? ExpiresAt,
    [property: JsonPropertyName("daysLeft")] int? DaysLeft,
    [property: JsonPropertyName("mbps")] double Mbps,
    [property: JsonPropertyName("disabled")] bool Disabled);

/// <summary>JSON answer of the subscriptions endpoint.</summary>
public sealed record SubscriptionsDto(
    [property: JsonPropertyName("enabled")] bool Enabled,
    [property: JsonPropertyName("action")] string Action,
    [property: JsonPropertyName("warnDays")] int WarnDays,
    [property: JsonPropertyName("rows")] IReadOnlyList<SubscriptionRow> Rows);

/// <summary>Change of an end date: exactly one of the three.</summary>
public sealed record SubscriptionRequest
{
    /// <summary>Add a period: day, week, month, quarter or year (counted from the current end date, or from now).</summary>
    [JsonPropertyName("period")]
    public string? Period { get; init; }

    /// <summary>Access until this exact moment.</summary>
    [JsonPropertyName("until")]
    public DateTimeOffset? Until { get; init; }

    /// <summary>Remove the end date (access without limit).</summary>
    [JsonPropertyName("clear")]
    public bool Clear { get; init; }
}

/// <summary>New streaming limit in megabit per second (0 = no limit).</summary>
public sealed record BitrateRequest
{
    /// <summary>Mbit/s.</summary>
    [JsonPropertyName("mbps")]
    public double Mbps { get; init; }
}
