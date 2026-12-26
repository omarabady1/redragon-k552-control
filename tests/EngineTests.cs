using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using KeyRemapper;

class FakeOutput : IOutput
{
    public readonly List<string> Log = new List<string>();
    public readonly HashSet<string> Lost = new HashSet<string>();
    public void Send(List<Stroke> s) { lock (Log) foreach (var x in s) Log.Add((x.Up ? "-" : "+") + (x.Key == null ? "'" + x.Ch : x.Key.Id)); }
    public bool IsDown(KeyDef k) { return !Lost.Contains(k.Id); }
    public string Take() { lock (Log) { var r = string.Join(" ", Log); Log.Clear(); return r; } }
}

static class EngineTests
{
    static int failed, passed;
    static FakeOutput o; static Engine e; static long t; static string exe;

    static void Eq(string what, object want, object got)
    {
        if (Equals(want, got)) { passed++; return; }
        failed++;
        Console.WriteLine("FAIL " + what + "\n  want: " + want + "\n  got:  " + got);
    }
    static Binding B(string key, Mods m, KeyAction a) { return new Binding { Key = key, Mods = m, Action = a }; }
    static Binding H(string held, string key, Mods m, KeyAction a) { return new Binding { Key = key, Mods = m, Held = held.Split(' ').ToList(), Action = a }; }
    static KeyAction Keys(Mods m, string k) { return new KeyAction { Type = "keys", Mods = m, Key = k }; }
    static KeyAction A(string type) { return new KeyAction { Type = type }; }
    static void Setup(Binding[] all, Binding[] app)
    {
        o = new FakeOutput(); e = new Engine(o); t = 1000; exe = "other.exe";
        var c = new Config();
        c.Profiles.Add(new Profile { Name = "All apps", Bindings = all.ToList() });
        if (app != null) c.Profiles.Add(new Profile { Name = "Game", Exe = "Game.exe", Bindings = app.ToList() });
        e.SetRules(RuleSet.From(c)); e.Active = true;
    }
    static void Setup(params Binding[] all) { Setup(all, null); }
    static bool D(string k) { t += 10; return e.Process(KeyTable.Get(k), false, t, () => exe); }
    static bool U(string k) { t += 10; return e.Process(KeyTable.Get(k), true, t, () => exe); }
    static string Settle() { Thread.Sleep(250); return o.Take(); }

