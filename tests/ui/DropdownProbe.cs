// UI regression probe for the custom drop-down field (src\App\Fields.cs).
//
// It runs the real control in a real window and drives it with real mouse messages, because the
// bug it guards against lived in the windowing layer: the list used to be a modal dialog, which
// disables every other window of the thread, so a click outside the list did nothing at all and
// the whole window looked frozen. The probe checks that one outside click both dismisses the list
// and reaches the control underneath, and that pick / Escape / toggle / wheel still behave.
//
// Build and run it with tests\ui.ps1. Exit code 0 means every check passed.
using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using LauncherHub.App;

namespace LauncherHub.UiProbe
{
    internal static class ProbeProgram
    {
        [STAThread]
        private static int Main()
        {
            try { SetProcessDpiAwarenessContext(new IntPtr(-4)); }
            catch { }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            var form = new DropdownProbeForm();
            Application.Run(form);
            form.WaitDriver(4000);
            return form.Failures == 0 ? 0 : 1;
        }

        [DllImport("user32.dll")]
        private static extern bool SetProcessDpiAwarenessContext(IntPtr value);
    }

    internal sealed class DropdownProbeForm : Form
    {
        private const int RowHeight = 32;
        private const int PadY = 5;
        private const int WmClose = 0x0010;
        private const int WmKeyDown = 0x0100;
        private const int WmKeyUp = 0x0101;
        private const int WmLeftButtonDown = 0x0201;
        private const int WmLeftButtonUp = 0x0202;
        private const int WmMouseWheel = 0x020A;

        private static IntPtr s_form;

        private readonly FieldSelect _select;
        private readonly Control _target;
        private readonly ManualResetEvent _ready = new ManualResetEvent(false);
        private Thread _driver;
        private static int _targetClicks;
        private static int _targetDown;
        private static int _targetUp;
        private int _failures;
        private int _checks;

        public DropdownProbeForm()
        {
            Text = "Launcher Hub drop-down probe";
            AutoScaleMode = AutoScaleMode.None;
            StartPosition = FormStartPosition.Manual;
            Location = new Point(120, 120);
            ClientSize = new Size(460, 480);
            TopMost = true;
            BackColor = Color.FromArgb(245, 246, 250);

            _select = new FieldSelect();
            _select.SetBounds(24, 24, 280, 34);
            for (int i = 1; i <= 14; i++) _select.AddRange("Item " + i.ToString("00"));
            Controls.Add(_select);

            _target = new Panel();
            _target.BackColor = Color.FromArgb(215, 222, 234);
            // Kept clear of the open list (which reaches down to about y=358) so an outside
            // click really lands on this control instead of on a row.
            _target.SetBounds(24, 410, 140, 34);
            _target.MouseDown += delegate { Interlocked.Increment(ref _targetDown); };
            _target.MouseUp += delegate { Interlocked.Increment(ref _targetUp); };
            _target.Click += delegate { Interlocked.Increment(ref _targetClicks); };
            Controls.Add(_target);

            Shown += delegate
            {
                _ready.Set();
                _driver = new Thread(Run);
                _driver.IsBackground = true;
                _driver.Start();
            };
        }

        public int Failures { get { return _failures; } }

        public void WaitDriver(int milliseconds)
        {
            if (_driver != null) _driver.Join(milliseconds);
        }

        protected override bool ShowWithoutActivation
        {
            get { return true; }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            s_form = Handle;
        }

