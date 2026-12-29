// Runs Decky, restarts it when it asks, and swaps versions in and out.
// All process and file changes happen on one worker thread.
using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Threading;

namespace DeckyLauncher
{
    enum DeckyState { NotInstalled, Stopped, Starting, Running, Blocked, Failed }

    class Snapshot
    {
        public DeckyState State;
        public string Detail;
        public string Installed;
        public string Latest;
        public string Staged;
        public bool OtherDecky;
        public string Busy;
        public int Progress = -1;
        public string UpdateError;
        public DateTime Retry;
        public string Ask;   // version to ask the user about
        public DateTime LastCheck;
        public SteamState Steam;
        public bool UpdateAvailable { get { return Installed != null && Latest != null && Ver.Compare(Latest, Installed) > 0; } }
    }

    class Engine
    {
        const int RestartCode = 42;       // Decky exits with this to be restarted
        public static int DeckyPort = 1337;
        public static int TickMs = 1000;
        public static int StartupTicks = 90;
        public static int[] BackoffTicks = { 3, 10, 30, 60, 120 };

        public readonly Settings Settings;
        public volatile bool SessionEnding;
        public event Action<string, string> Notify;

        readonly BlockingCollection<Action> queue = new BlockingCollection<Action>();
        readonly object gate = new object();
        readonly Snapshot snap = new Snapshot();
        Thread thread;
        volatile bool quit;

        Process proc;
        Job job;
        bool want, healthy;
        int unhealthyTicks, waitTicks, crashes, healthyTicks, steamTicks;
        volatile bool updating;
        DateTime nextCheck, askAgain;
        int failures;
        volatile bool offline;
        Release latest;

        public Engine(Settings s) { Settings = s; }

        public Snapshot Current { get { lock (gate) return (Snapshot)Copy(snap); } }
        static object Copy(Snapshot s)
        {
            Snapshot c = new Snapshot();
            foreach (System.Reflection.FieldInfo f in typeof(Snapshot).GetFields()) f.SetValue(c, f.GetValue(s));
            return c;
        }
        void Set(Action<Snapshot> a) { lock (gate) a(snap); }
        void State(DeckyState st, string detail) { Set(delegate(Snapshot s) { s.State = st; s.Detail = detail; }); }
        void Tell(string title, string text) { Log.Write(title + ": " + text); if (Notify != null) Notify(title, text); }

        public void Begin()
        {
            MoveFromHomebrew();
            want = File.Exists(Paths.DeckyExe);
            State(want ? DeckyState.Starting : DeckyState.NotInstalled, null);
            Set(delegate(Snapshot s) { s.Installed = Ver.Installed(); s.Staged = Settings.StagedVersion; s.Steam = Steam.State(); });
            nextCheck = DateTime.UtcNow.AddSeconds(want ? 20 : 0); // give Wi-Fi a moment after sign-in
            // Try again as soon as the network comes back instead of waiting out the timer.
            System.Net.NetworkInformation.NetworkChange.NetworkAddressChanged += delegate
            { if (offline) { offline = false; nextCheck = DateTime.UtcNow.AddSeconds(5); } };
            thread = new Thread(Loop);
            thread.IsBackground = true;
            thread.Start();
        }

        public void End()
        {
            quit = true;
            queue.Add(delegate { });
            if (thread != null) thread.Join(8000);
        }

        // Version 1.0 of the launcher kept Decky in homebrew\services.
        void MoveFromHomebrew()
        {
            string from = Paths.OldServices, to = Paths.Services;
            if (from == to || Settings.RunningVersion == null || File.Exists(Paths.DeckyExe)
                || !File.Exists(Path.Combine(from, "PluginLoader.exe"))) return;
            try
            {
                Steam.PrepareDeckyFolder();
                // The program goes last: until it has moved, the next start tries again.
                foreach (string f in new string[] { ".loader.version", "PluginLoader.exe.bak", "PluginLoader.exe" })
                    if (File.Exists(Path.Combine(from, f))) Files.Replace(Path.Combine(from, f), Path.Combine(to, f));
                try { Directory.Delete(from, false); } catch { } // only goes if it's empty
                Log.Write("Moved Decky from " + from + " to " + to);
            }
            catch (Exception e) { Log.Write("Could not move Decky to the Steam folder: " + e.Message); }
        }

