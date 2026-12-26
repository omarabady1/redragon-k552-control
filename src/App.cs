using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using WinForms = System.Windows.Forms;

[assembly: AssemblyTitle("Redragon K552 Control")]
[assembly: AssemblyProduct("Redragon K552 Control")]
[assembly: AssemblyVersion("1.0.0.0")]
[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]

namespace KeyRemapper
{
    public static class Program
    {
        [STAThread]
        public static int Main(string[] args)
        {
            var folder = AppDomain.CurrentDomain.BaseDirectory;
            var configPath = Path.Combine(folder, "settings.json");
            bool tray = false, test = false;
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "--tray") tray = true;
                else if (args[i] == "--test" && i + 1 < args.Length) { test = true; configPath = args[++i]; } // used by the automatic tests
            }

            bool first, newBuild;
            var name = test ? "KeyRemapper-test" : "KeyRemapper";
            using (var mutex = new Mutex(true, name + "-running", out first))
            using (var show = new EventWaitHandle(false, EventResetMode.AutoReset, name + "-show"))
            using (var quit = new EventWaitHandle(false, EventResetMode.AutoReset, name + "-quit"))
            using (var build = new Mutex(false, name + "-" + Assembly.GetExecutingAssembly().ManifestModule.ModuleVersionId, out newBuild))
            {
                if (!first)
                {
                    if (!newBuild) { show.Set(); return 0; } // this very version is running: bring it up
                    if (!TakeOver(mutex, quit)) return 0;
                }
                try
                {
                    var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                    var ui = new Ui(configPath, test);
                    ThreadPool.RegisterWaitForSingleObject(show, (s, t) => app.Dispatcher.BeginInvoke(new Action(ui.Show)), null, -1, false);
                    ThreadPool.RegisterWaitForSingleObject(quit, (s, t) => app.Dispatcher.BeginInvoke(new Action(ui.Exit)), null, -1, false);
                    if (!tray) ui.Show();
                    app.Run();
                    ui.Close();
                    return 0;
                }
                catch (Exception e)
                {
                    MessageBox.Show("Redragon K552 Control has to close.\n\n" + e.Message, "Redragon K552 Control", MessageBoxButton.OK, MessageBoxImage.Error);
                    return 1;
                }
            }
        }

        // An older version is still running. Ask it to quit; versions from before this existed need the person's OK.
        static bool TakeOver(Mutex mutex, EventWaitHandle quit)
        {
            quit.Set();
            if (Acquire(mutex, 4000)) { quit.Reset(); return true; }
            quit.Reset();
            if (MessageBox.Show("An older version of Redragon K552 Control is still running.\n\nClose it and open this one? Your key settings are kept.", "Redragon K552 Control",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return false;
            using (var me = Process.GetCurrentProcess())
                foreach (var p in Process.GetProcessesByName(me.ProcessName))
                    using (p) if (p.Id != me.Id && p.SessionId == me.SessionId) { p.Kill(); p.WaitForExit(3000); }
            if (Acquire(mutex, 3000)) return true;
            MessageBox.Show("The older version didn't close. Restart your PC, then open Redragon K552 Control again.", "Redragon K552 Control", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }

        static bool Acquire(Mutex m, int ms)
        {
            try { return m.WaitOne(ms); }
            catch (AbandonedMutexException) { return true; } // the other copy ended; it's ours now
        }
    }

    class CapView { public Button Button; public TextBlock Label, Action; }

    public class Ui
    {
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run", RunName = "KeyRemapper";
        const double Unit = 50, Gap = 4;
        static readonly Brush White = Brushes.White, Ink = Solid("#F4F1F1"), Muted = Solid("#ADA8AA"), Accent = Solid("#D21F2B"), AccentEdge = Solid("#7A0F17"),
            Cap = Solid("#302E32"), GreyCap = Solid("#232125"), CapEdge = Solid("#454147"), OffCap = Solid("#0A0A0B"), OffEdge = Solid("#6B656A"),
            Inherited = Solid("#4B1A1F"), InheritedEdge = Solid("#7A2A32"), HoldCap = Solid("#F4F1F1"), HoldEdge = Solid("#9A9496"), Dark = Solid("#151416");
        static readonly string[] Types = { "inherit", "normal", "keys", "text", "open", "macro", "off" };

        readonly string configPath;
        readonly bool test;
        readonly Config config;
        readonly WindowsOutput output = new WindowsOutput();
        readonly Engine engine;
        readonly KeyboardHook hook;
        readonly Window window;
        readonly WinForms.NotifyIcon tray;
        readonly WinForms.MenuItem trayEnabled;
        readonly Dictionary<string, CapView> caps = new Dictionary<string, CapView>();
        readonly Dictionary<string, RadioButton> types = new Dictionary<string, RadioButton>();
        readonly Dictionary<string, KeyAction> drafts = new Dictionary<string, KeyAction>();
        readonly DispatcherTimer saveTimer, deviceTimer, lightTimer;
        readonly ILighting lighting;
        // Names come from another project's notes on this controller; the numbers are the keyboard's own.
        static readonly string[] EffectNames = { "Steady", "Fade away", "Breathing", "Custom keys", "Marquee", "Diagonal", "Snake", "Flowing", "Stars" };
        readonly List<RadioButton> effects = new List<RadioButton>();
        int? wantMode, wantSpeed, wantBrightness;
        int slowest = LightPacket.SlowestSeen;
        bool lightBusy;

        Profile profile;
        KeyDef selected;
        string type;
        List<string> shownHeld = new List<string>(), wantHeld = new List<string>();
        Button fnCap;
        Mods shownMods; // follows the buttons only once a running recording has been stored
        bool loading, connected, exiting, findingKey, recording, capturing;

        static Brush Solid(string hex) { var b = (Brush)new BrushConverter().ConvertFromString(hex); b.Freeze(); return b; }
        T Get<T>(string name) where T : class { return (T)window.FindName(name); }

        public Ui(string path, bool testing)
        {
            configPath = path;
            test = testing;
            string warning;
            config = Config.Load(path, out warning);
            profile = config.Profiles.First(p => string.IsNullOrEmpty(p.Exe));

            using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("MainWindow.xaml")) window = (Window)XamlReader.Load(s);
            using (var icon = Assembly.GetExecutingAssembly().GetManifestResourceStream("app.ico")) window.Icon = System.Windows.Media.Imaging.BitmapFrame.Create(icon, System.Windows.Media.Imaging.BitmapCreateOptions.None, System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);

            engine = new Engine(output);
            engine.SetRules(RuleSet.From(config));
            engine.TogglePressed += () => Later(() => SetEnabled(!config.Enabled));
            engine.Captured += (m, w, k) => Later(() => OnCaptured(m, w, k));
            engine.RecordingProgress += n => Later(() => { if (recording) Get<TextBlock>("Steps").Text = n + (n == 1 ? " step" : " steps") + " recorded"; });
            engine.Failed += m => Later(() => Balloon(m));

            DarkTitleBar(window);
            BuildBoard();
            Wire();

            tray = new WinForms.NotifyIcon { Text = "Redragon K552 Control", Visible = !test };
            using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("app.ico")) tray.Icon = new System.Drawing.Icon(s, WinForms.SystemInformation.SmallIconSize);
            trayEnabled = new WinForms.MenuItem("Remapping", (s, e) => SetEnabled(!config.Enabled));
            tray.ContextMenu = new WinForms.ContextMenu(new[] {
                new WinForms.MenuItem("Open", (s, e) => Show()) { DefaultItem = true }, trayEnabled, new WinForms.MenuItem("-"),
                new WinForms.MenuItem("Exit", (s, e) => Exit()) });
            tray.MouseClick += (s, e) => { if (e.Button == WinForms.MouseButtons.Left) Show(); };

            saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            saveTimer.Tick += (s, e) => SaveNow();
            deviceTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            deviceTimer.Tick += (s, e) => { UpdateActive(); if (OnLightPage && window.IsVisible) RefreshLight(); };
            lighting = test ? (ILighting)new SimulatedLighting() : new KeyboardLighting();
            lightTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) }; // one command per drag, not dozens
            lightTimer.Tick += (s, e) => SendLight();
            WireLight();
            deviceTimer.Start();

            SystemEvents.SessionSwitch += OnSession;
            SystemEvents.PowerModeChanged += OnPower;

            loading = true;
            Get<CheckBox>("Enabled").IsChecked = config.Enabled;
            Get<CheckBox>("OnlyDevice").IsChecked = config.OnlyWithDevice;
            Get<CheckBox>("AutoStart").IsChecked = !test && RefreshAutoStart();
            loading = false;
            FillProfiles();
            Select(KeyTable.Get("caps"));
            UpdateActive();
            hook = new KeyboardHook(engine, test);
            if (warning != null) MessageBox.Show(warning, "Redragon K552 Control", MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        [System.Runtime.InteropServices.DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int what, ref int value, int size);
        static void DarkTitleBar(Window w)
        {
            w.SourceInitialized += (s, e) => { int on = 1; DwmSetWindowAttribute(new System.Windows.Interop.WindowInteropHelper(w).Handle, 20, ref on, 4); };
        }

        void Later(Action a) { window.Dispatcher.BeginInvoke(a); }
        void OnSession(object s, SessionSwitchEventArgs e) { engine.Reset(); hook.Renew(); }
        void OnPower(object s, PowerModeChangedEventArgs e) { if (e.Mode == PowerModes.Resume) { engine.Reset(); hook.Renew(); } }

        public void Show()
        {
            window.Show();
            if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
            window.Activate();
        }

        public void Exit() { exiting = true; window.Close(); Application.Current.Shutdown(); }

        public void Close()
        {
            SystemEvents.SessionSwitch -= OnSession;
            SystemEvents.PowerModeChanged -= OnPower;
            tray.Visible = false;
            tray.Dispose();
            engine.Dispose();
            hook.Dispose();
            if (saveTimer.IsEnabled) SaveNow();
        }

        void Balloon(string text) { if (!test) tray.ShowBalloonTip(5000, "Redragon K552 Control", text, WinForms.ToolTipIcon.None); }

        // ---- on/off, device, startup ----

        void SetEnabled(bool on)
        {
            config.Enabled = on;
            loading = true; Get<CheckBox>("Enabled").IsChecked = on; loading = false;
            UpdateActive();
            Changed();
            if (!window.IsActive) Balloon(on ? "Remapping is on." : "Remapping is off. Your keys work as normal.");
        }

        void UpdateActive()
        {
            connected = Devices.IsConnected(config.Device);
            engine.Active = config.Enabled && (connected || !config.OnlyWithDevice);
            trayEnabled.Checked = config.Enabled;
            string s;
            if (!config.Enabled) s = "Remapping is off. Your keys work as normal.";
            else if (!connected && config.OnlyWithDevice) s = "Paused until Gaming KB is plugged in.";
            else s = (connected ? "Gaming KB is connected. " : "Gaming KB isn't connected. ") + "Changes save and apply right away.";
            Get<TextBlock>("Status").Text = s;
        }

        bool RefreshAutoStart()
        {
            using (var k = Registry.CurrentUser.OpenSubKey(RunKey, true))
            {
                if (k == null || k.GetValue(RunName) == null) return false;
                k.SetValue(RunName, StartCommand()); // keeps working after the folder is moved
                return true;
            }
        }

        static string StartCommand() { return "\"" + Assembly.GetExecutingAssembly().Location + "\" --tray"; }

        void SetAutoStart(bool on)
        {
            using (var k = Registry.CurrentUser.CreateSubKey(RunKey))
                if (on) k.SetValue(RunName, StartCommand()); else k.DeleteValue(RunName, false);
        }

        void Changed() { engine.SetRules(RuleSet.From(config)); saveTimer.Stop(); saveTimer.Start(); }

        void SaveNow()
        {
            saveTimer.Stop();
            try { config.Save(configPath); }
            catch (Exception e) { Get<TextBlock>("Status").Text = "Couldn't save your settings. " + e.Message; Balloon("Couldn't save your settings. " + e.Message); }
        }

        // ---- the keyboard picture ----

        void BuildBoard()
        {
            var board = Get<Canvas>("Board");
            board.Width = 18.25 * Unit; board.Height = 6.25 * Unit;
            foreach (var k in KeyTable.All.Where(k => k.X >= 0))
            {
                var key = k;
                var view = new CapView
                {
                    Label = new TextBlock { Text = k.Label.Replace("Num ", "").Replace("Right Shift", "Shift"), FontSize = k.Label.Length > 1 && !k.Id.StartsWith("kp") ? 11 : 14, TextTrimming = TextTrimming.CharacterEllipsis },
                    Action = new TextBlock { FontSize = 10.5, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Bottom }
                };
                var g = new Grid();
                g.Children.Add(view.Label);
                g.Children.Add(view.Action);
                view.Button = new Button { Style = (Style)window.FindResource("Cap"), Content = g, Width = k.W * Unit - Gap, Height = k.H * Unit - Gap, HorizontalContentAlignment = HorizontalAlignment.Stretch };
                view.Button.Click += (s, e) => Select(key);
                Canvas.SetLeft(view.Button, k.X * Unit);
                Canvas.SetTop(view.Button, k.Y * Unit);
                board.Children.Add(view.Button);
                caps[k.Id] = view;
            }
            fnCap = new Button { Style = (Style)window.FindResource("Cap"), Content = new TextBlock { Text = "Fn", FontSize = 11, Foreground = Muted }, Width = 1.25 * Unit - Gap, Height = Unit - Gap, Background = GreyCap, BorderBrush = CapEdge };
            fnCap.Click += (s, e) => { StopCaptures(); ShowFn(true); };
            Canvas.SetLeft(fnCap, 11.25 * Unit);
            Canvas.SetTop(fnCap, 5.25 * Unit);
            board.Children.Add(fnCap);
        }

        void ShowFn(bool on)
        {
            Show("FnInfo", on);
            Show("KeyEditor", !on);
            fnCap.Tag = on ? "selected" : null;
            if (on) foreach (var v in caps.Values) v.Button.Tag = null;
        }

        void HoldKeys(List<string> keys)
        {
            StopCaptures();
            wantHeld = keys;
            Select(keys.Contains(selected.Id) ? KeyTable.Get("j") : selected);
        }

        // Everything that can stand for "another key": handy single keys, plus every combination in use.
        void FillHeld()
        {
            bool was = loading;
            loading = true;
            var c = Get<ComboBox>("HeldKeys");
            c.Items.Clear();
            var sets = new List<List<string>> { new List<string>() };
            foreach (var k in new[] { "menu", "caps", "tab", "grave", "scroll", "pause", "ins" }) sets.Add(new List<string> { k });
            foreach (var p in config.Profiles) foreach (var b in p.Bindings) if (b.Held != null && b.Held.Count > 0) sets.Add(b.Held);
            sets.Add(shownHeld);
            var seen = new HashSet<string>();
            foreach (var set in sets)
            {
                var id = RuleSet.Id(Mods.None, set, "");
                if (!seen.Add(id)) continue;
                var name = set.Count == 0 ? "No other key" : string.Join(" + ", set.Select(KeyTable.LabelOf).ToArray());
                var item = new ComboBoxItem { Content = set.Count == 1 && set[0] == "menu" ? name + " (next to Fn)" : name, Tag = set };
                c.Items.Add(item);
                if (id == RuleSet.Id(Mods.None, shownHeld, "")) c.SelectedItem = item;
            }
            loading = was;
        }

        Mods CurrentMods() { return shownMods; }

        Mods ReadMods()
        {
            var m = Mods.None;
            if (Get<ToggleButton>("ModCtrl").IsChecked == true) m |= Mods.Ctrl;
            if (Get<ToggleButton>("ModShift").IsChecked == true) m |= Mods.Shift;
            if (Get<ToggleButton>("ModAlt").IsChecked == true) m |= Mods.Alt;
            if (Get<ToggleButton>("ModWin").IsChecked == true) m |= Mods.Win;
            return m;
        }

        bool IsAppProfile { get { return !string.IsNullOrEmpty(profile.Exe); } }
        Profile Everywhere { get { return config.Profiles.First(p => string.IsNullOrEmpty(p.Exe)); } }

        static string Describe(KeyAction a)
        {
            switch (a.Type)
            {
                case "keys": return KeyTable.ChordText(a.Mods, a.With, a.Key);
                case "text": return "\u201C" + a.Text.Replace("\r", "").Replace('\n', ' ') + "\u201D";
                case "open": return "Open " + ShortTarget(a.Target);
                case "macro": return "Macro";
                case "off": return "Nothing";
                default: return "Normal";
            }
        }

        static string ShortTarget(string t)
        {
            t = t.Trim().Trim('"');
            Uri u;
            if (t.Contains("://") && Uri.TryCreate(t, UriKind.Absolute, out u) && u.Host != "") return u.Host.StartsWith("www.") ? u.Host.Substring(4) : u.Host;
            var i = t.TrimEnd('\\', '/').LastIndexOfAny(new[] { '\\', '/' });
            var n = i >= 0 ? t.TrimEnd('\\', '/').Substring(i + 1) : t;
            return n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || n.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) ? n.Substring(0, n.Length - 4) : n;
        }

        void PaintBoard()
        {
            var mods = CurrentMods();
            foreach (var p in caps)
            {
                var k = KeyTable.Get(p.Key);
                var v = p.Value;
                var own = profile.Find(p.Key, mods, shownHeld);
                var from = own ?? (IsAppProfile ? Everywhere.Find(p.Key, mods, shownHeld) : null);
                Brush top = k.Typing ? Cap : GreyCap, edge = CapEdge, ink = Ink;
                var text = from == null ? "" : Describe(from.Action);
                if (from != null && own == null) { top = Inherited; edge = InheritedEdge; }
                else if (own != null && own.Action.Type == "off") { top = OffCap; edge = OffEdge; ink = Muted; }
                else if (own != null && own.Action.Type != "normal") { top = Accent; edge = AccentEdge; ink = White; }
                bool hold = shownHeld.Contains(p.Key);
                if (hold) { top = HoldCap; edge = HoldEdge; ink = Dark; }
                v.Button.Background = top; v.Button.BorderBrush = edge;
                v.Label.Foreground = v.Action.Foreground = ink;
                v.Action.Text = hold ? "Hold" : from == null ? "" : from.Action.Type == "open" ? ShortTarget(from.Action.Target) : from.Action.Type == "off" ? "Off" : from.Action.Type == "text" ? from.Action.Text.Trim() : text;
                v.Button.Tag = k == selected ? "selected" : null;
                var name = hold ? k.Label + ", held down" : KeyTable.ChordText(mods, shownHeld, k.Id);
                v.Button.ToolTip = text == "" ? null : name + ": " + text;
                AutomationProperties.SetName(v.Button, text == "" ? name : name + ", set to " + text);
            }
        }

        // ---- editor ----

        void Select(KeyDef k)
        {
            StopCaptures();
            shownMods = ReadMods();
            shownHeld = wantHeld = wantHeld.Where(h => h != k.Id).ToList(); // a key can't be held for itself
            FillHeld();
            Get<TextBlock>("HeldNote").Text = shownHeld.Exists(h => KeyTable.Get(h).Typing) ? "Letters used this way are typed when you let go of them."
                : shownHeld.Count > 0 ? "A quick tap still does its normal job." : "";
            ShowFn(false);
            selected = k;
            drafts.Clear();
            var b = profile.Find(k.Id, CurrentMods(), shownHeld);
            type = b == null ? (IsAppProfile ? "inherit" : "normal") : b.Action.Type;
            if (b != null) drafts[type] = b.Action;
            ShowEditor();
        }

        KeyAction Draft()
        {
            KeyAction a;
            if (!drafts.TryGetValue(type, out a)) drafts[type] = a = new KeyAction { Type = type };
            return a;
        }

        void ShowEditor()
        {
            loading = true;
            Get<TextBlock>("KeyName").Text = KeyTable.ChordText(CurrentMods(), shownHeld, selected.Id);
            foreach (var t in types) t.Value.IsChecked = t.Key == type;
            types["inherit"].Visibility = IsAppProfile ? Visibility.Visible : Visibility.Collapsed;
            Show("PanelKeys", type == "keys"); Show("Text", type == "text"); Show("PanelOpen", type == "open"); Show("PanelMacro", type == "macro");
            Show("PanelNote", type == "normal" || type == "inherit" || type == "off");
            var a = Draft();
            Get<TextBlock>("PanelNote").Text = type == "off" ? "Pressing it does nothing."
                : type == "inherit" ? "Follows whatever you set under All apps." : IsAppProfile ? "Works as a normal key in " + profile.Name + "." : "Choose what this key should do instead.";
            ShowCapture(a);
            var special = Get<ComboBox>("Special");
            special.SelectedItem = a.IsPlainKey ? special.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == a.Key) : null;
            Get<TextBox>("Text").Text = type == "text" ? a.Text ?? "" : "";
            Get<TextBox>("Target").Text = type == "open" ? a.Target ?? "" : "";
            Get<Button>("Record").Content = recording ? "Stop recording" : a.Steps != null && a.Steps.Count > 0 ? "Record again" : "Record";
            Get<CheckBox>("Timing").IsChecked = a.UseTiming;
            Get<CheckBox>("Repeat").IsChecked = a.Repeat;
            if (!recording) Get<TextBlock>("Steps").Text = StepsText(a.Steps);
            loading = false;
            ShowNow();
            PaintBoard();
        }

        void Show(string name, bool on) { Get<FrameworkElement>(name).Visibility = on ? Visibility.Visible : Visibility.Collapsed; }

        void ShowNow()
        {
            var mods = CurrentMods();
            var own = profile.Find(selected.Id, mods, shownHeld);
            var from = own ?? (IsAppProfile ? Everywhere.Find(selected.Id, mods, shownHeld) : null);
            Get<TextBlock>("KeyNow").Text = from == null || from.Action.Type == "normal" ? "Works as normal" : "Now: " + Describe(from.Action);
        }

        void ShowCapture(KeyAction a)
        {
            Get<Button>("Capture").Content = capturing ? "Press them together, then let go\u2026" : a.Type == "keys" && a.Key != null ? KeyTable.ChordText(a.Mods, a.With, a.Key) : "Click, then press the keys";
        }

        static string StepsText(List<MacroStep> steps)
        {
            if (steps == null || steps.Count == 0) return "Click Record, press your keys, then click Stop recording.";
            var r = new List<string>();
            for (int i = 0; i < steps.Count; i++)
            {
                var k = KeyTable.Get(steps[i].Key);
                var n = k == null ? "?" : k.Label;
                if (!steps[i].Up && i + 1 < steps.Count && steps[i + 1].Up && steps[i + 1].Key == steps[i].Key) { r.Add(n); i++; }
                else r.Add(steps[i].Up ? "let go of " + n : "hold " + n);
            }
            return string.Join(",  ", r.ToArray());
        }

        void Commit()
        {
            if (loading) return;
            var mods = CurrentMods();
            var b = profile.Find(selected.Id, mods, shownHeld);
            if (type == "inherit" || type == "normal" && !IsAppProfile) { if (b != null) profile.Bindings.Remove(b); }
            else
            {
                var a = Draft();
                if (a.IsComplete())
                {
                    if (b == null) profile.Bindings.Add(b = new Binding { Key = selected.Id, Mods = mods, Held = shownHeld.ToList() });
                    b.Action = a;
                }
                else if (b != null && b.Action == a) profile.Bindings.Remove(b); // its text was cleared
            }
            Changed();
            ShowNow();
            PaintBoard();
        }

        void OnCaptured(Mods m, List<string> with, string key)
        {
            if (findingKey)
            {
                StopCaptures();
                loading = true;
                Get<ToggleButton>("ModCtrl").IsChecked = (m & Mods.Ctrl) != 0;
                Get<ToggleButton>("ModShift").IsChecked = (m & Mods.Shift) != 0;
                Get<ToggleButton>("ModAlt").IsChecked = (m & Mods.Alt) != 0;
                Get<ToggleButton>("ModWin").IsChecked = (m & Mods.Win) != 0;
                loading = false;
                wantHeld = with;
                Select(KeyTable.Get(key));
                CapView v;
                if (caps.TryGetValue(key, out v)) v.Button.Focus();
            }
            else if (capturing && type == "keys")
            {
                capturing = false;
                drafts["keys"] = new KeyAction { Type = "keys", Mods = m, With = with, Key = key };
                Commit();
                ShowEditor();
            }
        }

        void StopCaptures()
        {
            if (recording) FinishRecording();
            if (!findingKey && !capturing) return;
            findingKey = capturing = false;
            engine.CancelCapture();
            Get<Button>("FindKey").Content = "Press a key or combo";
            if (selected != null) ShowCapture(Draft());
        }

        void FinishRecording()
        {
            recording = false;
            var steps = engine.StopRecording();
            var old = Draft();
            if (steps.Count > 0)
            {
                drafts["macro"] = new KeyAction { Type = "macro", Steps = steps, UseTiming = old.UseTiming, Repeat = old.Repeat };
                Commit();
            }
            ShowEditor();
        }

        // ---- lighting ----

        bool OnLightPage { get { return Get<RadioButton>("TabLight").IsChecked == true; } }

        void WireLight()
        {
            for (int i = 0; i < EffectNames.Length; i++)
            {
                int mode = i + 1;
                var r = new RadioButton { Style = (Style)window.FindResource("Choice"), GroupName = "effect", Content = mode + "  " + EffectNames[i] };
                r.Checked += (s, e) => { if (!loading) { wantMode = mode; QueueLight(); } };
                effects.Add(r);
                Get<WrapPanel>("Effects").Children.Add(r);
            }
            Get<Slider>("Brightness").ValueChanged += (s, e) => { if (!loading) { wantBrightness = (int)Math.Round(e.NewValue); QueueLight(); } };
            Get<Slider>("Speed").ValueChanged += (s, e) => { if (!loading) { wantSpeed = slowest - (int)Math.Round(e.NewValue); QueueLight(); } };
            RoutedEventHandler turn = (s, e) =>
            {
                StopCaptures();
                bool light = OnLightPage;
                Show("Toolbar", !light); Show("BoardBox", !light); Show("EditorPanel", !light); Show("LightPanel", light);
                if (light) RefreshLight();
            };
            Get<RadioButton>("TabKeys").Checked += turn;
            Get<RadioButton>("TabLight").Checked += turn;
            Show("LightControls", false);
        }

        void QueueLight() { lightTimer.Stop(); lightTimer.Start(); }
        bool LightPending { get { return wantMode.HasValue || wantSpeed.HasValue || wantBrightness.HasValue; } }

        void SendLight()
        {
            if (lightBusy) return; // the timer comes round again
            lightTimer.Stop();
            int? m = wantMode, s = wantSpeed, b = wantBrightness;
            wantMode = wantSpeed = wantBrightness = null;
            RunLight(() => lighting.Change(m, s, b));
        }

        void RefreshLight() { if (!lightBusy && !LightPending) RunLight(lighting.Read); }

        void RunLight(Func<LightState> work)
        {
            lightBusy = true;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                LightState state = null;
                string problem = null;
                try { state = work(); }
                catch (Exception e) { problem = e.Message; }
                Later(() => { lightBusy = false; ShowLight(state, problem); });
            });
        }

        void ShowLight(LightState state, string problem)
        {
            Show("LightControls", state != null);
            Get<TextBlock>("LightNote").Text = problem ?? "Changes go straight to the keyboard. The colors are built into this model, so they can't be changed.";
            if (state == null || LightPending) return;
            loading = true;
            slowest = Math.Max(LightPacket.SlowestSeen, state.Speed);
            for (int i = 0; i < effects.Count; i++) effects[i].IsChecked = i + 1 == state.Mode;
            Get<Slider>("Brightness").Value = state.Brightness;
            Get<Slider>("Speed").Maximum = slowest;
            Get<Slider>("Speed").Value = slowest - state.Speed;
            loading = false;
        }

        // Checked/Unchecked rather than Click, so assistive tools can use the switches too.
        void OnSwitch(string name, Action changed)
        {
            RoutedEventHandler h = (s, e) => { if (!loading) changed(); };
            Get<ToggleButton>(name).Checked += h;
            Get<ToggleButton>(name).Unchecked += h;
        }

        void Wire()
        {
            foreach (var t in Types)
            {
                var name = t;
                var r = types[t] = Get<RadioButton>("Type" + char.ToUpper(t[0]) + t.Substring(1));
                r.Checked += (s, e) =>
                {
                    if (loading) return;
                    StopCaptures();
                    type = name;
                    Commit();
                    ShowEditor();
                    if (name == "text") Get<TextBox>("Text").Focus();
                    if (name == "open") Get<TextBox>("Target").Focus();
                };
            }
            foreach (var n in new[] { "ModCtrl", "ModShift", "ModAlt", "ModWin" }) OnSwitch(n, () => Select(selected));

            Get<Button>("FindKey").Content = "Press a key or combo";
            Get<ComboBox>("HeldKeys").SelectionChanged += (s, e) =>
            {
                var i = Get<ComboBox>("HeldKeys").SelectedItem as ComboBoxItem;
                if (!loading && i != null) { var keys = (List<string>)i.Tag; Later(() => HoldKeys(keys)); }
            };
            Get<Button>("FnMenu").Click += (s, e) => HoldKeys(new List<string> { "menu" });
            Get<Button>("FnCaps").Click += (s, e) => HoldKeys(new List<string> { "caps" });

            Get<Button>("Capture").Click += (s, e) =>
            {
                bool start = !capturing;
                StopCaptures();
                capturing = start;
                if (start) engine.StartCapture(CaptureMode.Chord);
                ShowCapture(Draft());
            };
            Get<Button>("FindKey").Click += (s, e) =>
            {
                bool start = !findingKey;
                StopCaptures();
                if (!start) return;
                findingKey = true;
                engine.StartCapture(CaptureMode.Chord);
                Get<Button>("FindKey").Content = "Press, then let go\u2026";
            };
            Get<Button>("Record").Click += (s, e) =>
            {
                if (recording) { FinishRecording(); return; }
                StopCaptures();
                recording = true;
                engine.StartCapture(CaptureMode.Macro);
                Get<Button>("Record").Content = "Stop recording";
                Get<TextBlock>("Steps").Text = "Press your keys now. They won't reach other apps while you record.";
            };
            window.Deactivated += (s, e) => StopCaptures();

            var special = Get<ComboBox>("Special");
            foreach (var k in KeyTable.All.Where(k => k.X < 0 && k.Id != "intl" && k.Id != "rwin").OrderBy(k => k.Id.StartsWith("kp") || k.Id == "numlock" ? 2 : k.Id.StartsWith("f") ? 1 : 0))
                special.Items.Add(new ComboBoxItem { Content = k.Label, Tag = k.Id });
            special.SelectionChanged += (s, e) =>
            {
                var i = special.SelectedItem as ComboBoxItem;
                if (loading || i == null) return;
                StopCaptures();
                drafts["keys"] = new KeyAction { Type = "keys", Key = (string)i.Tag };
                Commit();
                ShowCapture(Draft());
            };

            Get<TextBox>("Text").TextChanged += (s, e) => { if (loading) return; Draft().Text = Get<TextBox>("Text").Text; Commit(); };
            Get<TextBox>("Target").TextChanged += (s, e) => { if (loading) return; Draft().Target = Get<TextBox>("Target").Text; Commit(); };
            Get<Button>("Browse").Click += (s, e) =>
            {
                var d = new OpenFileDialog { Title = "Choose an app or file", Filter = "Apps|*.exe;*.lnk|All files|*.*", FilterIndex = 2, DereferenceLinks = false };
                if (d.ShowDialog(window) == true) Get<TextBox>("Target").Text = d.FileName;
            };
            OnSwitch("Timing", () => { Draft().UseTiming = Get<CheckBox>("Timing").IsChecked == true; Commit(); });
            OnSwitch("Repeat", () => { Draft().Repeat = Get<CheckBox>("Repeat").IsChecked == true; Commit(); });

            OnSwitch("Enabled", () => SetEnabled(Get<CheckBox>("Enabled").IsChecked == true));
            OnSwitch("OnlyDevice", () => { config.OnlyWithDevice = Get<CheckBox>("OnlyDevice").IsChecked == true; UpdateActive(); Changed(); });
            OnSwitch("AutoStart", () =>
            {
                var box = Get<CheckBox>("AutoStart");
                try { SetAutoStart(box.IsChecked == true); }
                catch (Exception x) { loading = true; box.IsChecked = !box.IsChecked; loading = false; MessageBox.Show(window, "Couldn't change the startup setting. " + x.Message, "Redragon K552 Control"); }
            });

            Get<ComboBox>("Profiles").SelectionChanged += (s, e) =>
            {
                var i = Get<ComboBox>("Profiles").SelectedItem as ComboBoxItem;
                if (loading || i == null) return;
                StopCaptures();
                profile = (Profile)i.Tag;
                Get<Button>("RemoveProfile").IsEnabled = IsAppProfile;
                Select(selected);
            };
            Get<Button>("AddProfile").Click += (s, e) => AddProfile();
            Get<Button>("RemoveProfile").Click += (s, e) =>
            {
                if (profile.Bindings.Count > 0 && MessageBox.Show(window, "Remove " + profile.Name + " and its " + profile.Bindings.Count + (profile.Bindings.Count == 1 ? " key setting?" : " key settings?"),
                    "Redragon K552 Control", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
                config.Profiles.Remove(profile);
                profile = Everywhere;
                FillProfiles();
                Select(selected);
                Changed();
            };

            Get<Button>("ExitApp").Click += (s, e) => Exit();
            window.Closing += (s, e) =>
            {
                StopCaptures();
                if (exiting) return;
                e.Cancel = true;
                window.Hide();
                if (config.TrayTipShown) return;
                config.TrayTipShown = true;
                Changed();
                Balloon("Still running here, so your keys stay remapped. Right-click the icon to exit.");
            };
        }

        void FillProfiles()
        {
            loading = true;
            var c = Get<ComboBox>("Profiles");
            c.Items.Clear();
            foreach (var p in config.Profiles)
            {
                var i = new ComboBoxItem { Content = p.Name, Tag = p };
                c.Items.Add(i);
                if (p == profile) c.SelectedItem = i;
            }
            Get<Button>("RemoveProfile").IsEnabled = IsAppProfile;
            loading = false;
        }

        void AddProfile()
        {
            var list = new ListBox { Height = 260 };
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in Process.GetProcesses())
            {
                using (p)
                {
                    try
                    {
                        if (p.MainWindowHandle == IntPtr.Zero || p.MainWindowTitle == "" || p.Id == Process.GetCurrentProcess().Id) continue;
                        var exe = Foreground.ExeOf((uint)p.Id);
                        if (exe == "" || !seen.Add(exe) || config.Profiles.Exists(x => string.Equals(x.Exe, exe, StringComparison.OrdinalIgnoreCase))) continue;
                        list.Items.Add(new ListBoxItem { Content = FriendlyName(p, exe) + "   (" + exe + ")", Tag = new Profile { Name = FriendlyName(p, exe), Exe = exe } });
                    }
                    catch (InvalidOperationException) { } // it closed meanwhile
                }
            }
            var add = new Button { Content = "Add", IsDefault = true, IsEnabled = false, MinWidth = 90, Background = Accent, BorderBrush = Accent, Foreground = White };
            var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 90, Margin = new Thickness(8, 0, 0, 0) };
            var browse = new Button { Content = "Choose a file", HorizontalAlignment = HorizontalAlignment.Left };
            var buttons = new DockPanel { Margin = new Thickness(0, 14, 0, 0), LastChildFill = false };
            DockPanel.SetDock(cancel, Dock.Right); DockPanel.SetDock(add, Dock.Right);
            buttons.Children.Add(browse); buttons.Children.Add(cancel); buttons.Children.Add(add);
            var body = new StackPanel { Margin = new Thickness(20) };
            body.Children.Add(new TextBlock { Text = "Keys you set for an app only apply while its window is in front. Pick one that's open now, or choose its file.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) });
            body.Children.Add(list); body.Children.Add(buttons);
            var d = new Window { Title = "Add an app", Owner = window, Width = 480, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Background = window.Background, Foreground = Ink, FontFamily = window.FontFamily, FontSize = 14, ShowInTaskbar = false, Content = body };
            d.Resources = window.Resources;
            DarkTitleBar(d);

            Profile chosen = null;
            list.SelectionChanged += (s, e) => add.IsEnabled = list.SelectedItem != null;
            add.Click += (s, e) => { chosen = (Profile)((ListBoxItem)list.SelectedItem).Tag; d.DialogResult = true; };
            list.MouseDoubleClick += (s, e) => { if (list.SelectedItem != null) { chosen = (Profile)((ListBoxItem)list.SelectedItem).Tag; d.DialogResult = true; } };
            browse.Click += (s, e) =>
            {
                var f = new OpenFileDialog { Title = "Choose the app", Filter = "Apps|*.exe" };
                if (f.ShowDialog(d) != true) return;
                chosen = new Profile { Name = Path.GetFileNameWithoutExtension(f.FileName), Exe = Path.GetFileName(f.FileName) };
                d.DialogResult = true;
            };
            if (d.ShowDialog() != true || chosen == null) return;

            var existing = config.Profiles.Find(p => string.Equals(p.Exe, chosen.Exe, StringComparison.OrdinalIgnoreCase));
            if (existing == null) config.Profiles.Add(chosen);
            profile = existing ?? chosen;
            FillProfiles();
            Select(selected);
            Changed();
        }

        static string FriendlyName(Process p, string exe)
        {
            if (exe.Equals("ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase)) return "Store apps (Calculator, etc.)"; // Windows runs them all inside this one
            try { var n = p.MainModule.FileVersionInfo.FileDescription; if (!string.IsNullOrWhiteSpace(n)) return n.Trim(); }
            catch (Exception) { } // some system apps don't allow this
            return Path.GetFileNameWithoutExtension(exe);
        }
    }
}
