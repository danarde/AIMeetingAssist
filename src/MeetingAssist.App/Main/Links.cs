using System.Diagnostics;
using System.Windows;
using Serilog;

namespace MeetingAssist.App.Main;

/// <summary>Web links on the pages. The address rides in the button's Tag.</summary>
public static class Links
{
    /// <summary>A Click handler: opens the sender's Tag in the default browser.</summary>
    public static void Open(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string url }) return;
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Could not open {Url}", url);
        }
    }
}
