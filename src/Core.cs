// Paths, settings, logging, version comparison and GitHub downloads.
// Written in C# 5 so the compiler that ships inside Windows can build it.
using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

namespace DeckyLauncher
{
    static class Paths
    {
        // Same lookup order Decky uses on Windows.
        public static string Homebrew
        {
            get
            {
                string p = Environment.GetEnvironmentVariable("UNPRIVILEGED_PATH");
                if (string.IsNullOrEmpty(p)) p = Environment.GetEnvironmentVariable("PRIVILEGED_PATH");
                if (string.IsNullOrEmpty(p))
                    p = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "homebrew");
                return p;
            }
        }
        // Decky itself lives in the Steam folder. Its plugins and their settings stay in homebrew.
        public static string Services
        {
            get { string steam = Steam.Folder; return steam == null ? OldServices : Path.Combine(steam, "decky"); }
        }
        public static string OldServices { get { return Path.Combine(Homebrew, "services"); } }
        public static string Plugins { get { return Path.Combine(Homebrew, "plugins"); } }
        public static string DeckyExe { get { return Path.Combine(Services, "PluginLoader.exe"); } }
        public static string DeckyBackup { get { return DeckyExe + ".bak"; } }
        // Written by Decky's own in-app updater, which expects something else to swap it in.
        public static string DeckyNew { get { return DeckyExe + ".new"; } }
        public static string VersionFile { get { return Path.Combine(Services, ".loader.version"); } }

