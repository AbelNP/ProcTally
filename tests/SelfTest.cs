// Usage: SelfTest.exe <empty output folder>
using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;
using ProcTally;

static class SelfTest
{
    static int failed;
    static void Check(string name, bool ok, string detail)
    {
        Console.WriteLine((ok ? "PASS " : "FAIL ") + name + "  " + detail);
        if (!ok) failed++;
    }
    static T Get<T>(object f, string n) { return (T)f.GetType().GetField(n, BindingFlags.NonPublic | BindingFlags.Instance).GetValue(f); }
    static void Shot(Form f, string path)
    {
        using (var b = new Bitmap(f.Width, f.Height)) { f.DrawToBitmap(b, new Rectangle(0, 0, f.Width, f.Height)); b.Save(path); }
    }
    static bool Fits(Form f, params string[] names)
    {
        return names.All(n =>
        {
            var c = Get<Control>(f, n);
            var q = f.RectangleToClient(c.RectangleToScreen(c.ClientRectangle));
            return q.Width > 0 && q.Height > 0 && f.ClientRectangle.Contains(q);
        });
    }
    static void Pump(double seconds)
    {
        var w = Stopwatch.StartNew();
        while (w.Elapsed.TotalSeconds < seconds) { Application.DoEvents(); Thread.Sleep(10); }
    }

