using System.Globalization;
using System.Text;
using MimeKit;

namespace WinUIMail.Core.Mail;

/// <summary>
/// The mbox file format: many messages in one file, each starting with a "From " line. Thunderbird, Apple Mail,
/// Google Takeout and most mail apps can read and write it. Moth writes the "mboxrd" kind, where a body line starting
/// with "From " (after any number of ">") gets one more ">" so it can't be mistaken for the start of a message.
/// </summary>
public static class Mbox
{
    /// <summary>Writes one message, with its "From " line and a blank line after it.</summary>
    public static async Task WriteAsync(Stream mbox, MimeMessage message, CancellationToken ct = default)
    {
        var sender = message.Sender?.Address ?? message.From.Mailboxes.FirstOrDefault()?.Address ?? "MAILER-DAEMON";
        var date = (message.Date == default ? DateTimeOffset.UtcNow : message.Date).UtcDateTime;
        var fromLine = $"From {sender.Replace(' ', '_')} {date.ToString("ddd MMM d HH:mm:ss yyyy", CultureInfo.InvariantCulture)}\n";
        await mbox.WriteAsync(Encoding.ASCII.GetBytes(fromLine), ct).ConfigureAwait(false);

        using var raw = new MemoryStream();
        await message.WriteToAsync(raw, ct).ConfigureAwait(false);
        var escaped = Escape(raw.ToArray());
        await mbox.WriteAsync(escaped, ct).ConfigureAwait(false);
        if (escaped.Length == 0 || escaped[^1] != '\n') mbox.WriteByte((byte)'\n');
        mbox.WriteByte((byte)'\n');
    }

    /// <summary>Reads every message of an mbox file, in order. A message that can't be read stops the reading.</summary>
    public static async IAsyncEnumerable<MimeMessage> ReadAsync(Stream mbox,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
    {
        var parser = new MimeParser(mbox, MimeFormat.Mbox);
        while (!parser.IsEndOfStream)
        {
            ct.ThrowIfCancellationRequested();
            var message = await parser.ParseMessageAsync(ct).ConfigureAwait(false);
            yield return Unescape(message);
        }
    }

    /// <summary>True if the file starts like an mbox file ("From " on the first line).</summary>
    public static bool LooksLikeMbox(Stream stream)
    {
        var start = new byte[5];
        var read = stream.Read(start, 0, 5);
        stream.Position = 0;
        return read == 5 && Encoding.ASCII.GetString(start) == "From ";
    }

    /// <summary>mboxrd: adds a ">" to every line that is "From " after any number of ">".</summary>
    internal static byte[] Escape(byte[] data)
    {
        using var output = new MemoryStream(data.Length + 64);
        var lineStart = true;
        for (var i = 0; i < data.Length; i++)
        {
            if (lineStart && IsFromLine(data, i)) output.WriteByte((byte)'>');
            output.WriteByte(data[i]);
            lineStart = data[i] == '\n';
        }
        return output.ToArray();
    }

    private static bool IsFromLine(byte[] data, int i)
    {
        while (i < data.Length && data[i] == '>') i++;
        return i + 5 <= data.Length && data[i] == 'F' && data[i + 1] == 'r' && data[i + 2] == 'o' && data[i + 3] == 'm' && data[i + 4] == ' ';
    }

    /// <summary>Takes the extra ">" off quoted "From " lines in text parts (mboxrd), so imported mail reads as it was sent.</summary>
    private static MimeMessage Unescape(MimeMessage message)
    {
        foreach (var part in message.BodyParts.OfType<TextPart>())
        {
            var text = part.Text;
            if (text is null || !text.Contains(">From ", StringComparison.Ordinal)) continue;
            var lines = text.Split('\n');
            for (var i = 0; i < lines.Length; i++)
            {
                var l = lines[i];
                var n = 0;
                while (n < l.Length && l[n] == '>') n++;
                if (n > 0 && l.AsSpan(n).StartsWith("From ")) lines[i] = l[1..];
            }
            part.Text = string.Join('\n', lines);
        }
        return message;
    }
}
