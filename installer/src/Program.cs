using System;
using System.Net;
using System.Threading;
using System.Windows.Forms;

namespace DiningDollars
{
    static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            ServicePointManager.Expect100Continue = false;
            // never show technical details: they could hold something he typed
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += delegate { MessageBox.Show("Something went wrong. Close this window and run the setup again.", LocalApp.Name, MessageBoxButtons.OK, MessageBoxIcon.Warning); };

            string mode = args.Length > 0 ? args[0].ToLowerInvariant() : "";
            if (mode == "/address") { Environment.ExitCode = LocalApp.ChangeAddress(args); return; }
            if (mode == "/serve") { LocalApp.Serve(); return; }
            if (mode == "/open") { LocalApp.Open(); return; }
            if (mode == "/uninstall") { LocalApp.Uninstall(); return; }
            bool first;
            using (new Mutex(true, "DiningDollarsSetup", out first))
            {
                if (!first) { MessageBox.Show("Dining Dollars Setup is already open.", LocalApp.Name, MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
                Application.Run(new Wizard());
            }
        }
    }
}
