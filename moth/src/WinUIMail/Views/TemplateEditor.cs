using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WinUIMail.Core.Sending;

namespace WinUIMail.Views;

/// <summary>The add/edit dialog for a template or quick reply (Settings > Writing).</summary>
public static class TemplateEditor
{
    /// <summary>Shows the dialog. Returns the template as filled in, or null if cancelled.</summary>
    public static async Task<MessageTemplate?> EditAsync(XamlRoot root, MessageTemplate template)
    {
        var quick = template.Kind == TemplateKind.QuickReply;
        var name = new TextBox
        {
            Header = "Name",
            PlaceholderText = quick ? "Shown in the Quick reply menu (the text's first line if empty)" : "Invoice follow-up",
            Text = template.Name,
        };
        var subject = new TextBox { Header = "Subject (used when the subject is still empty)", Text = template.Subject ?? "" };
        var body = new TextBox
        {
            Header = "Text",
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MinHeight = 140,
            Text = template.Body,
        };
        var hint = new TextBlock
        {
            Text = "These are filled in when it's used: {first name} and {name} of the person you write to, {my name}, {date}.",
            TextWrapping = TextWrapping.Wrap,
            Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
            Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
        };
        var problem = new TextBlock
        {
            Text = "Type the text first.",
            Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["SystemFillColorCriticalBrush"],
            Visibility = Visibility.Collapsed,
        };

        var panel = new StackPanel { Spacing = 12, MinWidth = 400 };
        panel.Children.Add(name);
        if (!quick) panel.Children.Add(subject);
        panel.Children.Add(body);
        panel.Children.Add(hint);
        panel.Children.Add(problem);

        var dialog = new ContentDialog
        {
            XamlRoot = root,
            Title = quick ? "Quick reply" : "Template",
            Content = new ScrollViewer { Content = panel },
            PrimaryButtonText = "Save",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
        };
        MessageTemplate? result = null;
        dialog.PrimaryButtonClick += (_, e) =>
        {
            if (string.IsNullOrWhiteSpace(body.Text))
            {
                problem.Visibility = Visibility.Visible;
                e.Cancel = true;
                return;
            }
            result = template with
            {
                Name = name.Text.Trim(),
                Subject = quick || string.IsNullOrWhiteSpace(subject.Text) ? null : subject.Text.Trim(),
                Body = body.Text.Replace("\r\n", "\n").Replace('\r', '\n').TrimEnd(),
            };
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary ? result : null;
    }
}
