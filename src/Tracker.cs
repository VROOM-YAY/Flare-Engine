using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;

namespace Flare
{
    public enum Kind { Unknown, Static, Health, Currency, Ammo, Speed, Position, Timer, Damage, EnemyHealth, Flag }

    /// <summary>One watched address. Only running statistics are kept (no history), so a
    /// candidate costs a fixed amount of memory no matter how long it is tracked, and it is
    /// only touched on the samples where its value actually changed.</summary>
    public sealed class Cand
    {
        public ulong Addr;
        public bool Dead;
        public double First, Last, Min, Max;
        public int Changes, Inc, Dec, UnitDec, Flips, LastDir, JumpsToMax, ReturnsToZero, Streak, MaxStreak, Distinct;
        public double D0, D1, D2, MaxInc, MaxDec;
        public bool AllInt = true;
        public int LastUpTick = -100000, LastDownTick = -100000;
        // Time accounting is done per interval: these describe the stretch since the value last changed.
        public int SinceTick, MovAt, StillAt;
        public int AtMax, AtZero, MovChg, StillChg, MovNonZero, StillZero;
        public int IdleChg; // changes seen while the player said nothing was happening
        public int Herd;    // changes that came in the same sample as a crowd of other values
        public int[] M; // 8 per event: marks hit, hit going up, hit going down, changes near marks, drops near marks, then the last mark credited for each of the first three
        public Kind Kind = Kind.Static;
        public int Conf;
        public string Why = "never changed";
    }

    /// <summary>Insight: samples candidates at a low rate and guesses what each value is
    /// from how it behaves, optionally sharpened by events the player marks.</summary>
    public sealed unsafe class Tracker
    {
        public const int EvTookDamage = 0, EvDealtDamage = 1, EvMoney = 2;
        public const int PeriodMs = 50;
        // Mark windows are set in time, not samples, so they stay the same width when sampling slows down.
        int Pre { get { return Math.Max(1, 500 / Period); } }  // ticks before a mark that still count (people press late)
        int Post { get { return Math.Max(1, 200 / Period); } } // ticks after a mark; short, so marks stay sharp when hits come fast
        const int SPAN = 1 << 16;

        public Cand[] C = new Cand[0];
        public ValType Type;
        public int Tick;
        public int[] Marks = new int[3];
        public volatile bool Moving;
        public volatile bool MovingKnown;
        public volatile bool Running;
        /// <summary>The player says nothing is happening right now (standing still, not hit, not spending).
        /// Whatever changes anyway is background noise, and is scored down.</summary>
        public volatile bool Idle;
        public int IdleTicks;
        /// <summary>Expected range of the value being hunted. Anything that ever leaves it is not a prediction.
        /// Games differ (5 hearts here, 100 HP there), so this is the player's to set; infinite = no limit.</summary>
        public double RangeLo = double.NegativeInfinity, RangeHi = double.PositiveInfinity;
        public double CostMs;        // smoothed cost of one sampling pass
        public int Period = PeriodMs; // stretches if needed so sampling stays under ~8% of one core
        public readonly Stopwatch Clock = new Stopwatch();

        Proc proc;
        Thread thread;
        ulong[] addr;      // dense copies used by the sampling loop, so an unchanged value
        long[] lastBits;   // costs one compare and never touches its Cand object
        int[] groupStart, groupEnd;
        volatile int pendingMark = -1;
        int[] markTick = { -100000, -100000, -100000 };
        int[] markSeq = new int[3];
        int movTicks, stillTicks;
        readonly List<Cand> active = new List<Cand>(); // candidates that have changed at least once
        readonly List<Cand> changed = new List<Cand>(); // candidates that changed in the current sample
        bool idleNow;

