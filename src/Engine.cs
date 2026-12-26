using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;

namespace KeyRemapper
{
    public struct Stroke
    {
        public KeyDef Key; // null = a typed character
        public char Ch;
        public bool Up;
        public static Stroke Down(KeyDef k) { return new Stroke { Key = k }; }
        public static Stroke Release(KeyDef k) { return new Stroke { Key = k, Up = true }; }
    }

    public interface IOutput
    {
        void Send(List<Stroke> strokes);
        bool IsDown(KeyDef key);
    }

    public enum CaptureMode { None, Chord, Macro }

    // Decides what every key press becomes. It holds no history of what is typed.
    public class Engine : IDisposable
    {
        // An unassigned key, tapped so Windows doesn't open the Start menu or a menu bar
        // when Win or Alt is let go after we swallowed the key pressed with it.
        public static readonly KeyDef Mask = new KeyDef { Id = "mask", Vk = 0xE8, SendByVk = true };
        const long RepeatGapMs = 1500; // a longer silence means we missed the key coming up
        const long RollMs = 150;       // fast typing overlaps keys this briefly; a combo is held longer
        const long TapMs = 600;        // Caps Lock and such held longer than this were not meant as a tap

        enum HoldKind { Pass, Mapped, Swallowed, Waiting } // Waiting: may become part of a combo
        class Hold
        {
            public HoldKind Kind;
            public KeyDef Out;
            public KeyAction RepeatChord;
            public long Last, Since;
            public bool HoldKey, Used;
        }

        readonly object gate = new object();
        readonly IOutput output;
        readonly Dictionary<string, Hold> held = new Dictionary<string, Hold>();
        readonly BlockingCollection<Action> jobs = new BlockingCollection<Action>();
        RuleSet rules = new RuleSet();
        bool active;
        int generation, modsParked;

        CaptureMode capture;
        readonly List<KeyDef> captured = new List<KeyDef>();
        List<MacroStep> recorded;
        long lastRecorded;

        public event Action TogglePressed;
        public event Action<Mods, List<string>, string> Captured;
        public event Action<int> RecordingProgress;
        public event Action<string> Failed;

        public Engine(IOutput o)
        {
            output = o;
            new Thread(RunJobs) { IsBackground = true, Name = "actions" }.Start();
        }

        public void SetRules(RuleSet r) { lock (gate) rules = r; }

        public bool Active
        {
            get { lock (gate) return active; }
            set
            {
                lock (gate)
                {
                    if (active == value) return;
                    active = value;
                    if (!value) ReleaseOutputs();
                }
            }
        }

        // After the PC was locked or asleep: key releases may have gone missing.
        public void Reset()
        {
            lock (gate) { ReleaseOutputs(); held.Clear(); capture = CaptureMode.None; }
        }

        void ReleaseOutputs()
        {
            generation++;
            var s = new List<Stroke>();
            foreach (var h in held.Values)
            {
                if (h.Kind == HoldKind.Mapped) { s.Add(Stroke.Release(h.Out)); h.Kind = HoldKind.Swallowed; }
                if (h.Kind == HoldKind.Waiting) h.Kind = HoldKind.Swallowed;
                h.RepeatChord = null;
            }
            if (s.Count > 0) output.Send(s);
        }

        public void StartCapture(CaptureMode mode)
        {
            lock (gate)
            {
                capture = mode;
                captured.Clear();
                recorded = mode == CaptureMode.Macro ? new List<MacroStep>() : null;
                lastRecorded = -1;
            }
        }

        public void CancelCapture() { lock (gate) capture = CaptureMode.None; }

        public List<MacroStep> StopRecording()
        {
            lock (gate)
            {
                capture = CaptureMode.None;
                var steps = recorded ?? new List<MacroStep>();
                recorded = null;
                var down = new List<string>();
                foreach (var s in steps) { if (s.Up) down.Remove(s.Key); else down.Add(s.Key); }
                foreach (var k in down) steps.Add(new MacroStep { Key = k, Up = true });
                return steps;
            }
        }

