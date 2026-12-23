using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace ProcTally
{
    /// <summary>The per-process table. Opened on demand; shows a snapshot and never refreshes by itself.</summary>
    public class ResultForm : Form
    {
        static readonly int[] Tops = { 10, 25, 50, 0 };
        class FlatList : ListView { public FlatList() { DoubleBuffered = true; } }

        readonly ComboBox top = Ui.Combo(62, "10", "25", "50", "全部");
        readonly ComboBox group = Ui.Combo(108, "同名合併", "PID 分開");
        readonly ComboBox sort = Ui.Combo(100, "平均 CPU", "最高 CPU", "記憶體", "記憶體增量");
        readonly ComboBox basis = Ui.Combo(120, "整機 = 100%", "單核心 = 100%");
        readonly TextBox include = new TextBox { Width = 100, AccessibleName = "只看" }, exclude = new TextBox { Width = 100, AccessibleName = "排除" };
        readonly Button refresh = Ui.Btn("更新", 60), save = Ui.Btn("匯出…", 66);
        readonly Label header = new Label { AutoSize = true, ForeColor = Ui.Ink, Margin = new Padding(3, 3, 3, 6) };
        readonly ListView list = new FlatList { View = View.Details, FullRowSelect = true, Dock = DockStyle.Fill, HideSelection = false, BorderStyle = BorderStyle.FixedSingle };
        Sampler sampler;
        double cpuLimit = 80, memLimit = 85;
        bool running;

        public ResultForm()
        {
            Ui.Setup(this);
            Text = "程式清單";
            ClientSize = new Size(820, 460);
            MinimumSize = new Size(560, 300);
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            top.SelectedIndex = 1;

            var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new Padding(8) };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.Controls.Add(Ui.Row(Ui.Pair("排序", sort), Ui.Pair("筆數", top), Ui.Pair("分組", group), Ui.Pair("CPU", basis),
                Ui.Pair("只看", include), Ui.Pair("排除", exclude), refresh, save));
            root.Controls.Add(header);
            root.Controls.Add(list);
            Controls.Add(root);

            string[] heads = { "程式", "PID", "數量", "平均 CPU %", "最高 CPU %", "平均私人 MB", "最高私人 MB", "私人增減 MB", "工作集 MB" };
            int[] widths = { 156, 55, 50, 82, 82, 88, 88, 90, 78 };
            for (int i = 0; i < heads.Length; i++) list.Columns.Add(heads[i], widths[i], i == 0 ? HorizontalAlignment.Left : HorizontalAlignment.Right);

            foreach (var c in new[] { top, group, sort, basis }) c.SelectedIndexChanged += delegate { Render(); };
            include.TextChanged += delegate { Render(); };
            exclude.TextChanged += delegate { Render(); };
            refresh.Click += delegate { Render(); };
            save.Click += delegate { Export(); };
            list.ColumnClick += (o, e) =>
            {
                int i = Array.IndexOf(new[] { 3, 4, 5, 7 }, e.Column);
                if (i >= 0) sort.SelectedIndex = i;
            };
            FormClosing += (o, e) => { if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); } };
        }

        public ViewOptions Options()
        {
            return new ViewOptions { PerPid = group.SelectedIndex == 1, SingleCore = basis.SelectedIndex == 1, Sort = (SortKey)sort.SelectedIndex,
                Top = Tops[top.SelectedIndex], Include = include.Text, Exclude = exclude.Text,
                CpuLimit = cpuLimit, MemLimit = memLimit };
        }

        public void ShowResults(Form owner, Sampler s, bool isRunning, double cpu, double mem)
        {
            SetSource(s, isRunning, cpu, mem);
            if (!Visible)
            {
                var area = Screen.FromControl(owner).WorkingArea;
                int x = owner.Right + 8;
                if (x + Width > area.Right) x = owner.Left - 8 - Width;
                if (x < area.Left) x = area.Left + Math.Max(0, (area.Width - Width) / 2);
                Location = new Point(x, Math.Max(area.Top, Math.Min(owner.Top, area.Bottom - Height)));
                Show(owner);
            }
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            Render();
            Activate();
        }

        public void SetSource(Sampler s, bool isRunning, double cpu, double mem) { sampler = s; running = isRunning; cpuLimit = cpu; memLimit = mem; }

        void Render()
        {
            if (!Visible || sampler == null) return;
            var s = sampler;
            header.Text = string.Format("{0} {1}，取樣 {2} 次｜整體 CPU 平均 {3:0.0}%，記憶體平均 {4:0.0}%｜清單未涵蓋的 CPU {5:0.0}%",
                running ? "量測中的快照，已量測" : "量測時間", TrendChart.Clock(s.Seconds), s.Samples, s.CpuAvg, s.MemAvg, s.CpuUnattributed);
            refresh.Enabled = running;
            save.Enabled = s.Samples > 0;
            var o = Options();
            list.BeginUpdate();
            list.Items.Clear();
            foreach (var r in o.Rows(s))
                list.Items.Add(new ListViewItem(new[] { r.Name, r.Pid == 0 ? "" : r.Pid.ToString(), r.Count == 0 ? "已結束" : r.Count.ToString(),
                    (s.AvgCpu(r) * o.CpuScale).ToString("0.00"), (r.MaxCpu * o.CpuScale).ToString("0.0"),
                    Report.MB(r.AvgPws).ToString("#,0"), Report.MB(r.PwsMax).ToString("#,0"), Report.MB(r.PwsDelta).ToString("+#,0;-#,0;0"), Report.MB(r.AvgWs).ToString("#,0") })
                    { ForeColor = r.MaxCpu >= cpuLimit ? Ui.Alert : Ui.Ink });
            list.EndUpdate();
        }

        void Export()
        {
            using (var d = new SaveFileDialog { Filter = "CSV（Excel 可開啟）|*.csv|文字報告|*.txt", FileName = "ProcTally_" + sampler.StartTime.ToString("yyyyMMdd_HHmmss") })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                try { Report.Save(d.FileName, sampler, Options()); }
                catch (Exception ex) { MessageBox.Show(this, "匯出失敗：" + ex.Message, Ui.AppTitle, MessageBoxButtons.OK, MessageBoxIcon.Error); }
            }
        }

        public void LoadSettings(Dictionary<string, string> v)
        {
            Ui.Pick(v, "top", top); Ui.Pick(v, "group", group); Ui.Pick(v, "sort", sort); Ui.Pick(v, "basis", basis);
            string s;
            if (v.TryGetValue("include", out s)) include.Text = s;
            if (v.TryGetValue("exclude", out s)) exclude.Text = s;
        }
        public string[] SettingLines()
        {
            return new[] { "top=" + top.SelectedIndex, "group=" + group.SelectedIndex, "sort=" + sort.SelectedIndex, "basis=" + basis.SelectedIndex,
                "include=" + include.Text, "exclude=" + exclude.Text };
        }
    }
}
