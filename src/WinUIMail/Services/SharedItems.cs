using Microsoft.Windows.AppLifecycle;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using WinUIMail.Core.Sending;

namespace WinUIMail.Services;

/// <summary>
/// "Share to Moth": files, text and links shared from Explorer or another app open in a new email. The share is read
/// as soon as Moth starts for it (Windows closes it soon after) and kept in Moth's cache folder; the running Moth then
/// opens a new mail window for each share it finds there.
/// </summary>
public static class SharedItems
{
    private const string FolderName = "Shared";

    /// <summary>Largest total a share may add to an email; bigger files are left out (mail servers refuse ~25 MB).</summary>
    private const long MaxTotalBytes = 25L * 1024 * 1024;

    /// <summary>If this start is a share, saves what was shared and tells Windows the share is done.</summary>
    public static void TryKeep(AppActivationArguments activation)
    {
        if (activation.Kind != ExtendedActivationKind.ShareTarget ||
            activation.Data is not Windows.ApplicationModel.Activation.IShareTargetActivatedEventArgs share) return;
        try
        {
            // The share is read on a worker thread; this wait keeps COM messages flowing on the UI thread.
            Task.Run(() => KeepAsync(share.ShareOperation)).Wait(TimeSpan.FromSeconds(60));
        }
        catch (Exception ex)
        {
            CrashReporter.Report(ex, "Reading a share");
        }
    }

    private static async Task KeepAsync(Windows.ApplicationModel.DataTransfer.ShareTarget.ShareOperation operation)
    {
        operation.ReportStarted();
        var root = await ApplicationData.Current.LocalCacheFolder.CreateFolderAsync(FolderName, CreationCollisionOption.OpenIfExists);
        var folder = await root.CreateFolderAsync(DateTime.UtcNow.Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture),
            CreationCollisionOption.GenerateUniqueName);
        var data = operation.Data;
        var files = await folder.CreateFolderAsync("files");
        long total = 0;
        if (data.Contains(StandardDataFormats.StorageItems))
        {
            foreach (var item in await data.GetStorageItemsAsync())
            {
                if (item is not StorageFile file) continue; // folders can't be attached
                var size = (long)(await file.GetBasicPropertiesAsync()).Size;
                if (total + size > MaxTotalBytes) continue;
                total += size;
                await file.CopyAsync(files, file.Name, NameCollisionOption.GenerateUniqueName);
            }
        }

        var text = new List<string>();
        if (data.Contains(StandardDataFormats.Text)) text.Add(await data.GetTextAsync());
        if (data.Contains(StandardDataFormats.WebLink)) text.Add((await data.GetWebLinkAsync()).AbsoluteUri);
        else if (data.Contains(StandardDataFormats.ApplicationLink)) text.Add((await data.GetApplicationLinkAsync()).AbsoluteUri);
        await File.WriteAllTextAsync(Path.Combine(folder.Path, "text.txt"), string.Join("\n\n", text.Where(t => !string.IsNullOrWhiteSpace(t))));
        await File.WriteAllTextAsync(Path.Combine(folder.Path, "title.txt"), data.Properties.Title ?? string.Empty);
        operation.ReportCompleted();
    }

    /// <summary>The shares waiting to be opened, each as the start of a new email from <paramref name="accountId"/>; they are removed from the cache.</summary>
    public static async Task<IReadOnlyList<ComposeStart>> TakeAllAsync(Guid accountId)
    {
        var starts = new List<ComposeStart>();
        var root = Path.Combine(ApplicationData.Current.LocalCacheFolder.Path, FolderName);
        if (!Directory.Exists(root)) return starts;
        foreach (var dir in Directory.GetDirectories(root).Order())
        {
            try
            {
                var attachments = new List<OutgoingAttachment>();
                var filesDir = Path.Combine(dir, "files");
                if (Directory.Exists(filesDir))
                {
                    foreach (var path in Directory.GetFiles(filesDir))
                    {
                        var name = Path.GetFileName(path);
                        attachments.Add(new OutgoingAttachment(name, MimeKit.MimeTypes.GetMimeType(name), await File.ReadAllBytesAsync(path)));
                    }
                }

                var text = File.Exists(Path.Combine(dir, "text.txt")) ? await File.ReadAllTextAsync(Path.Combine(dir, "text.txt")) : "";
                var title = File.Exists(Path.Combine(dir, "title.txt")) ? await File.ReadAllTextAsync(Path.Combine(dir, "title.txt")) : "";
                if (attachments.Count == 0 && string.IsNullOrWhiteSpace(text)) continue;
                var subject = !string.IsNullOrWhiteSpace(title) ? title.Trim()
                    : attachments.Count == 1 ? attachments[0].FileName
                    : attachments.Count > 1 ? $"{attachments.Count} files"
                    : string.Empty;
                starts.Add(ComposeStart.New(accountId) with
                {
                    Subject = subject,
                    Attachments = attachments,
                    Text = string.IsNullOrWhiteSpace(text) ? null : ComposedText.FromPlainText(text.Trim()),
                });
            }
            catch (Exception ex)
            {
                CrashReporter.Report(ex, "Opening a share");
            }
            finally
            {
                try
                {
                    Directory.Delete(dir, recursive: true);
                }
                catch (IOException)
                {
                }
            }
        }

        return starts;
    }
}
