using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml.Media;
using WinUIMail.Core.Accounts;
using WinUIMail.Core.Appearance;

namespace WinUIMail.Models;

/// <summary>One account row on the Settings page, with its color.</summary>
public sealed partial class AccountSettingsItem(MailAccount account, string colorHex) : ObservableObject
{
    public MailAccount Account { get; } = account;

    public string EmailAddress => Account.EmailAddress;

    public string DisplayName => Account.DisplayName;

    public string Host => Account.Imap.Host;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Brush))]
    [NotifyPropertyChangedFor(nameof(ColorName))]
    public partial string ColorHex { get; set; } = colorHex;

    public SolidColorBrush Brush => AccountBrushes.For(ColorHex);

    public string ColorName => AccountColors.FromHex(ColorHex).Name;
}
