using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WinUIMail.Core.Sending;
using WinUIMail.Services;

namespace WinUIMail.Views;

// The Templates button: puts saved text in at the cursor, or saves this message as a template.
public sealed partial class ComposeWindow
{
    private async void TemplatesMenu_Opening(object sender, object e)
    {
        TemplatesMenu.Items.Clear();
        IReadOnlyList<MessageTemplate> templates;
        try
        {
            templates = await App.Services.GetRequiredService<TemplateStore>().GetAsync(TemplateKind.Template);
        }
        catch (Exception ex)
        {
            CrashReporter.Report(ex, "Loading templates");
            templates = [];
        }

        foreach (var template in templates)
        {
            var item = new MenuFlyoutItem { Text = template.Label };
            item.Click += (_, _) => InsertTemplate(template);
            TemplatesMenu.Items.Add(item);
        }
        if (templates.Count == 0) TemplatesMenu.Items.Add(new MenuFlyoutItem { Text = "No templates yet", IsEnabled = false });
        TemplatesMenu.Items.Add(new MenuFlyoutSeparator());
        var save = new MenuFlyoutItem { Text = "Save this message as a template…", Icon = new FontIcon { Glyph = "\uE74E" } };
        save.Click += async (_, _) => await SaveAsTemplateAsync();
        TemplatesMenu.Items.Add(save);
        var manage = new MenuFlyoutItem { Text = "Change templates…", Icon = new FontIcon { Glyph = "\uE713" } };
        manage.Click += (_, _) => App.MainWindow?.ShowSettings(SettingsPage.WritingName);
        TemplatesMenu.Items.Add(manage);
    }

    /// <summary>Puts the template's text in at the cursor, with its placeholders filled in; sets the subject if it's still empty.</summary>
    private void InsertTemplate(MessageTemplate template)
    {
        var to = AddressList.Parse(ViewModel.To).Addresses.FirstOrDefault();
        var me = ViewModel.SelectedAccount?.DisplayName;
        var today = DateOnly.FromDateTime(DateTime.Today);
        if (template.Subject is { } subject && string.IsNullOrWhiteSpace(ViewModel.Subject))
            ViewModel.Subject = TemplateText.Fill(subject, to, me, today);

        var text = TemplateText.Fill(template.Body, to, me, today).Replace("\n", "\r");
        var selection = Editor.Document.Selection;
        selection.SetText(TextSetOptions.None, text);
        selection.Collapse(false);
        Editor.Focus(FocusState.Programmatic);
    }

    private async Task SaveAsTemplateAsync()
    {
        var body = Typed().ToPlainText().TrimEnd();
        var draft = new MessageTemplate
        {
            Kind = TemplateKind.Template,
            Name = ViewModel.Subject,
            Subject = string.IsNullOrWhiteSpace(ViewModel.Subject) ? null : ViewModel.Subject,
            Body = body,
        };
        if (await TemplateEditor.EditAsync(Content.XamlRoot, draft) is { } saved)
            await App.Services.GetRequiredService<TemplateStore>().SaveAsync(saved);
    }
}
