using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Threading;
using System.Windows.Forms;

namespace DeckyLauncher
{
    // The look shared by all windows.
    static class Ui
    {
        public static readonly Color Back = Color.FromArgb(22, 26, 33), Card = Color.FromArgb(32, 38, 48), Field = Color.FromArgb(46, 54, 67),
            Ink = Color.FromArgb(236, 240, 245), Muted = Color.FromArgb(160, 171, 186), Accent = Color.FromArgb(64, 132, 246),
            Good = Color.FromArgb(74, 201, 126), Warn = Color.FromArgb(240, 180, 70), Bad = Color.FromArgb(240, 100, 95), Idle = Color.FromArgb(110, 120, 135);

        // Windows Forms' own scaling left some controls the wrong size on high-DPI screens,
        // so every size and font goes through this factor instead. 1 = 100%, 1.5 = 150%.
        public static float K = SystemScale();
        static float SystemScale()
        {
            try { using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) return Math.Max(1f, g.DpiX / 96f); }
            catch { return 1f; }
        }
        public static int S(int v) { return (int)Math.Round(v * K); }
        public static void Put(Control c, int x, int y, int w, int h) { c.SetBounds(S(x), S(y), S(x + w) - S(x), S(y + h) - S(y)); }
        public static Font Font(float points, bool bold)
        {
            return new Font(bold ? "Segoe UI Semibold" : "Segoe UI", points * 96f / 72f * K, GraphicsUnit.Pixel);
        }

