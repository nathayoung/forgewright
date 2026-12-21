using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using WinUIMail.Core.Appearance;

namespace WinUIMail.Views;

// Settings > Notifications: the buttons on new-mail notifications and on event reminders, one box per place.
public sealed partial class SettingsPage
{
    private void ShowNotificationButtons()
    {
        FillButtonBoxes(MailButtonsPanel, NotificationButtons.Mail,
            () => _settings.MailNotificationButtons, ids => _settings.MailNotificationButtons = ids);
        FillButtonBoxes(ReminderButtonsPanel, NotificationButtons.Reminder,
            () => _settings.ReminderNotificationButtons, ids => _settings.ReminderNotificationButtons = ids);
    }

    private static void FillButtonBoxes(StackPanel panel, IReadOnlyList<NotificationButton> all,
        Func<IReadOnlyList<string>> get, Action<IReadOnlyList<string>> set)
    {
        var filling = false;
        for (var i = 0; i < NotificationButtons.Max; i++)
        {
            var slot = i;
            var box = new ComboBox { MinWidth = 120, ItemsSource = all.Select(b => b.Label).Prepend("None").ToList() };
            AutomationProperties.SetName(box, $"Button {slot + 1}");
            box.SelectionChanged += (_, _) =>
            {
                if (filling || box.SelectedIndex < 0) return;
                set(NotificationButtons.Choose(get(), slot, box.SelectedIndex == 0 ? null : all[box.SelectedIndex - 1].Id));
                Show();
            };
            panel.Children.Add(box);
        }
        Show();

        void Show()
        {
            filling = true;
            var ids = get();
            for (var i = 0; i < panel.Children.Count; i++)
                ((ComboBox)panel.Children[i]).SelectedIndex = i < ids.Count ? all.ToList().FindIndex(b => b.Id == ids[i]) + 1 : 0;
            filling = false;
        }
    }
}
