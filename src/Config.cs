using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace KeyRemapper
{
    public class MacroStep
    {
        public string Key { get; set; }
        public bool Up { get; set; }
        public int Delay { get; set; } // milliseconds before this step, as recorded
    }

    public class KeyAction
    {
        // normal | keys | text | open | macro | off
        public string Type { get; set; }
        public Mods Mods { get; set; }
        public List<string> With { get; set; } // more keys held down together with Key
        public string Key { get; set; }
        public string Text { get; set; }
        public string Target { get; set; }
        public List<MacroStep> Steps { get; set; }
        public bool UseTiming { get; set; }
        public bool Repeat { get; set; }

        // One key standing in for another; anything else is sent as a quick press.
        [ScriptIgnore] public bool IsPlainKey { get { return Type == "keys" && Mods == Mods.None && (With == null || With.Count == 0); } }

        public bool IsComplete()
        {
            switch (Type)
            {
                case "normal": case "off": return true;
                case "keys": return KeyTable.Get(Key) != null && (With == null || With.TrueForAll(k => KeyTable.Get(k) != null));
                case "text": return !string.IsNullOrEmpty(Text);
                case "open": return !string.IsNullOrWhiteSpace(Target);
                case "macro": return Steps != null && Steps.Count > 0;
                default: return false;
            }
        }
    }

    public class Binding
    {
        public string Key { get; set; }
        public Mods Mods { get; set; }
        public List<string> Held { get; set; } // other keys that must be held, such as Caps Lock
        public KeyAction Action { get; set; }
    }

    public class Profile
    {
        public string Name { get; set; }
        public string Exe { get; set; } // empty = applies in every app
        public List<Binding> Bindings { get; set; }
        public Profile() { Bindings = new List<Binding>(); Exe = ""; }

        public Binding Find(string key, Mods mods, List<string> held)
        {
            var id = RuleSet.Id(mods, held, key);
            return Bindings.Find(b => RuleSet.Id(b.Mods, b.Held, b.Key) == id);
        }
    }

    public class Config
    {
        public bool Enabled { get; set; }
        public bool OnlyWithDevice { get; set; }
        public string Device { get; set; }
        public bool TrayTipShown { get; set; }
        public List<Profile> Profiles { get; set; }

        public Config()
        {
            Enabled = true;
            OnlyWithDevice = true;
            Device = "VID_258A&PID_002A";
            Profiles = new List<Profile>();
        }

        public static Config Load(string path, out string warning)
        {
            warning = null;
            Config c = null;
            if (File.Exists(path))
            {
                try { c = new JavaScriptSerializer().Deserialize<Config>(File.ReadAllText(path, Encoding.UTF8)); }
                catch (Exception) { }
                if (c == null)
                {
                    var bad = path + ".unreadable-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
                    File.Copy(path, bad, true);
                    warning = "Your saved settings couldn't be read, so the app started fresh. The old file was kept as " + Path.GetFileName(bad) + ".";
                }
            }
            if (c == null) c = new Config();
            if (c.Profiles == null) c.Profiles = new List<Profile>();
            c.Profiles.RemoveAll(p => p == null);
            foreach (var p in c.Profiles)
            {
                if (p.Bindings == null) p.Bindings = new List<Binding>();
                p.Bindings.RemoveAll(b => b == null || b.Action == null || KeyTable.Get(b.Key) == null || !b.Action.IsComplete()
                    || b.Held != null && b.Held.Exists(k => KeyTable.Get(k) == null || KeyTable.Get(k).Mod != Mods.None || k == b.Key));
            }
            if (!c.Profiles.Exists(p => string.IsNullOrEmpty(p.Exe))) c.Profiles.Insert(0, new Profile { Name = "All apps" });
            return c;
        }

        public void Save(string path)
        {
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, new JavaScriptSerializer().Serialize(this), new UTF8Encoding(false));
            if (File.Exists(path)) File.Replace(tmp, path, null); else File.Move(tmp, path);
        }
    }

    // Read-only copy the engine uses, so editing in the window never races with typing.
    public class RuleSet
    {
        readonly Dictionary<string, Dictionary<string, KeyAction>> byExe =
            new Dictionary<string, Dictionary<string, KeyAction>>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, Dictionary<string, List<Mods>>> holdKeys =
            new Dictionary<string, Dictionary<string, List<Mods>>>(StringComparer.OrdinalIgnoreCase);

        public static string Id(Mods mods, List<string> held, string key)
        {
            if (held == null || held.Count == 0) return (int)mods + ":" + key;
            var h = held.ToArray();
            Array.Sort(h, StringComparer.Ordinal);
            return (int)mods + ":" + string.Join("+", h) + ">" + key;
        }

        public static RuleSet From(Config c)
        {
            var r = new RuleSet();
            foreach (var p in c.Profiles)
            {
                var map = new Dictionary<string, KeyAction>();
                var holds = new Dictionary<string, List<Mods>>();
                foreach (var b in p.Bindings)
                {
                    if (!b.Action.IsComplete()) continue;
                    map[Id(b.Mods, b.Held, b.Key)] = b.Action;
                    foreach (var k in b.Held ?? new List<string>())
                    {
                        if (!holds.ContainsKey(k)) holds[k] = new List<Mods>();
                        holds[k].Add(b.Mods);
                    }
                }
                r.byExe[p.Exe ?? ""] = map;
                r.holdKeys[p.Exe ?? ""] = holds;
            }
            return r;
        }

        // Could this key be the start of a combo, given the modifiers held right now?
        public bool IsHoldKey(string exe, Mods mods, KeyDef key)
        {
            foreach (var e in new[] { exe, "" })
            {
                Dictionary<string, List<Mods>> map;
                List<Mods> used;
                if (e == null || !holdKeys.TryGetValue(e, out map) || !map.TryGetValue(key.Id, out used)) continue;
                if (!key.Typing || used.Exists(m => (m & mods) == mods)) return true;
            }
            return false;
        }

        public KeyAction Find(string exe, Mods mods, List<string> held, string key)
        {
            Dictionary<string, KeyAction> map;
            KeyAction a;
            var id = Id(mods, held, key);
            if (!string.IsNullOrEmpty(exe) && byExe.TryGetValue(exe, out map) && map.TryGetValue(id, out a)) return a;
            return byExe.TryGetValue("", out map) && map.TryGetValue(id, out a) ? a : null;
        }
    }
}
