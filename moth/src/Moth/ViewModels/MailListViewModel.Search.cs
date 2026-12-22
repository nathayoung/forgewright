using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Moth.Core.Accounts;
using Moth.Core.Model;
using Moth.Models;

namespace Moth.ViewModels;

// Searching this folder and the server, and the list filters (Unread, Flagged...).
public sealed partial class MailListViewModel
{
    /// <summary>The words being searched for, or null when a folder is shown.</summary>
    private string? _searchQuery;

    public bool IsSearching => _searchQuery is not null;

    /// <summary>Messages the server search found for the current search (ids), shown with the local results.</summary>
    private readonly List<long> _serverResults = [];

    /// <summary>"Search older mail on the server" is running.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SearchServerCommand))]
    public partial bool IsSearchingServer { get; set; }

    /// <summary>What the server search found, such as "Found 12 more on the server".</summary>
    [ObservableProperty]
    public partial string ServerSearchStatus { get; set; } = string.Empty;

    /// <summary>Searches every account's mail server for the words, and adds what it finds to the results.</summary>
    [RelayCommand(CanExecute = nameof(CanSearchServer))]
    private async Task SearchServerAsync()
    {
        if (_searchQuery is not { } query) return;
        var version = _listVersion;
        IsSearchingServer = true;
        ServerSearchStatus = "Searching your mail servers\u2026";
        try
        {
            var shown = Messages.SelectMany(m => m.Members).Select(m => m.Id).ToHashSet();
            var result = await mail.SearchServerAsync(query);
            if (version != _listVersion) return;
            var folders = FolderLookup?.Invoke() ?? new Dictionary<long, FolderItem>();
            var added = result.Messages.Where(m => folders.ContainsKey(m.FolderId) && !shown.Contains(m.Id)).ToList();
            _serverResults.AddRange(added.Select(m => m.Id));
            await RefreshAsync();
            var newCount = Messages.SelectMany(m => m.Members).Count(m => !shown.Contains(m.Id));
            ServerSearchStatus = (newCount, result.Problems.Count) switch
            {
                (0, 0) => "Nothing more on the server.",
                (0, _) => "Couldn't search every server: " + string.Join("; ", result.Problems),
                (1, 0) => "Found 1 more on the server.",
                (_, 0) => $"Found {newCount} more on the server.",
                _ => $"Found {newCount} more. Some servers couldn't be searched: " + string.Join("; ", result.Problems),
            };
        }
        catch (Exception ex)
        {
            ServerSearchStatus = $"Couldn't search the server. {MailErrorMessages.Describe(ex)}";
        }
        finally
        {
            IsSearchingServer = false;
        }
    }

    private bool CanSearchServer() => !IsSearchingServer;

    /// <summary>
    /// Shows the downloaded messages of every account that contain all the words in
    /// <paramref name="query"/>, newest first. Gmail keeps a message in Inbox and All Mail at once;
    /// such copies show once.
    /// </summary>
    public async Task SearchAsync(string query)
    {
        var version = ++_listVersion;
        if (_searchQuery != query) _serverResults.Clear();
        _searchQuery = query;
        _limit = PageSize;
        ServerSearchStatus = string.Empty;
        OnPropertyChanged(nameof(IsSearching));
        OnPropertyChanged(nameof(FolderName));
        OnPropertyChanged(nameof(EmptyText));
        SelectedMessage = null;
        ErrorMessage = null;

        var rows = await FetchAsync();
        if (version != _listVersion) return;
        Messages.Clear();
        foreach (var row in rows) Messages.Add(NewItem(row));
        IsEmpty = Messages.Count == 0;
    }

    /// <summary>All, unread only, or flagged only (the filter menu above the list).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EmptyText), nameof(IsFiltered), nameof(FilterLabel))]
    public partial MessageFilter Filter { get; set; }

    public bool IsFiltered => Filter != MessageFilter.All;

    /// <summary>"All", "Unread" or "Flagged", next to the filter button.</summary>
    public string FilterLabel => Filter.ToString();

    partial void OnFilterChanged(MessageFilter value)
    {
        _limit = PageSize;
        _ = RefreshAsync();
    }
}
