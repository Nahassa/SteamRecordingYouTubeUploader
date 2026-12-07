using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Styling;
using Avalonia.Threading;
using SteamClipRemuxer.Core.Execution;
using Xunit;

namespace SteamClipRemuxer.Gui.Tests;

/// <summary>
/// Renders each window to a PNG, so a layout change can be looked at before it ships. Writes
/// only when SCREENSHOT_DIR is set; otherwise these still run, as a check that every window
/// renders without throwing.
/// </summary>
public class Screenshots : IDisposable
{
    private readonly SampleLibrary _library = new();

    public Screenshots()
    {
        foreach (SampleLibrary.Sample sample in SampleLibrary.Default()) _library.Write(sample);
    }

    public void Dispose()
    {
        _library.Dispose();
        GC.SuppressFinalize(this);
    }

    private static void Settle()
    {
        for (int i = 0; i < 30; i++)
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(10);
        }
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
    }

    private static void Save(Window window, string name)
    {
        Settle();
        using var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        if (Environment.GetEnvironmentVariable("SCREENSHOT_DIR") is { Length: > 0 } dir)
        {
            Directory.CreateDirectory(dir);
            frame!.Save(Path.Combine(dir, name + ".png"));
        }
    }

    private MainWindow Main(ThemeVariant theme)
    {
        Application.Current!.RequestedThemeVariant = theme;
        var window = new MainWindow(_library.State(s => s.KillHighlightsOnly = true)) { Width = 1280, Height = 780 };
        window.Show();
        Settle();

        // One whole clip among the reels, to show a mixed run.
        var rows = ((IEnumerable<ClipRow>)window.FindControl<ListBox>("Clips")!.ItemsSource!).ToList();
        rows.Single(r => r.Detail.StartsWith("Nuke", StringComparison.Ordinal)).Mode = ClipMode.Whole;
        rows.Single(r => r.Detail.StartsWith("Dust", StringComparison.Ordinal)).IsChecked = true;
        rows.Single(r => r.Detail.StartsWith("Dust", StringComparison.Ordinal)).Mode = ClipMode.Whole;
        window.FindControl<NumericUpDown>("Outro")!.Value = 6;
        return window;
    }

    [AvaloniaFact]
    public void Main_window_dark() => Save(Main(ThemeVariant.Dark), "main-dark");

    [AvaloniaFact]
    public void Main_window_light() => Save(Main(ThemeVariant.Light), "main-light");

    /// <summary>An unedited two-minute clip, cut to its kills, with the per-clip choice showing.</summary>
    [AvaloniaFact]
    public void Main_window_short_reel_dark()
    {
        var day = new DateTimeOffset(2026, 12, 5, 0, 0, 0, TimeSpan.Zero);
        _library.Write(new SampleLibrary.Sample("Overpass", 730, day.AddHours(23), 120,
            new[] { (1, 70.0, 1), (1, 95, 2) }, Avalonia.Media.Color.Parse("#556677")));

        MainWindow window = Main(ThemeVariant.Dark);
        var list = window.FindControl<ListBox>("Clips")!;
        var rows = ((IEnumerable<ClipRow>)list.ItemsSource!).ToList();
        list.SelectedItem = rows.Single(r => r.Detail.StartsWith("Overpass", StringComparison.Ordinal));
        Settle();
        window.FindControl<ScrollViewer>("InspectorScroll")?.ScrollToEnd();
        Save(window, "main-short-reel-dark");
    }

    [AvaloniaFact]
    public void Settings_naming_dark()
    {
        Application.Current!.RequestedThemeVariant = ThemeVariant.Dark;
        var window = new SettingsWindow(
            _library.State().Settings, null, SettingsPage.Naming) { Width = 900, Height = 760 };
        window.Show();
        Save(window, "settings-naming-dark");
    }

    [AvaloniaFact]
    public void Settings_library_light()
    {
        Application.Current!.RequestedThemeVariant = ThemeVariant.Light;
        var window = new SettingsWindow(
            _library.State().Settings, null, SettingsPage.Library) { Width = 900, Height = 660 };
        window.Show();
        Save(window, "settings-library-light");
    }

    [AvaloniaFact]
    public void Narrow_main_window()
    {
        Application.Current!.RequestedThemeVariant = ThemeVariant.Dark;
        MainWindow window = Main(ThemeVariant.Dark);
        window.Width = 900;
        window.Height = 640;
        Save(window, "main-narrow-dark");
    }
}
