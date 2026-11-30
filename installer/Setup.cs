using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Windows.Forms;
using Microsoft.Win32;

namespace Flare
{
    /// <summary>Flare Engine Setup.exe: carries Flare Engine.exe and Uninstall Flare Engine.exe inside itself and installs
    /// them for the current user. Nothing here needs administrator rights.</summary>
    sealed class SetupForm : SetupWindow
    {
        Panel pOptions = Page(), pWork = Page(), pDone = Page(), pError = Page();
        Field fldDir;
        CheckBox chkDesktop, chkStart, chkLaunch;
        Label lblStep, lblError;
        FlareButton btnInstall, btnCancel, btnBack, btnFinish;
        string dir;

        // An existing install (registered with Windows and its exe still there) makes this a reinstall
        static readonly string OldDir = Installer.FindInstalled();
        static bool IsReinstall { get { return OldDir != null; } }

        public SetupForm() : base(App.Name + (IsReinstall ? " Reinstall" : " Setup"), IsReinstall ? "Reinstall" : "Setup")
        {
            // options
            Para(pOptions, (IsReinstall ? "Reinstall " : "Install ") + App.Name, 14, 28, Theme.White, Heading);
            Para(pOptions, "A memory scanner and editor for single-player games, with Insight to predict what each value is.", 46, 40, Theme.White, Theme.Ui);
            Para(pOptions, "Install to", 96, 18, Theme.White, Theme.Ui);
            fldDir = new Field(24, 117, W - 48 - 104);
            fldDir.Value = OldDir ?? App.DefaultDir;
            FlareButton browse = new FlareButton("Browse...", W - 24 - 96, 116, 96, 28, false);
            browse.Click += delegate
            {
                using (FolderBrowserDialog d = new FolderBrowserDialog())
                {
                    d.Description = "Choose where to install " + App.Name;
                    if (d.ShowDialog(this) == DialogResult.OK) fldDir.Value = Path.Combine(d.SelectedPath, App.Name);
                }
            };
            pOptions.Controls.Add(fldDir); pOptions.Controls.Add(browse);
            chkDesktop = Theme.Check("Create a desktop shortcut", 24, 156, true);
            chkStart = Theme.Check("Add to the Start menu", 24, 180, true);
            pOptions.Controls.Add(chkDesktop); pOptions.Controls.Add(chkStart);
            Para(pOptions, IsReinstall ? App.Name + " is already installed. Setup will reinstall it." : "Installs for your account only. No administrator rights needed.", 216, 20, Theme.Orange, Theme.Ui);

            // progress
            Para(pWork, IsReinstall ? "Reinstalling..." : "Installing...", 14, 28, Theme.White, Heading);
            lblStep = Para(pWork, "", 50, 18, Theme.White, Theme.Ui);

            // finished
            Para(pDone, App.Name + (IsReinstall ? " is reinstalled" : " is installed"), 14, 28, Theme.White, Heading);
            Para(pDone, "You can remove it at any time from Windows Settings > Apps, or with \"" + App.Uninstaller.Replace(".exe", "") + "\" in the install folder.", 46, 40, Theme.White, Theme.Ui);
            chkLaunch = Theme.Check("Start " + App.Name + " now", 24, 100, true);
            pDone.Controls.Add(chkLaunch);

            // failed
            Para(pError, "Setup could not finish", 14, 28, Theme.Orange, Heading);
            lblError = Para(pError, "", 50, 120, Theme.White, Theme.Ui);

            Body.Controls.Add(pOptions); Body.Controls.Add(pWork); Body.Controls.Add(pDone); Body.Controls.Add(pError);

            btnCancel = FootButton("Cancel", 0, false);
            btnInstall = FootButton(IsReinstall ? "Reinstall" : "Install", 1, true);
            btnBack = FootButton("Back", 1, false);
            btnFinish = FootButton("Finish", 0, true);
            btnCancel.Click += delegate { Close(); };
            btnInstall.Click += delegate { Begin(); };
            btnBack.Click += delegate { Show(pOptions); };
            btnFinish.Click += delegate
            {
                if (chkLaunch.Checked) try { Process.Start(Path.Combine(dir, App.Exe)); } catch { }
                Close();
            };
            AcceptButton = btnInstall; CancelButton = btnCancel;
            Show(pOptions);
        }

        void Show(Panel page)
        {
            foreach (Panel p in new Panel[] { pOptions, pWork, pDone, pError }) p.Visible = p == page;
            btnInstall.Visible = page == pOptions;
            btnCancel.Visible = page == pOptions || page == pError;
            btnCancel.Text = page == pError ? "Close" : "Cancel";
            btnBack.Visible = page == pError;
            btnFinish.Visible = page == pDone;
            if (page != pWork) Progress.Value = page == pDone ? 1 : 0;
        }

