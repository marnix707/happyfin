using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Jellyfin.Plugin.HappyFin.Configuration;
using MediaBrowser.Common.Configuration;

namespace Jellyfin.Plugin.HappyFin.Services.Donate;

/// <summary>One gift the admin noted. A negative amount corrects a mistake or books a purchase.</summary>
public sealed class Gift
{
    /// <summary>Id, to remove it again.</summary>
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    /// <summary>Euros.</summary>
    [JsonPropertyName("amount")]
    public decimal Amount { get; set; }

    /// <summary>Optional name of the giver.</summary>
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    /// <summary>When it was noted.</summary>
    [JsonPropertyName("at")]
    public DateTimeOffset At { get; set; }
}

/// <summary>Body to add a gift.</summary>
public sealed class GiftRequest
{
    /// <summary>Euros.</summary>
    [JsonPropertyName("amount")]
    public decimal Amount { get; set; }

    /// <summary>Optional name.</summary>
    [JsonPropertyName("name")]
    public string? Name { get; set; }
}

/// <summary>A button that opens the payment page with the amount filled in.</summary>
public sealed record QuickAmount(
    [property: JsonPropertyName("label")] string Label,
    [property: JsonPropertyName("url")] string Url);

/// <summary>What the web client draws. Texts and amounts are already in the viewer's language.</summary>
public sealed record DonateDto(
    [property: JsonPropertyName("show")] bool Show,
    [property: JsonPropertyName("title")] string Title,
    [property: JsonPropertyName("text")] string Text,
    [property: JsonPropertyName("percent")] int Percent,
    [property: JsonPropertyName("progress")] string Progress,
    [property: JsonPropertyName("url")] string Url,
    [property: JsonPropertyName("button")] string Button,
    [property: JsonPropertyName("close")] string Close,
    [property: JsonPropertyName("quick")] IReadOnlyList<QuickAmount> Quick,
    [property: JsonPropertyName("supportersTitle")] string SupportersTitle,
    [property: JsonPropertyName("supporters")] IReadOnlyList<string> Supporters);

/// <summary>
/// Savings goal with a progress bar. HappyFin handles no money: the button opens the admin's own payment link and the
/// admin notes what came in. Gifts are kept in a small file in the plugin folder.
/// </summary>
public sealed class DonateService
{
    private const int MaxGifts = 500;

    private readonly object _lock = new();
    private readonly string? _path;
    private readonly Data _data;
    private readonly Func<PluginConfiguration?> _getConfig;

    /// <summary>Created by dependency injection.</summary>
    public DonateService(IApplicationPaths paths)
        : this(Path.Combine(paths.PluginConfigurationsPath, "HappyFin.donations.json"), () => Plugin.Instance?.Configuration)
    {
    }

    internal DonateService(string? path, Func<PluginConfiguration?> getConfig)
    {
        _path = path;
        _data = StateFile.Load<Data>(path);
        _getConfig = getConfig;
    }

    /// <summary>All gifts, newest first.</summary>
    public IReadOnlyList<Gift> Gifts()
    {
        lock (_lock)
        {
            return _data.Gifts.AsEnumerable().Reverse().ToList();
        }
    }

    /// <summary>Notes a gift; returns an error text or null.</summary>
    public string? Add(GiftRequest request)
    {
        var amount = Math.Round(request.Amount, 2);
        if (amount == 0 || amount < -100_000 || amount > 100_000)
        {
            return "Amount must be between -100000 and 100000 and not 0.";
        }

        var name = (request.Name ?? string.Empty).Trim();
        lock (_lock)
        {
            if (_data.Gifts.Count >= MaxGifts)
            {
                return "The list is full; remove old entries first.";
            }

            var gift = new Gift { Id = Guid.NewGuid().ToString("N"), Amount = amount, Name = name.Length > 40 ? name[..40] : name, At = DateTimeOffset.UtcNow };
            _data.Gifts.Add(gift);
            if (!Save())
            {
                _data.Gifts.Remove(gift);
                return "Could not save.";
            }

            return null;
        }
    }

