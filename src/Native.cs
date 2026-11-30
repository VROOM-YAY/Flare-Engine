using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace Flare
{
    [StructLayout(LayoutKind.Sequential)]
    public struct MemInfo
    {
        public ulong BaseAddress;
        public ulong AllocationBase;
        public uint AllocationProtect;
        public uint Pad1;
        public ulong RegionSize;
        public uint State;
        public uint Protect;
        public uint Type;
        public uint Pad2;
    }

    public struct Region
    {
        public ulong Base;
        public ulong Size;
    }

    public static unsafe class Native
    {
        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
        [DllImport("kernel32.dll")]
        public static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll")]
        public static extern bool ReadProcessMemory(IntPtr h, IntPtr addr, byte* buf, UIntPtr size, out UIntPtr read);
        [DllImport("kernel32.dll")]
        public static extern bool WriteProcessMemory(IntPtr h, IntPtr addr, byte* buf, UIntPtr size, out UIntPtr written);
        [DllImport("kernel32.dll")]
        public static extern UIntPtr VirtualQueryEx(IntPtr h, IntPtr addr, out MemInfo info, UIntPtr len);
        [DllImport("kernel32.dll")]
        public static extern uint WaitForSingleObject(IntPtr h, uint ms);
        [DllImport("ntdll.dll")]
        public static extern int NtSuspendProcess(IntPtr h);
        [DllImport("ntdll.dll")]
        public static extern int NtResumeProcess(IntPtr h);
        [DllImport("user32.dll")]
        public static extern bool RegisterHotKey(IntPtr hwnd, int id, uint mods, uint vk);
        [DllImport("user32.dll")]
        public static extern bool UnregisterHotKey(IntPtr hwnd, int id);
        [DllImport("dwmapi.dll")]
        public static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
        public static extern int SetWindowTheme(IntPtr hwnd, string app, string idList);
        [DllImport("user32.dll")]
        public static extern bool SetProcessDPIAware();
        [DllImport("user32.dll")]
        public static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr w, IntPtr l);
    }

    /// <summary>An opened target process: thin wrapper over read/write/query.</summary>
    public sealed unsafe class Proc : IDisposable
    {
        public IntPtr H;
        public int Pid;
        public string Name;
        public bool CanWrite;

        const uint VM_OPERATION = 0x8, VM_READ = 0x10, VM_WRITE = 0x20, QUERY = 0x400, SUSPEND = 0x800, SYNCHRONIZE = 0x100000;

        public static Proc Open(int pid, string name)
        {
            Proc p = new Proc();
            p.Pid = pid;
            p.Name = name;
            p.H = Native.OpenProcess(VM_OPERATION | VM_READ | VM_WRITE | QUERY | SUSPEND | SYNCHRONIZE, false, pid);
            p.CanWrite = p.H != IntPtr.Zero;
            if (p.H == IntPtr.Zero)
                p.H = Native.OpenProcess(VM_READ | QUERY | SYNCHRONIZE, false, pid);
            return p.H == IntPtr.Zero ? null : p;
        }

        public bool Alive
        {
            get { return H != IntPtr.Zero && Native.WaitForSingleObject(H, 0) == 0x102; }
        }

        public bool Read(ulong addr, byte* buf, int len)
        {
            UIntPtr got;
            return Native.ReadProcessMemory(H, new IntPtr((long)addr), buf, new UIntPtr((uint)len), out got) && (int)got.ToUInt32() == len;
        }

        public bool Write(ulong addr, byte* buf, int len)
        {
            UIntPtr got;
            return Native.WriteProcessMemory(H, new IntPtr((long)addr), buf, new UIntPtr((uint)len), out got) && (int)got.ToUInt32() == len;
        }

        public bool ReadVal(ulong addr, ValType t, out long bits)
        {
            byte* b = stackalloc byte[8];
            bits = 0;
            if (!Read(addr, b, Val.Size(t))) return false;
            bits = Val.Load(t, b);
            return true;
        }

        public bool WriteVal(ulong addr, ValType t, long bits)
        {
            byte* b = stackalloc byte[8];
            Val.Store(t, bits, b);
            return Write(addr, b, Val.Size(t));
        }

        public void Suspend() { if (CanWrite) Native.NtSuspendProcess(H); }
        public void Resume() { if (CanWrite) Native.NtResumeProcess(H); }

        /// <summary>Committed, readable regions of the target, lowest address first.</summary>
        public List<Region> Regions(bool writableOnly, bool includeMapped)
        {
            const uint MEM_COMMIT = 0x1000, MEM_MAPPED = 0x40000;
            const uint PAGE_NOACCESS = 0x1, PAGE_GUARD = 0x100;
            const uint WRITABLE = 0x04 | 0x08 | 0x40 | 0x80; // RW, WRITECOPY, EXEC_RW, EXEC_WRITECOPY
            List<Region> list = new List<Region>(512);
            ulong addr = 0x10000;
            ulong end = 0x7FFFFFFEFFFFUL;
            MemInfo mi;
            UIntPtr sz = new UIntPtr((uint)sizeof(MemInfo));
            while (addr < end)
            {
                if (Native.VirtualQueryEx(H, new IntPtr((long)addr), out mi, sz) == UIntPtr.Zero) break;
                if (mi.RegionSize == 0) break;
                bool ok = mi.State == MEM_COMMIT
                    && (mi.Protect & (PAGE_GUARD | PAGE_NOACCESS)) == 0
                    && mi.Protect != 0
                    && (!writableOnly || (mi.Protect & WRITABLE) != 0)
                    && (includeMapped || mi.Type != MEM_MAPPED);
                if (ok)
                {
                    Region r;
                    r.Base = mi.BaseAddress;
                    r.Size = mi.RegionSize;
                    list.Add(r);
                }
                addr = mi.BaseAddress + mi.RegionSize;
            }
            return list;
        }

        public void Dispose()
        {
            if (H != IntPtr.Zero) { Native.CloseHandle(H); H = IntPtr.Zero; }
        }
    }
}
