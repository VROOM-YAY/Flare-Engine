using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

// A stand-in "game" for testing Flare Engine: a few values that behave like the real thing.
static unsafe class Target
{
    static void Main()
    {
        byte* m = (byte*)Marshal.AllocHGlobal(4096);
        for (int i = 0; i < 4096; i++) m[i] = 0;
        int* hp = (int*)m; int* gold = (int*)(m + 4); int* ammo = (int*)(m + 8);
        float* speed = (float*)(m + 12); float* pos = (float*)(m + 16); float* timer = (float*)(m + 20);
        *hp = 100; *gold = 250; *ammo = 30; *pos = 12.5f;
        Console.WriteLine(Process.GetCurrentProcess().Id + " " + ((ulong)m).ToString("X"));
        Random r = new Random(7);
        Stopwatch sw = Stopwatch.StartNew();
        double nextDmg = 1.7, nextRegen = 0.5, nextGold = 2.3, nextAmmo = 0.4, nextPhase = 3;
        bool moving = false; float dir = 1;
        Console.WriteLine("M0");
        while (true)
        {
            Thread.Sleep(16);
            double t = sw.Elapsed.TotalSeconds;
            *timer = (float)t;
            if (t >= nextPhase) { nextPhase += 3; moving = !moving; if (moving) dir = -dir; Console.WriteLine(moving ? "M1" : "M0"); }
            float want = moving ? 6.5f : 0f;
            if (*speed < want) *speed = Math.Min(want, *speed + 0.5f);
            if (*speed > want) *speed = Math.Max(want, *speed - 0.5f);
            *pos += *speed * 0.016f * dir;
            if (t >= nextDmg) { nextDmg += 1.3 + r.NextDouble(); *hp -= r.Next(5, 21); if (*hp <= 0) *hp = 100; Console.WriteLine("E0"); }
            if (t >= nextRegen) { nextRegen += 0.5; if (*hp < 100) (*hp)++; }
            if (t >= nextGold) { nextGold += 1.8 + r.NextDouble(); if (r.Next(5) == 0 && *gold >= 50) *gold -= 50; else *gold += r.Next(10, 150); Console.WriteLine("E2"); }
            if (t >= nextAmmo) { nextAmmo += 0.4; if (*ammo > 0) (*ammo)--; else *ammo = 30; }
        }
    }
}