        // ---- requests from the window ----
        public void Start() { queue.Add(delegate { want = true; waitTicks = 0; crashes = 0; }); }
        public void Stop() { queue.Add(delegate { want = false; KillDecky(); State(DeckyState.Stopped, null); }); }
        public void Restart() { queue.Add(delegate { KillDecky(); want = true; waitTicks = 0; crashes = 0; }); }
        public void Check() { BeginUpdate(false, true); }
        public void InstallLatest() { BeginUpdate(true, true); }
        public void Download() { Answered(); BeginUpdate(true, true); }
        public void Later() { askAgain = DateTime.UtcNow.AddHours(24); Answered(); }
        public void Skip(string version) { Settings.SkipVersion = version; Settings.Save(); Answered(); }
        void Answered() { Set(delegate(Snapshot s) { s.Ask = null; }); }
        public void ChannelChanged()
        {
            queue.Add(delegate
            {
                DropStaged();
                Set(delegate(Snapshot s) { s.Latest = null; s.Ask = null; });
                Check();
            });
        }

        // Runs something with Decky closed, then starts it again. Waits, and passes errors back to the caller.
        public void WhileStopped(Action a)
        {
            Exception error = null;
            using (ManualResetEvent done = new ManualResetEvent(false))
            {
                queue.Add(delegate
                {
                    try { KillDecky(); a(); }
                    catch (Exception e) { error = e; }
                    finally
                    {
                        waitTicks = 0;
                        if (want) State(DeckyState.Starting, null);
                        done.Set();
                    }
                });
                done.WaitOne();
            }
            if (error != null) throw new Exception(error.Message, error);
        }

        public void TakeOver()
        {
            queue.Add(delegate
            {
                foreach (string n in new string[] { "PluginLoader", "PluginLoader_noconsole" })
                    foreach (Process p in Process.GetProcessesByName(n))
                        using (p) { try { p.Kill(); p.WaitForExit(5000); } catch (Exception e) { Log.Write("Could not stop " + n + ": " + e.Message); } }
                waitTicks = 0; want = true;
            });
        }

        public void Uninstall(Action done)
        {
            queue.Add(delegate
            {
                want = false;
                KillDecky();
                DropStaged();
                foreach (string f in new string[] { Paths.DeckyExe, Paths.DeckyBackup, Paths.DeckyNew, Paths.VersionFile })
                    try { File.Delete(f); } catch (Exception e) { Log.Write("Could not delete " + f + ": " + e.Message); }
                try { Directory.Delete(Paths.Services, false); } catch { } // only goes if it's empty
                if (Settings.CreatedSteamFlag)
                {
                    try { if (Steam.FlagPath != null) File.Delete(Steam.FlagPath); Settings.CreatedSteamFlag = false; } catch { }
                }
                Settings.Trial = false; Settings.BackupVersion = null; Settings.SkipVersion = null;
                Settings.Save();
                Set(delegate(Snapshot s) { s.Installed = Ver.Installed(); });
                State(DeckyState.NotInstalled, null);
                if (done != null) done();
            });
        }

        // ---- worker ----
        void Loop()
        {
            while (!quit)
            {
                try
                {
                    Action a;
                    if (queue.TryTake(out a, TickMs)) a(); else Tick();
                }
                catch (Exception e)
                {
                    Log.Write("Unexpected: " + e);
                    State(DeckyState.Failed, e.Message);
                }
            }
            KillDecky();
        }

        void Tick()
        {
            if (SessionEnding) return; // Windows is closing everything; that isn't a crash
            if (proc != null)
            {
                if (proc.HasExited) OnExit(proc.ExitCode);
                else if (!healthy) Probe();
                else if (++healthyTicks == 600) crashes = 0;
            }
            else if (want)
            {
                if (waitTicks > 0) waitTicks--;
                else Launch();
            }

            if (--steamTicks <= 0)
            {
                steamTicks = 5;
                SteamState st = Steam.State();
                Set(delegate(Snapshot s) { s.Steam = st; });
                // Swapping versions reloads Steam's interface, so a download waits here until Steam is closed.
                if (Settings.StagedVersion != null && proc != null && healthy && !Steam.Running)
                {
                    KillDecky();
                    waitTicks = 0;
                }
            }
            if (DateTime.UtcNow >= nextCheck) BeginUpdate(false, false);
        }

