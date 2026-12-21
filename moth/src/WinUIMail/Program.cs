using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;
using WinUIMail.Services;

namespace WinUIMail;

/// <summary>
/// Moth's entry point (instead of the one XAML generates), so that:
/// <list type="bullet">
/// <item>only one Moth runs: starting it again (Start menu, a taskbar jump list item, Share) brings the running one to
/// the front and hands it what was asked for;</item>
/// <item>the Windows widget board can start Moth just to draw its widget, without a window;</item>
/// <item>an AI agent the person connected can start it just to pass messages to the running Moth.</item>
/// </list>
/// </summary>
public static partial class Program
{
    /// <summary>The name the running Moth registers under, so a second start can find it.</summary>
    private const string InstanceKey = "Moth";

    [STAThread]
    private static int Main(string[] args)
    {
        // Started by an agent's app (moth-agent.exe): only passes its messages to the running Moth, no window.
        if (args is [Agents.AgentConnector.Argument, ..])
            return Agents.AgentConnector.RunAsync(args.ElementAtOrDefault(1)).GetAwaiter().GetResult();

        WinRT.ComWrappersSupport.InitializeComWrappers();

        // Started by the widget board: serve the widget only, no window. (A running Moth serves it itself.)
        if (args.Contains(Widgets.WidgetComServer.Argument, StringComparer.OrdinalIgnoreCase))
        {
            Widgets.WidgetComServer.RunUntilIdle();
            return 0;
        }

        var activation = AppInstance.GetCurrent().GetActivatedEventArgs();

        // Shared files and text are read now, while the share is open, and kept for the running Moth to pick up.
        SharedItems.TryKeep(activation);

        var main = AppInstance.FindOrRegisterForKey(InstanceKey);
        if (!main.IsCurrent)
        {
            Redirect(main, activation);
            return 0;
        }

        main.Activated += (_, e) => App.OnActivatedAgain(e);
        Application.Start(p =>
        {
            var context = new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread());
            SynchronizationContext.SetSynchronizationContext(context);
            _ = new App();
        });
        return 0;
    }

    /// <summary>Hands this start to the Moth that is already running, waiting in a way that keeps COM calls flowing.</summary>
    private static void Redirect(AppInstance target, AppActivationArguments activation)
    {
        // Lets the running Moth come to the front: Windows only allows that for the app the person just started.
        _ = AllowSetForegroundWindow(target.ProcessId);
        var done = CreateEventW(IntPtr.Zero, bManualReset: true, bInitialState: false, null);
        Task.Run(() =>
        {
            try
            {
                target.RedirectActivationToAsync(activation).AsTask().Wait();
            }
            catch (Exception ex)
            {
                CrashReporter.Report(ex, "Handing the start to the running Moth");
            }
            finally
            {
                SetEvent(done);
            }
        });
        _ = CoWaitForMultipleObjects(CWMO_DEFAULT, INFINITE, 1, [done], out _);
        CloseHandle(done);
    }

    private const uint CWMO_DEFAULT = 0;
    private const uint INFINITE = 0xFFFFFFFF;

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial IntPtr CreateEventW(IntPtr lpEventAttributes, [MarshalAs(UnmanagedType.Bool)] bool bManualReset,
        [MarshalAs(UnmanagedType.Bool)] bool bInitialState, string? lpName);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetEvent(IntPtr hEvent);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(IntPtr hObject);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AllowSetForegroundWindow(uint processId);

    [LibraryImport("ole32.dll")]
    private static partial uint CoWaitForMultipleObjects(uint dwFlags, uint dwMilliseconds, uint nHandles, IntPtr[] pHandles,
        out uint dwIndex);
}
