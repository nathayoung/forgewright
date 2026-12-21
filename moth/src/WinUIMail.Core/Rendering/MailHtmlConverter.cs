using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;

namespace WinUIMail.Core.Rendering;

/// <summary>
/// Turns an email's HTML into a <see cref="MailDocument"/> that the app draws with native
/// controls, so no web browser engine is needed to read mail.
/// <para>
/// What is kept: paragraphs, headings, bold/italic/underline/strikethrough, fixed-width text,
/// links (http, https and mailto only), lists, quotes, horizontal lines, centering, data tables,
/// and embedded images. What is dropped on purpose: scripts, styles, forms, hidden text,
/// colors and fonts (the app's theme is used instead), and remote images unless the person allowed them (only their
/// description shows, so senders can't tell you opened the mail). Tables used for page layout,
/// which most newsletters are built from, are unpacked into their contents, one under the other.
/// </para>
/// </summary>
public sealed partial class MailHtmlConverter
{
    /// <summary>Stops after this many blocks; the rest can be read with "Open in browser".</summary>
    public const int MaxBlocks = 3000;

    /// <summary>Largest embedded image shown, in bytes.</summary>
    public const int MaxImageBytes = 8 * 1024 * 1024;

    private static readonly HashSet<string> Skipped = new(StringComparer.OrdinalIgnoreCase)
    {
        "head", "title", "style", "script", "noscript", "template", "meta", "link", "base",
        "object", "embed", "iframe", "frame", "frameset", "applet", "audio", "video", "canvas",
        "svg", "math", "map", "area", "input", "select", "textarea", "option", "datalist", "button",
    };

    private static readonly HashSet<string> Blocks = new(StringComparer.OrdinalIgnoreCase)
    {
        "p", "div", "center", "section", "article", "header", "footer", "main", "nav", "aside",
        "address", "figure", "figcaption", "form", "fieldset", "legend", "details", "summary",
        "dl", "dt", "dd", "body", "html", "caption", "tr", "td", "th", "thead", "tbody", "tfoot",
    };

    private readonly Budget _budget;
    private readonly bool _showRemoteImages;
    private readonly List<MailBlock> _blocks = [];
    private List<MailInline> _inlines = [];
    private Context _paragraphContext;
    private bool _pendingSpace;
    private (LinkScope Scope, MailLink Link)? _openLink;
    private string? _pendingMarker;

    private MailHtmlConverter(Budget budget, bool showRemoteImages)
    {
        _budget = budget;
        _showRemoteImages = showRemoteImages;
    }

    /// <summary>Converts an HTML mail body. Never throws on bad HTML: browsers' own parsing rules are used.</summary>
    /// <param name="html">The mail body.</param>
    /// <param name="showRemoteImages">Keeps remote images that have no description, because they will be shown.</param>
    public static MailDocument Convert(string? html, bool showRemoteImages = false)
    {
        if (string.IsNullOrWhiteSpace(html)) return MailDocument.Empty;

        var parser = new HtmlParser(new HtmlParserOptions { IsScripting = false });
        using var document = parser.ParseDocument(html);
        var converter = new MailHtmlConverter(new Budget(), showRemoteImages);
        if (document.Body is { } body) converter.WalkChildren(body, Context.Root);
        converter.Flush(spaceAfter: false);
        return new MailDocument(converter._blocks, converter._budget.Exhausted);
    }

    // ------------------------------------------------------------------ walking

    private void WalkChildren(INode parent, Context ctx)
    {
        foreach (var child in parent.ChildNodes)
        {
            if (_budget.Exhausted) return;
            switch (child)
            {
                case IText text:
                    AppendText(text.Data, ctx);
                    break;
                case IElement element:
                    WalkElement(element, ctx);
                    break;
            }
        }
    }

