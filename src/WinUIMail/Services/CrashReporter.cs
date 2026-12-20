using System.Diagnostics;
using Windows.Storage;

namespace WinUIMail.Services;

/// <summary>
/// Writes unexpected errors to crash.log in the app's data folder
/// (%LOCALAPPDATA%\Packages\WinUIMail_...\LocalState\crash.log) and to Visual Studio's Output window.
/// </summary>
public static class CrashReporter
{
    private static readonly object Gate = new();

    public static string LogPath
    {
        get
        {
            try
            {
                return Path.Combine(ApplicationData.Current.LocalFolder.Path, "crash.log");
            }
            catch
            {
                // Not running as a package (no app data folder): fall back to the temp folder.
                return Path.Combine(Path.GetTempPath(), "WinUIMail-crash.log");
            }
        }
    }

    /// <summary>Records the error and returns text suitable for showing to the user.</summary>
    public static string Report(Exception error, string where)
    {
        var text = $"[{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}] {where}{Environment.NewLine}{error}{Environment.NewLine}";
        Debug.WriteLine($"WinUIMail error ({where}): {error}");
        try
        {
            lock (Gate)
            {
                File.AppendAllText(LogPath, text + Environment.NewLine);
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"WinUIMail: couldn't write {LogPath}: {ex.Message}");
        }

        return text;
    }
}
