// The Windows side: the Start menu app, starting with Windows, the address that points at this PC, and uninstalling.
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace DiningDollars
{
    // Message is safe to show.
    public class WindowsException : Exception { public WindowsException(string message) : base(message) { } }

    public static class LocalApp
    {
        public const string Name = "Dining Dollars", DefaultAddress = "diningdollars.com";
        public const string NoPermissionAddress = "localhost:47840"; // works without Windows' permission, but isn't as nice to type
        public static string Copy = ""; // the tests install a second copy beside a real one
        static string App { get { return Name + Copy; } }
        static string UninstallKey { get { return @"Software\Microsoft\Windows\CurrentVersion\Uninstall\DiningDollars" + Copy; } }
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        static string ServingName { get { return @"Local\DiningDollarsServing" + Copy; } }
        static string StopName { get { return @"Local\DiningDollarsStop" + Copy; } }

        static string Folder { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", App); } }
        static string Exe { get { return Path.Combine(Folder, "DiningDollars.exe"); } }
        static string AddressFile { get { return Path.Combine(Folder, "address.txt"); } }
        static string StartMenuLink { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), App + ".lnk"); } }
        static string DesktopLink { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), App + ".lnk"); } }
        static string Me { get { return Assembly.GetExecutingAssembly().Location; } }

        // ---------- installing ----------

        // For a site on Cloudflare. If this PC had its own before, that one goes.
        public static void InstallWeb(string address, bool desktop)
        {
            if (LocalData.Load() != null) { SetAddress(null); StopServing(); LocalData.Delete(); }
            Install("https://" + address + "/", desktop);
        }

        public static readonly string[] HereSteps = { "Saving on this PC", "Pointing the address at this PC (Windows asks for permission)", "Adding Dining Dollars to your Start menu", "Starting it, now and with Windows" };

        // For a site on this PC only.
        public static void InstallHere(LocalData data, bool desktop, Action<int> progress)
        {
            progress(0);
            StopServing();
            data.Save();
            progress(1);
            if (data.Address != NoPermissionAddress) SetAddress(data.Address);
            progress(2);
            Install("http://" + data.Address + "/", desktop);
            progress(3);
            StartServing(data.Address);
        }

        // The Start menu app for a site at url: https for his website, http for this PC's own.
        static void Install(string url, bool desktop)
        {
            StopServing();
            Directory.CreateDirectory(Folder);
            if (!string.Equals(Path.GetFullPath(Me), Path.GetFullPath(Exe), StringComparison.OrdinalIgnoreCase)) File.WriteAllBytes(Exe, File.ReadAllBytes(Me));
            File.WriteAllText(AddressFile, url);
            MakeLink(StartMenuLink);
            if (desktop) MakeLink(DesktopLink);
            using (var key = Registry.CurrentUser.CreateSubKey(UninstallKey))
            {
                key.SetValue("DisplayName", App);
                key.SetValue("DisplayIcon", Exe);
                key.SetValue("DisplayVersion", Assembly.GetExecutingAssembly().GetName().Version.ToString(3));
                key.SetValue("Publisher", Name);
                key.SetValue("InstallLocation", Folder);
                key.SetValue("UninstallString", "\"" + Exe + "\" /uninstall");
                key.SetValue("ModifyPath", "\"" + Exe + "\" /setup");
                key.SetValue("NoRepair", 1);
                key.SetValue("EstimatedSize", (int)(new FileInfo(Exe).Length / 1024));
            }
            using (var key = Registry.CurrentUser.CreateSubKey(RunKey))
                if (url.StartsWith("http://")) key.SetValue(App, "\"" + Exe + "\" /serve"); else key.DeleteValue(App, false);
        }

        // Starts this PC's own site and waits until it answers.
        public static void StartServing(string address)
        {
            Process.Start(new ProcessStartInfo(Exe, "/serve") { UseShellExecute = false });
            for (int i = 0; i < 40; i++) { if (Answers(address)) return; Thread.Sleep(250); }
            throw new WindowsException("Dining Dollars didn't start. Another program on this PC may be using web port 80. Close it and click Try again.");
        }

        static bool Answers(string address)
        {
            try
            {
                var request = WebRequest.CreateHttp("http://" + address + "/api/state");
                request.Timeout = 2000;
                request.Proxy = null;
                using (var response = (HttpWebResponse)request.GetResponse()) return response.StatusCode == HttpStatusCode.OK;
            }
            catch (WebException) { return false; }
        }

        static void MakeLink(string path)
        {
            object shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
            object link = Call(shell, BindingFlags.InvokeMethod, "CreateShortcut", path);
            Call(link, BindingFlags.SetProperty, "TargetPath", Exe);
            Call(link, BindingFlags.SetProperty, "Arguments", "/open");
            Call(link, BindingFlags.SetProperty, "WorkingDirectory", Folder);
            Call(link, BindingFlags.SetProperty, "Description", "Your dining dollars balance");
            Call(link, BindingFlags.InvokeMethod, "Save");
        }
        static object Call(object on, BindingFlags how, string name, params object[] args) { return on.GetType().InvokeMember(name, how, null, on, args); }

        // ---------- the address on this PC (needs Windows' permission, asked for once) ----------

        const string Tag = "# Dining Dollars";
        static string HostsFile { get { return Path.Combine(Environment.SystemDirectory, @"drivers\etc\hosts"); } }

        // A full name like diningdollars.com. Not the school's own sites: signing in to them has to keep working.
        public static bool IsLocalName(string name)
        {
            return name.Length <= 100 && name.Split('.').Length >= 2 && name.Split('.').All(Setup.IsAddressName) && Regex.IsMatch(name, "[a-z]$")
                && !Regex.IsMatch(name, @"(^|\.)(touchnet\.net|benedictine\.edu|microsoft\.com|windowsupdate\.com|google\.com)$");
        }

        // The hosts file with our lines for name, or without them when name is null. Everything else stays as it was.
        public static string EditHosts(string text, string name)
        {
            string newLine = text.Contains("\n") && !text.Contains("\r\n") ? "\n" : "\r\n";
            var lines = text.Replace("\r\n", "\n").Split('\n').Where(l => !l.TrimEnd().EndsWith(Tag)).ToList();
            if (name != null)
            {
                while (lines.Count > 0 && lines[lines.Count - 1].Trim() == "") lines.RemoveAt(lines.Count - 1);
                lines.Add("127.0.0.1 " + name + " " + Tag);
                lines.Add("::1 " + name + " " + Tag);
                lines.Add("");
            }
            return string.Join(newLine, lines);
        }

        // Asks Windows for permission, then points name at this PC. name null: takes it all back.
        public static void SetAddress(string name)
        {
            string old = AddressInHosts();
            if (old == name) return;
            string sid = WindowsIdentity.GetCurrent().User.Value;
            try
            {
                using (var helper = Process.Start(new ProcessStartInfo(Me, "/address " + (name ?? "-") + " " + (old ?? "-") + " " + sid) { Verb = "runas", UseShellExecute = true }))
                {
                    helper.WaitForExit();
                    if (helper.ExitCode != 0) throw new WindowsException("Windows didn't let Setup change this PC's address list. Antivirus software may be protecting it.");
                }
            }
            catch (Win32Exception) { throw new WindowsException("Windows needs your permission for this. Click Try again, then Yes."); }
        }

        static string AddressInHosts()
        {
            try
            {
                string line = File.ReadAllLines(HostsFile, Encoding.Default).FirstOrDefault(l => l.TrimEnd().EndsWith(Tag));
                return line == null ? null : line.Split(' ')[1];
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }

        // The part that runs with Windows' permission: "/address <new or -> <old or -> <his Windows ID>". It checks its input again.
        public static int ChangeAddress(string[] args)
        {
            if (args.Length != 4 || !Regex.IsMatch(args[3], "^S-1-[0-9-]+$")) return 2;
            string name = args[1] == "-" ? null : args[1], old = args[2] == "-" ? null : args[2];
            if ((name != null && !IsLocalName(name)) || (old != null && !IsLocalName(old))) return 2;
            try
            {
                string before = File.Exists(HostsFile) ? File.ReadAllText(HostsFile, Encoding.Default) : "", after = EditHosts(before, name);
                if (after != before)
                {
                    if (File.Exists(HostsFile)) File.SetAttributes(HostsFile, File.GetAttributes(HostsFile) & ~FileAttributes.ReadOnly);
                    File.WriteAllText(HostsFile, after, Encoding.Default);
                }
                // lets his Windows account, and only his, answer at that address
                if (old != null) Netsh("delete urlacl url=http://" + old + ":80/");
                if (name != null) { Netsh("delete urlacl url=http://" + name + ":80/"); if (Netsh("add urlacl url=http://" + name + ":80/ sddl=D:(A;;GX;;;" + args[3] + ")") != 0) return 4; }
                return 0;
            }
            catch (IOException) { return 3; }
            catch (UnauthorizedAccessException) { return 3; }
        }

        static int Netsh(string command)
        {
            using (var p = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "netsh.exe"), "http " + command) { UseShellExecute = false, CreateNoWindow = true }))
            { p.WaitForExit(); return p.ExitCode; }
        }

        // ---------- running ----------

        // "/serve": the site itself, started with Windows. A small icon by the clock shows it's on.
        public static void Serve()
        {
            bool first;
            using (var serving = new Mutex(true, ServingName, out first))
            using (var stop = new EventWaitHandle(false, EventResetMode.ManualReset, StopName))
            {
                var data = LocalData.Load();
                if (!first || data == null) return;
                using (var site = new LocalSite(data, LocalBrowser.Read))
                using (var menu = new ContextMenuStrip())
                using (var icon = new NotifyIcon { Text = Name, Icon = new System.Drawing.Icon(new MemoryStream(Setup.ResourceBytes("app.ico")), SystemInformation.SmallIconSize), ContextMenuStrip = menu })
                {
                    try { site.Start(); } catch (HttpListenerException) { return; }
                    menu.Items.Add("Open Dining Dollars", null, delegate { OpenWindow("http://" + data.Address + "/"); });
                    menu.Items.Add("Turn off until I sign in again", null, delegate { Application.Exit(); });
                    icon.DoubleClick += delegate { OpenWindow("http://" + data.Address + "/"); };
                    icon.Visible = true;
                    var waiting = new System.Windows.Forms.Timer { Interval = 500, Enabled = true };
                    waiting.Tick += delegate { if (stop.WaitOne(0)) Application.Exit(); };
                    Application.Run();
                    waiting.Dispose();
                    icon.Visible = false;
                }
                serving.ReleaseMutex();
            }
        }

        // Asks the running site to stop, so its files can be replaced or removed.
        public static void StopServing()
        {
            EventWaitHandle stop;
            if (!EventWaitHandle.TryOpenExisting(StopName, out stop)) return;
            using (stop) stop.Set();
            for (int i = 0; i < 40; i++)
            {
                Mutex serving;
                if (!Mutex.TryOpenExisting(ServingName, out serving)) return;
                serving.Dispose();
                Thread.Sleep(250);
            }
        }

        // "/open": the Start menu app.
        public static void Open()
        {
            string url = File.Exists(AddressFile) ? File.ReadAllText(AddressFile).Trim() : "";
            if (!url.Contains("://")) url = "https://" + url; // written by version 1.0
            Uri site;
            if (!Uri.TryCreate(url, UriKind.Absolute, out site) || site.Host == "") { Application.Run(new Wizard()); return; }
            if (site.Scheme == "http" && !Answers(site.Authority))
                try { StartServing(site.Authority); }
                catch (WindowsException e) { MessageBox.Show(e.Message.Replace("click Try again", "open Dining Dollars again"), Name, MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
            OpenWindow(site.AbsoluteUri);
        }

        static void OpenWindow(string url)
        {
            string browser = LocalBrowser.FindBrowser();
            if (browser == null) OpenLink(url);
            else Process.Start(new ProcessStartInfo(browser, "--app=" + url) { UseShellExecute = false });
        }

        public static void OpenLink(string url)
        {
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
            catch (Exception) { MessageBox.Show("Open this address in your browser:\n\n" + url, Name, MessageBoxButtons.OK, MessageBoxIcon.Information); }
        }

        // ---------- uninstalling ----------

        public static void Uninstall()
        {
            const string title = "Uninstall Dining Dollars";
            bool here = LocalData.Load() != null;
            string question = here
                ? "Remove Dining Dollars from this PC?\n\nThis deletes your balance history and the saved school login, and Windows will ask for permission to remove the address."
                : "Remove the Dining Dollars app from this PC?\n\nYour website stays online, and your balance history stays in your Cloudflare account.";
            if (MessageBox.Show(question, title, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            while (true)
                try { Remove(); break; }
                catch (WindowsException)
                {
                    if (MessageBox.Show("Windows needs your permission to remove the address. Nothing was removed yet.", title, MessageBoxButtons.RetryCancel, MessageBoxIcon.Warning) != DialogResult.Retry) return;
                }
            if (here) { MessageBox.Show("Dining Dollars was removed from this PC.", title, MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
            var answer = MessageBox.Show("Dining Dollars was removed from this PC.\n\nDo you want to delete the website too? Yes opens its page in Cloudflare: choose Settings, then Delete.",
                title, MessageBoxButtons.YesNo, MessageBoxIcon.Information, MessageBoxDefaultButton.Button2);
            if (answer == DialogResult.Yes) OpenLink("https://dash.cloudflare.com/?to=/:account/workers/services/view/dining-dollars/production/settings");
        }

        public static void Remove()
        {
            SetAddress(null); // first: it's the only part that can be refused
            StopServing();
            foreach (string file in new[] { StartMenuLink, DesktopLink, AddressFile }) try { File.Delete(file); } catch (Exception) { }
            using (var key = Registry.CurrentUser.CreateSubKey(RunKey)) key.DeleteValue(App, false);
            Registry.CurrentUser.DeleteSubKey(UninstallKey, false);
            LocalData.Delete();
            // a running program can't delete itself: a hidden command does it a moment later. Only these two names, never a whole tree.
            Process.Start(new ProcessStartInfo("cmd.exe", "/c ping -n 3 127.0.0.1 >nul & del /q \"" + Exe + "\" & rmdir \"" + Folder + "\"")
            { CreateNoWindow = true, UseShellExecute = false, WorkingDirectory = Path.GetTempPath() });
        }
    }
}
