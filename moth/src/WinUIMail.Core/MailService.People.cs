using WinUIMail.Core.Mail;
using WinUIMail.Core.Model;

namespace WinUIMail.Core;

// People in the mail: address suggestions, recent mail with someone, and who is written to most.
public sealed partial class MailService
{
    /// <summary>
    /// Everyone in the mail on this PC, plus saved contacts (<paramref name="addressBook"/>), ranked for the To, Cc and
    /// Bcc boxes (your own addresses left out).
    /// </summary>
    public async Task<ContactSuggestions> GetContactSuggestionsAsync(IEnumerable<EmailAddress>? addressBook = null,
        CancellationToken ct = default)
    {
        var own = (await _store.GetAccountsAsync(ct).ConfigureAwait(false)).Select(a => a.EmailAddress);
        var sightings = await _store.GetContactSightingsAsync(ct: ct).ConfigureAwait(false);
        return new ContactSuggestions(sightings, _clock.GetUtcNow(), own, addressBook);
    }

    /// <summary>The newest messages from or to any of <paramref name="addresses"/>, for a contact's "Recent mail".</summary>
    public Task<IReadOnlyList<MessageSummary>> GetMailWithAsync(IEnumerable<string> addresses, int limit = 20,
        CancellationToken ct = default) =>
        _store.GetMailWithAsync(addresses, limit, ct);

    /// <summary>When the newest message from any of <paramref name="addresses"/> came, or null.</summary>
    public Task<DateTimeOffset?> GetLastHeardAsync(IEnumerable<string> addresses, CancellationToken ct = default) =>
        _store.GetLastHeardAsync(addresses, ct);

    /// <summary>People the user exchanges mail with often, best first, saved or not.</summary>
    public async Task<IReadOnlyList<EmailAddress>> GetFrequentPeopleAsync(CancellationToken ct = default)
    {
        var own = (await _store.GetAccountsAsync(ct).ConfigureAwait(false)).Select(a => a.EmailAddress);
        var sightings = await _store.GetContactSightingsAsync(ct: ct).ConfigureAwait(false);
        return Contacts.FrequentPeople.Find(sightings, _clock.GetUtcNow(), own);
    }
}
