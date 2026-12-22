using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;
using Moth.Models;
using Moth.Views;

namespace Moth;

// The search box in the title bar: mail search with hints, or finding a setting.
public sealed partial class MainWindow
{
    /// <summary>In Settings the search box finds settings; going back to another page brings back the mail search.</summary>
    private void ShowSearchKind()
    {
        var name = IsOnSettings ? "Search settings" : "Search mail";
        if (SearchBox.PlaceholderText == name) return;
        SearchBox.PlaceholderText = name;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(SearchBox, name);
        SearchBox.ItemsSource = null;
        SearchBox.Text = IsOnSettings ? "" : ViewModel.SearchText;
    }

    private void SearchBox_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (ContentFrame.Content is not SettingsPage page)
        {
            ViewModel.SearchText = sender.Text;
            if (args.Reason == AutoSuggestionBoxTextChangeReason.UserInput) ShowSearchHints();
            return;
        }

        var text = sender.Text.Trim();
        if (text.Length == 0)
        {
            sender.ItemsSource = null;
            return;
        }

        var matches = page.FindSettings(text).ToList();
        if (ViewModel.HasAccounts) matches.Add(new SettingsMatch(new("", $"Search mail for \u201C{text}\u201D")));
        sender.ItemsSource = matches;
    }

    private static readonly List<SettingsMatch> SearchHints =
        [.. Core.Search.MailSearch.Hints.Select(h => new SettingsMatch(new(h.Meaning, h.Text)))];

    private void SearchBox_GotFocus(object sender, RoutedEventArgs e) => ShowSearchHints();

    /// <summary>Under the empty mail search box: the words that narrow a search, such as from: and is:unread.</summary>
    private void ShowSearchHints()
    {
        if (IsOnSettings) return;
        var show = SearchBox.Text.Length == 0 && ViewModel.HasAccounts;
        SearchBox.ItemsSource = show ? SearchHints : null;
        SearchBox.IsSuggestionListOpen = show;
    }

    /// <summary>Puts a hint in the search box with the cursor after it, ready to type the rest.</summary>
    private void UseSearchHint(string text)
    {
        SearchBox.ItemsSource = null;
        SearchBox.Text = text;
        SearchBox.Focus(FocusState.Keyboard);
        if (Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(Content.XamlRoot) is TextBox box) box.SelectionStart = box.Text.Length;
    }

    /// <summary>Enter, the search icon or a line under the box: go to the setting, or search mail now.</summary>
    private async void SearchBox_QuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        if (ContentFrame.Content is SettingsPage page)
        {
            if (string.IsNullOrWhiteSpace(args.QueryText)) return;
            if ((args.ChosenSuggestion as SettingsMatch ?? page.FindSettings(args.QueryText).FirstOrDefault()) is { Card: not null } match)
            {
                sender.Text = "";
                sender.IsSuggestionListOpen = false;
                page.ShowSetting(match);
                return;
            }
        }

        else if (args.ChosenSuggestion is SettingsMatch hint)
        {
            UseSearchHint(hint.Name);
            return;
        }

        await SearchMailAsync(args.QueryText);
    }

    /// <summary>Goes to mail and searches it (from the search box, or "See all mail" on the People page).</summary>
    public async Task SearchMailAsync(string query)
    {
        if (!ViewModel.HasAccounts) return;
        ViewModel.SearchText = query; // it isn't there yet when it doesn't come from the box on the mail page
        if (ContentFrame.CurrentSourcePageType != typeof(MailPage))
        {
            NavView.SelectedItem = ViewModel.SelectedFolder;
            ContentFrame.Navigate(typeof(MailPage), null, new EntranceNavigationTransitionInfo());
        }

        await ViewModel.SearchNowAsync(query);
    }
}
