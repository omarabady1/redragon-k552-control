using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace KeyRemapper
{
    public class WindowsOutput : IOutput
    {
        public static readonly IntPtr Tag = new IntPtr(0x4B524D50); // marks events this app sent

        [StructLayout(LayoutKind.Sequential)] struct KeybdInput { public ushort Vk, Scan; public uint Flags, Time; public IntPtr Extra; }
        [StructLayout(LayoutKind.Sequential)] struct MouseInput { public int X, Y; public uint Data, Flags, Time; public IntPtr Extra; }
        [StructLayout(LayoutKind.Explicit)] struct Either { [FieldOffset(0)] public MouseInput Mouse; [FieldOffset(0)] public KeybdInput Key; }
        [StructLayout(LayoutKind.Sequential)] struct Input { public uint Type; public Either U; }

        [DllImport("user32.dll", SetLastError = true)] static extern uint SendInput(uint n, Input[] inputs, int size);
        [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);

        public void Send(List<Stroke> strokes)
        {
            var list = new Input[strokes.Count];
            for (int i = 0; i < list.Length; i++)
            {
                var s = strokes[i];
                var k = new KeybdInput { Extra = Tag, Flags = s.Up ? 2u : 0u };
                if (s.Key == null) { k.Scan = s.Ch; k.Flags |= 4; }
                else
                {
                    if (s.Key.SendByVk) k.Vk = s.Key.Vk; else { k.Scan = s.Key.Scan; k.Flags |= 8; }
                    if (s.Key.Ext) k.Flags |= 1;
                }
                list[i].Type = 1;
                list[i].U.Key = k;
            }
            SendInput((uint)list.Length, list, Marshal.SizeOf(typeof(Input)));
        }

        public bool IsDown(KeyDef key) { return (GetAsyncKeyState(key.Vk) & 0x8000) != 0; }
    }

    // Listens for key presses on its own thread, so a busy window never slows typing.
    public class KeyboardHook : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)] struct HookData { public int Vk, Scan, Flags, Time; public IntPtr Extra; }
        [StructLayout(LayoutKind.Sequential)] struct Msg { public IntPtr Hwnd; public uint Message; public IntPtr W, L; public uint Time; public int X, Y; }
        delegate IntPtr HookProc(int code, IntPtr w, IntPtr l);

        [DllImport("user32.dll", SetLastError = true)] static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr module, uint thread);
        [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr h);
        [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr h, int code, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] static extern int GetMessage(out Msg m, IntPtr h, uint min, uint max);
        [DllImport("user32.dll")] static extern bool PostThreadMessage(uint thread, uint msg, IntPtr w, IntPtr l);
        [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string name);

        const uint Rehook = 0x8001, Quit = 0x0012;
        readonly Engine engine;
        readonly bool acceptInjected;
        readonly HookProc proc;
        readonly Foreground foreground = new Foreground();
        readonly ManualResetEvent ready = new ManualResetEvent(false);
        readonly Timer refresh;
        readonly Thread thread;
        IntPtr hook;
        uint threadId;
        int error;

        public KeyboardHook(Engine e, bool acceptInjectedKeys)
        {
            engine = e;
            acceptInjected = acceptInjectedKeys;
            proc = OnKey;
            thread = new Thread(Run) { IsBackground = true, Priority = ThreadPriority.Highest, Name = "keyboard" };
            thread.Start();
            ready.WaitOne();
            if (hook == IntPtr.Zero) throw new Win32Exception(error);
            // Windows silently drops a hook that was ever too slow, so it is renewed now and then.
            refresh = new Timer(_ => Renew(), null, 60000, 60000);
        }

        public void Renew() { PostThreadMessage(threadId, Rehook, IntPtr.Zero, IntPtr.Zero); }

        void Run()
        {
            threadId = GetCurrentThreadId();
            var module = GetModuleHandle(null);
            hook = SetWindowsHookEx(13, proc, module, 0);
            error = Marshal.GetLastWin32Error();
            ready.Set();
            Msg m;
            while (hook != IntPtr.Zero && GetMessage(out m, IntPtr.Zero, 0, 0) > 0)
            {
                if (m.Message != Rehook) continue;
                var fresh = SetWindowsHookEx(13, proc, module, 0);
                if (fresh == IntPtr.Zero) continue;
                UnhookWindowsHookEx(hook);
                hook = fresh;
            }
            if (hook != IntPtr.Zero) UnhookWindowsHookEx(hook);
        }

        IntPtr OnKey(int code, IntPtr w, IntPtr l)
        {
            if (code == 0)
            {
                try
                {
                    var d = (HookData)Marshal.PtrToStructure(l, typeof(HookData));
                    bool injected = (d.Flags & 0x10) != 0;
                    // Windows passes on a keyboard's media keys (Fn + F1 and so on) as if a program had sent them.
                    bool media = d.Vk >= 0xA6 && d.Vk <= 0xB7;
                    if (!injected || (acceptInjected || media) && d.Extra != WindowsOutput.Tag)
                    {
                        var key = KeyTable.Identify(d.Vk, d.Scan, (d.Flags & 1) != 0);
                        if (engine.Process(key, (d.Flags & 0x80) != 0, Environment.TickCount & 0x7FFFFFFF, foreground.Exe)) return new IntPtr(1);
                    }
                }
                catch (Exception) { } // typing must keep working whatever happens here
            }
            return CallNextHookEx(IntPtr.Zero, code, w, l);
        }

        public void Dispose()
        {
            refresh.Dispose();
            PostThreadMessage(threadId, Quit, IntPtr.Zero, IntPtr.Zero);
            thread.Join(1000);
        }
    }

    public class Foreground
    {
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageName(IntPtr h, int flags, StringBuilder s, ref int size);

        IntPtr lastWindow;
        uint lastPid;
        string lastExe = "";

        public string Exe()
        {
            var w = GetForegroundWindow();
            uint pid;
            GetWindowThreadProcessId(w, out pid);
            if (w == lastWindow && pid == lastPid) return lastExe;
            lastWindow = w; lastPid = pid; lastExe = ExeOf(pid);
            return lastExe;
        }

        public static string ExeOf(uint pid)
        {
            var p = OpenProcess(0x1000, false, pid);
            if (p == IntPtr.Zero) return "";
            try
            {
                var s = new StringBuilder(1024);
                int n = s.Capacity;
                return QueryFullProcessImageName(p, 0, s, ref n) ? Path.GetFileName(s.ToString()) : "";
            }
            finally { CloseHandle(p); }
        }
    }

    public static class Devices
    {
        [StructLayout(LayoutKind.Sequential)] struct Entry { public IntPtr Handle; public uint Type; }
        [DllImport("user32.dll")] static extern uint GetRawInputDeviceList([Out] Entry[] list, ref uint n, uint size);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern uint GetRawInputDeviceInfo(IntPtr h, uint cmd, StringBuilder s, ref uint n);

        public static bool IsConnected(string match)
        {
            uint n = 0, size = (uint)Marshal.SizeOf(typeof(Entry));
            GetRawInputDeviceList(null, ref n, size);
            var list = new Entry[n + 8];
            n = (uint)list.Length;
            uint got = GetRawInputDeviceList(list, ref n, size);
            if (got == uint.MaxValue) return false;
            for (int i = 0; i < got; i++)
            {
                if (list[i].Type != 1) continue;
                var s = new StringBuilder(512);
                uint len = 512;
                GetRawInputDeviceInfo(list[i].Handle, 0x20000007, s, ref len);
                if (s.ToString().IndexOf(match, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            }
            return false;
        }
    }
}
