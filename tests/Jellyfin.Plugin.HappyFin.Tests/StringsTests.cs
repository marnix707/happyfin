using Jellyfin.Plugin.HappyFin.Localization;
using Xunit;

namespace Jellyfin.Plugin.HappyFin.Tests;

public class StringsTests
{
    [Theory]
    [InlineData("nl", "nl")]
    [InlineData("nl-NL", "nl")]
    [InlineData("NL_be", "nl")]
    [InlineData("en", "en")]
    [InlineData("en-GB", "en")]
    [InlineData("fr-FR", "en")]
    [InlineData("", "en")]
    [InlineData("  ", "en")]
    [InlineData(null, "en")]
    public void Language_is_resolved_with_english_fallback(string? culture, string expected) =>
        Assert.Equal(expected, Strings.ResolveLanguage(culture));

    [Fact]
    public void Every_language_has_every_key()
    {
        foreach (var key in new[] { Strings.StreamLimitMessageHeader, Strings.StreamLimitMessageText, Strings.StreamLimitMessageTextNoList, Strings.StreamLimitButton, Strings.StreamLimitWatching, Strings.WelcomeTitle, Strings.WelcomeText, Strings.WelcomeButton })
        {
            Assert.NotEqual(Strings.Get(key, "en"), Strings.Get(key, "nl"));
            Assert.Contains("{limit}", Strings.Get(Strings.StreamLimitMessageText, "nl"));
            Assert.Contains("{limit}", Strings.Get(Strings.StreamLimitMessageText, "en"));
        }
    }
}
