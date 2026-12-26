// Runs the real app with temporary settings, presses F13-F18 through Windows and checks what comes out.
// Everything the app sends (except a bare Ctrl) is caught here, so nothing reaches other windows.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using KeyRemapper;

static class LiveTest
{
    [StructLayout(LayoutKind.Sequential)] struct Data { public int Vk, Scan, Flags, Time; public IntPtr Extra; }
    [StructLayout(LayoutKind.Sequential)] struct Msg { public IntPtr H; public uint M; public IntPtr W, L; public uint T; public int X, Y; }
    delegate IntPtr Proc(int c, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] static extern IntPtr SetWindowsHookEx(int id, Proc p, IntPtr m, uint t);
    [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr h, int c, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] static extern int GetMessage(out Msg m, IntPtr h, uint a, uint b);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string n);
    [DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, uint flags, IntPtr extra);

    static readonly List<string> log = new List<string>();
    static readonly Proc proc = OnKey;
    static int failed;

    static IntPtr OnKey(int c, IntPtr w, IntPtr l)
    {
        var d = (Data)Marshal.PtrToStructure(l, typeof(Data));
        if (c == 0 && (d.Flags & 0x10) != 0)
        {
            bool ours = d.Extra == WindowsOutput.Tag;
            var k = KeyTable.Identify(d.Vk, d.Scan, (d.Flags & 1) != 0);
            var name = d.Vk == 0xE7 ? "'" + (char)d.Scan : d.Vk == 0xE8 ? "mask" : k == null ? "vk" + d.Vk.ToString("X") : k.Id;
            lock (log) log.Add((ours ? "" : "raw:") + ((d.Flags & 0x80) != 0 ? "-" : "+") + name);
            if (k == null || k.Mod != Mods.Ctrl) return new IntPtr(1);
        }
        return CallNextHookEx(IntPtr.Zero, c, w, l);
    }
    static byte Scan(int vk) { return (byte)(vk == 0xA2 ? 0x1D : 0); }
    static void Press(int vk) { keybd_event((byte)vk, Scan(vk), 0, IntPtr.Zero); Thread.Sleep(30); }
    static void Release(int vk) { keybd_event((byte)vk, Scan(vk), 2, IntPtr.Zero); Thread.Sleep(30); }
    static void Check(string what, string want)
    {
        Thread.Sleep(250);
        string got; lock (log) { got = string.Join(" ", log.ToArray()); log.Clear(); }
        if (got == want) { Console.WriteLine("ok   " + what); return; }
        failed++; Console.WriteLine("FAIL " + what + "\n  want: " + want + "\n  got:  " + got);
    }
    static Binding B(string k, Mods m, KeyAction a) { return new Binding { Key = k, Mods = m, Action = a }; }

    static int Main(string[] args)
    {
        var dir = Path.Combine(Path.GetTempPath(), "kr-live-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "settings.json");
        var made = Path.Combine(dir, "opened.txt");
        File.WriteAllText(Path.Combine(dir, "open.vbs"), "CreateObject(\"Scripting.FileSystemObject\").CreateTextFile \"" + made + "\"");
        string warn;
        var c = Config.Load(path, out warn);
        var b = c.Profiles[0].Bindings;
        b.Add(B("f13", 0, new KeyAction { Type = "keys", Key = "f20" }));
        b.Add(B("f14", 0, new KeyAction { Type = "keys", Mods = Mods.Ctrl | Mods.Shift, Key = "a" }));
        b.Add(B("f15", 0, new KeyAction { Type = "text", Text = "Hi \u0645" }));
        b.Add(B("f16", 0, new KeyAction { Type = "off" }));
        b.Add(B("f17", 0, new KeyAction { Type = "open", Target = Path.Combine(dir, "open.vbs") }));
        b.Add(B("f13", Mods.Ctrl, new KeyAction { Type = "keys", Key = "volup" }));
        b.Add(new Binding { Held = new List<string> { "f21" }, Key = "f22", Action = new KeyAction { Type = "keys", Key = "f23" } });
        c.Save(path);

        var t = new Thread(() => { SetWindowsHookEx(13, proc, GetModuleHandle(null), 0); Msg m; while (GetMessage(out m, IntPtr.Zero, 0, 0) > 0) { } }) { IsBackground = true };
        t.Start();
        Thread.Sleep(200);
        using (var app = Process.Start(args[0], "--tray --test \"" + path + "\""))
        {
            try
            {
                Thread.Sleep(3000);
                if (app.HasExited) { Console.WriteLine("FAIL app closed"); return 1; }
                lock (log) log.Clear();
                Press(0x7C); Press(0x7C); Release(0x7C); Check("key swap, held", "+f20 +f20 -f20");
                Press(0x7D); Release(0x7D); Check("shortcut", "+lctrl +lshift +a -a -lshift -lctrl");
                Press(0x7E); Release(0x7E); Check("typed text", "+'H -'H +'i -'i +'  -'  +'\u0645 -'\u0645");
                Press(0x7F); Release(0x7F); Check("do nothing", "");
                Press(0x81); Release(0x81); Check("unset key left alone", "raw:+f18 raw:-f18");
                Press(0xA2); Press(0x7C); Release(0x7C); Release(0xA2); Check("Ctrl combo to volume", "raw:+lctrl -lctrl +volup -volup +lctrl raw:-lctrl");
                Press(0x84); Press(0x85); Release(0x85); Release(0x84); Check("two-key combo", "+f23 -f23");
                Press(0x84); Release(0x84); Check("tapping the combo's first key", "+f21 -f21");
                Press(0x80); Release(0x80); for (int i = 0; i < 40 && !File.Exists(made); i++) Thread.Sleep(100);
                Check("open: key swallowed", ""); if (File.Exists(made)) Console.WriteLine("ok   open: file launched"); else { failed++; Console.WriteLine("FAIL open"); }
                var sw = Stopwatch.StartNew(); for (int i = 0; i < 200; i++) { keybd_event(0x81, 0, 0, IntPtr.Zero); keybd_event(0x81, 0, 2, IntPtr.Zero); }
                Console.WriteLine("time per key event: " + (sw.Elapsed.TotalMilliseconds / 400).ToString("0.000") + " ms");
            }
            finally { if (!app.HasExited) { app.Kill(); app.WaitForExit(); } Directory.Delete(dir, true); }
        }
        Console.WriteLine(failed == 0 ? "all live checks passed" : failed + " failed");
        return failed;
    }
}