    private void WalkElement(IElement el, Context ctx)
    {
        var tag = el.LocalName;
        if (Skipped.Contains(tag) || el.HasAttribute("hidden")) return;

        var style = Css.Parse(el.GetAttribute("style"));
        if (Css.IsHidden(style)) return;

        ctx = ApplyInlineStyle(ctx, tag, style);
        ctx = ApplyAlignment(ctx, el, style);

        switch (tag)
        {
            case "br":
                AppendInline(MailLineBreak.Instance, ctx);
                return;

            case "hr":
                Flush(spaceAfter: false);
                AddBlock(new MailRule(ctx.Indent));
                return;

            case "img":
                AppendImage(el, style, ctx);
                return;

            case "a":
                var target = SafeLink(el.GetAttribute("href"));
                WalkChildren(el, target is null ? ctx : ctx with { Link = new LinkScope(target) });
                return;

            case "h1" or "h2" or "h3" or "h4" or "h5" or "h6":
                Flush(spaceAfter: false);
                WalkChildren(el, ctx with { Heading = tag[1] - '0' });
                Flush(spaceAfter: true);
                return;

            case "p":
                Flush(spaceAfter: false);
                WalkChildren(el, ctx);
                Flush(spaceAfter: true);
                return;

            case "pre":
                Flush(spaceAfter: false);
                WalkChildren(el, ctx with { Pre = true, Style = ctx.Style | MailTextStyle.Monospace });
                Flush(spaceAfter: true);
                return;

            case "blockquote":
                Flush(spaceAfter: false);
                WalkChildren(el, ctx with { Quote = ctx.Quote + 1 });
                Flush(spaceAfter: false);
                GapAfterLast();
                return;

            case "ul" or "ol" or "menu" or "dir":
                WalkList(el, ctx, ordered: tag == "ol");
                return;

            case "li":
                // A list item outside a list: treat it as a bulleted line.
                WalkListItem(el, ctx with { Indent = ctx.Indent + 1 }, "•");
                return;

            case "dd":
                Flush(spaceAfter: false);
                WalkChildren(el, ctx with { Indent = ctx.Indent + 1 });
                Flush(spaceAfter: false);
                return;

            case "table":
                WalkTable(el, ctx);
                return;
        }

        if (Blocks.Contains(tag) || Css.IsBlock(style))
        {
            Flush(spaceAfter: false);
            WalkChildren(el, ctx);
            Flush(spaceAfter: false);
        }
        else
        {
            WalkChildren(el, ctx);
        }
    }

    private void WalkList(IElement list, Context ctx, bool ordered)
    {
        Flush(spaceAfter: false);
        var inner = ctx with { Indent = ctx.Indent + 1 };
        var number = ordered && int.TryParse(list.GetAttribute("start"), out var start) ? start : 1;
        foreach (var child in list.ChildNodes)
        {
            if (_budget.Exhausted) return;
            if (child is IElement { LocalName: "li" } li)
            {
                if (Css.IsHidden(Css.Parse(li.GetAttribute("style")))) continue;
                WalkListItem(li, inner, ordered ? $"{number++}." : "•");
            }
            else if (child is IElement other)
            {
                WalkElement(other, inner);
            }
            else if (child is IText text)
            {
                AppendText(text.Data, inner);
            }
        }
        Flush(spaceAfter: false);
        GapAfterLast();
    }

    private void WalkListItem(IElement li, Context ctx, string marker)
    {
        Flush(spaceAfter: false);
        _pendingMarker = marker;
        WalkChildren(li, ctx);
        Flush(spaceAfter: false);
        _pendingMarker = null;
    }

    private void WalkTable(IElement table, Context ctx)
    {
        Flush(spaceAfter: false);
        var rows = Rows(table).ToList();
        if (!IsDataTable(table, rows))
        {
            WalkLayoutTable(table, ctx);
            return;
        }

        var tableRows = new List<MailTableRow>();
        foreach (var row in rows)
        {
            var cells = new List<MailTableCell>();
            foreach (var cell in Cells(row))
            {
                var inner = new MailHtmlConverter(_budget, _showRemoteImages);
                var header = cell.LocalName == "th";
                var cellCtx = Context.Root with { Style = header ? MailTextStyle.Bold : MailTextStyle.None };
                inner.WalkChildren(cell, ApplyAlignment(cellCtx, cell, Css.Parse(cell.GetAttribute("style"))));
                inner.Flush(spaceAfter: false);
                var span = int.TryParse(cell.GetAttribute("colspan"), out var s) ? Math.Clamp(s, 1, 50) : 1;
                cells.Add(new MailTableCell(inner._blocks, span, header));
            }
            if (cells.Count > 0) tableRows.Add(new MailTableRow(cells));
        }
        if (tableRows.Count > 0) AddBlock(new MailTable(tableRows, ctx.Indent));
    }

