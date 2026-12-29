// Updates the launcher itself from its own GitHub releases, after asking.
using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading;

namespace DeckyLauncher
{
    class SelfUpdater
    {
        public const string Repo = "sireteanu/decky-launcher";
        const string Asset = "DeckyLauncher.exe";
        public static string Api = "https://api.github.com/repos/" + Repo + "/releases?per_page=10";
        public static string Prefix = "https://github.com/" + Repo + "/releases/download/";

        readonly Settings settings;
        readonly object gate = new object();
        Timer timer;
        DateTime nextCheck = DateTime.UtcNow.AddSeconds(30), askAgain;
        int failures;
        bool busy;

        public volatile Release Available; // newer than this one
        public volatile string Ask;        // version to ask the user about
        public volatile bool Updating;

        public SelfUpdater(Settings s) { settings = s; }

        public static string Mine { get { return Assembly.GetExecutingAssembly().Location; } }
        public static string Version { get { return "v" + Assembly.GetExecutingAssembly().GetName().Version.ToString(3); } }

        public void Begin()
        {
            try { File.Delete(Mine + ".old"); } catch { }
            timer = new Timer(delegate { if (DateTime.UtcNow >= nextCheck) Check(false); }, null, 5000, 5000);
        }

        public void Later() { askAgain = DateTime.UtcNow.AddHours(24); Ask = null; }
        public void Skip(string v) { settings.SkipLauncher = v; settings.Save(); Ask = null; }

        public void Check(bool asked)
        {
            lock (gate) { if (busy || Updating) return; busy = true; }
            nextCheck = DateTime.UtcNow.AddHours(6);
            Thread t = new Thread(delegate()
            {
                try
                {
                    Release r = GitHub.Pick(GitHub.Text(Api, "application/vnd.github+json"), false, Asset, Prefix);
                    failures = 0;
                    if (r == null || Ver.Compare(r.Version, Version) <= 0) { Available = null; Ask = null; return; }
                    Available = r;
                    if (asked || (settings.AskUpdates && r.Version != settings.SkipLauncher && DateTime.UtcNow >= askAgain)) Ask = r.Version;
                }
                catch (Exception e)
                {
                    Log.Write("Launcher update check failed: " + e.Message);
                    nextCheck = GitHub.RetryAt(e, ++failures);
                }
                finally { lock (gate) busy = false; }
            });
            t.IsBackground = true;
            t.Start();
        }

        // Runs on a worker thread. When it returns, the new launcher is waiting for this one to quit.
        public void Install(bool showWindow)
        {
            Release r = Available;
            if (r == null || Updating) return;
            Ask = null;
            Updating = true;
            string fresh = Path.Combine(Paths.Data, "launcher-update.exe");
            try
            {
                Download(r, fresh);
                Swap(fresh, Mine, showWindow ? "--updated" : "--updated --tray");
                Log.Write("Launcher updated from " + Version + " to " + r.Version);
            }
            catch (Exception e)
            {
                Updating = false;
                Log.Write("Launcher update failed: " + e.Message);
                throw new Exception("The launcher couldn't update itself. " + GitHub.Explain(e), e);
            }
            finally { try { File.Delete(fresh); } catch { } }
        }

        public static void Download(Release r, string to)
        {
            if (r.Sha256 == null) throw new Exception("GitHub listed no checksum for it.");
            GitHub.Download(r, to, null);
            AssemblyName n = AssemblyName.GetAssemblyName(to);
            if (n.Name != "DeckyLauncher" || "v" + n.Version.ToString(3) != r.Version)
                throw new Exception("The download isn't Decky Launcher " + r.Version + ".");
        }

        // Windows lets a running program be renamed, though not overwritten.
        public static void Swap(string fresh, string target, string args)
        {
            string old = target + ".old";
            Files.Replace(target, old);
            try
            {
                Files.Replace(fresh, target);
                ProcessStartInfo i = new ProcessStartInfo(target, args);
                i.UseShellExecute = false;
                using (Process p = Process.Start(i))
                    if (p.WaitForExit(4000)) throw new Exception("The new version didn't start.");
            }
            catch
            {
                Files.Replace(old, target); // put this version back
                throw;
            }
        }
    }
}
