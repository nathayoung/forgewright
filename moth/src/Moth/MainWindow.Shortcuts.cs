using Microsoft.UI.Xaml;

namespace Moth;

// Keyboard shortcuts for the whole window (Settings > Keyboard lists them).
public sealed partial class MainWindow
{
    /// <summary>App-wide shortcuts (listed in Settings): search, mail, calendar, settings.</summary>
    private void AddShortcuts()
    {
        RootGrid.KeyboardAcceleratorPlacementMode = Microsoft.UI.Xaml.Input.KeyboardAcceleratorPlacementMode.Hidden;
        Add(Windows.System.VirtualKey.F, () => SearchBox.Focus(FocusState.Keyboard));
        Add(Windows.System.VirtualKey.E, () => SearchBox.Focus(FocusState.Keyboard));
        Add(Windows.System.VirtualKey.Number1, ShowMail);
        Add(Windows.System.VirtualKey.Number2, () => ShowCalendar(null));
        // The numbers follow the order in the pane. They stay the same when a page is turned off.
        Add(Windows.System.VirtualKey.Number3, () =>
        {
            if (ViewModel.People.IsEnabled) ShowPeople();
        });
        Add(Windows.System.VirtualKey.Number4, () =>
        {
            if (ViewModel.Tasks.IsEnabled) ShowTasks();
        });
        Add(Windows.System.VirtualKey.Number5, () =>
        {
            if (ViewModel.Packages.IsEnabled) ShowPackages();
        });
        Add((Windows.System.VirtualKey)188 /* comma */, () => NavView.SelectedItem = NavView.SettingsItem);
        Add(Windows.System.VirtualKey.N, NewMail);

        void Add(Windows.System.VirtualKey key, Action action)
        {
            var accelerator = new Microsoft.UI.Xaml.Input.KeyboardAccelerator { Key = key, Modifiers = Windows.System.VirtualKeyModifiers.Control };
            accelerator.Invoked += (_, args) =>
            {
                args.Handled = true;
                if (App.StoresReady.IsCompletedSuccessfully) action();
            };
            RootGrid.KeyboardAccelerators.Add(accelerator);
        }
    }
}