    /// <summary>
    /// A layout table: shows each cell's contents one under the other. Anything else inside is shown too: past 512
    /// levels the parser stops nesting and leaves the rest of the message as loose tables and text in the last one.
    /// </summary>
    private void WalkLayoutTable(IElement part, Context ctx)
    {
        foreach (var child in part.ChildNodes)
        {
            if (_budget.Exhausted) return;
            if (child is IText text)
            {
                if (!string.IsNullOrWhiteSpace(text.Data)) AppendText(text.Data, ctx);
                continue;
            }

            if (child is not IElement el) continue;
            switch (el.LocalName)
            {
                case "col" or "colgroup":
                    continue;
                case "tr" or "thead" or "tbody" or "tfoot":
                    if (!Css.IsHidden(Css.Parse(el.GetAttribute("style")))) WalkLayoutTable(el, ctx);
                    continue;
                case "td" or "th":
                    var style = Css.Parse(el.GetAttribute("style"));
                    if (Css.IsHidden(style)) continue;
                    Flush(spaceAfter: false);
                    WalkChildren(el, ApplyAlignment(ctx, el, style));
                    Flush(spaceAfter: false);
                    continue;
                default:
                    WalkElement(el, ctx);
                    continue;
            }
        }
    }

    /// <summary>
    /// Most tables in email only arrange the page. A table is shown as a grid only when it looks
    /// like real data: no tables inside it, at least two rows with two or more filled cells, and
    /// visible borders or header cells.
    /// </summary>
    private static bool IsDataTable(IElement table, List<IElement> rows)
    {
        var role = table.GetAttribute("role");
        if (role is not null && (role.Equals("presentation", StringComparison.OrdinalIgnoreCase) || role.Equals("none", StringComparison.OrdinalIgnoreCase)))
            return false;
        if (table.QuerySelector("table") is not null) return false;

        var filledRows = rows.Count(r => Cells(r).Count(c => !string.IsNullOrWhiteSpace(c.TextContent)) >= 2);
        if (filledRows < 2) return false;

        if (table.QuerySelector("th") is not null) return true;
        if (int.TryParse(table.GetAttribute("border"), out var border) && border > 0) return true;
        return rows.SelectMany(Cells).Any(c => Css.HasBorder(Css.Parse(c.GetAttribute("style"))));
    }

    private static IEnumerable<IElement> Rows(IElement table)
    {
        foreach (var child in table.Children)
        {
            switch (child.LocalName)
            {
                case "tr":
                    yield return child;
                    break;
                case "thead" or "tbody" or "tfoot":
                    foreach (var tr in child.Children.Where(c => c.LocalName == "tr")) yield return tr;
                    break;
            }
        }
    }

    private static IEnumerable<IElement> Cells(IElement row) =>
        row.Children.Where(c => c.LocalName is "td" or "th");

    // ------------------------------------------------------------------ styles

