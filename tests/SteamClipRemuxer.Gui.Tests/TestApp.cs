using Avalonia;
using Avalonia.Headless;
using SteamClipRemuxer.Gui;

[assembly: AvaloniaTestApplication(typeof(SteamClipRemuxer.Gui.Tests.TestApp))]

namespace SteamClipRemuxer.Gui.Tests;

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
