// Everything that talks to Windows or Steam directly.
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32;

namespace DeckyLauncher
{
    // Ties Decky, its helper processes and its plugins to the launcher, so none are left behind.
    class Job : IDisposable
    {
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr CreateJobObject(IntPtr attrs, string name);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool SetInformationJobObject(IntPtr job, int cls, ref ExtendedLimits info, int len);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool TerminateJobObject(IntPtr job, uint code);
        [DllImport("kernel32.dll")]
        static extern bool CloseHandle(IntPtr h);

        [StructLayout(LayoutKind.Sequential)]
        struct BasicLimits
        {
            public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
            public uint LimitFlags;
            public UIntPtr MinimumWorkingSetSize, MaximumWorkingSetSize;
            public uint ActiveProcessLimit;
            public UIntPtr Affinity;
            public uint PriorityClass, SchedulingClass;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct IoCounters { public ulong A, B, C, D, E, F; }
        [StructLayout(LayoutKind.Sequential)]
        struct ExtendedLimits
        {
            public BasicLimits Basic;
            public IoCounters Io;
            public UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
        }

        IntPtr handle = IntPtr.Zero;
        Process process;

        public Job(Process p)
        {
            process = p;
            if (!Win.IsWindows) return;
            handle = CreateJobObject(IntPtr.Zero, null);
            ExtendedLimits lim = new ExtendedLimits();
            lim.Basic.LimitFlags = 0x2000; // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
            if (!SetInformationJobObject(handle, 9, ref lim, Marshal.SizeOf(typeof(ExtendedLimits)))
                || !AssignProcessToJobObject(handle, p.Handle))
                Log.Write("Job object setup failed: " + new Win32Exception(Marshal.GetLastWin32Error()).Message);
        }

        public void Kill()
        {
            if (handle != IntPtr.Zero) TerminateJobObject(handle, 1);
            try { if (!process.HasExited) process.Kill(); } catch { }
            try { process.WaitForExit(5000); } catch { }
        }

        public void Dispose()
        {
            if (handle != IntPtr.Zero) { CloseHandle(handle); handle = IntPtr.Zero; }
        }
    }

    static class Win
    {
        public static readonly bool IsWindows = Environment.OSVersion.Platform == PlatformID.Win32NT;

        public static bool Running(params string[] names)
        {
            int session = Process.GetCurrentProcess().SessionId;
            foreach (string n in names)
                foreach (Process p in Process.GetProcessesByName(n))
                    using (p) { try { if (p.SessionId == session) return true; } catch { } }
            return false;
        }

        [DllImport("shell32.dll")]
        static extern int SHQueryUserNotificationState(out int state);

        // True during a full-screen game, Big Picture or a presentation.
        public static bool FullScreenBusy()
        {
            if (!IsWindows) return false;
            int s;
            return SHQueryUserNotificationState(out s) == 0 && s >= 2 && s <= 4;
        }

        public static bool PortInUse(int port)
        {
            if (!IsWindows) // only for running the tests under Mono, which lists closed connections as listeners
                return Array.Exists(File.ReadAllLines("/proc/net/tcp"), delegate(string l) { return l.Contains(":" + port.ToString("X4") + " 00000000:0000 0A"); });
            foreach (IPEndPoint ep in IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners())
                if (ep.Port == port) return true;
            return false;
        }

        public static string Get(string url, int timeout)
        {
            HttpWebRequest r = (HttpWebRequest)WebRequest.Create(url);
            r.Proxy = null;
            r.Timeout = timeout;
            r.ReadWriteTimeout = timeout;
            r.KeepAlive = false;
            using (WebResponse resp = r.GetResponse())
            using (StreamReader sr = new StreamReader(resp.GetResponseStream()))
                return sr.ReadToEnd();
        }

        public static int Run(string exe, string args, bool elevated)
        {
            ProcessStartInfo i = new ProcessStartInfo(exe, args);
            i.WindowStyle = ProcessWindowStyle.Hidden;
            if (elevated) { i.UseShellExecute = true; i.Verb = "runas"; }
            else { i.UseShellExecute = false; i.CreateNoWindow = true; }
            try
            {
                using (Process p = Process.Start(i))
                {
                    if (!p.WaitForExit(elevated ? 120000 : 20000)) return -1;
                    return p.ExitCode;
                }
            }
            catch (Exception e) { Log.Write(exe + ": " + e.Message); return -1; } // includes a declined UAC prompt
        }

