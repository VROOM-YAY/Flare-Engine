using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;

namespace Flare
{
    public enum ValType { Byte = 0, Int16 = 1, Int32 = 2, Int64 = 3, Float = 4, Double = 5 }

    // Order matters: everything up to Unknown needs no previous value.
    public enum Cmp { Exact, Bigger, Smaller, Between, Unknown, Increased, Decreased, Changed, Unchanged, IncreasedBy, DecreasedBy }

    public struct Found
    {
        public ulong Addr;
        public long Bits; // integers: sign-extended value. Float/Double: the bits of a double.
    }

    public static unsafe class Val
    {
        public static readonly string[] Names = { "Byte", "2 Bytes", "4 Bytes", "8 Bytes", "Float", "Double" };

        public static int Size(ValType t)
        {
            switch (t)
            {
                case ValType.Byte: return 1;
                case ValType.Int16: return 2;
                case ValType.Int32: return 4;
                case ValType.Float: return 4;
                default: return 8;
            }
        }

        public static bool IsFloat(ValType t) { return t == ValType.Float || t == ValType.Double; }

        public static long Load(ValType t, byte* p)
        {
            switch (t)
            {
                case ValType.Byte: return *p;
                case ValType.Int16: return *(short*)p;
                case ValType.Int32: return *(int*)p;
                case ValType.Int64: return *(long*)p;
                case ValType.Float: { double d = *(float*)p; return *(long*)&d; }
                default: return *(long*)p;
            }
        }

        public static void Store(ValType t, long bits, byte* p)
        {
            switch (t)
            {
                case ValType.Byte: *p = (byte)bits; break;
                case ValType.Int16: *(short*)p = (short)bits; break;
                case ValType.Int32: *(int*)p = (int)bits; break;
                case ValType.Int64: *(long*)p = bits; break;
                case ValType.Float: *(float*)p = (float)(*(double*)&bits); break;
                default: *(long*)p = bits; break;
            }
        }

        public static double ToDouble(ValType t, long bits)
        {
            return IsFloat(t) ? *(double*)&bits : (double)bits;
        }

        public static string Format(ValType t, long bits)
        {
            if (t == ValType.Float) return ((float)(*(double*)&bits)).ToString("G7", CultureInfo.InvariantCulture);
            if (t == ValType.Double) return (*(double*)&bits).ToString("G12", CultureInfo.InvariantCulture);
            return bits.ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>Parses user text. For floats, tol is half a unit of the last typed digit
        /// ("100" matches 99.5..100.5, "1.25" matches 1.245..1.255).</summary>
        public static bool TryParse(ValType t, string s, out long bits, out double tol)
        {
            bits = 0; tol = 0;
            if (s == null) return false;
            s = s.Trim().Replace(',', '.');
            if (s.Length == 0) return false;
            if (IsFloat(t))
            {
                double d;
                if (!double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out d)) return false;
                int dot = s.IndexOf('.');
                int decimals = dot < 0 || s.IndexOfAny(new char[] { 'e', 'E' }) >= 0 ? 0 : s.Length - dot - 1;
                tol = 0.5 * Math.Pow(10, -decimals);
                bits = *(long*)&d;
                return true;
            }
            long v;
            if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            {
                if (!long.TryParse(s.Substring(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out v)) return false;
            }
            else if (!long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out v)) return false;
            // Let unsigned-looking input address the same bit pattern.
            if (t == ValType.Int32 && v > int.MaxValue && v <= uint.MaxValue) v = (int)(uint)v;
            if (t == ValType.Int16 && v > short.MaxValue && v <= ushort.MaxValue) v = (short)(ushort)v;
            if (t == ValType.Byte) v &= 0xFF;
            bits = v;
            return true;
        }
    }

    public sealed class ScanSpec
    {
        public ValType Type = ValType.Int32;
        public Cmp Cmp = Cmp.Exact;
        public long A, B;        // integer operands
        public double DA, DB;    // float operands
        public double Tol;       // float tolerance
        public bool Aligned = true;
        public bool WritableOnly = true;
        public bool Mapped = false;
        public int Threads = Math.Max(1, Math.Min(4, Environment.ProcessorCount / 2));
    }

