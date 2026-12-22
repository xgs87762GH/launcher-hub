using Avalonia;
using Avalonia.Headless;
using LauncherHub.App;

[assembly: AvaloniaTestApplication(typeof(LauncherHub.App.Tests.TestAppBuilder))]

namespace LauncherHub.App.Tests;

public static class TestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = true })
            .WithInterFont();
}