        public static void Open(string target)
        {
            try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }).Dispose(); }
            catch (Exception e) { Log.Write("Could not open " + target + ": " + e.Message); }
        }
    }

    enum SteamState { NotFound, FlagMissing, NotRunning, NeedsRestart, PortTaken, Ready }

    static class Steam
    {
        const string FlagName = ".cef-enable-remote-debugging";

        public static string TestFolder = null; // set by the tests

        public static string Folder
        {
            get
            {
                if (TestFolder != null) return TestFolder;
                string p = Reg(Registry.CurrentUser, @"Software\Valve\Steam", "SteamPath");
                if (p == null) p = Reg(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath");
                if (p == null) return null;
                p = p.Replace('/', '\\');
                return Directory.Exists(p) ? p : null;
            }
        }

        static string Reg(RegistryKey root, string key, string name)
        {
            try { using (RegistryKey k = root.OpenSubKey(key)) return k == null ? null : k.GetValue(name) as string; }
            catch { return null; }
        }

        public static string FlagPath { get { string f = Folder; return f == null ? null : Path.Combine(f, FlagName); } }
        public static bool Running { get { return Win.Running("steam"); } }

        public static SteamState State()
        {
            if (Folder == null) return SteamState.NotFound;
            if (!File.Exists(FlagPath)) return SteamState.FlagMissing;
            if (!Running) return SteamState.NotRunning;
            try
            {
                // This is the same address Decky connects to.
                return Win.Get("http://127.0.0.1:8080/json", 1500).Contains("webSocketDebuggerUrl")
                    ? SteamState.Ready : SteamState.PortTaken;
            }
            catch (WebException e) { return e.Response != null ? SteamState.PortTaken : SteamState.NeedsRestart; }
            catch { return SteamState.NeedsRestart; }
        }

        // Returns true when the file had to be created.
        public static bool EnableDebugging()
        {
            string flag = FlagPath;
            if (flag == null) throw new Exception("Steam wasn't found on this PC. Install it and start it once, then try again.");
            if (File.Exists(flag)) return false;
            try { File.WriteAllText(flag, ""); }
            catch (Exception)
            {
                Win.Run(System.Reflection.Assembly.GetExecutingAssembly().Location, "--create-steam-flag", true);
                if (!File.Exists(flag)) throw new Exception("Couldn't write to the Steam folder, so Decky can't connect to Steam.");
            }
            Log.Write("Created " + flag);
            return true;
        }

        // Steam normally lets every user write to its folder. If this PC doesn't, ask for admin once.
        public static void PrepareDeckyFolder()
        {
            string dir = Paths.Services;
            if (CanWrite(dir)) return;
            Win.Run(System.Reflection.Assembly.GetExecutingAssembly().Location,
                "--prepare-folder " + WindowsIdentity.GetCurrent().User.Value, true);
            if (!CanWrite(dir)) throw new Exception("Couldn't write to " + dir + ", so Decky can't be installed there.");
        }

        static bool CanWrite(string dir)
        {
            try
            {
                Directory.CreateDirectory(dir);
                string probe = Path.Combine(dir, ".write-test");
                File.WriteAllText(probe, "");
                File.Delete(probe);
                return true;
            }
            catch { return false; }
        }

        // Runs elevated: creates the folder and gives this one user access to it.
        public static void PrepareElevated(string sid)
        {
            SecurityIdentifier user = new SecurityIdentifier(sid); // throws on anything that isn't a SID
            if (Folder == null) return;
            DirectoryInfo d = Directory.CreateDirectory(Paths.Services);
            System.Security.AccessControl.DirectorySecurity acl = d.GetAccessControl();
            acl.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(user,
                System.Security.AccessControl.FileSystemRights.Modify,
                System.Security.AccessControl.InheritanceFlags.ContainerInherit | System.Security.AccessControl.InheritanceFlags.ObjectInherit,
                System.Security.AccessControl.PropagationFlags.None, System.Security.AccessControl.AccessControlType.Allow));
            d.SetAccessControl(acl);
        }

        public static void Restart()
        {
            string exe = Path.Combine(Folder, "steam.exe");
            Win.Run(exe, "-shutdown", false);
            for (int i = 0; i < 60 && Running; i++) System.Threading.Thread.Sleep(500);
            if (Running) throw new Exception("Steam didn't close. Close it yourself, then open it again.");
            Win.Open(exe);
        }
    }

    enum StartMode { Off, Task, RunKey }

    static class Startup
    {
        const string TaskName = "Decky Launcher";
        const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        static readonly string Schtasks = Path.Combine(Environment.SystemDirectory, "schtasks.exe");

        public static StartMode Current()
        {
            if (!Win.IsWindows) return StartMode.Off;
            if (Win.Run(Schtasks, "/Query /TN \"" + TaskName + "\"", false) == 0) return StartMode.Task;
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKeyPath))
                return k != null && k.GetValue(TaskName) != null ? StartMode.RunKey : StartMode.Off;
        }

        // Returns the mode that ended up active, which differs if the admin prompt was declined.
        public static StartMode Set(StartMode mode)
        {
            StartMode now = Current();
            if (mode != StartMode.Off) CopySelf();
            if (mode == StartMode.Task)
            {
                if (!CreateTask()) return now;
                SetRunKey(false);
            }
            else
            {
                if (now == StartMode.Task && !Schedule("/Delete /TN \"" + TaskName + "\" /F")) return now;
                SetRunKey(mode == StartMode.RunKey);
            }
            return Current();
        }

        // Startup must point at a copy that stays put, not at the Downloads folder.
        public static void CopySelf()
        {
            string me = System.Reflection.Assembly.GetExecutingAssembly().Location;
            if (string.Equals(me, Paths.InstalledLauncher, StringComparison.OrdinalIgnoreCase)) return;
            Directory.CreateDirectory(Paths.Data);
            File.Copy(me, Paths.InstalledLauncher, true);
        }

        static void SetRunKey(bool on)
        {
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(RunKeyPath))
            {
                if (on) k.SetValue(TaskName, "\"" + Paths.InstalledLauncher + "\" --tray");
                else k.DeleteValue(TaskName, false);
            }
        }

        // Windows usually wants admin rights to add a sign-in task, so fall back to a UAC prompt.
        static bool Schedule(string args)
        {
            return Win.Run(Schtasks, args, false) == 0 || Win.Run(Schtasks, args, true) == 0;
        }

        static bool CreateTask()
        {
            string file = Path.Combine(Paths.Data, "task.xml");
            File.WriteAllText(file, TaskXml(WindowsIdentity.GetCurrent().User.Value, Paths.InstalledLauncher), Encoding.Unicode);
            try { return Schedule("/Create /TN \"" + TaskName + "\" /XML \"" + file + "\" /F"); }
            finally { try { File.Delete(file); } catch { } }
        }

        // The defaults would stop the task on battery and after 3 days, and run it at low priority.
        public static string TaskXml(string sid, string exe)
        {
            return @"<?xml version=""1.0"" encoding=""UTF-16""?>
<Task version=""1.2"" xmlns=""http://schemas.microsoft.com/windows/2004/02/mit/task"">
  <RegistrationInfo><Description>Starts Decky Loader when you sign in.</Description></RegistrationInfo>
  <Triggers><LogonTrigger><Enabled>true</Enabled><UserId>" + sid + @"</UserId></LogonTrigger></Triggers>
  <Principals><Principal id=""Author""><UserId>" + sid + @"</UserId><LogonType>InteractiveToken</LogonType><RunLevel>LeastPrivilege</RunLevel></Principal></Principals>
  <Settings>
    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
    <Priority>5</Priority>
  </Settings>
  <Actions Context=""Author""><Exec><Command>" + SecurityElement.Escape(exe) + @"</Command><Arguments>--tray</Arguments></Exec></Actions>
</Task>";
        }
    }
}
