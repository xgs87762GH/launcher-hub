using System;
using System.Threading.Tasks;
using Avalonia;
using LauncherHub.Core;
using LauncherHub.Core.IO;
using LauncherHub.Platform.Desktop;

namespace LauncherHub.App;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        AppLog.Initialize(new DesktopAppPaths().LogsDirectory);
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            AppLog.Error("未处理的异常", e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            AppLog.Error("未观察的后台任务异常", e.Exception);
            e.SetObserved();
        };

        AppLog.Info("应用启动 v" + HubInfo.Version + "，参数 " + args.Length + " 个");
        try
        {
            BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }
        catch (Exception ex)
        {
            AppLog.Error("应用异常退出", ex);
            throw;
        }
        finally
        {
            AppLog.Info("应用退出");
        }
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
