using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.Sockets;

namespace Jellyfin.Plugin.HappyFin.Services.StreamLimit;

/// <summary>
/// Bepaalt of een client-IP "lokaal" is. Lokale streams tellen niet mee voor de limiet en
/// worden nooit gestopt.
///
/// WAAROM een eigen check en niet Jellyfin's <c>INetworkManager.IsInLocalNetwork</c>:
/// Jellyfin's "LAN-netwerken"-instelling is vaak leeg of gebruikt voor iets anders
/// (bv. bandbreedtelimieten). Jij hebt een vaste regel gevraagd (RFC1918), dus die staat
/// hier expliciet, plus een optioneel lijstje extra netwerken.
///
/// Let op: deze klasse kan alleen oordelen over het IP dat Jellyfin ziet. Staat Jellyfin
/// achter een reverse proxy/tunnel zonder "Known proxies", dan is dat IP het adres van de
/// proxy (RFC1918) en lijkt elke externe kijker lokaal. Zie README, sectie "Echte client-IP".
/// </summary>
public sealed class LocalNetworkClassifier
{
    // Ondergrens voor door de gebruiker toegevoegde netwerken. Een te brede range
    // (bv. 0.0.0.0/0 of 128.0.0.0/1) zou vrijwel alles "lokaal" maken en de limiter
    // stilletjes nutteloos maken; dat weigeren we liever dan dat we het slikken.
    private const int MinExtraPrefixV4 = 8;
    private const int MinExtraPrefixV6 = 7;

    private static readonly string[] BuiltInRanges =
    [
        "10.0.0.0/8",      // RFC1918
        "172.16.0.0/12",   // RFC1918 (ook de Docker-bridge 172.17.0.0/16)
        "192.168.0.0/16",  // RFC1918
        "127.0.0.0/8",     // loopback
        "169.254.0.0/16",  // link-local
        "::1/128",         // IPv6 loopback
        "fe80::/10",       // IPv6 link-local
        "fc00::/7"         // IPv6 unique local (ULA), het IPv6-equivalent van RFC1918
    ];

    private readonly List<CidrRange> _ranges = [];

    // Adressen van een reverse proxy/tunnel (bv. Pangolin/Newt). Verkeer dat via die adressen
    // binnenkomt komt van buiten, ook al lijkt het adres privé. Wint altijd van "lokaal".
    private readonly List<CidrRange> _proxyRanges = [];

    /// <param name="extraNetworks">
    /// Door komma, puntkomma, spatie of nieuwe regel gescheiden CIDR's of losse IP's; mag leeg zijn.
    /// </param>
    /// <param name="proxyNetworks">
    /// Zelfde formaat. Adressen hierin gelden als EXTERN (reverse proxy/tunnel), ook als ze in een
    /// lokaal netwerk vallen. Dezelfde ondergrens voor de breedte als bij extra netwerken.
    /// </param>
    public LocalNetworkClassifier(string? extraNetworks, string? proxyNetworks = null)
    {
        foreach (var range in BuiltInRanges)
        {
            // Vaste, door mij gecontroleerde waarden: parsen mislukt hier nooit.
            TryParseCidr(range, enforceMinimumPrefix: false, out var cidr);
            _ranges.Add(cidr);
        }

        var invalid = new List<string>();
        ParseList(extraNetworks, _ranges, invalid);
        ParseList(proxyNetworks, _proxyRanges, invalid);
        InvalidEntries = invalid;
    }

