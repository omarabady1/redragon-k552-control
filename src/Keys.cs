using System;
using System.Collections.Generic;

namespace KeyRemapper
{
    [Flags]
    public enum Mods { None = 0, Ctrl = 1, Shift = 2, Alt = 4, Win = 8 }

    public class KeyDef
    {
        public string Id, Label;
        public ushort Scan, Vk;
        public bool Ext;
        public bool SendByVk;              // no dependable scan code, so send the virtual key
        public double X = -1, Y, W = 1, H = 1; // place on the picture, in key widths; X < 0 = not drawn
        public Mods Mod;
        // Keys people type with: these must keep working normally even when they are part of a combo.
        public bool Typing { get { return Label.Length == 1 || Id == "space" || Id == "intl" || Id.StartsWith("kp") && Id != "kpenter"; } }
    }

    public static class KeyTable
    {
        public static readonly List<KeyDef> All = new List<KeyDef>();
        static readonly Dictionary<string, KeyDef> byId = new Dictionary<string, KeyDef>();
        static readonly Dictionary<int, KeyDef> byScan = new Dictionary<int, KeyDef>();
        static readonly Dictionary<int, KeyDef> byVk = new Dictionary<int, KeyDef>();

        static KeyDef Add(string id, string label, int scan, bool ext, int vk, double x, double y, double w, double h)
        {
            var k = new KeyDef { Id = id, Label = label, Scan = (ushort)scan, Ext = ext, Vk = (ushort)vk, X = x, Y = y, W = w, H = h };
            All.Add(k);
            byId[id] = k;
            if (scan != 0) byScan[scan | (ext ? 0x100 : 0)] = k;
            return k;
        }

        static void AddVk(string id, string label, int vk, bool ext, double x, double y)
        {
            var k = Add(id, label, 0, ext, vk, x, y, 1, 1);
            k.SendByVk = true;
            byVk[vk] = k;
        }

        static void Row(string ids, string labels, int scan, int[] vks, double x, double y)
        {
            var i = ids.Split(' ');
            var l = labels.Split(' ');
            for (int n = 0; n < i.Length; n++) Add(i[n], l[n], scan + n, false, vks[n], x + n, y, 1, 1);
        }

        static int[] Chars(string s)
        {
            var r = new int[s.Length];
            for (int n = 0; n < s.Length; n++) r[n] = s[n];
            return r;
        }

