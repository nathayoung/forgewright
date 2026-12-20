using MimeKit;
using WinUIMail.Core.Model;

namespace WinUIMail.Core.Storage;

/// <summary>Stores address lists as RFC 5322 text so names with commas and quotes round-trip.</summary>
internal static class AddressCodec
{
    public static string Encode(IReadOnlyList<EmailAddress> addresses)
    {
        if (addresses.Count == 0) return "";
        var list = new InternetAddressList(addresses.Select(a => new MailboxAddress(a.Name ?? "", a.Address)));
        return list.ToString(FormatOptions.Default.Clone(), true);
    }

    public static IReadOnlyList<EmailAddress> Decode(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return [];
        if (!InternetAddressList.TryParse(text, out var list)) return [];
        return list.Mailboxes
            .Select(m => new EmailAddress(string.IsNullOrEmpty(m.Name) ? null : m.Name, m.Address))
            .ToList();
    }
}
