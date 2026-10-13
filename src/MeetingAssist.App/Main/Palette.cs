using System.Windows;
using System.Windows.Media;

namespace MeetingAssist.App.Main;

/// <summary>
/// The application's colours by name (App.xaml). Looked up there rather than on a page, so a
/// window built in code, with a logical tree of its own, finds them too. A renamed key fails
/// here at runtime, not at build time.
/// </summary>
public static class Palette
{
    public static Brush Of(string key) => (Brush)Application.Current.FindResource(key);
}
