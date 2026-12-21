using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WinUIMail.Core;
using WinUIMail.Core.Accounts;
using WinUIMail.Core.Appearance;
using WinUIMail.Core.Contacts;
using WinUIMail.Core.Model;
using WinUIMail.Core.Online;
using WinUIMail.Models;
using WinUIMail.Services;

namespace WinUIMail.ViewModels;

/// <summary>
/// The People page: everyone in the Outlook and Google address books of the accounts in Moth, plus the
/// "On this PC" address book. The list comes from contacts.db, so it opens instantly and works offline;
/// syncing refreshes it in the background (when the page first opens, then every few minutes, as set in Settings).
/// </summary>
public sealed partial class PeopleViewModel : ObservableObject
{
    private const string LocalBookLabel = "On this PC";
    private const string AllBooksLabel = "All accounts";
    private const int FrequentShown = 5;
    private const int BirthdayDays = 14;

    private readonly ContactsService _contacts;
    private readonly MailService _mail;
    private readonly AppSettings _settings;
    private List<MailAccount> _accounts = [];
    private List<ContactItem> _all = [];
    private IReadOnlyList<EmailAddress> _frequent = [];
    private DateTime _frequentRead;
    private bool _started;
    private bool _rebuilding;

    public PeopleViewModel(ContactsService contacts, MailService mail, AppSettings settings)
    {
        _contacts = contacts;
        _mail = mail;
        _settings = settings;
        IsEnabled = settings.ContactsEnabled;
        settings.ContactsSettingsChanged += (_, _) =>
        {
            IsEnabled = settings.ContactsEnabled;
            if (_started) _ = ReloadAsync();
        };
        settings.AccountColorChanged += (_, _) => { if (_started) _ = ReloadAsync(); };
    }

    /// <summary>The People page is turned on in Settings.</summary>
    [ObservableProperty]
    public partial bool IsEnabled { get; set; }

    /// <summary>
    /// The list under its headings: favorites, unsaved people emailed often, then everyone by letter. Filtered by
    /// <see cref="SearchText"/> and <see cref="BookFilter"/>, and sorted as chosen in Settings.
    /// </summary>
    [ObservableProperty]
    public partial IReadOnlyList<PeopleGroup> Groups { get; set; } = [];

    /// <summary>Everyone, then each address book that has contacts.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasBookFilters))]
    public partial IReadOnlyList<BookFilter> BookFilters { get; set; } = [new(null, AllBooksLabel, null)];

    public bool HasBookFilters => BookFilters.Count > 2;

    /// <summary>The address book the list is limited to. Null only for a moment, while the choices change.</summary>
    [ObservableProperty]
    public partial BookFilter? BookFilter { get; set; }

    partial void OnBookFilterChanged(BookFilter? value)
    {
        if (!_rebuilding && value is not null) ApplyFilter();
    }

    /// <summary>Birthdays in the next two weeks, soonest first.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasBirthdays))]
    public partial IReadOnlyList<BirthdayItem> Birthdays { get; set; } = [];

    public bool HasBirthdays => Birthdays.Count > 0;

    /// <summary>Accounts whose contacts need attention (connect, sign in again, or an error).</summary>
    public ObservableCollection<FeatureAccountItem> Problems { get; } = [];

    /// <summary>The selected person's latest mail.</summary>
    public ObservableCollection<RecentMailItem> RecentMail { get; } = [];

    [ObservableProperty]
    public partial string SearchText { get; set; } = string.Empty;

