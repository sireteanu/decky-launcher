// Lists installed plugins, installs them from GitHub, and watches those repos for new versions.
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

namespace DeckyLauncher
{
    // What plugins.json remembers about a plugin added from GitHub.
    class PluginLink
    {
        public string Folder, Repo, Kind, Marker, Stamp, Skip;
    }

    // A downloadable version. Kind "release": Marker is the tag. Kind "commit": Marker is the commit id.
    class PluginSource
    {
        public string Repo, Kind, Marker, Stamp, Version;
        public List<Release> Files = new List<Release>();
    }

    class PluginInfo
    {
        public string Folder, Name, Author, Version, Repo;
        public bool Disabled;
        public PluginSource Update;
        public bool Skipped;
    }

    class PluginPackage : IDisposable
    {
        public string Dir;            // unpacked and ready to move into place
        public string Name, Author, Version, Folder;
        public PluginSource Source;
        public PluginInfo Replaces;
        public string Work;
        public void Dispose() { try { if (Directory.Exists(Work)) Directory.Delete(Work, true); } catch { } }
    }

    class PluginSnapshot
    {
        public List<PluginInfo> Installed = new List<PluginInfo>();
        public string Busy, Error, Message;
        public PluginPackage Offer;   // downloaded, waiting for the user's yes
        public List<PluginInfo> Ask;  // updates to tell the user about
    }

    class PluginManager
    {
        public static bool AllowHttp = false; // set by the tests
        readonly Engine engine;
        readonly object gate = new object();
        PluginSnapshot snap = new PluginSnapshot();
        List<PluginLink> links = new List<PluginLink>();
        readonly Dictionary<string, PluginSource> updates = new Dictionary<string, PluginSource>(StringComparer.OrdinalIgnoreCase);
        DateTime nextCheck = DateTime.UtcNow.AddSeconds(40), askAgain, nextScan;
        Timer timer;
        bool busy;
        int failures;
        public volatile bool WindowOpen;

        static string LinksFile { get { return Path.Combine(Paths.Data, "plugins.json"); } }
        // Beside the plugins folder, so finished plugins can be moved in one step.
        static string WorkRoot { get { return Path.Combine(Paths.Homebrew, ".launcher-tmp"); } }

        public PluginManager(Engine e)
        {
            engine = e;
            try
            {
                if (File.Exists(LinksFile))
                    links = new JavaScriptSerializer().Deserialize<List<PluginLink>>(File.ReadAllText(LinksFile)) ?? links;
            }
            catch (Exception x) { Log.Write("plugins.json unreadable: " + x.Message); }
        }

        public void Begin()
        {
            try { if (Directory.Exists(WorkRoot)) Directory.Delete(WorkRoot, true); } catch { }
            timer = new Timer(delegate
            {
                try
                {
                    if (WindowOpen || DateTime.UtcNow >= nextScan) Scan();
                    if (DateTime.UtcNow >= nextCheck) Check(false);
                }
                catch (Exception e) { Log.Write("Plugins: " + e.Message); }
            }, null, 0, 5000);
        }

        public PluginSnapshot Current { get { lock (gate) return snap; } }

        void Set(Action<PluginSnapshot> a)
        {
            lock (gate)
            {
                PluginSnapshot n = new PluginSnapshot();
                n.Installed = snap.Installed; n.Busy = snap.Busy; n.Error = snap.Error; n.Message = snap.Message; n.Offer = snap.Offer; n.Ask = snap.Ask;
                a(n);
                snap = n;
            }
        }

        void SaveLinks()
        {
            Directory.CreateDirectory(Paths.Data);
            string tmp = LinksFile + ".tmp";
            File.WriteAllText(tmp, new JavaScriptSerializer().Serialize(links));
            Files.Replace(tmp, LinksFile);
        }

        PluginLink LinkFor(string folder)
        {
            return links.Find(delegate(PluginLink l) { return string.Equals(l.Folder, folder, StringComparison.OrdinalIgnoreCase); });
        }

        // ---- reading what is installed ----
        static Dictionary<string, object> ReadJson(string file)
        {
            return new JavaScriptSerializer().DeserializeObject(File.ReadAllText(file, Encoding.UTF8)) as Dictionary<string, object>;
        }
        static string Str(Dictionary<string, object> d, string k)
        {
            return d != null && d.ContainsKey(k) && d[k] != null ? d[k].ToString() : null;
        }

