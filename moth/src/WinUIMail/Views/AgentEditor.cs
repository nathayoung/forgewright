using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;
using WinUIMail.Agents;
using WinUIMail.Core.Accounts;
using WinUIMail.Core.Agents;

namespace WinUIMail.Views;

/// <summary>The windows for connecting an agent, changing one, and showing how to set it up.</summary>
internal static class AgentEditor
{
    /// <summary>Asks for a name and accounts. Null when canceled.</summary>
    public static async Task<(string Name, IReadOnlySet<Guid> Accounts)?> ShowAsync(XamlRoot root, IReadOnlyList<MailAccount> accounts, AgentConnection? existing)
    {
        var name = new TextBox { Header = "Name", PlaceholderText = "Such as Claude", Text = existing?.Name ?? "", MaxLength = 40 };
        var boxes = accounts.Select(a => new CheckBox { Content = a.EmailAddress, Tag = a.Id, IsChecked = existing?.Accounts.Contains(a.Id) == true }).ToList();
        var problem = new TextBlock
        {
            Visibility = Visibility.Collapsed,
            TextWrapping = TextWrapping.Wrap,
            Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["SystemFillColorCriticalBrush"],
        };

        var panel = new StackPanel { Spacing = 12, Width = 420 };
        panel.Children.Add(name);
        panel.Children.Add(Heading("Accounts it can see through Moth"));
        var list = new StackPanel();
        foreach (var box in boxes) list.Children.Add(box);
        panel.Children.Add(list);
        panel.Children.Add(Heading("What it can do"));
        panel.Children.Add(Text("Search and read mail, and see events and tasks. It can't send, change or delete anything, open attachments, or see Trash and Junk."));
        panel.Children.Add(Heading("What Moth can't control"));
        panel.Children.Add(Text("These choices only cover what the agent gets through Moth. If its app has its own Gmail or Outlook connection, it can still use that. Turn it off in that app."));
        panel.Children.Add(Text("Mail the agent reads is sent to the company that runs it. If the agent can also use the web or other apps, mail text could end up there. " +
            "It can read sign-in codes and password resets, so leave out accounts that get those."));
        panel.Children.Add(problem);

        var dialog = new ContentDialog
        {
            XamlRoot = root,
            Title = existing is null ? "Connect an agent" : $"Change {existing.Name}",
            Content = new ScrollViewer { Content = panel },
            PrimaryButtonText = existing is null ? "Connect" : "Save",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
        };
        dialog.PrimaryButtonClick += (_, e) =>
        {
            problem.Text = string.IsNullOrWhiteSpace(name.Text) ? "Give it a name." : boxes.All(b => b.IsChecked != true) ? "Pick at least one account." : "";
            e.Cancel = problem.Text.Length > 0;
            problem.Visibility = e.Cancel ? Visibility.Visible : Visibility.Collapsed;
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return null;
        return (name.Text.Trim(), boxes.Where(b => b.IsChecked == true).Select(b => (Guid)b.Tag).ToHashSet());
    }

    /// <summary>Shows what to paste into the agent's app. The key can't be shown again later.</summary>
    public static async Task ShowSetupAsync(XamlRoot root, AgentConnection agent, string key)
    {
        var program = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps", AgentConnector.Alias);
        var id = Path.GetFileNameWithoutExtension(AgentConnector.Alias);
        var settings = new JsonObject
        {
            ["mcpServers"] = new JsonObject
            {
                [id] = new JsonObject { ["command"] = program, ["args"] = new JsonArray(AgentConnector.Argument, key) },
            },
        }.ToJsonString(new JsonSerializerOptions { WriteIndented = true });

        var panel = new StackPanel { Spacing = 12, Width = 460 };
        panel.Children.Add(Text("Copy one of these now: the key in it isn't shown again. Anyone who has it and can use this Windows account can read what this agent can."));
        panel.Children.Add(Copyable("For most agent apps: add this to the app's MCP settings", settings));
        panel.Children.Add(Copyable("For Claude Code: run this in a terminal", $"claude mcp add {id} -- \"{program}\" {AgentConnector.Argument} {key}"));
        panel.Children.Add(Text("Then restart the agent's app. Moth has to be running when you use it."));
        await new ContentDialog
        {
            XamlRoot = root,
            Title = $"Set up {agent.Name}",
            Content = new ScrollViewer { Content = panel },
            CloseButtonText = "Done",
        }.ShowAsync();
    }

    private static StackPanel Copyable(string label, string text)
    {
        // AcceptsReturn first: without it, Text keeps only its first line.
        var box = new TextBox { AcceptsReturn = true, Text = text, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, FontFamily = new("Consolas"), FontSize = 12, MaxHeight = 160 };
        AutomationProperties.SetName(box, label);
        var copy = new Button { Content = "Copy" };
        copy.Click += (_, _) =>
        {
            var data = new DataPackage();
            data.SetText(text);
            // The key stays out of clipboard history and other devices.
            Clipboard.SetContentWithOptions(data, new ClipboardContentOptions { IsAllowedInHistory = false, IsRoamable = false });
            copy.Content = "Copied";
        };
        var panel = new StackPanel { Spacing = 6 };
        panel.Children.Add(Heading(label));
        panel.Children.Add(box);
        panel.Children.Add(copy);
        return panel;
    }

    private static TextBlock Heading(string text) =>
        new() { Text = text, TextWrapping = TextWrapping.Wrap, Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"] };

    private static TextBlock Text(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap };
}
