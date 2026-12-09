using Avalonia;
using Avalonia.Headless;
using SteamRecordingCompanion.Gui;

[assembly: AvaloniaTestApplication(typeof(SteamRecordingCompanion.Gui.Tests.TestApp))]

namespace SteamRecordingCompanion.Gui.Tests;

/// <summary>
/// The real App - same styles, same font - on the headless platform, drawn with Skia rather than
/// the headless stub so that a frame can be captured and looked at.
/// </summary>
public static class TestApp
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            .WithAppFont();
}