        // Returns true when Windows should not see this key event.
        public bool Process(KeyDef key, bool up, long now, Func<string> foregroundExe)
        {
            if (key == null) return false;
            lock (gate)
            {
                Hold h;
                bool known = held.TryGetValue(key.Id, out h);
                if (up)
                {
                    if (capture == CaptureMode.Macro && known && h.Kind == HoldKind.Swallowed) Record(key, true, now);
                    if (capture == CaptureMode.Chord && captured.Contains(key)) FinishCapture();
                    if (!known) return false;
                    held.Remove(key.Id);
                    if (h.Kind == HoldKind.Mapped) output.Send(new List<Stroke> { Stroke.Release(h.Out) });
                    if (h.Kind == HoldKind.Waiting && !h.Used && (key.Typing || now - h.Since <= TapMs)) TapNormally(key, foregroundExe());
                    return h.Kind != HoldKind.Pass;
                }

                if (known && now - h.Last <= RepeatGapMs)
                {
                    h.Last = now;
                    if (h.Kind == HoldKind.Mapped) output.Send(new List<Stroke> { Stroke.Down(h.Out) });
                    else if (h.RepeatChord != null) SendChord(h.RepeatChord);
                    return h.Kind != HoldKind.Pass;
                }
                if (known) held.Remove(key.Id);

                h = new Hold { Kind = HoldKind.Pass, Last = now, Since = now };
                if (capture != CaptureMode.None)
                {
                    h.Kind = HoldKind.Swallowed;
                    held[key.Id] = h;
                    if (capture == CaptureMode.Macro) Record(key, false, now);
                    else captured.Add(key); // done when the first of them is let go
                    return true;
                }

                if (key.Id == "f12" && Holding("ctrl") && Holding("alt") && Holding("shift"))
                {
                    h.Kind = HoldKind.Swallowed;
                    held[key.Id] = h;
                    Raise(TogglePressed);
                    return true;
                }

                if (active) Press(key, h, now, foregroundExe());
                held[key.Id] = h;
                if (h.Kind == HoldKind.Mapped) output.Send(new List<Stroke> { Stroke.Down(h.Out) });
                return h.Kind != HoldKind.Pass;
            }
        }

        bool Holding(string mod) { return held.ContainsKey("l" + mod) || held.ContainsKey("r" + mod); }

        void Press(KeyDef key, Hold h, long now, string exe)
        {
            DropStaleMods();
            var mods = CurrentMods();
            var holding = held.Where(p => p.Value.HoldKey && p.Value.Kind != HoldKind.Pass).ToList();
            bool rolling = holding.Exists(p => p.Value.Kind == HoldKind.Waiting && !p.Value.Used && KeyTable.Get(p.Key).Typing && now - p.Value.Since < RollMs);
            h.HoldKey = key.Mod == Mods.None && rules.IsHoldKey(exe, mods, key);

            if (holding.Count > 0 && key.Mod == Mods.None && !rolling)
            {
                bool plain;
                var a = Resolve(exe, mods, holding.Select(p => p.Key).ToList(), key, out plain);
                if (a != null)
                {
                    foreach (var p in holding) p.Value.Used = true;
                    Execute(a, key, h, mods, plain);
                    return;
                }
            }

            // Not a combo after all: letters that were waiting are typed now, in the order they were pressed.
            bool released = false;
            if (rolling || !h.HoldKey && key.Mod == Mods.None)
            {
                foreach (var p in holding.OrderBy(p => p.Value.Since))
                {
                    if (p.Value.Kind != HoldKind.Waiting) continue;
                    var k = KeyTable.Get(p.Key);
                    if (k.Typing && !p.Value.Used) { PressNormally(k, p.Value, exe); released = true; }
                    else p.Value.Used = true;
                }
            }

            if (h.HoldKey) { h.Kind = HoldKind.Waiting; return; }
            Apply(key, h, exe, mods);
            if (released && h.Kind == HoldKind.Pass && key.Mod == Mods.None) { h.Kind = HoldKind.Mapped; h.Out = key; } // keeps the order
        }

        void PressNormally(KeyDef key, Hold h, string exe)
        {
            h.Kind = HoldKind.Pass;
            h.HoldKey = false;
            Apply(key, h, exe, CurrentMods());
            if (h.Kind == HoldKind.Pass) { h.Kind = HoldKind.Mapped; h.Out = key; }
            if (h.Kind == HoldKind.Mapped) output.Send(new List<Stroke> { Stroke.Down(h.Out) });
        }