    /// <summary>Removes a gift; false when it does not exist or saving failed.</summary>
    public bool Remove(string id)
    {
        lock (_lock)
        {
            var index = _data.Gifts.FindIndex(g => g.Id == id);
            if (index < 0)
            {
                return false;
            }

            var gift = _data.Gifts[index];
            _data.Gifts.RemoveAt(index);
            if (Save())
            {
                return true;
            }

            _data.Gifts.Insert(index, gift);
            return false;
        }
    }

    /// <summary>What a viewer sees.</summary>
    public DonateDto View(string? language)
    {
        var config = _getConfig();
        var dutch = language?.StartsWith("nl", StringComparison.OrdinalIgnoreCase) == true;
        if (config is not { DonateEnabled: true } || config.DonateGoalEuro <= 0)
        {
            return new DonateDto(false, string.Empty, string.Empty, 0, string.Empty, string.Empty, string.Empty, string.Empty, [], string.Empty, []);
        }

        decimal raised;
        List<string> supporters;
        lock (_lock)
        {
            raised = Math.Max(0, _data.Gifts.Sum(g => g.Amount));
            supporters = config.DonateShowNames
                ? _data.Gifts.AsEnumerable().Reverse().Where(g => g.Amount > 0 && g.Name.Length > 0).Select(g => g.Name).Distinct().Take(5).ToList()
                : [];
        }

        var goal = config.DonateGoalEuro;
        var percent = (int)Math.Min(100, Math.Floor(raised / goal * 100));
        var url = SafeUrl(config.DonateUrl);
        var title = string.IsNullOrWhiteSpace(config.DonateTitle) ? (dutch ? "Nieuwe opslag" : "New storage") : config.DonateTitle;
        var text = string.IsNullOrWhiteSpace(config.DonateText)
            ? (dutch ? "We sparen voor meer opslagruimte, dus meer films en series. Wil je meehelpen? Alles is vrijwillig." : "We are saving for more storage, so more films and series. Want to help? Entirely voluntary.")
            : config.DonateText;
        var progress = Euro(raised, dutch) + (dutch ? " van " : " of ") + Euro(goal, dutch);
        if (raised >= goal)
        {
            progress += dutch ? " \u00b7 doel gehaald!" : " \u00b7 goal reached!";
        }

        return new DonateDto(true, title, text, percent, progress, url, dutch ? "Doneren" : "Donate", dutch ? "Sluiten" : "Close",
            Quick(url, dutch), dutch ? "Met dank aan" : "Thanks to", supporters);
    }

    /// <summary>Only https links are ever handed to viewers.</summary>
    internal static string SafeUrl(string? value) =>
        Uri.TryCreate(value?.Trim(), UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps && uri.UserInfo.Length == 0
            ? uri.AbsoluteUri
            : string.Empty;

    // paypal.me/<name> and bunq.me/<name> accept the amount as an extra part of the address.
    private static IReadOnlyList<QuickAmount> Quick(string url, bool dutch)
    {
        if (url.Length == 0)
        {
            return [];
        }

        var uri = new Uri(url);
        var host = uri.Host.StartsWith("www.", StringComparison.Ordinal) ? uri.Host[4..] : uri.Host;
        var suffix = host switch { "paypal.me" => "EUR", "bunq.me" => string.Empty, _ => null };
        var name = uri.AbsolutePath.Trim('/');
        if (suffix is null || name.Length == 0 || name.Contains('/', StringComparison.Ordinal) || uri.Query.Length > 0)
        {
            return [];
        }

        return new[] { 2.5m, 5m, 10m }
            .Select(a => new QuickAmount(Euro(a, dutch), $"https://{uri.Host}/{name}/{a.ToString(CultureInfo.InvariantCulture)}{suffix}"))
            .ToList();
    }

    private static string Euro(decimal value, bool dutch)
    {
        var text = value.ToString(value == Math.Floor(value) ? "0" : "0.00", CultureInfo.InvariantCulture);
        return "\u20ac" + (dutch ? text.Replace('.', ',') : text);
    }

    private bool Save() => _path is null || StateFile.TryWrite(_path, JsonSerializer.Serialize(_data));

    private sealed class Data
    {
        public List<Gift> Gifts { get; set; } = [];
    }
}