    /// <summary>Results live on disk, never in RAM: either raw memory snapshots
    /// (after "unknown initial value") or 16-byte address/value records.</summary>
    public sealed class ResultSet
    {
        public bool Snapshot;
        public ValType Type;
        public int Step;
        public List<string> Files = new List<string>();
        public long Count;
    }

    sealed unsafe class RecWriter : IDisposable
    {
        FileStream fs;
        byte[] buf = new byte[1 << 16];
        int pos;
        public long Count;

        public RecWriter(string path)
        {
            fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.SequentialScan);
        }

        public void Add(ulong addr, long bits)
        {
            if (pos + 16 > buf.Length) Flush();
            fixed (byte* b = &buf[pos]) { *(ulong*)b = addr; *(long*)(b + 8) = bits; }
            pos += 16;
            Count++;
        }

        public void Raw(byte[] data, int len)
        {
            Flush();
            fs.Write(data, 0, len);
        }

        void Flush()
        {
            if (pos > 0) { fs.Write(buf, 0, pos); pos = 0; }
        }

        public void Dispose()
        {
            Flush();
            fs.Dispose();
        }
    }

    public sealed unsafe class Scanner : IDisposable
    {
        const int CHUNK = 1 << 20;   // bytes read from the target per call
        const int OVER = 8;          // overlap so unaligned values straddling a chunk are seen
        const int SPAN = 1 << 16;    // max span of one grouped read during a next scan

        readonly Proc proc;
        readonly string dir;
        int fileSeq;

        public ResultSet Results;
        public long Total = 1, Done;
        public volatile bool Cancel;
        public string Error;

        public Scanner(Proc p)
        {
            proc = p;
            dir = Path.Combine(Path.GetTempPath(), "FlareEngine", System.Diagnostics.Process.GetCurrentProcess().Id.ToString());
            Directory.CreateDirectory(dir);
        }

        string NewFile() { return Path.Combine(dir, "scan" + Interlocked.Increment(ref fileSeq) + ".bin"); }

        public double Progress { get { long t = Total; return t <= 0 ? 0 : Math.Min(1.0, (double)Interlocked.Read(ref Done) / t); } }

        public void Reset()
        {
            Drop(Results);
            Results = null;
        }

        static void Drop(ResultSet rs)
        {
            if (rs == null) return;
            foreach (string f in rs.Files) { try { File.Delete(f); } catch { } }
        }

        public void Dispose()
        {
            Reset();
            try { Directory.Delete(dir, true); } catch { }
        }

        static void RunAll(int n, Action<int> body)
        {
            Thread[] ts = new Thread[n];
            for (int i = 0; i < n; i++)
            {
                int k = i;
                ts[i] = new Thread(delegate() { body(k); });
                ts[i].IsBackground = true;
                ts[i].Priority = ThreadPriority.BelowNormal; // never fight the game for CPU
                ts[i].Start();
            }
            for (int i = 0; i < n; i++) ts[i].Join();
        }

        // ---------------------------------------------------------------- first scan

        public void First(ScanSpec s)
        {
            Error = null; Cancel = false; Done = 0;
            if (s.Cmp > Cmp.Unknown) { Error = "That scan type needs a previous scan."; return; }
            Reset();
            List<Region> regions = proc.Regions(s.WritableOnly, s.Mapped);
            long total = 0;
            foreach (Region r in regions) total += (long)r.Size;
            Total = Math.Max(1, total);

            // Split the address space into contiguous slices of roughly equal size, one per thread.
            int n = Math.Max(1, Math.Min(s.Threads, regions.Count));
            List<Region>[] groups = new List<Region>[n];
            for (int i = 0; i < n; i++) groups[i] = new List<Region>();
            long per = total / n + 1, acc = 0;
            foreach (Region r in regions)
            {
                int g = (int)Math.Min(n - 1, acc / per);
                groups[g].Add(r);
                acc += (long)r.Size;
            }

            string[] files = new string[n];
            long[] counts = new long[n];
            for (int i = 0; i < n; i++) files[i] = NewFile();
            int size = Val.Size(s.Type);
            int step = s.Aligned ? Math.Min(size, 4) : 1;
            bool snap = s.Cmp == Cmp.Unknown;

            RunAll(n, delegate(int i)
            {
                try { counts[i] = FirstWorker(groups[i], files[i], s, step, snap); }
                catch (Exception ex) { Error = ex.Message; }
            });

            ResultSet rs = new ResultSet();
            rs.Snapshot = snap; rs.Type = s.Type; rs.Step = step;
            rs.Files.AddRange(files);
            for (int i = 0; i < n; i++) rs.Count += counts[i];
            if (Cancel || Error != null) { Drop(rs); return; }
            Results = rs;
        }

        long FirstWorker(List<Region> regions, string file, ScanSpec s, int step, bool snap)
        {
            byte[] buf = new byte[CHUNK + OVER];
            byte[] head = new byte[16];
            int size = Val.Size(s.Type);
            long count = 0;
            using (RecWriter w = new RecWriter(file))
            fixed (byte* b = buf)
            fixed (byte* hb = head)
            {
                foreach (Region r in regions)
                {
                    for (ulong off = 0; off < r.Size; off += CHUNK)
                    {
                        if (Cancel) return 0;
                        ulong left = r.Size - off;
                        int scanLen = (int)Math.Min((ulong)CHUNK, left);
                        int dataLen = (int)Math.Min((ulong)(CHUNK + OVER), left);
                        ulong at = r.Base + off;
                        if (!proc.Read(at, b, dataLen))
                        {
                            dataLen = scanLen;
                            if (!proc.Read(at, b, dataLen)) { Interlocked.Add(ref Done, scanLen); continue; }
                        }
                        if (snap)
                        {
                            *(ulong*)hb = at; *(int*)(hb + 8) = scanLen; *(int*)(hb + 12) = dataLen;
                            w.Raw(head, 16);
                            w.Raw(buf, dataLen);
                            int last = Math.Min(scanLen - 1, dataLen - size);
                            if (last >= 0) count += last / step + 1;
                        }
                        else ScanBuf(b, null, scanLen, dataLen, step, s, at, w);
                        Interlocked.Add(ref Done, scanLen);
                    }
                }
                if (!snap) count = w.Count;
            }
            return count;
        }

        // ---------------------------------------------------------------- next scan

        public void Next(ScanSpec s)
        {
            Error = null; Cancel = false; Done = 0;
            ResultSet old = Results;
            if (old == null) { Error = "Run a first scan."; return; }
            s.Type = old.Type;
            long total = 0;
            foreach (string f in old.Files) total += new FileInfo(f).Length;
            Total = Math.Max(1, total);

            int n = old.Files.Count;
            string[] files = new string[n];
            long[] counts = new long[n];
            for (int i = 0; i < n; i++) files[i] = NewFile();

            RunAll(n, delegate(int i)
            {
                try
                {
                    counts[i] = old.Snapshot
                        ? NextFromSnapshot(old.Files[i], files[i], s, old.Step)
                        : NextFromList(old.Files[i], files[i], s);
                }
                catch (Exception ex) { Error = ex.Message; }
            });

            ResultSet rs = new ResultSet();
            rs.Type = old.Type; rs.Step = old.Step;
            rs.Files.AddRange(files);
            for (int i = 0; i < n; i++) rs.Count += counts[i];
            if (Cancel || Error != null) { Drop(rs); return; } // keep the previous results
            Drop(old);
            Results = rs;
        }

        static bool Fill(Stream fs, byte[] b, int len)
        {
            int got = 0;
            while (got < len)
            {
                int r = fs.Read(b, got, len - got);
                if (r <= 0) return false;
                got += r;
            }
            return true;
        }

        long NextFromSnapshot(string inFile, string outFile, ScanSpec s, int step)
        {
            byte[] oldBuf = new byte[CHUNK + OVER];
            byte[] curBuf = new byte[CHUNK + OVER];
            byte[] head = new byte[16];
            using (FileStream fs = new FileStream(inFile, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan))
            using (RecWriter w = new RecWriter(outFile))
            fixed (byte* ob = oldBuf)
            fixed (byte* cb = curBuf)
            fixed (byte* hb = head)
            {
                while (!Cancel && Fill(fs, head, 16))
                {
                    ulong at = *(ulong*)hb;
                    int scanLen = *(int*)(hb + 8), dataLen = *(int*)(hb + 12);
                    if (!Fill(fs, oldBuf, dataLen)) break;
                    if (proc.Read(at, cb, dataLen)) ScanBuf(cb, ob, scanLen, dataLen, step, s, at, w);
                    Interlocked.Add(ref Done, dataLen + 16);
                }
                return w.Count;
            }
        }

        long NextFromList(string inFile, string outFile, ScanSpec s)
        {
            const int BATCH = 4096;
            byte[] rec = new byte[BATCH * 16];
            byte[] mem = new byte[SPAN + 16];
            int size = Val.Size(s.Type);
            ValType t = s.Type;
            using (FileStream fs = new FileStream(inFile, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan))
            using (RecWriter w = new RecWriter(outFile))
            fixed (byte* rb = rec)
            fixed (byte* mb = mem)
            {
                while (!Cancel)
                {
                    int got = 0, r;
                    while (got < rec.Length && (r = fs.Read(rec, got, rec.Length - got)) > 0) got += r;
                    int n = got / 16;
                    if (n == 0) break;
                    Found* f = (Found*)rb;
                    int j = 0;
                    while (j < n)
                    {
                        // Group neighbours so one ReadProcessMemory serves many records.
                        ulong a0 = f[j].Addr;
                        int k = j;
                        while (k + 1 < n && f[k + 1].Addr >= a0 && f[k + 1].Addr + (ulong)size - a0 <= SPAN) k++;
                        int len = (int)(f[k].Addr + (ulong)size - a0);
                        if (proc.Read(a0, mb, len))
                        {
                            for (int q = j; q <= k; q++)
                            {
                                long v = Val.Load(t, mb + (f[q].Addr - a0));
                                if (Match(s, v, f[q].Bits)) w.Add(f[q].Addr, v);
                            }
                        }
                        else
                        {
                            for (int q = j; q <= k; q++)
                            {
                                if (!proc.Read(f[q].Addr, mb, size)) continue;
                                long v = Val.Load(t, mb);
                                if (Match(s, v, f[q].Bits)) w.Add(f[q].Addr, v);
                            }
                        }
                        j = k + 1;
                    }
                    Interlocked.Add(ref Done, got);
                }
                return w.Count;
            }
        }

        // ---------------------------------------------------------------- comparison

        static bool Sane(double v)
        {
            if (!(v - v == 0)) return false; // NaN / Inf
            double a = v < 0 ? -v : v;
            return a <= 1e15 && (a >= 1e-9 || v == 0);
        }

        static bool Match(ScanSpec s, long vb, long ob)
        {
            if (Val.IsFloat(s.Type))
            {
                double v = *(double*)&vb, o = *(double*)&ob;
                if (!Sane(v)) return false;
                switch (s.Cmp)
                {
                    case Cmp.Exact: return v >= s.DA - s.Tol && v <= s.DA + s.Tol;
                    case Cmp.Bigger: return v > s.DA;
                    case Cmp.Smaller: return v < s.DA;
                    case Cmp.Between: return v >= s.DA && v <= s.DB;
                    case Cmp.Unknown: return true;
                    case Cmp.Increased: return v > o;
                    case Cmp.Decreased: return v < o;
                    case Cmp.Changed: return v != o;
                    case Cmp.Unchanged: return v == o;
                    case Cmp.IncreasedBy: return Math.Abs((v - o) - s.DA) <= s.Tol;
                    default: return Math.Abs((o - v) - s.DA) <= s.Tol;
                }
            }
            switch (s.Cmp)
            {
                case Cmp.Exact: return vb == s.A;
                case Cmp.Bigger: return vb > s.A;
                case Cmp.Smaller: return vb < s.A;
                case Cmp.Between: return vb >= s.A && vb <= s.B;
                case Cmp.Unknown: return true;
                case Cmp.Increased: return vb > ob;
                case Cmp.Decreased: return vb < ob;
                case Cmp.Changed: return vb != ob;
                case Cmp.Unchanged: return vb == ob;
                case Cmp.IncreasedBy: return vb - ob == s.A;
                default: return ob - vb == s.A;
            }
        }

        /// <summary>The hot loop. cur = fresh bytes, old = snapshot bytes (may be null).</summary>
        static void ScanBuf(byte* cur, byte* old, int scanLen, int dataLen, int step, ScanSpec s, ulong at, RecWriter w)
        {
            ValType t = s.Type;
            int size = Val.Size(t);
            int last = Math.Min(scanLen - 1, dataLen - size);
            if (last < 0) return;
            Cmp c = s.Cmp;

            if (!Val.IsFloat(t))
            {
                long a = s.A, b = s.B;
                if (t == ValType.Int32 && c == Cmp.Exact && step == 4)
                {
                    // Most common scan by far: tight loop, nothing but a compare.
                    int target = (int)a;
                    int* p = (int*)cur;
                    int cnt = last / 4 + 1;
                    for (int i = 0; i < cnt; i++)
                        if (p[i] == target) w.Add(at + (ulong)(i * 4), target);
                    return;
                }
                for (int i = 0; i <= last; i += step)
                {
                    long v;
                    switch (size)
                    {
                        case 1: v = cur[i]; break;
                        case 2: v = *(short*)(cur + i); break;
                        case 4: v = *(int*)(cur + i); break;
                        default: v = *(long*)(cur + i); break;
                    }
                    bool m;
                    if (c <= Cmp.Unknown)
                    {
                        switch (c)
                        {
                            case Cmp.Exact: m = v == a; break;
                            case Cmp.Bigger: m = v > a; break;
                            case Cmp.Smaller: m = v < a; break;
                            case Cmp.Between: m = v >= a && v <= b; break;
                            default: m = true; break;
                        }
                    }
                    else
                    {
                        long o;
                        switch (size)
                        {
                            case 1: o = old[i]; break;
                            case 2: o = *(short*)(old + i); break;
                            case 4: o = *(int*)(old + i); break;
                            default: o = *(long*)(old + i); break;
                        }
                        switch (c)
                        {
                            case Cmp.Increased: m = v > o; break;
                            case Cmp.Decreased: m = v < o; break;
                            case Cmp.Changed: m = v != o; break;
                            case Cmp.Unchanged: m = v == o; break;
                            case Cmp.IncreasedBy: m = v - o == a; break;
                            default: m = o - v == a; break;
                        }
                    }
                    if (m) w.Add(at + (ulong)i, v);
                }
                return;
            }

            double da = s.DA, db = s.DB, tol = s.Tol;
            double lo = da - tol, hi = da + tol;
            for (int i = 0; i <= last; i += step)
            {
                double v = size == 4 ? *(float*)(cur + i) : *(double*)(cur + i);
                if (!(v - v == 0)) continue;
                double av = v < 0 ? -v : v;
                if (av > 1e15 || (av < 1e-9 && v != 0)) continue; // not a plausible game value
                bool m;
                if (c <= Cmp.Unknown)
                {
                    switch (c)
                    {
                        case Cmp.Exact: m = v >= lo && v <= hi; break;
                        case Cmp.Bigger: m = v > da; break;
                        case Cmp.Smaller: m = v < da; break;
                        case Cmp.Between: m = v >= da && v <= db; break;
                        default: m = true; break;
                    }
                }
                else
                {
                    double o = size == 4 ? *(float*)(old + i) : *(double*)(old + i);
                    switch (c)
                    {
                        case Cmp.Increased: m = v > o; break;
                        case Cmp.Decreased: m = v < o; break;
                        case Cmp.Changed: m = v != o; break;
                        case Cmp.Unchanged: m = v == o; break;
                        case Cmp.IncreasedBy: { double d = (v - o) - da; m = d <= tol && d >= -tol; break; }
                        default: { double d = (o - v) - da; m = d <= tol && d >= -tol; break; }
                    }
                }
                if (m) w.Add(at + (ulong)i, *(long*)&v);
            }
        }

        // ---------------------------------------------------------------- reading results

        /// <summary>The first max results, in address order. Snapshots have no list yet.</summary>
        public List<Found> Peek(int max)
        {
            List<Found> list = new List<Found>();
            ResultSet rs = Results;
            if (rs == null || rs.Snapshot) return list;
            byte[] buf = new byte[1 << 16];
            fixed (byte* b = buf)
            {
                foreach (string file in rs.Files)
                {
                    if (list.Count >= max) break;
                    using (FileStream fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read))
                    {
                        int got;
                        while (list.Count < max && (got = fs.Read(buf, 0, buf.Length)) >= 16)
                        {
                            Found* f = (Found*)b;
                            int n = got / 16;
                            for (int i = 0; i < n && list.Count < max; i++) list.Add(f[i]);
                        }
                    }
                }
            }
            return list;
        }
    }
}
