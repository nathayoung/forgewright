using MimeKit;
using WinUIMail.Core.Model;

namespace WinUIMail.Core;

/// <summary>A downloaded attachment.</summary>
public sealed record AttachmentData(string FileName, string ContentType, byte[] Content);

// Attachments: downloading one to open or save.
public sealed partial class MailService
{
    /// <summary>
    /// Downloads one attachment of a message (by its place in <see cref="MessageBody.Attachments"/>), decoded, to
    /// preview, open or save it. An attached email comes back as an .eml file.
    /// </summary>
    public async Task<AttachmentData> GetAttachmentAsync(long messageId, int index, CancellationToken ct = default)
    {
        var (summary, folder, account) = await ResolveAsync(messageId, ct).ConfigureAwait(false);
        await using var session = await ConnectAsync(account, ct).ConfigureAwait(false);
        await session.OpenFolderAsync(folder.FullName, ct).ConfigureAwait(false);
        var mime = await session.FetchMessageAsync(summary.Uid, ct).ConfigureAwait(false);
        var part = mime.Attachments.ElementAtOrDefault(index)
                   ?? throw new InvalidOperationException("That attachment is no longer in the message.");
        using var data = new MemoryStream();
        string name;
        if (part is MessagePart { Message: { } attached })
        {
            await attached.WriteToAsync(data, ct).ConfigureAwait(false);
            name = SuggestedFileName(attached.Subject);
            return new AttachmentData(name, "message/rfc822", data.ToArray());
        }

        if (part is MimePart { Content: { } content } mimePart)
        {
            await content.DecodeToAsync(data, ct).ConfigureAwait(false);
            name = string.IsNullOrWhiteSpace(mimePart.FileName) ? "attachment" : Path.GetFileName(mimePart.FileName);
            return new AttachmentData(name, part.ContentType.MimeType, data.ToArray());
        }

        throw new InvalidOperationException("That attachment is empty.");
    }
}
