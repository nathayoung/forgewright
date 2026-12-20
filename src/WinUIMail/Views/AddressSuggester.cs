using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Windows.System;
using WinUIMail.Core.Mail;
using WinUIMail.Core.Model;
using WinUIMail.Core.Sending;

namespace WinUIMail.Views;

/// <summary>
/// Suggests addresses under a To/Cc/Bcc box while typing, from people in the mail on this PC (people written to
/// rank first). Up/Down pick, Enter or Tab take one, Esc closes. Taking one replaces the address being typed
/// (the text after the last comma or semicolon) and adds "; " for the next.
/// </summary>
public sealed class AddressSuggester
{
    private readonly TextBox _box;
    private readonly Func<ContactSuggestions?> _contacts;
    private readonly Popup _popup;
    private readonly ListView _list;
    private bool _writing;

    private AddressSuggester(TextBox box, Func<ContactSuggestions?> contacts)
    {
        _box = box;
        _contacts = contacts;
        _list = new ListView
        {
            SelectionMode = ListViewSelectionMode.Single,
            IsItemClickEnabled = true,
            AllowFocusOnInteraction = false, // the box keeps the keyboard
            MaxHeight = 280,
        };
        _list.ItemClick += (_, e) => Take((Suggestion)e.ClickedItem);
        var border = new Border
        {
            Child = _list,
            Padding = new Thickness(0, 4, 0, 4),
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Background = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["AcrylicInAppFillColorDefaultBrush"],
            BorderBrush = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["SurfaceStrokeColorFlyoutBrush"],
        };
        _popup = new Popup { Child = border, IsLightDismissEnabled = false, ShouldConstrainToRootBounds = false };

        box.TextChanged += (_, _) => Update();
        box.PreviewKeyDown += Box_PreviewKeyDown;
        box.LostFocus += (_, _) => _popup.IsOpen = false;
        box.SizeChanged += (_, _) => border.Width = box.ActualWidth;
    }

    /// <summary>Hooks suggestions to a box. <paramref name="contacts"/> returns null until they have loaded.</summary>
    public static void Attach(TextBox box, Func<ContactSuggestions?> contacts) => _ = new AddressSuggester(box, contacts);

    private sealed record Suggestion(EmailAddress Address)
    {
        public override string ToString() => string.IsNullOrWhiteSpace(Address.Name) || Address.Name == Address.Address
            ? Address.Address
            : $"{Address.Name}  ({Address.Address})";
    }

    private void Update()
    {
        if (_writing || _box.FocusState == FocusState.Unfocused || _box.IsReadOnly) return;
        var (start, typed) = CurrentToken();
        var contacts = _contacts();
        if (contacts is null || typed.Length < 1 || start + typed.Length < _box.SelectionStart - 1)
        {
            _popup.IsOpen = false;
            return;
        }

        var already = AddressList.Parse(_box.Text[..start]).Addresses.Select(a => a.Address);
        var found = contacts.Suggest(typed, 8, already);
        if (found.Count == 0)
        {
            _popup.IsOpen = false;
            return;
        }

        _list.ItemsSource = found.Select(a => new Suggestion(a)).ToList();
        _list.SelectedIndex = 0;
        if (!_popup.IsOpen)
        {
            _popup.XamlRoot = _box.XamlRoot;
            var at = _box.TransformToVisual(null).TransformPoint(new Windows.Foundation.Point(0, _box.ActualHeight + 2));
            _popup.HorizontalOffset = at.X;
            _popup.VerticalOffset = at.Y;
            ((Border)_popup.Child).Width = _box.ActualWidth;
            _popup.IsOpen = true;
        }
    }

    /// <summary>Where the address being typed starts (after the last separator outside quotes) and its text.</summary>
    private (int Start, string Text) CurrentToken()
    {
        var text = _box.Text;
        var start = 0;
        var inQuotes = false;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '"') inQuotes = !inQuotes;
            else if (text[i] is ',' or ';' && !inQuotes) start = i + 1;
        }
        var token = text[start..];
        var trimmed = token.TrimStart();
        return (start + token.Length - trimmed.Length, trimmed.TrimEnd());
    }

    private void Box_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (!_popup.IsOpen) return;
        var count = _list.Items.Count;
        switch (e.Key)
        {
            case VirtualKey.Down:
                _list.SelectedIndex = (_list.SelectedIndex + 1) % count;
                _list.ScrollIntoView(_list.SelectedItem);
                e.Handled = true;
                break;
            case VirtualKey.Up:
                _list.SelectedIndex = (_list.SelectedIndex - 1 + count) % count;
                _list.ScrollIntoView(_list.SelectedItem);
                e.Handled = true;
                break;
            case VirtualKey.Enter:
            case VirtualKey.Tab:
                if (_list.SelectedItem is Suggestion pick)
                {
                    Take(pick);
                    e.Handled = true;
                }
                break;
            case VirtualKey.Escape:
                _popup.IsOpen = false;
                e.Handled = true;
                break;
        }
    }

    private void Take(Suggestion pick)
    {
        var (start, _) = CurrentToken();
        var text = _box.Text[..start].TrimEnd();
        if (text.Length > 0) text += " ";
        text += AddressList.Format([pick.Address]) + "; ";
        _writing = true;
        try
        {
            _box.Text = text;
            _box.SelectionStart = text.Length;
        }
        finally
        {
            _writing = false;
        }
        _popup.IsOpen = false;
        _box.Focus(FocusState.Keyboard);
    }
}
