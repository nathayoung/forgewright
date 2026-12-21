namespace WinUIMail.Core.Rendering;

/// <summary>
/// Prepares an HTML mail body for "Open in browser", printing, and the optional WebView2 reading pane
/// (Moth normally draws mail natively, see <see cref="MailHtmlConverter"/>). A Content-Security-Policy is put in
/// front of the message so nothing outside the message itself can load: no scripts, no remote
/// images (which senders use to track opens), no remote fonts or frames. Inline styles and
/// embedded (data:) images still show.
/// </summary>
public static class HtmlBodyFrame
{
    public const string ContentSecurityPolicy =
        "default-src 'none'; img-src data: cid:; style-src 'unsafe-inline'; font-src data:";

    private const string Head = HeadStart + ContentSecurityPolicy + HeadEnd;

    // Pictures the person allowed point at Moth's made-up site (RemoteImages), never at the sender's.
    private const string PicturesHead = HeadStart +
        "default-src 'none'; img-src data: cid: " + RemoteImages.PlaceholderOrigin + "; style-src 'unsafe-inline'; font-src data:" + HeadEnd;

    private const string HeadStart =
        "<!DOCTYPE html><meta charset=\"utf-8\">" +
        "<meta http-equiv=\"Content-Security-Policy\" content=\"";

    private const string HeadEnd = "\">" +
        "<meta name=\"color-scheme\" content=\"light\">" +
        "<style>html{font-family:'Segoe UI Variable Text','Segoe UI',sans-serif;font-size:14px}" +
        "body{margin:0;padding:0 4px;overflow-wrap:anywhere}img{max-width:100%;height:auto}</style>";

    /// <summary>
    /// Returns the body with the policy in front. A policy added by the message itself can only
    /// tighten it, never loosen it, because browsers enforce every policy on the page.
    /// </summary>
    public static string Wrap(string html) => Head + StripDoctype(html);

    /// <summary>
    /// Like <see cref="Wrap(string)"/>, scaled for the reading text size (1.0 = normal). Used by the WebView2
    /// reading pane; the scale is a CSS zoom, so text the sender sized in pixels grows too.
    /// <paramref name="pictures"/> lets the pictures through that <see cref="RemoteImages"/> pointed at Moth.
    /// </summary>
    public static string Wrap(string html, double scale, bool pictures = false)
    {
        var head = pictures ? PicturesHead : Head;
        if (Math.Abs(scale - 1.0) < 0.001) return head + StripDoctype(html);
        var zoom = Math.Clamp(scale, 0.5, 3.0).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
        return head + "<style>html{zoom:" + zoom + "}</style>" + StripDoctype(html);
    }

    // The only script a print page may run (allowed by its hash, so scripts in the message itself stay blocked).
    private const string PrintScript = "window.addEventListener('load',function(){window.print();});";

    /// <summary>
    /// A page for printing one message: a heading with its subject, sender, recipients and date, then the body
    /// (HTML, or plain text when <paramref name="html"/> is null). It opens the browser's print dialog when it loads.
    /// </summary>
    public static string ForPrint(string subject, IEnumerable<(string Label, string Value)> header, string? html, string? text)
    {
        var hash = Convert.ToBase64String(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(PrintScript)));
        var policy = ContentSecurityPolicy + $"; script-src 'sha256-{hash}'";
        var sb = new System.Text.StringBuilder();
        sb.Append("<!DOCTYPE html><meta charset=\"utf-8\">");
        sb.Append("<meta http-equiv=\"Content-Security-Policy\" content=\"").Append(policy).Append("\">");
        sb.Append("<meta name=\"color-scheme\" content=\"light\">");
        sb.Append("<title>").Append(Escape(subject)).Append("</title>");
        sb.Append("<style>html{font-family:'Segoe UI Variable Text','Segoe UI',sans-serif;font-size:14px}")
          .Append("body{margin:0 8px;overflow-wrap:anywhere}img{max-width:100%;height:auto}")
          .Append(".moth-head{border-bottom:1px solid #999;margin-bottom:16px;padding-bottom:8px}")
          .Append(".moth-head h1{font-size:20px;margin:8px 0}.moth-head td{padding:1px 8px 1px 0;vertical-align:top}")
          .Append(".moth-head td:first-child{color:#555}pre{white-space:pre-wrap;font-family:inherit}</style>");
        sb.Append("<script>").Append(PrintScript).Append("</script>");
        sb.Append("<div class=\"moth-head\"><h1>").Append(Escape(subject)).Append("</h1><table>");
        foreach (var (label, value) in header)
        {
            if (string.IsNullOrWhiteSpace(value)) continue;
            sb.Append("<tr><td>").Append(Escape(label)).Append("</td><td>").Append(Escape(value)).Append("</td></tr>");
        }
        sb.Append("</table></div>");
        if (html is not null) sb.Append("<div>").Append(StripDoctype(html)).Append("</div>");
        else sb.Append("<pre>").Append(Escape(text ?? "")).Append("</pre>");
        return sb.ToString();
    }

    private static string Escape(string text) => System.Net.WebUtility.HtmlEncode(text);

    private static string StripDoctype(string html)
    {
        var s = html.TrimStart();
        if (!s.StartsWith("<!DOCTYPE", StringComparison.OrdinalIgnoreCase)) return html;
        var end = s.IndexOf('>');
        return end < 0 ? html : s[(end + 1)..];
    }
}