        private void Run()
        {
            try
            {
                if (!_ready.WaitOne(5000))
                {
                    Check("probe window becomes ready", false);
                    return;
                }
                Thread.Sleep(400);

                // 1. The list opens on a click and stays on screen.
                if (!OpenList("click on the field opens the list")) return;
                Check("list is capped at nine rows", PopupHeight() <= 9 * RowHeight + PadY * 2 + 2);
                Check("list stays inside the working area", PopupInsideScreen());

                // 2. The reported bug: one click outside must close the list and still act.
                ClickControl(_target);
                WaitClosed();
                Check("click on another control closes the list", !PopupOpen());
                Check("that same click reached the control", Volatile.Read(ref _targetDown) == 1);

                // 3. Clicking the field again closes instead of reopening.
                if (!OpenList("list reopens after the outside click")) return;
                ClickControl(_select);
                WaitClosed();
                Wait(400); // let the reopen guard expire before clicking the field again
                Check("click on the field itself closes the list", !PopupOpen());

                // 4. Picking a row with the mouse.
                if (!OpenList("list reopens for a pick")) return;
                Rectangle popup = PopupRect();
                ClickPopup(40, PadY + RowHeight * 2 + 15);
                WaitClosed();
                Check("row click closes the list", !PopupOpen());
                Check("row click selects that row", Ui(delegate { return _select.SelectedIndex; }) == 2);

                // 5. Escape closes without changing the selection.
                if (!OpenList("list reopens for Escape")) return;
                PostKey(Keys.Escape);
                if (!WaitClosed()) PostKey(Keys.Escape);
                WaitClosed();
                Check("Escape closes the list", !PopupOpen());
                Check("Escape leaves the selection alone", Ui(delegate { return _select.SelectedIndex; }) == 2);

                // 6. The wheel scrolls a list that does not fit.
                if (!OpenList("list reopens for scrolling")) return;
                popup = PopupRect();
                PostWheel(popup, -120);
                Wait(300);
                ClickPopup(40, 20);
                WaitClosed();
                Check("wheel scroll moves the rows", Ui(delegate { return _select.SelectedIndex; }) == 1);

                // 7. A click on empty space also dismisses, without pressing anything.
                if (!OpenList("list reopens for a background click")) return;
                ClickForm(24, 462);
                WaitClosed();
                Check("click on empty space closes the list", !PopupOpen());
                Check("background click presses nothing", Volatile.Read(ref _targetDown) == 1);

                Check("no drop-down window is left behind", !PopupOpen());
            }
            catch (Exception ex)
            {
                Check("probe ran without an exception (" + ex.GetType().Name + ": " + ex.Message + ")", false);
            }
            finally
            {
                ClosePopupIfAny();
                PostMessage(Handle, WmClose, IntPtr.Zero, IntPtr.Zero);
            }

            Console.WriteLine();
            Console.WriteLine(_failures == 0
                ? "RESULT ok checks=" + _checks
                : "RESULT fail checks=" + _checks + " failures=" + _failures);
        }

        private bool OpenList(string what)
        {
            if (PopupOpen()) ClosePopupIfAny();
            ClickControl(_select);
            for (int i = 0; i < 40; i++)
            {
                if (PopupOpen())
                {
                    Check(what, true);
                    return true;
                }
                Thread.Sleep(50);
            }
            Check(what, false);
            DumpWindows();
            return false;
        }


        private static void DumpWindows()
        {
            uint pid = (uint)System.Diagnostics.Process.GetCurrentProcess().Id;
            Console.WriteLine("  -- windows of this process --");
            EnumWindows(delegate(IntPtr h, IntPtr l)
            {
                uint owner;
                GetWindowThreadProcessId(h, out owner);
                if (owner != pid) return true;
                var cls = new System.Text.StringBuilder(64);
                GetClassName(h, cls, cls.Capacity);
                RECT r;
                GetWindowRect(h, out r);
                Console.WriteLine("  hwnd=0x" + h.ToString("X") + " class=" + cls + " visible=" + IsWindowVisible(h) +
                                  " rect=" + r.Left + "," + r.Top + "," + r.Right + "," + r.Bottom +
                                  (h == s_form ? " (form)" : ""));
                return true;
            }, IntPtr.Zero);
            Console.WriteLine("  -- end --");
        }

        private void Check(string name, bool ok)
        {
            _checks++;
            if (!ok) _failures++;
            Console.WriteLine((ok ? "PASS  " : "FAIL  ") + name);
        }

        // Input is posted to the target window instead of moving the real cursor: whatever the
        // user has in front (a full-screen game, for instance) would otherwise swallow the click,
        // and a test run must never pull the foreground away from them.
        private void ClickControl(Control control)
        {
            PostClick(control.Handle, control.Width / 2, control.Height / 2);
        }

        private void ClickForm(int x, int y)
        {
            PostClick(Handle, x, y);
        }

        private static void ClickPopup(int x, int y)
        {
            IntPtr h = PopupHandle();
            if (h != IntPtr.Zero) PostClick(h, x, y);
        }