    private static void ParseList(string? list, List<CidrRange> target, List<string> invalid)
    {
        var tokens = (list ?? string.Empty)
            .Split([',', ';', ' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);

        foreach (var token in tokens)
        {
            if (TryParseCidr(token, enforceMinimumPrefix: true, out var cidr))
            {
                target.Add(cidr);
            }
            else
            {
                invalid.Add(token);
            }
        }
    }

    /// <summary>Entries uit "extra netwerken" die niet geldig waren en genegeerd zijn.</summary>
    public IReadOnlyList<string> InvalidEntries { get; }

    /// <summary>True als het adres in de lijst "reverse proxy / tunneladressen" valt (zo'n adres zegt niets over de echte kijker).</summary>
    public bool IsProxy(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        var bytes = address.GetAddressBytes();
        return _proxyRanges.Any(range => range.Contains(bytes));
    }

    /// <summary>True als het adres in een lokaal netwerk valt.</summary>
    public bool IsLocal(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);

        // ::ffff:192.168.1.5 is gewoon 192.168.1.5; anders zou IPv4-over-IPv6 door de mazen glippen.
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        var bytes = address.GetAddressBytes();

        // Een reverse proxy/tunnel wint: alles wat daarlangs komt, komt van buiten.
        foreach (var range in _proxyRanges)
        {
            if (range.Contains(bytes))
            {
                return false;
            }
        }

        foreach (var range in _ranges)
        {
            if (range.Contains(bytes))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Parseert wat Jellyfin in <c>SessionInfo.RemoteEndPoint</c> zet. Normaal een kaal IP,
    /// maar ook "ip:poort" en "[ipv6]:poort" worden begrepen.
    /// </summary>
    public static bool TryParseAddress(string? raw, [NotNullWhen(true)] out IPAddress? address)
    {
        address = null;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var text = raw.Trim();

        // IPAddress.TryParse accepteert ook rare steno ("1" => 0.0.0.1). Een echt adres bevat
        // een '.' of ':'; al het andere noemen we onbekend.
        if (!text.Contains('.') && !text.Contains(':'))
        {
            return false;
        }

        if (IPAddress.TryParse(text, out var parsed))
        {
            address = parsed;
            return true;
        }

        if (IPEndPoint.TryParse(text, out var endPoint))
        {
            address = endPoint.Address;
            return true;
        }

        return false;
    }

    private static bool TryParseCidr(string token, bool enforceMinimumPrefix, out CidrRange range)
    {
        range = default;

        var slash = token.IndexOf('/', StringComparison.Ordinal);
        var addressPart = slash >= 0 ? token[..slash] : token;

        if (!TryParseAddress(addressPart, out var address) || addressPart.Contains('%', StringComparison.Ordinal))
        {
            return false;
        }

        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        // Een los IPv4-adres moet echt 4 delen hebben (geen steno als "10.1").
        if (address.AddressFamily == AddressFamily.InterNetwork && addressPart.Count(c => c == '.') != 3)
        {
            return false;
        }

        var bytes = address.GetAddressBytes();
        var maxPrefix = bytes.Length * 8;
        var prefix = maxPrefix;

        if (slash >= 0)
        {
            if (!int.TryParse(token[(slash + 1)..], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out prefix)
                || prefix < 0
                || prefix > maxPrefix)
            {
                return false;
            }
        }

        if (enforceMinimumPrefix)
        {
            var minimum = address.AddressFamily == AddressFamily.InterNetwork ? MinExtraPrefixV4 : MinExtraPrefixV6;
            if (prefix < minimum)
            {
                return false;
            }
        }

        range = new CidrRange(bytes, prefix);
        return true;
    }

    private readonly record struct CidrRange(byte[] Network, int PrefixLength)
    {
        public bool Contains(byte[] address)
        {
            if (Network is null || address.Length != Network.Length)
            {
                return false;
            }

            var fullBytes = PrefixLength / 8;
            var remainingBits = PrefixLength % 8;

            for (var i = 0; i < fullBytes; i++)
            {
                if (Network[i] != address[i])
                {
                    return false;
                }
            }

            if (remainingBits == 0)
            {
                return true;
            }

            var mask = (byte)(0xFF << (8 - remainingBits));
            return (Network[fullBytes] & mask) == (address[fullBytes] & mask);
        }
    }
}
