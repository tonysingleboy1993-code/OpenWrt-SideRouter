using System;
using System.Diagnostics;
using System.Threading;
using System.Windows.Forms;

namespace OpenWrtSideRouter
{
    static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            bool selfTest = false;
            bool preview = false;
            bool uninstall = false;
            string screenshotPath = null;

            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                if (string.Equals(a, "--self-test", StringComparison.OrdinalIgnoreCase))
                {
                    selfTest = true;
                }
                else if (string.Equals(a, "--preview", StringComparison.OrdinalIgnoreCase))
                {
                    preview = true;
                }
                else if (string.Equals(a, "--uninstall", StringComparison.OrdinalIgnoreCase))
                {
                    uninstall = true;
                }
                else if (string.Equals(a, "--screenshot", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                {
                    screenshotPath = args[i + 1];
                    i++;
                }
            }

            if (selfTest)
            {
                return SelfTest.RunAll();
            }

            if (uninstall)
            {
                string summary;
                bool ok = HyperVProvisioner.UninstallEnvironment(delegate(string m) { Console.WriteLine(m); }, out summary);
                Console.WriteLine(summary);
                return ok ? 0 : 1;
            }

            // Preview and screenshot modes never elevate or mutate live network state.
            bool readOnlyVisualMode = preview || !string.IsNullOrEmpty(screenshotPath);
            if (!readOnlyVisualMode && !NetworkEngine.IsElevated())
            {
                try
                {
                    ProcessStartInfo psi = new ProcessStartInfo();
                    psi.FileName = Application.ExecutablePath;
                    psi.Verb = "runas";
                    psi.UseShellExecute = true;
                    Process.Start(psi);
                    return 0;
                }
                catch
                {
                    MessageBox.Show(
                        "OpenWrt Side-Router requires Administrator privileges to manage Hyper-V and Windows network routing.",
                        "Elevation Required",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Warning);
                    return 1;
                }
            }

            bool createdNew = true;
            Mutex mutex = null;
            if (!readOnlyVisualMode)
            {
                mutex = new Mutex(true, "Local\\OpenWrtSideRouter_SingleInstance", out createdNew);
                if (!createdNew)
                {
                    MessageBox.Show(
                        "OpenWrt Side-Router is already running.",
                        "OpenWrt Side-Router",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Information);
                    return 0;
                }
            }

            try
            {
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new MainForm(readOnlyVisualMode, screenshotPath));
                return 0;
            }
            finally
            {
                if (mutex != null && createdNew)
                {
                    try { mutex.ReleaseMutex(); } catch { }
                    mutex.Dispose();
                }
            }
        }
    }
}