        // The install is a short list of steps run one per timer tick, so the window stays alive and the bar moves.
        void Begin()
        {
            try { dir = Path.GetFullPath(fldDir.Value.Trim()); }
            catch { Fail("That is not a folder name Windows accepts."); return; }
            bool desktop = chkDesktop.Checked, start = chkStart.Checked;
            Show(pWork);
            List<KeyValuePair<string, Action>> steps = Installer.Steps(dir, desktop, start);
            int i = 0;
            Timer t = new Timer();
            t.Interval = 140;
            t.Tick += delegate
            {
                if (i == steps.Count) { t.Stop(); t.Dispose(); Show(pDone); return; }
                lblStep.Text = steps[i].Key;
                lblStep.Refresh();
                try { steps[i].Value(); }
                catch (Exception ex) { t.Stop(); t.Dispose(); Fail(Installer.Explain(ex, dir)); return; }
                i++;
                Progress.Value = (double)i / steps.Count;
            };
            t.Start();
        }

        void Fail(string why) { lblError.Text = why; Show(pError); }
    }

    static class Installer
    {
        /// <summary>The folder of an existing install, or null when there is none (or its exe is gone).</summary>
        public static string FindInstalled()
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(App.RegKey))
                {
                    string d = k == null ? null : k.GetValue("InstallLocation") as string;
                    return !string.IsNullOrEmpty(d) && File.Exists(Path.Combine(d, App.Exe)) ? d : null;
                }
            }
            catch { return null; }
        }

        public static List<KeyValuePair<string, Action>> Steps(string dir, bool desktop, bool start)
        {
            string exe = Path.Combine(dir, App.Exe), un = Path.Combine(dir, App.Uninstaller);
            List<KeyValuePair<string, Action>> s = new List<KeyValuePair<string, Action>>();
            s.Add(Step("Creating the folder...", delegate { Directory.CreateDirectory(dir); }));
            s.Add(Step("Copying " + App.Exe + "...", delegate
            {
                foreach (string old in App.Legacy)
                    try { File.Delete(Path.Combine(dir, old)); } catch { }
                Extract("FlareEngine.exe", exe);
            }));
            s.Add(Step("Copying the uninstaller...", delegate { Extract("Uninstall.exe", un); }));
            if (desktop) s.Add(Step("Creating the desktop shortcut...", delegate { Shortcut.Create(App.DesktopLink, exe, dir); }));
            if (start) s.Add(Step("Adding to the Start menu...", delegate { Shortcut.Create(App.StartLink, exe, dir); }));
            s.Add(Step("Registering with Windows...", delegate
            {
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(App.RegKey))
                {
                    k.SetValue("DisplayName", App.Name);
                    k.SetValue("Publisher", App.Name);
                    k.SetValue("InstallLocation", dir);
                    k.SetValue("DisplayIcon", exe);
                    k.SetValue("UninstallString", "\"" + un + "\"");
                    k.SetValue("QuietUninstallString", "\"" + un + "\" --silent");
                    k.SetValue("NoModify", 1, RegistryValueKind.DWord);
                    k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                    long kb = (new FileInfo(exe).Length + new FileInfo(un).Length) / 1024;
                    k.SetValue("EstimatedSize", (int)kb, RegistryValueKind.DWord);
                }
            }));
            return s;
        }

        static KeyValuePair<string, Action> Step(string label, Action act) { return new KeyValuePair<string, Action>(label, act); }

        static void Extract(string resource, string path)
        {
            using (Stream src = typeof(Installer).Assembly.GetManifestResourceStream(resource))
            using (FileStream dst = new FileStream(path, FileMode.Create, FileAccess.Write))
                src.CopyTo(dst);
        }

        public static string Explain(Exception ex, string dir)
        {
            if (ex is UnauthorizedAccessException)
                return "Windows would not let setup write to\n" + dir + "\n\nGo back and pick a folder you own, or run setup as administrator.";
            if (ex is IOException)
                return ex.Message + "\n\nIf " + App.Name + " is running, close it and try again.";
            return ex.Message;
        }
    }

    static class SetupProgram
    {
        [STAThread]
        static int Main(string[] args)
        {
            // --silent [--dir <folder>] [--no-shortcuts | --keep-shortcuts] installs without a window, for scripted setups.
            // --keep-shortcuts refreshes only the shortcuts that already exist (used by update.bat).
            if (App.Has(args, "--silent"))
            {
                string dir = Path.GetFullPath(App.Arg(args, "--dir") ?? App.DefaultDir);
                bool desktop = !App.Has(args, "--no-shortcuts"), start = desktop;
                if (App.Has(args, "--keep-shortcuts")) { desktop = File.Exists(App.DesktopLink); start = File.Exists(App.StartLink); }
                try { foreach (KeyValuePair<string, Action> s in Installer.Steps(dir, desktop, start)) s.Value(); }
                catch { return 1; }
                return 0;
            }
            SetupWindow.Boot();
            SetupForm f = new SetupForm();
            f.Shot = App.Arg(args, "--shot");
            Application.Run(f);
            return 0;
        }
    }
}
