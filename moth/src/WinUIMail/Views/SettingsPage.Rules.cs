using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WinUIMail.Core;
using WinUIMail.Core.Mail;
using WinUIMail.Services;

namespace WinUIMail.Views;

// Settings > Rules.
public sealed partial class SettingsPage
{
    private List<MailRule> _rules = [];

    private MailService Mail => App.Services.GetRequiredService<MailService>();

    private async Task LoadRulesAsync()
    {
        try
        {
            _rules = [.. await Mail.GetRulesAsync()];
        }
        catch (Exception ex)
        {
            CrashReporter.Report(ex, "Loading rules");
            _rules = [];
        }
        ShowRules();
        _ = ShowGlanceAsync();
    }

    private void ShowRules()
    {
        RulesList.Children.Clear();
        RunRulesButton.IsEnabled = _rules.Count > 0;
        if (_rules.Count == 0)
        {
            RulesList.Children.Add(new TextBlock
            {
                Text = "No rules yet. Add one to move, mark or delete new mail automatically, such as everything from a shop going to a Shopping folder.",
                TextWrapping = TextWrapping.Wrap,
            }.Follow(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush"));
            return;
        }

        for (var i = 0; i < _rules.Count; i++)
        {
            var rule = _rules[i];
            var index = i;
            var row = new Grid { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var on = new CheckBox { IsChecked = rule.Enabled, MinWidth = 0, VerticalAlignment = VerticalAlignment.Center };
            ToolTipService.SetToolTip(on, "Rule is on");
            on.Click += async (_, _) => await SaveRuleAsync(rule with { Enabled = on.IsChecked == true });
            row.Children.Add(on);

            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(new TextBlock { Text = rule.Name, TextTrimming = TextTrimming.CharacterEllipsis });
            text.Children.Add(new TextBlock
            {
                Text = Describe(rule),
                TextWrapping = TextWrapping.Wrap,
                Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
            }.Follow(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush"));
            Grid.SetColumn(text, 1);
            row.Children.Add(text);

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
            buttons.Children.Add(IconButton("\uE70E", "Move up", index > 0, () => MoveRuleAsync(index, -1)));
            buttons.Children.Add(IconButton("\uE70D", "Move down", index < _rules.Count - 1, () => MoveRuleAsync(index, 1)));
            buttons.Children.Add(IconButton("\uE70F", "Edit", true, () => EditRuleAsync(rule)));
            buttons.Children.Add(IconButton("\uE74D", "Delete", true, () => DeleteRuleAsync(rule)));
            Grid.SetColumn(buttons, 2);
            row.Children.Add(buttons);
            RulesList.Children.Add(row);
        }
    }

    private string Describe(MailRule rule)
    {
        var where = rule.AccountId is { } id
            ? Shell.Accounts.FirstOrDefault(a => a.Id == id)?.EmailAddress ?? "a removed account"
            : "every account";
        return $"{rule.Describe()} ({where})";
    }

    private async void AddRuleButton_Click(object sender, RoutedEventArgs e) => await EditRuleAsync(null);

    private async Task EditRuleAsync(MailRule? rule)
    {
        var edited = await RuleEditor.EditAsync(XamlRoot, rule, [.. Shell.Accounts], Mail);
        if (edited is null) return;
        if (rule is null) edited = edited with { Order = _rules.Count == 0 ? 0 : _rules.Max(r => r.Order) + 1 };
        await SaveRuleAsync(edited);
    }

    private async Task SaveRuleAsync(MailRule rule)
    {
        try
        {
            await Mail.SaveRuleAsync(rule);
        }
        catch (Exception ex)
        {
            CrashReporter.Report(ex, "Saving a rule");
        }
        await LoadRulesAsync();
    }

    private async Task DeleteRuleAsync(MailRule rule)
    {
        var confirm = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "Delete this rule?",
            Content = rule.Name,
            PrimaryButtonText = "Delete",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };
        if (await confirm.ShowAsync() != ContentDialogResult.Primary) return;
        await Mail.DeleteRuleAsync(rule.Id);
        await LoadRulesAsync();
    }

    private async Task MoveRuleAsync(int index, int step)
    {
        var other = index + step;
        if (other < 0 || other >= _rules.Count) return;
        (_rules[index], _rules[other]) = (_rules[other], _rules[index]);
        await Mail.ReorderRulesAsync([.. _rules.Select(r => r.Id)]);
        await LoadRulesAsync();
    }

    private async void RunRulesButton_Click(object sender, RoutedEventArgs e)
    {
        RunRulesButton.IsEnabled = false;
        string message;
        try
        {
            var changed = await Mail.RunRulesNowAsync();
            message = changed switch
            {
                0 => "No messages in your Inbox matched.",
                1 => "1 message was sorted.",
                _ => $"{changed} messages were sorted.",
            };
            if (changed > 0) _ = Shell.RefreshAfterRulesAsync();
        }
        catch (Exception ex)
        {
            message = $"The rules couldn't run: {ex.Message}";
        }
        RunRulesButton.IsEnabled = true;
        await new ContentDialog { XamlRoot = XamlRoot, Title = "Rules", Content = message, CloseButtonText = "OK" }.ShowAsync();
    }
}