        public void Scan()
        {
            nextScan = DateTime.UtcNow.AddSeconds(60);
            List<PluginInfo> list = new List<PluginInfo>();
            HashSet<string> off = new HashSet<string>();
            try
            {
                Dictionary<string, object> s = ReadJson(Path.Combine(Paths.Homebrew, "settings", "loader.json"));
                object[] d = s != null && s.ContainsKey("disabled_plugins") ? s["disabled_plugins"] as object[] : null;
                if (d != null) foreach (object o in d) off.Add(o as string);
            }
            catch { } // Decky hasn't written its settings yet
            if (Directory.Exists(Paths.Plugins))
                foreach (string dir in Directory.GetDirectories(Paths.Plugins))
                {
                    string pj = Path.Combine(dir, "plugin.json");
                    if (!File.Exists(pj)) continue;
                    PluginInfo p = new PluginInfo();
                    p.Folder = Path.GetFileName(dir);
                    try
                    {
                        Dictionary<string, object> j = ReadJson(pj);
                        p.Name = Str(j, "name"); p.Author = Str(j, "author");
                        string pkg = Path.Combine(dir, "package.json");
                        if (File.Exists(pkg)) p.Version = Str(ReadJson(pkg), "version");
                    }
                    catch { }
                    if (string.IsNullOrEmpty(p.Name)) p.Name = p.Folder;
                    p.Disabled = off.Contains(p.Name);
                    lock (gate)
                    {
                        PluginLink l = LinkFor(p.Folder);
                        if (l != null)
                        {
                            p.Repo = l.Repo;
                            if (p.Version == null && l.Kind == "release") p.Version = l.Marker; // some zips carry no version
                            PluginSource u;
                            if (updates.TryGetValue(p.Folder, out u)) { p.Update = u; p.Skipped = l.Skip == u.Marker; }
                        }
                    }
                    list.Add(p);
                }
            list.Sort(delegate(PluginInfo a, PluginInfo b) { return string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase); });
            Set(delegate(PluginSnapshot n) { n.Installed = list; });
        }

        // ---- requests from the window ----
        public static string ParseRepo(string text)
        {
            Match m = Regex.Match((text ?? "").Trim(),
                @"^(?:(?:https?://)?(?:www\.)?github\.com/|git@github\.com:)?([A-Za-z0-9][A-Za-z0-9-]*)/([A-Za-z0-9._-]+?)(?:\.git)?(?:[/?#].*)?$");
            if (!m.Success || m.Groups[2].Value.Trim('.').Length == 0) return null;
            return m.Groups[1].Value + "/" + m.Groups[2].Value;
        }

        public void Add(string text)
        {
            string repo = ParseRepo(text);
            if (repo == null) { Set(delegate(PluginSnapshot n) { n.Error = "Enter a GitHub repo, like owner/name or its web address."; }); return; }
            Work("Looking at " + repo + "\u2026", delegate
            {
                PluginPackage p = Fetch(FindForInstall(repo), null);
                Scan();
                p.Replaces = Current.Installed.Find(delegate(PluginInfo i) { return i.Name == p.Name; });
                Set(delegate(PluginSnapshot n) { n.Offer = p; });
            });
        }

        public void Accept(PluginPackage p)
        {
            Set(delegate(PluginSnapshot n) { n.Offer = null; });
            Work("Installing " + p.Name + "\u2026", delegate
            {
                List<PluginPackage> one = new List<PluginPackage>(); one.Add(p);
                Place(one);
                Set(delegate(PluginSnapshot n) { n.Message = p.Name + " is installed."; });
            });
        }
        public void Decline(PluginPackage p) { Set(delegate(PluginSnapshot n) { n.Offer = null; }); p.Dispose(); }

        public void Update(List<PluginInfo> which)
        {
            Work("Downloading updates\u2026", delegate
            {
                Answered();
                List<PluginPackage> ready = new List<PluginPackage>();
                List<string> failed = new List<string>();
                foreach (PluginInfo i in which)
                {
                    if (i.Update == null) continue;
                    Set(delegate(PluginSnapshot n) { n.Busy = "Downloading " + i.Name + "\u2026"; });
                    try
                    {
                        PluginPackage p = Fetch(i.Update, i.Name);
                        p.Replaces = i;
                        ready.Add(p);
                    }
                    catch (Exception e) { Log.Write("Update of " + i.Name + " failed: " + e.Message); failed.Add(i.Name + ": " + Friendly(e)); }
                }
                if (ready.Count > 0)
                {
                    Set(delegate(PluginSnapshot n) { n.Busy = "Installing updates\u2026"; });
                    Place(ready);
                    Set(delegate(PluginSnapshot n) { n.Message = ready.Count == 1 ? ready[0].Name + " is updated." : ready.Count + " plugins are updated."; });
                }
                if (failed.Count > 0) throw new Exception(string.Join(" ", failed.ToArray()));
            });
        }