        private static void PostClick(IntPtr hwnd, int x, int y)
        {
            IntPtr lparam = (IntPtr)((y << 16) | (x & 0xFFFF));
            PostMessage(hwnd, WmLeftButtonDown, (IntPtr)1, lparam);
            Thread.Sleep(60);
            PostMessage(hwnd, WmLeftButtonUp, IntPtr.Zero, lparam);
            Thread.Sleep(90);
        }

        private static void Wait(int ms)
        {
            Thread.Sleep(ms);
        }

        /// <summary>Waits until the popup is closed, so a slow CI runner cannot race the check.</summary>
        private static bool WaitClosed(int timeoutMs = 1500)
        {
            int started = unchecked(Environment.TickCount);
            while (PopupOpen())
            {
                if (unchecked(Environment.TickCount - started) >= timeoutMs) return false;
                Thread.Sleep(25);
            }
            return true;
        }

        private T Ui<T>(Func<T> read)
        {
            return (T)Invoke(read);
        }

        private static bool PopupOpen()
        {
            return PopupHandle() != IntPtr.Zero;
        }

        private static IntPtr PopupHandle()
        {
            IntPtr found = IntPtr.Zero;
            uint pid = (uint)System.Diagnostics.Process.GetCurrentProcess().Id;
            EnumWindows(delegate(IntPtr h, IntPtr l)
            {
                uint owner;
                GetWindowThreadProcessId(h, out owner);
                if (owner != pid || h == s_form || !IsWindowVisible(h)) return true;
                // A modal dialog disables its owner. The old popup used ShowDialog(owner), which
                // left the form disabled; counting only enabled windows lets this probe fail on
                // that regression instead of silently treating a disabled form as "the list".
                if (!IsWinFormsWindow(h) || !IsWindowEnabled(h)) return true;
                found = h;
                return false;
            }, IntPtr.Zero);
            return found;
        }


        private static bool IsWinFormsWindow(IntPtr h)
        {
            var buffer = new System.Text.StringBuilder(64);
            if (GetClassName(h, buffer, buffer.Capacity) == 0) return false;
            return buffer.ToString().StartsWith("WindowsForms10.", StringComparison.Ordinal);
        }

        private static Rectangle PopupRect()
        {
            IntPtr h = PopupHandle();
            if (h == IntPtr.Zero) return Rectangle.Empty;
            RECT r;
            if (!GetWindowRect(h, out r)) return Rectangle.Empty;
            return Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom);
        }

        private static int PopupHeight()
        {
            Rectangle r = PopupRect();
            return r.IsEmpty ? 0 : r.Height;
        }

        private static bool PopupInsideScreen()
        {
            Rectangle r = PopupRect();
            if (r.IsEmpty) return false;
            Rectangle area = Screen.FromHandle(PopupHandle()).WorkingArea;
            return r.Left >= area.Left && r.Top >= area.Top && r.Right <= area.Right;
        }

        private static void PostKey(Keys key)
        {
            IntPtr h = PopupHandle();
            if (h == IntPtr.Zero) return;
            PostMessage(h, WmKeyDown, (IntPtr)(int)key, IntPtr.Zero);
            PostMessage(h, WmKeyUp, (IntPtr)(int)key, IntPtr.Zero);
        }

        private static void PostWheel(Rectangle popup, int delta)
        {
            IntPtr h = PopupHandle();
            if (h == IntPtr.Zero) return;
            int x = popup.Left + popup.Width / 2;
            int y = popup.Top + popup.Height / 2;
            IntPtr wparam = (IntPtr)(delta << 16);
            IntPtr lparam = (IntPtr)((y << 16) | (x & 0xFFFF));
            PostMessage(h, WmMouseWheel, wparam, lparam);
        }

        private static void ClosePopupIfAny()
        {
            for (int i = 0; i < 10; i++)
            {
                IntPtr h = PopupHandle();
                if (h == IntPtr.Zero) return;
                PostMessage(h, WmClose, IntPtr.Zero, IntPtr.Zero);
                Thread.Sleep(120);
            }
        }

        private delegate bool EnumProc(IntPtr hWnd, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumProc callback, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool IsWindowEnabled(IntPtr hWnd);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(IntPtr hWnd, System.Text.StringBuilder name, int length);

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);

        [DllImport("user32.dll")]
        private static extern bool PostMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    }
}
