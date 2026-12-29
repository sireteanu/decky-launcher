using System;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("Decky Launcher")]
[assembly: AssemblyProduct("Decky Launcher")]
[assembly: AssemblyDescription("Installs, starts and updates Decky Loader on Windows")]
[assembly: AssemblyVersion("1.3.0.0")]
[assembly: AssemblyFileVersion("1.3.0.0")]
[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8", FrameworkDisplayName = ".NET Framework 4.8")]

namespace DeckyLauncher
{
    static class Program
    {
        const string Name = "DeckyLauncher.6f1f";

        [STAThread]
        static void Main(string[] args)
        {
            // Runs elevated, does this one thing and exits.
            if (args.Length > 0 && args[0] == "--create-steam-flag")
            {
                if (Steam.FlagPath != null) File.WriteAllText(Steam.FlagPath, "");
                return;
            }

            if (args.Length > 1 && args[0] == "--prepare-folder")
            {
                Steam.PrepareElevated(args[1]);
                return;
            }

            bool mine;
            using (Mutex single = new Mutex(false, @"Local\" + Name))
            using (EventWaitHandle show = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\" + Name + ".show"))
            using (EventWaitHandle replace = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\" + Name + ".replace"))
            {
                // After updating itself, the old launcher is still closing: wait for it.
                bool updated = Array.IndexOf(args, "--updated") >= 0;
                mine = Take(single, updated ? 30000 : 0);
                if (!mine)
                {
                    // A newer launcher takes over from the one that is running; otherwise just show that one.
                    if (!NewerThanInstalled()) { show.Set(); return; }
                    replace.Set();
                    if (!Take(single, 20000)) { MessageBox.Show("Quit the running Decky Launcher from the tray, then try again.", "Decky Launcher"); return; }
                }
                try
                {
                    if (File.Exists(Paths.InstalledLauncher) && NewerThanInstalled())
                    {
                        try { Startup.CopySelf(); } catch (Exception e) { Log.Write("Could not update the installed launcher: " + e.Message); }
                    }
                    Application.EnableVisualStyles();
                    Application.SetCompatibleTextRenderingDefault(false);
                    Engine engine = new Engine(Settings.Load());
                    SystemEvents.SessionEnding += delegate { engine.SessionEnding = true; };
                    bool hidden = Array.IndexOf(args, "--tray") >= 0;
                    SelfUpdater self = new SelfUpdater(engine.Settings);
#if TEST
                    // Only in test builds: take updates from a local server, without asking.
                    SelfUpdater.Api = SelfUpdater.Prefix = Environment.GetEnvironmentVariable("DL_TEST_URL");
#endif
                    PluginManager plugins = new PluginManager(engine);
                    MainForm form = new MainForm(engine, plugins, self, hidden);
                    engine.Begin();
                    plugins.Begin();
                    self.Begin();
#if TEST
                    form.TestUpdate();
#endif

                    Thread listen = new Thread(delegate()
                    {
                        while (true)
                        {
                            if (WaitHandle.WaitAny(new WaitHandle[] { show, replace }) == 0) form.ShowFromOtherThread();
                            else { form.QuitFromOtherThread(); return; }
                        }
                    });
                    listen.IsBackground = true;
                    listen.Start();

                    Application.Run(form);
                    engine.End();
                }
                finally { single.ReleaseMutex(); }
            }
        }

        static bool Take(Mutex m, int ms)
        {
            try { return m.WaitOne(ms); } catch (AbandonedMutexException) { return true; }
        }

        static bool NewerThanInstalled()
        {
            try
            {
                if (!File.Exists(Paths.InstalledLauncher)) return false;
                return Assembly.GetExecutingAssembly().GetName().Version > AssemblyName.GetAssemblyName(Paths.InstalledLauncher).Version;
            }
            catch { return false; }
        }
    }
}
