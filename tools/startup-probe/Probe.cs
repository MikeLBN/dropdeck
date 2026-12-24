using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

public static class Probe
{
    [DllImport("ntdll.dll")] static extern int NtSetSystemInformation(int cls, ref int info, int len);
    [DllImport("advapi32.dll", SetLastError = true)] static extern bool OpenProcessToken(IntPtr p, int access, out IntPtr tok);
    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool LookupPrivilegeValue(string sys, string name, out long luid);
    [StructLayout(LayoutKind.Sequential, Pack = 4)] struct TP { public int Count; public long Luid; public int Attr; }
    [DllImport("advapi32.dll", SetLastError = true)] static extern bool AdjustTokenPrivileges(IntPtr tok, bool all, ref TP n, int len, IntPtr prev, IntPtr rl);
    [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool SetSystemFileCacheSize(IntPtr min, IntPtr max, int flags);
    [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(int access, bool inherit, int pid);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    [DllImport("psapi.dll", SetLastError = true)] static extern bool QueryWorkingSet(IntPtr h, IntPtr buf, int size);
    [DllImport("psapi.dll", CharSet = CharSet.Unicode)] static extern int GetMappedFileNameW(IntPtr h, IntPtr addr, StringBuilder sb, int size);
    [StructLayout(LayoutKind.Sequential)] struct MBI { public IntPtr BaseAddress, AllocationBase; public int AllocationProtect; public IntPtr RegionSize; public int State, Protect, Type; }
    [DllImport("kernel32.dll")] static extern IntPtr VirtualQueryEx(IntPtr h, IntPtr addr, out MBI m, IntPtr len);
    [StructLayout(LayoutKind.Sequential)] public struct IOC { public ulong ReadOps, WriteOps, OtherOps, ReadBytes, WriteBytes, OtherBytes; }
    [DllImport("kernel32.dll")] static extern bool GetProcessIoCounters(IntPtr h, out IOC c);

    static void Enable(string priv)
    {
        IntPtr tok; long luid;
        if (!OpenProcessToken(GetCurrentProcess(), 0x28, out tok)) throw new Win32Exception();
        if (!LookupPrivilegeValue(null, priv, out luid)) throw new Win32Exception();
        var tp = new TP { Count = 1, Luid = luid, Attr = 2 };
        AdjustTokenPrivileges(tok, false, ref tp, 0, IntPtr.Zero, IntPtr.Zero);
        CloseHandle(tok);
    }

    /// <summary>Empties the file cache and the standby list, so the next start reads from disk as at logon.</summary>
    public static string Purge()
    {
        var sb = new StringBuilder();
        try { Enable("SeIncreaseQuotaPrivilege"); sb.Append("cache:" + SetSystemFileCacheSize(new IntPtr(-1), new IntPtr(-1), 0) + " "); } catch (Exception e) { sb.Append("cache:" + e.Message + " "); }
        try
        {
            Enable("SeProfileSingleProcessPrivilege");
            int cmd = 3; int r1 = NtSetSystemInformation(80, ref cmd, 4);   // flush the modified list
            cmd = 4; int r2 = NtSetSystemInformation(80, ref cmd, 4);       // purge the standby list
            sb.Append("standby:" + r1.ToString("X") + "/" + r2.ToString("X"));
        }
        catch (Exception e) { sb.Append("standby:" + e.Message); }
        return sb.ToString();
    }

    public static IOC Io(int pid)
    {
        IntPtr h = OpenProcess(0x1000, false, pid);
        IOC c; GetProcessIoCounters(h, out c); CloseHandle(h);
        return c;
    }

    /// <summary>The process's working set by the file each page comes from (KB). "(private)" is memory of its own.</summary>
    public static Dictionary<string, long> Pages(int pid)
    {
        var res = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        IntPtr h = OpenProcess(0x0400 | 0x0010 | 0x1000, false, pid);
        if (h == IntPtr.Zero) throw new Win32Exception();
        int size = 1 << 20; IntPtr buf = IntPtr.Zero;
        try
        {
            while (true)
            {
                buf = Marshal.AllocHGlobal(size);
                if (QueryWorkingSet(h, buf, size)) break;
                Marshal.FreeHGlobal(buf); buf = IntPtr.Zero; size *= 2;
                if (size > (1 << 28)) throw new Exception("working set too big");
            }
            long n = Marshal.ReadIntPtr(buf).ToInt64();
            var regions = new Dictionary<long, string>();
            var sbn = new StringBuilder(1024);
            for (long i = 0; i < n; i++)
            {
                long e = Marshal.ReadIntPtr(buf, (int)((i + 1) * IntPtr.Size)).ToInt64();
                long va = e & ~0xFFFL;
                MBI m;
                VirtualQueryEx(h, new IntPtr(va), out m, new IntPtr(Marshal.SizeOf(typeof(MBI))));
                long ab = m.AllocationBase.ToInt64();
                string name;
                if (!regions.TryGetValue(ab, out name))
                {
                    sbn.Length = 0;
                    name = GetMappedFileNameW(h, m.AllocationBase, sbn, 1024) > 0 ? sbn.ToString() : "(private)";
                    int s = name.LastIndexOf('\\'); if (s >= 0) name = name.Substring(s + 1);
                    regions[ab] = name;
                }
                long v; res.TryGetValue(name, out v); res[name] = v + 4;
            }
        }
        finally { if (buf != IntPtr.Zero) Marshal.FreeHGlobal(buf); CloseHandle(h); }
        return res;
    }
}
