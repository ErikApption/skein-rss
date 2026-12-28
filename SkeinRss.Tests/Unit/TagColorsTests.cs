using SkeinRss.Services.Feeds;
using SkeinRss.Services.Tagging;

namespace SkeinRss.Tests.Unit;

public class TagColorsTests
{
    private static readonly TopicCatalog Catalog = new(TopicCatalog.BuiltInJson(), ["World", "Sports", "Business", "Sci/Tech"]);

    private static double Distance(double a, double b) => Math.Min(Math.Abs(a - b), 360 - Math.Abs(a - b));

    [Test]
    public void Every_built_in_topic_gets_its_own_hue()
    {
        var hues = Catalog.Topics.Select(t => TagColors.TopicHue(t.Name, Catalog)).ToList();

        hues.Should().HaveCount(Catalog.Topics.Count).And.OnlyHaveUniqueItems();
        hues.Zip(hues.Skip(1), Distance).Should().OnlyContain(d => d >= 30, "neighbors in the list must not look alike");
    }

    [Test]
    public void Every_built_in_topic_reads_on_both_themes()
    {
        var colors = Catalog.Topics.Select(t => Parse(TagColors.CssVariables(TagColors.ForTopic(t.Name, Catalog))!)).ToList();

        colors.Should().OnlyContain(c => AccentColors.Contrast(c["--tag-l"], false) >= AccentColors.MinContrast);
        colors.Should().OnlyContain(c => AccentColors.Contrast(c["--tag-d"], true) >= AccentColors.MinContrast);
    }

    [Test]
    public void A_topic_color_does_not_depend_on_case_or_spaces()
    {
        TagColors.ForTopic(" football ", Catalog).Should().Be(TagColors.ForTopic("Football", Catalog));
    }

    [Test]
    public void A_topic_the_catalog_does_not_know_and_a_place_get_the_same_color_every_time()
    {
        TagColors.ForTopic("Weather on Mars", Catalog).Should().MatchRegex("^#[0-9a-f]{6}$")
            .And.Be(TagColors.ForTopic("weather on mars", Catalog));
        TagColors.ForPlace("Paris").Should().Be(TagColors.ForPlace("paris"))
            .And.NotBe(TagColors.ForPlace("Berlin"));
    }

    [Test]
    public void An_invalid_color_has_no_css() => TagColors.CssVariables("red").Should().BeNull();

    private static Dictionary<string, string> Parse(string css) =>
        css.Split(';').ToDictionary(p => p.Split(':')[0], p => p.Split(':')[1]);
}
