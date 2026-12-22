using System;
using System.IO;
using System.Linq;
using System.Text;
using LauncherHub.Core.Logs;
using LauncherHub.Core.Manifests;
using Xunit;

namespace LauncherHub.Core.Tests;

public sealed class LogViewerTests
{
    private static string TempDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), "lh-log-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Fact]
    public void IncrementalReadKeepsPendingLineAndHandlesAppends()
    {
        string dir = TempDir();
        try
        {
            string path = Path.Combine(dir, "app.log");
            File.WriteAllText(path, "line1\nline2\n");
            LogTailer tailer = new(path);
            Assert.Equal(new[] { "line1", "line2" }, tailer.Tail().ToArray());
            Assert.Empty(tailer.ReadNew());

            File.AppendAllText(path, "line3\n");
            Assert.Equal(new[] { "line3" }, tailer.ReadNew().ToArray());
            Assert.Empty(tailer.ReadNew());

            File.AppendAllText(path, "par");
            Assert.Empty(tailer.ReadNew());
            File.AppendAllText(path, "tial\n");
            Assert.Equal(new[] { "partial" }, tailer.ReadNew().ToArray());
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void ReplacingWithLargerFileRestartsFromBeginning()
    {
        string dir = TempDir();
        try
        {
            string path = Path.Combine(dir, "app.log");
            File.WriteAllText(path, "old\n");
            LogTailer tailer = new(path);
            Assert.Equal(new[] { "old" }, tailer.Tail().ToArray());

            File.Delete(path);
            File.WriteAllText(path, "new-head\nline-2\nline-3\n");
            string[] lines = tailer.ReadNew().ToArray();
            Assert.True(tailer.LastReadReset);
            Assert.Contains("new-head", lines);
            Assert.Contains("line-3", lines);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void TruncationResetsOffset()
    {
        string dir = TempDir();
        try
        {
            string path = Path.Combine(dir, "app.log");
            File.WriteAllText(path, "one\ntwo\nthree\n");
            LogTailer tailer = new(path);
            tailer.Tail();
            File.WriteAllText(path, "x\n");
            string[] lines = tailer.ReadNew().ToArray();
            Assert.True(tailer.LastReadReset);
            Assert.Equal(new[] { "x" }, lines);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void MissingFileAppearsLaterAndDirectoryPicksNewestLog()
    {
        string dir = TempDir();
        try
        {
            string path = Path.Combine(dir, "later.log");
            LogTailer tailer = new(path);
            Assert.Empty(tailer.ReadNew());
            File.WriteAllText(path, "first\nsecond\n");
            Assert.Equal(new[] { "first", "second" }, tailer.ReadNew().ToArray());

            string other = Path.Combine(dir, "app.log");
            File.WriteAllText(other, "app\n");
            File.SetLastWriteTimeUtc(other, DateTime.UtcNow.AddMinutes(5));
            Assert.Equal(other, LogTailer.Resolve(dir, dir));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void ForResolvesManifestLogRelativeToWorkingDirectory()
    {
        string dir = TempDir();
        try
        {
            string logDir = Path.Combine(dir, "logs");
            Directory.CreateDirectory(logDir);
            string log = Path.Combine(logDir, "app.log");
            File.WriteAllText(log, "hello\n");
            AppManifest app = new() { Id = "x", WorkingDirectory = dir };
            app.Run.Log = "logs/app.log";
            LogTailer? tailer = LogTailer.For(app);
            Assert.NotNull(tailer);
            Assert.Equal(Path.GetFullPath(log), tailer.FilePath);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void MessagesAreClassifiedAndUrlsTrimmed()
    {
        Assert.Equal(LogLineKind.Error, LogText.Classify("TypeError: boom"));
        Assert.Equal(LogLineKind.Error, LogText.Classify("command failed"));
        Assert.Equal(LogLineKind.Warn, LogText.Classify("(node:1) ExperimentalWarning: x"));
        Assert.Equal(LogLineKind.Muted, LogText.Classify("  at startService (file:///app.js:1:2)"));
        Assert.Equal(LogLineKind.Success, LogText.Classify("service started"));
        Assert.Equal(LogLineKind.Success, LogText.Classify("listening on port 80"));
        Assert.Equal(LogLineKind.Normal, LogText.Classify("plain line"));

        var spans = LogText.FindUrls("see https://example.com/a. and http://localhost:8080/x?y=1).");
        Assert.Equal(2, spans.Count);
        Assert.Equal("https://example.com/a", "see https://example.com/a. and http://localhost:8080/x?y=1).".Substring(spans[0].Start, spans[0].Length));
        Assert.Equal("http://localhost:8080/x?y=1", "see https://example.com/a. and http://localhost:8080/x?y=1).".Substring(spans[1].Start, spans[1].Length));
    }
}
