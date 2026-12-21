using CommunityToolkit.Mvvm.ComponentModel;
using WinUIMail.Core;
using WinUIMail.Core.Accounts;

namespace WinUIMail.ViewModels;

/// <summary>
/// The add-account form. The quick way is a "Sign in with Microsoft/Google" button. The password
/// way: typing an email address fills in the server settings (known providers from presets,
/// anything else with a best guess the user can edit), and signing in checks the password against
/// the IMAP server before anything is saved.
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
    [NotifyPropertyChangedFor(nameof(MicrosoftButtonEnabled))]
    [NotifyPropertyChangedFor(nameof(GoogleButtonEnabled))]
    public partial bool IsBusy { get; set; }

    public bool IsNotBusy => !IsBusy;

    /// <summary>What the progress line under the form says while <see cref="IsBusy"/>.</summary>
    [ObservableProperty]
    public partial string BusyText { get; set; } = string.Empty;

    public bool MicrosoftButtonEnabled => IsNotBusy && mail.CanSignInWith(AuthMethod.Microsoft);

    public bool GoogleButtonEnabled => IsNotBusy && mail.CanSignInWith(AuthMethod.Google);

    /// <summary>True when a sign-in button is off because its app ID isn't set up yet.</summary>
    public bool SignInNeedsSetup => !mail.CanSignInWith(AuthMethod.Microsoft) || !mail.CanSignInWith(AuthMethod.Google);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string? ErrorMessage { get; set; }

    public bool HasError => !string.IsNullOrEmpty(ErrorMessage);

    /// <summary>The account to sign in to again, or null when adding one.</summary>
    public MailAccount? Again { get; private set; }

    public string Title => Again is null ? "Add an email account" : $"Sign in to {Again.EmailAddress}";

    // Signing in again only offers the way the account was added.
    public bool ShowMicrosoft => Again is null or { Auth: AuthMethod.Microsoft };

    public bool ShowGoogle => Again is null or { Auth: AuthMethod.Google };

    public bool ShowPassword => Again is null or { Auth: AuthMethod.Password };

    public bool IsAdding => Again is null;

    public string PasswordButtonText => Again is null ? "Add with password" : ShowPassword ? "Sign in" : "";

    /// <summary>Fills in the form from an account Moth already has, to sign in to it again.</summary>
    public void SignInAgainTo(MailAccount account)
    {
        Again = account;
        Email = account.EmailAddress;
        Fill(() =>
        {
            DisplayName = account.DisplayName;
            UserName = account.UserName;
            ApplyServers(account.Imap, account.Smtp);
        });
        // The saved servers are used, so a note about guessed ones doesn't apply.
        if (!ProviderPresets.TryGet(account.EmailAddress, out _)) HelpText = string.Empty;
        _userNameEditedByUser = _serversEditedByUser = true;
    }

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

    private void ApplyServers(ProviderPresets.Preset preset) => ApplyServers(preset.Imap, preset.Smtp);

    private void ApplyServers(ServerEndpoint imap, ServerEndpoint smtp)
    {
        ImapHost = imap.Host;
        ImapPort = imap.Port;
        ImapSecurityIndex = Array.IndexOf(SecurityValues, imap.Security);
        SmtpHost = smtp.Host;
        SmtpPort = smtp.Port;
        SmtpSecurityIndex = Array.IndexOf(SecurityValues, smtp.Security);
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

        // Adding an account again signs in to it again: same account, so its downloaded mail stays.
        var existing = (await mail.GetAccountsAsync()).FirstOrDefault(a => string.Equals(a.EmailAddress, email, StringComparison.OrdinalIgnoreCase));
        if (existing is { Auth: not AuthMethod.Password })
        {
            ErrorMessage = $"{email} is already added with {existing.Auth} sign-in. Use Sign in with {existing.Auth} instead.";
            return false;
        }

        MailAccount account;
        try
        {
            account = new MailAccount
            {
                Id = existing?.Id ?? Guid.NewGuid(),
                CreatedUtc = existing?.CreatedUtc ?? DateTimeOffset.UtcNow,
                DisplayName = string.IsNullOrWhiteSpace(DisplayName) ? existing?.DisplayName ?? email : DisplayName.Trim(),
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
        BusyText = "Checking your sign-in with the server...";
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

    /// <summary>Sign in with Microsoft (Outlook.com, Hotmail, MSN, Live, Microsoft 365).</summary>
    public Task<bool> SignInWithMicrosoftAsync() => SignInWithAsync(AuthMethod.Microsoft, "Microsoft");

    /// <summary>Sign in with Google (Gmail, Google Workspace).</summary>
    public Task<bool> SignInWithGoogleAsync() => SignInWithAsync(AuthMethod.Google, "Google");

    /// <summary>
    /// Runs the provider's sign-in and saves the account. Returns false, with <see cref="ErrorMessage"/>
    /// set, if it didn't work; returns false quietly if the user closed the sign-in window.
    /// </summary>
    private async Task<bool> SignInWithAsync(AuthMethod method, string provider)
    {
        ErrorMessage = null;
        IsBusy = true;
        BusyText = method == AuthMethod.Google
            ? "Finish signing in with Google in your browser..."
            : "Finish signing in with Microsoft in the window that opened...";
        try
        {
            AddedAccount = await mail.SignInAsync(method, string.IsNullOrWhiteSpace(DisplayName) ? null : DisplayName);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (MailKit.Security.AuthenticationException)
        {
            ErrorMessage = method == AuthMethod.Google
                ? "You signed in, but Gmail refused the connection. For Google Workspace accounts, your admin may have turned off IMAP."
                : "You signed in, but Outlook refused the connection. For work or school accounts, your admin may have turned off IMAP.";
            return false;
        }
        catch (InvalidOperationException ex)
        {
            // Our own messages, such as "already added with a password".
            ErrorMessage = ex.Message;
            return false;
        }
        catch (Exception ex)
        {
            // Connection problems get the usual advice; anything else (from the sign-in service) is shown as is.
            var described = MailErrorMessages.Describe(ex);
            ErrorMessage = described.StartsWith("Something went wrong", StringComparison.Ordinal)
                ? $"{provider} sign-in didn't work: {ex.Message}"
                : described;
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
