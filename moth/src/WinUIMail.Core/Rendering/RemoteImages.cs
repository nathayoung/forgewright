using AngleSharp.Dom;
using AngleSharp.Html.Dom;
using AngleSharp.Html.Parser;

namespace WinUIMail.Core.Rendering;

/// <summary>
/// Finds the pictures an HTML mail would load from the sender's server. Only visible ones on secure (https)
/// addresses count: hidden and 1-2 pixel pictures are there to tell the sender the mail was opened.
/// </summary>
public static class RemoteImages
{
    /// <summary>A made-up site that never resolves; Moth answers the Edge engine's requests to it.</summary>
    public const string PlaceholderOrigin = "https://moth-picture.invalid";

    /// <summary>The addresses of the pictures, each once, in the order they appear.</summary>
    public static IReadOnlyList<string> Find(string? html)
    {
        if (string.IsNullOrWhiteSpace(html)) return [];
        using var document = Parse(html);
        return Visible(document).Select(i => i.Url).Distinct(StringComparer.Ordinal).ToList();
    }

    /// <summary>
    /// Points each picture at what <paramref name="source"/> gives for its address (null leaves it alone). Everything
    /// else that is remote keeps its address, for the page's policy (<see cref="HtmlBodyFrame"/>) to block.
    /// </summary>
    public static string Replace(string html, Func<string, string?> source)
    {
        using var document = Parse(html);
        foreach (var (image, url) in Visible(document))
        {
            if (source(url) is not { } replacement) continue;
            image.SetAttribute("src", replacement);
            // Other sizes of the same picture would be picked instead, and blocked.
            image.RemoveAttribute("srcset");
            if (image.ParentElement is { LocalName: "picture" } picture)
            {
                foreach (var other in picture.QuerySelectorAll("source").ToList()) other.Remove();
            }
        }

        return document.DocumentElement.OuterHtml;
    }

    /// <summary>The address, if Moth may load a picture from it: https, without a user name in it. Else null.</summary>
    public static Uri? Loadable(string? address) =>
        Uri.TryCreate(address?.Trim(), UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps && uri.UserInfo.Length == 0
            ? uri
            : null;

    private static IHtmlDocument Parse(string html) =>
        new HtmlParser(new HtmlParserOptions { IsScripting = false }).ParseDocument(html);

    private static List<(IElement Image, string Url)> Visible(IHtmlDocument document)
    {
        var found = new List<(IElement, string)>();
        foreach (var image in document.QuerySelectorAll("img"))
        {
            if (Loadable(image.GetAttribute("src")) is { } uri && MailHtmlConverter.IsVisibleImage(image)) found.Add((image, uri.AbsoluteUri));
        }

        return found;
    }
}