    [STAThread]
    static int Main(string[] a)
    {
        if (a.Length == 1 && a[0] == "/burn") { var w = Stopwatch.StartNew(); while (w.Elapsed.TotalSeconds < 6) { } return 0; }
        string dir = a[0];
        var me = Process.GetCurrentProcess();

        // Known load: one thread spinning for the whole measurement; plus a child that starts later.
        bool go = true;
        var t = new Thread(() => { while (go) { } });
        byte[] block = null;
        var s = new Sampler();
        me.Refresh(); var cpu0 = me.TotalProcessorTime;
        s.Start();
        t.Start();
        Thread.Sleep(2000); s.Sample();
        var child = Process.Start(new ProcessStartInfo(Assembly.GetExecutingAssembly().Location, "/burn") { UseShellExecute = false });
        int childPid = child.Id;
        block = new byte[200 << 20]; for (int i = 0; i < block.Length; i += 4096) block[i] = 1;
        for (int i = 0; i < 4; i++) { Thread.Sleep(2000); s.Sample(); }
        me.Refresh(); double truth = (me.TotalProcessorTime - cpu0).TotalSeconds;
        go = false; t.Join(); child.WaitForExit();
        GC.KeepAlive(block);

        var mine = s.Stats(true).First(x => x.Pid == me.Id);
        double got = s.AvgCpu(mine), want = truth / s.Seconds / Environment.ProcessorCount * 100;
        Check("known load matches OS process time", Math.Abs(got - want) < 0.5, string.Format("got {0:0.00}% want {1:0.00}%", got, want));
        var kid = s.Stats(true).FirstOrDefault(x => x.Pid == childPid);
        double kidSec = kid == null ? 0 : kid.CpuTicks / 1e7;
        Check("process started mid-run is counted", kidSec > 3 && kidSec < 6.5, kidSec.ToString("0.00") + " CPU s");
        Check("200 MB allocation shows as growth", Math.Abs(Report.MB(mine.PwsDelta) - 200) < 25, Report.MB(mine.PwsDelta).ToString("0") + " MB");
        double sum = s.Stats(false).Sum(x => s.AvgCpu(x));
        Check("process sum is close to total CPU", Math.Abs(sum - s.CpuAvg) < 6, string.Format("sum {0:0.0}% total {1:0.0}% unattributed {2:0.0}%", sum, s.CpuAvg, s.CpuUnattributed));
        Check("PID and name views agree", Math.Abs(s.Stats(true).Sum(x => (double)x.CpuTicks) - s.Stats(false).Sum(x => (double)x.CpuTicks)) < 1, "");
        double wsDiff = 0, wsAll = 0;
        var nt = Native.ReadProcesses().ToDictionary(x => x.Pid);
        var ps = Process.GetProcesses();
        foreach (var p in ps) { ProcInfo i; if (nt.TryGetValue(p.Id, out i)) { wsAll += p.WorkingSet64; wsDiff += Math.Abs(p.WorkingSet64 - i.WorkingSet); } }
        Check("working sets match .NET", wsDiff / wsAll < 0.02, (100 * wsDiff / wsAll).ToString("0.00") + "% difference over " + ps.Length + " processes");
        Check("private working set is within working set", nt.Values.All(x => x.PrivateWorkingSet <= x.WorkingSet), "");
        int cpuUnreadable = ps.Count(p => { try { return p.Id != 0 && p.TotalProcessorTime.Ticks < 0; } catch { return p.Id != 0; } });
        Console.WriteLine("INFO protected processes Get-Process cannot time but we can: " + cpuUnreadable);

        // Long-run bounds.
        var map = new System.Collections.Generic.Dictionary<string, Stat>();
        for (int i = 0; i < 5000; i++)
        {
            map["p" + i] = new Stat { Name = "p" + i, CpuTicks = i, Samples = 1, PwsSum = 10, Count = i % 100 == 0 ? 1 : 0 };
            if (i % 700 == 0) Sampler.Prune(map, 500);
        }
        Sampler.Prune(map, 500);
        Check("ended entries are bounded", map.Count <= 50 + 500 + 1, map.Count + " of 5000 kept");
        Check("merging preserves CPU total and running programs", map.Values.Sum(x => x.CpuTicks) == 4999L * 5000 / 2 && map.Values.Count(x => x.Count == 1) == 50 && map.ContainsKey("p4999"), "");
        while (s.Points.Count < 20000) s.Points.Add(new SysPoint());
        s.Sample();
        Check("chart points are bounded", s.Points.Count == 10000, s.Points.Count + "");

        var o = new ViewOptions { Include = Path.GetFileNameWithoutExtension(me.MainModule.FileName), PerPid = true, Top = 0 };
        Check("include filter", o.Rows(s).Count == 2, o.Rows(s).Count + " rows");
        o = new ViewOptions { Exclude = "svchost", Top = 10, Sort = SortKey.Memory };
        var r = o.Rows(s);
        Check("exclude, top 10, memory sort", r.Count == 10 && r.All(x => x.Name != "svchost") && r.Zip(r.Skip(1), (x, y) => x.AvgPws >= y.AvgPws).All(x => x), "");
        o.SingleCore = true;
        Check("single-core basis", o.CpuScale == Environment.ProcessorCount, "x" + o.CpuScale);

        // Drive the real window through a 0.2-minute run with auto-save.
        File.WriteAllLines(Path.Combine(dir, "settings.ini"), new[] { "duration=5", "custom=0.2", "interval=0", "lowLoad=0", "autoStart=0", "autoSave=1", "top=99", "junk" });
        Application.EnableVisualStyles();
        var f = new MainForm(dir);
        var rf = Get<ResultForm>(f, "results");
        var lv = Get<ListView>(rf, "list");
        Check("settings load, bad value ignored", Get<ComboBox>(f, "duration").SelectedIndex == 5 && Get<ComboBox>(rf, "top").SelectedIndex == 1, "");
        f.ShowInTaskbar = false; f.Show(); Pump(0.3);
        Check("autoStart=0 does not start", !f.Running, "");
        Shot(f, Path.Combine(dir, "idle.png"));
        Check("main window layout", Fits(f, "custom", "interval", "start", "listBtn", "settingsBtn", "chart", "status"), f.Width + " x " + f.Height);
        me.Refresh(); var ui0 = me.TotalProcessorTime; var sw = Stopwatch.StartNew();
        var go2 = Get<Button>(f, "start");
        go2.PerformClick();
        Pump(3.5); Shot(f, Path.Combine(dir, "running.png"));
        Check("list window closed while running", !rf.Visible && go2.Text == "停止", "");
        Get<Button>(f, "listBtn").PerformClick(); Pump(0.2);
        string snap = Get<Label>(rf, "header").Text; int snapRows = lv.Items.Count;
        Shot(rf, Path.Combine(dir, "snapshot.png"));
        Pump(2.2);
        Check("snapshot on demand, not live", rf.Visible && snapRows == 25 && Get<Label>(rf, "header").Text == snap, "");
        Get<Button>(rf, "refresh").PerformClick();
        Check("refresh button updates snapshot", Get<Label>(rf, "header").Text != snap, "");
        rf.Close();
        Check("closing the list keeps measuring", !rf.Visible && f.Running, "");
        while (f.Running && sw.Elapsed.TotalSeconds < 20) Pump(0.1);
        me.Refresh();
        Console.WriteLine("INFO monitor's own CPU at 1 s interval: " + ((me.TotalProcessorTime - ui0).TotalSeconds / sw.Elapsed.TotalSeconds / Environment.ProcessorCount * 100).ToString("0.00") + "%");
        var fs = Get<Sampler>(f, "sampler");
        Check("window run ends on time", !f.Running && Math.Abs(fs.Seconds - 12) < 0.6 && fs.Samples == 12, fs.Seconds.ToString("0.00") + " s, " + fs.Samples + " samples");
        var tray = Get<NotifyIcon>(f, "tray"); var verdict = Get<Label>(f, "verdict");
        Check("completion notifies, no list pop-up", !rf.Visible && verdict.Visible && tray.BalloonTipText == verdict.Text, verdict.Text);
        Check("verdict layout", Fits(f, "verdict", "status", "lowLoad"), f.Width + " x " + f.Height);
        Get<Button>(f, "listBtn").PerformClick(); Pump(0.2);
        Check("list opens on request", rf.Visible && lv.Items.Count == 25, "");
        Check("all columns fit", lv.Columns.Cast<ColumnHeader>().Sum(x => x.Width) <= lv.ClientSize.Width, "");
        Pump(0.2); Shot(f, Path.Combine(dir, "done.png")); Shot(rf, Path.Combine(dir, "list.png"));
        Get<ComboBox>(rf, "group").SelectedIndex = 1; Get<ComboBox>(rf, "sort").SelectedIndex = 2; Get<ComboBox>(rf, "top").SelectedIndex = 3;
        rf.Size = rf.MinimumSize; Pump(0.2);
        Check("list window minimum layout", Fits(rf, "exclude", "save", "header", "list") && lv.Height >= 80 && lv.Items.Count > 100, "list height " + lv.Height + ", " + lv.Items.Count + " rows");
        Shot(rf, Path.Combine(dir, "list_small.png"));
        var csv = Directory.GetFiles(Path.Combine(dir, "Reports"), "*.csv");
        var raw = csv.Length == 1 ? File.ReadAllBytes(csv[0]) : new byte[3];
        Check("auto-saved CSV with BOM", raw[0] == 0xEF && raw[1] == 0xBB && raw[2] == 0xBF, raw.Length + " bytes");
        Report.Save(Path.Combine(dir, "report.txt"), fs, new ViewOptions { Top = 5 });
        go2.PerformClick(); Pump(1.5);
        bool hidden = !rf.Visible; go2.PerformClick(); Pump(0.2);
        Check("new run hides list, Stop shows it", hidden && !f.Running && rf.Visible, "");

        // Low-load mode, tray, and closing part-way.
        rf.Close();
        var low = Get<CheckBox>(f, "lowLoad"); var iv = Get<ComboBox>(f, "interval"); var tm = Get<System.Windows.Forms.Timer>(f, "timer");
        low.Checked = true;
        Check("low load forces 10 s", iv.SelectedIndex == 3 && !iv.Enabled, "");
        go2.PerformClick();
        var cells = Get<Label[,]>(f, "cells");
        Check("memory shown at once on start", cells[2, 2].Text.EndsWith("%") && cells[1, 2].Text == "--", cells[2, 2].Text);
        Pump(1.4);
        Check("CPU shown after one second", Get<Sampler>(f, "sampler").Samples == 1 && cells[1, 2].Text.EndsWith("%"), cells[1, 2].Text);
        Check("low load then waits for the 10 s mark", tm.Interval > 8000 && tm.Interval < 9100, tm.Interval + " ms");
        go2.PerformClick();
        low.Checked = false;
        Check("previous interval restored", iv.SelectedIndex == 0 && iv.Enabled, "");
        go2.PerformClick(); f.WindowState = FormWindowState.Minimized; Pump(2.5);
        Check("minimise goes to tray and keeps measuring", !f.Visible && f.Running && Get<Sampler>(f, "sampler").Samples >= 2 && tray.Text.Contains("CPU"), tray.Text);
        typeof(MainForm).GetMethod("RestoreFromTray", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(f, null); Pump(0.2);
        Check("restore from tray", f.Visible && f.WindowState == FormWindowState.Normal, "");
        var ask = typeof(MainForm).GetField("askClose", BindingFlags.NonPublic | BindingFlags.Instance);
        ask.SetValue(f, (Func<DialogResult>)(() => DialogResult.Cancel)); f.Close();
        Check("close, Cancel keeps measuring", f.Running && f.Visible, "");
        ask.SetValue(f, (Func<DialogResult>)(() => DialogResult.Yes)); f.Close();
        Check("close, Yes saves partial result", f.IsDisposed && Directory.GetFiles(Path.Combine(dir, "Reports"), "*_partial.csv").Length == 1, "");
        Check("settings saved on close", File.ReadAllText(Path.Combine(dir, "settings.ini")).Contains("group=1"), "");
        // Default settings: opening the window starts measuring.
        string dir2 = Path.Combine(dir, "defaults");
        Directory.CreateDirectory(dir2);
        var f2 = new MainForm(dir2) { ShowInTaskbar = false };
        f2.Show(); Pump(1.5);
        Check("opening starts a 10-minute run by default", f2.Running && Get<Sampler>(f2, "sampler").Samples == 1 && Get<double>(f2, "plannedSeconds") == 600, f2.Text);
        Shot(f2, Path.Combine(dir, "autostart.png"));
        ask.SetValue(f2, (Func<DialogResult>)(() => DialogResult.No)); f2.Close();
        Check("close, No discards", f2.IsDisposed && !Directory.Exists(Path.Combine(dir2, "Reports")), "");
        Console.WriteLine(failed == 0 ? "ALL PASS" : failed + " FAILED");
        return failed;
    }
}