        public void Remove(PluginInfo i)
        {
            Work("Removing " + i.Name + "\u2026", delegate
            {
                string work = NewWork();
                engine.WhileStopped(delegate { MoveDir(Path.Combine(Paths.Plugins, i.Folder), Path.Combine(work, "old")); });
                try { Directory.Delete(work, true); } catch { }
                Forget(i.Folder);
                Set(delegate(PluginSnapshot n) { n.Message = i.Name + " is removed."; });
            });
        }

        void Forget(string folder)
        {
            lock (gate)
            {
                links.RemoveAll(delegate(PluginLink l) { return string.Equals(l.Folder, folder, StringComparison.OrdinalIgnoreCase); });
                updates.Remove(folder);
                SaveLinks();
            }
        }

        public void Later() { askAgain = DateTime.UtcNow.AddHours(24); Answered(); }
        public void Skip(List<PluginInfo> which)
        {
            lock (gate)
            {
                foreach (PluginInfo i in which) { PluginLink l = LinkFor(i.Folder); if (l != null && i.Update != null) l.Skip = i.Update.Marker; }
                SaveLinks();
            }
            Answered();
            Scan();
        }
        void Answered() { Set(delegate(PluginSnapshot n) { n.Ask = null; }); }

        // One job at a time; its errors end up on screen.
        void Work(string label, Action a) { Work(label, true, a); }
        bool Work(string label, bool show, Action a)
        {
            // Background checks give way; anything the user clicked waits its turn.
            bool mine = Claim();
            if (!mine && !show) return false;
            Thread t = new Thread(delegate()
            {
                while (!mine) { Thread.Sleep(100); mine = Claim(); }
                Set(delegate(PluginSnapshot n) { n.Busy = label; if (show) { n.Error = null; n.Message = null; } });
                string error = null;
                try { a(); }
                catch (Exception e) { error = Friendly(e); Log.Write("Plugins: " + label + " " + e.Message); }
                try { Scan(); } catch (Exception e) { Log.Write("Plugin scan: " + e.Message); }
                lock (gate) busy = false;
                Set(delegate(PluginSnapshot n) { n.Busy = null; if (error != null && show) n.Error = error; });
            });
            t.IsBackground = true;
            t.Start();
            return true;
        }

        bool Claim() { lock (gate) { if (busy) return false; busy = true; return true; } }

        static string Friendly(Exception e)
        {
            WebException w = e as WebException;
            HttpWebResponse r = w == null ? null : w.Response as HttpWebResponse;
            if (r != null && r.StatusCode == HttpStatusCode.NotFound) return "GitHub can't find that repo. It may be private or misspelled.";
            return GitHub.Explain(e) + (GitHub.Limited(e) ? " Try again in an hour." : "");
        }

        // ---- watching for updates ----
        public void Check(bool asked)
        {
            if (!asked && Current.Offer != null) return;
            nextCheck = DateTime.UtcNow.AddHours(6);
            if (!Work("Checking for plugin updates\u2026", asked, delegate { CheckNow(asked); })) nextCheck = DateTime.UtcNow.AddMinutes(1);
        }

        void CheckNow(bool asked)
        {
            Scan();
            Exception failed = null;
            foreach (PluginInfo i in Current.Installed)
            {
                PluginLink l;
                lock (gate) l = LinkFor(i.Folder);
                if (l == null) continue;
                try
                {
                    PluginSource s = l.Kind == "commit" ? LatestCommit(l.Repo) : LatestRelease(l.Repo);
                    lock (gate)
                    {
                        if (s != null && IsNewer(s, l, i.Version)) updates[i.Folder] = s; else updates.Remove(i.Folder);
                    }
                }
                catch (Exception e)
                {
                    failed = e;
                    Log.Write("Could not check " + l.Repo + ": " + e.Message);
                    if (GitHub.Offline(e) || GitHub.Limited(e)) break; // the rest would fail too
                }
            }
            Scan();
            List<PluginInfo> news = Current.Installed.FindAll(delegate(PluginInfo i) { return i.Update != null && (asked || !i.Skipped); });
            if (news.Count > 0 && !WindowOpen && (asked || (engine.Settings.AskUpdates && DateTime.UtcNow >= askAgain)))
                Set(delegate(PluginSnapshot n) { n.Ask = news; });
            if (asked) Set(delegate(PluginSnapshot n) { n.Message = news.Count == 0 ? "No plugin updates found." : null; });
            if (failed == null) failures = 0;
            else { failures++; nextCheck = GitHub.RetryAt(failed, failures); throw failed; }
        }

