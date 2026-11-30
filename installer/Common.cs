using System;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Windows.Forms;

namespace Flare
{
    /// <summary>Facts shared by the installer and the uninstaller, so they always agree on what was put where.</summary>
    static class App
    {
        public const string Name = "Flare Engine";
        public const string Exe = "Flare Engine.exe", Uninstaller = "Uninstall Flare Engine.exe";
        /// <summary>File names used by older versions; removed on reinstall and uninstall.</summary>
        public static readonly string[] Legacy = { "FlareEngine.exe", "Uninstall.exe" };
        public const string RegKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\FlareEngine";

        public static string DefaultDir { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", Name); } }
        public static string DesktopLink { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), Name + ".lnk"); } }
        public static string StartLink { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), Name + ".lnk"); } }

        public static bool Has(string[] args, string flag) { return Array.IndexOf(args, flag) >= 0; }

        public static string Arg(string[] args, string name)
        {
            int i = Array.IndexOf(args, name);
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        }
    }

    /// <summary>The window both wizards share: Flare header, a progress rule, a body, and a button row.</summary>
    class SetupWindow : Form
    {
        protected const int W = 560, BodyH = 250;
        protected readonly Panel Body = new Panel(), Foot = new Panel();
        protected readonly Bar Progress = new Bar();
        public string Shot; // hidden switch: save a picture of the window and close
        Bitmap logo;

        protected SetupWindow(string title, string subtitle)
        {
            Theme.Window(this);
            Text = title;
            ClientSize = new Size(W, 68 + BodyH + 54);
            FormBorderStyle = FormBorderStyle.FixedSingle; MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            try
            {
                Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
                using (Stream s = typeof(SetupWindow).Assembly.GetManifestResourceStream("flare.png")) logo = new Bitmap(s);
            }
            catch { }

            Panel head = new Panel();
            head.SetBounds(0, 0, W, 64); head.BackColor = Theme.Black;
            Font big = new Font("Segoe UI", 16f, FontStyle.Bold);
            head.Paint += delegate(object s, PaintEventArgs e)
            {
                if (logo != null)
                {
                    e.Graphics.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.NearestNeighbor;
                    e.Graphics.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.Half;
                    e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                    using (SolidBrush w = new SolidBrush(Theme.White)) e.Graphics.FillEllipse(w, Theme.S(18), Theme.S(8), Theme.S(48), Theme.S(48));
                    e.Graphics.DrawImage(logo, Theme.S(22), Theme.S(12), Theme.S(40), Theme.S(40));
                }
                int tw = TextRenderer.MeasureText(e.Graphics, "FLARE", big, Size.Empty, TextFormatFlags.NoPadding).Width;
                TextRenderer.DrawText(e.Graphics, "FLARE", big, new Point(Theme.S(78), Theme.S(6)), Theme.Orange, TextFormatFlags.NoPadding);
                TextRenderer.DrawText(e.Graphics, "ENGINE", big, new Point(Theme.S(78) + tw + Theme.S(7), Theme.S(6)), Theme.White, TextFormatFlags.NoPadding);
                TextRenderer.DrawText(e.Graphics, subtitle, Theme.Ui, new Point(Theme.S(79), Theme.S(38)), Theme.White, TextFormatFlags.NoPadding);
            };
            Progress.SetBounds(0, 64, W, 4);
            Body.SetBounds(0, 68, W, BodyH); Body.BackColor = Theme.Black;
            Foot.SetBounds(0, 68 + BodyH, W, 54); Foot.BackColor = Theme.Black;
            Foot.Paint += delegate(object s, PaintEventArgs e)
            {
                using (SolidBrush o = new SolidBrush(Theme.Orange)) e.Graphics.FillRectangle(o, 0, 0, Foot.Width, 1);
            };
            Controls.Add(head); Controls.Add(Progress); Controls.Add(Body); Controls.Add(Foot);
        }

        /// <summary>A button in the bottom row; slot 0 is the rightmost.</summary>
        protected FlareButton FootButton(string text, int slot, bool primary)
        {
            FlareButton b = new FlareButton(text, W - 24 - 108 - slot * 116, 13, 108, 28, primary);
            Foot.Controls.Add(b);
            return b;
        }

        protected static Panel Page()
        {
            Panel p = new Panel();
            p.SetBounds(0, 0, W, BodyH); p.BackColor = Theme.Black; p.Visible = false;
            return p;
        }

        protected static Label Para(Panel page, string text, int y, int h, Color color, Font font)
        {
            Label l = new Label();
            l.SetBounds(24, y, W - 48, h); l.Text = text;
            l.ForeColor = color; l.BackColor = Theme.Black; l.Font = font;
            page.Controls.Add(l);
            return l;
        }

        protected static readonly Font Heading = new Font("Segoe UI", 13f, FontStyle.Bold);

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            if (Shot == null) return;
            TopMost = true;
            Timer t = new Timer();
            t.Interval = 700;
            t.Tick += delegate
            {
                t.Stop();
                using (Bitmap b = new Bitmap(Width, Height))
                {
                    Activate(); Refresh();
                    using (Graphics g = Graphics.FromImage(b)) g.CopyFromScreen(Location, Point.Empty, Size);
                    b.Save(Shot, System.Drawing.Imaging.ImageFormat.Png);
                }
                Close();
            };
            t.Start();
        }

        public static void Boot()
        {
            try { Native.SetProcessDPIAware(); } catch { }
            using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) Theme.K = g.DpiX / 96f;
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
        }
    }

    static class Shortcut
    {
        /// <summary>Writes a .lnk through the Windows Script Host, which every Windows has.</summary>
        public static void Create(string lnk, string target, string dir)
        {
            // Always recreate: drop any existing shortcut so a stale target or icon never survives
            if (File.Exists(lnk)) { File.SetAttributes(lnk, FileAttributes.Normal); File.Delete(lnk); }
            Type t = Type.GetTypeFromProgID("WScript.Shell");
            object shell = Activator.CreateInstance(t);
            object sc = t.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { lnk });
            Type st = sc.GetType();
            st.InvokeMember("TargetPath", BindingFlags.SetProperty, null, sc, new object[] { target });
            st.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, sc, new object[] { dir });
            st.InvokeMember("Description", BindingFlags.SetProperty, null, sc, new object[] { "Flare Engine" });
            st.InvokeMember("Save", BindingFlags.InvokeMethod, null, sc, null);
        }
    }
}
