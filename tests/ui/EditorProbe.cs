// Regression probe for the manifest editor (src\App\AppEditorDialog.cs) and the pure helpers
// behind it (src\Core\AppEditing.cs). It runs the real dialog without showing it modally and
// drives the actual controls, so port synchronisation, validation and saving are exercised
// through the same code paths the user sees.
//
// Build and run with tests\editor.ps1. Exit code 0 means every check passed.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Text;
using System.Windows.Forms;
using LauncherHub.App;
using LauncherHub.Core;

namespace LauncherHub.EditorProbe
{
    internal static class EditorProbeProgram
    {
        [STAThread]
        private static int Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            string work = Path.Combine(Path.GetTempPath(), "lh-editor-probe-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            try
            {
                return Run(work);
            }
            catch (Exception ex)
            {
                Console.WriteLine("FAIL  probe crashed: " + ex.GetType().Name + ": " + ex.Message);
                Console.WriteLine("RESULT fail checks=0 failures=1");
                return 1;
            }
            finally
            {
                try { if (Directory.Exists(work)) Directory.Delete(work, true); } catch { }
            }
        }

        private static int _checks;
        private static int _failures;

        private static void Check(string name, bool ok, string detail = null)
        {
            _checks++;
            if (!ok) _failures++;
            Console.WriteLine((ok ? "PASS  " : "FAIL  ") + name + (ok || string.IsNullOrEmpty(detail) ? "" : "  [" + detail + "]"));
        }

