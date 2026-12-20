using System.Net;
using System.Text.RegularExpressions;
using AngleSharp.Html.Parser;
using Ganss.Xss;
using Microsoft.Extensions.Options;
using RssSmartfeed.Api.Options;

namespace RssSmartfeed.Api.Services.Feeds;

public interface ISummaryProcessor
{
    /// <summary>Normalizes a feed summary according to <see cref="FeedsOptions.SummaryHtml"/>.</summary>
    /// <param name="html">The summary. Treated as HTML unless <paramref name="isPlainText"/> is set.</param>
    (string Summary, bool IsHtml) Process(string? html, bool isPlainText = false);
}

public sealed partial class SummaryProcessor : ISummaryProcessor
{
    private readonly FeedsOptions _options;
    private readonly HtmlSanitizer _htmlSanitizer;

    public SummaryProcessor(IOptions<FeedsOptions> options)
    {
        _options = options.Value;


        // Allow-list for HTML mode. Event handlers, javascript: URLs, forms and scripts are dropped.
        _htmlSanitizer = new HtmlSanitizer(new HtmlSanitizerOptions
        {
            AllowedTags = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "a", "b", "strong", "i", "em", "u", "p", "br", "ul", "ol", "li", "blockquote",
                "code", "pre", "h1", "h2", "h3", "h4", "h5", "h6", "img", "span", "div",
            },
            AllowedAttributes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "href", "src", "alt", "title",
            },
            AllowedSchemes = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "http", "https" },
        });
    }

    public (string Summary, bool IsHtml) Process(string? html, bool isPlainText = false)
    {
        if (string.IsNullOrWhiteSpace(html))
        {
            return ("", _options.SummaryHtml == SummaryHtmlMode.Keep);
        }

        return _options.SummaryHtml == SummaryHtmlMode.Keep
            ? (ToSafeHtml(html, isPlainText), true)
            : (ToText(html, isPlainText), false);
    }

    private string ToText(string html, bool isPlainText)
    {
        var text = isPlainText ? html : HtmlToText(html);
        text = Whitespace().Replace(text, " ").Trim();
        return Truncate(text, _options.SummaryMaxLength);
    }

    /// <summary>Parses the markup and returns its text. Script, style and similar content is dropped.</summary>
    private static string HtmlToText(string html)
    {
        var document = new HtmlParser().ParseDocument(html);
        foreach (var element in document.QuerySelectorAll("script,style,noscript,template,iframe,object"))
        {
            element.Remove();
        }

        return document.Body?.TextContent ?? "";
    }

    private string ToSafeHtml(string html, bool isPlainText)
    {
        if (isPlainText)
        {
            html = WebUtility.HtmlEncode(html);
        }

        var safe = _htmlSanitizer.Sanitize(html).Trim();
        if (safe.Length <= _options.SummaryHtmlMaxLength)
        {
            return safe;
        }

        // Cut the sanitized markup and sanitize again. The parser drops a half-cut tag
        // and closes any open elements, so the result is always well-formed.
        return _htmlSanitizer.Sanitize(safe[.._options.SummaryHtmlMaxLength]).Trim();
    }

    private static string Truncate(string text, int max)
    {
        if (text.Length <= max)
        {
            return text;
        }

        var cut = text.LastIndexOf(' ', max - 1);
        if (cut < max / 2)
        {
            cut = max - 1;
        }

        return text[..cut].TrimEnd() + "…";
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();
}