        public static Label Text(Control parent, int x, int y, int w, int h, float size, bool bold, Color c)
        {
            Label l = new Label(); Put(l, x, y, w, h); l.ForeColor = c; l.UseMnemonic = false;
            l.Font = Font(size, bold);
            parent.Controls.Add(l); return l;
        }
        public static Button Button(Control parent, int x, int y, int w, int h, Color back, Color fore)
        {
            Button b = new Button(); Put(b, x, y, w, h); b.BackColor = back; b.ForeColor = fore;
            b.FlatStyle = FlatStyle.Flat; b.FlatAppearance.BorderSize = 0; b.UseVisualStyleBackColor = false;
            b.Font = Font(10f, true);
            parent.Controls.Add(b); return b;
        }
        public static ComboBox Combo(Control parent, int x, int y, params string[] items)
        {
            ComboBox c = new DarkCombo(); c.Font = Font(9.75f, false); Put(c, x, y, 216, 28); c.DropDownStyle = ComboBoxStyle.DropDownList;
            c.FlatStyle = FlatStyle.Flat; c.BackColor = Field; c.ForeColor = Ink; c.Items.AddRange(items);
            parent.Controls.Add(c); return c;
        }
        public static LinkLabel Link(Control parent, string text, int x, int y, int w)
        {
            LinkLabel l = new LinkLabel(); l.Text = text; Put(l, x, y, w, 24); l.LinkColor = Color.FromArgb(130, 178, 255);
            l.ActiveLinkColor = Color.White; l.LinkBehavior = LinkBehavior.HoverUnderline; l.Font = Font(9f, false);
            parent.Controls.Add(l); return l;
        }
        public static void RightAlign(LinkLabel l, int right) { l.AutoSize = true; l.Left = S(right) - l.PreferredWidth; }
    }

    // The standard dropdown draws white edges and a white arrow button on a dark window.
    class DarkCombo : ComboBox
    {
        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            if (m.Msg != 0x000F || DropDownStyle != ComboBoxStyle.DropDownList) return; // WM_PAINT
            using (Graphics g = Graphics.FromHwnd(Handle))
            {
                using (Brush b = new SolidBrush(Ui.Field)) g.FillRectangle(b, 0, 0, Width, Height);
                if (Focused) using (Pen p = new Pen(Ui.Accent)) g.DrawRectangle(p, 0, 0, Width - 1, Height - 1);
                int arrow = Ui.S(28);
                TextRenderer.DrawText(g, Text, Font, new Rectangle(Ui.S(6), 0, Width - arrow - Ui.S(6), Height), ForeColor,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                float cx = Width - arrow / 2f, cy = Height / 2f, u = Ui.K;
                using (Pen p = new Pen(Ui.Ink, 1.6f * u))
                    g.DrawLines(p, new PointF[] { new PointF(cx - 4 * u, cy - 2 * u), new PointF(cx, cy + 2 * u), new PointF(cx + 4 * u, cy - 2 * u) });
            }
        }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
    }

    class MainForm : Form
    {
        readonly Engine engine;
        readonly PluginManager plugins;
        readonly SelfUpdater self;
        readonly Button selfButton;
        readonly Label pluginTitle, pluginDetail;
        readonly Dot pluginDot;
        PluginForm pluginForm;
        readonly Settings settings;
        readonly NotifyIcon tray = new NotifyIcon();
        readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
        readonly Label deckyTitle, deckyDetail, steamTitle, steamDetail, updateText, note;
        readonly Dot deckyDot, steamDot;
        readonly Button main, stop, steamButton;
        readonly ComboBox startup, channel;
        readonly CheckBox auto;
        readonly LinkLabel check;
        readonly Bar bar;
        readonly ToolStripMenuItem trayStatus;
        Action mainAction;
        UpdatePrompt prompt;
        readonly System.Collections.Generic.Dictionary<string, Icon> trayIcons = new System.Collections.Generic.Dictionary<string, Icon>();
        bool filling, reallyQuit, working, hiddenStart;

        public MainForm(Engine e, PluginManager p, SelfUpdater u, bool startHidden)
        {
            engine = e; plugins = p; self = u; settings = e.Settings; hiddenStart = startHidden;
            SuspendLayout();
            AutoScaleMode = AutoScaleMode.None;
            Text = "Decky Launcher";
            Font = Ui.Font(9.75f, false);
            BackColor = Ui.Back; ForeColor = Ui.Ink;
            ClientSize = new Size(Ui.S(440), Ui.S(608));
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            Icon = LoadIcon("app", Size.Empty);

            Panel card = Card(16, 16, 408, 174);
            deckyDot = new Dot(); Ui.Put(deckyDot, 16, 22, 12, 12); card.Controls.Add(deckyDot);
            deckyTitle = Ui.Text(card, 38, 14, 354, 28, 13f, true, Ui.Ink);
            deckyDetail = Ui.Text(card, 38, 44, 354, 42, 9.75f, false, Ui.Muted);
            bar = new Bar(); Ui.Put(bar, 16, 96, 376, 4); bar.BackColor = Ui.Field; bar.ForeColor = Ui.Accent; bar.Visible = false; card.Controls.Add(bar);
            main = Ui.Button(card, 16, 114, 268, 44, Ui.Accent, Color.White);
            main.Click += delegate { if (mainAction != null) mainAction(); };
            stop = Ui.Button(card, 292, 114, 100, 44, Ui.Field, Ui.Ink); stop.Text = "Stop";
            stop.Click += delegate { engine.Stop(); };

            Panel st = Card(16, 202, 408, 76);
            steamDot = new Dot(); Ui.Put(steamDot, 16, 20, 12, 12); st.Controls.Add(steamDot);
            steamTitle = Ui.Text(st, 38, 12, 230, 24, 10.5f, true, Ui.Ink);
            steamDetail = Ui.Text(st, 38, 36, 230, 36, 9f, false, Ui.Muted);
            steamButton = Ui.Button(st, 276, 18, 116, 40, Ui.Field, Ui.Ink);
            steamButton.Click += delegate { SteamFix(); };

            Panel pl = Card(16, 290, 408, 76);
            pluginDot = new Dot(); Ui.Put(pluginDot, 16, 20, 12, 12); pl.Controls.Add(pluginDot);
            pluginTitle = Ui.Text(pl, 38, 12, 230, 24, 10.5f, true, Ui.Ink);
            pluginDetail = Ui.Text(pl, 38, 36, 230, 36, 9f, false, Ui.Muted);
            Button manage = Ui.Button(pl, 276, 18, 116, 40, Ui.Field, Ui.Ink); manage.Text = "Manage";
            manage.Click += delegate { ShowPlugins(); };

            Panel opt = Card(16, 378, 408, 160);
            Ui.Text(opt, 16, 18, 150, 24, 9.75f, false, Ui.Ink).Text = "Start with Windows";
            startup = Ui.Combo(opt, 176, 14, "Off", "Scheduled task", "Startup entry (no admin)");
            Ui.Text(opt, 16, 56, 150, 24, 9.75f, false, Ui.Ink).Text = "Decky versions";
            channel = Ui.Combo(opt, 176, 52, "Stable", "Pre-release");
            auto = new CheckBox();
            auto.Text = "Ask me when there's a new version"; Ui.Put(auto, 18, 88, 376, 28); auto.ForeColor = Ui.Ink;
            opt.Controls.Add(auto);
            updateText = Ui.Text(opt, 16, 120, 290, 36, 9f, false, Ui.Muted);
            check = Ui.Link(opt, "Check now", 306, 122, 86); Ui.RightAlign(check, 392);
            check.LinkClicked += delegate { CheckAll(); };

            Ui.Link(this, "Decky log", 18, 552, 76).LinkClicked += delegate { OpenLog(); };
            LinkLabel un = Ui.Link(this, "Uninstall Decky", 304, 552, 120); Ui.RightAlign(un, 424);
            un.LinkClicked += delegate { Uninstall(); };
            selfButton = Ui.Button(this, 145, 546, 150, 32, Ui.Field, Ui.Ink); selfButton.Text = "Update launcher";
            selfButton.Font = Ui.Font(9f, false);
            selfButton.Click += delegate { UpdateSelf(); };
            note = Ui.Text(this, 18, 584, 406, 22, 8.5f, false, Ui.Muted);
            ResumeLayout(false);

            filling = true;
            channel.SelectedIndex = settings.PreRelease ? 1 : 0;
            auto.Checked = settings.AskUpdates;
            startup.SelectedIndex = 0;
            filling = false;
            channel.SelectedIndexChanged += delegate
            {
                if (filling) return;
                settings.PreRelease = channel.SelectedIndex == 1; settings.Save(); engine.ChannelChanged();
            };
            auto.CheckedChanged += delegate { settings.AskUpdates = auto.Checked; settings.Save(); };
            startup.SelectedIndexChanged += delegate { if (!filling) SetStartup((StartMode)startup.SelectedIndex); };

            ContextMenuStrip menu = new ContextMenuStrip();
            trayStatus = new ToolStripMenuItem("Decky"); trayStatus.Enabled = false;
            menu.Items.Add(trayStatus);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Open", null, delegate { ShowWindow(); });
            menu.Items.Add("Plugins", null, delegate { ShowPlugins(); });
            menu.Items.Add("Restart Decky", null, delegate { engine.Restart(); });
            menu.Items.Add("Check for updates", null, delegate { ShowWindow(); CheckAll(); });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Quit and stop Decky", null, delegate { Quit(); });
            foreach (string n in new string[] { "app", "tray-green", "tray-amber", "tray-red" }) trayIcons[n] = LoadIcon(n, SystemInformation.SmallIconSize);
            tray.Icon = trayIcons["app"]; // drawn for this size, not shrunk
            tray.Text = "Decky Launcher"; tray.ContextMenuStrip = menu; tray.Visible = true;
            tray.MouseClick += delegate(object o, MouseEventArgs a) { if (a.Button == MouseButtons.Left) ShowWindow(); };
            tray.BalloonTipClicked += delegate { ShowWindow(); };

            engine.Notify += delegate(string t, string m) { OnUi(delegate { tray.ShowBalloonTip(6000, t, m, ToolTipIcon.None); }); };
            timer.Interval = 400; timer.Tick += delegate { Render(); }; timer.Start();
            IntPtr force = Handle; // needed for OnUi() while the window is still hidden
            Render();
            Background(delegate { StartMode m = Startup.Current(); OnUi(delegate { ShowStartup(m); }); });
        }

        static Icon LoadIcon(string name, Size size)
        {
            try
            {
                using (System.IO.Stream s = typeof(MainForm).Assembly.GetManifestResourceStream(name + ".ico"))
                    return size.IsEmpty ? new Icon(s) : new Icon(s, size);
            }
            catch (Exception e) { Log.Write("Icon: " + e.Message); return SystemIcons.Application; }
        }

        // ---- drawing helpers ----
        Panel Card(int x, int y, int w, int h)
        {
            Panel p = new Panel(); Ui.Put(p, x, y, w, h); p.BackColor = Ui.Card; Controls.Add(p); return p;
        }
        class Dot : Control
        {
            public Dot() { SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true); }
            protected override void OnForeColorChanged(EventArgs e) { Invalidate(); }
            protected override void OnPaint(PaintEventArgs e)
            {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                using (Brush b = new SolidBrush(ForeColor)) e.Graphics.FillEllipse(b, 0, 0, Width - 1, Height - 1);
            }
        }
        class Bar : Control
        {
            int v = -1;
            public Bar() { SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true); }
            public int Value { set { if (v != value) { v = value; Visible = v >= 0; Invalidate(); } } }
            protected override void OnPaint(PaintEventArgs e)
            {
                using (Brush b = new SolidBrush(ForeColor)) e.Graphics.FillRectangle(b, 0, 0, Width * Math.Max(v, 0) / 100, Height);
            }
        }

        // ---- state to screen ----
        void Render()
        {
            Snapshot s = engine.Current;
            string v = s.Installed == null ? "" : s.Installed == "unknown" ? " (version unknown)" : " " + s.Installed;
            string title = "", detail = s.Detail; Color dot = Ui.Idle;
            string act = null; mainAction = null;
            switch (s.State)
            {
                case DeckyState.NotInstalled:
                    title = "Decky isn't installed";
                    if (detail == null) detail = "Installs Decky, connects it to Steam and starts it when you sign in. Windows asks for admin approval.";
                    act = s.Latest == null ? "Install Decky" : "Install Decky " + s.Latest; mainAction = Install; break;
                case DeckyState.Stopped: title = "Decky is stopped"; act = "Start Decky"; mainAction = engine.Start; break;
                case DeckyState.Starting: title = "Starting Decky" + v; dot = Ui.Warn; act = "Restart Decky"; mainAction = engine.Restart; break;
                case DeckyState.Running: title = "Decky" + v + " is running"; dot = Ui.Good; act = "Restart Decky"; mainAction = engine.Restart; break;
                case DeckyState.Blocked:
                    title = "Decky can't start yet"; dot = Ui.Warn;
                    act = s.OtherDecky ? "Stop it and use this one" : "Try again";
                    mainAction = s.OtherDecky ? (Action)engine.TakeOver : engine.Start; break;
                case DeckyState.Failed: title = "Decky isn't running"; dot = Ui.Bad; act = "Try again"; mainAction = engine.Start; break;
            }
            if (s.State != DeckyState.NotInstalled && s.State != DeckyState.Blocked && s.UpdateAvailable)
            {
                bool have = s.Staged == s.Latest;
                act = (have ? "Install " : "Download ") + s.Latest + (have ? " now" : "");
                mainAction = have ? (Action)engine.Restart : engine.Download;
                if (detail == null) detail = have ? "It installs when Steam closes. Installing now reloads Steam's interface." : "A new version is available.";
            }
            if (s.Busy != null) detail = s.Busy + (s.Progress >= 0 ? ", " + s.Progress + "%" : "");
            else if (s.UpdateError != null && s.State == DeckyState.NotInstalled) detail = s.UpdateError;
            SetText(deckyTitle, title); SetText(deckyDetail, detail ?? ""); deckyDot.ForeColor = dot;
            SetText(main, act); main.Enabled = s.Busy == null && !working;
            stop.Visible = s.State == DeckyState.Running || s.State == DeckyState.Starting;
            main.Width = stop.Visible ? stop.Left - main.Left - main.Left / 2 : stop.Right - main.Left;
            bar.Value = s.Progress;

            string stTitle = "", stDetail = "", stBtn = null; Color sd = Ui.Idle;
            switch (s.Steam)
            {
                case SteamState.NotFound: stTitle = "Steam wasn't found"; stDetail = "Install Steam and start it once."; sd = Ui.Bad; break;
                case SteamState.FlagMissing: stTitle = "Steam isn't set up for Decky"; stDetail = "Decky needs Steam's debugging switch."; stBtn = "Set up"; sd = Ui.Warn; break;
                case SteamState.NotRunning: stTitle = "Steam is closed"; stDetail = "Decky connects when it opens."; break;
                case SteamState.NeedsRestart: stTitle = "Steam needs a restart"; stDetail = "Then Decky can connect to it."; stBtn = "Restart Steam"; sd = Ui.Warn; break;
                case SteamState.PortTaken: stTitle = "Port 8080 is taken"; stDetail = "Close the other app using it, then restart Steam."; sd = Ui.Bad; break;
                case SteamState.Ready: stTitle = "Steam is ready"; stDetail = "Decky is in Big Picture's quick access menu."; stBtn = "Big Picture"; sd = Ui.Good; break;
            }
            SetText(steamTitle, stTitle); SetText(steamDetail, stDetail); steamDot.ForeColor = sd;
            steamButton.Visible = stBtn != null; if (stBtn != null) SetText(steamButton, stBtn); steamButton.Enabled = !working;

            string u = s.UpdateError != null ? s.UpdateError + "\nTrying again at " + s.Retry.ToString("t") + "."
                : s.LastCheck == DateTime.MinValue ? "Not checked yet."
                : (s.Installed == null ? "Latest is " + s.Latest + "." : s.UpdateAvailable ? s.Latest + " is available." : "Up to date.")
                    + " Checked " + s.LastCheck.ToString("t") + ".";
            SetText(updateText, u); check.Enabled = s.Busy == null;
            SetText(note, self.Status ?? SelfUpdater.Version + ". Closing this window keeps Decky running from the tray.");
            selfButton.Enabled = !self.Busy && !working;
            trayStatus.Text = title;

            PluginSnapshot ps = plugins.Current;
            int ups = ps.Installed.FindAll(delegate(PluginInfo i) { return i.Update != null; }).Count;
            SetText(pluginTitle, ps.Installed.Count == 1 ? "1 plugin" : ps.Installed.Count + " plugins");
            SetText(pluginDetail, ups == 1 ? "1 update available" : ups > 1 ? ups + " updates available" : "View, add or remove plugins.");
            pluginDot.ForeColor = ups > 0 ? Ui.Accent : ps.Installed.Count > 0 ? Ui.Good : Ui.Idle;
            RenderPrompt(s, ps);
            bool waiting = s.UpdateAvailable && s.Latest != settings.SkipVersion
                || ps.Installed.Exists(delegate(PluginInfo i) { return i.Update != null && !i.Skipped; });
            Icon now = trayIcons[TrayIcon(s.State, waiting)];
            if (tray.Icon != now) tray.Icon = now;
            string tip = "Decky Launcher: " + title + (waiting ? ", update waiting" : ""); tray.Text = tip.Length > 63 ? tip.Substring(0, 63) : tip;
        }
        // Green: running. Amber: running, with an update waiting. Red: not running. No dot: starting, or not installed.
        public static string TrayIcon(DeckyState state, bool updateWaiting)
        {
            switch (state)
            {
                case DeckyState.Running: return updateWaiting ? "tray-amber" : "tray-green";
                case DeckyState.Stopped:
                case DeckyState.Blocked:
                case DeckyState.Failed: return "tray-red";
                default: return "app";
            }
        }

        void ShowPlugins()
        {
            if (pluginForm == null || pluginForm.IsDisposed) pluginForm = new PluginForm(plugins, Icon);
            pluginForm.Show();
            pluginForm.WindowState = FormWindowState.Normal;
            pluginForm.Activate();
        }

        void RenderPrompt(Snapshot s, PluginSnapshot ps)
        {
            // One at a time: Decky first, then plugins.
            string key = s.Ask != null ? "decky " + s.Ask : null;
            if (key == null && ps.Ask != null)
                foreach (PluginInfo i in ps.Ask) key += i.Folder + " " + i.Update.Marker + "\n";
            if (prompt != null && key != prompt.Key) { prompt.Dispose(); prompt = null; }
            if (key == null || prompt != null || Win.FullScreenBusy()) return; // never on top of a game

            if (s.Ask != null)
            {
                string v = s.Ask;
                prompt = new UpdatePrompt(key, "Decky " + v + " is available",
                    (s.Installed == "unknown" ? "" : "You have " + s.Installed + ". ") + "Download it now? It installs when Steam is closed.",
                    "Download", "Skip this version", Icon, engine.Download, engine.Later, delegate { engine.Skip(v); },
                    "What's new", delegate { Win.Open("https://github.com/SteamDeckHomebrew/decky-loader/releases/tag/" + v); });
            }
            else
            {
                System.Collections.Generic.List<PluginInfo> which = ps.Ask;
                PluginInfo p = which[0];
                string names = string.Join(", ", which.ConvertAll<string>(delegate(PluginInfo i) { return i.Name; }).ToArray());
                bool one = which.Count == 1;
                prompt = new UpdatePrompt(key, one ? p.Name + " " + p.Update.Version + " is available" : which.Count + " plugin updates are available",
                    one ? (p.Version == null ? "" : "You have " + p.Version + ". ") + "Update now? Steam's interface will reload."
                        : names + ". Steam's interface will reload.",
                    one ? "Update" : "Update all", one ? "Skip this version" : "Skip these", Icon,
                    delegate { plugins.Update(which); }, plugins.Later, delegate { plugins.Skip(which); },
                    one ? "What's new" : "See plugins",
                    delegate { if (one) Win.Open("https://github.com/" + p.Repo + (p.Update.Kind == "commit" ? "/commits" : "/releases")); else ShowPlugins(); });
            }
            prompt.Show();
        }

        class UpdatePrompt : Form
        {
            public readonly string Key;
            protected override bool ShowWithoutActivation { get { return true; } } // don't take the keyboard

            public UpdatePrompt(string key, string title, string body, string yes, string skipText, Icon icon,
                Action accept, Action later, Action skip, string linkText, Action link)
            {
                Key = key;
                SuspendLayout();
                AutoScaleMode = AutoScaleMode.None;
                Text = "Decky Launcher"; Icon = icon; Font = Ui.Font(9.75f, false);
                BackColor = Ui.Card; ForeColor = Ui.Ink; ClientSize = new Size(Ui.S(400), Ui.S(176));
                FormBorderStyle = FormBorderStyle.FixedSingle; MaximizeBox = false; MinimizeBox = false;
                TopMost = true; StartPosition = FormStartPosition.Manual;
                Label t = Ui.Text(this, 18, 14, 364, 28, 13f, true, Ui.Ink); t.AutoEllipsis = true; t.Text = title;
                Label m = Ui.Text(this, 18, 46, 364, 40, 9.75f, false, Ui.Muted); m.AutoEllipsis = true; m.Text = body;
                Ui.Link(this, linkText, 18, 88, 120).LinkClicked += delegate { link(); };
                Button d = Ui.Button(this, 18, 120, 116, 40, Ui.Accent, Color.White); d.Text = yes; d.Click += delegate { accept(); };
                Button l = Ui.Button(this, 142, 120, 84, 40, Ui.Field, Ui.Ink); l.Text = "Later"; l.Click += delegate { later(); };
                Button k = Ui.Button(this, 234, 120, 148, 40, Ui.Field, Ui.Ink); k.Text = skipText; k.Click += delegate { skip(); };
                FormClosing += delegate(object o, FormClosingEventArgs e)
                { if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; later(); } };
                ResumeLayout(false);
            }
            protected override void OnLoad(EventArgs e)
            {
                base.OnLoad(e);
                Rectangle a = Screen.PrimaryScreen.WorkingArea;
                Location = new Point(a.Right - Width - Ui.S(16), a.Bottom - Height - Ui.S(16));
            }
        }

        static void SetText(Control c, string t) { if (c.Text != t) c.Text = t; }

        // ---- actions ----
        void Install()
        {
            Work(delegate
            {
                if (Steam.EnableDebugging()) { settings.CreatedSteamFlag = true; settings.Save(); }
                Steam.PrepareDeckyFolder();
                engine.InstallLatest();
                if (Startup.Current() != StartMode.Off) return;
                StartMode m = Startup.Set(StartMode.Task);
                if (m == StartMode.Off) m = Startup.Set(StartMode.RunKey); // admin prompt declined
                OnUi(delegate { ShowStartup(m); });
            });
        }

        void SetStartup(StartMode mode)
        {
            Work(delegate
            {
                StartMode m = StartMode.Off;
                try { m = Startup.Set(mode); }
                catch { m = Startup.Current(); throw; }
                finally { OnUi(delegate { ShowStartup(m); }); }
                if (m != mode) throw new Exception("Windows didn't allow that change, so nothing was changed.");
            });
        }
        void ShowStartup(StartMode m) { filling = true; startup.SelectedIndex = (int)m; filling = false; }

        void SteamFix()
        {
            SteamState s = engine.Current.Steam;
            if (s == SteamState.Ready) { Win.Open("steam://open/bigpicture"); return; }
            if (s == SteamState.FlagMissing)
            {
                Work(delegate { if (Steam.EnableDebugging()) { settings.CreatedSteamFlag = true; settings.Save(); } });
                return;
            }
            if (!Ask("Restart Steam now? Close any running game first.")) return;
            Work(Steam.Restart);
        }

        void Uninstall()
        {
            if (!Ask("Remove Decky and stop starting it with Windows?\n\nYour plugins and their settings stay in " + Paths.Homebrew + ".")) return;
            engine.Uninstall(delegate
            {
                Work(delegate
                {
                    StartMode m = Startup.Set(StartMode.Off);
                    OnUi(delegate { ShowStartup(m); });
                    if (m != StartMode.Off) throw new Exception("Decky was removed, but its startup entry is still there. Set \"Start with Windows\" to Off to try again.");
                });
            });
        }

