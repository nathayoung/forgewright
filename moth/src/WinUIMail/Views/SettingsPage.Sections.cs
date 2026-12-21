using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using WinUIMail.Models;

namespace WinUIMail.Views;

// Settings shows one section at a time, picked from a list on the left, or from a drop-down when the page is narrow.
public sealed partial class SettingsPage
{
    public const string ReadingName = "Reading", WritingName = "Writing";

    /// <summary>Below this page width the list becomes a drop-down.</summary>
    private const double SectionListMinPageWidth = 720;

    private IReadOnlyList<SettingsSection> _sections = [];

    /// <summary>Set before opening Settings to land on a section instead of the last one used.</summary>
    public static string? OpenAt { get; set; }

    private void SetUpSections()
    {
        _sections =
        [
            new("Overview", "\uE946", OverviewSection),
            new("Accounts", "\uE715", AccountsSection),
            new("Appearance", "\uE790", AppearanceSection),
            new(ReadingName, "\uE8C3", ReadingSection),
            new(WritingName, "\uE70F", WritingSection),
            new("Notifications and background", "\uEA8F", NotificationsSection),
            new("Rules", "\uE71C", RulesSection),
            new("Calendar", "\uE787", CalendarSection),
            new("Packages", "\uE7B8", PackagesSection),
            new("People", "\uE77B", PeopleSection),
            new("Tasks", "\uE73A", TasksSection),
            new("Import and export", "\uE8B5", TransferSection),
            new("Keyboard", "\uE765", KeyboardSection),
            new("Agents", "\uE99A", AgentsSection),
            new("About", "\uE897", AboutSection),
        ];
        SectionList.ItemsSource = SectionCombo.ItemsSource = _sections;
        ShowSection(OpenAt ?? _settings.SettingsSection);
        OpenAt = null;
    }

    /// <summary>Shows a section by its name; the first one if there is none with that name.</summary>
    public void ShowSection(string? name) => ShowSection(_sections.FirstOrDefault(s => s.Name == name) ?? _sections[0]);

    private void ShowSection(SettingsSection section)
    {
        foreach (var s in _sections) s.Content.Visibility = s == section ? Visibility.Visible : Visibility.Collapsed;
        SectionTitle.Text = section.Name;
        SectionList.SelectedItem = SectionCombo.SelectedItem = section;
        SectionList.ScrollIntoView(section);
        PageScroller.ChangeView(null, 0, null, disableAnimation: true);
        if (_settings.SettingsSection != section.Name) _settings.SettingsSection = section.Name;
    }

    private void Section_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // Each of the two controls is also set from here, so only a real change goes on.
        if (e.AddedItems is [SettingsSection section] && section.Content.Visibility != Visibility.Visible) ShowSection(section);
    }

    private void SectionList_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.Item is SettingsSection section) AutomationProperties.SetName(args.ItemContainer, section.Name);
    }

    private void Page_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        var wide = e.NewSize.Width >= SectionListMinPageWidth;
        SectionPane.Visibility = SectionTitle.Visibility = wide ? Visibility.Visible : Visibility.Collapsed;
        NarrowHeader.Visibility = wide ? Visibility.Collapsed : Visibility.Visible;
    }
}
