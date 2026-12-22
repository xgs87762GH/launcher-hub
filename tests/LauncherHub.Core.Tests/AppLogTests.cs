using System;
using System.IO;
using LauncherHub.Core.IO;
using Xunit;

namespace LauncherHub.Core.Tests;

public sealed class AppLogTests
{
    [Fact]
    public void DisabledLogNeverThrows()
    {
        AppLog.Reset();
        AppLog.Info("ignored");
        AppLog.Warn("ignored");
        AppLog.Error("ignored", new InvalidOperationException("boom"));
        Assert.Null(AppLog.CurrentFilePath);
    }

    [Fact]
    public void WritesFormattedEntriesAndExceptionDetails()
    {
        string dir = TempDir();
        try
        {
            AppLog.Initialize(dir, "launcher.log");
            AppLog.Info("hello");
            AppLog.Error("failed", new InvalidOperationException("bad state"));

            string text = File.ReadAllText(AppLog.CurrentFilePath!);
            Assert.Contains("[INFO] hello", text);
            Assert.Contains("[ERROR] failed :: InvalidOperationException: bad state", text);
        }
        finally
        {
            AppLog.Reset();
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void RotatesOnceWhenFileExceedsLimit()
    {
        string dir = TempDir();
        try
        {
            AppLog.Initialize(dir, "launcher.log", maxBytes: 4096);
            string line = new('x', 200);
            for (int i = 0; i < 60; i++) AppLog.Info(line);

            string path = AppLog.CurrentFilePath!;
            Assert.True(File.Exists(path));
            Assert.True(File.Exists(path + ".1"));
            Assert.True(new FileInfo(path).Length <= 4096);
        }
        finally
        {
            AppLog.Reset();
            Directory.Delete(dir, true);
        }
    }

    private static string TempDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), "lh-applog-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }
}
