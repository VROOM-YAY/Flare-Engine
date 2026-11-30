using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace Flare
{
    /// <summary>Uninstall Flare Engine.exe. A program cannot delete its own file while it runs, so the copy in the
    /// install folder only relaunches itself from the temp folder; that copy does the work.</summary>
    sealed class UninstallForm : SetupWindow
    {
        Panel pAsk = Page(), pDone = Page();
        Label lblResult;
        FlareButton btnRemove, btnCancel, btnClose;
        readonly string dir;

        public UninstallForm(string dir) : base("Uninstall " + App.Name, "Uninstall")
        {
            this.dir = dir;
            Para(pAsk, "Remove " + App.Name + "?", 14, 28, Theme.White, Heading);
            Para(pAsk, "Removes the program, its shortcuts and its Windows entry from:", 46, 18, Theme.White, Theme.Ui);
            Para(pAsk, dir, 68, 36, Theme.Orange, Theme.Mono).AutoEllipsis = true;
            Para(pAsk, "Tables you saved (.flare files) are yours and are left where they are.", 116, 18, Theme.White, Theme.Ui);

            Para(pDone, App.Name + " was removed", 14, 28, Theme.White, Heading);
            lblResult = Para(pDone, "", 50, 120, Theme.White, Theme.Ui);
            Body.Controls.Add(pAsk); Body.Controls.Add(pDone);

            btnCancel = FootButton("Cancel", 0, false);
            btnRemove = FootButton("Uninstall", 1, true);
            btnClose = FootButton("Close", 0, true);
            btnCancel.Click += delegate { Close(); };
            btnClose.Click += delegate { Close(); };
            btnRemove.Click += delegate { Run(); };
            CancelButton = btnCancel;
            pAsk.Visible = true; btnClose.Visible = false;
        }

        void Run()
        {
            if (Remover.AppRunning(dir))
            {
                Para(pAsk, App.Name + " is still running. Close it, then press Uninstall again.", 150, 36, Theme.Orange, Theme.Bold);
                return;
            }
            btnRemove.Enabled = btnCancel.Enabled = false;
            Progress.Value = 0.3; Progress.Refresh();
            string left = Remover.Remove(dir);
            Progress.Value = 1;
            lblResult.Text = left == null ? "Everything was removed. Thanks for trying " + App.Name + "."
                                          : "Removed, except for:\n" + left + "\n\nYou can delete that by hand.";
            pAsk.Visible = false; pDone.Visible = true;
            btnRemove.Visible = btnCancel.Visible = false; btnClose.Visible = true;
            AcceptButton = btnClose; CancelButton = btnClose;
        }
    }

    static class Remover
    {
        public static bool AppRunning(string dir)
        {
            string exe = Path.Combine(dir, App.Exe);
            foreach (Process p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(App.Exe)))
            {
                try { if (string.Equals(p.MainModule.FileName, exe, StringComparison.OrdinalIgnoreCase)) return true; }
                catch { }
                finally { p.Dispose(); }
            }
            return false;
        }

        /// <summary>Deletes only the files setup put there, never the folder's other contents.
        /// Returns what could not be removed, or null when nothing is left.</summary>
        public static string Remove(string dir)
        {
            string left = null;
            foreach (string name in new string[] { App.Exe, App.Uninstaller, App.Legacy[0], App.Legacy[1] })
            {
                string f = Path.Combine(dir, name);
                // The copy that launched us may still be letting go of its own file.
                for (int i = 0; i < 30 && File.Exists(f); i++)
                {
                    try { File.Delete(f); } catch { Thread.Sleep(100); }
                }
                if (File.Exists(f)) left = (left == null ? "" : left + "\n") + f;
            }
            try { if (Directory.Exists(dir) && Directory.GetFileSystemEntries(dir).Length == 0) Directory.Delete(dir); } catch { }
            foreach (string lnk in new string[] { App.DesktopLink, App.StartLink })
                try { File.Delete(lnk); } catch { }
            try { Registry.CurrentUser.DeleteSubKeyTree(App.RegKey, false); } catch { }
            return left;
        }
    }

    static class UninstallProgram
    {
        [STAThread]
        static int Main(string[] args)
        {
            string self = Application.ExecutablePath;
            string dir = App.Arg(args, "--dir");
            bool silent = App.Has(args, "--silent");
            // Explorer starts us with the install folder as the working directory; a process sitting
            // in a folder keeps Windows from deleting it, so step out of it straight away.
            try { Environment.CurrentDirectory = Path.GetTempPath(); } catch { }
            if (dir == null)
            {
                // First hop: run from a temp copy so the install folder can be emptied.
                string temp = Path.Combine(Path.GetTempPath(), "FlareUninstall_" + Process.GetCurrentProcess().Id + ".exe");
                File.Copy(self, temp, true);
                ProcessStartInfo psi = new ProcessStartInfo(temp, "--dir \"" + Path.GetDirectoryName(self).TrimEnd('\\') + "\"" + (silent ? " --silent" : ""));
                psi.UseShellExecute = false;
                psi.WorkingDirectory = Path.GetTempPath();
                Process.Start(psi).Dispose(); // no waiting: this file can only be deleted once this process is gone
                return 0;
            }

            int code = 0;
            // Only ever act on a folder that really holds an install.
            bool real = File.Exists(Path.Combine(dir, App.Exe)) || File.Exists(Path.Combine(dir, App.Uninstaller));
            if (silent) { if (real && !Remover.AppRunning(dir)) code = Remover.Remove(dir) == null ? 0 : 1; else code = 1; }
            else if (real)
            {
                SetupWindow.Boot();
                UninstallForm f = new UninstallForm(dir);
                f.Shot = App.Arg(args, "--shot");
                Application.Run(f);
            }

            // Tidy up once this process has ended (and only if this really is the temp copy): delete this
            // exe, and take the install folder too if it is empty by then (rmdir without /s never removes
            // anything but an empty folder). Retries every second for up to 30 s, then gives up quietly.
            if (Path.GetFileName(self).StartsWith("FlareUninstall_", StringComparison.OrdinalIgnoreCase))
            try
            {
                string me = "\"" + self + "\"", folder = "\"" + dir.TrimEnd('\\') + "\"";
                ProcessStartInfo del = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"),
                    "/d /c for /l %i in (1,1,30) do @(ping 127.0.0.1 -n 2 >nul & del /f /q " + me + " 2>nul & rmdir " + folder +
                    " 2>nul & if not exist " + me + " exit)");
                del.CreateNoWindow = true; del.UseShellExecute = false; del.WindowStyle = ProcessWindowStyle.Hidden;
                del.WorkingDirectory = Path.GetTempPath();
                Process.Start(del).Dispose();
            }
            catch { }
            return code;
        }
    }
}