    private static Context ApplyInlineStyle(Context ctx, string tag, Dictionary<string, string> style)
    {
        var s = ctx.Style;
        switch (tag)
        {
            case "b" or "strong" or "th" or "dt": s |= MailTextStyle.Bold; break;
            case "i" or "em" or "cite" or "var" or "dfn": s |= MailTextStyle.Italic; break;
            case "u" or "ins": s |= MailTextStyle.Underline; break;
            case "s" or "strike" or "del": s |= MailTextStyle.Strikethrough; break;
            case "code" or "tt" or "kbd" or "samp": s |= MailTextStyle.Monospace; break;
        }

        if (style.TryGetValue("font-weight", out var weight))
        {
            if (weight is "bold" or "bolder" || (int.TryParse(weight, out var w) && w >= 600)) s |= MailTextStyle.Bold;
            else if (weight is "normal" or "lighter" || (int.TryParse(weight, out var n) && n < 600)) s &= ~MailTextStyle.Bold;
        }
        if (style.TryGetValue("font-style", out var fontStyle))
        {
            if (fontStyle is "italic" or "oblique") s |= MailTextStyle.Italic;
            else if (fontStyle == "normal") s &= ~MailTextStyle.Italic;
        }
        if (style.TryGetValue("text-decoration", out var deco) || style.TryGetValue("text-decoration-line", out deco))
        {
            if (deco.Contains("underline")) s |= MailTextStyle.Underline;
            if (deco.Contains("line-through")) s |= MailTextStyle.Strikethrough;
            if (deco.Contains("none")) s &= ~(MailTextStyle.Underline | MailTextStyle.Strikethrough);
        }
        if (style.TryGetValue("font-family", out var family) &&
            (family.Contains("monospace") || family.Contains("courier") || family.Contains("consolas")))
        {
            s |= MailTextStyle.Monospace;
        }

        var pre = ctx.Pre;
        if (style.TryGetValue("white-space", out var ws)) pre = ws.StartsWith("pre", StringComparison.Ordinal);

        return ctx with { Style = s, Pre = pre };
    }

    private static Context ApplyAlignment(Context ctx, IElement el, Dictionary<string, string> style)
    {
        if (el.LocalName == "center") return ctx with { Alignment = MailAlignment.Center };
        var value = style.TryGetValue("text-align", out var a) ? a : el.GetAttribute("align")?.ToLowerInvariant();
        return value switch
        {
            "center" or "middle" => ctx with { Alignment = MailAlignment.Center },
            "right" or "end" => ctx with { Alignment = MailAlignment.Right },
            "left" or "start" or "justify" => ctx with { Alignment = MailAlignment.Left },
            _ => ctx,
        };
    }

    // ------------------------------------------------------------------ inlines

    private void AppendText(string raw, Context ctx)
    {
        var text = Invisible().Replace(raw, "");
        if (text.Length == 0) return;

        if (ctx.Pre)
        {
            var lines = text.Replace("\r\n", "\n").Split('\n');
            for (var i = 0; i < lines.Length; i++)
            {
                if (i > 0) AppendInline(MailLineBreak.Instance, ctx);
                if (lines[i].Length > 0) AppendInline(new MailText(lines[i], ctx.Style), ctx);
            }
            return;
        }

        var collapsed = Whitespace().Replace(text, " ");
        if (collapsed == " ")
        {
            if (HasInlineContent()) _pendingSpace = true;
            return;
        }

        if (collapsed[0] == ' ' && HasInlineContent()) _pendingSpace = true;
        var trailing = collapsed[^1] == ' ';
        AppendInline(new MailText(collapsed.Trim(' '), ctx.Style), ctx);
        if (trailing) _pendingSpace = true;
    }

    /// <summary>False for tracking pixels, spacers, and pictures in a hidden or skipped part of the message.</summary>
    internal static bool IsVisibleImage(IElement img)
    {
        var style = Css.Parse(img.GetAttribute("style"));
        if ((Css.Pixels(style, "width") ?? ParsePixels(img.GetAttribute("width"))) is <= 2) return false;
        if ((Css.Pixels(style, "height") ?? ParsePixels(img.GetAttribute("height"))) is <= 2) return false;
        for (IElement? el = img; el is not null; el = el.ParentElement)
        {
            if (Skipped.Contains(el.LocalName) || el.HasAttribute("hidden") || Css.IsHidden(Css.Parse(el.GetAttribute("style")))) return false;
        }

        return true;
    }

    private void AppendImage(IElement img, Dictionary<string, string> style, Context ctx)
    {
        var width = Css.Pixels(style, "width") ?? ParsePixels(img.GetAttribute("width"));
        var height = Css.Pixels(style, "height") ?? ParsePixels(img.GetAttribute("height"));
        if (width is <= 2 || height is <= 2) return; // Tracking pixels and spacers.

        var alt = img.GetAttribute("alt")?.Trim();
        if (string.IsNullOrEmpty(alt)) alt = img.GetAttribute("title")?.Trim();
        if (string.IsNullOrEmpty(alt)) alt = null;

        var src = img.GetAttribute("src")?.Trim() ?? string.Empty;
        if (DecodeDataUri(src) is { } bytes)
        {
            AppendInline(new MailImage(bytes, null, alt, width, height), ctx);
        }
        else if (Uri.TryCreate(src, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp))
        {
            if (alt is not null || (_showRemoteImages && RemoteImages.Loadable(src) is not null))
                AppendInline(new MailImage(null, uri.AbsoluteUri, alt, width, height), ctx);
        }
        else if (alt is not null)
        {
            // An attached (cid:) image this copy of the message doesn't carry, or a broken source.
            AppendInline(new MailImage(null, null, alt, width, height), ctx);
        }
    }

