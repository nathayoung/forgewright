using WinUIMail.Core.Accounts;

namespace WinUIMail.Core.Contacts;

/// <summary>A provider's contacts web API (Microsoft Graph or Google People).</summary>
public interface IContactsApi
{
    AuthMethod Method { get; }

    /// <summary>All of the user's contacts (Outlook: the main Contacts folder; Google: "Contacts", not "Other contacts").</summary>
    Task<IReadOnlyList<Contact>> GetContactsAsync(string accessToken, CancellationToken ct = default);

    /// <summary>Creates a contact and returns the provider's copy (with its RemoteId and ETag).</summary>
    Task<Contact> CreateAsync(string accessToken, Contact contact, CancellationToken ct = default);

    /// <summary>
    /// Changes a contact and returns the provider's copy. Only the parts that differ from <paramref name="original"/>
    /// are sent, so details Moth doesn't show (such as the parts of a postal address) are left alone.
    /// </summary>
    Task<Contact> UpdateAsync(string accessToken, Contact original, Contact changed, CancellationToken ct = default);

    Task DeleteAsync(string accessToken, Contact contact, CancellationToken ct = default);
}
