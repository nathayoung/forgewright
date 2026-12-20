using WinUIMail.Core;
using WinUIMail.Models;

namespace WinUIMail.ViewModels;

// Folder menu > Import mail and Export folder.
public sealed partial class ShellViewModel
{
    /// <summary>Writes all of a folder's mail to an .mbox file or a folder of .eml files.</summary>
    public Task<TransferResult> ExportFolderAsync(FolderItem folder, string destination, ExportFormat format,
        IProgress<TransferProgress> progress, CancellationToken ct) =>
        _mail.ExportFolderAsync(folder.Id, destination, format, progress, ct);

    /// <summary>Uploads .eml and .mbox files into a folder, then shows them.</summary>
    public async Task<TransferResult> ImportAsync(FolderItem folder, IReadOnlyList<string> files,
        IProgress<TransferProgress> progress, CancellationToken ct)
    {
        var result = await _mail.ImportAsync(folder.Id, files, _settings.ImportMarkRead, progress, ct);
        await RefreshUnreadCountAsync(folder.Id);
        await MailList.RefreshAsync();
        return result;
    }
}