    private void AppendInline(MailInline inline, Context ctx)
    {
        if (_inlines.Count == 0) _paragraphContext = ctx;
        var isBreak = inline is MailLineBreak;

        List<MailInline> target = _inlines;
        if (ctx.Link is { } scope)
        {
            if (_openLink is { } open && open.Scope == scope && _inlines.Count > 0 && ReferenceEquals(_inlines[^1], open.Link))
            {
                target = (List<MailInline>)open.Link.Content;
            }
            else
            {
                if (_pendingSpace && !isBreak) _inlines.Add(new MailText(" "));
                _pendingSpace = false;
                var link = new MailLink(scope.Target, new List<MailInline>());
                _inlines.Add(link);
                _openLink = (scope, link);
                target = (List<MailInline>)link.Content;
            }
        }

        if (isBreak)
        {
            _pendingSpace = false;
        }
        else if (_pendingSpace)
        {
            _pendingSpace = false;
            if (inline is MailText t)
            {
                inline = t with { Text = " " + t.Text };
            }
            else
            {
                target.Add(new MailText(" "));
            }
        }
        target.Add(inline);
    }

    private bool HasInlineContent() => _inlines.Count > 0 && _inlines.Any(i => i is not MailLineBreak);

    // ------------------------------------------------------------------ blocks

    /// <summary>Ends the paragraph being built, if any.</summary>
    private void Flush(bool spaceAfter)
    {
        var inlines = _inlines;
        _inlines = [];
        _pendingSpace = false;
        _openLink = null;
        if (inlines.Count == 0) return;

        while (inlines.Count > 0 && inlines[^1] is MailLineBreak) inlines.RemoveAt(inlines.Count - 1);
        var leadingBreaks = 0;
        while (leadingBreaks < inlines.Count && inlines[leadingBreaks] is MailLineBreak) leadingBreaks++;
        inlines.RemoveRange(0, leadingBreaks);

        if (!new MailDocument([new MailParagraph(inlines)]).IsEmpty)
        {
            var ctx = _paragraphContext;
            AddBlock(new MailParagraph(
                inlines,
                Heading: ctx.Heading,
                Indent: ctx.Indent,
                QuoteDepth: ctx.Quote,
                Marker: _pendingMarker,
                Alignment: ctx.Alignment,
                Preformatted: ctx.Pre && ctx.Style.HasFlag(MailTextStyle.Monospace),
                SpaceAfter: spaceAfter));
            _pendingMarker = null;
        }
        else
        {
            // An empty line (like <div><br></div>) is how many mail programs leave a gap.
            GapAfterLast();
        }
    }

    private void AddBlock(MailBlock block)
    {
        if (_budget.Exhausted) return;
        _blocks.Add(block);
        if (++_budget.Used >= MaxBlocks) _budget.Exhausted = true;
    }

    private void GapAfterLast()
    {
        if (_blocks.Count > 0 && _blocks[^1] is MailParagraph { SpaceAfter: false } p)
            _blocks[^1] = p with { SpaceAfter = true };
    }

    // ------------------------------------------------------------------ helpers

    /// <summary>Only web and mailto links are clickable; javascript:, file: and the like are not.</summary>
    internal static string? SafeLink(string? href)
    {
        if (string.IsNullOrWhiteSpace(href)) return null;
        if (!Uri.TryCreate(href.Trim(), UriKind.Absolute, out var uri)) return null;
        return uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeMailto
            ? uri.OriginalString
            : null;
    }

