using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WinUIMail.Core.Sending;
using WinUIMail.Services;

namespace WinUIMail.Views;

// Settings > Writing > Templates and quick replies.
public sealed partial class SettingsPage
{
    private TemplateStore Templates => App.Services.GetRequiredService<TemplateStore>();

    private void ShowTemplateSettings()
    {
        TemplatesInComposeSwitch.IsOn = _settings.TemplatesInCompose;
        QuickRepliesSwitch.IsOn = _settings.QuickReplies;
        _ = LoadTemplatesAsync();
    }

    private void TemplatesInComposeSwitch_Toggled(object sender, RoutedEventArgs e) => _settings.TemplatesInCompose = TemplatesInComposeSwitch.IsOn;

    private void QuickRepliesSwitch_Toggled(object sender, RoutedEventArgs e) => _settings.QuickReplies = QuickRepliesSwitch.IsOn;

    private async void AddTemplate_Click(object sender, RoutedEventArgs e) =>
        await EditTemplateAsync(new MessageTemplate { Kind = TemplateKind.Template });

    private async void AddQuickReply_Click(object sender, RoutedEventArgs e) =>
        await EditTemplateAsync(new MessageTemplate { Kind = TemplateKind.QuickReply });

    private async Task EditTemplateAsync(MessageTemplate template)
    {
        if (await TemplateEditor.EditAsync(XamlRoot, template) is not { } changed) return;
        await Templates.SaveAsync(changed);
        await LoadTemplatesAsync();
    }

    private async Task LoadTemplatesAsync()
    {
        IReadOnlyList<MessageTemplate> all;
        try
        {
            all = await Templates.GetAllAsync();
        }
        catch (Exception ex)
        {
            CrashReporter.Report(ex, "Loading templates");
            all = [];
        }

        Fill(TemplatesList, all.Where(t => t.Kind == TemplateKind.Template).ToList(),
            "No templates yet. Add one for messages you send often; it goes in from the Templates button in the new mail window.");
        Fill(QuickRepliesList, all.Where(t => t.Kind == TemplateKind.QuickReply).ToList(),
            "No quick replies. Add one to answer an open message in two clicks.");
    }

    private void Fill(StackPanel panel, IReadOnlyList<MessageTemplate> items, string empty)
    {
        var secondary = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextFillColorSecondaryBrush"];
        panel.Children.Clear();
        if (items.Count == 0)
        {
            panel.Children.Add(new TextBlock { Text = empty, TextWrapping = TextWrapping.Wrap, Foreground = secondary });
            return;
        }

        for (var i = 0; i < items.Count; i++)
        {
            var t = items[i];
            var row = new Grid { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(new TextBlock { Text = t.Label, TextTrimming = TextTrimming.CharacterEllipsis });
            var preview = t.Body.Replace('\n', ' ');
            text.Children.Add(new TextBlock
            {
                Text = preview.Length > 90 ? preview[..90] + "…" : preview,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
                Foreground = secondary,
            });
            row.Children.Add(text);

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
            buttons.Children.Add(IconButton("\uE70E", "Move up", i > 0, async () => { await Templates.MoveAsync(t.Id, -1); await LoadTemplatesAsync(); }));
            buttons.Children.Add(IconButton("\uE70D", "Move down", i < items.Count - 1, async () => { await Templates.MoveAsync(t.Id, 1); await LoadTemplatesAsync(); }));
            buttons.Children.Add(IconButton("\uE70F", "Edit", true, () => EditTemplateAsync(t)));
            buttons.Children.Add(IconButton("\uE74D", "Delete", true, async () => { await Templates.DeleteAsync(t.Id); await LoadTemplatesAsync(); }));
            Grid.SetColumn(buttons, 1);
            row.Children.Add(buttons);
            panel.Children.Add(row);
        }
    }
}
