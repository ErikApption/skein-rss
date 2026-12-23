using System.Text;
using Lucene.Net.Analysis;
using Lucene.Net.Analysis.Cjk;
using Lucene.Net.Analysis.CharFilters;
using Lucene.Net.Analysis.De;
using Lucene.Net.Analysis.En;
using Lucene.Net.Analysis.Es;
using Lucene.Net.Analysis.Fr;
using Lucene.Net.Analysis.It;
using Lucene.Net.Analysis.Nl;
using Lucene.Net.Analysis.Pt;
using Lucene.Net.Analysis.Ru;
using Lucene.Net.Analysis.Standard;
using Lucene.Net.Analysis.TokenAttributes;
using Lucene.Net.Analysis.Util;
using Lucene.Net.Util;

namespace SkeinRss.Services.Stories;

/// <summary>The meaningful words of one feed item: stop words removed, words reduced to their stems.</summary>
public sealed record ItemTerms(IReadOnlyList<string> Title, IReadOnlyList<string> Summary);

/// <summary>Turns the text of a feed item into the terms used to compare stories.</summary>
public interface ITermExtractor
{
    ItemTerms Extract(string title, string summary, bool summaryIsHtml);
}

/// <summary>
/// Uses the Lucene.NET analyzers for tokenizing (Unicode text segmentation), stop words and stemming.
/// The language of each item is guessed by counting how many of its words are stop words of each supported
/// language, then that language's analyzer is used. When no stop word is found, English is assumed, so the same
/// headline words are always reduced the same way. Chinese, Japanese and Korean text, which has no spaces
/// between words, is split into pairs of characters.
/// </summary>
public sealed class LuceneTermExtractor : ITermExtractor, IDisposable
{
    private const LuceneVersion Version = LuceneVersion.LUCENE_48;
    private const int MinTermLength = 2;

    /// <summary>The first entry is the default.</summary>
    private readonly (Analyzer Analyzer, CharArraySet StopWords)[] _languages =
    [
        (new EnglishAnalyzer(Version), EnglishAnalyzer.DefaultStopSet),
        (new GermanAnalyzer(Version), GermanAnalyzer.DefaultStopSet),
        (new FrenchAnalyzer(Version), FrenchAnalyzer.DefaultStopSet),
        (new SpanishAnalyzer(Version), SpanishAnalyzer.DefaultStopSet),
        (new ItalianAnalyzer(Version), ItalianAnalyzer.DefaultStopSet),
        (new PortugueseAnalyzer(Version), PortugueseAnalyzer.DefaultStopSet),
        (new DutchAnalyzer(Version), DutchAnalyzer.DefaultStopSet),
        (new RussianAnalyzer(Version), RussianAnalyzer.DefaultStopSet),
    ];

    private readonly Analyzer _cjk = new CJKAnalyzer(Version);

    /// <summary>Tokenizes and lowercases only. Used to find the words to look up in the stop word lists.</summary>
    private readonly Analyzer _plain = new StandardAnalyzer(Version, CharArraySet.Empty);

    public ItemTerms Extract(string title, string summary, bool summaryIsHtml)
    {
        title ??= "";
        summary = summaryIsHtml ? StripHtml(summary ?? "") : summary ?? "";

        var text = title + " " + summary;
        var analyzer = IsMostlyCjk(text) ? _cjk : Choose(Run(_plain, text));
        return new ItemTerms(Run(analyzer, title), Run(analyzer, summary));
    }

    private static bool IsMostlyCjk(string text)
    {
        int cjk = 0, letters = 0;
        foreach (var c in text)
        {
            if (!char.IsLetter(c))
            {
                continue;
            }

            letters++;

            // Kana, ideographs, hangul.
            if (c is (>= '\u3040' and <= '\u30FF') or (>= '\u3400' and <= '\u9FFF') or (>= '\uAC00' and <= '\uD7AF'))
            {
                cjk++;
            }
        }

        return cjk > 0 && cjk * 3 >= letters;
    }

    private Analyzer Choose(IReadOnlyList<string> words)
    {
        var best = _languages[0].Analyzer;
        var bestHits = 0;
        foreach (var (analyzer, stopWords) in _languages)
        {
            var hits = words.Count(stopWords.Contains);

            // The first language wins a tie, which makes English the default.
            if (hits > bestHits)
            {
                best = analyzer;
                bestHits = hits;
            }
        }

        return best;
    }

    private static List<string> Run(Analyzer analyzer, string text)
    {
        var terms = new List<string>();
        if (string.IsNullOrWhiteSpace(text))
        {
            return terms;
        }

        using var stream = analyzer.GetTokenStream("text", new StringReader(text));
        var term = stream.AddAttribute<ICharTermAttribute>();
        stream.Reset();
        while (stream.IncrementToken())
        {
            var value = term.ToString();
            if (value.Length >= MinTermLength)
            {
                terms.Add(value);
            }
        }

        stream.End();
        return terms;
    }

    /// <summary>Removes tags and decodes entities.</summary>
    private static string StripHtml(string html)
    {
        using var reader = new HTMLStripCharFilter(new StringReader(html));

        // Lucene readers signal the end with -1, which TextReader.ReadToEnd does not accept, so read by hand.
        var text = new StringBuilder(html.Length);
        var buffer = new char[1024];
        int count;
        while ((count = reader.Read(buffer, 0, buffer.Length)) > 0)
        {
            text.Append(buffer, 0, count);
        }

        return text.ToString();
    }

    public void Dispose()
    {
        foreach (var (analyzer, _) in _languages)
        {
            analyzer.Dispose();
        }

        _cjk.Dispose();
        _plain.Dispose();
    }
}