    private static readonly HashSet<string> ImageTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "image/png", "image/jpeg", "image/jpg", "image/gif", "image/bmp", "image/webp", "image/x-icon", "image/vnd.microsoft.icon", "image/tiff",
    };

    internal static byte[]? DecodeDataUri(string src)
    {
        if (!src.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) return null;
        var comma = src.IndexOf(',');
        if (comma < 0) return null;
        var meta = src[5..comma].Split(';');
        if (!ImageTypes.Contains(meta[0].Trim()) || !meta.Any(m => m.Trim().Equals("base64", StringComparison.OrdinalIgnoreCase)))
            return null;
        var payload = src[(comma + 1)..];
        if (payload.Length > MaxImageBytes / 3 * 4 + 16) return null;
        try
        {
            return System.Convert.FromBase64String(Whitespace().Replace(payload, ""));
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private static int? ParsePixels(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var v = value.Trim();
        if (v.EndsWith("px", StringComparison.OrdinalIgnoreCase)) v = v[..^2];
        return double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && d >= 0 && d < 100_000
            ? (int)Math.Round(d)
            : null;
    }

    // Zero-width spaces and joiners, soft hyphens, the combining grapheme joiner, word joiner, BOM.
    [GeneratedRegex("[\u200B-\u200D\u00AD\u034F\u2060\uFEFF]")] private static partial Regex Invisible();
    // HTML collapses spaces, tabs and newlines, but not non-breaking spaces.
    [GeneratedRegex(@"[ \t\r\n\f]+")] private static partial Regex Whitespace();

    private sealed class Budget
    {
        public int Used;
        public bool Exhausted;
    }

    /// <summary>One &lt;a&gt; element. Compared by identity, so two links to the same place stay separate.</summary>
    private sealed class LinkScope(string target)
    {
        public string Target { get; } = target;
    }

    private readonly record struct Context(
        MailTextStyle Style,
        int Indent,
        int Quote,
        int Heading,
        MailAlignment Alignment,
        bool Pre,
        LinkScope? Link)
    {
        public static Context Root => default;
    }

    /// <summary>Just enough of the style attribute to know what is hidden, bold, and so on.</summary>
    private static class Css
    {
        public static Dictionary<string, string> Parse(string? style)
        {
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(style)) return result;
            foreach (var decl in style.Split(';'))
            {
                var colon = decl.IndexOf(':');
                if (colon <= 0) continue;
                var name = decl[..colon].Trim().ToLowerInvariant();
                var value = decl[(colon + 1)..].Replace("!important", "", StringComparison.OrdinalIgnoreCase).Trim().ToLowerInvariant();
                result[name] = value;
            }
            return result;
        }

        public static bool IsHidden(Dictionary<string, string> s) =>
            (s.TryGetValue("display", out var d) && d == "none") ||
            (s.TryGetValue("visibility", out var v) && v == "hidden") ||
            (s.TryGetValue("opacity", out var o) && (o == "0" || o == "0.0")) ||
            (s.TryGetValue("max-height", out var mh) && IsZero(mh) && s.TryGetValue("overflow", out var of) && of == "hidden") ||
            (s.TryGetValue("font-size", out var fs) && IsZero(fs) && s.ContainsKey("line-height") && IsZero(s["line-height"]));

        public static bool IsBlock(Dictionary<string, string> s) =>
            s.TryGetValue("display", out var d) && d is "block" or "flex" or "grid" or "table" or "list-item";

        public static bool HasBorder(Dictionary<string, string> s) =>
            s.Where(kv => kv.Key.StartsWith("border", StringComparison.Ordinal) && !kv.Key.Contains("collapse") && !kv.Key.Contains("radius") && !kv.Key.Contains("spacing"))
             .Any(kv => !kv.Value.Contains("none") && !kv.Value.Contains("hidden") && !IsZero(kv.Value.Split(' ')[0]));

        public static int? Pixels(Dictionary<string, string> s, string name) =>
            s.TryGetValue(name, out var v) && v.EndsWith("px", StringComparison.Ordinal) ? ParsePixels(v) : null;

        private static bool IsZero(string value) =>
            value.TrimEnd('x', 'p', 'e', 'm', 't', '%', 'r') is "0" or "0.0" or ".0" or "";
    }
}
