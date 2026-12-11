using System.Collections;
using System.Globalization;
using Gleanvolt.Plugin.GoodweInverter.Resources;

namespace Gleanvolt.Plugin.GoodweInverter.Tests;

public class PageTextTests
{
    [Theory]
    [InlineData("en", "Find the inverter")]
    [InlineData("cs", "Najít střídač")]
    [InlineData("cs-CZ", "Najít střídač")]
    [InlineData("de", "Find the inverter")]   // no German: English
    public void A_text_is_in_the_asked_language_or_english(string culture, string expected) =>
        Assert.Equal(expected, PageText.ResourceManager.GetString(nameof(PageText.SearchHeading), CultureInfo.GetCultureInfo(culture)));

    [Fact]
    public void Every_text_has_a_czech_translation()
    {
        var czech = PageText.ResourceManager.GetResourceSet(CultureInfo.GetCultureInfo("cs"), true, false);
        Assert.NotNull(czech); // a missing Czech satellite assembly fails here, readably
        var keys = PageText.ResourceManager.GetResourceSet(CultureInfo.InvariantCulture, true, false)!
            .Cast<DictionaryEntry>().Select(entry => (string)entry.Key);
        Assert.All(keys, key => Assert.False(string.IsNullOrWhiteSpace(czech.GetString(key)), key));
    }
}
