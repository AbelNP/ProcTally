using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace ProcTally
{
    public class MainForm : Form
    {
        static readonly double[] DurationMinutes = { 1, 5, 10, 30, 60, -1, 0 };    // -1 custom, 0 continuous
        static readonly int[] Intervals = { 1, 2, 5, 10 };

        readonly ComboBox duration = Ui.Combo(84, "1 分鐘", "5 分鐘", "10 分鐘", "30 分鐘", "60 分鐘", "自訂", "持續監看");
        readonly NumericUpDown custom = Ui.Num(0.1m, 1440, 15, 1);
        readonly ComboBox interval = Ui.Combo(62, "1 秒", "2 秒", "5 秒", "10 秒");
        readonly Button start = Ui.Btn("開始", 84), listBtn = Ui.Btn("程式清單", 84), settingsBtn = Ui.Btn("設定…", 70);
        readonly CheckBox lowLoad = new CheckBox { Text = "低負載", AutoSize = true, Anchor = AnchorStyles.Left, Checked = true };
        readonly Label verdict = new Label { AutoSize = true, MaximumSize = new Size(350, 0), ForeColor = Ui.Ink, Visible = false, Margin = new Padding(3, 0, 3, 4) };
        readonly NotifyIcon tray = new NotifyIcon();
        readonly MenuItem trayRun = new MenuItem("開始");
        readonly Label[,] cells = new Label[4, 5];
        readonly TrendChart chart = new TrendChart { Size = new Size(350, 112), Margin = new Padding(3) };
        readonly Label status = new Label { AutoSize = false, Size = new Size(350, 19), AutoEllipsis = true, ForeColor = Ui.Ink2 };
        readonly ToolTip tip = new ToolTip();
        readonly Timer timer = new Timer { Interval = 1000 };
        readonly Stopwatch clock = new Stopwatch();
        readonly ResultForm results = new ResultForm();
        readonly string baseDir;
        decimal cpuLimit = 80, memLimit = 85;
        bool autoSave, autoStart = true;
        Sampler sampler;
        double plannedSeconds, nextSample;
        bool running, inTray, trayHintShown;
        int normalInterval = 2;         // interval to return to when low-load mode is switched off
        Func<DialogResult> askClose;    // replaced by the self test

        string SettingsPath { get { return Path.Combine(baseDir, "settings.ini"); } }

        public MainForm() : this(AppDomain.CurrentDomain.BaseDirectory) { }

        public MainForm(string dir)
        {
            baseDir = dir;
            Ui.Setup(this);
            Text = Ui.AppTitle;
            Icon = Ui.BarsIcon();
            ShowIcon = true;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            duration.AccessibleName = "量測時間"; custom.AccessibleName = "自訂分鐘"; interval.AccessibleName = "取樣間隔";
            tip.SetToolTip(custom, "自訂分鐘數");

            var root = new TableLayoutPanel { ColumnCount = 1, RowCount = 6, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(6) };
            root.Controls.Add(Ui.Row(Ui.Caption("時間"), duration, custom, Ui.Caption("間隔"), interval));
            root.Controls.Add(Ui.Row(start, listBtn, settingsBtn, lowLoad));
            root.Controls.Add(SummaryGrid());
            root.Controls.Add(chart);
            root.Controls.Add(status);
            root.Controls.Add(verdict);
            Controls.Add(root);

            tip.SetToolTip(lowLoad, "每 10 秒取樣一次，畫面也只在取樣時更新");
            askClose = () => MessageBox.Show(this, "量測尚未完成。要先保存目前的結果再關閉嗎？\n\n是：保存後關閉\n否：不保存，直接關閉\n取消：繼續量測",
                Ui.AppTitle, MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question, MessageBoxDefaultButton.Button1);

            LoadSettings();
            ApplyLowLoad();
            interval.SelectedIndexChanged += delegate { if (!lowLoad.Checked) normalInterval = interval.SelectedIndex; };
            lowLoad.CheckedChanged += delegate { ApplyLowLoad(); };
            duration.SelectedIndexChanged += delegate { UpdateEnabled(); };
            start.Click += delegate { if (running) FinishRun(false); else StartRun(); };
            listBtn.Click += delegate { ShowList(); };
            settingsBtn.Click += delegate { EditSettings(); };
            timer.Tick += delegate { OnTick(); };
            FormClosing += OnClosingForm;
            Shown += delegate { if (autoStart && !running) StartRun(); };     // Shown fires once, on launch
            Resize += delegate { if (WindowState == FormWindowState.Minimized) HideToTray(); };

            tray.Icon = Icon;
            tray.Text = Ui.AppTitle;
            trayRun.Click += delegate { if (running) FinishRun(false); else StartRun(); };
            tray.ContextMenu = new ContextMenu(new[] { new MenuItem("開啟視窗", delegate { RestoreFromTray(); }), trayRun, new MenuItem("結束", delegate { Close(); }) });
            tray.MouseClick += (o, e) => { if (e.Button == MouseButtons.Left) RestoreFromTray(); };
            tray.BalloonTipClicked += delegate { RestoreFromTray(); if (!running && sampler != null && sampler.Samples > 0) ShowList(); };
            tray.Visible = true;
            Disposed += delegate { tray.Dispose(); };
            UpdateEnabled();
            RefreshView();
        }

        Control SummaryGrid()
        {
            var g = new TableLayoutPanel { ColumnCount = 5, RowCount = 4, AutoSize = true, Dock = DockStyle.Fill, BackColor = Color.White, Margin = new Padding(3), Padding = new Padding(2) };
            string[] head = { "", "平均", "目前", "最高", "用量" }, names = { "", "CPU", "記憶體", "Commit" };
            float[] w = { 24, 17, 17, 17, 25 };
            for (int c = 0; c < 5; c++) g.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, w[c]));
            for (int r = 0; r < 4; r++)
                for (int c = 0; c < 5; c++)
                {
                    var l = new Label { AutoSize = true, Margin = new Padding(1, 2, 1, 2), Anchor = c == 0 ? AnchorStyles.Left : AnchorStyles.Right,
                        Text = r == 0 ? head[c] : c == 0 ? names[r] : "--", ForeColor = r == 0 ? Ui.Ink2 : Ui.Ink };
                    cells[r, c] = l;
                    g.Controls.Add(l, c, r);
                }
            cells[1, 4].Text = "";
            tip.SetToolTip(cells[3, 0], "已認可記憶體 ÷ 上限（實體記憶體 + 分頁檔）");
            return g;
        }

        void ApplyLowLoad()
        {
            interval.SelectedIndex = lowLoad.Checked ? 3 : normalInterval;
            UpdateEnabled();
        }

        void HideToTray()
        {
            if (inTray) return;
            inTray = true;
            results.Hide();
            Hide();
            if (running) ScheduleTick();
            if (!trayHintShown) { trayHintShown = true; Notify(running ? "量測在系統匣繼續進行，完成時會通知。" : "已縮到系統匣，點圖示可開啟。"); }
        }

        void RestoreFromTray()
        {
            inTray = false;
            Show();
            WindowState = FormWindowState.Normal;
            RefreshView();
            if (running) ScheduleTick();
            Activate();
        }

        void Notify(string text)
        {
            tray.BalloonTipTitle = Ui.AppTitle;
            tray.BalloonTipText = text;
            tray.ShowBalloonTip(5000);
        }

        void OnClosingForm(object sender, FormClosingEventArgs e)
        {
            if (running && sampler.Samples > 0)
            {
                // Windows shutting down must not wait for an answer: keep the data.
                DialogResult r = e.CloseReason == CloseReason.WindowsShutDown ? DialogResult.Yes : askClose();
                if (r == DialogResult.Cancel) { e.Cancel = true; return; }
                if (r == DialogResult.Yes && running)       // the run may have finished while the question was open
                {
                    try { SaveReport("_partial"); }
                    catch (Exception ex)
                    {
                        if (e.CloseReason != CloseReason.WindowsShutDown)
                        {
                            e.Cancel = true;
                            MessageBox.Show(this, "保存失敗，量測繼續進行：" + ex.Message, Ui.AppTitle, MessageBoxButtons.OK, MessageBoxIcon.Error);
                            return;
                        }
                    }
                }
            }
            timer.Stop();
            SaveSettings();
            tray.Visible = false;
        }

        string SaveReport(string suffix)
        {
            string dir = Path.Combine(baseDir, "Reports");
            Directory.CreateDirectory(dir);
            string file = Path.Combine(dir, "ProcTally_" + sampler.StartTime.ToString("yyyyMMdd_HHmmss") + suffix + ".csv");
            Report.Save(file, sampler, results.Options());
            return file;
        }

        void UpdateEnabled()
        {
            interval.Enabled = !running && !lowLoad.Checked;
            lowLoad.Enabled = duration.Enabled = custom.Enabled = settingsBtn.Enabled = !running;
            custom.Visible = DurationMinutes[duration.SelectedIndex] < 0;
            start.Text = trayRun.Text = running ? "停止" : "開始";
            listBtn.Enabled = sampler != null && sampler.Samples > 0;
        }

        public bool Running { get { return running; } }

        public void StartRun()
        {
            double m = DurationMinutes[duration.SelectedIndex];
            plannedSeconds = (m < 0 ? (double)custom.Value : m) * 60;
            try { sampler = new Sampler(); sampler.Start(); }
            catch (Exception ex) { sampler = null; UpdateEnabled(); MessageBox.Show(this, ex.Message, Ui.AppTitle, MessageBoxButtons.OK, MessageBoxIcon.Error); return; }
            results.Hide();
            results.SetSource(sampler, true, (double)cpuLimit, (double)memLimit);
            verdict.Visible = false;
            clock.Restart();
            nextSample = Math.Min(1, Step(0));      // first CPU figure after one second, then on the regular grid
            running = true;
            chart.Points = sampler.Points;
            chart.SpanSeconds = plannedSeconds;
            SaveSettings();
            UpdateEnabled();
            RefreshView();
            ScheduleTick();
            timer.Start();
        }

        /// <summary>Wakes only when there is work: at the next sample, or once per second when the countdown is on screen.</summary>
        void ScheduleTick()
        {
            double now = clock.Elapsed.TotalMilliseconds, wait = nextSample * 1000 - now;
            if (!lowLoad.Checked && !inTray) wait = Math.Min(wait, 1000 - now % 1000);
            timer.Interval = Math.Max(15, (int)wait + 10);
        }

        double Step(double now)
        {
            int i = Intervals[interval.SelectedIndex];
            double next = (Math.Floor(now / i) + 1) * i;     // slots missed while the PC was busy or asleep are skipped
            return plannedSeconds > 0 ? Math.Min(next, plannedSeconds) : next;
        }

        void OnTick()
        {
            double t = clock.Elapsed.TotalSeconds;
            if (t < nextSample) { UpdateTime(); ScheduleTick(); return; }
            try { sampler.Sample(); }
            catch (Exception ex) { FinishRun(false); SetStatus("量測中斷：" + ex.Message, null); return; }
            if (plannedSeconds > 0 && t >= plannedSeconds) { FinishRun(true); return; }
            nextSample = Step(t);
            ScheduleTick();
            if (sampler.Samples == 1) UpdateEnabled();
            RefreshView();
        }

        void FinishRun(bool completed)
        {
            timer.Stop();
            clock.Stop();
            running = false;
            results.SetSource(sampler, false, (double)cpuLimit, (double)memLimit);
            UpdateEnabled();
            RefreshView();
            string text = (completed ? "量測完成，" : "已停止，") + TrendChart.Clock(sampler.Seconds) + "，取樣 " + sampler.Samples + " 次", detail = null;
            if (completed && autoSave)
            {
                try
                {
                    detail = SaveReport("");
                    text += "，已存檔";
                }
                catch (Exception ex) { text = "自動存檔失敗：" + ex.Message; detail = text; }
            }
            SetStatus(text, detail);
            if (sampler.Samples == 0) return;
            verdict.Text = Report.Conclusion(sampler, (double)cpuLimit, (double)memLimit);
            verdict.Visible = true;
            tray.Text = Ui.AppTitle + (completed ? "：已完成" : "：已停止");
            if (completed) Notify(verdict.Text);        // the list opens from the notification or the button
            else if (!inTray) ShowList();
        }

        void ShowList() { results.ShowResults(this, sampler, running, (double)cpuLimit, (double)memLimit); }

        void SetStatus(string text, string detail)
        {
            if (status.Text != text) status.Text = text;
            tip.SetToolTip(status, detail ?? "");
        }

        void UpdateTime()
        {
            if (running)
                SetStatus((plannedSeconds > 0 ? (lowLoad.Checked ? "剩餘約 " : "剩餘 ") + TrendChart.Clock(plannedSeconds - clock.Elapsed.TotalSeconds) : "持續監看 " + TrendChart.Clock(clock.Elapsed.TotalSeconds))
                    + "，取樣 " + sampler.Samples + " 次", null);
            else if (sampler == null) SetStatus("按「開始」後量測", null);
        }

        void SetRow(int r, string name, bool alert, double avg, double now, double max, string usage)
        {
            string[] t = { (alert ? "⚠ " : "") + name, avg.ToString("0.0") + "%", now.ToString("0.0") + "%", max.ToString("0.0") + "%", usage };
            for (int c = 0; c < 5; c++)
            {
                if (cells[r, c].Text != t[c]) cells[r, c].Text = t[c];
                cells[r, c].ForeColor = alert ? Ui.Alert : Ui.Ink;
            }
        }

        void RefreshView()
        {
            var s = sampler;
            if (running && s.Samples > 0) tray.Text = string.Format("{0}：CPU {1:0}%，記憶體 {2:0}%", Ui.AppTitle, s.CpuNow, s.MemNow);
            if (inTray) return;         // nothing on screen to update
            UpdateTime();
            chart.Invalidate();
            if (s == null) return;
            const double GB = 1073741824.0;
            double cl = (double)cpuLimit, ml = (double)memLimit;
            if (s.Samples == 0) { for (int c = 1; c < 4; c++) cells[1, c].Text = "--"; }   // CPU % needs two readings
            else SetRow(1, "CPU", s.CpuAvg >= cl || s.CpuNow >= cl, s.CpuAvg, s.CpuNow, s.CpuMax, "");
            SetRow(2, "記憶體", s.MemAvg >= ml || s.MemNow >= ml, s.MemAvg, s.MemNow, s.MemMax, string.Format("{0:0.0}/{1:0.0} GB", (s.TotalPhys - s.AvailPhys) / GB, s.TotalPhys / GB));
            SetRow(3, "Commit", s.CommitAvg >= ml || s.CommitPct >= ml, s.CommitAvg, s.CommitPct, s.CommitMax, string.Format("{0:0.0}/{1:0.0} GB", s.Commit / GB, s.CommitLimit / GB));
        }

        void EditSettings()
        {
            using (var f = new Form())
            {
                Ui.Setup(f);
                f.Text = "設定";
                f.FormBorderStyle = FormBorderStyle.FixedDialog;
                f.MinimizeBox = f.MaximizeBox = false;
                f.ShowInTaskbar = false;
                f.StartPosition = FormStartPosition.CenterParent;
                f.AutoSize = true; f.AutoSizeMode = AutoSizeMode.GrowAndShrink;
                var cpu = Ui.Num(1, 100, cpuLimit, 0); cpu.AccessibleName = "CPU 警示 %";
                var mem = Ui.Num(1, 100, memLimit, 0); mem.AccessibleName = "記憶體警示 %";
                var auto = new CheckBox { Text = "量完自動存檔（Reports 資料夾）", AutoSize = true, Checked = autoSave };
                var auto2 = new CheckBox { Text = "開啟程式時自動開始量測", AutoSize = true, Checked = autoStart };
                var ok = Ui.Btn("確定", 70); ok.DialogResult = DialogResult.OK;
                var cancel = Ui.Btn("取消", 70); cancel.DialogResult = DialogResult.Cancel;
                var p = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(10) };
                p.Controls.Add(Ui.Row(Ui.Caption("CPU 警示 %"), cpu, Ui.Caption("記憶體警示 %"), mem));
                p.Controls.Add(auto2);
                p.Controls.Add(auto);
                p.Controls.Add(Ui.Row(ok, cancel));
                f.Controls.Add(p);
                f.AcceptButton = ok; f.CancelButton = cancel;
                if (f.ShowDialog(this) != DialogResult.OK) return;
                cpuLimit = cpu.Value; memLimit = mem.Value; autoSave = auto.Checked; autoStart = auto2.Checked;
                results.SetSource(sampler, running, (double)cpuLimit, (double)memLimit);
                SaveSettings();
                RefreshView();
            }
        }

        void SaveSettings()
        {
            try
            {
                File.WriteAllLines(SettingsPath, new[] { "duration=" + duration.SelectedIndex, "custom=" + custom.Value.ToString(CultureInfo.InvariantCulture),
                    "interval=" + normalInterval, "lowLoad=" + (lowLoad.Checked ? 1 : 0), "cpuLimit=" + cpuLimit, "memLimit=" + memLimit, "autoSave=" + (autoSave ? 1 : 0), "autoStart=" + (autoStart ? 1 : 0) }.Concat(results.SettingLines()));
            }
            catch (Exception ex) { SetStatus("設定無法儲存：" + ex.Message, ex.Message); }
        }

        void LoadSettings()
        {
            duration.SelectedIndex = 2; interval.SelectedIndex = 2;
            var v = new Dictionary<string, string>();
            try
            {
                if (File.Exists(SettingsPath))
                    foreach (var line in File.ReadAllLines(SettingsPath))
                    {
                        int i = line.IndexOf('=');
                        if (i > 0) v[line.Substring(0, i)] = line.Substring(i + 1);
                    }
            }
            catch (IOException) { } catch (UnauthorizedAccessException) { }     // unreadable file: keep defaults
            Ui.Pick(v, "duration", duration); Ui.Pick(v, "interval", interval); Ui.Pick(v, "custom", custom);
            using (var n = Ui.Num(1, 100, cpuLimit, 0)) { Ui.Pick(v, "cpuLimit", n); cpuLimit = n.Value; }
            using (var n = Ui.Num(1, 100, memLimit, 0)) { Ui.Pick(v, "memLimit", n); memLimit = n.Value; }
            string s;
            normalInterval = interval.SelectedIndex;
            lowLoad.Checked = !v.TryGetValue("lowLoad", out s) || s != "0";
            autoStart = !v.TryGetValue("autoStart", out s) || s != "0";
            autoSave = v.TryGetValue("autoSave", out s) && s == "1";
            results.LoadSettings(v);
        }
    }
}
