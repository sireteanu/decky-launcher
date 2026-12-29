// Plugin install, update and removal against a fake GitHub, plus real plugin zips when given.
using System; using System.Collections.Generic; using System.IO; using System.IO.Compression; using System.Net; using System.Text; using System.Threading;
using DeckyLauncher;
static class PluginTests
{
    static int fails; static string W = "http://127.0.0.1:18998/"; static Dictionary<string, byte[]> web = new Dictionary<string, byte[]>(); static int hits;
    static void Ok(bool b, string n) { Console.WriteLine((b ? "ok    " : "FAIL  ") + n); if (!b) fails++; }
    static bool Until(Func<bool> f, int s) { for (int i = 0; i < s * 20; i++) { if (f()) return true; Thread.Sleep(50); } return false; }
    static byte[] U(string s) { return Encoding.UTF8.GetBytes(s); }
    static byte[] Zip(params string[] nv) { MemoryStream m = new MemoryStream(); using (ZipArchive z = new ZipArchive(m, ZipArchiveMode.Create, true)) for (int i = 0; i < nv.Length; i += 2) using (Stream s = z.CreateEntry(nv[i]).Open()) { byte[] b = U(nv[i + 1]); s.Write(b, 0, b.Length); } return m.ToArray(); }
    static byte[] Plug(string dir, string name, string ver) { return Zip(dir + "plugin.json", "{\"name\":\"" + name + "\",\"author\":\"Someone\",\"flags\":[]}", dir + "package.json", "{\"version\":\"" + ver + "\"}", dir + "dist/index.js", "// " + ver, dir + "main.py", "x"); }
    static string Rel(string repo, string tag, string date, bool pre, string asset, byte[] zip) { web["/" + repo + "/dl/" + tag + "/" + asset] = zip; return "{\"tag_name\":\"" + tag + "\",\"draft\":false,\"prerelease\":" + (pre ? "true" : "false") + ",\"published_at\":\"" + date + "\",\"assets\":[{\"name\":\"" + asset + "\",\"size\":" + zip.Length + ",\"digest\":null,\"browser_download_url\":\"" + W + repo + "/dl/" + tag + "/" + asset + "\"}]}"; }
    static void Rels(string repo, params string[] r) { web["/repos/" + repo + "/releases"] = U("[" + string.Join(",", r) + "]"); }
    static void Server() { HttpListener l = new HttpListener(); l.Prefixes.Add(W); l.Start(); Thread t = new Thread(delegate() { while (true) { var c = l.GetContext(); hits++; try { byte[] b; if (!web.TryGetValue(c.Request.Url.AbsolutePath, out b)) { c.Response.StatusCode = 404; b = new byte[0]; } if (b.Length == 1) { c.Response.StatusCode = 403; } c.Response.ContentLength64 = b.Length; c.Response.OutputStream.Write(b, 0, b.Length); c.Response.Close(); } catch { } } }); t.IsBackground = true; t.Start(); }
    static PluginManager pm; static Engine en;
    static bool Idle() { return Until(delegate { return pm.Current.Busy == null; }, 10); }
    static string Add(string repo, bool yes) { pm.Add(repo); Thread.Sleep(150); Until(delegate { return pm.Current.Busy == null && (pm.Current.Offer != null || pm.Current.Error != null); }, 15); PluginPackage o = pm.Current.Offer; if (o == null) return pm.Current.Error; if (yes) pm.Accept(o); else pm.Decline(o); Thread.Sleep(150); Idle(); return pm.Current.Error; }
    static PluginInfo Get(string n) { pm.Scan(); return pm.Current.Installed.Find(delegate(PluginInfo i) { return i.Name == n; }); }
    static void Check() { pm.Check(true); Thread.Sleep(150); Idle(); }
    static int Main()
    {
        Ok(PluginManager.ParseRepo("https://github.com/OMGDuke/protondb-decky/releases/tag/v1") == "OMGDuke/protondb-decky" && PluginManager.ParseRepo("a/b.git") == "a/b" && PluginManager.ParseRepo("git@github.com:a/b.c.git") == "a/b.c" && PluginManager.ParseRepo("github.com/a/b/") == "a/b"
            && PluginManager.ParseRepo("https://evil.com/a/b") == null && PluginManager.ParseRepo("a/..") == null && PluginManager.ParseRepo("hello") == null, "repo addresses");
        Ok(!PluginManager.GoodName("..") && !PluginManager.GoodName("a:b") && !PluginManager.GoodName("NUL.txt") && !PluginManager.GoodName("x ") && PluginManager.GoodName("Console.py") && PluginManager.GoodName(".x"), "file name rules");
        Steam.TestFolder = Path.GetFullPath(Paths.Homebrew + "/../Steam"); Directory.CreateDirectory(Paths.Services); File.Copy(Environment.GetEnvironmentVariable("FAKES") + "/good1.exe", Paths.DeckyExe); File.WriteAllText(Paths.VersionFile, "v9.0.0");
        GitHub.ApiUrl = W + "none"; GitHub.ApiBase = GitHub.WebBase = W; GitHub.RawBase = W + "raw/"; PluginManager.AllowHttp = true; Engine.TickMs = 100; Server();
        Settings st = new Settings(); en = new Engine(st); en.Begin(); pm = new PluginManager(en); pm.Begin(); Until(delegate { return en.Current.State == DeckyState.Running; }, 10);

        Rels("me/tool", Rel("me/tool", "v1.0.0", "2026-01-01T00:00:00Z", false, "tool.zip", Plug("Tool Dir/", "Tool", "1.0.0")), Rel("me/tool", "v2.0.0-b", "2026-02-01T00:00:00Z", true, "tool.zip", Plug("Tool Dir/", "Tool", "2.0.0")));
        Ok(Add("me/tool", false) == null && Get("Tool") == null, "declining installs nothing");
        Ok(Add("me/tool", true) == null && Get("Tool") != null && Get("Tool").Version == "1.0.0" && Get("Tool").Repo == "me/tool" && Get("Tool").Folder == "Tool Dir", "installs the stable release");
        Ok(Until(delegate { return en.Current.State == DeckyState.Running; }, 10), "Decky runs again afterwards");
        Check(); Ok(Get("Tool").Update == null, "no false update");
        Rels("me/tool", Rel("me/tool", "v1.1.0", "2026-03-01T00:00:00Z", false, "tool.zip", Plug("Renamed/", "Tool", "1.1.0")));
        Check(); Ok(Get("Tool").Update != null && Get("Tool").Update.Version == "v1.1.0" && pm.Current.Ask != null && Get("Tool").Version == "1.0.0", "finds v1.1.0, asks, installs nothing yet");
        pm.Skip(pm.Current.Ask); Ok(pm.Current.Ask == null && Get("Tool").Skipped, "skip");
        typeof(PluginManager).GetField("nextCheck", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).SetValue(pm, DateTime.UtcNow); Thread.Sleep(6000); Ok(pm.Current.Ask == null && Get("Tool").Update != null, "background check stays quiet about a skipped version");
        pm.Update(new List<PluginInfo>(new PluginInfo[] { Get("Tool") })); Thread.Sleep(200); Idle();
        Ok(Get("Tool").Version == "1.1.0" && Get("Tool").Folder == "Tool Dir" && Get("Tool").Update == null && !Directory.Exists(Paths.Plugins + "/Renamed"), "update keeps the folder, so settings survive");
        Rels("me/tool", Rel("me/tool", "v1.0.0", "2026-01-01T00:00:00Z", false, "tool.zip", Plug("Tool Dir/", "Tool", "1.0.0"))); Check(); Ok(Get("Tool").Update == null, "a withdrawn release doesn't offer a downgrade");
        Rels("me/tool", Rel("me/tool", "v3", "2026-05-01T00:00:00Z", false, "tool.zip", Plug("x/", "Other", "3"))); Check(); pm.Update(new List<PluginInfo>(new PluginInfo[] { Get("Tool") })); Thread.Sleep(200); Idle();
        Ok(Get("Tool").Version == "1.1.0" && (pm.Current.Error ?? "").Contains("different plugin"), "refuses an update that is another plugin");

        string sha = new string('a', 40), sh2 = new string('b', 40); web["/repos/me/src/releases"] = U("[]"); web["/repos/me/src/commits/HEAD"] = U(sha);
        web["/raw/me/src/" + sha + "/package.json"] = U("{\"version\":\"1.0\"}"); web["/raw/me/src/" + sha + "/plugin.json"] = U("{ }"); web["/raw/me/src/" + sha + "/dist/index.js"] = U("//"); web["/me/src/archive/" + sha + ".zip"] = Plug("src-" + sha + "/", "Src", "1.0");
        Ok(Add("me/src", true) == null && Get("Src") != null && Get("Src").Folder == "src", "installs from a repo without releases");
        web["/repos/me/src/commits/HEAD"] = U(sh2); web["/raw/me/src/" + sh2 + "/package.json"] = U("{\"version\":\"1.0\"}"); Check(); Ok(Get("Src").Update == null, "a commit without a version change is ignored");
        web["/raw/me/src/" + sh2 + "/package.json"] = U("{\"version\":\"1.1\"}"); Check(); Ok(Get("Src").Update != null, "a new version in the repo is found");

        web["/repos/me/unbuilt/releases"] = U("[]"); web["/repos/me/unbuilt/commits/HEAD"] = U(sha); web["/raw/me/unbuilt/" + sha + "/package.json"] = U("{\"version\":\"1.0\"}"); web["/raw/me/unbuilt/" + sha + "/plugin.json"] = U("{ }");
        Console.WriteLine("  " + Add("me/unbuilt", true)); Ok((pm.Current.Error ?? "").Contains("ready-built"), "source-only repo explained");
        Console.WriteLine("  " + Add("me/missing", true)); Ok((pm.Current.Error ?? "").Contains("can't find"), "missing repo explained");
        web["/repos/me/limited/releases"] = new byte[1]; Console.WriteLine("  " + Add("me/limited", true)); Ok((pm.Current.Error ?? "").Contains("limiting"), "rate limit explained");
        Rels("me/slip", Rel("me/slip", "v1", "2026-01-01T00:00:00Z", false, "a.zip", Zip("p/plugin.json", "{\"name\":\"Slip\"}", "p/dist/index.js", "x", "p/../../../evil.txt", "bad")));
        Console.WriteLine("  " + Add("me/slip", true)); Ok(Get("Slip") == null && Directory.GetFiles(Path.GetFullPath(Paths.Homebrew + "/.."), "evil.txt", SearchOption.AllDirectories).Length == 0, "zip that writes outside its folder refused");
        Rels("me/bin", Rel("me/bin", "v1", "2026-01-01T00:00:00Z", false, "a.zip", Zip("b/plugin.json", "{\"name\":\"Bin\"}", "b/dist/index.js", "x", "b/package.json", "{\"version\":\"1\",\"remote_binary\":[{\"name\":\"t.bin\",\"url\":\"" + W + "t\",\"sha256hash\":\"00\"}]}"))); web["/t"] = U("data");
        Console.WriteLine("  " + Add("me/bin", true)); Ok(Get("Bin") == null, "extra download with a wrong checksum refused");

        pm.Remove(Get("Src")); Thread.Sleep(200); Idle(); Ok(Get("Src") == null && Get("Tool") != null, "remove");
        Directory.CreateDirectory(Paths.Plugins + "/Store"); File.WriteAllText(Paths.Plugins + "/Store/plugin.json", "{\"name\":\"FromStore\",\"author\":\"X\"}"); Directory.CreateDirectory(Paths.Homebrew + "/settings"); File.WriteAllText(Paths.Homebrew + "/settings/loader.json", "{\"disabled_plugins\":[\"FromStore\"]}");
        Ok(Get("FromStore") != null && Get("FromStore").Repo == null && Get("FromStore").Disabled, "lists plugins installed another way, and ones turned off");
        Ok(new PluginManager(en) != null && File.ReadAllText(Paths.Data + "/plugins.json").Contains("me/tool") && !File.ReadAllText(Paths.Data + "/plugins.json").Contains("me/src"), "links are remembered");
        string real = Environment.GetEnvironmentVariable("REAL");
        if (real != null) foreach (string z in Directory.GetFiles(real, "*.zip")) { PluginPackage p = new PluginPackage(); p.Work = "/tmp/realwork/" + Path.GetFileName(z); p.Source = new PluginSource(); p.Source.Kind = z.Contains("commit") ? "commit" : "release"; Directory.CreateDirectory(p.Work); string bad = PluginManager.Unpack(z, p, "fallback"); Ok(bad == null, "real: " + Path.GetFileName(z) + " -> " + (bad ?? p.Name + " " + p.Version + " in " + p.Folder)); }
        en.End(); Ok(!Directory.Exists(Paths.Homebrew + "/.launcher-tmp") || Directory.GetFileSystemEntries(Paths.Homebrew + "/.launcher-tmp").Length == 0, "no leftovers");
        Console.WriteLine(fails == 0 ? "ALL PASSED" : fails + " FAILED"); return fails;
    }
}