    static int Main()
    {
        Setup();
        Eq("unmapped passes", false, D("a")); Eq("unmapped up passes", false, U("a")); Eq("unmapped sends nothing", "", o.Take());

        Setup(B("caps", 0, Keys(0, "lctrl")), B("c", Mods.Ctrl, Keys(0, "f5")));
        Eq("swap swallows", true, D("caps")); D("caps"); Eq("swap up swallows", true, U("caps"));
        Eq("swap holds and repeats", "+lctrl +lctrl -lctrl", o.Take());
        D("caps"); o.Take(); D("c"); U("c");
        Eq("remapped Ctrl counts as Ctrl", "-lctrl +f5 -f5 +lctrl", o.Take());

        Setup(B("a", 0, Keys(0, "b")));
        Eq("Shift passes", false, D("lshift")); Eq("swap works with Shift", true, D("a")); Eq("Shift kept", "+b", o.Take());

        Setup(B("f1", 0, Keys(Mods.Ctrl | Mods.Shift, "s")));
        D("f1"); Eq("shortcut", "+lctrl +lshift +s -s -lshift -lctrl", o.Take());
        Eq("shortcut up swallowed", true, U("f1")); Eq("nothing on up", "", o.Take());
        D("lctrl"); Eq("shortcut needs exact modifiers", false, D("f1"));

        Setup(B("j", Mods.Win, Keys(0, "down")), B("d", Mods.Win, A("off")));
        D("lwin"); D("j");
        Eq("Win combo lets go of Win and masks", "+mask -mask -lwin +down -down +lwin +mask -mask", o.Take());
        U("j"); D("d"); Eq("blocked Win combo doesn't open Start", "+mask -mask", o.Take());

        Setup(new[] { B("a", 0, Keys(0, "b")), B("q", 0, A("off")) }, new[] { B("a", 0, A("normal")), B("z", 0, Keys(0, "x")) });
        exe = "game.exe";
        Eq("app rule: back to normal", false, D("a")); U("a"); Eq("app falls back to All apps", true, D("q")); U("q");
        D("z"); U("z"); Eq("app rule used", "+x -x", o.Take());
        exe = "other.exe"; Eq("app rule not used elsewhere", false, D("z"));

        Setup(B("a", 0, Keys(0, "b")));
        D("a"); e.Active = false; Eq("turning off lets go of keys", "+b -b", o.Take());
        Eq("its release is still swallowed", true, U("a")); Eq("off means normal", false, D("a")); U("a");

        Setup(B("caps", 0, Keys(0, "lctrl")));
        int toggles = 0; e.TogglePressed += () => toggles++;
        D("lctrl"); D("lalt"); D("lshift"); Eq("emergency shortcut swallowed", true, D("f12")); Thread.Sleep(80); Eq("emergency shortcut", 1, toggles);

        Setup(B("t", Mods.Ctrl, new KeyAction { Type = "text", Text = "H\u0645\n" }));
        D("lctrl"); D("t"); D("t");
        Eq("text once, Ctrl let go", "-lctrl +'H -'H +'\u0645 -'\u0645 +enter -enter +lctrl", Settle());

        var steps = new List<MacroStep> { new MacroStep { Key = "lctrl" }, new MacroStep { Key = "c" }, new MacroStep { Key = "c", Up = true }, new MacroStep { Key = "lctrl", Up = true } };
        Setup(B("m", 0, new KeyAction { Type = "macro", Steps = steps }));
        D("m"); U("m"); Eq("macro", "+lctrl +c -c -lctrl", Settle());
        Setup(B("m", 0, new KeyAction { Type = "macro", Steps = steps, Repeat = true }));
        D("m"); Thread.Sleep(300); U("m"); var n = Settle().Split(' ').Length; Eq("macro repeats while held", true, n >= 8 && n % 4 == 0);
        Eq("macro stops after release", "", Settle());
        Setup(B("m", 0, new KeyAction { Type = "macro", UseTiming = true, Steps = new List<MacroStep> { new MacroStep { Key = "a" }, new MacroStep { Key = "a", Up = true, Delay = 5000 } } }));
        D("m"); Thread.Sleep(100); e.Active = false; Eq("turning off stops a macro and lets go", "+a -a", Settle());

        Setup(B("s", 0, new KeyAction { Type = "text", Text = "x" }));
        D("s"); Settle(); t += 5000; D("s"); Eq("missed release doesn't block next press", "+'x -'x", Settle());
        Setup(B("a", 0, Keys(Mods.Ctrl, "c")));
        D("lwin"); o.Lost.Add("lwin"); Eq("stuck Win is noticed", true, D("a"));

        // combos with ordinary keys
        Setup(H("caps", "j", 0, Keys(0, "down")), H("caps", "t", 0, Keys(Mods.Ctrl, "c")));
        Eq("combo: hold key waits", true, D("caps")); Eq("combo: sends nothing yet", "", o.Take());
        D("j"); D("j"); U("j"); Eq("combo: fires, holds, repeats", "+down +down -down", o.Take());
        D("t"); U("t"); Eq("combo: shortcut", "+lctrl +c -c -lctrl", o.Take());
        U("caps"); Eq("combo: hold key does nothing extra", "", o.Take());
        D("caps"); U("caps"); Eq("combo: tapping the hold key still works", "+caps -caps", o.Take());
        D("caps"); t += 2000; U("caps"); Eq("combo: long unused hold is not a tap", "", o.Take());
        Eq("combo: other key alone is normal", false, D("j")); U("j");
        D("caps"); Eq("combo: unset key works as normal", false, D("x")); U("x"); U("caps"); Eq("combo: and hold key stays quiet", "", o.Take());
        D("lshift"); D("caps"); D("j"); U("j"); U("caps"); U("lshift"); Eq("combo: Shift carries over to simple keys", "+down -down", o.Take());

        Setup(H("a", "s", 0, Keys(0, "f5")), H("a s", "d", 0, Keys(0, "f6")));
        D("a"); U("a"); Eq("typing: letter still types", "+a -a", o.Take());
        D("a"); t += 30; D("s"); U("a"); U("s"); Eq("typing: fast overlap stays text, in order", "+a -a +s -s", o.Take());
        D("a"); t += 30; Eq("typing: fast overlap with unset key", true, D("n")); U("a"); U("n"); Eq("typing: order kept", "+a +n -a -n", o.Take());
        D("a"); t += 300; D("s"); U("s"); U("a"); Eq("typing: deliberate hold is a combo", "+f5 -f5", o.Take());
        D("a"); t += 300; D("s"); t += 300; D("d"); Eq("typing: three keys", "+f5 +f6", o.Take()); U("d"); U("s"); U("a"); o.Take();
        D("lctrl"); Eq("typing: Ctrl + A is untouched", false, D("a")); U("a"); U("lctrl"); o.Take();
        D("a"); t += 20; D("lshift"); U("a"); D("b"); Eq("typing: a then Shift+B", "+a -a", o.Take()); U("b"); U("lshift"); o.Take();
        D("a"); e.Active = false; Eq("combo: turning off while waiting", true, U("a")); Eq("combo: nothing left over", "", o.Take());

        Setup(H("a s", "d", 0, Keys(0, "f6")));
        D("a"); t += 300; D("s"); U("a"); U("s"); Eq("typing: slow letters that both can start a combo", "+a -a +s -s", o.Take());
        D("s"); t += 200; D("a"); t += 200; D("d"); U("d"); U("a"); U("s"); Eq("combo: order of held keys doesn't matter", "+f6 -f6", o.Take());
        Setup(H("caps", "a", 0, Keys(0, "home")), B("caps", 0, Keys(0, "esc")));
        D("caps"); U("caps"); Eq("combo: hold key can have its own tap action", "+esc -esc", o.Take());
        Setup(new Binding[0], new[] { H("a", "s", 0, Keys(0, "f5")) });
        Eq("combo: other apps unaffected", false, D("a")); U("a"); exe = "game.exe"; Eq("combo: only in its app", true, D("a")); U("a"); o.Take();
        Setup(B("f1", 0, new KeyAction { Type = "keys", Mods = Mods.Ctrl, With = new List<string> { "k", "j" }, Key = "l" }));
        D("f1"); Eq("sends several keys together", "+lctrl +k +j +l -l -j -k -lctrl", o.Take());

        Setup(B("a", 0, Keys(0, "b")));
        string cap = null; e.Captured += (m, w, k) => cap = (int)m + ":" + string.Join("+", w) + ":" + k;
        e.StartCapture(CaptureMode.Chord); D("lctrl"); D("lshift"); Eq("capture swallows", true, D("a")); Eq("captured release swallowed", true, U("a")); Thread.Sleep(50); Eq("captures shortcut", "3::a", cap);
        U("lshift"); U("lctrl"); Eq("capture sends nothing", "", o.Take());
        e.StartCapture(CaptureMode.Chord); D("ralt"); U("ralt"); Thread.Sleep(50); Eq("captures lone modifier", "0::ralt", cap);
        e.StartCapture(CaptureMode.Chord); D("caps"); D("lctrl"); D("a"); D("a"); D("s"); U("a"); U("s"); U("lctrl"); U("caps"); Thread.Sleep(50); Eq("captures several keys", "1:caps+a:s", cap); Eq("multi capture sends nothing", "", o.Take());
        e.StartCapture(CaptureMode.Macro); D("h"); D("h"); U("h"); D("lctrl");
        Eq("records, ignores repeats, closes open keys", "h,-h,lctrl,-lctrl", string.Join(",", e.StopRecording().Select(s => (s.Up ? "-" : "") + s.Key)));

        Eq("ids are unique", KeyTable.All.Count, KeyTable.All.Select(k => k.Id).Distinct().Count());
        foreach (var k in KeyTable.All) Eq("identify " + k.Id, k, KeyTable.Identify(k.Vk, k.Scan, k.Ext));
        Eq("Right Shift quirk", "rshift", KeyTable.Identify(0xA1, 0x36, true).Id); Eq("fake Ctrl ignored", null, KeyTable.Identify(0xA2, 0x21D, false));
        var drawn = KeyTable.All.Where(k => k.X >= 0).ToList(); Eq("K552 layout, no number pad, Fn drawn separately", 86, drawn.Count);
        foreach (var a in drawn) foreach (var b in drawn)
            if (a != b && a.X < b.X + b.W && b.X < a.X + a.W && a.Y < b.Y + b.H && b.Y < a.Y + a.H) Eq("overlap " + a.Id + "/" + b.Id, false, true);

        var path = Path.Combine(Path.GetTempPath(), "kr-" + Guid.NewGuid().ToString("N") + ".json"); string warn;
        var cfg = Config.Load(path, out warn);
        cfg.Profiles[0].Bindings.Add(B("m", Mods.Alt, new KeyAction { Type = "macro", Steps = steps, Repeat = true })); cfg.Profiles[0].Bindings.Add(B("t", 0, new KeyAction { Type = "text", Text = "\u0645\u0631\u062D\u0628\u0627 \"q\"" }));
        cfg.Save(path); cfg.Save(path); var back = Config.Load(path, out warn);
        Eq("settings survive saving", "4 True \u0645\u0631\u062D\u0628\u0627 \"q\"", back.Profiles[0].Find("m", Mods.Alt, null).Action.Steps.Count + " " + back.Profiles[0].Find("m", Mods.Alt, null).Action.Repeat + " " + back.Profiles[0].Find("t", 0, null).Action.Text);
        File.WriteAllText(path, "{broken"); back = Config.Load(path, out warn); Eq("broken file: fresh start and a backup", true, warn != null && back.Profiles.Count == 1 && Directory.GetFiles(Path.GetTempPath(), Path.GetFileName(path) + ".unreadable-*").Length == 1);
        foreach (var f in Directory.GetFiles(Path.GetTempPath(), Path.GetFileName(path) + "*")) File.Delete(f);

        var light = new byte[42]; light[0] = 10; light[1] = 1; light[2] = 7; light[3] = 3; light[4] = 5;
        var sent = LightPacket.Apply(light, 9, null, 2);
        Eq("light: only the asked bytes change", "10 9 7 3 2 0", string.Join(" ", sent.Take(5)) + " " + sent.Skip(5).Max());
        Eq("light: input left alone", 1, (int)light[1]);
        Func<Action, bool> refuses = x => { try { x(); return false; } catch (Exception) { return true; } };
        Eq("light: refuses effect 0", true, refuses(() => LightPacket.Apply(light, 0, null, null))); Eq("light: refuses effect 10", true, refuses(() => LightPacket.Apply(light, 10, null, null)));
        Eq("light: refuses brightness 0", true, refuses(() => LightPacket.Apply(light, null, null, 0))); Eq("light: refuses brightness 6", true, refuses(() => LightPacket.Apply(light, null, null, 6)));
        Eq("light: refuses unseen speed", true, refuses(() => LightPacket.Apply(light, null, 4, null)));
        foreach (var at in new[] { 0, 1, 2, 3, 4, 5, 41 }) { var odd = (byte[])light.Clone(); odd[at] = 99; Eq("light: refuses unknown settings, byte " + at, true, refuses(() => LightPacket.Apply(odd, 1, null, null))); }

        Console.WriteLine(passed + " passed, " + failed + " failed");
        return failed == 0 ? 0 : 1;
    }
}
