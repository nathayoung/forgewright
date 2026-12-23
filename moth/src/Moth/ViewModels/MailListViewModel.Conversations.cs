using System.Collections.ObjectModel;
using Moth.Core.Model;
using Moth.Models;

namespace Moth.ViewModels;

// Conversation view: a message's thread, shown in the list and above the open message.
public sealed partial class MailListViewModel
{
    /// <summary>Shows one row per conversation (Settings > Reading, or the View menu).</summary>
    public bool ConversationView => settings.ConversationView;

    /// <summary>Conversation view turned on or off: the list regroups.</summary>
    public void ConversationViewChanged()
    {
        OnPropertyChanged(nameof(ConversationView));
        if (_searchQuery is { } query) _ = SearchAsync(query);
        else _ = LoadFolderAsync(Folder);
    }

    /// <summary>The open conversation, oldest first (also your replies in Sent); empty for a single message.</summary>
    public ObservableCollection<MessageItem> ConversationMessages { get; } = [];

    /// <summary>Raised after <see cref="ConversationMessages"/> is refilled.</summary>
    public event EventHandler? ConversationChanged;

    /// <summary>Picking a message in the conversation list: shows it in the reading pane.</summary>
    public void ShowInConversation(MessageItem message)
    {
        if (ReadingMessage?.Id == message.Id) return;
        ShowReading(message);
    }

    /// <summary>Fills the conversation list for the selected row: its messages plus related ones from other folders (Sent).</summary>
    private async Task RefreshConversationAsync(MessageItem row)
    {
        try
        {
            IReadOnlyList<MessageSummary> related = settings.ConversationView
                ? await mail.GetConversationAsync(row.Summary.Id)
                : [];
            if (!ReferenceEquals(SelectedMessage, row)) return;
            var all = row.Members.Concat(related.Where(m => !_leaving.Contains(m.Id)).Select(WithPending))
                .GroupBy(m => m.MessageId is { Length: > 0 } id ? id : "#" + m.Id)
                .Select(g => g.OrderBy(m => row.Contains(m.Id) ? 0 : 1).First())
                .OrderBy(m => m.Date)
                .ToList();
            ConversationMessages.Clear();
            if (all.Count > 1)
            {
                foreach (var m in all)
                {
                    ConversationMessages.Add(ReadingMessage?.Id == m.Id
                        ? ReadingMessage
                        : new MessageItem(m, row.AccountBrush, row.AccountEmail));
                }
            }

            ConversationChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Moth: couldn't load the conversation: {ex}");
        }
    }
}