        void Launch()
        {
            if (!File.Exists(Paths.DeckyExe) && Settings.StagedVersion == null)
            {
                want = false;
                Set(delegate(Snapshot s) { s.Installed = null; });
                State(DeckyState.NotInstalled, null);
                return;
            }
            bool other = Win.Running("PluginLoader", "PluginLoader_noconsole");
            Set(delegate(Snapshot s) { s.OtherDecky = other; });
            if (other || Win.PortInUse(DeckyPort))
            {
                State(DeckyState.Blocked, other
                    ? "Decky was already started by something else."
                    : "Another program is using port " + DeckyPort + ", which Decky needs.");
                waitTicks = 2;
                return;
            }
            if (File.Exists(Paths.DeckyNew))
            {
                // Finished in-app download that never got its restart, or a partial one to throw away.
                if (Settings.RunningVersion != null && Ver.Installed() != Settings.RunningVersion) ApplyInAppUpdate();
                else File.Delete(Paths.DeckyNew);
            }
            if (Settings.StagedVersion != null) ApplyStaged();
            if (!File.Exists(Paths.DeckyExe)) { want = false; State(DeckyState.Failed, "Decky couldn't be put in place. The launcher log says why."); return; }
            if (Settings.RunningVersion != Ver.Installed()) { Settings.RunningVersion = Ver.Installed(); Settings.Save(); }

            CleanTmp();
            ProcessStartInfo i = new ProcessStartInfo(Paths.DeckyExe);
            i.WorkingDirectory = Paths.Services; // Decky's updater writes to the current folder
            i.UseShellExecute = false;
            i.CreateNoWindow = true;
            i.RedirectStandardOutput = true;
            i.RedirectStandardError = true;
            i.StandardOutputEncoding = System.Text.Encoding.UTF8;
            i.StandardErrorEncoding = System.Text.Encoding.UTF8;
            i.EnvironmentVariables["PYTHONUTF8"] = "1";
            // Decky unpacks itself on every start. Keeping that in our folder lets us clear leftovers.
            i.EnvironmentVariables["TMP"] = Paths.Tmp;
            i.EnvironmentVariables["TEMP"] = Paths.Tmp;

            healthy = false; unhealthyTicks = 0; healthyTicks = 0;
            State(DeckyState.Starting, null);
            Set(delegate(Snapshot s) { s.Installed = Ver.Installed(); });
            try
            {
                proc = Process.Start(i);
                job = new Job(proc);
            }
            catch (Exception e)
            {
                Log.Write("Could not start Decky: " + e.Message);
                proc = null;
                if (Settings.Trial && Rollback("it wouldn't open")) return;
                want = false;
                State(DeckyState.Failed, "Windows couldn't open Decky: " + e.Message);
                return;
            }
            Log.Write("Started Decky " + Ver.Installed());
            proc.OutputDataReceived += OnOutput;
            proc.ErrorDataReceived += OnOutput;
            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();
        }

        static void OnOutput(object o, DataReceivedEventArgs e) { if (e.Data != null) Log.Decky(e.Data); }

        void Probe()
        {
            try
            {
                Win.Get("http://127.0.0.1:" + DeckyPort + "/auth/token", 1000);
                healthy = true;
                State(DeckyState.Running, null);
                if (Settings.Trial)
                {
                    Settings.Trial = false;
                    Settings.SkipVersion = null;
                    Settings.Save();
                    Tell("Decky updated", "Now running " + Ver.Installed() + ".");
                }
                return;
            }
            catch { }
            if (++unhealthyTicks < StartupTicks) return;
            if (Settings.Trial)
            {
                KillDecky();
                if (Rollback("it didn't finish starting")) return;
            }
            State(DeckyState.Starting, "This is taking longer than usual. The log may say why.");
        }

