using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace LauncherHub.Core
{
    /// <summary>
    /// One crash-safe file writer for the whole hub. Every state file is written to a unique
    /// sibling, flushed, then atomically replaced. A failed write leaves the previous file
    /// intact instead of truncating it, and parallel writers cannot share a temp name.
    /// </summary>
    internal static class AtomicFile
    {
        public static void WriteAllText(string path, string text, Encoding encoding = null)
        {
            if (string.IsNullOrEmpty(path)) throw new ArgumentException("path is empty", "path");

            var full = Path.GetFullPath(path);
            var dir = Path.GetDirectoryName(full);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);

            var tmp = full + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var stream = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (var writer = new StreamWriter(stream, encoding ?? new UTF8Encoding(false)))
                {
                    writer.Write(text ?? string.Empty);
                    writer.Flush();
                    // Flush the file data before the rename; otherwise a power loss can leave
                    // a valid name pointing at empty content.
                    stream.Flush(true);
                }

                if (!File.Exists(full))
                {
                    File.Move(tmp, full);
                    return;
                }

                try
                {
                    File.Replace(tmp, full, null, true);
                }
                catch (IOException)
                {
                    // A few filesystems do not support Replace; Copy is still better than
                    // writing the destination in place.
                    File.Copy(tmp, full, true);
                    File.Delete(tmp);
                }
                catch (PlatformNotSupportedException)
                {
                    File.Copy(tmp, full, true);
                    File.Delete(tmp);
                }
            }
            finally
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); }
                catch { }
            }
        }

        public static void WriteAllLines(string path, IEnumerable<string> lines, Encoding encoding = null)
        {
            var text = string.Join(Environment.NewLine, lines ?? new string[0]) + Environment.NewLine;
            WriteAllText(path, text, encoding);
        }
    }
}
