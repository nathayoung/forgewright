using WinUIMail.Models;

namespace WinUIMail.Services;

/// <summary>
/// The app's view of a mailbox. The shell only uses this interface, so the placeholder
/// <see cref="SampleMailService"/> can be swapped for a real IMAP/SMTP implementation later.
/// </summary>
public interface IMailService
{
    Task<IReadOnlyList<MailFolder>> GetFoldersAsync(CancellationToken cancellationToken = default);

    Task<IReadOnlyList<MailMessage>> GetMessagesAsync(string folderId, CancellationToken cancellationToken = default);
}
