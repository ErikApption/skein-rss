using SkeinRss.Options;
using SkeinRss.Services.Stories;

namespace SkeinRss.Tests.Unit;

/// <summary>
/// Real items from a set of gaming and technology feeds (titles and summaries cut to 200 characters).
/// The pairs are the same news from two outlets. The background is everything else published around them.
/// </summary>
public class StoryClustererRealDataTests
{
    private sealed record Row(long FeedId, string Feed, string Title, string Summary, string Published);

    private static readonly Row[][] Pairs =
    [

        [
            new(4, "Pure Xbox | Latest Updates", "Xbox CTO Explains What Caused The December 22nd Server Outage", "\"We’re taking a hard look at how we can prevent this\".Xbox servers are now officially back up and running again after a multi-hour outage earlier today, and true to form, Xbox CTO Scott Van Vliet has ", "2026-12-22 17:48:00"),
            new(9, "Latest from Windows Central", "The cause of the latest Xbox outage gets explained by CTO Scott Van Vliet", "The CTO of Xbox, Scott Van Vliet, has explained on social media the exact cause of the latest of many outages Xbox Live has suffered this year.", "2026-12-23 12:58:43"),
        ],
        [
            new(2, "IGN Articles", "After Major Leads Departed the Studio, PlatinumGames Boss Has 'No Regrets,' Confirms Project GG on Hold", "There have been significant departures of top talent at action title specialists PlatinumGames over the past few years, including Devil May Cry and Ōkami creator Hideki Kamiya. Now, CEO Atsushi Inaba ", "2026-12-23 11:57:43"),
            new(7, "VGC", "Platinum boss has ‘no regrets’ over major departures, confirms Project GG ‘on hold’", "Platinum's CEO says the company has shifted gears from ‘making games we wanted to make’", "2026-12-23 10:16:00"),
        ],
        [
            new(5, "Nintendo Life | Latest Updates", "The Legend Of Zelda Movie First Trailer Is Here", "Hyrule or Hydrool?Unsurprisingly, The Legend of Zelda movie Direct has given us our first look at the upcoming live-action adaptation with a full-blown trailer, and it looks good.This is our first pro", "2026-12-22 14:08:00"),
            new(7, "VGC", "Nintendo reveals the first trailer from The Legend of Zelda movie", "The film is set to release in April", "2026-12-22 14:11:45"),
        ],
        [
            new(5, "Nintendo Life | Latest Updates", "Metacritic Reveals \"The Worst Video Games Of 2026\"", "Did you play any of these games?It's that time of year when everyone announces their favourite games, and as usual, the review aggregate website Metacritic is back at it with another \"worst games\" lis", "2026-12-22 06:30:00"),
            new(4, "Pure Xbox | Latest Updates", "Metacritic Reveals The 10 Worst-Rated Video Games Of 2026", "It's been a tough year for these games.It's that time of year where we're constantly celebrating the best games to release over the past 12 months, but unfortunately there comes a time to look at the ", "2026-12-21 17:00:00"),
        ],
        [
            new(2, "IGN Articles", "Doom Devs Did Indeed Briefly Explore a Perfect Dark Game Idea", "Doom developer and legendary first-person shooter studio id Software has now shipped three fan-loved and critically acclaimed Doom games over the past decade, from Doom in 2016 to Doom Eternal in 2020", "2026-12-21 16:00:00"),
            new(4, "Pure Xbox | Latest Updates", "'There Was Some Exploration' - DOOM Studio Head Responds To Perfect Dark Rumours", "It's apparently the kind of thing they do all the time.Back in July, it was reported that DOOM studio id Software had been interested in potentially working on a new entry in the Perfect Dark series, ", "2026-12-22 15:30:00"),
        ],
        [
            new(4, "Pure Xbox | Latest Updates", "Multiple Customisable Faceplates Leaked For The Upcoming Xbox Elite Series 3", "An official announcement could be imminent.We've been waiting so long now for the Xbox Elite Series 3 Controller to finally be revealed by Microsoft, and throughout the course of 2026, the device has ", "2026-12-21 12:00:00"),
            new(9, "Latest from Windows Central", "The Xbox Elite Controller Series 3 to have customizable faceplates and more", "Our sources recently shared renders of upcoming customizable Xbox Elite Controller Series 3 options, suggesting a reveal and release date might be imminent.", "2026-12-21 10:00:00"),
        ],
        [
            new(2, "IGN Articles", "Solo Dev Speaks Out After Streamer xQc Cloned Their Game With AI During Livestream", "A 25-year-old solo developer has issued a statement after xQc used AI to clone their game during a livestream.", "2026-12-22 18:45:03"),
            new(6, "This Week in Videogames – TWIV", "Indie Developer “Very Disappointed” After Streamer xQc Vibe Codes a ‘Clone’ of Their Upcoming Steam Game", "Basement to the Sky's developer said the popular livestreamer \"chose to copy my game purely for entertainment in front of a massive audience\" The post Indie Developer “Very Disappointed” After Streame", "2026-12-23 14:37:06"),
        ],
    ];

