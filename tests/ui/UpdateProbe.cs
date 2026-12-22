using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using LauncherHub.Core;

namespace LauncherHub.UiProbe
{
    /// <summary>
    /// Contract for the version reminder: version ordering, both feed shapes (GitHub release
    /// and a tiny self-hosted manifest), the 12-hour cache, DPAPI token storage and error
    /// handling. A loopback TCP server keeps the test offline and deterministic.
    /// </summary>
    internal static class ProbeProgram
    {
        private static int _passed;
        private static int _failed;
        private static TcpListener _listener;
        private static volatile string _body = "";
        private static volatile string _status = "200 OK";
        private static volatile bool _stop;

        private static void Check(string name, bool ok, string detail = "")
        {
            if (ok)
            {
                _passed++;
                Console.WriteLine("PASS  " + name);
            }
            else
            {
                _failed++;
                Console.WriteLine("FAIL  " + name + (string.IsNullOrEmpty(detail) ? "" : "  (" + detail + ")"));
            }
        }

        private static int Main()
        {
            Console.WriteLine("update probe");
            var root = Path.Combine(Path.GetTempPath(), "lh-update-probe-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            var cache = Path.Combine(root, "update.json");

            int order;
            Check("newer feed is newer", UpdateService.TryCompareVersions("0.16.0", "0.17.0", out order) && order < 0);
            Check("same version compares equal", UpdateService.TryCompareVersions("v0.16.0", "0.16.0", out order) && order == 0);
            Check("numeric parts compare correctly", UpdateService.TryCompareVersions("0.16.10", "0.16.2", out order) && order > 0);
            Check("suffix is ignored", UpdateService.TryCompareVersions("0.16.1", "0.16.1-beta", out order) && order == 0);
            Check("garbage version rejected", !UpdateService.TryCompareVersions("abc", "0.16.0", out order));
            Check("normalize strips v and suffix", UpdateService.NormalizeVersion("v1.2.3-beta") == "1.2.3");

            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            int port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            var url = "http://127.0.0.1:" + port + "/feed";
            var server = new Thread(Serve) { IsBackground = true };
            server.Start();

            try
            {
                // Use versions far above the shipped one so a version bump never turns the
                // "newer feed" assertions into "same version" assertions.
                _body = "{\"version\":\"99.0.0\",\"url\":\"https://example.test/release\",\"notes\":\"notes\"}";
                var first = UpdateService.CheckAsync(url, "", cache, true, UpdateService.DefaultInterval, 5000)
                    .GetAwaiter().GetResult();
                Check("manifest accepted", first.Ok && first.HasUpdate, first.Error);
                Check("manifest version", first.LatestVersion == "99.0.0", first.LatestVersion);
                Check("manifest url kept", first.Url == "https://example.test/release", first.Url);
                Check("cache written", File.Exists(cache));
                Check("cache not from old state", !first.FromCache);

                var cached = UpdateService.CheckAsync(url, "", cache, false, UpdateService.DefaultInterval, 5000)
                    .GetAwaiter().GetResult();
                Check("second call uses cache", cached.FromCache && cached.HasUpdate);

                _body = "{\"tag_name\":\"v99.1.0\",\"html_url\":\"https://github.com/x/y/releases/tag/v99.1.0\"," +
                        "\"body\":\"release notes\",\"published_at\":\"2026-12-15T00:00:00Z\"}";
                var github = UpdateService.CheckAsync(url, "", cache, true, UpdateService.DefaultInterval, 5000)
                    .GetAwaiter().GetResult();
                Check("github release accepted", github.Ok && github.HasUpdate, github.Error);
                Check("github version", github.LatestVersion == "99.1.0", github.LatestVersion);
                Check("github notes", github.Notes == "release notes", github.Notes);

                _body = "{\"version\":\"99.2.0\",\"url\":\"https://example.test/pre\",\"prerelease\":true}";
                var pre = UpdateService.CheckAsync(url, "", cache, true, UpdateService.DefaultInterval, 5000)
                    .GetAwaiter().GetResult();
                Check("prerelease is not offered", pre.Ok && !pre.HasUpdate, pre.LatestVersion);

                _body = "{\"version\":\"" + HubInfo.Version + "\",\"url\":\"https://example.test/same\"}";
                var same = UpdateService.CheckAsync(url, "", cache, true, UpdateService.DefaultInterval, 5000)
                    .GetAwaiter().GetResult();
                Check("same version is not an update", same.Ok && !same.HasUpdate);

                _body = "not json";
                var bad = UpdateService.CheckAsync(url, "", cache, true, UpdateService.DefaultInterval, 5000)
                    .GetAwaiter().GetResult();
                Check("bad json reports error", !bad.Ok && bad.Error.IndexOf("JSON", StringComparison.OrdinalIgnoreCase) >= 0, bad.Error);

                _status = "404 Not Found";
                _body = "{\"message\":\"Not Found\"}";
                var missing = UpdateService.CheckAsync(url, "", cache, true, UpdateService.DefaultInterval, 5000)
                    .GetAwaiter().GetResult();
                Check("404 explains private repo", !missing.Ok && missing.Error.IndexOf("404", StringComparison.Ordinal) >= 0, missing.Error);
                _status = "200 OK";

                UpdateService.SaveToken(cache, "ghp_example_token");
                Check("token roundtrip", UpdateService.TokenFor(cache) == "ghp_example_token");
                var tokenFile = Path.Combine(root, "update-token.dat");
                Check("token file exists", File.Exists(tokenFile));
                Check("token is not plaintext", File.Exists(tokenFile) &&
                    File.ReadAllText(tokenFile).IndexOf("ghp_example_token", StringComparison.Ordinal) < 0);
                UpdateService.SaveToken(cache, "");
                Check("token clear removes file", !File.Exists(tokenFile));

                File.WriteAllText(cache, "not a cache");
                Check("corrupt cache ignored", UpdateStore.Load(cache).LatestVersion == "");
            }
            finally
            {
                _stop = true;
                try { _listener.Stop(); } catch { }
                try { Directory.Delete(root, true); } catch { }
            }

            Console.WriteLine();
            Console.WriteLine("result: " + _passed + " passed, " + _failed + " failed");
            Console.WriteLine(_failed == 0 ? "RESULT ok" : "RESULT failed");
            return _failed == 0 ? 0 : 1;
        }

        private static void Serve()
        {
            while (!_stop)
            {
                try
                {
                    using (var client = _listener.AcceptTcpClient())
                    {
                        client.ReceiveTimeout = 3000;
                        var stream = client.GetStream();
                        var buffer = new byte[4096];
                        var request = new StringBuilder();
                        while (request.ToString().IndexOf("\r\n\r\n", StringComparison.Ordinal) < 0)
                        {
                            int n = stream.Read(buffer, 0, buffer.Length);
                            if (n <= 0) break;
                            request.Append(Encoding.ASCII.GetString(buffer, 0, n));
                            if (request.Length > 64 * 1024) break;
                        }

                        var body = Encoding.UTF8.GetBytes(_body ?? "");
                        var head = "HTTP/1.1 " + _status + "\r\n" +
                            "Content-Type: application/json; charset=utf-8\r\n" +
                            "Content-Length: " + body.Length + "\r\n" +
                            "Connection: close\r\n\r\n";
                        var headBytes = Encoding.ASCII.GetBytes(head);
                        stream.Write(headBytes, 0, headBytes.Length);
                        stream.Write(body, 0, body.Length);
                        stream.Flush();
                    }
                }
                catch
                {
                    // Listener stopped, or a client went away; the test loop decides the verdict.
                    if (_stop) return;
                }
            }
        }
    }
}
