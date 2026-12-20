using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WinUIMail.Core;
using WinUIMail.Core.Accounts;
using WinUIMail.Core.Mail;
using WinUIMail.Core.Model;
using WinUIMail.Core.Sync;

namespace WinUIMail.Views;

/// <summary>The add/edit rule dialog in Settings > Rules.</summary>
public static class RuleEditor
{
    /// <summary>Shows the dialog. Returns the rule as filled in, or null if cancelled.</summary>
    public static async Task<MailRule?> EditAsync(XamlRoot root, MailRule? existing, IReadOnlyList<MailAccount> accounts,
        MailService mail)
    {
        var rule = existing ?? new MailRule();

        var name = new TextBox { Header = "Name", PlaceholderText = "Shopping receipts", Text = rule.Name };
        var account = new ComboBox { Header = "For mail arriving in", HorizontalAlignment = HorizontalAlignment.Stretch };
        account.Items.Add("Every account");
        foreach (var a in accounts) account.Items.Add(a.EmailAddress);
        account.SelectedIndex = rule.AccountId is { } id ? Math.Max(0, accounts.ToList().FindIndex(a => a.Id == id) + 1) : 0;

        var from = new TextBox { Header = "From contains", PlaceholderText = "Name or address, such as shop.example.com", Text = rule.FromContains ?? "" };
        var to = new TextBox { Header = "To or Cc contains", Text = rule.ToContains ?? "" };
        var subject = new TextBox { Header = "Subject contains", Text = rule.SubjectContains ?? "" };

        var move = new ComboBox
        {
            Header = "Move to folder",
            IsEditable = true,
            PlaceholderText = "Don't move",
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Text = rule.MoveToFolder ?? "",
        };
        var markRead = new CheckBox { Content = "Mark as read", IsChecked = rule.MarkRead };
        var flag = new CheckBox { Content = "Flag", IsChecked = rule.Flag };
        var delete = new CheckBox { Content = "Delete (move to Trash)", IsChecked = rule.Delete };
        var stop = new CheckBox { Content = "Don't run later rules on these messages", IsChecked = rule.StopAfter };
        var problem = new TextBlock
        {
            Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["SystemFillColorCriticalBrush"],
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed,
        };

        async Task FillFoldersAsync()
        {
            var chosen = account.SelectedIndex > 0 ? new[] { accounts[account.SelectedIndex - 1] } : accounts;
            var names = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var a in chosen)
            {
                foreach (var f in await mail.GetFoldersAsync(a.Id))
                {
                    if (f.CanSelect && f.Role != FolderRole.Inbox && !FolderRoles.IsHidden(f.FullName, f.Delimiter)) names.Add(f.FullName);
                }
            }
            var typed = move.Text;
            move.Items.Clear();
            move.Items.Add("Don't move");
            foreach (var n in names) move.Items.Add(n);
            move.Text = typed;
        }

        account.SelectionChanged += async (_, _) => await FillFoldersAsync();
        await FillFoldersAsync();

        var panel = new StackPanel { Spacing = 12, MinWidth = 380 };
        panel.Children.Add(name);
        panel.Children.Add(account);
        panel.Children.Add(new TextBlock { Text = "When a new message matches all of these (empty boxes are skipped)", Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"], TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(from);
        panel.Children.Add(to);
        panel.Children.Add(subject);
        panel.Children.Add(new TextBlock { Text = "Then", Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"] });
        panel.Children.Add(move);
        panel.Children.Add(markRead);
        panel.Children.Add(flag);
        panel.Children.Add(delete);
        panel.Children.Add(stop);
        panel.Children.Add(problem);

        var dialog = new ContentDialog
        {
            XamlRoot = root,
            Title = existing is null ? "New rule" : "Edit rule",
            Content = new ScrollViewer { Content = panel },
            PrimaryButtonText = "Save",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
        };

        MailRule? result = null;
        dialog.PrimaryButtonClick += (_, e) =>
        {
            var target = move.Text?.Trim();
            if (string.IsNullOrEmpty(target) || target == "Don't move") target = null;
            var built = rule with
            {
                Name = name.Text.Trim(),
                AccountId = account.SelectedIndex > 0 ? accounts[account.SelectedIndex - 1].Id : null,
                FromContains = Blank(from.Text),
                ToContains = Blank(to.Text),
                SubjectContains = Blank(subject.Text),
                MoveToFolder = target,
                MarkRead = markRead.IsChecked == true,
                Flag = flag.IsChecked == true,
                Delete = delete.IsChecked == true,
                StopAfter = stop.IsChecked == true,
            };
            if (!built.HasConditions)
            {
                problem.Text = "Fill in at least one of From, To or Subject.";
            }
            else if (!built.HasActions)
            {
                problem.Text = "Pick something to do: move, mark as read, flag or delete.";
            }
            else
            {
                if (built.Name.Length == 0) built = built with { Name = built.Describe() };
                result = built;
                return;
            }
            problem.Visibility = Visibility.Visible;
            e.Cancel = true;
        };

        return await dialog.ShowAsync() == ContentDialogResult.Primary ? result : null;
    }

    private static string? Blank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
}
