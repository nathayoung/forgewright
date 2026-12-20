using MimeKit;
using WinUIMail.Core.Model;

namespace WinUIMail.Core.Sending;

/// <summary>Reads and writes the To/Cc/Bcc boxes of the new mail window: "Ada &lt;ada@example.com&gt;; bob@example.com".</summary>
public static class AddressList
{
    /// <summary>The addresses typed, and anything that isn't a usable address (shown to the person, not sent).</summary>
    public static (IReadOnlyList<EmailAddress> Addresses, IReadOnlyList<string> Invalid) Parse(string? text)
    {
        var addresses = new List<EmailAddress>();
        var invalid = new List<string>();
        foreach (var part in Split(text ?? string.Empty))
        {
            if (InternetAddressList.TryParse(ParserOptions.Default, part, out var parsed) &&
                parsed.Mailboxes.ToList() is [var mailbox] && IsUsable(mailbox.Address))
            {
                var name = string.IsNullOrWhiteSpace(mailbox.Name) ? null : mailbox.Name.Trim();
                if (!addresses.Any(a => a.Address.Equals(mailbox.Address, StringComparison.OrdinalIgnoreCase)))
                    addresses.Add(new EmailAddress(name, mailbox.Address));
            }
            else
            {
                invalid.Add(part);
            }
        }

        return (addresses, invalid);
    }

    /// <summary>Writes addresses back into a box, "; " between them.</summary>
    public static string Format(IEnumerable<EmailAddress> addresses) =>
        string.Join("; ", addresses.Select(a => string.IsNullOrWhiteSpace(a.Name) || a.Name == a.Address
            ? a.Address
            : $"{Quote(a.Name)} <{a.Address}>"));

    /// <summary>Splits on commas and semicolons that are outside quotes and angle brackets.</summary>
    private static IEnumerable<string> Split(string text)
    {
        var start = 0;
        var inQuotes = false;
        var inAngle = false;
        for (var i = 0; i <= text.Length; i++)
        {
            var c = i < text.Length ? text[i] : ',';
            if (c == '"') inQuotes = !inQuotes;
            else if (c == '<' && !inQuotes) inAngle = true;
            else if (c == '>' && !inQuotes) inAngle = false;
            else if ((c is ',' or ';' && !inQuotes && !inAngle) || i == text.Length)
            {
                var part = text[start..i].Trim();
                if (part.Length > 0) yield return part;
                start = i + 1;
            }
        }
    }

    private static bool IsUsable(string address)
    {
        var at = address.LastIndexOf('@');
        return at > 0 && at < address.Length - 1 && address.IndexOf(' ') < 0 && address[(at + 1)..].Contains('.') &&
               !address.EndsWith('.');
    }

    private static string Quote(string name) =>
        name.IndexOfAny([',', ';', '<', '>', '"', '@', '(', ')', ':']) >= 0 ? $"\"{name.Replace("\"", "'")}\"" : name;
}
