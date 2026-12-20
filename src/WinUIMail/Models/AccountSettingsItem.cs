using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml.Media;
using WinUIMail.Core.Accounts;
using WinUIMail.Core.Appearance;

namespace WinUIMail.Models;

/// <summary>One account row on the Settings page, with its color.</summary>
public sealed partial class AccountSettingsItem(MailAccount account, string colorHex, string signature = "") : ObservableObject
{
    /// <summary>The account's signature as saved (edited in a text box, saved when it loses focus).</summary>
    public string Signature { get; set; } = signature;

    // Internal on purpose: XAML's generated type info would otherwise try to construct a
    // MailAccount (a record with required members) and fail to compile.
    internal MailAccount Account { get; } = account;

    public string EmailAddress => Account.EmailAddress;

    public string DisplayName => Account.DisplayName;

    public string Host => Account.Imap.Host;

    /// <summary>The line under the address: how the account signs in.</summary>
    public string Summary => Account.Auth switch
    {
        AuthMethod.Microsoft => "Signed in with Microsoft",
        AuthMethod.Google => "Signed in with Google",
        _ => $"Password · {Host}",
    };

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Brush))]
    [NotifyPropertyChangedFor(nameof(ColorName))]
    public partial string ColorHex { get; set; } = colorHex;

    public SolidColorBrush Brush => AccountBrushes.For(ColorHex);

    public string ColorName => AccountColors.FromHex(ColorHex).Name;
}
