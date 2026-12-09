using System.Collections.ObjectModel;
using System.Text.RegularExpressions;
using Avalonia.Controls;
using Avalonia.Media;
using SteamRecordingCompanion.Core.Execution;

namespace SteamRecordingCompanion.Gui;

/// <summary>One line of the log, coloured by level, with its link if it has one.</summary>
public sealed record LogLine(string Text, IBrush Brush, Uri? Link);

/// <summary>
/// The log, in a window of its own. Closing it hides it, so what it holds survives, and hands
/// focus back to the main window - see <see cref="HideToOwner"/>.
/// </summary>
public sealed partial class LogWindow : Window
{
    private readonly ObservableCollection<LogLine> _lines = new();
    private bool _closingForGood;

    public LogWindow()
    {
        InitializeComponent();
        Lines.ItemsSource = _lines;

        ClearButton.Click += (_, _) => _lines.Clear();
        CopyButton.Click += async (_, _) =>
        {
            if (Clipboard is { } clipboard && _lines.Count > 0)
                await clipboard.SetTextAsync(string.Join(Environment.NewLine, _lines.Select(l => l.Text)));
        };
        CloseButton.Click += (_, _) => HideToOwner();

        Closing += (_, e) =>
        {
            if (_closingForGood) return;
            e.Cancel = true;
            HideToOwner();
        };
    }

    /// <summary>Lets the window actually close, when the app does.</summary>
    public void CloseForGood()
    {
        _closingForGood = true;
        Close();
    }

    /// <summary>
    /// Hides the log and hands focus back to the main window.
    ///
    /// Hiding is not closing: Windows only returns focus to the owner when an owned window is
    /// destroyed. When a hidden window was the active one, Windows activates whatever is next in
    /// the z-order instead. Alt-tab away, come back through the log's taskbar button, close it,
    /// and that "next" window was the other app's.
    /// </summary>
    private void HideToOwner()
    {
        bool wasActive = IsActive;
        Hide();
        if (wasActive && Owner is Window { IsVisible: true } owner) owner.Activate();
    }

    public void Append(LogLevel level, string message)
    {
        Match url = Regex.Match(message, @"https?://\S+");
        _lines.Add(new LogLine(message, BrushFor(level),
            url.Success && Uri.TryCreate(url.Value, UriKind.Absolute, out Uri? link) ? link : null));
        Lines.ScrollIntoView(_lines.Count - 1);
    }

    /// <summary>The accent for a level, picked for the theme actually in use.</summary>
    private IBrush BrushFor(LogLevel level)
    {
        bool dark = ActualThemeVariant == Avalonia.Styling.ThemeVariant.Dark;
        return level switch
        {
            LogLevel.Success => new SolidColorBrush(dark ? Color.Parse("#4EC97B") : Color.Parse("#1A7F37")),
            LogLevel.Warning => new SolidColorBrush(dark ? Color.Parse("#E5A34F") : Color.Parse("#B26A00")),
            LogLevel.Error => new SolidColorBrush(dark ? Color.Parse("#F47174") : Color.Parse("#C02828")),
            _ => this.TryFindResource("Ink", ActualThemeVariant, out object? ink) && ink is IBrush brush ? brush : Brushes.Gray,
        };
    }
}
