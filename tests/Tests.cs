// End-to-end tests: the real engine against fake Decky builds and a fake GitHub.
using System; using System.Collections.Generic; using System.IO; using System.IO.Compression; using System.Net; using System.Security.Cryptography; using System.Text; using System.Threading;
using DeckyLauncher;
static class Tests
{
    static int fails; static string F = Environment.GetEnvironmentVariable("FAKES");
    static List<string[]> rels = new List<string[]>(); static bool corrupt, truncate, limited; static int downloads;
    static void Ok(bool b, string n) { Console.WriteLine((b ? "ok    " : "FAIL  ") + n); if (!b) fails++; }
    static bool Until(Func<bool> f, int s) { for (int i = 0; i < s * 20; i++) { if (f()) return true; Thread.Sleep(50); } return false; }
    static string Who() { try { return Win.Get("http://127.0.0.1:1337/auth/token", 500); } catch { return null; } }
    static void Exit(int c) { try { Win.Get("http://127.0.0.1:1337/exit/" + c, 1500); } catch { } }
    static string Sha(string f) { using (SHA256 s = SHA256.Create()) return BitConverter.ToString(s.ComputeHash(File.ReadAllBytes(f))).Replace("-", "").ToLower(); }
    static string Json() { StringBuilder b = new StringBuilder("["); foreach (string[] r in rels) { if (b.Length > 1) b.Append(",");
        b.Append("{\"tag_name\":\"" + r[0] + "\",\"draft\":false,\"prerelease\":" + (r[0].Contains("pre") ? "true" : "false") + ",\"assets\":[{\"name\":\"PluginLoader-win.exe\",\"size\":" + new FileInfo(F + "/" + r[1]).Length + ",\"digest\":\"sha256:" + Sha(F + "/" + r[1]) + "\",\"browser_download_url\":\"http://127.0.0.1:18999/dl/" + r[1] + "\"}]}"); } return b + "]"; }
    static void Server() { HttpListener l = new HttpListener(); l.Prefixes.Add("http://127.0.0.1:18999/"); l.Start(); Thread t = new Thread(delegate() { while (true) { var c = l.GetContext(); try {
        string p = c.Request.Url.AbsolutePath; byte[] b; if (limited) { c.Response.StatusCode = 403; c.Response.AddHeader("X-RateLimit-Reset", ((long)(DateTime.UtcNow.AddMinutes(20) - new DateTime(1970, 1, 1)).TotalSeconds).ToString()); c.Response.Close(); continue; }
        if (p.StartsWith("/dl/")) { downloads++; b = File.ReadAllBytes(F + p.Substring(3)); if (corrupt) b[b.Length / 2] ^= 255; if (truncate) Array.Resize(ref b, b.Length / 2); } else b = Encoding.UTF8.GetBytes(Json());
        c.Response.ContentLength64 = b.Length; c.Response.OutputStream.Write(b, 0, b.Length); c.Response.Close(); } catch { } } }); t.IsBackground = true; t.Start(); }

