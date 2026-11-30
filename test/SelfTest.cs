using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using Flare;

// Headless end-to-end check of the scan core and the Insight classifier against Target.exe.
static class SelfTest
{
    static int fails;
    static void Check(bool ok, string what) { Console.WriteLine((ok ? "PASS  " : "FAIL  ") + what); if (!ok) fails++; }

    static bool Has(Scanner sc, ulong addr)
    {
        foreach (Found f in sc.Peek(1 << 22)) if (f.Addr == addr) return true;
        return false;
    }

    static int Main(string[] args)
    {
        ProcessStartInfo psi = new ProcessStartInfo(args[0]);
        psi.UseShellExecute = false; psi.RedirectStandardOutput = true; psi.CreateNoWindow = true;
        Process game = Process.Start(psi);
        try
        {
            string[] first = game.StandardOutput.ReadLine().Split(' ');
            ulong m = Convert.ToUInt64(first[1], 16);
            ulong aHp = m, aGold = m + 4, aAmmo = m + 8, aSpeed = m + 12, aPos = m + 16, aTimer = m + 20;
            Proc p = Proc.Open(game.Id, "Target");
            Check(p != null && p.CanWrite, "open process with write access");
            Scanner sc = new Scanner(p);
            Tracker tr = new Tracker();

            // Feed the target's own event log to the tracker as if the player pressed the hotkeys.
            bool useMarks = false;
            Thread reader = new Thread(delegate()
            {
                string line;
                while ((line = game.StandardOutput.ReadLine()) != null)
                {
                    if (!useMarks) continue;
                    if (line == "E0") tr.Mark(Tracker.EvTookDamage);
                    else if (line == "E2") tr.Mark(Tracker.EvMoney);
                    else if (line == "M1") tr.SetMoving(true);
                    else if (line == "M0") tr.SetMoving(false);
                }
            });
            reader.IsBackground = true; reader.Start();

            // --- exact scan + narrowing, the classic workflow
            long gold; p.ReadVal(aGold, ValType.Int32, out gold);
            ScanSpec s = new ScanSpec(); s.Type = ValType.Int32; s.Cmp = Cmp.Exact; s.A = gold;
            Stopwatch sw = Stopwatch.StartNew();
            sc.First(s);
            double mb = sc.Total / 1048576.0;
            Console.WriteLine("      first scan: {0:F0} MB in {1} ms ({2:F0} MB/s), {3} hits", mb, sw.ElapsedMilliseconds, mb / sw.Elapsed.TotalSeconds, sc.Results.Count);
            Check(sc.Error == null && Has(sc, aGold), "exact Int32 scan finds gold");
            long g2 = gold;
            for (int i = 0; i < 100 && g2 == gold; i++) { Thread.Sleep(100); p.ReadVal(aGold, ValType.Int32, out g2); }
            s = new ScanSpec(); s.Cmp = Cmp.Exact; s.A = g2;
            sc.Next(s);
            Console.WriteLine("      next scan: " + sc.Results.Count + " hits");
            Check(Has(sc, aGold) && sc.Results.Count <= 4, "next scan narrows to gold");

            // --- unknown initial value -> changed/unchanged on floats
            s = new ScanSpec(); s.Type = ValType.Float; s.Cmp = Cmp.Unknown;
            sw.Restart(); sc.First(s);
            Console.WriteLine("      unknown float scan: {0} candidates in {1} ms", sc.Results.Count, sw.ElapsedMilliseconds);
            Thread.Sleep(300);
            s = new ScanSpec(); s.Cmp = Cmp.Increased; sc.Next(s);
            Console.WriteLine("      increased: " + sc.Results.Count + " hits");
            Check(Has(sc, aTimer), "unknown -> increased keeps the timer");
            Thread.Sleep(300);
            s = new ScanSpec(); s.Cmp = Cmp.Increased; sc.Next(s);
            Check(Has(sc, aTimer) && !Has(sc, aGold), "second increased scan still has the timer");

            // --- float exact with rounding tolerance, then write
            long pb; p.ReadVal(aTimer, ValType.Float, out pb);
            s = new ScanSpec(); s.Type = ValType.Float; s.Cmp = Cmp.Between;
            s.DA = Val.ToDouble(ValType.Float, pb); s.DB = s.DA + 2; sc.First(s);
            Check(Has(sc, aTimer), "float between scan finds the timer");
            long bits, tol; double tl;
            Val.TryParse(ValType.Int32, "77", out bits, out tl);
            p.WriteVal(aAmmo, ValType.Int32, bits);
            p.ReadVal(aAmmo, ValType.Int32, out tol);
            Check(tol == 77 || tol == 76, "write value");

            // --- Insight, behaviour only
            Console.WriteLine("\nInsight without marks (14 s)...");
            RunInsight(tr, p, m, ValType.Int32, 14000, new ulong[] { aHp, aGold, aAmmo }, new Kind[] { Kind.Health, Kind.Currency, Kind.Ammo });
            RunInsight(tr, p, m, ValType.Float, 14000, new ulong[] { aSpeed, aPos, aTimer }, new Kind[] { Kind.Speed, Kind.Position, Kind.Timer });

            Console.WriteLine("\nInsight with marks (14 s)...");
            useMarks = true;
            RunInsight(tr, p, m, ValType.Int32, 14000, new ulong[] { aHp, aGold, aAmmo }, new Kind[] { Kind.Health, Kind.Currency, Kind.Ammo });
            RunInsight(tr, p, m, ValType.Float, 14000, new ulong[] { aSpeed, aPos, aTimer }, new Kind[] { Kind.Speed, Kind.Position, Kind.Timer });

            // --- expected range: 0..100 keeps HP (and notices it peaks at the max), drops gold
            Console.WriteLine("\nInsight with an expected range of 0 to 100, then with idle on (8 s each)...");
            useMarks = false;
            List<Found> block = new List<Found>();
            for (ulong a = m; a < m + 4096; a += 4) { Found f; f.Addr = a; f.Bits = 0; block.Add(f); }
            tr.RangeLo = 0; tr.RangeHi = 100;
            tr.Start(p, block, ValType.Int32);
            Thread.Sleep(8000);
            tr.ClassifyAll(); tr.Stop();
            Cand hp = Array.Find(tr.C, delegate(Cand c) { return c.Addr == aHp; }), gd = Array.Find(tr.C, delegate(Cand c) { return c.Addr == aGold; });
            Console.WriteLine("      hp   {0,-18} {1,3}%  {2}\n      gold {3,-18} {4,3}%  {5}", Tracker.Label(hp.Kind), hp.Conf, hp.Why, Tracker.Label(gd.Kind), gd.Conf, gd.Why);
            Check(hp.Kind == Kind.Health, "range 0..100 keeps HP");
            Check(gd.Kind == Kind.Unknown, "range 0..100 drops gold");
            tr.RangeLo = double.NegativeInfinity; tr.RangeHi = double.PositiveInfinity;

            // --- idle: whatever changes while the player says nothing is happening is noise
            tr.Start(p, block, ValType.Int32);
            tr.Idle = true;
            Thread.Sleep(8000);
            tr.ClassifyAll(); tr.Stop();
            int loud = 0;
            foreach (Cand c in tr.C) if (c.Kind != Kind.Static && c.Kind != Kind.Unknown && c.Kind != Kind.Timer) loud++;
            Check(loud == 0, "values that change while idle are treated as background noise");

            sc.Dispose(); p.Dispose();
        }
        finally { try { game.Kill(); } catch { } }
        Console.WriteLine(fails == 0 ? "\nALL PASSED" : "\n" + fails + " FAILED");
        return fails;
    }