        void OnExit(int code)
        {
            bool wasHealthy = healthy;
            KillDecky(); // clears helpers that would keep the exe locked
            Log.Write("Decky exited with code " + code);

            if (code == RestartCode && wasHealthy)
            {
                if (File.Exists(Paths.DeckyNew)) ApplyInAppUpdate();
                waitTicks = 0;
                State(DeckyState.Starting, null);
                return;
            }
            if (Settings.Trial && !wasHealthy && Rollback("it closed while starting")) return;
            if (code == 0)
            {
                want = false;
                State(DeckyState.Stopped, "Decky shut itself down. It does this when Steam's interface keeps crashing.");
                return;
            }
            if (crashes >= BackoffTicks.Length)
            {
                want = false;
                State(DeckyState.Failed, "Decky keeps closing, so the launcher stopped retrying. The log may say why.");
                Tell("Decky stopped", "It kept closing right after starting.");
                return;
            }
            waitTicks = BackoffTicks[crashes++];
            State(DeckyState.Starting, "Decky closed unexpectedly. Trying again shortly.");
        }

        void KillDecky()
        {
            if (proc == null) return;
            if (job != null) { job.Kill(); job.Dispose(); job = null; }
            proc.Dispose();
            proc = null;
            healthy = false;
        }

        static void CleanTmp()
        {
            Directory.CreateDirectory(Paths.Tmp);
            foreach (string d in Directory.GetDirectories(Paths.Tmp, "_MEI*"))
                try { Directory.Delete(d, true); } catch { }
        }

        // ---- versions ----
        void ApplyStaged()
        {
            string v = Settings.StagedVersion;
            bool ok = File.Exists(Paths.Staged) && Files.IsExe(Paths.Staged);
            try { if (ok) SwapIn(Paths.Staged, v, Ver.Installed()); }
            catch (Exception e) { Log.Write("Update to " + v + " not applied: " + e.Message); }
            DropStaged();
        }

        // Decky downloaded an update from its own settings page and asked to be restarted.
        void ApplyInAppUpdate()
        {
            string version = Ver.Installed(); // Decky has already written the new number
            string src = Paths.DeckyNew;
            try
            {
                if (Files.IsZip(src)) // test builds arrive zipped
                {
                    string exe = src + ".exe";
                    using (ZipArchive z = ZipFile.OpenRead(src))
                    {
                        ZipArchiveEntry e = z.GetEntry("PluginLoader.exe");
                        if (e == null) throw new Exception("no PluginLoader.exe inside");
                        using (Stream i = e.Open()) using (FileStream o = File.Create(exe)) i.CopyTo(o);
                    }
                    File.Delete(src);
                    src = exe;
                }
                if (!Files.IsExe(src)) throw new Exception("not a program");
                SwapIn(src, version, Settings.RunningVersion);
            }
            catch (Exception e)
            {
                Log.Write("In-app update not applied: " + e.Message);
                WriteVersion(Settings.RunningVersion);
            }
            finally { try { File.Delete(src); File.Delete(Paths.DeckyNew); } catch { } }
        }

                void SwapIn(string src, string version, string oldVersion)
        {
            Directory.CreateDirectory(Paths.Services);
            bool had = File.Exists(Paths.DeckyExe);
            // If the current one never started, the existing backup is the better one to keep.
            bool keepBackup = had && Settings.Trial && File.Exists(Paths.DeckyBackup);
            if (had && !keepBackup)
            {
                Files.Replace(Paths.DeckyExe, Paths.DeckyBackup);
                Settings.BackupVersion = oldVersion;
            }
            try { Files.Replace(src, Paths.DeckyExe); }
            catch
            {
                if (had && !keepBackup) Files.Replace(Paths.DeckyBackup, Paths.DeckyExe);
                throw;
            }
            WriteVersion(version);
            Settings.Trial = had;
            Settings.Save();
            Log.Write("Installed " + version + (had ? " over " + oldVersion : ""));
        }