    static int Main()
    {
        Ok(Ver.Compare("v4.0.0", "v4.0.0-pre2") > 0 && Ver.Compare("v4.0.1-pre1", "v4.0.0") > 0 && Ver.Compare("v3.10.0", "v3.9.9") > 0 && Ver.Compare("v4.0.0", "unknown") > 0 && Ver.Compare("v4.0.0", "v4.0.0") == 0, "version ordering");
        System.Xml.XmlDocument x = new System.Xml.XmlDocument(); string xml = Startup.TaskXml("S-1-5-21-1", @"C:\Users\A & B\DeckyLauncher.exe"); x.LoadXml(xml.Substring(xml.IndexOf("?>") + 2)); Ok(true, "task XML is well formed");
        GitHub.ApiUrl = "http://127.0.0.1:18999/api"; GitHub.DownloadPrefix = "http://127.0.0.1:18999/dl/"; Engine.TickMs = 100; Engine.StartupTicks = 60; Engine.BackoffTicks = new int[] { 2, 2 };
        Server(); rels.Add(new string[] { "v2.0.0-pre1", "good2.exe" }); rels.Add(new string[] { "v1.0.0", "good1.exe" });
        // An install made by launcher 1.0 moves over, and Decky still finds its plugins in homebrew
        Steam.TestFolder = Path.GetFullPath(Paths.Homebrew + "/../Steam"); Directory.CreateDirectory(Steam.TestFolder); Directory.CreateDirectory(Paths.OldServices); Directory.CreateDirectory(Paths.Plugins);
        File.Copy(F + "/good1.exe", Paths.OldServices + "/PluginLoader.exe"); File.WriteAllText(Paths.OldServices + "/.loader.version", "v1.0.0");
        Settings ms = new Settings(); ms.RunningVersion = "v1.0.0"; Engine me = new Engine(ms); me.Begin();
        Ok(Until(delegate { return me.Current.State == DeckyState.Running; }, 10) && File.Exists(Steam.TestFolder + "/decky/PluginLoader.exe") && !Directory.Exists(Paths.OldServices) && Ver.Installed() == "v1.0.0", "1.0 install moves into the Steam folder and runs");
        me.Uninstall(null); Until(delegate { return me.Current.State == DeckyState.NotInstalled; }, 5); me.End(); File.Delete(Paths.SettingsFile);
        Ok(Steam.EnableDebugging() && File.Exists(Steam.FlagPath), "Steam flag created");
        Settings s = Settings.Load(); Engine e = new Engine(s); List<string> told = new List<string>(); e.Notify += delegate(string a, string b) { told.Add(a + ": " + b); };
        e.Begin();
        Ok(Until(delegate { return e.Current.Latest == "v1.0.0"; }, 5) && e.Current.State == DeckyState.NotInstalled && downloads == 0, "fresh: finds latest stable, installs nothing unasked");
        limited = true; e.Check(); Ok(Until(delegate { return e.Current.UpdateError != null; }, 5) && e.Current.UpdateError.Contains("limiting") && Math.Abs((e.Current.Retry - DateTime.Now).TotalMinutes - 21) < 1, "rate limit: says so, waits until GitHub's reset time"); limited = false;
        string api = GitHub.ApiUrl; GitHub.ApiUrl = "http://127.0.0.1:18997/none"; Until(delegate { return e.Current.Busy == null; }, 5); e.Check(); Thread.Sleep(300);
        Ok(Until(delegate { return e.Current.UpdateError == "Couldn't reach GitHub."; }, 5) && (e.Current.Retry - DateTime.Now).TotalMinutes < 2.1, "offline: says so, retries within 2 minutes"); GitHub.ApiUrl = api;
        Until(delegate { return e.Current.Busy == null; }, 5); e.Check(); Ok(Until(delegate { return e.Current.Busy == null && e.Current.UpdateError == null; }, 5), "message clears once it works");
        corrupt = true; e.InstallLatest(); Ok(Until(delegate { return e.Current.UpdateError != null; }, 5) && !File.Exists(Paths.DeckyExe), "tampered download refused: " + e.Current.UpdateError); corrupt = false;
        truncate = true; e.InstallLatest(); Thread.Sleep(300); Ok(Until(delegate { return e.Current.Busy == null && e.Current.UpdateError != null; }, 5) && !File.Exists(Paths.DeckyExe), "short download refused: " + e.Current.UpdateError); truncate = false;
        e.InstallLatest(); Ok(Until(delegate { return e.Current.State == DeckyState.Running; }, 15) && Who() == "good1" && Ver.Installed() == "v1.0.0", "installs and runs v1.0.0");
        Ok(File.ReadAllText(Paths.DeckyLog).Contains("cwd=" + Paths.Services) && File.ReadAllText(Paths.DeckyLog).Contains("tmp=" + Paths.Tmp), "runs in services folder, output captured");

        Exit(42); Thread.Sleep(200); Ok(Until(delegate { return Who() == "good1"; }, 10), "exit 42 restarts Decky");
        Until(delegate { return e.Current.State == DeckyState.Running; }, 10);
        Exit(3); Thread.Sleep(200); Ok(Until(delegate { return e.Current.State == DeckyState.Running && Who() == "good1"; }, 10), "crash restarts Decky");

        // Decky's own updater: writes .new and the version, then exits 42
        File.Copy(F + "/good2.exe", Paths.DeckyNew); File.WriteAllText(Paths.VersionFile, "v2.0.0-pre1"); Exit(42);
        Ok(Until(delegate { return Who() == "good2"; }, 10) && !File.Exists(Paths.DeckyNew), "in-app update is swapped in");
        Until(delegate { return !s.Trial; }, 10);
        // PR build: zipped, and broken -> must come back to good2
        using (ZipArchive z = ZipFile.Open(Paths.DeckyNew, ZipArchiveMode.Create)) z.CreateEntryFromFile(F + "/bad.exe", "PluginLoader.exe");
        File.WriteAllText(Paths.VersionFile, "PR-9"); Exit(42);
        Ok(Until(delegate { return s.SkipVersion == "PR-9" && e.Current.State == DeckyState.Running; }, 15) && Who() == "good2" && Ver.Installed() == "v2.0.0-pre1", "broken zipped build rolls back");

        // Auto update, while Steam is open: waits. Steam closes: applies.
        rels.Insert(0, new string[] { "v3.0.0", "good3.exe" });
        System.Diagnostics.Process steam = System.Diagnostics.Process.Start(F + "/steam", "600"); Until(delegate { return Steam.Running; }, 5);
        int d0 = downloads; e.Check(); Ok(Until(delegate { return e.Current.Ask == "v3.0.0"; }, 10), "asks about v3.0.0"); Thread.Sleep(1000);
        Ok(downloads == d0 && e.Current.Staged == null, "nothing downloaded before the answer");
        e.Later(); Ok(e.Current.Ask == null && downloads == d0, "Later dismisses it"); e.Check(); Until(delegate { return e.Current.Ask != null; }, 5);
        e.Download(); Ok(Until(delegate { return e.Current.Staged == "v3.0.0"; }, 10) && e.Current.Ask == null, "downloads after Download"); Thread.Sleep(2500);
        Ok(Who() == "good2", "not applied while Steam is open"); steam.Kill(); steam.WaitForExit();
        Ok(Until(delegate { return Who() == "good3"; }, 15) && Until(delegate { return !s.Trial && e.Current.Staged == null; }, 5), "applied once Steam closes");

        rels.Insert(0, new string[] { "v4.0.0", "hang.exe" }); e.Check(); Until(delegate { return e.Current.Ask == "v4.0.0"; }, 5); e.Download();
        Ok(Until(delegate { return s.SkipVersion == "v4.0.0" && e.Current.State == DeckyState.Running; }, 30) && Who() == "good3" && Ver.Installed() == "v3.0.0", "update that hangs rolls back");
        typeof(Engine).GetField("nextCheck", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).SetValue(e, DateTime.UtcNow); Thread.Sleep(1500);
        Ok(e.Current.Ask == null, "background check doesn't ask about a skipped or failed version");

        e.Stop(); Ok(Until(delegate { return e.Current.State == DeckyState.Stopped; }, 5) && Who() == null, "stop");
        HttpListener other = new HttpListener(); other.Prefixes.Add("http://127.0.0.1:1337/"); other.Start(); e.Start();
        Ok(Until(delegate { return e.Current.State == DeckyState.Blocked; }, 5), "port conflict: " + e.Current.Detail); other.Close();
        Ok(Until(delegate { return Who() == "good3"; }, 10), "starts by itself once the port frees up");
        Until(delegate { return e.Current.State == DeckyState.Running; }, 5);
        File.WriteAllText(Paths.DeckyNew, "MZ partial"); e.Restart(); Thread.Sleep(500); Ok(Until(delegate { return e.Current.State == DeckyState.Running; }, 10) && Who() == "good3" && !File.Exists(Paths.DeckyNew), "partial in-app download discarded");
        Exit(0); Ok(Until(delegate { return e.Current.State == DeckyState.Stopped; }, 5), "exit 0 is respected");

        e.Stop(); Thread.Sleep(400); File.Copy(F + "/bad.exe", Paths.DeckyExe, true); e.Start();
        Ok(Until(delegate { return e.Current.State == DeckyState.Failed; }, 15), "crash loop gives up: " + e.Current.Detail);
        Directory.CreateDirectory(Paths.Plugins + "/Mine"); e.Uninstall(null);
        Ok(Until(delegate { return e.Current.State == DeckyState.NotInstalled; }, 5) && !File.Exists(Paths.DeckyExe) && !File.Exists(Paths.DeckyBackup) && Directory.Exists(Paths.Plugins + "/Mine"), "uninstall keeps plugins");
        e.InstallLatest(); Until(delegate { return e.Current.State == DeckyState.Failed; }, 25); 
        e.End(); Ok(Who() == null, "nothing left running after quit");
        foreach (string t in told) Console.WriteLine("  notice: " + t);
        Console.WriteLine(fails == 0 ? "ALL PASSED" : fails + " FAILED"); return fails;
    }
}
