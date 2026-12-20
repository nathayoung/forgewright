using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WinUIMail.Core.Todo;
using WinUIMail.Models;

namespace WinUIMail.Views;

/// <summary>The new/edit task dialog on the Tasks page.</summary>
public static class TaskEditor
{
    /// <summary>
    /// Shows the dialog. <paramref name="save"/> gets the chosen list's id and the task as filled in, and returns a
    /// problem to show (the dialog stays open) or null when saved. Returns true if something was saved or deleted. <paramref name="delete"/>, when given, adds a Delete button.
    /// </summary>
    public static async Task<bool> EditAsync(XamlRoot root, TodoItem? existing, IReadOnlyList<TaskListItem> lists, long listId,
        Func<long, TodoItem, Task<string?>> save, Func<Task>? delete = null)
    {
        var task = existing ?? new TodoItem();

        var title = new TextBox { Header = "Task", Text = task.Title, PlaceholderText = "What needs doing?" };
        var list = new ComboBox { Header = "List", HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var l in lists) list.Items.Add(l.HasAccountLabel ? $"{l.Name} ({l.AccountLabel})" : l.Name);
        list.SelectedIndex = Math.Max(0, lists.ToList().FindIndex(l => l.Id == listId));

        var due = new CalendarDatePicker
        {
            Header = "Due",
            PlaceholderText = "No due date",
            Date = task.Due is { } d ? new DateTimeOffset(d.ToDateTime(TimeOnly.MinValue)) : null,
        };
        var clearDue = new HyperlinkButton { Content = "No due date", VerticalAlignment = VerticalAlignment.Bottom };
        clearDue.Click += (_, _) => due.Date = null;
        var dueRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        dueRow.Children.Add(due);
        dueRow.Children.Add(clearDue);

        var star = new CheckBox { Content = "Starred", IsChecked = task.IsImportant };
        var done = new CheckBox { Content = "Done", IsChecked = task.IsCompleted };
        var notes = new TextBox { Header = "Notes", AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 80, Text = task.Notes ?? "" };
        var starNote = new TextBlock
        {
            Text = "Google Tasks has no stars, so a star on a Google task is kept on this PC only.",
            TextWrapping = TextWrapping.Wrap,
            Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
            Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
        };
        void ShowStarNote() => starNote.Visibility = list.SelectedIndex >= 0 && !lists[list.SelectedIndex].SyncsStars
            ? Visibility.Visible : Visibility.Collapsed;
        list.SelectionChanged += (_, _) => ShowStarNote();
        ShowStarNote();

        var problem = new TextBlock
        {
            Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["SystemFillColorCriticalBrush"],
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed,
        };

        var panel = new StackPanel { Spacing = 12, MinWidth = 380 };
        panel.Children.Add(title);
        panel.Children.Add(list);
        panel.Children.Add(dueRow);
        panel.Children.Add(star);
        panel.Children.Add(starNote);
        if (existing is not null) panel.Children.Add(done);
        panel.Children.Add(notes);
        panel.Children.Add(problem);

        var dialog = new ContentDialog
        {
            XamlRoot = root,
            Title = existing is null ? "New task" : "Edit task",
            Content = new ScrollViewer { Content = panel },
            PrimaryButtonText = "Save",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            SecondaryButtonText = existing is not null && delete is not null ? "Delete" : "",
        };

        var saved = false;
        dialog.SecondaryButtonClick += async (_, e) =>
        {
            var deferral = e.GetDeferral();
            try
            {
                await delete!();
                saved = true;
            }
            finally
            {
                deferral.Complete();
            }
        };
        dialog.PrimaryButtonClick += async (_, e) =>
        {
            var deferral = e.GetDeferral();
            try
            {
                if (string.IsNullOrWhiteSpace(title.Text) || list.SelectedIndex < 0)
                {
                    problem.Text = "Type what needs doing.";
                }
                else
                {
                    var built = task with
                    {
                        Title = title.Text,
                        Notes = notes.Text,
                        Due = due.Date is { } picked ? DateOnly.FromDateTime(picked.Date) : null,
                        IsImportant = star.IsChecked == true,
                        IsCompleted = done.IsChecked == true,
                    };
                    dialog.IsPrimaryButtonEnabled = false;
                    var error = await save(lists[list.SelectedIndex].Id, built);
                    dialog.IsPrimaryButtonEnabled = true;
                    if (error is null)
                    {
                        saved = true;
                        return;
                    }
                    problem.Text = $"Couldn't save: {error}";
                }
                problem.Visibility = Visibility.Visible;
                e.Cancel = true;
            }
            finally
            {
                deferral.Complete();
            }
        };

        await dialog.ShowAsync();
        return saved;
    }
}