        public void Start(Proc p, List<Found> addrs, ValType t)
        {
            Stop();
            proc = p; Type = t; Tick = 0; CostMs = 0; Period = PeriodMs;
            Marks = new int[3]; MovingKnown = false; Moving = false; Idle = false; IdleTicks = 0;
            markTick = new int[] { -100000, -100000, -100000 }; markSeq = new int[3]; pendingMark = -1;
            movTicks = stillTicks = 0;
            lock (active) active.Clear();
            addrs.Sort(delegate(Found a, Found b) { return a.Addr.CompareTo(b.Addr); });
            Cand[] c = new Cand[addrs.Count];
            addr = new ulong[c.Length];
            lastBits = new long[c.Length];
            List<int> gs = new List<int>(), ge = new List<int>();
            int size = Val.Size(t);
            int start = 0;
            for (int i = 0; i < c.Length; i++)
            {
                c[i] = new Cand();
                c[i].Addr = addr[i] = addrs[i].Addr;
                if (i > start && addr[i] + (ulong)size - addr[start] > SPAN)
                {
                    gs.Add(start); ge.Add(i - 1); start = i;
                }
            }
            if (c.Length > 0) { gs.Add(start); ge.Add(c.Length - 1); }
            groupStart = gs.ToArray(); groupEnd = ge.ToArray();
            C = c;
            Running = true;
            Clock.Restart();
            thread = new Thread(Loop);
            thread.IsBackground = true;
            thread.Priority = ThreadPriority.BelowNormal;
            thread.Start();
        }

        public void Stop()
        {
            Running = false;
            Clock.Stop();
            if (thread != null) { thread.Join(1000); thread = null; }
        }

        public void Mark(int ev) { if (Running) pendingMark = ev; }

        public void SetMoving(bool moving) { Moving = moving; MovingKnown = true; }

        void Loop()
        {
            byte[] buf = new byte[SPAN + 16];
            Stopwatch sw = new Stopwatch();
            fixed (byte* b = buf)
            {
                while (Running)
                {
                    sw.Restart();
                    Sample(b);
                    double ms = sw.Elapsed.TotalMilliseconds;
                    CostMs = CostMs == 0 ? ms : CostMs * 0.9 + ms * 0.1;
                    Period = Math.Max(PeriodMs, (int)(CostMs * 12));
                    int wait = Period - (int)ms;
                    Thread.Sleep(wait < 1 ? 1 : wait);
                }
            }
        }

        void Sample(byte* b)
        {
            Cand[] c = C;
            int tick = ++Tick;
            int size = Val.Size(Type);
            ValType t = Type;
            bool mk = MovingKnown, mv = Moving;
            int movBefore = movTicks, stillBefore = stillTicks;
            if (mk) { if (mv) movTicks++; else stillTicks++; }
            idleNow = Idle;
            if (idleNow) IdleTicks++;
            changed.Clear();

            int pm = pendingMark;
            if (pm >= 0)
            {
                pendingMark = -1;
                int prevMark = markTick[pm];
                markSeq[pm]++; markTick[pm] = tick; Marks[pm]++;
                // Credit values that changed just before the key press.
                for (int i = 0; i < c.Length; i++)
                {
                    Cand k = c[i];
                    if (tick - k.LastUpTick <= Pre) Credit(k, pm, 1, k.LastUpTick - prevMark > Post);
                    if (tick - k.LastDownTick <= Pre) Credit(k, pm, -1, k.LastDownTick - prevMark > Post);
                }
            }
            int window = 0;
            for (int e = 0; e < 3; e++) if (tick - markTick[e] <= Post) window |= 1 << e;

            bool first = tick == 1;
            fixed (ulong* ad = addr)
            fixed (long* lb = lastBits)
            {
                for (int g = 0; g < groupStart.Length; g++)
                {
                    int s = groupStart[g], e = groupEnd[g];
                    ulong a0 = ad[s];
                    int len = (int)(ad[e] + (ulong)size - a0);
                    if (proc.Read(a0, b, len))
                    {
                        for (int i = s; i <= e; i++)
                        {
                            long bits = Val.Load(t, b + (ad[i] - a0));
                            if (bits == lb[i] && !first) continue; // the common case
                            lb[i] = bits;
                            Update(c[i], Val.ToDouble(t, bits), tick, mk, mv, movBefore, stillBefore, window);
                        }
                    }
                    else
                    {
                        // Part of the span is unreadable (a freed or guarded page). Retry page by page,
                        // so the cost stays one call per page rather than one per value.
                        int j = s;
                        while (j <= e)
                        {
                            ulong p0 = ad[j], pageEnd = (p0 & ~0xFFFUL) + 0x1000;
                            int q = j;
                            while (q + 1 <= e && ad[q + 1] + (ulong)size <= pageEnd) q++;
                            bool ok = proc.Read(p0, b, (int)(ad[q] + (ulong)size - p0));
                            for (int i = j; i <= q; i++)
                            {
                                if (!ok) { c[i].Dead = true; continue; }
                                long bits = Val.Load(t, b + (ad[i] - p0));
                                if (bits == lb[i] && !first) continue;
                                lb[i] = bits;
                                Update(c[i], Val.ToDouble(t, bits), tick, mk, mv, movBefore, stillBefore, window);
                            }
                            j = q + 1;
                        }
                    }
                }
            }
            // A real game value changes with a handful of copies of itself. A crowd changing in the
            // same sample is the engine doing bookkeeping (buffers, pools, frame data).
            if (changed.Count >= HerdSize(c.Length))
                for (int i = 0; i < changed.Count; i++) changed[i].Herd++;
        }

