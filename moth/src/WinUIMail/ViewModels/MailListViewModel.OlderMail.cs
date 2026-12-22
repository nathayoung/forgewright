using WinUIMail.Core.Accounts;

namespace WinUIMail.ViewModels;

// Showing older mail as the list is scrolled.
public sealed partial class MailListViewModel
{
    /// <summary>How many messages the list reads: a page more each time the end comes near.</summary>
    private int _limit = PageSize;

    /// <summary>The last read stopped at the limit, so there is older mail on this PC to show.</summary>
    private bool _hasMore;

    private bool _loadingMore;

    /// <summary>Adds the next page of older messages (the list calls this near its end).</summary>
    public async Task LoadMoreAsync()
    {
        if (_loadingMore || !_hasMore) return;
        _loadingMore = true;
        try
        {
            _limit += PageSize;
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Couldn't show older mail. {MailErrorMessages.Describe(ex)}";
        }
        finally
        {
            _loadingMore = false;
        }
    }
}
