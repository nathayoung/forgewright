using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Moth.Core.Todo;
using Moth.Models;
using Moth.ViewModels;

namespace Moth.Views;

/// <summary>The Tasks page. Lists, sync and saving live in <see cref="TasksViewModel"/>.</summary>
public sealed partial class TasksPage : Page
{
    /// <summary>Below this width the list pane is replaced by a list picker above the tasks.</summary>
    private const double NarrowWidth = 640;

    public TasksPage()
    {
        ViewModel = App.Services.GetRequiredService<TasksViewModel>();
        InitializeComponent();
        Loaded += async (_, _) => await ViewModel.LoadAsync();
    }

    public TasksViewModel ViewModel { get; }

    private void RootGrid_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        var narrow = e.NewSize.Width < NarrowWidth;
        ListColumn.Width = narrow ? new GridLength(0) : new GridLength(280);
        ListPane.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
        NarrowListPicker.Visibility = narrow ? Visibility.Visible : Visibility.Collapsed;
        ListTitle.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
    }

    private static TaskRowItem? RowOf(object sender) => (sender as FrameworkElement)?.Tag as TaskRowItem;

    private async void QuickAddBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != Windows.System.VirtualKey.Enter) return;
        e.Handled = true;
        var text = QuickAddBox.Text;
        QuickAddBox.Text = string.Empty;
        await ViewModel.AddQuickAsync(text);
    }

    private async void New_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.SelectedList is not { IsFlaggedEmail: false } list) return;
        await TaskEditor.EditAsync(XamlRoot, null, ViewModel.EditableLists, list.Id, (listId, typed) => _ = ViewModel.SaveNewAsync(listId, typed));
    }

    private async void Task_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not TaskRowItem row) return;
        if (row.Message is { } message)
        {
            if (App.MainWindow is { } window) await window.OpenMessageFromPageAsync(message.Id, window.ShowTasks);
            return;
        }
        if (row.Task is not { } task) return;

        await EditAsync(task, task.ListId);
    }

    private Task EditAsync(TodoItem task, long listId, TodoItem? typed = null) =>
        TaskEditor.EditAsync(XamlRoot, task, ViewModel.EditableLists, listId,
            (chosen, changed) => _ = ViewModel.SaveAsync(task, chosen, changed),
            () => _ = ViewModel.DeleteAsync(task), typed);

    /// <summary>Opens what couldn't be saved in the editor again.</summary>
    private async void Retry_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.TakeFailed() is not { } failed) return;
        if (failed.Existing is { } task) await EditAsync(task, failed.ListId, failed.Typed);
        else
            await TaskEditor.EditAsync(XamlRoot, null, ViewModel.EditableLists, failed.ListId,
                (listId, typed) => _ = ViewModel.SaveNewAsync(listId, typed), typed: failed.Typed);
    }

    private async void Done_Click(object sender, RoutedEventArgs e)
    {
        if (RowOf(sender) is { } row) await ViewModel.ToggleDoneAsync(row);
    }

    private async void Star_Click(object sender, RoutedEventArgs e)
    {
        if (RowOf(sender) is { } row) await ViewModel.ToggleStarAsync(row);
    }

    private async void Connect_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is FeatureAccountItem item) await ViewModel.ConnectAsync(item);
    }

    private void ErrorBar_Closed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        if (args.Reason == InfoBarCloseReason.CloseButton) ViewModel.DismissError();
    }
}
