using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;

namespace SteamRecordingCompanion.Gui;

/// <summary>A message with an OK button. Avalonia has no message box of its own.</summary>
internal static class Dialog
{
    public static Task ShowAsync(Window owner, string title, string message)
    {
        var ok = new Button { Content = "OK", Classes = { "quiet" }, HorizontalAlignment = HorizontalAlignment.Right, MinWidth = 80, HorizontalContentAlignment = HorizontalAlignment.Center };
        var window = new Window
        {
            Title = title,
            Icon = owner.Icon,
            Width = 420,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel
            {
                Margin = new Thickness(20),
                Spacing = 16,
                Children =
                {
                    new TextBlock { Text = title, Classes = { "h2" } },
                    new TextBlock { Text = message, TextWrapping = Avalonia.Media.TextWrapping.Wrap },
                    ok,
                },
            },
        };
        ok.Click += (_, _) => window.Close();
        return window.ShowDialog(owner);
    }
}
