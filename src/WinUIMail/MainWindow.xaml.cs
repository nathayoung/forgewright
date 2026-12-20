using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;
using WinUIMail.Models;
using WinUIMail.ViewModels;
using WinUIMail.Views;

namespace WinUIMail;

public sealed partial class MainWindow : Window
{
    public MainWindow()
    {
        ViewModel = App.Services.GetRequiredService<ShellViewModel>();
        InitializeComponent();

        // Draw our own title bar over the Mica backdrop.
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);

        AppWindow.Resize(new Windows.Graphics.SizeInt32(1280, 800));
    }

    public ShellViewModel ViewModel { get; }

    private async void RootGrid_Loaded(object sender, RoutedEventArgs e)
    {
        await ViewModel.LoadCommand.ExecuteAsync(null);
        NavView.SelectedItem = ViewModel.SelectedFolder;
    }

    private void AppTitleBar_PaneToggleRequested(TitleBar sender, object args)
    {
        NavView.IsPaneOpen = !NavView.IsPaneOpen;
    }

    private void NavView_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.IsSettingsSelected)
        {
            ContentFrame.Navigate(typeof(SettingsPage), null, args.RecommendedNavigationTransitionInfo);
            return;
        }

        if (args.SelectedItem is MailFolder folder)
        {
            ViewModel.SelectedFolder = folder;
            if (ContentFrame.CurrentSourcePageType != typeof(MailPage))
            {
                ContentFrame.Navigate(typeof(MailPage), null, new EntranceNavigationTransitionInfo());
            }
        }
    }
}
