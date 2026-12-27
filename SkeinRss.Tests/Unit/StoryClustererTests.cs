using SkeinRss.Options;
using SkeinRss.Services.Stories;

namespace SkeinRss.Tests.Unit;

public class StoryClustererTests
{
    private static readonly DateTime T0 = new(2024, 1, 1, 8, 0, 0, DateTimeKind.Utc);

    private static readonly LuceneTermExtractor Terms = new();

    private static StoryClusterer Create(Action<StoriesOptions>? configure = null)
    {
        var o = new StoriesOptions { SimilarityThreshold = 0.35 };
        configure?.Invoke(o);
        return new StoryClusterer(Microsoft.Extensions.Options.Options.Create(o), Terms);
    }

    private static ClusterItem Item(long id, long feed, string title, string summary, int minutes = 0, long group = 0, bool image = false) =>
        new(id, feed, group, title, summary, false, T0.AddMinutes(minutes), image);

    private static ClusterItem[] SameStoryFromThreeOutlets() =>
    [
        Item(1, 1, "Central bank raises interest rates to 5 percent", "The central bank announced a rate increase on Monday, citing inflation pressure.", 0),
        Item(2, 2, "Interest rates raised by central bank amid inflation", "Inflation pressure pushed the central bank to raise rates to 5 percent.", 30, image: true),
        Item(3, 3, "Central bank hikes interest rates to 5 percent as inflation bites", "The central bank raised interest rates on Monday; inflation remains high and mortgage holders are affected.", 90),
    ];

    private static ClusterItem[] Unrelated() =>
    [
        Item(10, 4, "New smartphone camera sensor unveiled", "A manufacturer showed a larger camera sensor for flagship phones.", 10),
        Item(11, 5, "Local team wins championship final", "The home side won the final after extra time in front of a record crowd.", 20),
        Item(12, 6, "Recipe: slow cooked tomato soup", "A simple soup with tomatoes, basil and garlic.", 40),
    ];

    [Test]
    public void Groups_the_same_news_from_different_feeds_into_one_story()
    {
        var stories = Create().Cluster([.. SameStoryFromThreeOutlets(), .. Unrelated()]);

        stories.Should().HaveCount(4);
        var story = stories.Single(s => s.AlternateIds.Count > 0);
        new[] { story.LeadId }.Concat(story.AlternateIds).Should().BeEquivalentTo(new long[] { 1, 2, 3 });
    }

    [Test]
    public void Lead_is_the_most_recent_item_even_when_an_older_one_has_an_image()
    {
        var story = Create().Cluster(SameStoryFromThreeOutlets()).Single();

        story.LeadId.Should().Be(3);
        story.AlternateIds.Should().Equal(2, 1);
        story.PublishedUtc.Should().Be(T0.AddMinutes(90));
    }

    [Test]
    public void Items_published_at_the_same_time_prefer_an_image_then_the_fuller_summary()
    {
        var story = Create().Cluster(
        [
            Item(1, 1, "Central bank raises interest rates to 5 percent", "The central bank raised rates.", 0),
            Item(2, 2, "Interest rates raised by central bank amid inflation", "Inflation pressure pushed the central bank to raise rates.", 0, image: true),
        ]).Single();
        story.LeadId.Should().Be(2);
    }
    [Test]
    public void Unrelated_items_stay_separate_even_when_they_share_generic_words()
    {
        var stories = Create().Cluster(
        [
            Item(1, 1, "Phone camera sensor review: the best yet", "A look at the phone and the camera."),
            Item(2, 2, "Tomato soup recipe: the best winter dish", "A look at the soup and the kitchen."),
        ]);

        stories.Should().HaveCount(2);
    }

    [Test]
    public void Items_from_the_same_feed_never_merge()
    {
        var stories = Create().Cluster(
        [
            Item(1, 1, "Central bank raises interest rates", "Rates raised by central bank.", 0),
            Item(2, 1, "Central bank raises interest rates again", "Rates raised by central bank.", 5),
        ]);

        stories.Should().HaveCount(2);
    }

    [Test]
    public void Items_far_apart_in_time_do_not_merge()
    {
        var stories = Create(o => o.ClusterWindowDays = 2).Cluster(
        [
            Item(1, 1, "Central bank raises interest rates", "Rates raised by central bank.", 0),
            Item(2, 2, "Central bank raises interest rates", "Rates raised by central bank.", 60 * 24 * 5),
        ]);

        stories.Should().HaveCount(2);
    }

    [Test]
    public void Works_on_titles_alone_when_summaries_are_empty()
    {
        var stories = Create().Cluster(
        [
            Item(1, 1, "Volcano erupts near Reykjavik, flights cancelled", "", 0),
            Item(2, 2, "Reykjavik volcano erupts, flights cancelled", "", 10),
        ]);

        stories.Should().ContainSingle();
    }

    [Test]
    public void Html_summaries_are_stripped_before_matching()
    {
        var stories = Create().Cluster(
        [
            new ClusterItem(1, 1, 0, "Volcano erupts near Reykjavik", "<p><b>Flights</b> cancelled</p>", true, T0, false),
            new ClusterItem(2, 2, 0, "Reykjavik volcano erupts", "Flights cancelled", false, T0.AddMinutes(5), false),
        ]);

        stories.Should().ContainSingle();
    }

    [Test]
    public void Group_key_restricts_clustering_to_the_same_category()
    {
        var items = new[]
        {
            Item(1, 1, "Central bank raises interest rates", "Rates raised by central bank.", 0, group: 1),
            Item(2, 2, "Central bank raises interest rates", "Rates raised by central bank.", 5, group: 2),
        };

        Create().Cluster(items).Should().HaveCount(2);
        Create().Cluster(items.Select(i => i with { GroupKey = 0 }).ToList()).Should().ContainSingle();
    }

    [Test]
    public void Disabled_clustering_returns_one_story_per_item_newest_first()
    {
        var stories = Create(o => o.Enabled = false).Cluster(SameStoryFromThreeOutlets());

        stories.Select(s => s.LeadId).Should().Equal(3, 2, 1);
        stories.Should().OnlyContain(s => s.AlternateIds.Count == 0);
    }

    [Test]
    public void Empty_input_returns_no_stories() =>
        Create().Cluster([]).Should().BeEmpty();

    [Test]
    public void Handles_non_english_text()
    {
        var stories = Create().Cluster(
        [
            Item(1, 1, "Erdbeben erschüttert die Küste", "Ein starkes Erdbeben hat die Küste getroffen.", 0),
            Item(2, 2, "Starkes Erdbeben erschüttert Küste", "Das Erdbeben traf die Küste am Morgen.", 15),
        ]);

        stories.Should().ContainSingle();
    }
}
