using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WinUIMail.Core.Contacts;
using WinUIMail.Models;

namespace WinUIMail.Views;

/// <summary>The new/edit contact dialog on the People page.</summary>
public static class ContactEditor
{
    private static readonly string[] EmailLabels = ["Home", "Work", "Other"];
    private static readonly string[] PhoneLabels = ["Mobile", "Home", "Work", "Other"];
    private static readonly string[] AddressLabels = ["Home", "Work", "Other"];

    /// <summary>
    /// Shows the dialog. <paramref name="save"/> gets the address book (new contacts only) and the contact as filled
    /// in, and returns a problem to show (the dialog stays open) or null when it was saved.
    /// Returns true if something was saved.
    /// </summary>
    public static async Task<bool> EditAsync(XamlRoot root, Contact? existing, IReadOnlyList<ContactBookChoice> books,
        ContactBookChoice defaultBook, Func<ContactBookChoice?, Contact, Task<string?>> save)
    {
        var contact = existing ?? new Contact();

        var book = new ComboBox { Header = "Save in", HorizontalAlignment = HorizontalAlignment.Stretch, ItemsSource = books };
        book.SelectedItem = defaultBook;

        var given = new TextBox { Header = "First name", Text = contact.GivenName ?? "" };
        var surname = new TextBox { Header = "Last name", Text = contact.Surname ?? "" };
        var display = new TextBox
        {
            Header = "Shown as",
            PlaceholderText = "Made from the first and last name if empty",
            // Only show a display name that differs from what Moth would build anyway.
            Text = contact.DisplayName == $"{contact.GivenName} {contact.Surname}".Trim() ? "" : contact.DisplayName,
        };
        var company = new TextBox { Header = "Company", Text = contact.Company ?? "" };
        var job = new TextBox { Header = "Job title", Text = contact.JobTitle ?? "" };
        var emails = new ValueList("Email", "Add email", EmailLabels, contact.Emails, multiline: false);
        var phones = new ValueList("Phone", "Add phone", PhoneLabels, contact.Phones, multiline: false);
        var addresses = new ValueList("Address", "Add address", AddressLabels, contact.Addresses, multiline: true);

        var birthday = new CalendarDatePicker
        {
            Header = "Birthday",
            PlaceholderText = "None",
            Date = contact.Birthday is { } b ? new DateTimeOffset(b.Year > 1 ? b.Year : DateTime.Today.Year, b.Month, b.Day, 0, 0, 0, TimeSpan.Zero) : null,
        };
        var noYear = new CheckBox { Content = "Year unknown", IsChecked = contact.Birthday is { Year: 1 } };
        var clearBirthday = new HyperlinkButton { Content = "Remove", VerticalAlignment = VerticalAlignment.Bottom };
        clearBirthday.Click += (_, _) => birthday.Date = null;
        var birthdayRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        birthdayRow.Children.Add(birthday);
        birthdayRow.Children.Add(noYear);
        birthdayRow.Children.Add(clearBirthday);
        noYear.VerticalAlignment = VerticalAlignment.Bottom;

        var notes = new TextBox { Header = "Notes", AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 64, Text = contact.Notes ?? "" };
        var problem = new TextBlock
        {
            Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["SystemFillColorCriticalBrush"],
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed,
        };

        var names = new Grid { ColumnSpacing = 12 };
        names.ColumnDefinitions.Add(new ColumnDefinition());
        names.ColumnDefinitions.Add(new ColumnDefinition());
        names.Children.Add(given);
        names.Children.Add(surname);
        Grid.SetColumn(surname, 1);

        var work = new Grid { ColumnSpacing = 12 };
        work.ColumnDefinitions.Add(new ColumnDefinition());
        work.ColumnDefinitions.Add(new ColumnDefinition());
        work.Children.Add(company);
        work.Children.Add(job);
        Grid.SetColumn(job, 1);

        var panel = new StackPanel { Spacing = 12, MinWidth = 420, Padding = new Thickness(0, 0, 16, 0) };
        if (existing is null) panel.Children.Add(book);
        panel.Children.Add(names);
        panel.Children.Add(display);
        panel.Children.Add(emails.View);
        panel.Children.Add(phones.View);
        panel.Children.Add(work);
        panel.Children.Add(addresses.View);
        panel.Children.Add(birthdayRow);
        panel.Children.Add(notes);
        panel.Children.Add(problem);

        var dialog = new ContentDialog
        {
            XamlRoot = root,
            Title = existing is null ? "New contact" : "Edit contact",
            Content = new ScrollViewer { Content = panel, MaxHeight = 640 },
            PrimaryButtonText = "Save",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
        };

        var saved = false;
        dialog.PrimaryButtonClick += async (_, e) =>
        {
            var deferral = e.GetDeferral();
            try
            {
                DateOnly? day = birthday.Date is { } d
                    ? new DateOnly(noYear.IsChecked == true ? 1 : d.Year, d.Month, d.Day)
                    : null;
                var built = contact with
                {
                    GivenName = given.Text,
                    Surname = surname.Text,
                    DisplayName = display.Text,
                    Company = company.Text,
                    JobTitle = job.Text,
                    Emails = emails.Values,
                    Phones = phones.Values,
                    Addresses = addresses.Values,
                    Birthday = day,
                    Notes = notes.Text,
                };
                if (built.IsEmpty)
                {
                    problem.Text = "Type a name, an email address or a phone number.";
                }
                else if (built.Emails.FirstOrDefault(m => !string.IsNullOrWhiteSpace(m.Value) && !m.Value.Contains('@')) is { } bad)
                {
                    problem.Text = $"\"{bad.Value}\" isn't an email address.";
                }
                else
                {
                    dialog.IsPrimaryButtonEnabled = false;
                    var error = await save(existing is null ? book.SelectedItem as ContactBookChoice ?? defaultBook : null, built);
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

    /// <summary>A list of values (emails, phones, addresses), each with a label box and a remove button.</summary>
    private sealed class ValueList
    {
        private readonly StackPanel _rows = new() { Spacing = 6 };
        private readonly string _header;
        private readonly string[] _labels;
        private readonly bool _multiline;
        private readonly List<(TextBox Value, ComboBox Label, Grid Row)> _entries = [];

        public ValueList(string header, string addText, string[] labels, IEnumerable<LabeledValue> values, bool multiline)
        {
            _header = header;
            _labels = labels;
            _multiline = multiline;
            var add = new HyperlinkButton { Content = addText, Padding = new Thickness(0) };
            add.Click += (_, _) => Add(new LabeledValue(""));
            View = new StackPanel { Spacing = 6 };
            View.Children.Add(new TextBlock { Text = header });
            View.Children.Add(_rows);
            View.Children.Add(add);
            foreach (var v in values) Add(v);
            if (_entries.Count == 0) Add(new LabeledValue(""));
        }

        public StackPanel View { get; }

        public IReadOnlyList<LabeledValue> Values =>
            _entries.Select(e => new LabeledValue(e.Value.Text, string.IsNullOrWhiteSpace(e.Label.Text) ? null : e.Label.Text.Trim())).ToList();

        private void Add(LabeledValue value)
        {
            var box = new TextBox
            {
                Text = value.Value,
                PlaceholderText = _header,
                AcceptsReturn = _multiline,
                TextWrapping = _multiline ? TextWrapping.Wrap : TextWrapping.NoWrap,
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(box, _header);
            var label = new ComboBox { IsEditable = true, Width = 120, PlaceholderText = "Label", ItemsSource = _labels, Text = value.Label ?? "" };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(label, _header + " label");
            var remove = new Button
            {
                Content = new FontIcon { Glyph = "\uE711", FontSize = 12 },
                VerticalAlignment = VerticalAlignment.Top,
            };
            ToolTipService.SetToolTip(remove, "Remove");
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(remove, "Remove " + _header.ToLowerInvariant());

            var row = new Grid { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(box);
            row.Children.Add(label);
            row.Children.Add(remove);
            Grid.SetColumn(label, 1);
            Grid.SetColumn(remove, 2);

            var entry = (box, label, row);
            remove.Click += (_, _) =>
            {
                _entries.Remove(entry);
                _rows.Children.Remove(row);
            };
            _entries.Add(entry);
            _rows.Children.Add(row);
        }
    }
}
