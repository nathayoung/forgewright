using System.Text.RegularExpressions;
using MimeKit;

namespace WinUIMail.Core.Rendering;

/// <summary>
/// Pictures pasted into an email (a signature logo, a screenshot) travel as hidden attachments
/// that the HTML points to with "cid:" links. When a message is downloaded, this copies those
/// pictures into the HTML itself (as data: links), so the saved body shows them on its own:
/// in the reading pane and in "Open in browser".
/// </summary>
public static partial class InlineImages
{
    /// <summary>Pictures bigger than this stay out; the message is still readable without them.</summary>
    public const int MaxImageBytes = 5 * 1024 * 1024;

    /// <summary>All embedded pictures together stay under this.</summary>
    public const int MaxTotalBytes = 20 * 1024 * 1024;

    public static string? Embed(string? html, IEnumerable<MimeEntity> bodyParts)
    {
        if (string.IsNullOrEmpty(html) || html.IndexOf("cid:", StringComparison.OrdinalIgnoreCase) < 0) return html;

        var images = new Dictionary<string, MimePart>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in bodyParts.OfType<MimePart>())
        {
            if (part.ContentId is { Length: > 0 } id && part.ContentType.MediaType.Equals("image", StringComparison.OrdinalIgnoreCase))
                images.TryAdd(id, part);
        }
        if (images.Count == 0) return html;

        var total = 0L;
        var cache = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        return CidLink().Replace(html, match =>
        {
            var id = Uri.UnescapeDataString(match.Groups["id"].Value).Trim('<', '>');
            if (!cache.TryGetValue(id, out var dataUri))
            {
                dataUri = null;
                if (images.TryGetValue(id, out var part) && part.Content is not null)
                {
                    using var buffer = new MemoryStream();
                    part.Content.DecodeTo(buffer);
                    if (buffer.Length <= MaxImageBytes && total + buffer.Length <= MaxTotalBytes)
                    {
                        total += buffer.Length;
                        dataUri = $"data:{part.ContentType.MimeType};base64,{Convert.ToBase64String(buffer.GetBuffer(), 0, (int)buffer.Length)}";
                    }
                }
                cache[id] = dataUri;
            }
            return dataUri ?? match.Value;
        });
    }

    [GeneratedRegex(@"cid:(?<id>[^""'\s>)]+)", RegexOptions.IgnoreCase)]
    private static partial Regex CidLink();
}
