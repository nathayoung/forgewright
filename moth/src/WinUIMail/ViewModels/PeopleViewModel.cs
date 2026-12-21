using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WinUIMail.Core;
using WinUIMail.Core.Accounts;
using WinUIMail.Core.Contacts;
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

    private readonly ContactsService _contacts;
    private readonly MailService _mail;
    private readonly AppSettings _settings;
    private List<MailAccount> _accounts = [];
    private List<ContactItem> _all = [];
    private bool _started;

    public PeopleViewModel(ContactsService contacts, MailService mail, AppSettings settings)
    {
        _contacts = contacts;
        _mail = mail;
        _settings = settings;
        IsEnabled = settings.ContactsEnabled;
        settings.ContactsSettingsChanged += (_, _) =>
        {
            IsEnabled = settings.ContactsEnabled;
            ApplyFilter();
        };
    }

    /// <summary>The People page is turned on in Settings.</summary>
    [ObservableProperty]
    public partial bool IsEnabled { get; set; }

    /// <summary>The list, filtered by <see cref="SearchText"/> and sorted as chosen in Settings.</summary>
    public ObservableCollection<ContactItem> Contacts { get; } = [];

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

    public bool HasSelection => Selected is not null;
    public bool HasNoSelection => Selected is null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    public partial int Count { get; set; }

    public bool IsEmpty => Count == 0;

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

    /// <summary>The book offered first for a new contact: the one chosen last time, if it's still there.</summary>
    public ContactBookChoice DefaultBook
    {
        get
        {
            var books = Books;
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
    public async Task<string?> UpdateAsync(ContactItem item, Contact changed)
    {
        try
        {
            var account = item.Contact.IsLocal ? null : AccountOf(item.Contact.AccountId);
            var saved = await _contacts.UpdateAsync(account, item.Contact, changed);
            await ReloadAsync(saved.Id);
            return null;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            CrashReporter.Report(ex, "Changing a contact");
            return ex.Message;
        }
    }

    public async Task DeleteAsync(ContactItem item)
    {
        try
        {
            var account = item.Contact.IsLocal ? null : AccountOf(item.Contact.AccountId);
            await _contacts.DeleteAsync(account, item.Contact);
            ErrorMessage = null;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            CrashReporter.Report(ex, "Deleting a contact");
            ErrorMessage = $"Couldn't delete {item.Name}: {ex.Message}";
        }
        await ReloadAsync();
    }

    /// <summary>Selects the contact with this address, or returns false if nobody has it.</summary>
    public async Task<bool> SelectByAddressAsync(string address)
    {
        await ReloadAsync();
        var match = _all.FirstOrDefault(c => c.Contact.Emails.Any(e => string.Equals(e.Value, address, StringComparison.OrdinalIgnoreCase)));
        if (match is null) return false;
        SearchText = string.Empty;
        Selected = Contacts.FirstOrDefault(c => c.Id == match.Id);
        return true;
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
            var keep = select ?? Selected?.Id;
            var labels = _accounts.ToDictionary(a => a.Id, a => a.EmailAddress);
            var contacts = await _contacts.Store.GetContactsAsync();
            _all = contacts
                .Where(c => c.IsLocal || (_settings.ContactsSyncOnline && labels.ContainsKey(c.AccountId)))
                .Select(c => new ContactItem(c, c.IsLocal ? LocalBookLabel : labels[c.AccountId]))
                .ToList();

            Problems.Clear();
            if (_settings.ContactsSyncOnline)
            {
                foreach (var account in _accounts.Where(_contacts.Supports))
                {
                    var item = new FeatureAccountItem(account, _contacts.GetStatus(account), OnlineFeature.Contacts);
                    if (item.HasProblem) Problems.Add(item);
                }
            }

            ApplyFilter(keep);
            OnPropertyChanged(nameof(Books));
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            CrashReporter.Report(ex, "Loading contacts");
        }
    }

    private void ApplyFilter(long? keep = null)
    {
        keep ??= Selected?.Id;
        var byLast = _settings.ContactsByLastName;
        var shown = _all
            .Where(c => c.Contact.Matches(SearchText))
            .OrderBy(c => c.Contact.SortKey(byLast), StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        Contacts.Clear();
        foreach (var c in shown) Contacts.Add(c);
        Count = Contacts.Count;
        Selected = keep is { } id ? Contacts.FirstOrDefault(c => c.Id == id) : null;
    }

    private async Task LoadRecentMailAsync(ContactItem? item)
    {
        RecentMail.Clear();
        HasRecentMail = false;
        var limit = _settings.ContactRecentMailCount;
        if (item is null || limit == 0 || !item.HasEmail) return;
        try
        {
            var mail = await _mail.GetMailWithAsync(item.Contact.Emails.Select(e => e.Value), limit);
            if (!ReferenceEquals(item, Selected)) return;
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
