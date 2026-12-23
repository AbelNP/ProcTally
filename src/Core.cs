using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace ProcTally
{
    public struct ProcInfo
    {
        public int Pid;
        public string Name;
        public long CreateTime;   // FILETIME (UTC)
        public long CpuTicks;     // kernel + user, 100 ns
        public long WorkingSet;
        public long PrivateWorkingSet;
    }

    public struct SysPoint
    {
        public double Seconds, Cpu, Mem;
    }

    /// <summary>One table row: all processes with the same name, or a single PID.</summary>
    public class Stat
    {
        public string Name;
        public int Pid;                 // 0 when grouped by name
        public int Count;               // processes present in the last sample
        public long CpuTicks;           // CPU time used since the measurement began
        public double MaxCpu;           // highest single-interval %, whole machine = 100
        public int Samples;
        public double WsSum, PwsSum;
        public long Ws, Pws, WsMax, PwsMax, PwsFirst;

        internal long IntervalTicks, IntervalWs, IntervalPws;
        internal int IntervalCount;

        public double AvgWs { get { return Samples == 0 ? 0 : WsSum / Samples; } }
        public double AvgPws { get { return Samples == 0 ? 0 : PwsSum / Samples; } }
        public long PwsDelta { get { return Pws - PwsFirst; } }
    }

    public static class Native
    {
        [DllImport("ntdll.dll")]
        static extern int NtQuerySystemInformation(int cls, IntPtr buf, int len, out int needed);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
        [StructLayout(LayoutKind.Sequential)]
        struct MemStatus
        {
            public uint Length, Load;
            public ulong TotalPhys, AvailPhys, CommitLimit, CommitAvail, TotalVirtual, AvailVirtual, Ext;
        }
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GlobalMemoryStatusEx(ref MemStatus m);

        const int StatusInfoLengthMismatch = unchecked((int)0xC0000004);
        static int bufferSize = 1 << 20;

        /// <summary>Reads every process in one call. Needs no administrator rights.
        /// Offsets are those of the 64-bit SYSTEM_PROCESS_INFORMATION; the EXE is built x64 only.</summary>
        public static List<ProcInfo> ReadProcesses()
        {
            for (int attempt = 0; attempt < 10; attempt++)
            {
                IntPtr buf = Marshal.AllocHGlobal(bufferSize);
                try
                {
                    int needed;
                    int status = NtQuerySystemInformation(5, buf, bufferSize, out needed);
                    if (status == StatusInfoLengthMismatch)
                    {
                        bufferSize = Math.Max(bufferSize * 2, needed + 65536);
                        continue;
                    }
                    if (status != 0) throw new InvalidOperationException("NtQuerySystemInformation 0x" + status.ToString("X8"));
                    var list = new List<ProcInfo>(400);
                    long p = buf.ToInt64();
                    while (true)
                    {
                        var e = new IntPtr(p);
                        int pid = (int)Marshal.ReadInt64(e, 80);
                        if (pid != 0)   // PID 0 is idle time
                        {
                            int nameBytes = (ushort)Marshal.ReadInt16(e, 56);
                            IntPtr namePtr = Marshal.ReadIntPtr(e, 64);
                            string name = namePtr == IntPtr.Zero ? "PID " + pid : Marshal.PtrToStringUni(namePtr, nameBytes / 2);
                            if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name = name.Substring(0, name.Length - 4);
                            if (name == "MemCompression") name = "Memory Compression";
                            var i = new ProcInfo();
                            i.Pid = pid;
                            i.Name = name;
                            i.PrivateWorkingSet = Marshal.ReadInt64(e, 8);
                            i.CreateTime = Marshal.ReadInt64(e, 32);
                            i.CpuTicks = Marshal.ReadInt64(e, 40) + Marshal.ReadInt64(e, 48);
                            i.WorkingSet = Marshal.ReadInt64(e, 144);
                            list.Add(i);
                        }
                        int next = Marshal.ReadInt32(e, 0);
                        if (next == 0) return list;
                        p += next;
                    }
                }
                finally { Marshal.FreeHGlobal(buf); }
            }
            throw new InvalidOperationException("無法讀取程序清單");
        }

        public static void ReadCpu(out long busy, out long total)
        {
            long idle, kernel, user;
            if (!GetSystemTimes(out idle, out kernel, out user)) throw new System.ComponentModel.Win32Exception();
            total = kernel + user;      // kernel time includes idle time
            busy = total - idle;
        }

        public static void ReadMemory(out ulong totalPhys, out ulong availPhys, out ulong commit, out ulong commitLimit)
        {
            var m = new MemStatus();
            m.Length = (uint)Marshal.SizeOf(typeof(MemStatus));
            if (!GlobalMemoryStatusEx(ref m)) throw new System.ComponentModel.Win32Exception();
            totalPhys = m.TotalPhys; availPhys = m.AvailPhys;
            commitLimit = m.CommitLimit; commit = m.CommitLimit - m.CommitAvail;
        }
    }

    public class Sampler
    {
        struct Prev { public long Create, Ticks; }

        const int MaxPoints = 20000, MaxEnded = 500;
        public const string EndedName = "其他已結束程式";
        readonly Dictionary<string, Stat> byName = new Dictionary<string, Stat>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, Stat> byPid = new Dictionary<string, Stat>();
        Dictionary<int, Prev> prev = new Dictionary<int, Prev>();
        long startBusy, startTotal, lastBusy, lastTotal, startFileTime, lastFileTime;
        double memSum, commitSum;
        int memSamples, pointStride = 1;

        public readonly List<SysPoint> Points = new List<SysPoint>();
        public DateTime StartTime;
        public double Seconds;
        public int Samples;                 // completed intervals
        public double CpuNow, CpuMax, MemNow, MemMax, CommitMax;
        public ulong TotalPhys, AvailPhys, Commit, CommitLimit;

        public double CpuAvg { get { return Pct(lastBusy - startBusy, lastTotal - startTotal); } }
        public double MemAvg { get { return memSamples == 0 ? 0 : memSum / memSamples; } }
        public double CommitAvg { get { return memSamples == 0 ? 0 : commitSum / memSamples; } }
        public double CommitPct { get { return CommitLimit == 0 ? 0 : 100.0 * Commit / CommitLimit; } }
        /// <summary>CPU that no listed process accounts for: interrupts and processes that ended between samples.</summary>
        public double CpuUnattributed
        {
            get { return Math.Max(0, CpuAvg - byName.Values.Sum(s => AvgCpu(s))); }
        }
        public double AvgCpu(Stat s) { return Pct(s.CpuTicks, lastTotal - startTotal); }
        public IEnumerable<Stat> Stats(bool perPid) { return perPid ? byPid.Values : byName.Values; }

        static double Pct(long part, long whole) { return whole <= 0 ? 0 : 100.0 * part / whole; }

        public void Start()
        {
            StartTime = DateTime.Now;
            startFileTime = lastFileTime = DateTime.UtcNow.ToFileTimeUtc();
            Native.ReadCpu(out startBusy, out startTotal);
            lastBusy = startBusy; lastTotal = startTotal;
            Take(true);
        }

        public void Sample() { Take(false); }

        void Take(bool baseline)
        {
            var procs = Native.ReadProcesses();
            long busy, total;
            Native.ReadCpu(out busy, out total);
            long now = DateTime.UtcNow.ToFileTimeUtc();
            ulong tp, ap, c, cl;
            Native.ReadMemory(out tp, out ap, out c, out cl);
            TotalPhys = tp; AvailPhys = ap; Commit = c; CommitLimit = cl;
            MemNow = 100.0 * (tp - ap) / tp;
            MemMax = Math.Max(MemMax, MemNow);
            memSum += MemNow; memSamples++;
            commitSum += CommitPct; CommitMax = Math.Max(CommitMax, CommitPct);

            foreach (var s in byName.Values) Clear(s);
            foreach (var s in byPid.Values) Clear(s);

            var next = new Dictionary<int, Prev>(procs.Count);
            foreach (var p in procs)
            {
                long used = 0;
                Prev old;
                if (!baseline)
                {
                    if (prev.TryGetValue(p.Pid, out old) && old.Create == p.CreateTime) used = Math.Max(0, p.CpuTicks - old.Ticks);
                    else if (p.CreateTime >= startFileTime) used = p.CpuTicks;   // started during the measurement
                }
                var n = new Prev(); n.Create = p.CreateTime; n.Ticks = p.CpuTicks;
                next[p.Pid] = n;
                Add(byName, p.Name, p, 0, used);
                Add(byPid, p.Pid + "|" + p.CreateTime, p, p.Pid, used);
            }
            prev = next;

            long interval = baseline ? 0 : total - lastTotal;
            foreach (var s in byName.Values) Finish(s, interval);
            foreach (var s in byPid.Values) Finish(s, interval);
            Prune(byName, MaxEnded);
            Prune(byPid, MaxEnded);

            if (!baseline)
            {
                CpuNow = Pct(busy - lastBusy, interval);
                CpuMax = Math.Max(CpuMax, CpuNow);
                lastBusy = busy; lastTotal = total;
                Seconds = (now - startFileTime) / 1e7;
                Samples++;
                if (Samples % pointStride == 0)
                {
                    var pt = new SysPoint(); pt.Seconds = Seconds; pt.Cpu = CpuNow; pt.Mem = MemNow;
                    Points.Add(pt);
                    if (Points.Count > MaxPoints)   // continuous mode: halve the chart resolution, not the averages
                    {
                        var kept = Points.Where((x, i) => i % 2 == 1).ToList();
                        Points.Clear(); Points.AddRange(kept);
                        pointStride *= 2;
                    }
                }
            }
            lastFileTime = now;
        }

        /// <summary>Keeps long runs bounded: once more than <paramref name="limit"/> ended entries pile up, folds those
        /// that used the least CPU into one row, leaving half the limit. CPU totals are preserved.</summary>
        public static void Prune(Dictionary<string, Stat> map, int limit)
        {
            const string key = "*ended*";   // '*' cannot occur in a process name
            if (map.Count <= limit) return;
            var ended = map.Where(x => x.Value.Count == 0 && x.Key != key).ToList();
            if (ended.Count <= limit) return;
            Stat sum;
            if (!map.TryGetValue(key, out sum)) { sum = new Stat(); sum.Name = EndedName; map[key] = sum; }
            foreach (var e in ended.OrderBy(x => x.Value.CpuTicks).Take(ended.Count - limit / 2))
            {
                var s = e.Value;
                sum.CpuTicks += s.CpuTicks; sum.MaxCpu = Math.Max(sum.MaxCpu, s.MaxCpu);
                sum.Samples += s.Samples; sum.WsSum += s.WsSum; sum.PwsSum += s.PwsSum;
                sum.WsMax = Math.Max(sum.WsMax, s.WsMax); sum.PwsMax = Math.Max(sum.PwsMax, s.PwsMax);
                map.Remove(e.Key);
            }
        }

        static void Clear(Stat s) { s.IntervalTicks = s.IntervalWs = s.IntervalPws = 0; s.IntervalCount = 0; }

        static void Add(Dictionary<string, Stat> map, string key, ProcInfo p, int pid, long used)
        {
            Stat s;
            if (!map.TryGetValue(key, out s))
            {
                s = new Stat(); s.Name = p.Name; s.Pid = pid;
                map[key] = s;
            }
            s.IntervalTicks += used; s.IntervalWs += p.WorkingSet; s.IntervalPws += p.PrivateWorkingSet; s.IntervalCount++;
        }

        static void Finish(Stat s, long interval)
        {
            s.Count = s.IntervalCount;
            s.Ws = s.IntervalWs; s.Pws = s.IntervalPws;
            if (s.Count == 0) return;       // ended: averages cover only the time it was running
            if (s.Samples == 0) s.PwsFirst = s.Pws;
            s.Samples++;
            s.WsSum += s.Ws; s.PwsSum += s.Pws;
            s.WsMax = Math.Max(s.WsMax, s.Ws); s.PwsMax = Math.Max(s.PwsMax, s.Pws);
            s.CpuTicks += s.IntervalTicks;
            s.MaxCpu = Math.Max(s.MaxCpu, Pct(s.IntervalTicks, interval));
        }
    }

    public enum SortKey { AvgCpu, MaxCpu, Memory, MemoryDelta }

    public class ViewOptions
    {
        public bool PerPid, SingleCore;
        public SortKey Sort = SortKey.AvgCpu;
        public int Top = 25;               // 0 = all
        public string Include = "", Exclude = "";
        public double CpuLimit = 80, MemLimit = 85;

        public double CpuScale { get { return SingleCore ? Environment.ProcessorCount : 1; } }

        static string[] Words(string s)
        {
            return (s ?? "").Split(new[] { ',', ';', '，', '；', '、' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(x => x.Trim()).Where(x => x.Length > 0).ToArray();
        }

        public List<Stat> Rows(Sampler sm)
        {
            string[] inc = Words(Include), exc = Words(Exclude);
            Func<string, string[], bool> hit = (n, w) => w.Any(x => n.IndexOf(x, StringComparison.OrdinalIgnoreCase) >= 0);
            var q = sm.Stats(PerPid).Where(s => (inc.Length == 0 || hit(s.Name, inc)) && !hit(s.Name, exc));
            Func<Stat, double> key;
            if (Sort == SortKey.MaxCpu) key = s => s.MaxCpu;
            else if (Sort == SortKey.Memory) key = s => s.AvgPws;
            else if (Sort == SortKey.MemoryDelta) key = s => s.PwsDelta;
            else key = s => s.CpuTicks;
            q = q.OrderByDescending(key).ThenByDescending(s => s.AvgPws).ThenBy(s => s.Name).ThenBy(s => s.Pid);
            return (Top > 0 ? q.Take(Top) : q).ToList();
        }
    }

    public static class Report
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        public static double MB(double bytes) { return bytes / 1048576.0; }
        static string F(double v, string f) { return v.ToString(f, Inv); }
        static string Quote(string s) { return "\"" + s.Replace("\"", "\"\"") + "\""; }

        /// <summary>A short plain-language verdict, over all programs regardless of the list filters.</summary>
        public static string Conclusion(Sampler s, double cpuLimit, double memLimit)
        {
            const double GB = 1073741824.0;
            var all = s.Stats(false).ToList();
            var b = new StringBuilder();
            b.Append("CPU 平均 ").Append(F(s.CpuAvg, "0")).Append(s.CpuAvg >= cpuLimit ? "%，偏高" : "%，未超過警示");
            var top = all.OrderByDescending(x => x.CpuTicks).FirstOrDefault();
            if (top != null && top.CpuTicks > 0) b.Append("；最多的是 ").Append(top.Name).Append(' ').Append(F(s.AvgCpu(top), "0.0")).Append('%');
            b.Append("。記憶體平均 ").Append(F(s.MemAvg, "0")).Append(s.MemAvg >= memLimit ? "%，偏高" : "%");
            b.Append("；Commit ").Append(F(s.CommitPct, "0")).Append(s.CommitPct >= memLimit ? "%，偏高" : "%");
            b.Append("，剩 ").Append(F((s.CommitLimit - s.Commit) / GB, "0.0")).Append(" GB。");
            var grow = all.OrderByDescending(x => x.PwsDelta).FirstOrDefault();
            if (grow != null && MB(grow.PwsDelta) >= 100) b.Append("記憶體增加最多：").Append(grow.Name).Append(" +").Append(F(MB(grow.PwsDelta), "0")).Append(" MB。");
            return b.ToString();
        }

        static List<KeyValuePair<string, string>> Summary(Sampler s, ViewOptions o)
        {
            var r = new List<KeyValuePair<string, string>>();
            Action<string, string> add = (k, v) => r.Add(new KeyValuePair<string, string>(k, v));
            add("開始時間", s.StartTime.ToString("yyyy-MM-dd HH:mm:ss", Inv));
            add("實際量測秒數", F(s.Seconds, "0.0"));
            add("取樣次數", s.Samples.ToString(Inv));
            add("邏輯處理器數", Environment.ProcessorCount.ToString(Inv));
            add("整體 CPU 平均 %", F(s.CpuAvg, "0.0"));
            add("整體 CPU 最高 %", F(s.CpuMax, "0.0"));
            add("未歸屬 CPU 平均 %（整機）", F(s.CpuUnattributed, "0.0"));
            add("記憶體使用平均 %", F(s.MemAvg, "0.0"));
            add("記憶體使用最高 %", F(s.MemMax, "0.0"));
            add("實體記憶體 GB", F(s.TotalPhys / 1073741824.0, "0.0"));
            add("Commit 目前/上限 GB", F(s.Commit / 1073741824.0, "0.0") + " / " + F(s.CommitLimit / 1073741824.0, "0.0"));
            add("結論", Conclusion(s, o.CpuLimit, o.MemLimit));
            add("各程式 CPU 基準", o.SingleCore ? "單核心 = 100%" : "整機 = 100%");
            return r;
        }

        static readonly string[] Heads = { "程式", "PID", "數量", "平均CPU%", "最高CPU%", "平均私人工作集MB", "最高私人工作集MB", "私人工作集增減MB", "平均工作集MB", "最高工作集MB" };

        static string[] Cells(Sampler sm, ViewOptions o, Stat s)
        {
            return new[] { s.Name, s.Pid == 0 ? "" : s.Pid.ToString(Inv), s.Count.ToString(Inv),
                F(sm.AvgCpu(s) * o.CpuScale, "0.00"), F(s.MaxCpu * o.CpuScale, "0.0"),
                F(MB(s.AvgPws), "0.0"), F(MB(s.PwsMax), "0.0"), F(MB(s.PwsDelta), "0.0"), F(MB(s.AvgWs), "0.0"), F(MB(s.WsMax), "0.0") };
        }

        public static string Csv(Sampler sm, ViewOptions o)
        {
            var b = new StringBuilder();
            foreach (var kv in Summary(sm, o)) b.Append(Quote(kv.Key)).Append(',').Append(Quote(kv.Value)).Append("\r\n");
            b.Append("\r\n").Append(string.Join(",", Heads.Select(Quote))).Append("\r\n");
            foreach (var s in o.Rows(sm))
            {
                var c = Cells(sm, o, s);
                c[0] = Quote(c[0]);
                b.Append(string.Join(",", c)).Append("\r\n");
            }
            return b.ToString();
        }

        public static string Text(Sampler sm, ViewOptions o)
        {
            var b = new StringBuilder("ProcTally 負載小秤 量測報告\r\n\r\n");
            foreach (var kv in Summary(sm, o)) b.Append(kv.Key).Append("：").Append(kv.Value).Append("\r\n");
            b.Append("\r\n");
            foreach (var s in o.Rows(sm))
            {
                var c = Cells(sm, o, s);
                b.Append(c[0]);
                if (c[1] != "") b.Append(" (PID ").Append(c[1]).Append(')');
                b.Append(" ×").Append(c[2]).Append("｜CPU 平均 ").Append(c[3]).Append("% 最高 ").Append(c[4])
                 .Append("%｜私人工作集 平均 ").Append(c[5]).Append(" MB 最高 ").Append(c[6]).Append(" MB 增減 ").Append(c[7])
                 .Append(" MB｜工作集 平均 ").Append(c[8]).Append(" MB\r\n");
            }
            return b.ToString();
        }

        public static void Save(string path, Sampler sm, ViewOptions o)
        {
            bool csv = Path.GetExtension(path).Equals(".csv", StringComparison.OrdinalIgnoreCase);
            File.WriteAllText(path, csv ? Csv(sm, o) : Text(sm, o), new UTF8Encoding(true));   // BOM so Excel reads Chinese
        }
    }
}
