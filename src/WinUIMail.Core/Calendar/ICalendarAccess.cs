using WinUIMail.Core.Accounts;

namespace WinUIMail.Core.Calendar;

/// <summary>
/// Gets access tokens for an account's calendar (Microsoft Graph or Google Calendar). Calendar
/// access is asked for separately from mail, the first time the user opens the calendar, so
/// people who only want mail never see an extra permission screen.
/// </summary>
public interface ICalendarAccess
{
    /// <summary>Which sign-in this serves.</summary>
    AuthMethod Method { get; }

    /// <summary>
    /// Returns an access token for the calendar API without asking the user.
    /// Throws <see cref="CalendarAccessRequiredException"/> if the user hasn't allowed calendar
    /// access yet, and <see cref="Security.SignInRequiredException"/> if the whole sign-in expired.
    /// The storedSecret is what the credential store holds for the account (Google: the refresh token).
    /// </summary>
    Task<string> GetCalendarTokenAsync(MailAccount account, string? storedSecret, CancellationToken ct = default);

    /// <summary>
    /// Shows the provider's permission screen so the user can allow calendar access for
    /// <paramref name="account"/>. Returns a replacement secret to store (Google: the new refresh
    /// token, which covers mail and calendar), or null. Throws <see cref="OperationCanceledException"/>
    /// if the user backs out.
    /// </summary>
    Task<string?> GrantCalendarAccessAsync(MailAccount account, CancellationToken ct = default);
}

/// <summary>Thrown when the user hasn't yet allowed Moth to see an account's calendar.</summary>
public sealed class CalendarAccessRequiredException(string message, Exception? inner = null) : Exception(message, inner);
