#nullable enable
using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Net;
using System.Text.RegularExpressions;
using Wino.Tuval.Dom;
using Wino.Tuval.Extraction;
using Wino.Tuval.Html;
using Wino.Tuval.Primitives;

namespace Wino.Services.Extensions;

/// <summary>Text from HTML strings (notes, signatures, templates, server messages) through the renderer's content layer.</summary>
public static partial class MailHtmlText
{
    private static readonly MailTextTools TextTools = new();

    private static readonly FrozenSet<string> FormattingTags = FrozenSet.Create(StringComparer.OrdinalIgnoreCase,
        "b", "strong", "i", "em", "u", "s", "strike", "a", "img", "table", "font", "ul", "ol", "li",
        "h1", "h2", "h3", "h4", "h5", "h6", "blockquote", "pre", "code", "sup", "sub", "hr");

    private static readonly FrozenSet<string> UrlAttributes = FrozenSet.Create(StringComparer.OrdinalIgnoreCase,
        "href", "src", "background", "poster", "action", "formaction", "cite", "longdesc", "lowsrc", "dynsrc", "data",
        "usemap", "codebase", "archive", "ping", "manifest", "icon", "profile", "itemtype");

    /// <summary>Lines per block with blank lines around paragraphs, list markers and link addresses kept.</summary>
    public static string ToPlainText(string? html)
        => string.IsNullOrWhiteSpace(html) ? string.Empty : TextTools.HtmlToPlainText(html);

    /// <summary>The visible text on one line, as the mail list previews it.</summary>
    public static string ToPreviewText(string? html, int maxLength = 0)
        => string.IsNullOrWhiteSpace(html) ? string.Empty : TextTools.GetPreviewText(HtmlMailContent.FromHtml(html), maxLength);

    /// <summary>The visible text with a line per block.</summary>
    public static string ToReadableText(string? html)
        => string.IsNullOrWhiteSpace(html) ? string.Empty : TextTools.GetReadableText(HtmlMailContent.FromHtml(html));

    /// <summary>Whether the HTML uses formatting that plain text cannot keep: emphasis, links, images, lists, tables or headings.</summary>
    public static bool HasFormatting(string? html)
    {
        if (string.IsNullOrWhiteSpace(html) || !html.Contains('<'))
            return false;

        var document = HtmlParser.ParseDocument(html);
        foreach (var element in TreeOrder.Descendants(document))
        {
            if (FormattingTags.Contains(document.Atoms.GetString(element.LocalName)))
                return true;
        }

        return false;
    }

    /// <summary>Every address the HTML links to or loads: URL attributes, srcset entries and CSS url() and @import.</summary>
    public static HashSet<string> GetReferencedUrls(string? html)
    {
        var urls = new HashSet<string>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(html))
            return urls;

        var document = HtmlParser.ParseDocument(html);
        foreach (var element in TreeOrder.Descendants(document))
        {
            for (var i = 0; i < element.AttributeCount; i++)
            {
                var attribute = element.GetAttributeAt(i);
                var name = document.Atoms.GetString(attribute.Name);
                if (string.IsNullOrWhiteSpace(attribute.Value))
                    continue;

                if (name.EndsWith("srcset", StringComparison.OrdinalIgnoreCase))
                {
                    foreach (var candidate in attribute.Value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                        urls.Add(candidate.Split(' ', 2)[0]);
                }
                else if (UrlAttributes.Contains(name) || name.EndsWith(":href", StringComparison.OrdinalIgnoreCase))
                {
                    urls.Add(attribute.Value.Trim());
                }
            }
        }

        // The raw text covers style attributes and style elements alike.
        foreach (Match match in CssUrl().Matches(html))
            urls.Add(WebUtility.HtmlDecode(match.Groups["url"].Value).Trim());

        return urls;
    }

    [GeneratedRegex(@"url\(\s*(?:""(?<url>[^""]*)""|'(?<url>[^']*)'|&quot;(?<url>.*?)&quot;|&#39;(?<url>.*?)&#39;|(?<url>[^)]*))\s*\)|@import\s+(?:""(?<url>[^""]*)""|'(?<url>[^']*)'|&quot;(?<url>.*?)&quot;)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CssUrl();
}