        static int HerdSize(int tracked) { return Math.Max(32, tracked / 100); }

        void Credit(Cand k, int ev, int dir, bool countNear)
        {
            if (k.M == null) k.M = new int[24];
            int o = ev * 8, seq = markSeq[ev], d = dir > 0 ? 1 : 2;
            if (countNear) { k.M[o + 3]++; if (dir < 0) k.M[o + 4]++; }
            // At most one hit per mark, counted separately for "any", "up" and "down".
            if (k.M[o + 5] != seq) { k.M[o + 5] = seq; k.M[o]++; }
            if (k.M[o + 5 + d] != seq) { k.M[o + 5 + d] = seq; k.M[o + d]++; }
        }

        static bool IsZero(double v) { return v < 1e-6 && v > -1e-6; }

        /// <summary>Called only when a value changed (or on the first sample).</summary>
        void Update(Cand k, double v, int tick, bool movKnown, bool moving, int movBefore, int stillBefore, int window)
        {
            if (k.SinceTick == 0)
            {
                k.First = k.Last = k.Min = k.Max = v;
                k.D0 = v; k.Distinct = 1;
                k.AllInt = v == Math.Floor(v);
                k.SinceTick = tick; k.MovAt = movBefore; k.StillAt = stillBefore;
                return;
            }
            // Close the interval during which the value sat at k.Last.
            int dur = tick - k.SinceTick;
            bool wasZero = IsZero(k.Last);
            if (k.Last == k.Max) k.AtMax += dur;
            if (wasZero) { k.AtZero += dur; k.StillZero += stillBefore - k.StillAt; }
            else k.MovNonZero += movBefore - k.MovAt;
            if (movKnown) { if (moving) k.MovChg++; else k.StillChg++; }

            double d = v - k.Last;
            int dir = d > 0 ? 1 : -1;
            if (k.Changes == 0) lock (active) active.Add(k);
            k.Changes++;
            changed.Add(k);
            if (idleNow) k.IdleChg++;
            if (dir > 0) { k.Inc++; if (d > k.MaxInc) k.MaxInc = d; k.LastUpTick = tick; }
            else { k.Dec++; if (-d > k.MaxDec) k.MaxDec = -d; if (d == -1) k.UnitDec++; k.LastDownTick = tick; }
            if (k.LastDir != 0 && dir != k.LastDir) k.Flips++;
            k.LastDir = dir;
            k.Streak = dur == 1 ? k.Streak + 1 : 1; // consecutive samples that all changed
            if (k.Streak > k.MaxStreak) k.MaxStreak = k.Streak;
            if (IsZero(v)) k.ReturnsToZero++;
            if (dir > 0 && v == k.Max && k.Dec > 0 && d > 1) k.JumpsToMax++; // snapped back to an earlier peak
            if (k.AllInt && v != Math.Floor(v)) k.AllInt = false;
            if (k.Distinct < 4 && v != k.D0 && (k.Distinct < 2 || v != k.D1) && (k.Distinct < 3 || v != k.D2))
            {
                if (k.Distinct == 1) k.D1 = v; else if (k.Distinct == 2) k.D2 = v;
                k.Distinct++;
            }
            if (window != 0)
                for (int e = 0; e < 3; e++) if ((window & (1 << e)) != 0) Credit(k, e, dir, true);
            if (v < k.Min) k.Min = v;
            if (v > k.Max) k.Max = v;
            k.Last = v;
            k.SinceTick = tick; k.MovAt = movBefore; k.StillAt = stillBefore;
        }

