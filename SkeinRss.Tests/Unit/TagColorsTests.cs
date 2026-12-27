using SkeinRss.Services.Feeds;
using SkeinRss.Services.Tagging;

namespace SkeinRss.Tests.Unit;

public class TagColorsTests
{
    private static readonly string[] Known = ["World", "Sports", "Business", "Sci/Tech"];

    [Test]
    public void Every_known_tag_gets_its_own_hue_at_least_60_degrees_from_the_others()
    {
        var hues = Known.Select(t => TagColors.Hue(t, Known)).ToList();

        hues.Should().OnlyHaveUniqueItems();
        hues.SelectMany(a => hues.Where(b => b != a).Select(b => Math.Min(Math.Abs(a - b), 360 - Math.Abs(a - b))))
            .Should().OnlyContain(distance => distance >= 60);
    }

    [Test]
    public void The_color_does_not_depend_on_case_or_spaces()
    {
        TagColors.Hex(" sports ", Known).Should().Be(TagColors.Hex("Sports", Known));
    }

    [Test]
    public void A_tag_the_model_does_not_know_gets_the_same_color_every_time()
    {
        var first = TagColors.Hex("Weather", Known);

        first.Should().MatchRegex("^#[0-9a-f]{6}$");
        TagColors.Hex("weather", Known).Should().Be(first);
    }

    [Test]
    public void The_chip_text_reads_on_both_themes()
    {
        var vars = TagColors.CssVariables("Sci/Tech", Known)!;
        var parts = vars.Split(';').ToDictionary(p => p.Split(':')[0], p => p.Split(':')[1]);

        AccentColors.Contrast(parts["--tag-l"], dark: false).Should().BeGreaterThanOrEqualTo(AccentColors.MinContrast);
        AccentColors.Contrast(parts["--tag-d"], dark: true).Should().BeGreaterThanOrEqualTo(AccentColors.MinContrast);
    }

    [TestCase(null)]
    [TestCase("")]
    [TestCase("  ")]
    public void No_tag_has_no_color(string? tag) => TagColors.CssVariables(tag, Known).Should().BeNull();
}