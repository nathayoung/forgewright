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
        if (string.IsNullOrWhiteSpace(source)) return null;
        var collapsed = Whitespace().Replace(source, " ").Trim();
        return collapsed.Length <= maxLength ? collapsed : collapsed[..maxLength].TrimEnd() + "…";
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
    [GeneratedRegex(@"<(script|style|head)\b[^>]*>.*?</\1\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex HiddenBlocks();
    [GeneratedRegex(@"<[^>]+>")] private static partial Regex Tags();
}
