using System.Collections.Generic;
using Avalonia.Headless.XUnit;
using LauncherHub.App.Views;
using LauncherHub.Core.Registration;
using Xunit;

namespace LauncherHub.App.Tests;

public sealed class RegistrationPreviewTests
{
    [AvaloniaFact]
    public static void PreviewWindowSelectsOnlyImportableItems()
    {
        List<RegisterResult> results = new()
        {
            new RegisterResult
            {
                Input = @"C:\apps\demo",
                Id = "demo",
                Name = "Demo",
                Kind = RegisterKind.ScriptDir,
                Registered = true,
                Reason = "预览通过",
            },
            new RegisterResult
            {
                Input = @"C:\apps\notes.txt",
                Kind = RegisterKind.Rejected,
                Reason = "不支持",
            },
        };
        RegistrationPreviewWindow window = new(results);
        try
        {
            Assert.Equal(new[] { @"C:\apps\demo" }, window.SelectedPaths);
            Assert.False(window.Overwrite);
        }
        finally
        {
            window.Close();
        }
    }
}