    static void RunInsight(Tracker tr, Proc p, ulong m, ValType t, int ms, ulong[] want, Kind[] kinds)
    {
        // Track the whole 4 KB block (1024 candidates), like a real unnarrowed list.
        List<Found> list = new List<Found>();
        for (ulong a = m; a < m + 4096; a += 4) { Found f; f.Addr = a; f.Bits = 0; list.Add(f); }
        tr.Start(p, list, t);
        Thread.Sleep(ms);
        tr.ClassifyAll();
        double cost = tr.CostMs;
        tr.Stop();
        int wrong = 0;
        foreach (Cand c in tr.C)
        {
            int idx = Array.IndexOf(want, c.Addr);
            if (idx >= 0)
            {
                Console.WriteLine("      +{0,-3} {1,-18} {2,3}%  {3}", c.Addr - m, Tracker.Label(c.Kind), c.Conf, c.Why);
                Check(c.Kind == kinds[idx], Val.Names[(int)t] + " +" + (c.Addr - m) + " classified as " + kinds[idx]);
            }
            else if (c.Kind != Kind.Static && c.Kind != Kind.Unknown && c.Conf >= 50 && c.Addr >= m + 24) wrong++;
        }
        Check(wrong == 0, "no confident false positives among idle memory");
        Console.WriteLine("      sampling cost {0:F3} ms per pass, {1} candidates, 20 passes/s", cost, tr.C.Length);
    }
}
