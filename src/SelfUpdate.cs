// Updates the launcher itself from its own GitHub releases, when asked to.
using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;

namespace DeckyLauncher
{
    class SelfUpdater
    {
        public const string Repo = "sireteanu/decky-launcher";
        const string Asset = "DeckyLauncher.exe";
        public static string Api = "https://api.github.com/repos/" + Repo + "/releases?per_page=10";
        public static string Prefix = "https://github.com/" + Repo + "/releases/download/";

        volatile bool busy;
        public volatile string Status; // shown in the main window

        public bool Busy { get { return busy; } }
        public static string Mine { get { return Assembly.GetExecutingAssembly().Location; } }
        public static string Version { get { return "v" + Assembly.GetExecutingAssembly().GetName().Version.ToString(3); } }

        // Removes what the previous update left behind.
        public static void CleanUp() { try { File.Delete(Mine + ".old"); } catch { } }

        // Only runs when the user clicks the button; the launcher never checks for its own updates by itself.
        // True means the new launcher is started and waiting for this one to quit.
        public bool Update(bool showWindow)
        {
            if (busy) return false;
            busy = true;
            string fresh = Path.Combine(Paths.Data, "launcher-update.exe");
            bool done = false;
            try
            {
                Status = "Checking for a new launcher\u2026";
                Release r = GitHub.Pick(GitHub.Text(Api, "application/vnd.github+json"), false, Asset, Prefix);
                if (r == null || Ver.Compare(r.Version, Version) <= 0)
                {
                    Status = Version + " is the latest launcher.";
                    return false;
                }
                Status = "Updating the launcher to " + r.Version + "\u2026";
                Download(r, fresh);
                Swap(fresh, Mine, showWindow ? "--updated" : "--updated --tray");
                Log.Write("Launcher updated from " + Version + " to " + r.Version);
                return done = true;
            }
            catch (Exception e)
            {
                Log.Write("Launcher update failed: " + e.Message);
                Status = "Launcher not updated. " + GitHub.Explain(e);
                return false;
            }
            finally
            {
                try { File.Delete(fresh); } catch { }
                if (!done) busy = false;
            }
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