#if TEST
        public void TestUpdate()
        {
            Background(delegate { Thread.Sleep(3000); OnUi(UpdateSelf); });
        }
#endif
        void CheckAll() { engine.Check(); plugins.Check(true); }

        void UpdateSelf()
        {
            bool show = Visible;
            Work(delegate { if (self.Update(show)) OnUi(Quit); });
        }

        void OpenLog()
        {
            string f = System.IO.File.Exists(Paths.DeckyLog) ? Paths.DeckyLog : Paths.LauncherLog;
            Win.Open(f);
        }

        bool Ask(string q) { return MessageBox.Show(this, q, Text, MessageBoxButtons.OKCancel, MessageBoxIcon.Question) == DialogResult.OK; }

        void Background(Action a)
        {
            Thread t = new Thread(delegate() { try { a(); } catch (Exception e) { Log.Write(e.ToString()); } });
            t.IsBackground = true; t.Start();
        }
        void Work(Action a)
        {
            working = true;
            Background(delegate
            {
                try { a(); }
                catch (Exception e)
                {
                    Log.Write(e.Message);
                    OnUi(delegate { MessageBox.Show(this, e.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); });
                }
                finally { working = false; }
            });
        }
        void OnUi(Action a) { try { if (IsHandleCreated && !IsDisposed) BeginInvoke(a); } catch (InvalidOperationException) { } }

        // ---- window and tray ----
        protected override void SetVisibleCore(bool value)
        {
            if (hiddenStart && value) { hiddenStart = false; value = false; }
            base.SetVisibleCore(value);
        }
        public void ShowWindow()
        {
            hiddenStart = false;
            Show();
            WindowState = FormWindowState.Normal;
            Activate();
        }
        public void ShowFromOtherThread() { OnUi(ShowWindow); }
        public void QuitFromOtherThread() { OnUi(Quit); }
        void Quit() { reallyQuit = true; Close(); Application.Exit(); }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (e.CloseReason == CloseReason.UserClosing && !reallyQuit)
            {
                e.Cancel = true;
                Hide();
                if (!settings.TrayTipShown)
                {
                    settings.TrayTipShown = true; settings.Save();
                    tray.ShowBalloonTip(5000, "Still running", "Decky Launcher is in the tray. Right-click it to quit.", ToolTipIcon.None);
                }
                return;
            }
            timer.Stop();
            tray.Visible = false;
            base.OnFormClosing(e);
        }
    }
}