        private static int Run(string work)
        {
            string project = Path.Combine(work, "project");
            string scripts = Path.Combine(project, "scripts");
            string apps = Path.Combine(work, "apps");
            Directory.CreateDirectory(scripts);
            Directory.CreateDirectory(apps);
            File.WriteAllText(Path.Combine(project, "launcher.json"), "{}");
            string start = Path.Combine(scripts, "start.cmd");
            string stop = Path.Combine(scripts, "stop.cmd");
            string status = Path.Combine(scripts, "status.cmd");
            File.WriteAllText(start, "@echo off\r\n");
            File.WriteAllText(stop, "@echo off\r\n");
            File.WriteAllText(status, "@echo off\r\n");

            // ---------------------------------------------------------- path inference
            Check("script under scripts/ infers project root",
                string.Equals(Path.GetFullPath(project), Path.GetFullPath(AppEditPaths.InferProjectRoot(start) ?? ""), StringComparison.OrdinalIgnoreCase));
            Check("script in project root infers its own directory",
                string.Equals(Path.GetFullPath(project), Path.GetFullPath(AppEditPaths.InferProjectRoot(Path.Combine(project, "run.ps1")) ?? ""), StringComparison.OrdinalIgnoreCase));
            Check("folder infers itself",
                string.Equals(Path.GetFullPath(project), Path.GetFullPath(AppEditPaths.InferProjectRoot(project) ?? ""), StringComparison.OrdinalIgnoreCase));
            Check("launcher.json inside a launcher/ folder maps to the project above",
                string.Equals(Path.GetFullPath(project), Path.GetFullPath(AppEditPaths.InferProjectRoot(Path.Combine(project, "launcher.json")) ?? ""), StringComparison.OrdinalIgnoreCase));

            string launcherDirProject = Path.Combine(work, "wrapped");
            Directory.CreateDirectory(Path.Combine(launcherDirProject, "launcher"));
            File.WriteAllText(Path.Combine(launcherDirProject, "launcher", "launcher.json"), "{}");
            Check("launcher/launcher.json maps to parent project",
                string.Equals(Path.GetFullPath(launcherDirProject), Path.GetFullPath(AppEditPaths.InferProjectRoot(Path.Combine(launcherDirProject, "launcher", "launcher.json")) ?? ""), StringComparison.OrdinalIgnoreCase));

            Check("path inside root becomes relative",
                string.Equals(Path.Combine("scripts", "start.cmd"), AppEditPaths.NormalizeScriptPath(start, project), StringComparison.OrdinalIgnoreCase));
            Check("path outside root stays absolute",
                string.Equals(Path.GetFullPath(stop), AppEditPaths.NormalizeScriptPath(stop, Path.Combine(work, "elsewhere")), StringComparison.OrdinalIgnoreCase));

            Check("shell detected from extension", AppEditPaths.DetectShell(start) == ShellKind.Cmd
                && AppEditPaths.DetectShell("a.PS1") == ShellKind.PowerShell
                && AppEditPaths.DetectShell("app.exe") == ShellKind.Direct
                && AppEditPaths.DetectShell("readme.md") == null);
            Check("cmd command for simple relative path",
                string.Equals("scripts\\start.cmd", AppEditPaths.CommandForScript("scripts\\start.cmd", ShellKind.Cmd), StringComparison.Ordinal));
            Check("cmd command quotes paths with spaces",
                string.Equals("\"my scripts\\start.cmd\"", AppEditPaths.CommandForScript("my scripts\\start.cmd", ShellKind.Cmd), StringComparison.Ordinal));

            var siblings = AppEditPaths.FindSiblingCommands(project, ShellKind.Cmd);
            Check("sibling stop/status scripts found", siblings.ContainsKey("stop") && siblings.ContainsKey("status"));
            Check("sibling commands are project-relative",
                siblings.ContainsKey("stop") && string.Equals("scripts\\stop.cmd", siblings["stop"], StringComparison.OrdinalIgnoreCase));

            // ---------------------------------------------------------- port sync
            var syncApp = MakeApp(apps, "demo-web", project, "scripts\\start.cmd", 18080);
            syncApp.Health.Url = "http://127.0.0.1:18080/health";
            syncApp.HomeUrl = "http://127.0.0.1:18080/";
            syncApp.Run.Env["PORT"] = "18080";
            var changed = AppEditPorts.Sync(syncApp, 18080, 19090, true);
            Check("sync updates ports list", syncApp.Ports.Count == 1 && syncApp.Ports[0] == 19090);
            Check("sync updates health port", syncApp.Health.Port == 19090);
            Check("sync updates local homeUrl", syncApp.HomeUrl == "http://127.0.0.1:19090/", syncApp.HomeUrl);
            Check("sync updates health url", syncApp.Health.Url == "http://127.0.0.1:19090/health", syncApp.Health.Url);
            Check("sync updates PORT env", syncApp.Run.Env["PORT"] == "19090", syncApp.Run.Env["PORT"]);
            Check("sync reports changed fields", changed.Contains("ports") && changed.Contains("homeUrl") && changed.Contains("health.url") && changed.Contains("run.env.PORT"));

            var remote = MakeApp(apps, "demo-remote", project, "scripts\\start.cmd", 18080);
            remote.HomeUrl = "https://example.test:18080/";
            remote.Health.Url = "https://example.test:18080/health";
            var remoteChanged = AppEditPorts.Sync(remote, 18080, 19090, true);
            Check("sync leaves remote homeUrl alone", remote.HomeUrl == "https://example.test:18080/", remote.HomeUrl);
            Check("sync updates declared health url", remote.Health.Url == "https://example.test:19090/health", remote.Health.Url);
            Check("sync still updates declared ports", remote.Ports[0] == 19090 && remote.Health.Port == 19090);
            Check("sync reports health.url but not homeUrl", remoteChanged.Contains("health.url") && !remoteChanged.Contains("homeUrl"));
            Check("remote url port replacement is refused",
                AppEditPorts.ChangeUrlPort("https://example.test:18080/", 8080, 9090) == "https://example.test:18080/");
            Check("local url detection", AppEditPorts.IsLocalUrl("http://localhost:1/") && AppEditPorts.IsLocalUrl("http://[::1]:1/") && !AppEditPorts.IsLocalUrl("https://example.test/"));

            // ---------------------------------------------------------- unknown-field preservation
            string unknownPath = Path.Combine(apps, "future-app.json");
            File.WriteAllText(unknownPath, "{\"schema\":\"launcher-hub/v1\",\"id\":\"future-app\",\"name\":\"Future\",\"futureTop\":{\"x\":1},\"run\":{\"shell\":\"powershell\",\"start\":\"start.ps1\",\"futureRun\":true},\"health\":{\"kind\":\"none\",\"futureHealth\":[1,2]}}", new UTF8Encoding(false));
            var store = new ManifestStore(apps);
            var future = AppManifest.FromJson(ManifestStore.ToMap(syncApp));
            future.Id = "future-app";
            future.JsonPath = unknownPath;
            future.Ports = new List<int> { 19090 };
            future.Name = "Future edited";
            string savedPath = store.SavePreservingUnknown(future, unknownPath);
            string saved = File.ReadAllText(unknownPath, Encoding.UTF8);
            Check("save preserving unknown fields succeeds", File.Exists(savedPath) && string.Equals(savedPath, unknownPath, StringComparison.OrdinalIgnoreCase), savedPath);
            Check("unknown top field preserved", saved.Contains("futureTop"));
            Check("unknown run field preserved", saved.Contains("futureRun"));
            Check("unknown health field preserved", saved.Contains("futureHealth"));
            Check("edited name saved", saved.Contains("Future edited"));

            // ---------------------------------------------------------- real dialog
            var app = MakeApp(apps, "demo-web", project, "scripts\\start.cmd", 18080);
            app.Health.Url = "http://127.0.0.1:18080/health";
            app.HomeUrl = "http://127.0.0.1:18080/";
            app.Run.Env["PORT"] = "18080";
            File.WriteAllText(app.JsonPath, JsonWriter.Pretty(ManifestStore.ToMap(app)), new UTF8Encoding(false));
            Check("probe app has PORT env", app.Run.Env.ContainsKey("PORT"));
            var cloned = AppManifest.FromJson(ManifestStore.ToMap(app));
            Check("manifest clone keeps PORT env", cloned.Run.Env.ContainsKey("PORT"), cloned.Run.Env.Count.ToString());

            using (var owner = new Form { Text = "editor probe owner", ShowInTaskbar = false, Width = 200, Height = 100 })
            {
                owner.StartPosition = FormStartPosition.Manual;
                owner.Location = new Point(40, 40);
                owner.Show();
                using (var dlg = new AppEditorDialog(app))
                {
                    dlg.StartPosition = FormStartPosition.Manual;
                    dlg.Location = new Point(60, 60);
                    dlg.Show(owner);
                    Application.DoEvents();
                    Check("dialog fits the working area",
                        dlg.ClientSize.Width <= Screen.PrimaryScreen.WorkingArea.Width && dlg.ClientSize.Height <= Screen.PrimaryScreen.WorkingArea.Height);
                    dlg.TestSetPort(19090);
                    Application.DoEvents();
                    Check("dialog updates homeUrl on port change", dlg.TestHomeUrl == "http://127.0.0.1:19090/", dlg.TestHomeUrl);
                    Check("dialog updates health url on port change", dlg.TestHealthUrl == "http://127.0.0.1:19090/health", dlg.TestHealthUrl);
                    Check("dialog updates health port on port change", dlg.TestHealthPort == 19090, dlg.TestHealthPort.ToString());
                    dlg.TestName = "示例站点（已编辑）";
                    AppManifest result = null;
                    try { result = dlg.TestSave(); }
                    catch (Exception ex) { Check("dialog save runs without exception", false, ex.Message); }
                    Check("dialog save returns manifest", result != null, result == null ? dlg.TestError : null);
                    if (result != null)
                    {
                        Check("saved name", result.Name == "示例站点（已编辑）", result.Name);
                        Check("saved ports list", result.Ports.Count == 1 && result.Ports[0] == 19090);
                        Check("saved homeUrl", result.HomeUrl == "http://127.0.0.1:19090/", result.HomeUrl);
                        Check("saved health url", result.Health.Url == "http://127.0.0.1:19090/health", result.Health.Url);
                        Check("saved health port", result.Health.Port == 19090);
                        Check("saved PORT env", result.Run.Env.ContainsKey("PORT") && result.Run.Env["PORT"] == "19090", result.Run.Env.ContainsKey("PORT") ? result.Run.Env["PORT"] : "(missing)");
                        Check("saved relative start script kept", result.Run.Start == "scripts\\start.cmd", result.Run.Start);
                    }
                }
                owner.Close();
            }

            // A remote homeUrl must stay untouched while a local health URL still follows the port.
            var remoteApp = MakeApp(apps, "demo-remote", project, "scripts\\start.cmd", 18080);
            remoteApp.HomeUrl = "https://example.test:18080/";
            remoteApp.Health.Url = "http://127.0.0.1:18080/health";
            remoteApp.JsonPath = Path.Combine(apps, "demo-remote.json");
            using (var owner2 = new Form { Text = "editor probe owner 2", ShowInTaskbar = false, Width = 200, Height = 100 })
            {
                owner2.StartPosition = FormStartPosition.Manual;
                owner2.Location = new Point(40, 40);
                owner2.Show();
                using (var dlg2 = new AppEditorDialog(remoteApp))
                {
                    dlg2.StartPosition = FormStartPosition.Manual;
                    dlg2.Location = new Point(60, 60);
                    dlg2.Show(owner2);
                    dlg2.TestSetPort(19091);
                    Check("dialog keeps remote homeUrl", dlg2.TestHomeUrl == "https://example.test:18080/", dlg2.TestHomeUrl);
                    Check("dialog still updates local health url", dlg2.TestHealthUrl == "http://127.0.0.1:19091/health", dlg2.TestHealthUrl);
                }
                owner2.Close();
            }

            // Working directory supplied by the user is respected by save.
            var workDirApp = MakeApp(apps, "demo-work", project, "scripts\\start.cmd", 18080);
            workDirApp.JsonPath = Path.Combine(apps, "demo-work.json");
            using (var owner3 = new Form { Text = "editor probe owner 3", ShowInTaskbar = false, Width = 200, Height = 100 })
            {
                owner3.StartPosition = FormStartPosition.Manual;
                owner3.Location = new Point(40, 40);
                owner3.Show();
                using (var dlg3 = new AppEditorDialog(workDirApp))
                {
                    dlg3.StartPosition = FormStartPosition.Manual;
                    dlg3.Location = new Point(60, 60);
                    dlg3.Show(owner3);
                    Check("dialog loads working directory", dlg3.TestWorkDir == project, dlg3.TestWorkDir);
                    Check("dialog loads relative start", dlg3.TestStart == "scripts\\start.cmd", dlg3.TestStart);
                }
                owner3.Close();
            }

            Console.WriteLine();
            Console.WriteLine(_failures == 0 ? "RESULT ok checks=" + _checks : "RESULT fail checks=" + _checks + " failures=" + _failures);
            return _failures == 0 ? 0 : 1;
        }

        private static AppManifest MakeApp(string appsDir, string id, string project, string start, int port)
        {
            var app = new AppManifest();
            app.Schema = "launcher-hub/v1";
            app.Id = id;
            app.Name = id;
            app.Profile = AppManifest.ProfileService;
            app.WorkingDirectory = project;
            app.Run.Shell = ShellKind.Cmd;
            app.Run.Start = start;
            app.Run.Stop = "scripts\\stop.cmd";
            app.Run.Status = "scripts\\status.cmd";
            app.Run.TimeoutSeconds = 30;
            app.Ports = new List<int> { port };
            app.Health.Kind = ProbeSpec.KindHttp;
            app.Health.Host = "127.0.0.1";
            app.Health.Port = port;
            app.Health.Url = "http://127.0.0.1:" + port + "/";
            app.Health.TimeoutMs = 1000;
            app.Health.ExpectStatus = 200;
            app.JsonPath = Path.Combine(appsDir, id + ".json");
            return app;
        }
    }
}