    partial void OnSearchTextChanged(string value) => ApplyFilter();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection), nameof(HasNoSelection))]
    public partial ContactItem? Selected { get; set; }

    partial void OnSelectedChanged(ContactItem? value) => _ = LoadRecentMailAsync(value);

    /// <summary>
    /// The highlighted row. Not the same as <see cref="Selected"/>: someone opened from a message may not be in the
    /// list, and the person shown stays while the list changes.
    /// </summary>
    [ObservableProperty]
    public partial ContactItem? ListSelection { get; set; }

    partial void OnListSelectionChanged(ContactItem? value)
    {
        if (!_rebuilding && value is not null) Selected = value;
    }

    /// <summary>"Last heard from 3 days ago", or empty.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLastHeard))]
    public partial string LastHeardText { get; set; } = "";

    public bool HasLastHeard => LastHeardText.Length > 0;

    public bool HasSelection => Selected is not null;
    public bool HasNoSelection => Selected is null;

    /// <summary>What to say in place of an empty list, or empty.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    public partial string EmptyText { get; set; } = "";

    public bool IsEmpty => EmptyText.Length > 0;

    [ObservableProperty]
    public partial bool HasRecentMail { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SyncCommand))]
    public partial bool IsSyncing { get; set; }

    [ObservableProperty]
    public partial string StatusText { get; set; } = "Not updated yet";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string? ErrorMessage { get; set; }

    public bool HasError => !string.IsNullOrEmpty(ErrorMessage);

    /// <summary>Shows what's stored, then syncs (first time only) and starts the background refresh.</summary>
    public async Task LoadAsync()
    {
        await ReloadAsync();
        if (_started) return;
        _started = true;
        _ = SyncAsync();
        _ = AutoSyncLoopAsync();
    }

    /// <summary>Address books new contacts can go in: accounts whose contacts synced, then On this PC.</summary>
    public IReadOnlyList<ContactBookChoice> Books =>
        _accounts.Where(a => _settings.ContactsSyncOnline && _contacts.Supports(a) &&
                             _contacts.GetStatus(a).Outcome == FeatureSyncOutcome.Synced)
            .Select(a => new ContactBookChoice(a.Id, a.EmailAddress))
            .Append(new ContactBookChoice(null, LocalBookLabel))
            .ToList();

    /// <summary>The book offered first for a new contact: the one the list is limited to, else the one chosen last time.</summary>
    public ContactBookChoice DefaultBook
    {
        get
        {
            var books = Books;
            if (BookFilter?.AccountId is { } shown && books.FirstOrDefault(b => (b.AccountId ?? Contact.LocalBook) == shown) is { } filtered)
                return filtered;
            var saved = _settings.NewContactBook;
            return books.FirstOrDefault(b => saved is not null && (b.AccountId?.ToString() ?? "") == saved) ?? books[0];
        }
    }

    [RelayCommand(CanExecute = nameof(CanSync))]
    private async Task SyncAsync()
    {
        if (IsSyncing) return;
        IsSyncing = true;
        StatusText = "Updating contacts…";
        try
        {
            _accounts = (await _mail.GetAccountsAsync()).ToList();
            if (_settings.ContactsSyncOnline) await _contacts.SyncAllAsync(_accounts);
            StatusText = $"Updated {DateTime.Now:t}";
            ErrorMessage = null;
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            CrashReporter.Report(ex, "Contacts sync");
            StatusText = "Couldn't update";
        }
        finally
        {
            IsSyncing = false;
        }
        await ReloadAsync();
    }

    private bool CanSync() => !IsSyncing;

    /// <summary>Shows the account's permission screen for its contacts, then downloads them.</summary>
    public async Task ConnectAsync(FeatureAccountItem item)
    {
        IsSyncing = true;
        try
        {
            var status = await _contacts.ConnectAsync(item.Account);
            ErrorMessage = status.Outcome is FeatureSyncOutcome.Synced or FeatureSyncOutcome.NeedsAccess ? null : status.Message;
        }
        catch (OperationCanceledException)
        {
            // The user closed the permission screen; the bar stays so they can try again.
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsSyncing = false;
        }
        await ReloadAsync();
    }

    /// <summary>Saves a new contact in <paramref name="book"/>. Returns a problem to show, or null.</summary>
    public async Task<string?> CreateAsync(ContactBookChoice book, Contact contact)
    {
        try
        {
            var account = book.AccountId is { } id ? AccountOf(id) : null;
            var saved = await _contacts.CreateAsync(account, contact);
            _settings.NewContactBook = book.AccountId?.ToString() ?? "";
            await ReloadAsync(saved.Id);
            return null;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            CrashReporter.Report(ex, "Saving a contact");
            return ex.Message;
        }
    }

    /// <summary>Saves changes to a contact. Returns a problem to show, or null.</summary>
    public async Task<string?> UpdateAsync(Contact original, Contact changed)
    {
        try
        {
            var account = original.IsLocal ? null : AccountOf(original.AccountId);
            var saved = await _contacts.UpdateAsync(account, original, changed);
            await ReloadAsync(saved.Id);
            return null;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            CrashReporter.Report(ex, "Changing a contact");
            return ex.Message;
        }
    }

    /// <summary>Saves someone from mail in <paramref name="book"/>.</summary>
    public async Task SaveUnsavedAsync(ContactItem item, ContactBookChoice book)
    {
        var problem = await CreateAsync(book, item.Person.Main);
        ErrorMessage = problem is null ? null : $"Couldn't save {item.Name}: {problem}";
    }

    /// <summary>Makes a person a favorite, or not.</summary>
    public async Task ToggleFavoriteAsync(ContactItem item)
    {
        try
        {
            await _contacts.Store.SetFavoriteAsync(item.Person.Contacts.Select(c => c.Id), !item.Person.IsFavorite);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            CrashReporter.Report(ex, "Changing a favorite");
            ErrorMessage = ex.Message;
        }
        await ReloadAsync();
    }

    public async Task DeleteAsync(Contact contact)
    {
        try
        {
            var account = contact.IsLocal ? null : AccountOf(contact.AccountId);
            await _contacts.DeleteAsync(account, contact);
            ErrorMessage = null;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            CrashReporter.Report(ex, "Deleting a contact");
            ErrorMessage = $"Couldn't delete {contact.Name}: {ex.Message}";
        }
        await ReloadAsync();
    }

    /// <summary>Shows the person with this address, saved or not (someone clicked in a message).</summary>
    public async Task ShowAddressAsync(EmailAddress address)
    {
        await ReloadAsync();
        SearchText = string.Empty;
        BookFilter = BookFilters[0];
        Show(_all.FirstOrDefault(c => c.Person.HasAddress(address.Address)) ?? new ContactItem(Person.Unsaved(address), []));
    }

    /// <summary>Shows a person and highlights their row, if they have one.</summary>
    public void Show(ContactItem? item)
    {
        Selected = item;
        _rebuilding = true;
        ListSelection = item is null ? null : Groups.SelectMany(g => g).FirstOrDefault(c => c.IsSameAs(item));
        _rebuilding = false;
    }

    private MailAccount AccountOf(Guid accountId) =>
        _accounts.FirstOrDefault(a => a.Id == accountId)
            ?? throw new InvalidOperationException("That account isn't in Moth any more.");

    /// <summary>Checks contacts every Settings > People > "Check contacts" minutes (0 = only on Sync).</summary>
    private async Task AutoSyncLoopAsync()
    {
        CancellationTokenSource? changed = null;
        _settings.ContactsSettingsChanged += (_, _) => changed?.Cancel();
        while (true)
        {
            var minutes = _settings.ContactSyncMinutes;
            using var wait = new CancellationTokenSource();
            changed = wait;
            try
            {
                await Task.Delay(minutes == 0 || !_settings.ContactsSyncOnline ? Timeout.InfiniteTimeSpan : TimeSpan.FromMinutes(minutes), wait.Token);
            }
            catch (OperationCanceledException)
            {
                continue;
            }
            await SyncAsync();
        }
    }

    /// <summary>Re-reads accounts and contacts from the local database, keeping (or moving to) a selection.</summary>
    private async Task ReloadAsync(long? select = null)
    {
        try
        {
            _accounts = (await _mail.GetAccountsAsync()).ToList();
            await ReadFrequentAsync();
            var books = _accounts.ToDictionary(a => a.Id, a => (Label: a.EmailAddress,
                Brush: AccountBrushes.For(_settings.GetAccountColor(a.Id) ?? AccountColors.Palette[0].Hex)));
            books[Contact.LocalBook] = (LocalBookLabel, AccountBrushes.For("#69797E"));
            var contacts = await _contacts.Store.GetContactsAsync();
            var shown = contacts.Where(c => c.IsLocal || (_settings.ContactsSyncOnline && books.ContainsKey(c.AccountId))).ToList();
            var used = shown.Select(c => c.AccountId).ToHashSet();
            _all = Person.Group(shown)
                .Select(p => new ContactItem(p, p.Contacts.Select(c => new PersonBook(c, books[c.AccountId].Label, books[c.AccountId].Brush)).ToList(),
                    showBooks: used.Count > 1))
                .ToList();
            ShowBookFilters([new BookFilter(null, AllBooksLabel, null),
                .. _accounts.Select(a => a.Id).Append(Contact.LocalBook).Where(used.Contains)
                    .Select(id => new BookFilter(id, books[id].Label, books[id].Brush))]);

            Problems.Clear();
            if (_settings.ContactsSyncOnline)
            {
                foreach (var account in _accounts.Where(_contacts.Supports))
                {
                    var item = new FeatureAccountItem(account, _contacts.GetStatus(account), OnlineFeature.Contacts);
                    if (item.HasProblem) Problems.Add(item);
                }
            }

            ApplyFilter(select);
            OnPropertyChanged(nameof(Books));
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            CrashReporter.Report(ex, "Loading contacts");
        }
    }

    /// <summary>Unsaved people come from up to 20,000 messages, so they are read again only after a while.</summary>
    private async Task ReadFrequentAsync()
    {
        if (!_settings.ContactsFrequent || DateTime.UtcNow - _frequentRead < TimeSpan.FromMinutes(10)) return;
        _frequent = await _mail.GetFrequentPeopleAsync();
        _frequentRead = DateTime.UtcNow;
    }

    /// <summary>Updates the account filter's choices, keeping the one chosen if it's still there.</summary>
    private void ShowBookFilters(IReadOnlyList<BookFilter> filters)
    {
        static (Guid?, string, Windows.UI.Color?) Key(BookFilter f) => (f.AccountId, f.Label, f.Brush?.Color);
        if (BookFilter is not null && filters.Select(Key).SequenceEqual(BookFilters.Select(Key))) return;
        var chosen = BookFilter?.AccountId;
        _rebuilding = true;
        BookFilters = filters;
        BookFilter = filters.FirstOrDefault(f => f.AccountId == chosen) ?? filters[0];
        _rebuilding = false;
    }

    /// <summary>
    /// Builds the list again. The person shown stays (as they are now), unless they are gone or
    /// <paramref name="select"/> is another contact.
    /// </summary>
    private void ApplyFilter(long? select = null)
    {
        var byLast = _settings.ContactsByLastName;
        var book = BookFilter?.AccountId;
        var inBook = _all.Where(c => book is null || c.Person.Contacts.Any(x => x.AccountId == book)).ToList();
        var shown = inBook
            .Where(c => c.Person.Matches(SearchText))
            .OrderBy(c => c.Person.Main.SortKey(byLast), StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        var groups = new List<PeopleGroup>();
        var favorites = shown.Where(c => c.Person.IsFavorite).ToList();
        if (favorites.Count > 0) groups.Add(new PeopleGroup("Favorites", favorites));
        if (_settings.ContactsFrequent && book is null)
        {
            var saved = _all.SelectMany(c => c.Person.Emails).Select(e => e.Value.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var often = _frequent.Where(f => !saved.Contains(f.Address))
                .Select(f => new ContactItem(Person.Unsaved(f), []))
                .Where(c => c.Person.Matches(SearchText)).Take(FrequentShown).ToList();
            if (often.Count > 0) groups.Add(new PeopleGroup("Emailed often, not saved", often));
        }
        groups.AddRange(shown.Where(c => !c.Person.IsFavorite).GroupBy(c => c.Person.Heading(byLast)).Select(g => new PeopleGroup(g.Key, g)));

        var today = DateOnly.FromDateTime(DateTime.Today);
        Birthdays = !_settings.ContactBirthdays || !string.IsNullOrWhiteSpace(SearchText)
            ? []
            : inBook.Where(c => c.Person.Birthday is not null)
                .Select(c => (Item: c, Day: PeopleDates.NextBirthday(c.Person.Birthday!.Value, today)))
                .Where(b => b.Day.DayNumber - today.DayNumber <= BirthdayDays)
                .OrderBy(b => b.Day)
                .Select(b => new BirthdayItem(b.Item, b.Day, today))
                .ToList();

        EmptyText = groups.Count > 0 ? ""
            : !string.IsNullOrWhiteSpace(SearchText) ? "No one matches your search."
            : "No one here yet. Contacts from your Outlook and Google accounts show up after they sync, or add someone with New contact.";

        var person = select is { } id
            ? _all.FirstOrDefault(c => c.Person.Contacts.Any(x => x.Id == id))
            : Selected is { } now ? _all.FirstOrDefault(c => c.IsSameAs(now)) ?? (now.IsSaved ? null : now) : null;
        _rebuilding = true; // the list drops its selection when its people are replaced
        Groups = groups;
        _rebuilding = false;
        Show(person);
    }

    private async Task LoadRecentMailAsync(ContactItem? item)
    {
        RecentMail.Clear();
        HasRecentMail = false;
        LastHeardText = "";
        if (item is null || !item.HasEmail) return;
        try
        {
            var addresses = item.Person.Emails.Select(e => e.Value).ToList();
            var heard = await _mail.GetLastHeardAsync(addresses);
            var limit = _settings.ContactRecentMailCount;
            var mail = limit == 0 ? [] : await _mail.GetMailWithAsync(addresses, limit);
            if (!ReferenceEquals(item, Selected)) return;
            if (heard is { } h)
                LastHeardText = $"Last heard from {PeopleDates.Ago(DateOnly.FromDateTime(h.LocalDateTime), DateOnly.FromDateTime(DateTime.Today))}";
            RecentMail.Clear(); // the same person may have been loaded twice at once
            foreach (var m in mail) RecentMail.Add(new RecentMailItem(m));
            HasRecentMail = RecentMail.Count > 0;
        }
        catch (Exception ex)
        {
            CrashReporter.Report(ex, "Loading a contact's mail");
        }
    }
}
