using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using MeetingAssist.App.Interop;
using Serilog;

namespace MeetingAssist.App.Main;

/// <summary>
/// The one modal the main window uses, for both confirmations and name prompts. Hand-built
/// rather than <c>MessageBox</c> for a single reason: it gets the same capture exclusion as its
/// owner, so nothing this app puts on screen is ever visible to a screen share. <c>MessageBox</c>
/// would open a top-level window that cannot be excluded after the fact, and a modal box would
/// also swallow panic hide until it was dismissed.
/// </summary>
public sealed class Dialogs(Window owner)
{
    /// <summary>The dialog on screen, if any, so panic hide can take it down too.</summary>
    private Window? _open;

    /// <summary>Cancels the dialog on screen, if there is one.</summary>
    public void CloseOpen() => _open?.Close();

    public bool Confirm(string message, string title) => Ask(message, title, input: null);

    /// <summary>A one-line text prompt, or null if it was cancelled or left empty.</summary>
    public string? Prompt(string message, string title)
    {
        var box = new TextBox { Margin = new Thickness(0, 10, 0, 14), MinWidth = 340 };
        return Ask(message, title, box) ? Trimmed(box.Text) : null;

        static string? Trimmed(string value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    /// <summary>Returns true when accepted, false when cancelled.</summary>
    private bool Ask(string message, string title, TextBox? input)
    {
        var ok = new Button { Content = "OK", Width = 90, IsDefault = true, Margin = new Thickness(0, 0, 8, 0) };
        var cancel = new Button { Content = "Cancel", Width = 90, IsCancel = true };

        var dialog = new Window
        {
            Title = title,
            SizeToContent = SizeToContent.WidthAndHeight,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = owner,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            Background = owner.Background,
            MaxWidth = 520,
            // A code-created window does not inherit the owner's theme, so without this its
            // buttons and text box render in light chrome on the dark background above.
            // ThemeMode is still marked experimental; MainWindow and ProbeWindow.xaml already
            // rely on it, so the API is load-bearing either way.
#pragma warning disable WPF0001
            ThemeMode = ThemeMode.Dark
#pragma warning restore WPF0001
        };

        dialog.SourceInitialized += (_, _) =>
        {
            var (excluded, detail) = WindowInterop.TryExcludeFromCapture(WindowInterop.HandleOf(dialog));
            if (!excluded) Log.Error("Dialog is NOT hidden from screen sharing: {Detail}", detail);
        };

        ok.Click += (_, _) => dialog.DialogResult = true;

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right
        };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);

        var panel = new StackPanel { Margin = new Thickness(20) };
        panel.Children.Add(new TextBlock
        {
            Text = message,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, input is null ? 16 : 0),
            Foreground = (Brush)Application.Current.FindResource("Ink")
        });

        if (input is not null) panel.Children.Add(input);
        panel.Children.Add(buttons);

        dialog.Content = panel;

        // Before the window is shown there is nothing to focus; Loaded is the first moment the
        // caret can actually land in the box.
        if (input is not null) dialog.Loaded += (_, _) => input.Focus();

        _open = dialog;
        try
        {
            return dialog.ShowDialog() == true;
        }
        finally
        {
            _open = null;
        }
    }
}
