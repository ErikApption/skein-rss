using SkeinRss.Services.Stories;

namespace SkeinRss.Tests.Unit;

public class TermExtractorTests
{
    private static readonly LuceneTermExtractor Extractor = new();

    [Test]
    public void English_stop_words_are_removed_and_words_are_stemmed()
    {
        var terms = Extractor.Extract("The central bank raises the interest rates", "", false);

        terms.Title.Should().Equal("central", "bank", "rais", "interest", "rate");
    }

    [Test]
    public void Different_forms_of_a_word_give_the_same_term()
    {
        var a = Extractor.Extract("Banks raised rates", "", false).Title;
        var b = Extractor.Extract("A bank raises its rate", "", false).Title;

        a.Intersect(b).Should().BeEquivalentTo("bank", "rais", "rate");
    }

    [Test]
    public void Headlines_without_stop_words_are_treated_as_english()
    {
        // No stop word to find, so English is assumed and both forms still meet.
        Extractor.Extract("Volcano erupts", "", false).Title.Should().Equal("volcano", "erupt");
        Extractor.Extract("Volcano erupted", "", false).Title.Should().Equal("volcano", "erupt");
    }

    [Test]
    public void German_text_uses_the_german_stop_words_and_stemmer()
    {
        var terms = Extractor.Extract("Erdbeben erschüttert die Küste", "Ein starkes Erdbeben hat die Küste getroffen.", false);

        terms.Title.Should().NotContain("die").And.Contain("erdbeb");
        terms.Summary.Should().NotContain(new[] { "ein", "hat", "die" });
    }

    [Test]
    public void French_and_Spanish_stop_words_are_removed()
    {
        Extractor.Extract("Le président a annoncé de nouvelles mesures", "", false).Title.Should().NotContain(new[] { "le", "de" });
        Extractor.Extract("El presidente anuncia nuevas medidas para la economía", "", false).Title.Should().NotContain(new[] { "el", "la", "para" });
    }

    [Test]
    public void Html_is_stripped_and_entities_are_decoded()
    {
        var terms = Extractor.Extract("Title", "<p>Fish &amp; <b>chips</b> <script>alert(1)</script></p>", true);

        terms.Summary.Should().Contain(new[] { "fish", "chip" });
        terms.Summary.Should().NotContain(new[] { "p", "b", "amp", "script" });
    }

    [Test]
    public void Plain_text_is_not_treated_as_html()
    {
        Extractor.Extract("", "profit < loss and revenue > cost", false).Summary
            .Should().Contain(new[] { "profit", "loss", "revenu", "cost" });
    }

    [Test]
    public void Single_letters_are_dropped_and_numbers_are_kept()
    {
        var terms = Extractor.Extract("Rates hit 5 percent in Q3 2026", "", false).Title;

        terms.Should().Contain(new[] { "q3", "2026", "percent" });
        terms.Should().NotContain("5");
    }

    [TestCase("")]
    [TestCase("   ")]
    public void Empty_text_gives_no_terms(string text)
    {
        var terms = Extractor.Extract(text, text, false);

        terms.Title.Should().BeEmpty();
        terms.Summary.Should().BeEmpty();
    }

    [Test]
    public void Text_in_other_scripts_is_tokenized()
    {
        // Chinese and Japanese have no spaces: pairs of characters become the terms.
        Extractor.Extract("日本銀行が金利を引き上げ", "", false).Title.Should().Contain(new[] { "日本", "本銀", "銀行", "金利" });
        var russian = Extractor.Extract("Центральный банк повысил ставку на фоне роста цен", "", false).Title;
        russian.Should().Contain("банк").And.NotContain("на");
    }

    [Test]
    public void The_extractor_can_be_shared_between_threads()
    {
        var expected = Extractor.Extract("Central bank raises interest rates", "Rates raised by central bank.", false);

        Parallel.For(0, 200, _ =>
        {
            var terms = Extractor.Extract("Central bank raises interest rates", "Rates raised by central bank.", false);
            terms.Title.Should().Equal(expected.Title);
            terms.Summary.Should().Equal(expected.Summary);
        });
    }
}