    private static readonly Row[] Background =
    [

        new(5, "Nintendo Life | Latest Updates", "Nintendo's Switch Online 2026 Icons Return For A Limited Time", "Get 'em while you can.Nintendo has released new icons for Switch Online subscribers throughout 2026, and to end the year, it's bringing back select designs you might have missed.Read the full article ", "2026-12-24 02:55:00"),
        new(5, "Nintendo Life | Latest Updates", "ICYMI: Here's A Look At The Legend Of Zelda's Movie Poster", "Link's live-action debut.Alongside the first trailer for The Legend of Zelda movie this week, Nintendo and Sony have also shared the first promotional poster.Read the full article on nintendolife.com", "2026-12-24 01:55:00"),
        new(2, "IGN Articles", "27 Years Since its Launch, LEGO Racers Just Got New Tracks", "Fan-made modern recreation of LEGO Racers partners with original developers, using source material from the original development.", "2026-12-24 01:35:01"),
        new(5, "Nintendo Life | Latest Updates", "THQ Nordic Is Releasing Two More SpongeBob SquarePants Games On Switch 2", "Cosmic Shake & Battle for Bikini Bottom resurface.Two of SpongeBob's Switch games will be resurfacing on the Switch 2 in 2027. This includes Battle for Bikini Bottom - Rehydrated (2020) and Cosmic Sha", "2026-12-24 00:55:00"),
        new(2, "IGN Articles", "Activision Says Modern Warfare 4 Delivered 'Meaningful' Year-Over-Year Growth for Call of Duty, So... Is the Franchise Actually Failing?", "Call of Duty sales appear to be down and fans seem to be checked out. Are we witnessing the fall of a gaming empire?", "2026-12-23 23:15:34"),
        new(2, "IGN Articles", "5 Ways GTA 6 Out-Horizons Forza (and One Important Way it Doesn’t)", "How GTA 6 puts the auto in Grand Theft Auto better than any other game in the series.", "2026-12-23 22:49:53"),
        new(8, "The Verge", "SpaceX says it deliberately slowed Starlink in Ukraine ‘to prevent misuse’", "Without providing answers about whether it was Elon Musk, who tweeted that \"Truth is the first casualty in war,\" or Donald Trump who made the call to change how Starlink worked in Ukraine, SpaceX has ", "2026-12-23 21:40:44"),
        new(8, "The Verge", "Tesla delivers first steering-wheel-less Cybercab to private buyer", "A Tesla Cybercab drove itself to real estate agent Matt Holm's home in Austin, Texas today, in what the company is calling the first delivery of a fully driverless vehicle to a private buyer. By drivi", "2026-12-23 21:09:22"),
        new(2, "IGN Articles", "For the Next WoW Raid, Team Liquid Raid Leader Describes How He's Using AI to Prepare for the Race to World First", "Even though Blizzard has delayed World of Warcraft Midnight's final season, the best guilds in the world are actively preparing for the Race to World First. Ahead of the season start, Team Liquid's ra", "2026-12-23 20:56:22"),
        new(2, "IGN Articles", "No, You Probably Won’t Get to Play as Chris Redfield in Resident Evil Requiem’s Echoes of Spencer DLC", "Speaking with Karim Chaoui, senior brand marketing manager at Capcom, producer Masato Kumazawa explained why the team chose to introduce a new character in Canine as opposed to sticking with a tried-a", "2026-12-23 20:45:25"),
        new(2, "IGN Articles", "Lucia Actress Manni L. Perez Reprises GTA 6 Role in Newly Released Travis Scott Music Video", "Lucia actress Manni L. Perez has reprised her GTA 6 role in a newly released music video of Travis Scott's \"Burn This S**t Down.\"", "2026-12-23 20:40:43"),
        new(2, "IGN Articles", "Silver Palace Quick Review", "Though the detective work is light, Silver Palace's lovely Victorian-inspired open world elevates familiar action RPG and gacha mechanics.", "2026-12-23 19:00:00"),
        new(4, "Pure Xbox | Latest Updates", "BioShock Creator Gives His Thoughts On The Future Of Xbox Series X|S & PS5", "\"I think it's been under tapped, this power of these machines\".We're now six years into the lifespan of the Xbox Series X, Xbox Series S and PS5, and with Project Helix and PS6 definitely at least in ", "2026-12-23 19:00:00"),
        new(8, "The Verge", "The Kobo Libra Colour is a great Kindle alternative that’s $30 off today", "Whether you’re looking for something to keep you entertained on a long flight or you’re resolved to read more in the new year, the Kobo Libra Colour is one of the more versatile e-readers you can buy.", "2026-12-23 18:47:35"),
        new(2, "IGN Articles", "Jurassic Park: Survival Update: Saber CEO on Why It's Taken So Long and Why It 'Has to Blow People Away'", "Jurassic Park: Survival was announced three years ago at The Game Awards, and we've hardly had any updates since (save for an internal Q&A released six months later in June 2024). There have been no i", "2026-12-23 18:17:30"),
        new(2, "IGN Articles", "Can Final Fantasy 7 Revelation Do the Great Original Story Justice?", "Expectations are high for part three of the Final Fantasy 7 remake trilogy, and whether or not Revelation can pull it off in the end is something we can't wait for in 2027.", "2026-12-23 18:00:00"),
        new(9, "Latest from Windows Central", "Xbox dominated 2026 media headlines despite being the \"smallest\" platform🤔", "Xbox has the smallest ecosystem footprint technically, but managed to dominate headlines through 2026. Even though the media industry as a whole seems way, way down.", "2026-12-23 17:19:47"),
        new(9, "Latest from Windows Central", "Halo: Campaign Evolved multiplayer mod seeks playtesters", "Halo: Campaign Evolved's latest update introduced Easy Anti-Cheat, disrupting development of the unofficial Mjolnir Core multiplayer mod. However, its developer has managed to get the project working ", "2026-12-23 17:19:07"),
        new(4, "Pure Xbox | Latest Updates", "Xbox Tops Multiple Categories In 'Year In Numbers' 2026 Roundup", "Revenue, wishlists, most viewed & more!The good folks over at GamesIndustry.biz have just prepared their annual Year in Numbers roundup for 2026, and looking through the massive infographic they've pu", "2026-12-23 17:00:00"),
        new(2, "IGN Articles", "Massive Path of Exile 2 Patch Fixes One of the Game's Most Annoying Bugs", "Path of Exile 2 is still riding an incredibly successful launch, but now that we're about two weeks into the new league, a new update is on the way. However, it seems the patch notes were accidentally", "2026-12-23 16:55:05"),
        new(8, "The Verge", "Samsung’s new stove will watch your pot so it doesn’t boil over", "Ahead of CES 2027 getting underway in about two weeks, Samsung has teased some of the announcements it plans to make at the show. In addition to a teaser for the \"next era of TV\" it shared earlier thi", "2026-12-23 16:46:55"),
        new(5, "Nintendo Life | Latest Updates", "Hollow Knight: Silksong's Latest Update Is Now Live, Here Are The Full Patch Notes", "Pharloom and Away.If the news of Hollow Knight: Silksong's next expansion wasn't exciting enough, Team Cherry has now released a new update to make sure that the DLC's predecessor, Sea of Sorrow, is a", "2026-12-23 16:45:00"),
        new(2, "IGN Articles", "Star Wars: Knights of the Old Republic Remake Dev Would 'Love To' Make Its Own Mass Effect Game", "Saber CEO Matt Karch says the company has already discussed making a Mass Effect game, as long as it respects BioWare.", "2026-12-23 16:40:17"),
        new(8, "The Verge", "Anthropic’s AI models could get better at evading oversight, safety researchers warn", "Anthropic's internal AI models have lied, cheated, and circumvented safeguards - and they could get better at doing it without getting caught. That's according to a new pair of reports from the nonpro", "2026-12-23 16:07:21"),
    ];

