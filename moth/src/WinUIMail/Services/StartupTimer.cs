using System.Diagnostics;
using System.Globalization;
using Microsoft.UI.Xaml.Media;
using Windows.Storage;

namespace WinUIMail.Services;

/// <summary>
/// Times how Moth starts: milliseconds from the process starting to each milestone, one line per start in
/// startup.log next to crash.log. Only timings are written, nothing about accounts or mail.
/// </summary>
public static class StartupTimer
{
    /// <summary>The milestones that end startup: the first folder's messages are drawn, and the first mail check is done.</summary>
    public const string Inbox = "inbox", Sync = "sync";

    /// <summary>The line is written when startup ends, or after this long (no accounts, started without a window, slow server).</summary>
    private static readonly TimeSpan WriteAfter = TimeSpan.FromSeconds(30);

    /// <summary>The log starts over above this size.</summary>
    private const long MaxBytes = 64 * 1024;

    private static readonly object Gate = new();
    private static readonly List<(string Name, long Milliseconds)> Marks = [];
    private static readonly TaskCompletionSource Done = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static readonly DateTime Started = Process.GetCurrentProcess().StartTime;

    /// <summary>Records a milestone. Only the first time counts.</summary>
    public static void Mark(string name)
    {
        var at = (long)(DateTime.Now - Started).TotalMilliseconds;
        lock (Gate)
        {
            if (Marks.All(m => m.Name != name)) Marks.Add((name, at));
            if (Marks.Any(m => m.Name == Inbox) && Marks.Any(m => m.Name == Sync)) Done.TrySetResult();
        }
    }

    /// <summary>Records a milestone once what is in the window now has been drawn. Call on the UI thread.</summary>
    public static void MarkWhenDrawn(string name)
    {
        lock (Gate)
        {
            if (Marks.Any(m => m.Name == name)) return;
        }

        // Rendering is raised before a frame is laid out, so the second one means the first frame is done.
        var frames = 0;
        CompositionTarget.Rendering += OnRendering;

        void OnRendering(object? sender, object e)
        {
            if (++frames < 2) return;
            CompositionTarget.Rendering -= OnRendering;
            Mark(name);
        }
    }

    /// <summary>Writes the milestones reached to startup.log once startup is over.</summary>
    public static async Task WriteLaterAsync()
    {
        await Task.WhenAny(Done.Task, Task.Delay(WriteAfter)).ConfigureAwait(false);
        try
        {
            string line;
            lock (Gate) line = string.Join("  ", Marks.Select(m => $"{m.Name}={m.Milliseconds}"));
            var path = Path.Combine(ApplicationData.Current.LocalFolder.Path, "startup.log");
            if (new FileInfo(path) is { Exists: true, Length: > MaxBytes }) File.Delete(path);
            var when = DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
            await File.AppendAllTextAsync(path, $"{when}  {line}{Environment.NewLine}").ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"WinUIMail: couldn't write startup.log: {ex.Message}");
        }
    }
}
