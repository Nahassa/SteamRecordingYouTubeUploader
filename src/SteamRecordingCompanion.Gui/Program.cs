using Avalonia;
using Avalonia.Media;

namespace SteamRecordingCompanion.Gui;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args) =>
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);

    /// <summary>Also used by the headless tests, so they render exactly what ships.</summary>
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithAppFont();

    /// <summary>
    /// Inter everywhere, bundled rather than taken from the system, so the window looks the same
    /// on every machine and in the screenshots taken of it on Linux.
    /// </summary>
    public static AppBuilder WithAppFont(this AppBuilder builder) =>
        builder
            .WithInterFont()
            .With(new FontManagerOptions { DefaultFamilyName = "fonts:Inter#Inter" });
}
