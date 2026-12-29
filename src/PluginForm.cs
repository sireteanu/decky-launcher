using System;
using System.Collections.Generic;
using System.Drawing;
using System.Text;
using System.Windows.Forms;

namespace DeckyLauncher
{
    class PluginForm : Form
    {
        readonly PluginManager plugins;
        readonly TextBox repo;
        readonly Button add, all;
        readonly Label status;
        readonly Panel list;
        readonly LinkLabel check;
        readonly Timer timer = new Timer();
        string drawn;
        bool asking;

        public PluginForm(PluginManager p, Icon icon)
        {
            plugins = p;
            SuspendLayout();
            AutoScaleMode = AutoScaleMode.None;
            Text = "Decky plugins"; Icon = icon; Font = Ui.Font(9.75f, false);
            BackColor = Ui.Back; ForeColor = Ui.Ink; ClientSize = new Size(Ui.S(560), Ui.S(560));
            FormBorderStyle = FormBorderStyle.FixedSingle; MaximizeBox = false; StartPosition = FormStartPosition.CenterScreen;

            Ui.Text(this, 16, 14, 528, 22, 9.75f, false, Ui.Ink).Text = "Add a plugin from GitHub (owner/name or web address)";
            repo = new TextBox(); Ui.Put(repo, 16, 44, 412, 30); repo.BackColor = Ui.Field; repo.ForeColor = Ui.Ink;
            repo.BorderStyle = BorderStyle.FixedSingle; repo.Font = Ui.Font(11f, false); Controls.Add(repo);
            add = Ui.Button(this, 440, 40, 104, 36, Ui.Accent, Color.White); add.Text = "Add";
            add.Click += delegate { plugins.Add(repo.Text); Render(); };
            repo.KeyDown += delegate(object o, KeyEventArgs e) { if (e.KeyCode == Keys.Enter && add.Enabled) { e.SuppressKeyPress = true; add.PerformClick(); } };
            status = Ui.Text(this, 16, 84, 528, 40, 9.25f, false, Ui.Muted);
            list = new Panel(); Ui.Put(list, 16, 128, 528, 372); list.AutoScroll = true; list.BackColor = Ui.Back; Controls.Add(list);
            all = Ui.Button(this, 16, 512, 150, 36, Ui.Accent, Color.White); all.Text = "Update all"; all.Visible = false;
            all.Click += delegate { plugins.Update(WithUpdates()); };
            LinkLabel folder = Ui.Link(this, "Plugins folder", 300, 520, 100); Ui.RightAlign(folder, 404);
            folder.LinkClicked += delegate { System.IO.Directory.CreateDirectory(Paths.Plugins); Win.Open(Paths.Plugins); };
            check = Ui.Link(this, "Check for updates", 420, 520, 120); Ui.RightAlign(check, 540);
            check.LinkClicked += delegate { plugins.Check(true); };
            ResumeLayout(false);

            timer.Interval = 300; timer.Tick += delegate { Render(); };
        }

        List<PluginInfo> WithUpdates() { return plugins.Current.Installed.FindAll(delegate(PluginInfo i) { return i.Update != null; }); }

        protected override void OnShown(EventArgs e) { base.OnShown(e); plugins.WindowOpen = true; plugins.Scan(); Render(); timer.Start(); }
        protected override void OnFormClosed(FormClosedEventArgs e) { timer.Stop(); plugins.WindowOpen = false; base.OnFormClosed(e); }

        void Render()
        {
            PluginSnapshot s = plugins.Current;
            bool idle = s.Busy == null && s.Offer == null;
            add.Enabled = all.Enabled = check.Enabled = idle;
            int ups = WithUpdates().Count;
            all.Visible = ups > 1;
            string t = s.Busy ?? s.Error ?? s.Message ?? "Plugins added here are checked for updates every 6 hours. Many plugins only work on Linux.";
            if (status.Text != t) status.Text = t;
            status.ForeColor = s.Busy == null && s.Error != null ? Ui.Bad : Ui.Muted;

            StringBuilder key = new StringBuilder(idle ? "i" : "b");
            foreach (PluginInfo i in s.Installed)
                key.Append('|').Append(i.Folder).Append(i.Name).Append(i.Version).Append(i.Repo).Append(i.Disabled).Append(i.Update == null ? "" : i.Update.Marker);
            if (key.ToString() != drawn) { drawn = key.ToString(); Fill(s, idle); }

            if (s.Offer != null && !asking) Offer(s.Offer);
        }

        void Fill(PluginSnapshot s, bool idle)
        {
            Point scroll = list.AutoScrollPosition;
            list.SuspendLayout();
            list.AutoScrollPosition = new Point(0, 0);
            while (list.Controls.Count > 0) list.Controls[0].Dispose();
            if (s.Installed.Count == 0) Ui.Text(list, 4, 12, 480, 24, 10f, false, Ui.Muted).Text = "No plugins are installed yet.";
            for (int n = 0; n < s.Installed.Count; n++)
            {
                PluginInfo i = s.Installed[n];
                Panel row = new Panel(); Ui.Put(row, 0, n * 72, 506, 64); row.BackColor = Ui.Card; list.Controls.Add(row);
                bool up = i.Update != null;
                int textWidth = up ? 278 : 380;
                Label name = Ui.Text(row, 14, 10, textWidth, 24, 10.5f, true, Ui.Ink);
                name.AutoEllipsis = true;
                name.Text = i.Name + (string.IsNullOrEmpty(i.Version) ? "" : "  " + i.Version) + (i.Disabled ? "  (off)" : "");
                Label info = Ui.Text(row, 14, 35, textWidth, 22, 9f, false, up ? Ui.Good : Ui.Muted);
                info.AutoEllipsis = true;
                info.Text = up ? i.Update.Version + " is available from " + i.Repo : i.Repo ?? "Not linked to GitHub" + (i.Author == null ? "" : ", by " + i.Author);
                if (up)
                {
                    Button u = Ui.Button(row, 300, 14, 94, 36, Ui.Accent, Color.White); u.Text = "Update"; u.Enabled = idle;
                    u.Click += delegate { List<PluginInfo> one = new List<PluginInfo>(); one.Add(i); plugins.Update(one); };
                }
                Button r = Ui.Button(row, 402, 14, 92, 36, Ui.Field, Ui.Ink); r.Text = "Remove"; r.Enabled = idle;
                r.Click += delegate
                {
                    if (Ask("Remove " + i.Name + "?\n\nIts settings are kept. Steam's interface reloads if Decky is running.")) plugins.Remove(i);
                };
            }
            list.AutoScrollPosition = new Point(0, -scroll.Y);
            list.ResumeLayout();
        }

        void Offer(PluginPackage p)
        {
            asking = true;
            string q = "Install " + p.Name + (p.Version == null ? "" : " " + p.Version) + (p.Author == null ? "" : " by " + p.Author) + "?\n\nFrom github.com/" + p.Source.Repo + ".\n\n";
            if (p.Replaces != null) q += "This replaces the version you have" + (p.Replaces.Version == null ? "" : " (" + p.Replaces.Version + ")") + ". Its settings are kept.\n\n";
            q += "Plugins can run any code on your PC, so only install ones you trust. Steam's interface reloads if Decky is running.";
            if (Ask(q)) { repo.Text = ""; plugins.Accept(p); } else plugins.Decline(p);
            asking = false;
        }

        bool Ask(string q) { return MessageBox.Show(this, q, Text, MessageBoxButtons.OKCancel, MessageBoxIcon.Question) == DialogResult.OK; }
    }
}