        void TapNormally(KeyDef key, string exe)
        {
            var h = new Hold();
            PressNormally(key, h, exe);
            if (h.Kind == HoldKind.Mapped) output.Send(new List<Stroke> { Stroke.Release(h.Out) });
        }

        Mods CurrentMods()
        {
            var mods = Mods.None;
            foreach (var m in HeldMods()) mods |= m.Mod;
            return mods;
        }

        // Finds the rule for a key. Simple swaps also work together with Ctrl, Shift and so on;
        // everything else needs exactly the modifiers it was set up with.
        KeyAction Resolve(string exe, Mods mods, List<string> holding, KeyDef key, out bool plain)
        {
            plain = mods == Mods.None;
            var a = rules.Find(exe, mods, holding, key.Id);
            if (a != null || plain) return a;
            plain = true;
            a = rules.Find(exe, Mods.None, holding, key.Id);
            return a != null && (a.Type == "off" || a.IsPlainKey) ? a : null;
        }

        void Apply(KeyDef key, Hold h, string exe, Mods mods)
        {
            bool plain;
            var a = Resolve(exe, mods, null, key, out plain);
            if (a != null) Execute(a, key, h, mods, plain);
        }

        void Execute(KeyAction a, KeyDef key, Hold h, Mods mods, bool plain)
        {
            if (a.Type == "normal") return;
            if (a.IsPlainKey && plain)
            {
                h.Kind = HoldKind.Mapped;
                h.Out = KeyTable.Get(a.Key);
                return;
            }

            h.Kind = HoldKind.Swallowed;
            if (a.Type == "keys") { h.RepeatChord = a; SendChord(a); return; }
            if ((mods & (Mods.Alt | Mods.Win)) != 0) output.Send(Tap(Mask));
            if (a.Type == "off") return;
            int gen = generation;
            jobs.Add(() => Perform(a, key.Id, h, gen));
        }

        List<KeyDef> HeldMods()
        {
            var r = new List<KeyDef>();
            foreach (var p in held)
            {
                var k = p.Value.Kind == HoldKind.Pass ? KeyTable.Get(p.Key) : p.Value.Kind == HoldKind.Mapped ? p.Value.Out : null;
                if (k != null && k.Mod != Mods.None) r.Add(k);
            }
            return r;
        }

        void DropStaleMods()
        {
            if (modsParked > 0) return;
            var gone = new List<string>();
            foreach (var p in held)
            {
                var k = p.Value.Kind == HoldKind.Pass ? KeyTable.Get(p.Key) : p.Value.Kind == HoldKind.Mapped ? p.Value.Out : null;
                if (k != null && k.Mod != Mods.None && !output.IsDown(k)) gone.Add(p.Key);
            }
            foreach (var g in gone) held.Remove(g);
        }

        static List<Stroke> Tap(KeyDef k) { return new List<Stroke> { Stroke.Down(k), Stroke.Release(k) }; }

        static bool NeedsMask(List<KeyDef> mods) { return mods.Exists(m => m.Mod == Mods.Alt || m.Mod == Mods.Win); }

        // Lets go of the modifiers the person is holding, so they don't mix into what we send.
        List<Stroke> ParkMods()
        {
            var s = new List<Stroke>();
            var mods = HeldMods();
            if (NeedsMask(mods)) s.AddRange(Tap(Mask));
            foreach (var m in mods) s.Add(Stroke.Release(m));
            return s;
        }

        List<Stroke> UnparkMods()
        {
            var s = new List<Stroke>();
            var mods = HeldMods();
            foreach (var m in mods) s.Add(Stroke.Down(m));
            if (NeedsMask(mods)) s.AddRange(Tap(Mask));
            return s;
        }

        void SendChord(KeyAction a)
        {
            var s = ParkMods();
            var with = new List<KeyDef>();
            if ((a.Mods & Mods.Ctrl) != 0) with.Add(KeyTable.Get("lctrl"));
            if ((a.Mods & Mods.Shift) != 0) with.Add(KeyTable.Get("lshift"));
            if ((a.Mods & Mods.Alt) != 0) with.Add(KeyTable.Get("lalt"));
            if ((a.Mods & Mods.Win) != 0) with.Add(KeyTable.Get("lwin"));
            foreach (var k in a.With ?? new List<string>()) with.Add(KeyTable.Get(k));
            foreach (var m in with) s.Add(Stroke.Down(m));
            s.AddRange(Tap(KeyTable.Get(a.Key)));
            with.Reverse();
            foreach (var m in with) s.Add(Stroke.Release(m));
            s.AddRange(UnparkMods());
            output.Send(s);
        }

