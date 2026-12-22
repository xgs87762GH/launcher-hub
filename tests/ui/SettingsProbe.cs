// UI regression probe for the settings page binding cache.
//
// Switching to the settings page used to rebuild every custom control on each visit,
// which made navigation visibly slow. The page now reuses its controls when nothing
// changed, but still rebuilds when the underlying apps/settings change.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Reflection;
using System.Windows.Forms;
using LauncherHub.App;
using LauncherHub.Core;

namespace LauncherHub.SettingsProbe
{
    internal static class ProbeProgram
    {
        private static int _checks;
        private static int _failures;

        [STAThread]
        private static int Main()
        {
            try
            {
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);

                var form = new Form
                {
                    Width = 1000,
                    Height = 800,
                    ShowInTaskbar = false,
                    StartPosition = FormStartPosition.Manual,
                    Location = new Point(-4000, -4000)
                };
                var view = new SettingsView { Dock = DockStyle.Fill };
                form.Controls.Add(view);
                form.CreateControl();

                var settings = HubSettings.Default();
                var apps = new List<AppManifest>();
                Bind(view, settings, apps);
                var canvas = Canvas(view);
                object first = canvas.Controls[0];
                int count = canvas.Controls.Count;

                Bind(view, settings, apps);
                Check("same data keeps settings controls", ReferenceEquals(first, canvas.Controls[0]));
                Check("same data does not rebuild controls", canvas.Controls.Count == count);

                Bind(view, settings, new List<AppManifest> { new AppManifest { Id = "probe", Name = "Probe" } });
                Check("changed app list rebuilds settings", !ReferenceEquals(first, canvas.Controls[0]));
                form.Dispose();
            }
            catch (Exception ex)
            {
                Check("settings probe ran without exception (" + ex.GetType().Name + ": " + ex.Message + ")", false);
            }

            Console.WriteLine();
            Console.WriteLine(_failures == 0
                ? "RESULT ok checks=" + _checks
                : "RESULT fail checks=" + _checks + " failures=" + _failures);
            return _failures == 0 ? 0 : 1;
        }

        private static void Check(string name, bool ok)
        {
            _checks++;
            if (!ok) _failures++;
            Console.WriteLine((ok ? "PASS  " : "FAIL  ") + name);
        }

        private static void Bind(SettingsView view, HubSettings settings, List<AppManifest> apps)
        {
            view.Bind(settings, apps, OnChanged, null);
        }

        private static void OnChanged(string key)
        {
        }

        private static Panel Canvas(SettingsView view)
        {
            var field = typeof(SettingsView).GetField("_canvas", BindingFlags.Instance | BindingFlags.NonPublic);
            if (field == null) throw new InvalidOperationException("SettingsView._canvas not found");
            return (Panel)field.GetValue(view);
        }
    }
}
