using System;
using System.Drawing;
using LauncherHub.App;

namespace LauncherHub.UiProbe
{
    /// <summary>
    /// Layout contract for the dashboard page. The page paints itself, so the only thing worth
    /// asserting without a window is the geometry: cards must not overlap, the grid must use the
    /// width it has, and a long list must scroll instead of spilling.
    /// </summary>
    internal static class ProbeProgram
    {
        private static int _passed;
        private static int _failed;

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
            Console.WriteLine("dashboard probe");

            var full = DashboardLayout.Build(1296, 839, 6, 0);
            Check("four kpis", full.Kpis.Count == 4, "count=" + full.Kpis.Count);
            Check("apps card spans inner width", full.AppsCard.Width == 1296 - DashboardLayout.Pad * 2,
                "width=" + full.AppsCard.Width);
            Check("six apps use four columns", full.Columns == 4 && full.Tiles.Count == 6,
                "cols=" + full.Columns + " tiles=" + full.Tiles.Count);
            Check("apps card grows by two rows", full.AppsCard.Height == 50 + 2 * 62 + 10 + 16,
                "height=" + full.AppsCard.Height);
            Check("no scroll for six apps", !full.Scrollable && full.ScrollMax == 0);

            Check("band starts below apps card", full.ActivityCard.Top == full.AppsCard.Bottom + DashboardLayout.Gap,
                "activity=" + full.ActivityCard.Top + " apps=" + full.AppsCard.Bottom);
            Check("activity and automation do not overlap",
                full.ActivityCard.Right + DashboardLayout.Gap == full.AutomationCard.Left,
                "activity.right=" + full.ActivityCard.Right + " auto.left=" + full.AutomationCard.Left);
            Check("band stays inside the page", full.ActivityCard.Bottom <= 839 - 18,
                "bottom=" + full.ActivityCard.Bottom);
            Check("automation card hugs the right padding", full.AutomationCard.Right == 1296 - DashboardLayout.Pad,
                "right=" + full.AutomationCard.Right);
            Check("activity card is wider than automation", full.ActivityCard.Width > full.AutomationCard.Width,
                "a=" + full.ActivityCard.Width + " b=" + full.AutomationCard.Width);

            Check("kpi hit inside first card", full.HitTestKpi(new Point(full.Kpis[0].X + 4, full.Kpis[0].Y + 4)) == 0);
            Check("kpi hit outside", full.HitTestKpi(new Point(5, 5)) == -1);
            Check("tile hit inside first tile",
                full.HitTestTile(new Point(full.Tiles[0].X + 3, full.Tiles[0].Y + 3)) == 0);
            Check("tile hit outside the grid", full.HitTestTile(new Point(2, 2)) == -1);

            var many = DashboardLayout.Build(1296, 839, 20, 0);
            Check("twenty apps keep two visible rows", many.AppsViewport.Height == 62 * 2 + 10,
                "viewport=" + many.AppsViewport.Height);
            Check("twenty apps scroll", many.Scrollable && many.ScrollMax > 0, "max=" + many.ScrollMax);
            Check("scroll clamps", DashboardLayout.Build(1296, 839, 20, 99999).Scroll == many.ScrollMax);
            Check("scrolled tiles move up", DashboardLayout.Build(1296, 839, 20, 100).Tiles[0].Y == many.Tiles[0].Y - 100);

            var narrow = DashboardLayout.Build(980, 640, 6, 0);
            Check("narrow window keeps cards positive",
                narrow.AppsCard.Width > 0 && narrow.ActivityCard.Width > 0 && narrow.AutomationCard.Width > 0);
            Check("narrow window still fits the band", narrow.ActivityCard.Bottom <= 640 - 18,
                "bottom=" + narrow.ActivityCard.Bottom);
            Check("narrow band clears the apps card", narrow.ActivityCard.Top >= narrow.AppsCard.Bottom,
                "band=" + narrow.ActivityCard.Top + " apps=" + narrow.AppsCard.Bottom);

            var empty = DashboardLayout.Build(1296, 839, 0, 0);
            Check("empty state link sits inside its card",
                empty.AppsViewport.Contains(empty.EmptyAddLink), empty.EmptyAddLink.ToString());
            Check("empty state has no tiles", empty.Tiles.Count == 0 && empty.Columns >= 1);

            Console.WriteLine();
            Console.WriteLine("result: " + _passed + " passed, " + _failed + " failed");
            Console.WriteLine(_failed == 0 ? "RESULT ok" : "RESULT failed");
            return _failed == 0 ? 0 : 1;
        }
    }
}
