using CommunityToolkit.Mvvm.ComponentModel;
using WinUIMail.Core;
using WinUIMail.Core.Accounts;

namespace WinUIMail.ViewModels;

/// <summary>
/// The add-account form. Typing an email address fills in the server settings: known providers
/// (Gmail, iCloud, Fastmail, Yahoo) from presets, anything else with a best guess the user can edit.
/// Signing in checks the password against the IMAP server before anything is saved.
/// </summary>
public sealed partial class AccountSetupViewModel(MailService mail) : ObservableObject
{
    /// <summary>Choices for the security drop-downs, in the same order as <see cref="SecurityOptions"/>.</summary>
    private static readonly ConnectionSecurity[] SecurityValues =
        [ConnectionSecurity.SslOnConnect, ConnectionSecurity.StartTls, ConnectionSecurity.Auto, ConnectionSecurity.None];

    public static IReadOnlyList<string> SecurityOptions { get; } =
        ["SSL/TLS", "STARTTLS", "Automatic", "None (not secure)"];

    // True while this class fills fields itself, so those changes don't count as the user's edits.
    private bool _filling;
    private bool _serversEditedByUser;
    private bool _userNameEditedByUser;

    [ObservableProperty]
    public partial string DisplayName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Email { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Password { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string UserName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string ImapHost { get; set; } = string.Empty;

    [ObservableProperty]
    public partial double ImapPort { get; set; } = 993;

    [ObservableProperty]
    public partial int ImapSecurityIndex { get; set; }

    [ObservableProperty]
    public partial string SmtpHost { get; set; } = string.Empty;

    [ObservableProperty]
    public partial double SmtpPort { get; set; } = 465;

    [ObservableProperty]
    public partial int SmtpSecurityIndex { get; set; }

    /// <summary>Whether the server settings section is open. Opens by itself when the server can't be reached.</summary>
    [ObservableProperty]
    public partial bool ShowServerSettings { get; set; }

    /// <summary>Provider-specific advice, such as "Requires an app password."</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasHelpText))]
    public partial string HelpText { get; set; } = string.Empty;

    public bool HasHelpText => HelpText.Length > 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotBusy))]
    public partial bool IsBusy { get; set; }

    public bool IsNotBusy => !IsBusy;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string? ErrorMessage { get; set; }

    public bool HasError => !string.IsNullOrEmpty(ErrorMessage);

    /// <summary>The account that was saved, once <see cref="SignInAsync"/> succeeds.</summary>
    public MailAccount? AddedAccount { get; private set; }

    partial void OnEmailChanged(string value)
    {
        Fill(() =>
        {
            if (!_userNameEditedByUser) UserName = value.Trim();

            if (ProviderPresets.IsUnsupported(value, out var reason))
            {
                HelpText = reason;
                return;
            }

            if (ProviderPresets.TryGet(value, out var preset))
            {
                HelpText = preset.Note is { } note ? $"{preset.Name}: {note}" : string.Empty;
                if (!_serversEditedByUser) ApplyServers(preset);
                return;
            }

            HelpText = string.Empty;
            if (!_serversEditedByUser && ProviderPresets.Guess(value) is { } guess)
            {
                ApplyServers(guess);
                HelpText = $"Server settings for {guess.Name} are a guess. If sign-in fails, check them under Server settings.";
            }
        });
    }

    partial void OnUserNameChanged(string value) => _userNameEditedByUser |= !_filling;

    partial void OnImapHostChanged(string value) => ServersEdited();

    partial void OnImapPortChanged(double value) => ServersEdited();

    partial void OnImapSecurityIndexChanged(int value) => ServersEdited();

    partial void OnSmtpHostChanged(string value) => ServersEdited();

    partial void OnSmtpPortChanged(double value) => ServersEdited();

    partial void OnSmtpSecurityIndexChanged(int value) => ServersEdited();

    private void ServersEdited() => _serversEditedByUser |= !_filling;

    private void ApplyServers(ProviderPresets.Preset preset)
    {
        ImapHost = preset.Imap.Host;
        ImapPort = preset.Imap.Port;
        ImapSecurityIndex = Array.IndexOf(SecurityValues, preset.Imap.Security);
        SmtpHost = preset.Smtp.Host;
        SmtpPort = preset.Smtp.Port;
        SmtpSecurityIndex = Array.IndexOf(SecurityValues, preset.Smtp.Security);
    }

    private void Fill(Action fill)
    {
        _filling = true;
        try
        {
            fill();
        }
        finally
        {
            _filling = false;
        }
    }

    /// <summary>
    /// Checks the login with the server and saves the account and password. Returns false and sets
    /// <see cref="ErrorMessage"/> if anything is wrong, so the dialog can stay open.
    /// </summary>
    public async Task<bool> SignInAsync()
    {
        ErrorMessage = null;
        var email = Email.Trim();

        if (ProviderPresets.IsUnsupported(email, out var reason))
        {
            ErrorMessage = reason;
            return false;
        }

        if (string.IsNullOrEmpty(Password))
        {
            ErrorMessage = "Enter your password or app password.";
            return false;
        }

        if ((await mail.GetAccountsAsync()).Any(a => string.Equals(a.EmailAddress, email, StringComparison.OrdinalIgnoreCase)))
        {
            ErrorMessage = $"{email} is already added.";
            return false;
        }

        MailAccount account;
        try
        {
            account = new MailAccount
            {
                DisplayName = string.IsNullOrWhiteSpace(DisplayName) ? email : DisplayName.Trim(),
                EmailAddress = email,
                UserName = string.IsNullOrWhiteSpace(UserName) ? email : UserName.Trim(),
                Imap = new ServerEndpoint(ImapHost.Trim(), ToPort(ImapPort), SecurityAt(ImapSecurityIndex)),
                Smtp = new ServerEndpoint(SmtpHost.Trim(), ToPort(SmtpPort), SecurityAt(SmtpSecurityIndex)),
            };
            account.Validate();
        }
        catch (ArgumentException ex)
        {
            ErrorMessage = ex.Message;
            ShowServerSettings = true;
            return false;
        }

        IsBusy = true;
        try
        {
            AddedAccount = await mail.AddAccountAsync(account, Password);
            Password = string.Empty;
            return true;
        }
        catch (Exception ex)
        {
            ErrorMessage = MailErrorMessages.Describe(ex, account);

            // Anything other than a rejected password is usually a server setting to fix.
            ShowServerSettings |= ex is not MailKit.Security.AuthenticationException;
            return false;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private static int ToPort(double value) => double.IsNaN(value) ? 0 : (int)Math.Round(value);

    private static ConnectionSecurity SecurityAt(int index) =>
        index >= 0 && index < SecurityValues.Length ? SecurityValues[index] : ConnectionSecurity.Auto;
}