        // ---------------------------------------------------------------- classification

        public void ClassifyAll()
        {
            Cand[] c = C;
            bool isFloatType = Val.IsFloat(Type);
            int tick = Tick, mov = movTicks, still = stillTicks;
            for (int i = 0; i < c.Length; i++) Classify(c[i], isFloatType, tick, mov, still);
        }

        /// <summary>Classifies only the values that have ever changed and returns them. The rest are
        /// static by definition, so a list of 100,000 mostly-idle values costs next to nothing.</summary>
        public List<Cand> ClassifyActive()
        {
            List<Cand> a;
            lock (active) a = new List<Cand>(active);
            bool isFloatType = Val.IsFloat(Type);
            int tick = Tick, mov = movTicks, still = stillTicks;
            for (int i = 0; i < a.Count; i++) Classify(a[i], isFloatType, tick, mov, still);
            return a;
        }

        static double Hit(Cand k, int ev, int col, int marks)
        {
            return k.M == null || marks == 0 ? 0 : Math.Min(1.0, (double)k.M[ev * 8 + col] / marks);
        }

        /// <summary>0 = this value's changes land in mark windows no more than chance would,
        /// 1 = they happen only at marks. Loses power when marks cover most of the session.</summary>
        double Ex(Cand k, int ev, bool drops, int N)
        {
            int m = Marks[ev];
            double tot = drops ? k.Dec : k.Changes;
            if (k.M == null || m == 0 || tot == 0) return 0;
            double cov = Math.Min(0.9, m * (double)(Pre + Post) / N);
            double near = Math.Min(1.0, k.M[ev * 8 + (drops ? 4 : 3)] / tot);
            return Math.Max(0, (near - cov) / (1 - cov)) * Math.Min(1.0, (1 - cov) / 0.5);
        }

        /// <summary>Stats like HP and money change a few times a second at most. Busier values are scored down.</summary>
        static double Calm(double chg) { return chg <= 0.15 ? 1.0 : Math.Max(0.4, 1.0 - (chg - 0.15) * 2); }

        /// <summary>One mark can be a coincidence; three are a pattern.</summary>
        static double Trust(int marks) { return marks >= 3 ? 1.0 : marks == 2 ? 0.85 : 0.7; }