        public static string Data
        {
            get
            {
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DeckyLauncher");
            }
        }
        public static string Tmp { get { return Path.Combine(Data, "tmp"); } }
        public static string Staged { get { return Path.Combine(Data, "staged.exe"); } }
        public static string SettingsFile { get { return Path.Combine(Data, "settings.json"); } }
        public static string DeckyLog { get { return Path.Combine(Data, "decky.log"); } }
        public static string LauncherLog { get { return Path.Combine(Data, "launcher.log"); } }
        public static string InstalledLauncher { get { return Path.Combine(Data, "DeckyLauncher.exe"); } }
    }

    class Settings
    {
        public bool PreRelease;
        public bool AskUpdates = true;
        public string StagedVersion;   // downloaded and verified, waiting to be swapped in
        public string BackupVersion;   // version of PluginLoader.exe.bak
        public string RunningVersion;  // what the launcher last put in place
        public string SkipLauncher;    // launcher version the user skipped
        public string SkipVersion;     // skipped by the user, or failed to start here
        public bool Trial;             // current version hasn't started successfully yet
        public bool CreatedSteamFlag;
        public bool TrayTipShown;

        public static Settings Load()
        {
            try
            {
                if (File.Exists(Paths.SettingsFile))
                {
                    Settings s = new JavaScriptSerializer().Deserialize<Settings>(File.ReadAllText(Paths.SettingsFile));
                    if (s != null) return s;
                }
            }
            catch (Exception e) { Log.Write("Settings unreadable, using defaults: " + e.Message); }
            return new Settings();
        }

        public void Save()
        {
            lock (this)
            {
                try
                {
                    Directory.CreateDirectory(Paths.Data);
                    string tmp = Paths.SettingsFile + ".tmp";
                    File.WriteAllText(tmp, new JavaScriptSerializer().Serialize(this));
                    if (File.Exists(Paths.SettingsFile)) File.Delete(Paths.SettingsFile);
                    File.Move(tmp, Paths.SettingsFile);
                }
                catch (Exception e) { Log.Write("Could not save settings: " + e.Message); }
            }
        }
    }

    static class Log
    {
        static readonly object Gate = new object();
        public static void Write(string msg) { Append(Paths.LauncherLog, msg); }
        public static void Decky(string msg) { Append(Paths.DeckyLog, msg); }

        static void Append(string file, string msg)
        {
            lock (Gate)
            {
                try
                {
                    Directory.CreateDirectory(Paths.Data);
                    FileInfo fi = new FileInfo(file);
                    if (fi.Exists && fi.Length > 4 * 1024 * 1024)
                    {
                        File.Delete(file + ".old");
                        File.Move(file, file + ".old");
                    }
                    File.AppendAllText(file, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + msg + Environment.NewLine);
                }
                catch { }
            }
        }
    }

    static class Ver
    {
        static readonly Regex Rx = new Regex(@"^v?(\d+)\.(\d+)\.(\d+)(?:-pre(\d+)?)?");

        static int[] Parse(string s)
        {
            Match m = Rx.Match(s ?? "");
            if (!m.Success) return null;
            int pre = int.MaxValue; // a full release sorts after its pre-releases
            if (s.IndexOf("-pre", StringComparison.Ordinal) > 0)
                pre = m.Groups[4].Success ? int.Parse(m.Groups[4].Value) : 0;
            return new int[] { int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), int.Parse(m.Groups[3].Value), pre };
        }

        public static bool Known(string s) { return Parse(s) != null; }

        public static int Compare(string a, string b)
        {
            int[] x = Parse(a), y = Parse(b);
            if (x == null || y == null) return (x == null ? 0 : 1) - (y == null ? 0 : 1);
            for (int i = 0; i < 4; i++) if (x[i] != y[i]) return x[i].CompareTo(y[i]);
            return 0;
        }

        public static string Installed()
        {
            if (!File.Exists(Paths.DeckyExe)) return null;
            try { if (File.Exists(Paths.VersionFile)) return File.ReadAllText(Paths.VersionFile).Trim(); }
            catch { }
            return "unknown";
        }
    }

    class Release
    {
        public string Version;
        public string Url;
        public long Size;
        public string Sha256;
    }

    static class GitHub
    {
        public static string ApiUrl = "https://api.github.com/repos/SteamDeckHomebrew/decky-loader/releases?per_page=30";
        public static string DownloadPrefix = "https://github.com/SteamDeckHomebrew/decky-loader/releases/download/";

        public static string ApiBase = "https://api.github.com/";
        public static string WebBase = "https://github.com/";
        public static string RawBase = "https://raw.githubusercontent.com/";
        const long MaxSize = 500L * 1024 * 1024;

        public static string Text(string url, string accept)
        {
            HttpWebRequest r = Request(url);
            if (accept != null) r.Accept = accept;
            using (WebResponse resp = r.GetResponse())
            using (StreamReader sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                return sr.ReadToEnd();
        }

        static HttpWebResponse Reply(Exception e)
        {
            WebException w = e as WebException;
            return w == null ? null : w.Response as HttpWebResponse;
        }
        public static bool Offline(Exception e) { return e is WebException && Reply(e) == null; }
        public static bool Limited(Exception e)
        {
            HttpWebResponse r = Reply(e);
            return r != null && ((int)r.StatusCode == 403 || (int)r.StatusCode == 429);
        }

        // Short enough for one line in the main window.
        public static string Explain(Exception e)
        {
            WebException w = e as WebException;
            if (w == null) return e.Message;
            HttpWebResponse r = Reply(e);
            if (r == null)
                switch (w.Status)
                {
                    case WebExceptionStatus.NameResolutionFailure: return "No internet, or DNS can't find GitHub.";
                    case WebExceptionStatus.Timeout: return "GitHub took too long to answer.";
                    case WebExceptionStatus.TrustFailure:
                    case WebExceptionStatus.SecureChannelFailure: return "Couldn't connect to GitHub securely.";
                    default: return "Couldn't reach GitHub.";
                }
            if (Limited(e)) return "GitHub is limiting requests from your network.";
            return "GitHub had a problem (error " + (int)r.StatusCode + ").";
        }

        // Offline is usually brief (just signed in, just woke up). GitHub says when its limit ends.
        static readonly int[] OfflineMinutes = { 1, 1, 2, 5, 15 };
        public static DateTime RetryAt(Exception e, int failures)
        {
            DateTime now = DateTime.UtcNow;
            if (Offline(e)) return now.AddMinutes(OfflineMinutes[Math.Min(Math.Max(failures, 1), OfflineMinutes.Length) - 1]);
            if (!Limited(e)) return now.AddMinutes(15);
            long reset;
            if (!long.TryParse(Reply(e).Headers["X-RateLimit-Reset"], out reset)) return now.AddHours(1);
            double wait = (new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(reset) - now).TotalMinutes + 1;
            return now.AddMinutes(Math.Min(Math.Max(wait, 2), 65));
        }

        // The console-named build is used on purpose: its output is captured into decky.log.
        public static string AssetName
        {
            get
            {
                bool arm = false;
                try { arm = System.Runtime.InteropServices.RuntimeInformation.OSArchitecture == System.Runtime.InteropServices.Architecture.Arm64; }
                catch { }
                return arm ? "PluginLoader-win-arm64.exe" : "PluginLoader-win.exe";
            }
        }

        static HttpWebRequest Request(string url)
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            HttpWebRequest r = (HttpWebRequest)WebRequest.Create(url);
            r.UserAgent = "DeckyLauncher";
            r.Timeout = 20000;
            r.ReadWriteTimeout = 30000;
            return r;
        }

        public static Release Latest(bool preRelease)
        {
            return Pick(Text(ApiUrl, "application/vnd.github+json"), preRelease, AssetName, DownloadPrefix);
        }

        public static Release Pick(string json, bool preRelease, string asset, string prefix)
        {
            JavaScriptSerializer js = new JavaScriptSerializer();
            js.MaxJsonLength = 32 * 1024 * 1024;
            object[] list = js.DeserializeObject(json) as object[];
            if (list == null) throw new Exception("GitHub sent an unexpected reply.");
            Release best = null;
            foreach (object o in list)
            {
                Dictionary<string, object> rel = o as Dictionary<string, object>;
                if (rel == null) continue;
                string tag = Str(rel, "tag_name");
                if (!Ver.Known(tag) || Flag(rel, "draft")) continue;
                if (!preRelease && (Flag(rel, "prerelease") || tag.Contains("-pre"))) continue;
                if (best != null && Ver.Compare(tag, best.Version) <= 0) continue;
                object[] assets = rel.ContainsKey("assets") ? rel["assets"] as object[] : null;
                if (assets == null) continue;
                // A release whose Windows file isn't uploaded yet is passed over.
                foreach (object ao in assets)
                {
                    Dictionary<string, object> a = ao as Dictionary<string, object>;
                    if (a == null || Str(a, "name") != asset) continue;
                    string url = Str(a, "browser_download_url");
                    if (url == null || !url.StartsWith(prefix, StringComparison.Ordinal)) continue;
                    string digest = Str(a, "digest");
                    best = new Release();
                    best.Version = tag;
                    best.Url = url;
                    best.Size = Convert.ToInt64(a["size"]);
                    best.Sha256 = digest != null && digest.StartsWith("sha256:") ? digest.Substring(7) : null;
                    break;
                }
            }
            return best;
        }

        static string Str(Dictionary<string, object> d, string k) { return d.ContainsKey(k) ? d[k] as string : null; }
        static bool Flag(Dictionary<string, object> d, string k) { return d.ContainsKey(k) && d[k] is bool && (bool)d[k]; }

        public static void Download(Release rel, string dest, Action<int> progress)
        {
            Fetch(rel, dest, progress);
            if (Files.IsExe(dest)) return;
            File.Delete(dest);
            throw new Exception("The download isn't a Windows program.");
        }

        // A size of -1 means GitHub doesn't tell us in advance.
        public static void Fetch(Release rel, string dest, Action<int> progress)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(dest));
            string part = dest + ".part";
            try
            {
                using (SHA256 sha = SHA256.Create())
                {
                    long total = 0;
                    using (WebResponse resp = Request(rel.Url).GetResponse())
                    using (Stream s = resp.GetResponseStream())
                    using (FileStream f = File.Create(part))
                    {
                        byte[] buf = new byte[81920];
                        int n;
                        while ((n = s.Read(buf, 0, buf.Length)) > 0)
                        {
                            f.Write(buf, 0, n);
                            sha.TransformBlock(buf, 0, n, null, 0);
                            total += n;
                            if (total > (rel.Size >= 0 ? rel.Size : MaxSize)) break;
                            if (progress != null && rel.Size > 0) progress((int)(total * 100 / rel.Size));
                        }
                    }
                    sha.TransformFinalBlock(new byte[0], 0, 0);
                    if (rel.Size >= 0 && total != rel.Size) throw new Exception("The download was incomplete.");
                    if (total > MaxSize) throw new Exception("The download is too large.");
                    string hex = BitConverter.ToString(sha.Hash).Replace("-", "");
                    if (rel.Sha256 != null && !hex.Equals(rel.Sha256, StringComparison.OrdinalIgnoreCase))
                        throw new Exception("The download didn't match GitHub's checksum.");
                    if (rel.Sha256 == null) Log.Write("GitHub listed no checksum for " + rel.Version + "; checked size only.");
                }
                Files.Replace(part, dest);
            }
            finally { try { File.Delete(part); } catch { } }
        }
    }

    static class Files
    {
        public static bool IsExe(string p) { return Magic(p, 'M', 'Z'); }
        public static bool IsZip(string p) { return Magic(p, 'P', 'K'); }

        static bool Magic(string p, char a, char b)
        {
            using (FileStream f = File.OpenRead(p)) return f.ReadByte() == a && f.ReadByte() == b;
        }

        // Antivirus often holds a fresh exe open for a moment, so retry.
        public static void Replace(string from, string to)
        {
            for (int i = 0; ; i++)
            {
                try
                {
                    if (File.Exists(to)) File.Delete(to);
                    File.Move(from, to);
                    return;
                }
                catch (Exception e)
                {
                    if (i >= 12 || !(e is IOException || e is UnauthorizedAccessException)) throw;
                    Thread.Sleep(400);
                }
            }
        }
    }
}
