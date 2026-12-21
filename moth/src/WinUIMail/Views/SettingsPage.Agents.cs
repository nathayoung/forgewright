using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using WinUIMail.Agents;
using WinUIMail.Core.Accounts;
using WinUIMail.Core.Agents;
using WinUIMail.Services;

namespace WinUIMail.Views;

// Settings > Agents: lets the person's own AI agent read what they allow. Off unless turned on.
public sealed partial class SettingsPage
{
    private const int ActivityShown = 20;

    private static AgentHost Agents => App.Services.GetRequiredService<AgentHost>();
    private static AgentStore AgentList => App.Services.GetRequiredService<AgentStore>();

    /// <summary>Follows agents' activity while the page is open.</summary>
    private void WatchAgents(bool watch)
    {
        Agents.ActivityChanged -= Agents_ActivityChanged;
        if (!watch) return;
        Agents.ActivityChanged += Agents_ActivityChanged;
        _ = LoadAgentsAsync();
    }

    private void Agents_ActivityChanged(object? sender, EventArgs e) => DispatcherQueue.TryEnqueue(() => _ = LoadAgentsAsync());

    private void AgentsSwitch_Toggled(object sender, RoutedEventArgs e)
    {
        if (_settings.AgentsEnabled == AgentsSwitch.IsOn) return;
        _settings.AgentsEnabled = AgentsSwitch.IsOn;
        Agents.Set(AgentsSwitch.IsOn);
        _ = LoadAgentsAsync();
    }

    private async Task LoadAgentsAsync()
    {
        var on = _settings.AgentsEnabled;
        AgentsExpander.Visibility = AgentActivityExpander.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        if (!on) return;
        try
        {
            var agents = await AgentList.GetAgentsAsync();
            var activity = await AgentList.GetActivityAsync(ActivityShown);

            AgentsPanel.Children.Clear();
            foreach (var agent in agents) AgentsPanel.Children.Add(AgentRow(agent));
            if (agents.Count == 0) AgentsPanel.Children.Add(Quiet("No agents are connected yet."));

            AgentActivityPanel.Children.Clear();
            foreach (var a in activity) AgentActivityPanel.Children.Add(Quiet($"{When(a.AtUtc)}  {a.AgentName}: {a.Text}"));
            if (activity.Count == 0) AgentActivityPanel.Children.Add(Quiet("Nothing yet."));
        }
        catch (Exception ex)
        {
            CrashReporter.Report(ex, "Loading agents");
        }
    }

    private Grid AgentRow(AgentConnection agent)
    {
        var shared = Shell.Accounts.Count(a => agent.Accounts.Contains(a.Id));
        var used = agent.LastUsedUtc is { } at ? $"last used {When(at)}" : "not used yet";
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = agent.Name, TextTrimming = TextTrimming.CharacterEllipsis });
        text.Children.Add(Quiet($"Can read {shared} of {Shell.Accounts.Count} accounts · {used}"));

        var change = new Button { Content = "Change" };
        AutomationProperties.SetName(change, $"Change {agent.Name}");
        change.Click += async (_, _) =>
        {
            if (await AgentEditor.ShowAsync(XamlRoot, Shell.Accounts.ToList(), agent) is not { } edited) return;
            await TryAgentsAsync(() => AgentList.UpdateAsync(agent with { Name = edited.Name, Accounts = edited.Accounts }));
        };
        var disconnect = new Button { Content = "Disconnect" };
        AutomationProperties.SetName(disconnect, $"Disconnect {agent.Name}");
        disconnect.Click += async (_, _) => await TryAgentsAsync(() => AgentList.RemoveAsync(agent.Id));

        var row = new Grid { ColumnSpacing = 8 };
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(change, 1);
        Grid.SetColumn(disconnect, 2);
        row.Children.Add(text);
        row.Children.Add(change);
        row.Children.Add(disconnect);
        return row;
    }

    private async void ConnectAgent_Click(object sender, RoutedEventArgs e)
    {
        if (await AgentEditor.ShowAsync(XamlRoot, Shell.Accounts.ToList(), null) is not { } wanted) return;
        await TryAgentsAsync(async () =>
        {
            var (agent, key) = await AgentList.AddAsync(wanted.Name, AgentLevel.Read, wanted.Accounts);
            await AgentEditor.ShowSetupAsync(XamlRoot, agent, key);
        });
    }

    private async Task TryAgentsAsync(Func<Task> change)
    {
        try
        {
            await change();
        }
        catch (Exception ex)
        {
            App.MainWindow?.ShowError(CrashReporter.Report(ex, "Changing agents"));
        }

        await LoadAgentsAsync();
    }

    private static TextBlock Quiet(string text) => new()
    {
        Text = text,
        TextWrapping = TextWrapping.Wrap,
        Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
        Opacity = 0.75,
    };

    private static string When(DateTimeOffset utc)
    {
        var local = utc.LocalDateTime;
        return local.Date == DateTime.Today ? local.ToString("t", CultureInfo.CurrentCulture) : local.ToString("MMM d, t", CultureInfo.CurrentCulture);
    }
}
