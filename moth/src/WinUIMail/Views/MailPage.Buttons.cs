using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WinUIMail.Core.Appearance;

namespace WinUIMail.Views;

// The buttons above an open message, in the order picked in Settings > Reading. The XAML has them in the usual order,
// each with its ReadingButtons name as its Tag.
public sealed partial class MailPage
{
    private Dictionary<string, AppBarButton>? _readingButtons;

    private void Settings_ReadingButtonsChanged(object? sender, EventArgs e) => ArrangeReadingButtons();

    private void ArrangeReadingButtons()
    {
        _readingButtons ??= ReadingCommands.PrimaryCommands.OfType<AppBarButton>()
            .Where(b => b.Tag is string).ToDictionary(b => (string)b.Tag);

        ReadingCommands.PrimaryCommands.Clear();
        ReadingCommands.SecondaryCommands.Clear();
        // These two only show when they are needed, and stay in front.
        ReadingCommands.PrimaryCommands.Add(BackButton);
        ReadingCommands.PrimaryCommands.Add(EditDraftButton);

        ReadingButton? before = null;
        var separated = false;
        foreach (var (button, onBar) in _settings.ReadingButtons)
        {
            var element = _readingButtons[button.Id];
            if (!onBar)
            {
                ReadingCommands.SecondaryCommands.Add(element);
                continue;
            }

            // A line after the buttons that answer the message, where the first other one follows them.
            if (!separated && before is { IsAnswer: true } && !button.IsAnswer)
            {
                ReadingCommands.PrimaryCommands.Add(new AppBarSeparator());
                separated = true;
            }
            ReadingCommands.PrimaryCommands.Add(element);
            before = button;
        }
    }

    private void CustomizeButtons_Click(object sender, RoutedEventArgs e) => App.MainWindow?.OpenReadingButtonSettings();
}