        void Classify(Cand k, bool floatType, int tick, int movN, int stillN)
        {
            if (k.Dead) { Set(k, Kind.Unknown, 0, "address no longer readable"); return; }
            int N = tick;
            if (N < 20 || k.SinceTick == 0) { Set(k, Kind.Unknown, 0, "collecting samples"); return; }
            if (k.Changes == 0) { Set(k, Kind.Static, Math.Min(90, N / 4), "never changed"); return; }
            if (k.Min < RangeLo || k.Max > RangeHi) { Set(k, Kind.Unknown, 0, "left your expected range"); return; }
            bool peak = k.Max == RangeHi; // tops out exactly at the maximum the player typed

            // Totals including the interval that is still open.
            int open = tick - k.SinceTick + 1;
            bool zeroNow = IsZero(k.Last);
            int atMax = k.AtMax + (k.Last == k.Max ? open : 0);
            int atZero = k.AtZero + (zeroNow ? open : 0);
            int movNonZero = k.MovNonZero + (zeroNow ? 0 : movN - k.MovAt);
            int stillZero = k.StillZero + (zeroNow ? stillN - k.StillAt : 0);

            double chg = k.Changes / (double)(N - 1);
            bool isInt = !floatType || k.AllInt;
            double zeroFrac = atZero / (double)N;
            double mono = Math.Max(k.Inc, k.Dec) / (double)k.Changes;

            // Many small rises between a few big drops: something refilling itself, which money does not do.
            bool regen = k.Dec >= 2 && k.Inc > k.Dec && k.MaxInc < k.MaxDec;

            Kind best = Kind.Unknown; double bs = 0; string why = "";

            // Timer / counter: ticks along almost every sample in one direction.
            if (chg > 0.7 && mono > 0.9)
            {
                double s = 0.4 + 0.5 * chg * mono;
                if (s > bs) { bs = s; best = Kind.Timer; why = "changes every sample in one direction"; }
            }

            // Health: never negative, starts or rests at its peak, drops now and then. Nothing here depends
            // on how big the number is or how big a hit is: 5 hearts and 100,000 HP score the same.
            if (k.Min >= 0 && k.Max <= 1e7 && k.Dec >= 1 && chg < 0.5)
            {
                double h = 0.15;
                if (k.First == k.Max) h += 0.10;
                h += 0.10 * Math.Min(1.0, 1.5 * atMax / N);
                if (k.JumpsToMax > 0 || (k.Inc > 0 && k.MaxInc < k.MaxDec)) h += 0.10;
                h += 0.10 * Math.Min(1.0, k.Dec / 3.0); // one drop is weak evidence, three are solid
                if (k.Distinct >= 4) h += 0.05;
                if (regen) h += 0.10;
                if (peak) h += 0.15;
                if (k.Distinct <= 2) h *= 0.6;
                h *= Calm(chg);
                string w = "drops in steps" + (k.First == k.Max ? ", started at its peak" : "") + (k.Inc > 0 && k.MaxInc < k.MaxDec ? ", slow regen" : "") +
                    (peak ? ", peaks at your max" : "") + "; unconfirmed, mark a hit you take";
                int m = Marks[EvTookDamage];
                if (m >= 1)
                {
                    double sd = Hit(k, EvTookDamage, 2, m) * Ex(k, EvTookDamage, true, N) * Trust(m);
                    h = 0.3 * Math.Min(1.0, h / 0.6) + 0.7 * sd;
                    w = "dropped on " + (k.M == null ? 0 : k.M[2]) + "/" + m + " damage marks" + (peak ? ", peaks at your max" : "");
                }
                if (h > bs) { bs = h; best = Kind.Health; why = w; }
            }

            // Ammo / consumable: whole number that goes down by exactly one.
            if (isInt && k.Min >= 0 && k.Max <= 100000 && k.Dec >= 3 && chg < 0.6 && k.UnitDec >= 0.7 * k.Dec)
            {
                double a = 0.35 + 0.2 * k.UnitDec / k.Dec + (k.JumpsToMax > 0 ? 0.15 : 0);
                if (a > bs) { bs = a; best = Kind.Ammo; why = "counts down by 1" + (k.JumpsToMax > 0 ? ", refills to max" : ""); }
            }

            // Currency / score: whole number, rare discrete changes, grows past its start.
            if (isInt && k.Min >= 0 && k.Max <= 1e12 && chg < 0.25)
            {
                double c = 0.15;
                if (k.Max > k.First) c += 0.20;              // a wallet grows past where it started; HP does not
                if (k.Inc >= k.Dec) c += 0.10;
                if (k.JumpsToMax == 0) c += 0.05;
                if (k.UnitDec * 2 < k.Changes) c += 0.10;
                if (regen) c -= 0.15;
                c *= Math.Min(1.0, 0.25 + 0.25 * k.Changes); // a single change proves little
                if (k.Distinct <= 2) c *= 0.5;               // two values only is a flag, not a wallet
                c *= Calm(chg);
                string w = "whole number, occasional jumps" + (k.Max > k.First ? ", grew past start" : "") + "; unconfirmed, mark when it changes";
                int m = Marks[EvMoney];
                if (m >= 1)
                {
                    double sm = Hit(k, EvMoney, 0, m) * Ex(k, EvMoney, false, N) * Trust(m);
                    c = 0.3 * Math.Min(1.0, c / 0.6) + 0.7 * sm;
                    w = "changed on " + (k.M == null ? 0 : k.M[16]) + "/" + m + " money marks";
                }
                if (c > bs) { bs = c; best = Kind.Currency; why = w; }
            }

            // Speed: rests at zero, ramps smoothly, comes back to zero.
            bool haveMove = movN >= 20 && stillN >= 20;
            if (!isInt && Math.Abs(k.Max) < 1e5 && Math.Abs(k.Min) < 1e5)
            {
                double s = 0;
                string w = "rests at 0 and ramps smoothly";
                if (k.ReturnsToZero >= 1 && zeroFrac >= 0.05 && zeroFrac <= 0.97 && k.MaxStreak >= 2)
                {
                    s = 0.35;
                    if (k.ReturnsToZero >= 2) s += 0.2;
                    if (zeroFrac >= 0.2 && zeroFrac <= 0.9) s += 0.15;
                }
                if (haveMove)
                {
                    double m = (movNonZero / (double)movN) * (stillZero / (double)stillN);
                    s = 0.3 * s / 0.7 + 0.7 * m;
                    w = "non-zero while moving, zero while still";
                }
                if (s > bs) { bs = s; best = Kind.Speed; why = w; }
            }

            // Position: fractional, moves in smooth runs, never parks at zero.
            if (!isInt && zeroFrac < 0.2 && !(chg > 0.7 && mono > 0.9))
            {
                double p = 0;
                string w = "smooth runs of movement";
                if (k.MaxStreak >= 4)
                {
                    p = 0.30;
                    if (k.Flips > 0) p += 0.15;
                    if (k.Max - k.Min > 1) p += 0.10;
                    if (chg > 0.1 && chg < 0.9) p += 0.10;
                }
                if (haveMove)
                {
                    double m = Math.Min(1.0, k.MovChg / (double)movN) * (1 - Math.Min(1.0, k.StillChg / (double)stillN));
                    p = 0.3 * p / 0.65 + 0.7 * m;
                    w = "changes only while moving";
                }
                if (p > bs) { bs = p; best = Kind.Position; why = w; }
            }

            // Things that react when the player lands a hit.
            {
                int m = Marks[EvDealtDamage];
                if (m >= 1)
                {
                    double s = Hit(k, EvDealtDamage, 0, m) * Ex(k, EvDealtDamage, false, N) * Trust(m);
                    if (s > bs && s > 0.3)
                    {
                        bool down = k.M[10] >= 0.8 * k.M[8] && k.M[9] * 2 <= k.M[8] && k.Min >= 0;
                        bs = s;
                        best = down ? Kind.EnemyHealth : Kind.Damage;
                        why = "changed on " + k.M[8] + "/" + m + " hit marks" + (down ? ", always down" : "");
                    }
                }
            }

            if (isInt && k.Distinct <= 2 && k.Changes >= 2 && chg < 0.3 && bs < 0.45)
            {
                bs = 0.45; best = Kind.Flag; why = "toggles between two values";
            }

            // Background noise. Games keep plenty of values churning that look like HP or money on shape
            // alone; what gives them away is that they change when nothing happens, or change in crowds.
            if (best != Kind.Unknown && best != Kind.Timer)
            {
                double q = k.IdleChg >= 3 ? 0.2 : k.IdleChg == 2 ? 0.45 : k.IdleChg == 1 ? 0.7 : 1.0;
                string n = q < 1 ? "changes while idle" : null;
                if (k.Herd * 2 > k.Changes) { q *= 0.6; n = n == null ? "changes in bulk with many others" : n + " and in bulk"; }
                if (q < 1)
                {
                    bs *= q;
                    if (bs < 0.3) { Set(k, Kind.Unknown, (int)(bs * 100), "background noise: " + n); return; }
                    why += "; " + n;
                }
            }
            if (bs < 0.3) { Set(k, Kind.Unknown, (int)(bs * 100), "changing, no clear pattern yet"); return; }
            Set(k, best, (int)Math.Round(Math.Min(0.99, bs) * 100), why);
        }

        static void Set(Cand k, Kind kind, int conf, string why)
        {
            k.Kind = kind; k.Conf = conf; k.Why = why;
        }

        public static string Label(Kind k)
        {
            switch (k)
            {
                case Kind.Health: return "Player HP";
                case Kind.Currency: return "Currency / score";
                case Kind.Ammo: return "Ammo / consumable";
                case Kind.Speed: return "Speed";
                case Kind.Position: return "Position";
                case Kind.Timer: return "Timer / counter";
                case Kind.Damage: return "Damage dealt";
                case Kind.EnemyHealth: return "Enemy HP";
                case Kind.Flag: return "Flag / state";
                case Kind.Static: return "Static";
                default: return "Unknown";
            }
        }
    }
}