        static KeyTable()
        {
            const double r1 = 1.25, r2 = 2.25, r3 = 3.25, r4 = 4.25, r5 = 5.25, nav = 15.25, pad = 18.5;

            Add("esc", "Esc", 0x01, false, 0x1B, 0, 0, 1, 1);
            for (int n = 0; n < 12; n++)
                Add("f" + (n + 1), "F" + (n + 1), n < 10 ? 0x3B + n : 0x57 + n - 10, false, 0x70 + n, 2 + n + (n / 4) * 0.5, 0, 1, 1);
            Add("prtsc", "PrtSc", 0x37, true, 0x2C, nav, 0, 1, 1);
            Add("scroll", "ScrLk", 0x46, false, 0x91, nav + 1, 0, 1, 1);
            AddVk("pause", "Pause", 0x13, false, nav + 2, 0);

            Add("grave", "`", 0x29, false, 0xC0, 0, r1, 1, 1);
            Row("1 2 3 4 5 6 7 8 9 0 minus equals", "1 2 3 4 5 6 7 8 9 0 - =", 0x02,
                new[] { 0x31, 0x32, 0x33, 0x34, 0x35, 0x36, 0x37, 0x38, 0x39, 0x30, 0xBD, 0xBB }, 1, r1);
            Add("back", "Backspace", 0x0E, false, 0x08, 13, r1, 2, 1);

            Add("tab", "Tab", 0x0F, false, 0x09, 0, r2, 1.5, 1);
            Row("q w e r t y u i o p", "Q W E R T Y U I O P", 0x10, Chars("QWERTYUIOP"), 1.5, r2);
            Row("lbracket rbracket", "[ ]", 0x1A, new[] { 0xDB, 0xDD }, 11.5, r2);
            Add("backslash", "\\", 0x2B, false, 0xDC, 13.5, r2, 1.5, 1);

            Add("caps", "Caps Lock", 0x3A, false, 0x14, 0, r3, 1.75, 1);
            Row("a s d f g h j k l", "A S D F G H J K L", 0x1E, Chars("ASDFGHJKL"), 1.75, r3);
            Row("semicolon quote", "; '", 0x27, new[] { 0xBA, 0xDE }, 10.75, r3);
            Add("enter", "Enter", 0x1C, false, 0x0D, 12.75, r3, 2.25, 1);

            Add("lshift", "Shift", 0x2A, false, 0xA0, 0, r4, 2.25, 1);
            Row("z x c v b n m", "Z X C V B N M", 0x2C, Chars("ZXCVBNM"), 2.25, r4);
            Row("comma period slash", ", . /", 0x33, new[] { 0xBC, 0xBE, 0xBF }, 9.25, r4);
            Add("rshift", "Right Shift", 0x36, false, 0xA1, 12.25, r4, 2.75, 1);

            Add("lctrl", "Ctrl", 0x1D, false, 0xA2, 0, r5, 1.25, 1);
            Add("lwin", "Win", 0x5B, true, 0x5B, 1.25, r5, 1.25, 1);
            Add("lalt", "Alt", 0x38, false, 0xA4, 2.5, r5, 1.25, 1);
            Add("space", "Space", 0x39, false, 0x20, 3.75, r5, 6.25, 1);
            Add("ralt", "R Alt", 0x38, true, 0xA5, 10, r5, 1.25, 1);
            Add("rwin", "R Win", 0x5C, true, 0x5C, 11.25, r5, 1.25, 1);
            Add("menu", "Menu", 0x5D, true, 0x5D, 12.5, r5, 1.25, 1);
            Add("rctrl", "R Ctrl", 0x1D, true, 0xA3, 13.75, r5, 1.25, 1);

            Add("ins", "Ins", 0x52, true, 0x2D, nav, r1, 1, 1);
            Add("home", "Home", 0x47, true, 0x24, nav + 1, r1, 1, 1);
            Add("pgup", "PgUp", 0x49, true, 0x21, nav + 2, r1, 1, 1);
            Add("del", "Del", 0x53, true, 0x2E, nav, r2, 1, 1);
            Add("end", "End", 0x4F, true, 0x23, nav + 1, r2, 1, 1);
            Add("pgdn", "PgDn", 0x51, true, 0x22, nav + 2, r2, 1, 1);
            Add("up", "Up", 0x48, true, 0x26, nav + 1, r4, 1, 1);
            Add("left", "Left", 0x4B, true, 0x25, nav, r5, 1, 1);
            Add("down", "Down", 0x50, true, 0x28, nav + 1, r5, 1, 1);
            Add("right", "Right", 0x4D, true, 0x27, nav + 2, r5, 1, 1);

            AddVk("numlock", "NumLk", 0x90, true, pad, r1);
            Add("kpdiv", "Num /", 0x35, true, 0x6F, pad + 1, r1, 1, 1);
            Add("kpmul", "Num *", 0x37, false, 0x6A, pad + 2, r1, 1, 1);
            Add("kpsub", "Num -", 0x4A, false, 0x6D, pad + 3, r1, 1, 1);
            Add("kp7", "Num 7", 0x47, false, 0x67, pad, r2, 1, 1);
            Add("kp8", "Num 8", 0x48, false, 0x68, pad + 1, r2, 1, 1);
            Add("kp9", "Num 9", 0x49, false, 0x69, pad + 2, r2, 1, 1);
            Add("kpadd", "Num +", 0x4E, false, 0x6B, pad + 3, r2, 1, 2);
            Add("kp4", "Num 4", 0x4B, false, 0x64, pad, r3, 1, 1);
            Add("kp5", "Num 5", 0x4C, false, 0x65, pad + 1, r3, 1, 1);
            Add("kp6", "Num 6", 0x4D, false, 0x66, pad + 2, r3, 1, 1);
            Add("kp1", "Num 1", 0x4F, false, 0x61, pad, r4, 1, 1);
            Add("kp2", "Num 2", 0x50, false, 0x62, pad + 1, r4, 1, 1);
            Add("kp3", "Num 3", 0x51, false, 0x63, pad + 2, r4, 1, 1);
            Add("kpenter", "Num Enter", 0x1C, true, 0x0D, pad + 3, r4, 1, 2);
            Add("kp0", "Num 0", 0x52, false, 0x60, pad, r5, 2, 1);
            Add("kpdot", "Num .", 0x53, false, 0x6E, pad + 2, r5, 1, 1);

            Add("intl", "Extra key by Left Shift", 0x56, false, 0xE2, -1, 0, 1, 1);
            for (int n = 0; n < 12; n++) AddVk("f" + (13 + n), "F" + (13 + n), 0x7C + n, false, -1, 0);
            AddVk("volup", "Volume up", 0xAF, true, -1, 0);
            AddVk("voldown", "Volume down", 0xAE, true, -1, 0);
            AddVk("mute", "Mute", 0xAD, true, -1, 0);
            AddVk("play", "Play / Pause", 0xB3, true, -1, 0);
            AddVk("next", "Next track", 0xB0, true, -1, 0);
            AddVk("prev", "Previous track", 0xB1, true, -1, 0);
            AddVk("stop", "Stop media", 0xB2, true, -1, 0);
            AddVk("player", "Media player", 0xB5, true, -1, 0);
            AddVk("mypc", "My computer", 0xB6, true, -1, 0);
            AddVk("search", "Search", 0xAA, true, -1, 0);
            AddVk("refresh", "Browser refresh", 0xA8, true, -1, 0);
            AddVk("calc", "Calculator", 0xB7, true, -1, 0);
            AddVk("mail", "Mail", 0xB4, true, -1, 0);
            AddVk("webhome", "Browser home", 0xAC, true, -1, 0);
            AddVk("webback", "Browser back", 0xA6, true, -1, 0);
            AddVk("webforward", "Browser forward", 0xA7, true, -1, 0);

            // The K552 has no number pad: not drawn, but still there to pick or find by pressing (laptop keys).
            foreach (var k in All) if (k.X >= pad) k.X = -1;
            byId["rwin"].X = -1; // the K552 has its Fn key here

            byId["lctrl"].Mod = byId["rctrl"].Mod = Mods.Ctrl;
            byId["lshift"].Mod = byId["rshift"].Mod = Mods.Shift;
            byId["lalt"].Mod = byId["ralt"].Mod = Mods.Alt;
            byId["lwin"].Mod = byId["rwin"].Mod = Mods.Win;
        }

