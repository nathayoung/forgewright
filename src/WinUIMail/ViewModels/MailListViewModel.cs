using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WinUIMail.Models;
using WinUIMail.Services;

namespace WinUIMail.ViewModels;

/// <summary>Drives the message list and reading pane for one folder.</summary>
public sealed partial class MailListViewModel(IMailService mailService) : ObservableObject
{
    public ObservableCollection<MailMessage> Messages { get; } = [];

    [ObservableProperty]
    public partial MailFolder? Folder { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    [NotifyPropertyChangedFor(nameof(HasNoSelection))]
    public partial MailMessage? SelectedMessage { get; set; }

    [ObservableProperty]
    public partial bool IsLoading { get; set; }

    public bool HasSelection => SelectedMessage is not null;

    public bool HasNoSelection => SelectedMessage is null;

    [RelayCommand]
    private async Task LoadFolderAsync(MailFolder folder)
    {
        Folder = folder;
        IsLoading = true;
        try
        {
            SelectedMessage = null;
            Messages.Clear();
            foreach (var message in await mailService.GetMessagesAsync(folder.Id))
            {
                Messages.Add(message);
            }

            SelectedMessage = Messages.FirstOrDefault();
        }
        finally
        {
            IsLoading = false;
        }
    }
}
