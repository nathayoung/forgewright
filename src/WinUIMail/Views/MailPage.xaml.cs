using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml.Controls;
using WinUIMail.ViewModels;

namespace WinUIMail.Views;

public sealed partial class MailPage : Page
{
    public MailPage()
    {
        ViewModel = App.Services.GetRequiredService<MailListViewModel>();
        InitializeComponent();
    }

    public MailListViewModel ViewModel { get; }
}