        public static KeyDef Get(string id)
        {
            KeyDef k;
            return id != null && byId.TryGetValue(id, out k) ? k : null;
        }

        // Turns what the Windows hook reports into one of our keys; null = leave it alone.
        public static KeyDef Identify(int vk, int scan, bool ext)
        {
            KeyDef k;
            if (byVk.TryGetValue(vk, out k)) return k;
            if (scan > 0xFF) return null; // extra Ctrl/Shift events that Windows makes up itself
            if (vk == 0xA1) return byId["rshift"]; // Windows marks Right Shift as "extended"
            if (vk == 0x2C) return byId["prtsc"];  // has another scan code while Alt is down
            return byScan.TryGetValue(scan | (ext ? 0x100 : 0), out k) ? k : null;
        }

        public static string ModText(Mods m)
        {
            var p = new List<string>();
            if ((m & Mods.Ctrl) != 0) p.Add("Ctrl");
            if ((m & Mods.Shift) != 0) p.Add("Shift");
            if ((m & Mods.Alt) != 0) p.Add("Alt");
            if ((m & Mods.Win) != 0) p.Add("Win");
            return string.Join(" + ", p.ToArray());
        }

        public static string ChordText(Mods m, List<string> with, string key)
        {
            var parts = new List<string>();
            if (m != Mods.None) parts.Add(ModText(m));
            foreach (var id in with ?? new List<string>()) parts.Add(LabelOf(id));
            parts.Add(LabelOf(key));
            return string.Join(" + ", parts.ToArray());
        }

        public static string LabelOf(string id) { var k = Get(id); return k == null ? "?" : k.Label; }
    }
}
