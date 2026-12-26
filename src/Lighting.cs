using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;

namespace KeyRemapper
{
    public class LightState
    {
        public int Mode, Speed, Brightness; // Speed: lower is faster
        public override string ToString() { return Mode + "/" + Speed + "/" + Brightness; }
    }

    public interface ILighting
    {
        LightState Read();
        LightState Change(int? mode, int? speed, int? brightness); // null = keep
    }

    // Lighting settings of the Redragon K552-KB: report 10, 42 bytes.
    //   [1] effect 1-9   [2] colour group (left alone)   [3] speed   [4] brightness   [5..41] zero
    // Meanings were worked out by watching the keyboard's own Fn shortcuts. No other report is ever
    // written; report 5 in particular belongs to the firmware updater.
    public static class LightPacket
    {
        public const int Size = 42, Report = 10, MaxMode = 9, MinBrightness = 1, MaxBrightness = 5, SlowestSeen = 3;

        public static LightState Parse(byte[] b)
        {
            if (b.Length != Size || b[0] != Report || b[1] < 1 || b[1] > MaxMode || b[2] > 15 || b[3] > 5 || b[4] > MaxBrightness || b.Skip(5).Any(x => x != 0))
                throw new InvalidOperationException("The keyboard reported lighting settings this app doesn't know, so it won't change them.");
            return new LightState { Mode = b[1], Speed = b[3], Brightness = b[4] };
        }

        public static byte[] Apply(byte[] current, int? mode, int? speed, int? brightness)
        {
            var now = Parse(current);
            if (mode < 1 || mode > MaxMode) throw new ArgumentOutOfRangeException("mode");
            if (speed < 0 || speed > Math.Max(SlowestSeen, now.Speed)) throw new ArgumentOutOfRangeException("speed");
            if (brightness < MinBrightness || brightness > MaxBrightness) throw new ArgumentOutOfRangeException("brightness");
            var b = (byte[])current.Clone();
            if (mode.HasValue) b[1] = (byte)mode.Value;
            if (speed.HasValue) b[3] = (byte)speed.Value;
            if (brightness.HasValue) b[4] = (byte)brightness.Value;
            return b;
        }
    }

    public class KeyboardLighting : ILighting
    {
        // Other keyboards share this one's USB ID but expect different commands,
        // so its built-in key table (report 9) has to match as well.
        const string KeyTableHash = "ed004553fa48457030102380ddc866dab1a8ed3b953cd8e0c73c9321c9c30959";

        readonly object gate = new object();
        string checkedPath;

        public LightState Read()
        {
            lock (gate) return LightPacket.Parse(Get(Path(), LightPacket.Report, LightPacket.Size));
        }

        public LightState Change(int? mode, int? speed, int? brightness)
        {
            lock (gate)
            {
                var path = Path();
                var before = Get(path, LightPacket.Report, LightPacket.Size);
                var want = LightPacket.Apply(before, mode, speed, brightness);
                if (want.SequenceEqual(before)) return LightPacket.Parse(before); // spare the keyboard's memory
                using (var h = Open(path))
                    if (!HidD_SetFeature(h, want, want.Length)) throw new InvalidOperationException("The keyboard didn't accept the change.");
                System.Threading.Thread.Sleep(60);
                var after = Get(path, LightPacket.Report, LightPacket.Size);
                if (!after.SequenceEqual(want)) throw new InvalidOperationException("The keyboard didn't keep the change.");
                return LightPacket.Parse(after);
            }
        }

        string Path()
        {
            var path = Find("vid_258a&pid_002a&mi_01&col06");
            var table = Find("vid_258a&pid_002a&mi_01&col05");
            if (path == null || table == null) { checkedPath = null; throw new InvalidOperationException("Plug in Gaming KB to change its lighting."); }
            if (path == checkedPath) return path;
            using (var sha = SHA256.Create())
            {
                var hash = BitConverter.ToString(sha.ComputeHash(Get(table, 9, 505))).Replace("-", "").ToLowerInvariant();
                if (hash != KeyTableHash) throw new InvalidOperationException("This isn't the K552-KB this page was made for, so lighting is turned off to be safe.");
            }
            checkedPath = path;
            return path;
        }

        static SafeFileHandle Open(string path)
        {
            var h = CreateFileW(path, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
            if (h.IsInvalid) throw new InvalidOperationException("The keyboard is busy. Try again in a moment.");
            return h;
        }

        static byte[] Get(string path, byte report, int size)
        {
            using (var h = Open(path))
            {
                var b = new byte[size];
                b[0] = report;
                if (!HidD_GetFeature(h, b, size)) throw new InvalidOperationException("The keyboard didn't answer. Try again in a moment.");
                return b;
            }
        }

        [StructLayout(LayoutKind.Sequential)] struct Interface { public int Size; public Guid Class; public int Flags; public IntPtr Reserved; }
        [DllImport("hid.dll")] static extern void HidD_GetHidGuid(out Guid g);
        [DllImport("hid.dll")] static extern bool HidD_GetFeature(SafeFileHandle h, byte[] b, int n);
        [DllImport("hid.dll")] static extern bool HidD_SetFeature(SafeFileHandle h, byte[] b, int n);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode)] static extern IntPtr SetupDiGetClassDevsW(ref Guid g, string e, IntPtr h, int f);
        [DllImport("setupapi.dll")] static extern bool SetupDiEnumDeviceInterfaces(IntPtr s, IntPtr d, ref Guid g, int i, ref Interface o);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode)] static extern bool SetupDiGetDeviceInterfaceDetailW(IntPtr s, ref Interface d, IntPtr b, int n, out int r, IntPtr z);
        [DllImport("setupapi.dll")] static extern bool SetupDiDestroyDeviceInfoList(IntPtr s);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern SafeFileHandle CreateFileW(string n, uint a, uint s, IntPtr x, uint d, uint f, IntPtr t);

        static string Find(string part)
        {
            Guid g;
            HidD_GetHidGuid(out g);
            var s = SetupDiGetClassDevsW(ref g, null, IntPtr.Zero, 0x12);
            try
            {
                for (int i = 0; ; i++)
                {
                    var d = new Interface { Size = Marshal.SizeOf(typeof(Interface)) };
                    if (!SetupDiEnumDeviceInterfaces(s, IntPtr.Zero, ref g, i, ref d)) return null;
                    int n;
                    SetupDiGetDeviceInterfaceDetailW(s, ref d, IntPtr.Zero, 0, out n, IntPtr.Zero);
                    var b = Marshal.AllocHGlobal(n);
                    try
                    {
                        Marshal.WriteInt32(b, IntPtr.Size == 8 ? 8 : 6);
                        if (!SetupDiGetDeviceInterfaceDetailW(s, ref d, b, n, out n, IntPtr.Zero)) continue;
                        var p = Marshal.PtrToStringUni(IntPtr.Add(b, 4));
                        if (p.IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0) return p;
                    }
                    finally { Marshal.FreeHGlobal(b); }
                }
            }
            finally { SetupDiDestroyDeviceInfoList(s); }
        }
    }

    // Stands in for the keyboard in the automatic tests, so they never change the real one.
    public class SimulatedLighting : ILighting
    {
        byte[] b = new byte[LightPacket.Size];
        public SimulatedLighting() { b[0] = 10; b[1] = 1; b[2] = 1; b[3] = 3; b[4] = 5; }
        public LightState Read() { return LightPacket.Parse(b); }
        public LightState Change(int? m, int? s, int? l) { b = LightPacket.Apply(b, m, s, l); return LightPacket.Parse(b); }
    }
}
