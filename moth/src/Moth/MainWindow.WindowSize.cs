using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Moth;

// The window's size, and whether it's maximized, saved and restored, and the folder pane folding away in narrow windows.
public sealed partial class MainWindow
{
    /// <summary>Smallest window, in view pixels: the narrow layouts (one pane at a time, agenda calendar) fit this.</summary>
    private const int MinWidth = 500, MinHeight = 420;

    /// <summary>First-run window size, in view pixels.</summary>
    private const int DefaultWidth = 1280, DefaultHeight = 800;

    /// <summary>Screen pixels per view pixel on the window's display (1.5 at 150% scaling).</summary>
    private double Scale => GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this)) is var dpi and > 0 ? dpi / 96.0 : 1.0;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    /// <summary>Opens at the size Moth had when it last closed (maximized too), kept on the screen.</summary>
    private void RestoreWindowSize()
    {
        var scale = Scale;
        if (AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter presenter)
        {
            presenter.PreferredMinimumWidth = (int)(MinWidth * scale);
            presenter.PreferredMinimumHeight = (int)(MinHeight * scale);
        }

        var (width, height) = _settings.WindowSize ?? ((int)(DefaultWidth * scale), (int)(DefaultHeight * scale));
        var area = Microsoft.UI.Windowing.DisplayArea.GetFromWindowId(AppWindow.Id, Microsoft.UI.Windowing.DisplayAreaFallback.Primary).WorkArea;
        width = Math.Clamp(width, (int)(MinWidth * scale), Math.Max((int)(MinWidth * scale), area.Width));
        height = Math.Clamp(height, (int)(MinHeight * scale), Math.Max((int)(MinHeight * scale), area.Height));
        AppWindow.Resize(new Windows.Graphics.SizeInt32(width, height));

        if (_settings.WindowMaximized && AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter p) p.Maximize();
    }

    private void SaveWindowSize()
    {
        try
        {
            if (AppWindow.Presenter is not Microsoft.UI.Windowing.OverlappedPresenter presenter) return;
            _settings.WindowMaximized = presenter.State == Microsoft.UI.Windowing.OverlappedPresenterState.Maximized;
            // A maximized or minimized window's size isn't the one to come back to.
            if (presenter.State == Microsoft.UI.Windowing.OverlappedPresenterState.Restored)
                _settings.WindowSize = (AppWindow.Size.Width, AppWindow.Size.Height);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Moth: couldn't save the window size: {ex}");
        }
    }

    /// <summary>
    /// Narrow windows: the folder pane tucks away (the title bar button opens it over the page)
    /// and the search box shrinks, so the mail and calendar get the room.
    /// </summary>
    private void RootGrid_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        var width = e.NewSize.Width;
        var overlay = width < Core.Appearance.AdaptiveLayout.FolderPaneOverlayWidth;
        var mode = overlay ? NavigationViewPaneDisplayMode.LeftMinimal : NavigationViewPaneDisplayMode.Left;
        if (NavView.PaneDisplayMode != mode)
        {
            _switchingPaneMode = true;
            NavView.PaneDisplayMode = mode;
            NavView.IsPaneOpen = !overlay && _settings.FolderPaneOpen;
            _switchingPaneMode = false;
        }

        SearchBox.MinWidth = width switch
        {
            >= 1000 => 320,
            >= 700 => 220,
            _ => 140,
        };
    }

    private bool _switchingPaneMode;

    /// <summary>Remembers whether the person keeps the folder pane open in wide windows.</summary>
    private void NavView_PaneChanged(NavigationView sender, object args)
    {
        if (_switchingPaneMode || sender.PaneDisplayMode != NavigationViewPaneDisplayMode.Left) return;
        _settings.FolderPaneOpen = sender.IsPaneOpen;
    }
}
