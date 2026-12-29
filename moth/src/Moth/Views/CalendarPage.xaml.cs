using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using Moth.Core.Calendar;
using Moth.Models;
using Moth.ViewModels;

namespace Moth.Views;

/// <summary>
/// The calendar: a month grid of day cells, week columns, or an agenda list (built in
/// code, since WinUI has no stretching uniform grid), the selected day's events and the selected
/// event's details. The view follows the window size; see <see cref="CalendarLayout"/>.
/// Each view and feature has its own CalendarPage.&lt;Part&gt;.cs.
/// </summary>
public sealed partial class CalendarPage : Page
{
    private readonly Services.AppSettings _settings;

    public CalendarPage()
    {
        ViewModel = App.Services.GetRequiredService<CalendarViewModel>();
        _settings = App.Services.GetRequiredService<Services.AppSettings>();
        InitializeComponent();
        BuildGridSkeleton();
        _view = _settings.CalendarView;
        ViewModel.View = _view;
        ShowView();
        Loaded += (_, _) => { if (_drawnTheme != ActualTheme) Redraw(); }; // the page has the window's theme only now
        ActualThemeChanged += (_, _) => Redraw();
    }

    /// <summary>The theme the days were last drawn in.</summary>
    private ElementTheme _drawnTheme;

    private void Redraw()
    {
        if (DaySplit.DisplayMode == SplitViewDisplayMode.Overlay) DaySplit.PaneBackground = ThemeBrush("SolidBackgroundFillColorBaseBrush");
        RenderDays();
    }

    public CalendarViewModel ViewModel { get; }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        ViewModel.DaysChanged += ViewModel_DaysChanged;
        ViewModel.PropertyChanged += ViewModel_PropertyChanged;
        RenderDays();
        try
        {
            await ViewModel.LoadAsync();
        }
        catch (Exception ex)
        {
            App.MainWindow?.ShowError(Services.CrashReporter.Report(ex, "Opening calendar"));
        }
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        ViewModel.DaysChanged -= ViewModel_DaysChanged;
        ViewModel.PropertyChanged -= ViewModel_PropertyChanged;
        base.OnNavigatedFrom(e);
    }

    private void ViewModel_DaysChanged(object? sender, EventArgs e) => RenderDays();

    /// <summary>The week and agenda views mark the selected event, so redraw them when it changes.</summary>
    private void ViewModel_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(CalendarViewModel.SelectedEvent) && _view != CalendarViewMode.Month) RenderDays();
    }

    /// <summary>Today (the button also runs the view model's command): bring today to the top of the agenda.</summary>
    private void Today_Click(object sender, RoutedEventArgs e) => _agendaScrolledTo = null;

    private void ClosePanel_Click(object sender, RoutedEventArgs e) => DaySplit.IsPaneOpen = false;

    private async void Connect_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: CalendarAccountItem item })
        {
            await ViewModel.ConnectAsync(item);
        }
    }

    private void ErrorBar_Closed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        if (args.Reason == InfoBarCloseReason.CloseButton) ViewModel.DismissError();
    }

    /// <summary>Screen readers announce each cell as its date and event count.</summary>
    private static class AutomationPropertiesHelper
    {
        public static void SetName(Button cell, CalendarDayItem day)
        {
            var date = day.Date.ToString("D", System.Globalization.CultureInfo.CurrentCulture);
            var count = day.Events.Count switch { 0 => "no events", 1 => "1 event", var n => $"{n} events" };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(cell, $"{date}, {count}");
        }
    }
}
