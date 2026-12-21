using System.Text.Json.Serialization;

namespace Jellyfin.Plugin.HappyFin.Services.Announcement;

/// <summary>What kind of server message the admin sends.</summary>
public enum AnnouncementKind
{
    /// <summary>The server restarts soon.</summary>
    Restart,

    /// <summary>The server goes offline soon.</summary>
    Shutdown,

    /// <summary>Maintenance is coming up.</summary>
    Maintenance,

    /// <summary>The admin's own title and text.</summary>
    Custom
}

/// <summary>What the admin types on the settings page (JSON names fixed lowercase on purpose).</summary>
public sealed record AnnouncementRequest
{
    /// <summary>restart, shutdown, maintenance or custom.</summary>
    [JsonPropertyName("kind")]
    public string Kind { get; init; } = "restart";

    /// <summary>In how many minutes it happens; null = "soon" (no time given).</summary>
    [JsonPropertyName("minutes")]
    public int? Minutes { get; init; }

    /// <summary>Why (shown to everyone).</summary>
    [JsonPropertyName("reason")]
    public string? Reason { get; init; }

    /// <summary>Own title (only for kind custom).</summary>
    [JsonPropertyName("title")]
    public string? Title { get; init; }

    /// <summary>Own text (only for kind custom).</summary>
    [JsonPropertyName("text")]
    public string? Text { get; init; }
}

/// <summary>An announcement that is active right now.</summary>
public sealed record AnnouncementInfo(
    Guid Id,
    AnnouncementKind Kind,
    string Reason,
    string Title,
    string Text,
    DateTimeOffset Created,
    DateTimeOffset? Target,
    DateTimeOffset Expires);

/// <summary>Answer to the admin after sending.</summary>
public sealed record AnnouncementSendResult(
    [property: JsonPropertyName("ok")] bool Ok,
    [property: JsonPropertyName("error")] string Error,
    [property: JsonPropertyName("webDevices")] int WebDevices,
    [property: JsonPropertyName("nativeSent")] int NativeSent);

/// <summary>What the settings page shows about the active announcement.</summary>
public sealed record AnnouncementStatus(
    [property: JsonPropertyName("active")] bool Active,
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("reason")] string Reason,
    [property: JsonPropertyName("minutesLeft")] int MinutesLeft,
    [property: JsonPropertyName("seenBy")] int SeenBy);