        bool Rollback(string why)
        {
            string bad = Ver.Installed();
            Settings.Trial = false;
            if (!File.Exists(Paths.DeckyBackup)) { Settings.Save(); return false; }
            Files.Replace(Paths.DeckyBackup, Paths.DeckyExe);
            WriteVersion(Settings.BackupVersion);
            Settings.SkipVersion = bad;
            Settings.Save();
            waitTicks = 0; want = true;
            Tell("Went back to Decky " + Settings.BackupVersion, bad + " was undone because " + why + ".");
            return true;
        }

        void WriteVersion(string v)
        {
            Settings.RunningVersion = v;
            Settings.Save();
            File.WriteAllText(Paths.VersionFile, v ?? "unknown");
            Set(delegate(Snapshot s) { s.Installed = v ?? "unknown"; });
        }

        void DropStaged()
        {
            Settings.StagedVersion = null;
            Settings.Save();
            try { File.Delete(Paths.Staged); } catch { }
            Set(delegate(Snapshot s) { s.Staged = null; });
        }

        // Without download it only looks, and asks the user if there is something newer.
        void BeginUpdate(bool download, bool asked)
        {
            if (updating) return;
            updating = true;
            nextCheck = DateTime.UtcNow.AddHours(6);
            Set(delegate(Snapshot s) { s.Busy = "Checking for updates\u2026"; s.UpdateError = null; });
            Thread t = new Thread(delegate() { Update(download, asked); });
            t.IsBackground = true;
            t.Start();
        }

        void Update(bool download, bool asked)
        {
            bool pre = Settings.PreRelease;
            try
            {
                latest = GitHub.Latest(pre);
                if (latest == null) throw new Exception("No Windows version of Decky is listed on GitHub.");
                failures = 0; offline = false;
                string installed = Ver.Installed();
                Release rel = latest;
                Set(delegate(Snapshot s) { s.Latest = rel.Version; s.Installed = installed; s.LastCheck = DateTime.Now; });

                bool newer = Ver.Compare(rel.Version, installed) > 0;
                bool pinned = installed != null && installed.StartsWith("PR-"); // a test build chosen inside Decky
                if (!download)
                {
                    bool mayAsk = asked || (Settings.AskUpdates && !pinned && rel.Version != Settings.SkipVersion && DateTime.UtcNow >= askAgain);
                    if (installed != null && newer && mayAsk && Settings.StagedVersion != rel.Version)
                        Set(delegate(Snapshot s) { s.Ask = rel.Version; });
                    return;
                }
                if (Settings.StagedVersion != rel.Version || !File.Exists(Paths.Staged))
                {
                    Settings.StagedVersion = null;
                    Set(delegate(Snapshot s) { s.Staged = null; s.Busy = "Downloading Decky " + rel.Version; s.Progress = 0; });
                    GitHub.Download(rel, Paths.Staged, delegate(int p) { Set(delegate(Snapshot s) { s.Progress = p; }); });
                    if (pre != Settings.PreRelease) { File.Delete(Paths.Staged); return; }
                    Settings.StagedVersion = rel.Version;
                    Settings.Save();
                    Set(delegate(Snapshot s) { s.Staged = rel.Version; });
                    if (installed != null && Steam.Running) Tell("Decky " + rel.Version + " is ready", "It installs when Steam is closed, or the next time Decky starts.");
                }
                if (installed == null) Restart(); // first install; updates wait for Steam to close
                else queue.Add(delegate { steamTicks = 0; });
            }
            catch (Exception e)
            {
                Log.Write("Update check failed: " + e.Message + (e.InnerException != null ? " (" + e.InnerException.Message + ")" : ""));
                failures++;
                offline = GitHub.Offline(e);
                DateTime at = GitHub.RetryAt(e, failures);
                nextCheck = at;
                Set(delegate(Snapshot s) { s.UpdateError = GitHub.Explain(e); s.Retry = at.ToLocalTime(); });
            }
            finally
            {
                Set(delegate(Snapshot s) { s.Busy = null; s.Progress = -1; });
                updating = false;
                if (pre != Settings.PreRelease) BeginUpdate(download, asked); // channel changed meanwhile
            }
        }
    }
}