        void RunJobs()
        {
            foreach (var job in jobs.GetConsumingEnumerable())
            {
                try { job(); }
                catch (Exception e) { var f = Failed; if (f != null) f(e.Message); }
            }
        }

        bool Cancelled(int gen) { lock (gate) return gen != generation; }

        void Perform(KeyAction a, string trigger, Hold h, int gen)
        {
            if (Cancelled(gen)) return;
            if (a.Type == "open")
            {
                var target = Environment.ExpandEnvironmentVariables(a.Target.Trim().Trim('"'));
                try { using (System.Diagnostics.Process.Start(new ProcessStartInfo(target) { UseShellExecute = true })) { } }
                catch (Exception e) { throw new Exception("Couldn't open \"" + target + "\". " + e.Message); }
                return;
            }

            lock (gate)
            {
                var s = ParkMods();
                modsParked++;
                if (s.Count > 0) output.Send(s);
            }
            try
            {
                if (a.Type == "text") TypeText(a.Text, gen);
                else
                {
                    bool again;
                    do
                    {
                        PlayMacro(a, gen);
                        Hold current;
                        lock (gate) again = a.Repeat && gen == generation && held.TryGetValue(trigger, out current) && current == h;
                        if (again) Thread.Sleep(20);
                    } while (again);
                }
            }
            finally
            {
                lock (gate)
                {
                    modsParked--;
                    var s = UnparkMods();
                    if (s.Count > 0) output.Send(s);
                }
            }
        }

        void TypeText(string text, int gen)
        {
            foreach (var c in text.Replace("\r\n", "\n"))
            {
                if (Cancelled(gen)) return;
                if (c == '\n') output.Send(Tap(KeyTable.Get("enter")));
                else if (c == '\t') output.Send(Tap(KeyTable.Get("tab")));
                else output.Send(new List<Stroke> { new Stroke { Ch = c }, new Stroke { Ch = c, Up = true } });
                Thread.Sleep(2);
            }
        }

        void PlayMacro(KeyAction a, int gen)
        {
            var down = new List<KeyDef>();
            try
            {
                foreach (var step in a.Steps)
                {
                    int wait = a.UseTiming ? Math.Min(step.Delay, 10000) : 15;
                    for (; wait > 0 && !Cancelled(gen); wait -= 50) Thread.Sleep(Math.Min(wait, 50));
                    if (Cancelled(gen)) return;
                    var k = KeyTable.Get(step.Key);
                    if (k == null) continue;
                    if (step.Up) down.Remove(k); else down.Add(k);
                    output.Send(new List<Stroke> { new Stroke { Key = k, Up = step.Up } });
                }
            }
            finally
            {
                foreach (var k in down) output.Send(new List<Stroke> { Stroke.Release(k) });
            }
        }

        void Record(KeyDef key, bool up, long now)
        {
            if (recorded.Count >= 1000) return;
            recorded.Add(new MacroStep { Key = key.Id, Up = up, Delay = lastRecorded < 0 ? 0 : (int)(now - lastRecorded) });
            lastRecorded = now;
            int n = recorded.Count;
            var p = RecordingProgress;
            if (p != null) ThreadPool.QueueUserWorkItem(_ => p(n));
        }

        void FinishCapture()
        {
            capture = CaptureMode.None;
            var main = captured.LastOrDefault(k => k.Mod == Mods.None) ?? captured.Last();
            var mods = Mods.None;
            foreach (var k in captured) if (k != main) mods |= k.Mod;
            var with = captured.Where(k => k != main && k.Mod == Mods.None).Select(k => k.Id).Distinct().ToList();
            captured.Clear();
            var c = Captured;
            if (c != null) ThreadPool.QueueUserWorkItem(_ => c(mods, with, main.Id));
        }

        static void Raise(Action a) { if (a != null) ThreadPool.QueueUserWorkItem(_ => a()); }

        public void Dispose() { Active = false; jobs.CompleteAdding(); }
    }
}
