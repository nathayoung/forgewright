using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using WinUIMail.Core;
using WinUIMail.Models;

namespace WinUIMail;

// Folder menu > Import mail and Export folder (Settings > Import and export).
public sealed partial class MainWindow
{
    /// <summary>Hides Import and Export in a folder's menu when they're turned off in Settings.</summary>
    private void FolderMenu_Opening(object sender, object e)
    {
        if (sender is not MenuFlyout menu) return;
        var on = _settings.ImportExportEnabled;
        foreach (var item in menu.Items)
        {
            var id = AutomationProperties.GetAutomationId(item);
            if (id is "ImportMail" or "ExportFolder" or "TransferSeparator")
                item.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private async void ImportMail_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not FolderItem folder) return;
        var picker = new Windows.Storage.Pickers.FileOpenPicker
        {
            SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.DocumentsLibrary,
        };
        // Thunderbird keeps its mbox files without an extension, so any file can be picked.
        foreach (var type in new[] { ".eml", ".mbox", ".mbx", "*" }) picker.FileTypeFilter.Add(type);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
        var files = await picker.PickMultipleFilesAsync();
        if (files is null || files.Count == 0) return;

        await RunTransferAsync(folder, $"Importing into {folder.Name}", "Imported", "Couldn't import",
            (progress, ct) => ViewModel.ImportAsync(folder, files.Select(f => f.Path).ToList(), progress, ct));
    }

    private async void ExportFolder_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not FolderItem folder || Content?.XamlRoot is null) return;

        var choice = new RadioButtons { Header = "Save the mail as" };
        choice.Items.Add("One .mbox file (opens in Thunderbird, Apple Mail and others)");
        choice.Items.Add("A folder of .eml files (one per message; Outlook and Windows open these)");
        choice.SelectedIndex = (int)_settings.DefaultExportFormat;
        var ask = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            Title = $"Export {folder.Name}",
            Content = new StackPanel
            {
                Spacing = 12,
                Children =
                {
                    new TextBlock
                    {
                        Text = $"Every message in {folder.Name} ({folder.AccountEmail}) is downloaded from the server and saved on this PC. Nothing changes on the server.",
                        TextWrapping = TextWrapping.Wrap,
                    },
                    choice,
                },
            },
            PrimaryButtonText = "Choose where...",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
        };
        if (await ask.ShowAsync() != ContentDialogResult.Primary) return;
        var format = choice.SelectedIndex == 1 ? ExportFormat.EmlFiles : ExportFormat.Mbox;

        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        string destination;
        if (format == ExportFormat.Mbox)
        {
            var save = new Windows.Storage.Pickers.FileSavePicker
            {
                SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.DocumentsLibrary,
                SuggestedFileName = $"{folder.Name} {DateTime.Now:yyyy-MM-dd}",
            };
            save.FileTypeChoices.Add("Mailbox file", [".mbox"]);
            WinRT.Interop.InitializeWithWindow.Initialize(save, hwnd);
            if (await save.PickSaveFileAsync() is not { } file) return;
            destination = file.Path;
        }
        else
        {
            var pick = new Windows.Storage.Pickers.FolderPicker
            {
                SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.DocumentsLibrary,
            };
            pick.FileTypeFilter.Add("*");
            WinRT.Interop.InitializeWithWindow.Initialize(pick, hwnd);
            if (await pick.PickSingleFolderAsync() is not { } parent) return;
            // A new folder inside the one picked, so the .eml files don't mix with what's there.
            destination = UniqueDirectory(Path.Combine(parent.Path, SafeName($"{folder.Name} {DateTime.Now:yyyy-MM-dd}")));
        }

        await RunTransferAsync(folder, $"Exporting {folder.Name}", "Exported", "Couldn't export",
            (progress, ct) => ViewModel.ExportFolderAsync(folder, destination, format, progress, ct));
    }

    /// <summary>Shows a progress dialog with Cancel while an import or export runs, then what happened.</summary>
    private async Task RunTransferAsync(FolderItem folder, string title, string verb, string failTitle,
        Func<IProgress<TransferProgress>, CancellationToken, Task<TransferResult>> work)
    {
        if (Content?.XamlRoot is null) return;
        using var cancel = new CancellationTokenSource();
        var bar = new ProgressBar { IsIndeterminate = true, MinWidth = 320 };
        var status = new TextBlock { Text = "Starting...", TextWrapping = TextWrapping.Wrap };
        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            Title = title,
            Content = new StackPanel { Spacing = 12, Children = { status, bar } },
            CloseButtonText = "Cancel",
        };
        dialog.CloseButtonClick += (_, _) => cancel.Cancel();

        // Progress<T> reports on this (the UI) thread.
        var progress = new Progress<TransferProgress>(p =>
        {
            if (p.Total <= 0) return;
            bar.IsIndeterminate = false;
            bar.Maximum = p.Total;
            bar.Value = p.Done;
            status.Text = $"{p.Done:N0} of {p.Total:N0}";
        });

        var shown = dialog.ShowAsync();
        string resultTitle, resultText;
        try
        {
            var result = await work(progress, cancel.Token);
            resultTitle = result.Failed == 0 ? "Done" : "Partly done";
            resultText = result.Summary(verb);
        }
        catch (OperationCanceledException)
        {
            resultTitle = "Stopped";
            resultText = verb == "Exported"
                ? "The export was stopped. What was saved so far is kept."
                : "The import was stopped. Messages already uploaded stay in the folder.";
        }
        catch (Exception ex)
        {
            resultTitle = failTitle;
            resultText = Describe(ex, folder.AccountId);
        }
        dialog.Hide();
        await shown;
        await ShowMessageAsync(resultTitle, resultText);
    }

    private static string SafeName(string name)
    {
        foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
        return name.Trim().TrimEnd('.');
    }

    private static string UniqueDirectory(string path)
    {
        var candidate = path;
        for (var n = 2; Directory.Exists(candidate) || File.Exists(candidate); n++) candidate = $"{path} ({n})";
        return candidate;
    }
}
