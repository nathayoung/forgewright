using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace WinUIMail.Core.Sync;

/// <summary>Builds the one-line preview shown under a message's subject.</summary>
public static partial class Previews
{
    public static string? Make(string? text, string? html, int maxLength = 200)
    {
        var source = !string.IsNullOrWhiteSpace(text) ? StripQuotes(text) : HtmlToText(html);
        var collapsed = Clean(source);
        if (collapsed.Length == 0) return null;
        return collapsed.Length <= maxLength ? collapsed : collapsed[..maxLength].TrimEnd() + "…";
    }

    /// <summary>
    /// Tidies a preview for display: turns HTML codes such as "&amp;#8203;" or "&amp;nbsp;" into the
    /// characters they stand for (some senders put them in the plain-text part too), drops
    /// invisible characters that newsletters use as padding, and collapses whitespace.
    /// Also used on previews saved before this cleanup existed.
    /// </summary>
    public static string Clean(string? preview)
    {
        if (string.IsNullOrEmpty(preview)) return string.Empty;
        var decoded = preview.Contains('&') ? WebUtility.HtmlDecode(preview) : preview;
        var visible = Invisible().Replace(decoded, "");
        return Whitespace().Replace(visible, " ").Trim();
    }

    private static string StripQuotes(string text)
    {
        var sb = new StringBuilder();
        foreach (var line in text.Split('\n'))
            if (!line.TrimStart().StartsWith('>')) sb.Append(line).Append(' ');
        return sb.ToString();
    }

    private static string? HtmlToText(string? html)
    {
        if (string.IsNullOrWhiteSpace(html)) return null;
        var noBlocks = HiddenBlocks().Replace(html, " ");
        var noTags = Tags().Replace(noBlocks, " ");
        return WebUtility.HtmlDecode(noTags);
    }

    [GeneratedRegex(@"\s+")] private static partial Regex Whitespace();
    // Zero-width spaces and joiners, soft hyphens, the combining grapheme joiner, word joiner, BOM.
    [GeneratedRegex("[\u200B-\u200D\u00AD\u034F\u2060\uFEFF]")] private static partial Regex Invisible();
    [GeneratedRegex(@"<(script|style|head)\b[^>]*>.*?</\1\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex HiddenBlocks();
    [GeneratedRegex(@"<[^>]+>")] private static partial Regex Tags();
}