        static string Plain(string v) { return (v ?? "").Trim().TrimStart('v', 'V'); }

        public static bool IsNewer(PluginSource s, PluginLink l, string installedVersion)
        {
            if (s.Marker == l.Marker || Plain(s.Version) == Plain(installedVersion)) return false;
            // A withdrawn release must not make an older one look like an update.
            return s.Kind == "commit" || string.CompareOrdinal(s.Stamp ?? "", l.Stamp ?? "") > 0;
        }

        // ---- finding versions on GitHub ----
        static PluginSource LatestRelease(string repo)
        {
            JavaScriptSerializer js = new JavaScriptSerializer();
            js.MaxJsonLength = 32 * 1024 * 1024;
            object[] rels = js.DeserializeObject(GitHub.Text(GitHub.ApiBase + "repos/" + repo + "/releases?per_page=20", "application/vnd.github+json")) as object[];
            PluginSource stable = null, pre = null;
            foreach (object o in rels ?? new object[0])
            {
                Dictionary<string, object> r = o as Dictionary<string, object>;
                if (r == null || Equals(r.ContainsKey("draft") ? r["draft"] : null, true)) continue;
                PluginSource s = new PluginSource();
                s.Repo = repo; s.Kind = "release"; s.Marker = s.Version = Str(r, "tag_name"); s.Stamp = Str(r, "published_at");
                foreach (object ao in (r.ContainsKey("assets") ? r["assets"] as object[] : null) ?? new object[0])
                {
                    Dictionary<string, object> a = ao as Dictionary<string, object>;
                    string name = Str(a, "name"), url = Str(a, "browser_download_url"), digest = Str(a, "digest");
                    if (name == null || url == null || !name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)
                        || !url.StartsWith(GitHub.WebBase, StringComparison.Ordinal)) continue;
                    Release f = new Release();
                    f.Version = name; f.Url = url; f.Size = Convert.ToInt64(a["size"]);
                    f.Sha256 = digest != null && digest.StartsWith("sha256:") ? digest.Substring(7) : null;
                    s.Files.Add(f);
                }
                if (s.Files.Count == 0) continue;
                s.Files.Sort(delegate(Release a, Release b) { return Rank(a.Version).CompareTo(Rank(b.Version)); });
                bool isPre = Equals(r.ContainsKey("prerelease") ? r["prerelease"] : null, true);
                if (isPre) { if (pre == null || string.CompareOrdinal(s.Stamp, pre.Stamp) > 0) pre = s; }
                else if (stable == null || string.CompareOrdinal(s.Stamp, stable.Stamp) > 0) stable = s;
            }
            return stable ?? pre;
        }

        // Prefer a Windows zip when a release offers several.
        static int Rank(string name)
        {
            string n = name.ToLowerInvariant();
            if (Regex.IsMatch(n, "source|src|symbols")) return 3;
            if (n.Contains("linux")) return 2;
            return Regex.IsMatch(n, "(^|[^r])win") ? 0 : 1;
        }

        static PluginSource LatestCommit(string repo)
        {
            string sha = GitHub.Text(GitHub.ApiBase + "repos/" + repo + "/commits/HEAD", "application/vnd.github.sha").Trim();
            if (!Regex.IsMatch(sha, "^[0-9a-f]{40,64}$")) throw new Exception("GitHub sent an unexpected reply.");
            PluginSource s = new PluginSource();
            s.Repo = repo; s.Kind = "commit"; s.Marker = sha;
            string pkg = GitHub.Text(GitHub.RawBase + repo + "/" + sha + "/package.json", null);
            s.Version = Str(new JavaScriptSerializer().DeserializeObject(pkg) as Dictionary<string, object>, "version");
            Release f = new Release();
            f.Version = "source"; f.Url = GitHub.WebBase + repo + "/archive/" + sha + ".zip"; f.Size = -1;
            s.Files.Add(f);
            return s;
        }

        // Releases with a zip first, then repos that keep the built plugin among their files.
        static PluginSource FindForInstall(string repo)
        {
            PluginSource s = LatestRelease(repo);
            if (s != null) return s;
            try
            {
                s = LatestCommit(repo);
                GitHub.Text(GitHub.RawBase + repo + "/" + s.Marker + "/plugin.json", null);
                GitHub.Text(GitHub.RawBase + repo + "/" + s.Marker + "/dist/index.js", null);
                return s;
            }
            catch (WebException e)
            {
                HttpWebResponse r = e.Response as HttpWebResponse;
                if (r == null || r.StatusCode != HttpStatusCode.NotFound) throw;
                throw new Exception("That repo has no ready-built plugin to download. If it's in Decky's store, install it from there.");
            }
        }

        // ---- downloading and unpacking ----
        static string NewWork()
        {
            string d = Path.Combine(WorkRoot, Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(d);
            return d;
        }

        PluginPackage Fetch(PluginSource src, string expectedName)
        {
            string problem = null;
            foreach (Release f in src.Files)
            {
                PluginPackage p = new PluginPackage();
                p.Source = src;
                p.Work = NewWork();
                bool ok = false;
                try
                {
                    string zip = Path.Combine(p.Work, "p.zip");
                    GitHub.Fetch(f, zip, null);
                    problem = Unpack(zip, p, src.Repo.Substring(src.Repo.IndexOf('/') + 1));
                    if (problem == null && expectedName != null && p.Name != expectedName)
                        problem = "The repo now contains a different plugin (" + p.Name + ").";
                    if (problem != null) continue;
                    if (p.Version == null) p.Version = src.Version;
                    RemoteBinaries(p);
                    ok = true;
                    return p;
                }
                finally { if (!ok) p.Dispose(); }
            }
            throw new Exception(problem ?? "Nothing to download.");
        }

        // Returns what is wrong with the zip, or null once it is unpacked into p.Dir.
        public static string Unpack(string zip, PluginPackage p, string fallbackFolder)
        {
            const string NotPlugin = "The download isn't a ready-built Decky plugin.";
            if (!Files.IsZip(zip)) return NotPlugin;
            using (ZipArchive z = ZipFile.OpenRead(zip))
            {
                string root = null;
                long total = 0;
                HashSet<string> names = new HashSet<string>();
                foreach (ZipArchiveEntry e in z.Entries)
                {
                    string n = e.FullName.Replace('\\', '/');
                    names.Add(n);
                    total += e.Length;
                    if (!n.EndsWith("plugin.json") || n.Split('/').Length > 2 || Path.GetFileName(n) != "plugin.json") continue;
                    if (root != null) return "The download contains more than one plugin.";
                    root = n.Substring(0, n.Length - "plugin.json".Length);
                }
                if (root == null || !names.Contains(root + "dist/index.js")) return NotPlugin;
                if (total > 2L * 1024 * 1024 * 1024 || z.Entries.Count > 50000) return "The download is too large.";

                p.Folder = p.Source != null && p.Source.Kind == "commit" || root == "" ? fallbackFolder : root.TrimEnd('/');
                if (!GoodName(p.Folder)) return "The plugin's folder name doesn't work on Windows.";
                p.Dir = Path.Combine(p.Work, "new");
                string baseDir = Path.GetFullPath(p.Dir) + Path.DirectorySeparatorChar;
                foreach (ZipArchiveEntry e in z.Entries)
                {
                    string n = e.FullName.Replace('\\', '/');
                    if (!n.StartsWith(root, StringComparison.Ordinal)) continue;
                    string rel = n.Substring(root.Length);
                    if (rel == "") continue;
                    foreach (string part in rel.TrimEnd('/').Split('/'))
                        if (!GoodName(part)) return "The download contains a file name that isn't safe on Windows: " + rel;
                    string to = Path.GetFullPath(Path.Combine(p.Dir, rel.Replace('/', Path.DirectorySeparatorChar)));
                    if (!to.StartsWith(baseDir, StringComparison.OrdinalIgnoreCase)) return NotPlugin;
                    if (rel.EndsWith("/")) { Directory.CreateDirectory(to); continue; }
                    Directory.CreateDirectory(Path.GetDirectoryName(to));
                    using (Stream i = e.Open()) using (FileStream o = File.Create(to)) i.CopyTo(o);
                }
            }
            try
            {
                Dictionary<string, object> j = ReadJson(Path.Combine(p.Dir, "plugin.json"));
                p.Name = Str(j, "name"); p.Author = Str(j, "author");
                string pkg = Path.Combine(p.Dir, "package.json");
                if (File.Exists(pkg)) p.Version = Str(ReadJson(pkg), "version");
            }
            catch (ArgumentException) { return NotPlugin; }
            return string.IsNullOrEmpty(p.Name) ? NotPlugin : null;
        }

        // Rejects "..", drive letters, streams and Windows' reserved names.
        public static bool GoodName(string n)
        {
            return !string.IsNullOrEmpty(n) && n.IndexOfAny("<>:\"/\\|?*".ToCharArray()) < 0 && n[n.Length - 1] != '.' && n[n.Length - 1] != ' '
                && !Regex.IsMatch(n, @"[\x00-\x1f]|^(con|prn|aux|nul|com\d|lpt\d)(\.|$)", RegexOptions.IgnoreCase);
        }

        // Some plugins list extra files to download, with checksums. Decky refuses the plugin if one fails, and so do we.
        static void RemoteBinaries(PluginPackage p)
        {
            string pkg = Path.Combine(p.Dir, "package.json");
            Dictionary<string, object> j = File.Exists(pkg) ? ReadJson(pkg) : null;
            object[] list = j != null && j.ContainsKey("remote_binary") ? j["remote_binary"] as object[] : null;
            foreach (object o in list ?? new object[0])
            {
                Dictionary<string, object> b = o as Dictionary<string, object>;
                Release f = new Release();
                f.Url = Str(b, "url"); f.Sha256 = Str(b, "sha256hash"); f.Size = -1; f.Version = Str(b, "name");
                if (!GoodName(f.Version) || string.IsNullOrEmpty(f.Sha256) || f.Url == null || !(f.Url.StartsWith("https://") || AllowHttp))
                    throw new Exception(p.Name + " lists an extra download the launcher can't verify.");
                Directory.CreateDirectory(Path.Combine(p.Dir, "bin"));
                GitHub.Fetch(f, Path.Combine(p.Dir, "bin", f.Version), null);
            }
        }

        // ---- putting plugins in place ----
        void Place(List<PluginPackage> list)
        {
            try
            {
                engine.WhileStopped(delegate
                {
                    Directory.CreateDirectory(Paths.Plugins);
                    foreach (PluginPackage p in list)
                    {
                        // Decky keeps a plugin's settings under its folder name, so an update must keep the folder.
                        string folder = p.Replaces != null ? p.Replaces.Folder : p.Folder;
                        string target = Path.Combine(Paths.Plugins, folder);
                        for (int n = 2; p.Replaces == null && Directory.Exists(target); n++) { folder = p.Folder + "-" + n; target = Path.Combine(Paths.Plugins, folder); }
                        string old = Path.Combine(p.Work, "old");
                        bool had = Directory.Exists(target);
                        if (had) MoveDir(target, old);
                        try { MoveDir(p.Dir, target); }
                        catch { if (had) MoveDir(old, target); throw; }
                        PluginLink l = new PluginLink();
                        l.Folder = folder; l.Repo = p.Source.Repo; l.Kind = p.Source.Kind; l.Marker = p.Source.Marker; l.Stamp = p.Source.Stamp;
                        lock (gate)
                        {
                            links.RemoveAll(delegate(PluginLink x) { return string.Equals(x.Folder, folder, StringComparison.OrdinalIgnoreCase); });
                            links.Add(l);
                            updates.Remove(folder);
                            SaveLinks();
                        }
                        Log.Write("Installed plugin " + p.Name + " " + p.Version + " from " + p.Source.Repo + " (" + p.Source.Marker + ")");
                    }
                });
            }
            finally { foreach (PluginPackage p in list) p.Dispose(); }
        }

        static void MoveDir(string from, string to)
        {
            for (int i = 0; ; i++)
            {
                try { Directory.Move(from, to); return; }
                catch (Exception e)
                {
                    if (i >= 12 || !(e is IOException || e is UnauthorizedAccessException)) throw;
                    Thread.Sleep(400);
                }
            }
        }
    }
}
