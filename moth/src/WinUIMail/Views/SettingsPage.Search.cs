using CommunityToolkit.WinUI.Controls;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using WinUIMail.Core.Appearance;
using WinUIMail.Models;

namespace WinUIMail.Views;

// Finding settings from the search box in the title bar. The list is read from the page, so a new card is found too.
public sealed partial class SettingsPage
{
    private const int MatchesShown = 8;

    /// <summary>Other words people may type, by the setting's name.</summary>
    private static readonly Dictionary<string, string> OtherWords = new()
    {
        ["App theme"] = "dark mode night black white",
        ["Accent color"] = "colour highlight",
        ["Window background"] = "transparency transparent backdrop",
        ["Reading pane"] = "preview layout split bottom right",
        ["Message list"] = "density compact spacing",
        ["Text under the subject"] = "preview snippet lines",
        ["Sender pictures"] = "avatar photo initials color colour circle",
        ["Open Moth on"] = "start page first startup home",
        ["After deleting or archiving"] = "next previous move on",
        ["Undo bar"] = "restore bring back ctrl+z",
        ["Reading width"] = "wide full stretch narrow column max maximum reading pane message width",
        ["Remind me about forgotten attachments"] = "file attach forgot",
        ["Quiet hours"] = "do not disturb silent night sleep weekend mute",
        ["Message text size"] = "font zoom bigger smaller",
        ["Show formatted email with"] = "html browser webview images pictures",
        ["Reading pane buttons"] = "toolbar customize",
        ["Add an account"] = "email gmail outlook imap password login sign in",
        ["Undo send"] = "delay cancel recall",
        ["Notify me about new mail"] = "alerts sound toast",
        ["Check all folders"] = "sync refresh fetch interval",
        ["Get new Inbox mail right away"] = "push live instant sync",
        ["Messages to download per folder"] = "offline storage history",
        ["Keep Moth running when I close the window"] = "background tray exit quit",
        ["Start Moth when I sign in to Windows"] = "startup boot autostart launch",
        ["Show unread count on the taskbar"] = "badge number",
        ["Rules"] = "filters automatic move folder",
        ["Check calendars"] = "sync refresh interval",
        ["Package tracking"] = "shipping delivery parcels",
        ["People"] = "contacts address book",
        ["Tasks"] = "to do todo reminders",
        ["Import and export mail"] = "backup eml mbox",
        ["Keyboard shortcuts"] = "hotkeys keys",
        ["Let AI agents use Moth"] = "claude chatgpt mcp assistant connect",
        ["Moth"] = "about version build branch",
        ["At a glance"] = "overview status summary",
    };

    private IReadOnlyList<SettingsMatch>? _settingsList;

    /// <summary>The settings that fit what was typed, best first.</summary>
    public IReadOnlyList<SettingsMatch> FindSettings(string query) => SettingsFinder.Find(
        (_settingsList ??= ListSettings()).Where(m => m.Card!.Visibility == Visibility.Visible && m.Inside?.Visibility != Visibility.Collapsed),
        m => m.Text, query, MatchesShown);

    /// <summary>Opens the setting's section, brings it into view and puts the focus on it.</summary>
    public void ShowSetting(SettingsMatch match)
    {
        ShowSection(match.Section);
        if (match.Card is not { } card) return;
        if (match.Inside is SettingsExpander inside) inside.IsExpanded = true;
        // After the section has been laid out.
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            card.UpdateLayout();
            card.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0.3, AnimationDesired = false });
            if (FocusManager.FindFirstFocusableElement(card) is Control control) control.Focus(FocusState.Keyboard);
        });
    }

    private List<SettingsMatch> ListSettings()
    {
        var list = new List<SettingsMatch>();
        foreach (var section in _sections)
        {
            foreach (var child in ((Panel)section.Content).Children)
            {
                switch (child)
                {
                    case SettingsExpander expander:
                        Add(section, expander, expander.Header, expander.Description);
                        foreach (var item in expander.Items.OfType<SettingsCard>()) Add(section, item, item.Header, item.Description, expander);
                        break;
                    case SettingsCard card:
                        Add(section, card, card.Header, card.Description);
                        break;
                }
            }
        }

        // These are in each account's own card, which is made from a template.
        var accounts = (FrameworkElement)AccountsSection.Children[0];
        list.Add(new(new("Accounts", "Account color", Words: "colour"), accounts));
        list.Add(new(new("Accounts", "Signature", Words: "sign off footer"), accounts));
        list.Add(new(new("Accounts", "Remove account", Words: "delete sign out log"), accounts));
        return list;

        void Add(SettingsSection section, FrameworkElement card, object? header, object? description, FrameworkElement? inside = null)
        {
            if (header is not string { Length: > 0 } name) return;
            var words = OtherWords.GetValueOrDefault(name, "");
            if (name == "Keyboard shortcuts") words += " " + string.Join(' ', Shortcuts.Select(s => s.Action));
            list.Add(new(new(section.Name, name, description as string ?? "", words), card, inside));
        }
    }
}
