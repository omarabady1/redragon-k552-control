// Reads (never writes) the K552's lighting settings (report 10) and key map (report 9).
//   ReadLighting.exe            print both once
//   ReadLighting.exe watch 60   print the settings each time they change, for 60 seconds
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

static class ReadLighting
{
    [StructLayout(LayoutKind.Sequential)] struct Did { public int Size; public Guid G; public int F; public IntPtr R; }
    [DllImport("hid.dll")] static extern void HidD_GetHidGuid(out Guid g);
    [DllImport("hid.dll", SetLastError = true)] static extern bool HidD_GetFeature(SafeFileHandle h, byte[] b, int n);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode)] static extern IntPtr SetupDiGetClassDevsW(ref Guid g, string e, IntPtr h, int f);
    [DllImport("setupapi.dll")] static extern bool SetupDiEnumDeviceInterfaces(IntPtr s, IntPtr d, ref Guid g, int i, ref Did o);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode)] static extern bool SetupDiGetDeviceInterfaceDetailW(IntPtr s, ref Did d, IntPtr b, int n, out int r, IntPtr z);
    [DllImport("setupapi.dll")] static extern bool SetupDiDestroyDeviceInfoList(IntPtr s);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern SafeFileHandle CreateFileW(string n, uint a, uint s, IntPtr x, uint d, uint f, IntPtr t);

    static string FindPath(string part)
    {
        Guid g; HidD_GetHidGuid(out g);
        var s = SetupDiGetClassDevsW(ref g, null, IntPtr.Zero, 0x12);
        try
        {
            for (int i = 0; ; i++)
            {
                var d = new Did { Size = Marshal.SizeOf(typeof(Did)) };
                if (!SetupDiEnumDeviceInterfaces(s, IntPtr.Zero, ref g, i, ref d)) return null;
                int r; SetupDiGetDeviceInterfaceDetailW(s, ref d, IntPtr.Zero, 0, out r, IntPtr.Zero);
                var b = Marshal.AllocHGlobal(r); Marshal.WriteInt32(b, IntPtr.Size == 8 ? 8 : 6);
                SetupDiGetDeviceInterfaceDetailW(s, ref d, b, r, out r, IntPtr.Zero);
                var p = Marshal.PtrToStringUni(IntPtr.Add(b, 4)); Marshal.FreeHGlobal(b);
                if (p.ToLowerInvariant().Contains("vid_258a&pid_002a&mi_01&" + part)) return p;
            }
        }
        finally { SetupDiDestroyDeviceInfoList(s); }
    }
    static byte[] Get(string col, byte report, int size)
    {
        var p = FindPath(col);
        if (p == null) throw new Exception("Keyboard not found");
        using (var h = CreateFileW(p, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero)) // 0 = no read/write access requested
        {
            var b = new byte[size]; b[0] = report;
            if (h.IsInvalid || !HidD_GetFeature(h, b, size)) throw new Exception("Report " + report + " can't be read (error " + Marshal.GetLastWin32Error() + ")");
            return b;
        }
    }
    static string Hex(IEnumerable<byte> b) { return string.Join(" ", b.Select(x => x.ToString("X2"))); }
    static int Main(string[] a)
    {
        try
        {
            var cfg = Get("col06", 10, 42);
            Console.WriteLine("settings: " + Hex(cfg)); Console.Out.Flush();
            if (a.Length == 0) { var m = Get("col05", 9, 505); Console.WriteLine("keymap:"); for (int i = 1; i < 505; i += 32) Console.WriteLine("  " + Hex(m.Skip(i).Take(32))); return 0; }
            for (var sw = Stopwatch.StartNew(); sw.Elapsed.TotalSeconds < int.Parse(a[1]); Thread.Sleep(250))
            {
                var now = Get("col06", 10, 42);
                if (now.SequenceEqual(cfg)) continue;
                Console.WriteLine(sw.Elapsed.TotalSeconds.ToString("0.0") + "s " + string.Join(", ", Enumerable.Range(0, 42).Where(i => now[i] != cfg[i]).Select(i => "byte " + i + ": " + cfg[i] + " -> " + now[i]))); Console.Out.Flush();
                cfg = now;
            }
            return 0;
        }
        catch (Exception e) { Console.WriteLine(e.Message); return 1; }
    }
}
