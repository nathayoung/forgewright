using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WinUIMail.Models;
using WinUIMail.Services;

namespace WinUIMail.ViewModels;

/// <summary>Owns the folder list (navigation pane) and the selected folder.</summary>
public sealed partial class ShellViewModel(IMailService mailService, MailListViewModel mailList) : ObservableObject
{
    public ObservableCollection<MailFolder> Folders { get; } = [];

    public MailListViewModel MailList { get; } = mailList;

    [ObservableProperty]
    public partial MailFolder? SelectedFolder { get; set; }

    [ObservableProperty]
    public partial string SearchText { get; set; } = string.Empty;

    [RelayCommand]
    private async Task LoadAsync()
    {
        Folders.Clear();
        foreach (var folder in await mailService.GetFoldersAsync())
        {
            Folders.Add(folder);
        }

        SelectedFolder ??= Folders.FirstOrDefault();
    }

    partial void OnSelectedFolderChanged(MailFolder? value)
    {
        if (value is not null)
        {
            MailList.LoadFolderCommand.Execute(value);
        }
    }
}
