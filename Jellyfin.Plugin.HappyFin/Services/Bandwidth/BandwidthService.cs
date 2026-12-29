using System.Text.Json.Serialization;
using Jellyfin.Plugin.HappyFin.Configuration;
using Jellyfin.Plugin.HappyFin.Services.StreamLimit;
using MediaBrowser.Controller.Session;
using MediaBrowser.Model.Session;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.HappyFin.Services.Bandwidth;

/// <summary>One outside stream in the live view.</summary>
public sealed record BandwidthRow(
    [property: JsonPropertyName("user")] string User,
    [property: JsonPropertyName("mbps")] double Mbps);

/// <summary>Live view of the shared bandwidth.</summary>
public sealed record BandwidthDto(
    [property: JsonPropertyName("enabled")] bool Enabled,
    [property: JsonPropertyName("total")] double Total,
    [property: JsonPropertyName("used")] double Used,
    [property: JsonPropertyName("rows")] IReadOnlyList<BandwidthRow> Rows);

/// <summary>What a new stream may use. <see cref="Refused"/>: nothing is left and the admin chose to refuse.</summary>
public sealed record BandwidthGrant(int BitsPerSecond, bool Refused);

/// <summary>
/// Shared ("dynamic") bandwidth for viewers outside the home network: a new stream gets what the running streams leave
/// of the total. The bitrate of a stream is fixed when it starts; running streams are never changed.
/// </summary>
public sealed class BandwidthService
{
    /// <summary>How long a granted stream counts before the player has to report that it is playing.</summary>
    public static readonly TimeSpan StartTime = TimeSpan.FromSeconds(30);

    private readonly ISessionManager _sessionManager;
    private readonly ILogger<BandwidthService> _logger;
    private readonly Func<string?, bool> _isExternal;
    private readonly Func<PluginConfiguration?> _getConfig;
    private readonly Func<DateTimeOffset> _now;
    private readonly object _lock = new();
    private readonly Dictionary<(Guid User, string Device), Reservation> _reservations = [];

    /// <summary>Created by dependency injection.</summary>
    public BandwidthService(ISessionManager sessionManager, ILogger<BandwidthService> logger, StreamLimitService streamLimit)
        : this(sessionManager, logger, streamLimit.IsExternal, () => Plugin.Instance?.Configuration, () => DateTimeOffset.UtcNow)
    {
    }

    internal BandwidthService(
        ISessionManager sessionManager,
        ILogger<BandwidthService> logger,
        Func<string?, bool> isExternal,
        Func<PluginConfiguration?> getConfig,
        Func<DateTimeOffset> now)
    {
        _sessionManager = sessionManager;
        _logger = logger;
        _isExternal = isExternal;
        _getConfig = getConfig;
        _now = now;
    }

    /// <summary>
    /// Decides what a playback request may use and remembers it. Null = leave the request alone (switched off, or a
    /// viewer at home).
    /// </summary>
    public BandwidthGrant? Request(Guid userId, string deviceId, string? remoteIp, int? requested)
    {
        var config = _getConfig();
        if (config is not { BandwidthEnabled: true } || !_isExternal(remoteIp))
        {
            return null;
        }

        var total = Bits(config.BandwidthTotalMbps);
        if (total <= 0)
        {
            return null;
        }

        var max = Bits(config.BandwidthMaxPerStreamMbps);
        var min = Math.Min(Math.Max(Bits(config.BandwidthMinPerStreamMbps), 500_000), total);
        lock (_lock)
        {
            var used = Used(userId, deviceId).Sum(x => x.Bits);
            var free = total - used;
            if (free < min && string.Equals(config.BandwidthWhenFull, "refuse", StringComparison.OrdinalIgnoreCase))
            {
                _reservations.Remove((userId, deviceId));
                _logger.LogInformation("Shared bandwidth: full ({Used} of {Total} bit/s in use), new stream refused.", used, total);
                return new BandwidthGrant(0, true);
            }

            var grant = Math.Max(free, min);
            if (max > 0)
            {
                grant = Math.Min(grant, Math.Max(max, min));
            }

            if (requested is > 0)
            {
                grant = Math.Min(grant, requested.Value);   // never more than the player itself asks for
            }

            _reservations[(userId, deviceId)] = new Reservation((int)grant, _now());
            _logger.LogInformation("Shared bandwidth: {Used} of {Total} bit/s in use, new stream may use {Grant} bit/s.", used, total, grant);
            return new BandwidthGrant((int)grant, false);
        }
    }

    /// <summary>For the settings page.</summary>
    public BandwidthDto GetSnapshot()
    {
        var config = _getConfig();
        if (config is null)
        {
            return new BandwidthDto(false, 0, 0, []);
        }

        lock (_lock)
        {
            var used = Used(Guid.Empty, string.Empty);
            return new BandwidthDto(
                config.BandwidthEnabled,
                config.BandwidthTotalMbps,
                Mbps(used.Sum(x => x.Bits)),
                used.Select(x => new BandwidthRow(x.User, Mbps(x.Bits))).ToList());
        }
    }

    private static double Mbps(long bits) => Math.Round(bits / 1_000_000d, 1);

    private static long Bits(double mbps) => mbps is > 0 and <= 2000 ? (long)(mbps * 1_000_000) : 0;

    // Everything that takes up upload right now, except the device that is asking. Call inside the lock.
    private List<(string User, long Bits)> Used(Guid exceptUser, string exceptDevice)
    {
        var now = _now();
        var result = new List<(string, long)>();
        var playing = new HashSet<(Guid, string)>();
        foreach (var session in _sessionManager.Sessions)
        {
            if (session.NowPlayingItem is null)
            {
                continue;
            }

            var key = (session.UserId, session.DeviceId ?? string.Empty);
            playing.Add(key);
            var reservation = _reservations.GetValueOrDefault(key);
            if (reservation is not null)
            {
                reservation.WasPlaying = true;
            }

            if (key != (exceptUser, exceptDevice) && _isExternal(session.RemoteEndPoint))
            {
                result.Add((session.UserName ?? string.Empty, StreamBits(session, reservation)));
            }
        }

        foreach (var (key, reservation) in _reservations.ToList())
        {
            if (playing.Contains(key))
            {
                continue;
            }

            if (reservation.WasPlaying || now - reservation.At > StartTime)
            {
                _reservations.Remove(key);
            }
            else if (key != (exceptUser, exceptDevice))
            {
                result.Add(("\u2026", reservation.Bits));   // granted, player not started yet
            }
        }

        return result;
    }

    // LET OP: aanpassen aan 12.4 (SessionInfo.TranscodingInfo / PlayState.PlayMethod / NowPlayingItem.MediaStreams).
    private static long StreamBits(SessionInfo session, Reservation? reservation)
    {
        if (session.PlayState?.PlayMethod == PlayMethod.Transcode)
        {
            if (session.TranscodingInfo?.Bitrate is > 0 and var transcode)
            {
                return transcode;
            }

            if (reservation is not null)
            {
                return reservation.Bits;
            }
        }

        long source = session.NowPlayingItem?.MediaStreams?.Where(s => !s.IsExternal).Sum(s => (long)(s.BitRate ?? 0)) ?? 0;
        return source > 0 ? source : reservation?.Bits ?? 0;
    }

    private sealed class Reservation(int bits, DateTimeOffset at)
    {
        public int Bits { get; } = bits;

        public DateTimeOffset At { get; } = at;

        public bool WasPlaying { get; set; }
    }
}
