namespace WinUIMail.Core.Rendering;

/// <summary>
/// Prepares an HTML mail body for "Open in browser" (Moth itself draws mail natively, see
/// <see cref="MailHtmlConverter"/>). A Content-Security-Policy is put in
/// front of the message so nothing outside the message itself can load: no scripts, no remote
/// images (which senders use to track opens), no remote fonts or frames. Inline styles and
/// embedded (data:) images still show.
/// </summary>
public static class HtmlBodyFrame
{
    public const string ContentSecurityPolicy =
        "default-src 'none'; img-src data: cid:; style-src 'unsafe-inline'; font-src data:";

    private const string Head =
        "<!DOCTYPE html><meta charset=\"utf-8\">" +
        "<meta http-equiv=\"Content-Security-Policy\" content=\"" + ContentSecurityPolicy + "\">" +
        "<meta name=\"color-scheme\" content=\"light\">" +
        "<style>html{font-family:'Segoe UI Variable Text','Segoe UI',sans-serif;font-size:14px}" +
        "body{margin:0;padding:0 4px;overflow-wrap:anywhere}img{max-width:100%;height:auto}</style>";

    /// <summary>
    /// Returns the body with the policy in front. A policy added by the message itself can only
    /// tighten it, never loosen it, because browsers enforce every policy on the page.
    /// </summary>
    public static string Wrap(string html) => Head + StripDoctype(html);

    private static string StripDoctype(string html)
    {
        var s = html.TrimStart();
        if (!s.StartsWith("<!DOCTYPE", StringComparison.OrdinalIgnoreCase)) return html;
        var end = s.IndexOf('>');
        return end < 0 ? html : s[(end + 1)..];
    }
}