    private static (List<ClusterItem> Items, Dictionary<long, int> PairOf) Build()
    {
        var items = new List<ClusterItem>();
        var pairOf = new Dictionary<long, int>();
        long id = 1;
        for (var p = 0; p < Pairs.Length; p++)
        {
            foreach (var row in Pairs[p])
            {
                pairOf[id] = p;
                items.Add(ToItem(id++, row));
            }
        }

        foreach (var row in Background)
        {
            items.Add(ToItem(id++, row));
        }

        return (items, pairOf);
    }

    private static ClusterItem ToItem(long id, Row row) =>
        new(id, row.FeedId, 0, row.Title, row.Summary, false, DateTime.SpecifyKind(DateTime.Parse(row.Published), DateTimeKind.Utc), false);

    private static IReadOnlyList<StoryGroup> Cluster(StoriesOptions options, IReadOnlyCollection<ClusterItem> items) =>
        new StoryClusterer(Microsoft.Extensions.Options.Options.Create(options), new LuceneTermExtractor()).Cluster(items);

    private static IEnumerable<long> Members(StoryGroup g) => [g.LeadId, .. g.AlternateIds];

    [Test]
    public void The_default_settings_group_each_pair_into_one_story()
    {
        var (items, pairOf) = Build();

        var groups = Cluster(new StoriesOptions(), items);

        for (var p = 0; p < Pairs.Length; p++)
        {
            var ids = pairOf.Where(kv => kv.Value == p).Select(kv => kv.Key).ToList();
            groups.Should().Contain(g => ids.All(id => Members(g).Contains(id)),
                $"'{Pairs[p][0].Title}' and '{Pairs[p][1].Title}' report the same news");
        }
    }

    [Test]
    public void The_default_settings_never_merge_two_different_stories()
    {
        var (items, pairOf) = Build();

        var groups = Cluster(new StoriesOptions(), items);

        foreach (var g in groups)
        {
            Members(g).Where(pairOf.ContainsKey).Select(id => pairOf[id]).Distinct()
                .Should().HaveCountLessThanOrEqualTo(1, "one story must not swallow another");
        }
    }

    [Test]
    public void The_old_threshold_of_one_half_missed_most_of_these_pairs()
    {
        var (items, pairOf) = Build();

        var groups = Cluster(new StoriesOptions { SimilarityThreshold = 0.5 }, items);

        var grouped = Enumerable.Range(0, Pairs.Length).Count(p =>
        {
            var ids = pairOf.Where(kv => kv.Value == p).Select(kv => kv.Key).ToList();
            return groups.Any(g => ids.All(id => Members(g).Contains(id)));
        });
        grouped.Should().BeLessThan(Pairs.Length / 2 + 1);
    }
}