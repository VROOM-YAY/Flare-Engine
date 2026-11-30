using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace Flare
{
    sealed class Entry
    {
        public ulong Addr;
        public ValType Type;
        public string Desc = "";
        public bool Frozen;
        public long FrozenBits;
        public ListViewItem Item;
    }

    sealed class MainForm : Form
    {
        const int ShowMax = 5000;     // rows listed from a scan
        const int TrackMax = 100000;   // values Insight will watch at once

        Proc proc;
        Scanner scanner;
        Tracker tracker = new Tracker();
        Thread scanThread;
        bool firstDone;
        List<Found> shown = new List<Found>();
        List<Entry> table = new List<Entry>();
        List<Cand> insight = new List<Cand>();
        int ticks;

        Bitmap logo;
        Bar bar = new Bar();
        Label lblProc, lblFound, lblStatus, lblAnd, lblInsight;
        FlareButton btnProcess, btnFirst, btnNext, btnCancel, btnTrack, btnMove, btnIdle, tabTable, tabInsight;
        Field fldValue, fldValue2, fldMin, fldMax;
        FlareSplit split = new FlareSplit();
        ToolTip tip = new ToolTip();
        bool reordering, draggingRows;
        FlareCombo cmbScan, cmbType, cmbFilter;
        CheckBox chkFast, chkWritable, chkMapped, chkPause;
        FlareList lvFound = new FlareList(), lvTable = new FlareList(), lvInsight = new FlareList();
        Panel pnlTable = new Panel(), pnlInsight = new Panel();
        System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();

        static readonly string[] ScanNames = { "Exact value", "Bigger than", "Smaller than", "Value between", "Unknown initial value",
            "Increased value", "Decreased value", "Changed value", "Unchanged value", "Increased by", "Decreased by" };
        List<Cmp> scanChoices = new List<Cmp>();

        // Hidden switches used to capture screenshots of a scripted session.
        public int DemoPid; public string DemoBetween, DemoShot; public bool DemoTrack; public int DemoDelay = 1500;

        public MainForm()
        {
            Theme.Window(this);
            Text = "Flare Engine";
            ClientSize = new Size(1100, 760);
            MinimumSize = new Size(960, 600);
            StartPosition = FormStartPosition.CenterScreen;
            try
            {
                Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
                using (Stream s = typeof(MainForm).Assembly.GetManifestResourceStream("flare.png")) logo = new Bitmap(s);
            }
            catch { }
            Build();
            PopulateScanTypes();
            SetTab(false);
            UpdateUi();
            timer.Interval = 100;
            timer.Tick += delegate { OnTick(); };
            timer.Start();
            // Opens maximized (set after the layout is built, so anchors stretch from the
            // 1100x760 design size; that size is what Restore goes back to).
            WindowState = FormWindowState.Maximized;
        }

        // ------------------------------------------------------------------ layout

        static Panel Pane(DockStyle dock, int w, int h)
        {
            Panel p = new Panel();
            p.Size = new Size(w, h); p.Dock = dock; p.BackColor = Theme.Black;
            return p;
        }

        // Laid out like Cheat Engine: results on the left, scan controls on the right, and underneath,
        // across the whole width, the address list. The bar between the two halves drags up and down.
        void Build()
        {
            int W = ClientSize.Width, H = ClientSize.Height;
            const AnchorStyles TL = AnchorStyles.Top | AnchorStyles.Left, TR = AnchorStyles.Top | AnchorStyles.Right;
            const AnchorStyles TLR = TL | AnchorStyles.Right;

            // WinForms docks the last-added control first, so every Fill control is added before its neighbours.
            split.Size = new Size(W, H - 52);
            Controls.Add(split);
            bar.Size = new Size(W, 4); bar.Dock = DockStyle.Top;
            Controls.Add(bar);

            // ---- header
            Panel head = Pane(DockStyle.Top, W, 48);
            Font big = new Font("Segoe UI", 14f, FontStyle.Bold);
            head.Paint += delegate(object s, PaintEventArgs e)
            {
                if (logo != null)
                {
                    // The mark is pixel art: scale it without smoothing. It is black on black here, so back it with a white disc.
                    e.Graphics.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.NearestNeighbor;
                    e.Graphics.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.Half;
                    e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                    using (SolidBrush w = new SolidBrush(Theme.White)) e.Graphics.FillEllipse(w, Theme.S(8), Theme.S(5), Theme.S(38), Theme.S(38));
                    e.Graphics.DrawImage(logo, Theme.S(11), Theme.S(8), Theme.S(32), Theme.S(32));
                }
                int tw = TextRenderer.MeasureText(e.Graphics, "FLARE", big, Size.Empty, TextFormatFlags.NoPadding).Width;
                TextRenderer.DrawText(e.Graphics, "FLARE", big, new Point(Theme.S(56), Theme.S(2)), Theme.Orange, TextFormatFlags.NoPadding);
                TextRenderer.DrawText(e.Graphics, "ENGINE", big, new Point(Theme.S(56) + tw + Theme.S(6), Theme.S(2)), Theme.White, TextFormatFlags.NoPadding);
                TextRenderer.DrawText(e.Graphics, "memory scanner with behaviour insight", Theme.Ui, new Point(Theme.S(57), Theme.S(27)), Theme.White, TextFormatFlags.NoPadding);
            };
            btnProcess = new FlareButton("Select process", W - 148, 9, 136, 30, true);
            btnProcess.Anchor = TR;
            btnProcess.Click += delegate { PickProcess(); };
            lblProc = new Label();
            lblProc.SetBounds(W - 580, 15, 420, 18); lblProc.Anchor = TR; lblProc.TextAlign = ContentAlignment.MiddleRight;
            lblProc.ForeColor = Theme.White; lblProc.BackColor = Theme.Black; lblProc.Text = "No process opened";
            head.Controls.Add(btnProcess); head.Controls.Add(lblProc);
            Controls.Add(head);

            // ---- top half, left: found list
            Panel pnlFound = Pane(DockStyle.Fill, 600, 300);
            pnlFound.Padding = new Padding(10, 6, 2, 0);
            Panel foundTop = Pane(DockStyle.Top, 600, 22), foundBottom = Pane(DockStyle.Bottom, 600, 36);
            lblFound = Theme.Text("Found: 0", 0, 2); lblFound.Font = Theme.Bold;
            foundTop.Controls.Add(lblFound);
            lvFound.Dock = DockStyle.Fill;
            lvFound.Cols("Address", 150, "Value", 170, "At last scan", 170);
            lvFound.VirtualMode = true;
            lvFound.RetrieveVirtualItem += FoundItem;
            lvFound.DoubleClick += delegate { AddFoundToTable(); };
            FlareButton btnAdd = new FlareButton("Add selected to address list", 0, 5, 220, 28, false);
            btnAdd.Click += delegate { AddFoundToTable(); };
            foundBottom.Controls.Add(btnAdd);
            pnlFound.Controls.Add(lvFound); pnlFound.Controls.Add(foundBottom); pnlFound.Controls.Add(foundTop);

            // ---- top half, right: scan controls
            Panel pnlScan = Pane(DockStyle.Right, 500, 300);
            int x = 12, x2 = 264;
            btnFirst = new FlareButton("First Scan", x, 6, 124, 32, true);
            btnNext = new FlareButton("Next Scan", x + 130, 6, 124, 32, false);
            btnCancel = new FlareButton("Cancel", x + 260, 6, 96, 32, false);
            btnFirst.Click += delegate { if (firstDone) NewScan(); else StartScan(true); };
            btnNext.Click += delegate { StartScan(false); };
            btnCancel.Click += delegate { if (scanner != null) scanner.Cancel = true; };
            pnlScan.Controls.Add(btnFirst); pnlScan.Controls.Add(btnNext); pnlScan.Controls.Add(btnCancel);
            pnlScan.Controls.Add(Theme.Text("Value", x, 46));
            fldValue = new Field(x, 66, 236);
            lblAnd = Theme.Text("and", x + 244, 71);
            fldValue2 = new Field(x + 276, 66, 200);
            fldValue.Box.KeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.KeyCode != Keys.Enter) return;
                e.SuppressKeyPress = true;
                if (firstDone) StartScan(false); else StartScan(true);
            };
            pnlScan.Controls.Add(fldValue); pnlScan.Controls.Add(lblAnd); pnlScan.Controls.Add(fldValue2);
            pnlScan.Controls.Add(Theme.Text("Scan type", x, 100));
            cmbScan = new FlareCombo(x, 120, 236);
            cmbScan.SelectedIndexChanged += delegate { UpdateUi(); };
            pnlScan.Controls.Add(cmbScan);
            pnlScan.Controls.Add(Theme.Text("Value type", x2, 100));
            cmbType = new FlareCombo(x2, 120, 160);
            foreach (string n in Val.Names) cmbType.Items.Add(n);
            cmbType.SelectedIndex = (int)ValType.Int32;
            pnlScan.Controls.Add(cmbType);
            chkFast = Theme.Check("Fast scan (aligned addresses)", x, 156, true);
            chkWritable = Theme.Check("Writable memory only", x, 180, true);
            chkMapped = Theme.Check("Include mapped files", x2, 156, false);
            chkPause = Theme.Check("Pause the game while scanning", x2, 180, false);
            pnlScan.Controls.Add(chkFast); pnlScan.Controls.Add(chkWritable); pnlScan.Controls.Add(chkMapped); pnlScan.Controls.Add(chkPause);
            lblStatus = new Label();
            lblStatus.SetBounds(x, 212, 476, 84); lblStatus.Anchor = TLR | AnchorStyles.Bottom;
            lblStatus.ForeColor = Theme.White; lblStatus.BackColor = Theme.Black;
            lblStatus.Text = "Open a process, type the value you see in the game and press First Scan.";
            pnlScan.Controls.Add(lblStatus);
            split.Panel1.Controls.Add(pnlFound); split.Panel1.Controls.Add(pnlScan);

            // ---- bottom half: tabs
            split.Panel2.Padding = new Padding(10, 2, 10, 10);
            Panel tabs = Pane(DockStyle.Top, 600, 36);
            tabTable = new FlareButton("ADDRESS LIST", 0, 2, 140, 28, true);
            tabInsight = new FlareButton("INSIGHT", 144, 2, 140, 28, false);
            tabTable.Click += delegate { SetTab(false); };
            tabInsight.Click += delegate { SetTab(true); };
            tabs.Controls.Add(tabTable); tabs.Controls.Add(tabInsight);

            // ---- address list
            pnlTable.Dock = DockStyle.Fill; pnlTable.BackColor = Theme.Black;
            Panel tools = Pane(DockStyle.Top, 900, 34);
            string[] names = { "Add address", "Edit value", "Edit description", "Remove", "Save table", "Load table" };
            EventHandler[] acts = { delegate { AddManual(); }, delegate { EditValue(); }, delegate { EditDesc(); },
                delegate { RemoveSelected(); }, delegate { SaveTable(); }, delegate { LoadTable(); } };
            for (int i = 0; i < names.Length; i++)
            {
                FlareButton b = new FlareButton(names[i], i * 140, 0, 134, 28, false);
                b.Click += acts[i];
                tools.Controls.Add(b);
            }
            lvTable.Dock = DockStyle.Fill;
            lvTable.CheckBoxes = true;
            lvTable.Cols("Freeze", 64, "Description", 300, "Address", 160, "Type", 90, "Value", 180);
            lvTable.ItemChecked += delegate(object s, ItemCheckedEventArgs e)
            {
                Entry en = e.Item.Tag as Entry;
                if (en == null || reordering) return;
                en.Frozen = e.Item.Checked;
                if (en.Frozen && proc != null) proc.ReadVal(en.Addr, en.Type, out en.FrozenBits);
            };
            lvTable.DoubleClick += delegate { EditValue(); };
            lvTable.KeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Delete) RemoveSelected();
                if (e.KeyCode == Keys.Enter) EditValue();
            };
            // Rows can be dragged up and down to reorder them.
            lvTable.AllowDrop = true;
            lvTable.ItemDrag += delegate
            {
                if (lvTable.SelectedItems.Count == 0) return;
                draggingRows = true;
                try { lvTable.DoDragDrop("flare-rows", DragDropEffects.Move); }
                finally { draggingRows = false; lvTable.DropLine = -1; }
            };
            lvTable.DragOver += delegate(object s, DragEventArgs e)
            {
                if (!draggingRows) { e.Effect = DragDropEffects.None; return; }
                e.Effect = DragDropEffects.Move;
                lvTable.DropLine = DropIndex(e);
            };
            lvTable.DragLeave += delegate { lvTable.DropLine = -1; };
            lvTable.DragDrop += delegate(object s, DragEventArgs e)
            {
                if (draggingRows) MoveRows(DropIndex(e));
                lvTable.DropLine = -1;
            };
            pnlTable.Controls.Add(lvTable); pnlTable.Controls.Add(tools);

            // ---- insight
            pnlInsight.Dock = DockStyle.Fill; pnlInsight.BackColor = Theme.Black;
            Panel ins = Pane(DockStyle.Top, 1000, 110);
            btnTrack = new FlareButton("Start tracking", 0, 0, 130, 28, true);
            btnTrack.Click += delegate { ToggleTracking(); };
            ins.Controls.Add(btnTrack);
            string[] marks = { "Took damage", "Dealt damage", "Money changed" };
            for (int i = 0; i < 3; i++)
            {
                int ev = i;
                FlareButton b = new FlareButton(marks[i], 136 + i * 134, 0, 128, 28, false);
                b.Click += delegate { tracker.Mark(ev); };
                ins.Controls.Add(b);
            }
            btnMove = new FlareButton("Moving: not set", 538, 0, 132, 28, false);
            btnMove.Click += delegate { ToggleMoving(); };
            ins.Controls.Add(btnMove);
            btnIdle = new FlareButton("Idle: off", 676, 0, 100, 28, false);
            btnIdle.Click += delegate { ToggleIdle(); };
            ins.Controls.Add(btnIdle);
            tip.SetToolTip(btnIdle, "Turn on while nothing is happening: stand still, take no hits, spend nothing.\nAnything that still changes is background noise and gets filtered out.");

            ins.Controls.Add(Theme.Text("Expected range", 0, 40));
            fldMin = new Field(116, 35, 92);
            ins.Controls.Add(Theme.Text("to", 216, 40));
            fldMax = new Field(240, 35, 92);
            fldMin.Box.TextChanged += delegate { ApplyRange(); };
            fldMax.Box.TextChanged += delegate { ApplyRange(); };
            ins.Controls.Add(fldMin); ins.Controls.Add(fldMax);
            string rangeTip = "The lowest and highest the value you are hunting can be in this game, e.g. 0 to 5 for five hearts\nor 0 to 100 for 100 HP. Values that ever leave the range are dropped. Leave empty for no limit.";
            tip.SetToolTip(fldMin.Box, rangeTip); tip.SetToolTip(fldMax.Box, rangeTip);
            cmbFilter = new FlareCombo(344, 36, 170);
            cmbFilter.Items.Add("Predictions only"); cmbFilter.Items.Add("Everything");
            for (Kind k = Kind.Health; k <= Kind.Flag; k++) cmbFilter.Items.Add(Tracker.Label(k));
            cmbFilter.SelectedIndex = 0;
            cmbFilter.SelectedIndexChanged += delegate { RefreshInsight(); };
            ins.Controls.Add(cmbFilter);
            FlareButton btnInsAdd = new FlareButton("Add to address list", 520, 34, 160, 28, false);
            btnInsAdd.Click += delegate { AddInsightToTable(); };
            ins.Controls.Add(btnInsAdd);
            lblInsight = new Label();
            lblInsight.SetBounds(0, 68, 1000, 19); lblInsight.Anchor = TLR;
            lblInsight.ForeColor = Theme.White; lblInsight.BackColor = Theme.Black;
            lblInsight.Text = "Run a scan, set the range the value can have, start tracking, then play and mark what happens.";
            ins.Controls.Add(lblInsight);
            Label hint = new Label();
            hint.SetBounds(0, 88, 1000, 19); hint.Anchor = TLR;
            hint.ForeColor = Theme.Orange; hint.BackColor = Theme.Black;
            hint.Text = "Hotkeys in game:  Ctrl+Alt+1 took damage   Ctrl+Alt+2 dealt damage   Ctrl+Alt+3 money changed   Ctrl+Alt+4 moving on/off   Ctrl+Alt+5 idle on/off";
            ins.Controls.Add(hint);
            lvInsight.Dock = DockStyle.Fill;
            lvInsight.Cols("Address", 150, "Value", 120, "Prediction", 170, "Confidence", 96, "Why", 470);
            lvInsight.VirtualMode = true;
            lvInsight.RetrieveVirtualItem += InsightItem;
            lvInsight.DoubleClick += delegate { AddInsightToTable(); };
            pnlInsight.Controls.Add(lvInsight); pnlInsight.Controls.Add(ins);

            split.Panel2.Controls.Add(pnlTable); split.Panel2.Controls.Add(pnlInsight); split.Panel2.Controls.Add(tabs);
            try { split.Panel1MinSize = 250; split.Panel2MinSize = 130; split.SplitterDistance = 320; } catch { }
        }

        int DropIndex(DragEventArgs e)
        {
            Point p = lvTable.PointToClient(new Point(e.X, e.Y));
            ListViewItem it = lvTable.GetItemAt(p.X, p.Y);
            if (it == null) return lvTable.Items.Count;
            Rectangle r = it.Bounds;
            return p.Y > r.Top + r.Height / 2 ? it.Index + 1 : it.Index;
        }

        /// <summary>Moves the selected rows so they sit before row <paramref name="at"/>.</summary>
        void MoveRows(int at)
        {
            List<Entry> sel = new List<Entry>();
            int before = 0;
            foreach (ListViewItem it in lvTable.Items)
                if (it.Selected) { sel.Add((Entry)it.Tag); if (it.Index < at) before++; }
            if (sel.Count == 0) return;
            table.RemoveAll(delegate(Entry en) { return sel.Contains(en); });
            table.InsertRange(Math.Max(0, Math.Min(table.Count, at - before)), sel);
            reordering = true;
            lvTable.BeginUpdate();
            lvTable.Items.Clear();
            foreach (Entry en in table)
            {
                lvTable.Items.Add(en.Item);
                en.Item.Checked = en.Frozen;
                en.Item.Selected = sel.Contains(en);
            }
            lvTable.EndUpdate();
            reordering = false;
        }

        void SetTab(bool showInsight)
        {
            pnlInsight.Visible = showInsight; pnlTable.Visible = !showInsight;
            tabInsight.Primary = showInsight; tabTable.Primary = !showInsight;
        }

        bool Scanning { get { return scanThread != null; } }

        void UpdateUi()
        {
            bool open = proc != null, busy = Scanning;
            Cmp c = CurrentCmp();
            bool needs = c == Cmp.Exact || c == Cmp.Bigger || c == Cmp.Smaller || c == Cmp.Between || c == Cmp.IncreasedBy || c == Cmp.DecreasedBy;
            fldValue.Enabled = needs && !busy;
            lblAnd.Visible = fldValue2.Visible = c == Cmp.Between;
            btnFirst.Text = firstDone ? "New Scan" : "First Scan";
            btnFirst.Enabled = open && !busy;
            btnNext.Enabled = open && firstDone && !busy;
            btnCancel.Visible = busy;
            cmbType.Enabled = !firstDone && !busy;
            cmbScan.Enabled = !busy;
            btnTrack.Text = tracker.Running ? "Stop tracking" : "Start tracking";
        }

        void PopulateScanTypes()
        {
            Cmp keep = CurrentCmp();
            scanChoices.Clear();
            cmbScan.Items.Clear();
            for (Cmp c = Cmp.Exact; c <= Cmp.DecreasedBy; c++)
            {
                if (firstDone ? c == Cmp.Unknown : c > Cmp.Unknown) continue;
                scanChoices.Add(c);
                cmbScan.Items.Add(ScanNames[(int)c]);
            }
            int i = scanChoices.IndexOf(keep);
            cmbScan.SelectedIndex = i < 0 ? 0 : i;
        }

        Cmp CurrentCmp()
        {
            int i = cmbScan == null ? -1 : cmbScan.SelectedIndex;
            return i < 0 || i >= scanChoices.Count ? Cmp.Exact : scanChoices[i];
        }

        // ------------------------------------------------------------------ process

        void PickProcess()
        {
            if (Scanning) return;
            using (ProcessDialog d = new ProcessDialog())
                if (d.ShowDialog(this) == DialogResult.OK) Attach(d.Pid, d.ProcName);
        }

        void Attach(int pid, string name)
        {
            Detach();
            Proc p = Proc.Open(pid, name);
            if (p == null)
            {
                lblStatus.Text = "Could not open " + name + ". Try running Flare Engine as administrator. Games protected by anti-cheat block this on purpose.";
                return;
            }
            proc = p;
            scanner = new Scanner(p);
            lblProc.Text = name + "  (PID " + pid + ")" + (p.CanWrite ? "" : "  read-only");
            lblStatus.Text = "Opened " + name + ". Type the value you see in the game and press First Scan.";
            UpdateUi();
        }

        void Detach()
        {
            StopTracking();
            if (scanner != null)
            {
                scanner.Cancel = true;
                if (scanThread != null) { scanThread.Join(); scanThread = null; }
                scanner.Dispose(); scanner = null;
            }
            if (proc != null) { proc.Dispose(); proc = null; }
            firstDone = false;
            shown = new List<Found>();
            lvFound.VirtualListSize = 0;
            lblFound.Text = "Found: 0";
            lblProc.Text = "No process opened";
            bar.Value = 0;
            PopulateScanTypes();
            UpdateUi();
        }

        // ------------------------------------------------------------------ scanning

        bool BuildSpec(ScanSpec s)
        {
            s.Type = (ValType)cmbType.SelectedIndex;
            s.Cmp = CurrentCmp();
            s.Aligned = chkFast.Checked; s.WritableOnly = chkWritable.Checked; s.Mapped = chkMapped.Checked;
            bool needs = s.Cmp == Cmp.Exact || s.Cmp == Cmp.Bigger || s.Cmp == Cmp.Smaller || s.Cmp == Cmp.Between || s.Cmp == Cmp.IncreasedBy || s.Cmp == Cmp.DecreasedBy;
            if (!needs) return true;
            long bits; double tol;
            if (!Val.TryParse(s.Type, fldValue.Value, out bits, out tol)) { lblStatus.Text = "That is not a valid " + Val.Names[(int)s.Type] + " value."; return false; }
            s.A = bits; s.DA = Val.ToDouble(s.Type, bits); s.Tol = tol;
            if (s.Cmp == Cmp.Between)
            {
                if (!Val.TryParse(s.Type, fldValue2.Value, out bits, out tol)) { lblStatus.Text = "The second value is not valid."; return false; }
                s.B = bits; s.DB = Val.ToDouble(s.Type, bits);
                if (s.B < s.A) { long t = s.A; s.A = s.B; s.B = t; }
                if (s.DB < s.DA) { double t = s.DA; s.DA = s.DB; s.DB = t; }
            }
            return true;
        }

        void StartScan(bool first)
        {
            if (proc == null || Scanning) return;
            ScanSpec s = new ScanSpec();
            if (!BuildSpec(s)) return;
            bool pause = chkPause.Checked;
            Scanner sc = scanner; Proc p = proc;
            DateTime t0 = DateTime.UtcNow;
            lblStatus.Text = "Scanning...";
            scanThread = new Thread(delegate()
            {
                if (pause) p.Suspend();
                try { if (first) sc.First(s); else sc.Next(s); }
                catch (Exception ex) { sc.Error = ex.Message; }
                finally { if (pause) p.Resume(); }
                scanMs = (DateTime.UtcNow - t0).TotalMilliseconds;
            });
            scanThread.IsBackground = true;
            scanThread.Start();
            UpdateUi();
        }

        double scanMs;

        void ScanFinished()
        {
            scanThread = null;
            bar.Value = 0;
            ResultSet rs = scanner.Results;
            if (scanner.Error != null) lblStatus.Text = "Scan failed: " + scanner.Error;
            else if (scanner.Cancel) lblStatus.Text = "Scan cancelled. Previous results kept.";
            firstDone = rs != null;
            ShowResults();
            if (rs != null && scanner.Error == null && !scanner.Cancel)
            {
                string n = rs.Count.ToString("N0", CultureInfo.InvariantCulture);
                double mb = scanner.Total / 1048576.0;
                if (rs.Snapshot)
                    lblStatus.Text = "Captured " + n + " candidates (" + mb.ToString("F0") + " MB) in " + scanMs.ToString("F0") +
                        " ms. Change the value in game, then use Next Scan with Increased, Decreased, Changed or Unchanged.";
                else
                    lblStatus.Text = n + " matches in " + scanMs.ToString("F0") + " ms." +
                        (rs.Count > 50 ? " Change the value in game and run Next Scan to narrow it down, or let Insight sort them by behaviour." :
                         rs.Count > 0 ? " Double-click a row to add it to the address list." : " Nothing matched. Try another value type, or New Scan.");
            }
            PopulateScanTypes();
            UpdateUi();
        }

        void ShowResults()
        {
            ResultSet rs = scanner == null ? null : scanner.Results;
            shown = rs == null ? new List<Found>() : scanner.Peek(ShowMax);
            lvFound.VirtualListSize = shown.Count;
            lvFound.Invalidate();
            long count = rs == null ? 0 : rs.Count;
            lblFound.Text = "Found: " + count.ToString("N0", CultureInfo.InvariantCulture) +
                (rs != null && rs.Snapshot ? "  (not listed until narrowed)" : count > ShowMax ? "  (showing first " + ShowMax.ToString("N0", CultureInfo.InvariantCulture) + ")" : "");
        }

        void NewScan()
        {
            if (scanner != null) scanner.Reset();
            firstDone = false;
            ShowResults();
            PopulateScanTypes();
            lblStatus.Text = "Ready for a new scan.";
            UpdateUi();
        }

        ValType ScanType { get { return scanner != null && scanner.Results != null ? scanner.Results.Type : (ValType)cmbType.SelectedIndex; } }

        void FoundItem(object sender, RetrieveVirtualItemEventArgs e)
        {
            Found f = e.ItemIndex < shown.Count ? shown[e.ItemIndex] : new Found();
            ValType t = ScanType;
            long live = 0;
            bool ok = proc != null && proc.ReadVal(f.Addr, t, out live);
            e.Item = new ListViewItem(new string[] { f.Addr.ToString("X"), ok ? Val.Format(t, live) : "??", Val.Format(t, f.Bits) });
            e.Item.ForeColor = ok && live != f.Bits ? Theme.Orange : Theme.White; // orange = changed since the scan
        }

        // ------------------------------------------------------------------ address list

        void AddEntry(ulong addr, ValType t, string desc)
        {
            foreach (Entry x in table) if (x.Addr == addr && x.Type == t) return;
            Entry en = new Entry();
            en.Addr = addr; en.Type = t; en.Desc = desc;
            en.Item = new ListViewItem(new string[] { "", desc, addr.ToString("X"), Val.Names[(int)t], "" });
            en.Item.Tag = en;
            table.Add(en);
            lvTable.Items.Add(en.Item);
        }

        void AddFoundToTable()
        {
            ValType t = ScanType;
            foreach (int i in lvFound.SelectedIndices) if (i < shown.Count) AddEntry(shown[i].Addr, t, "No description");
            SetTab(false);
        }

        void AddInsightToTable()
        {
            foreach (int i in lvInsight.SelectedIndices)
                if (i < insight.Count) AddEntry(insight[i].Addr, tracker.Type, Tracker.Label(insight[i].Kind) + " (" + insight[i].Conf + "%)");
            SetTab(false);
        }

        void AddManual()
        {
            string s = Prompt.Ask(this, "Add address", "Address (hex), stored as " + Val.Names[cmbType.SelectedIndex] + ":", "");
            if (s == null) return;
            ulong a;
            s = s.Trim();
            if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) s = s.Substring(2);
            if (ulong.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out a)) AddEntry(a, (ValType)cmbType.SelectedIndex, "No description");
        }

        void EditValue()
        {
            if (lvTable.SelectedItems.Count == 0 || proc == null) return;
            Entry first = (Entry)lvTable.SelectedItems[0].Tag;
            long cur;
            string init = proc.ReadVal(first.Addr, first.Type, out cur) ? Val.Format(first.Type, cur) : "";
            string s = Prompt.Ask(this, "Change value", "New value:", init);
            if (s == null) return;
            foreach (ListViewItem it in lvTable.SelectedItems)
            {
                Entry en = (Entry)it.Tag;
                long bits; double tol;
                if (!Val.TryParse(en.Type, s, out bits, out tol)) continue;
                if (!proc.WriteVal(en.Addr, en.Type, bits)) lblStatus.Text = "Write failed at " + en.Addr.ToString("X") + " (memory is read-only or the process is protected).";
                en.FrozenBits = bits;
            }
        }

        void EditDesc()
        {
            if (lvTable.SelectedItems.Count == 0) return;
            Entry en = (Entry)lvTable.SelectedItems[0].Tag;
            string s = Prompt.Ask(this, "Description", "Description:", en.Desc);
            if (s == null) return;
            en.Desc = s; en.Item.SubItems[1].Text = s;
        }

        void RemoveSelected()
        {
            List<ListViewItem> sel = new List<ListViewItem>();
            foreach (ListViewItem it in lvTable.SelectedItems) sel.Add(it);
            foreach (ListViewItem it in sel) { table.Remove((Entry)it.Tag); lvTable.Items.Remove(it); }
        }

        void SaveTable()
        {
            using (SaveFileDialog d = new SaveFileDialog())
            {
                d.Filter = "Flare table (*.flare)|*.flare"; d.FileName = (proc == null ? "table" : proc.Name) + ".flare";
                if (d.ShowDialog(this) != DialogResult.OK) return;
                List<string> lines = new List<string>();
                foreach (Entry en in table) lines.Add(en.Addr.ToString("X") + "\t" + (int)en.Type + "\t" + en.Desc.Replace('\t', ' '));
                File.WriteAllLines(d.FileName, lines.ToArray());
            }
        }

        void LoadTable()
        {
            using (OpenFileDialog d = new OpenFileDialog())
            {
                d.Filter = "Flare table (*.flare)|*.flare";
                if (d.ShowDialog(this) != DialogResult.OK) return;
                foreach (string line in File.ReadAllLines(d.FileName))
                {
                    string[] p = line.Split('\t');
                    ulong a; int t;
                    if (p.Length < 3 || !ulong.TryParse(p[0], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out a)) continue;
                    if (!int.TryParse(p[1], out t) || t < 0 || t > 5) continue;
                    AddEntry(a, (ValType)t, p[2]);
                }
            }
        }

        // ------------------------------------------------------------------ insight

        void ToggleTracking()
        {
            if (tracker.Running) { StopTracking(); UpdateUi(); return; }
            if (proc == null) { lblInsight.Text = "Open a process first."; return; }
            List<Found> list;
            ValType t = ScanType;
            if (scanner.Results != null && !scanner.Results.Snapshot && scanner.Results.Count > 0) list = scanner.Peek(TrackMax);
            else
            {
                list = new List<Found>();
                foreach (Entry en in table) if (en.Type == t) { Found f; f.Addr = en.Addr; f.Bits = 0; list.Add(f); }
            }
            if (list.Count == 0)
            {
                lblInsight.Text = "Nothing to track yet. Run a scan that lists results first (after Unknown initial value, do one Next Scan), or add addresses to the address list.";
                return;
            }
            tracker.Start(proc, list, t);
            for (int i = 0; i < 5; i++) Native.RegisterHotKey(Handle, 100 + i, 0x1 | 0x2, (uint)('1' + i)); // Ctrl+Alt+1..5
            btnMove.Text = "Moving: not set";
            btnIdle.Text = "Idle: off"; btnIdle.Primary = false;
            UpdateUi();
        }

        void StopTracking()
        {
            if (!tracker.Running) return;
            tracker.Stop();
            if (IsHandleCreated) for (int i = 0; i < 5; i++) Native.UnregisterHotKey(Handle, 100 + i);
        }

        void ToggleIdle()
        {
            if (!tracker.Running) return;
            tracker.Idle = !tracker.Idle;
            btnIdle.Text = tracker.Idle ? "Idle: ON" : "Idle: off";
            btnIdle.Primary = tracker.Idle;
        }

        /// <summary>Reads the expected-range boxes. An empty or unreadable box means no limit on that side.</summary>
        void ApplyRange()
        {
            double lo, hi;
            if (!double.TryParse(fldMin.Value.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out lo)) lo = double.NegativeInfinity;
            if (!double.TryParse(fldMax.Value.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out hi)) hi = double.PositiveInfinity;
            if (hi < lo) { double t = lo; lo = hi; hi = t; }
            tracker.RangeLo = lo; tracker.RangeHi = hi;
            RefreshInsight();
        }

        void ToggleMoving()
        {
            if (!tracker.Running) return;
            tracker.SetMoving(!tracker.Moving);
            btnMove.Text = tracker.Moving ? "Moving: YES" : "Moving: no";
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x312) // WM_HOTKEY
            {
                int id = m.WParam.ToInt32() - 100;
                if (id >= 0 && id < 3) tracker.Mark(id);
                else if (id == 3) ToggleMoving();
                else if (id == 4) ToggleIdle();
            }
            base.WndProc(ref m);
        }

        void RefreshInsight()
        {
            if (tracker.C.Length == 0) return;
            int f = cmbFilter.SelectedIndex;
            List<Cand> v = new List<Cand>();
            IList<Cand> src;
            if (f == 1) { tracker.ClassifyAll(); src = tracker.C; } // "Everything" is the only view that needs the static ones
            else src = tracker.ClassifyActive();
            foreach (Cand c in src)
            {
                bool keep = f == 0 ? c.Kind != Kind.Unknown && c.Kind != Kind.Static
                          : f == 1 ? true
                          : c.Kind == (Kind)(f - 2 + (int)Kind.Health);
                if (keep) v.Add(c);
            }
            v.Sort(delegate(Cand a, Cand b)
            {
                int ra = a.Kind == Kind.Static || a.Kind == Kind.Unknown ? 1 : 0, rb = b.Kind == Kind.Static || b.Kind == Kind.Unknown ? 1 : 0;
                if (ra != rb) return ra - rb;
                if (b.Conf != a.Conf) return b.Conf - a.Conf;
                return a.Changes != b.Changes ? a.Changes - b.Changes : a.Addr.CompareTo(b.Addr); // quieter values first
            });
            if (v.Count > 2000) v.RemoveRange(2000, v.Count - 2000);
            insight = v;
            lvInsight.VirtualListSize = v.Count;
            lvInsight.Invalidate();
            int[] mk = tracker.Marks;
            lblInsight.Text = (tracker.Running ? "Tracking " : "Stopped. Tracked ") + tracker.C.Length.ToString("N0", CultureInfo.InvariantCulture) + " values for " +
                (int)tracker.Clock.Elapsed.TotalSeconds + " s at " + (1000 / tracker.Period) + " samples/s, " + tracker.CostMs.ToString("F2", CultureInfo.InvariantCulture) + " ms per pass.   Marks: " +
                mk[0] + " took damage, " + mk[1] + " dealt damage, " + mk[2] + " money.   Idle: " + (tracker.IdleTicks * tracker.Period / 1000) + " s.   Showing " + v.Count.ToString("N0", CultureInfo.InvariantCulture) + ".";
        }

        void InsightItem(object sender, RetrieveVirtualItemEventArgs e)
        {
            if (e.ItemIndex >= insight.Count) { e.Item = new ListViewItem(new string[] { "", "", "", "", "" }); return; }
            Cand c = insight[e.ItemIndex];
            string val = Val.IsFloat(tracker.Type) ? c.Last.ToString("G7", CultureInfo.InvariantCulture) : ((long)c.Last).ToString(CultureInfo.InvariantCulture);
            e.Item = new ListViewItem(new string[] { c.Addr.ToString("X"), val, Tracker.Label(c.Kind), c.Conf + "%", c.Why });
            e.Item.ForeColor = c.Conf >= 70 && c.Kind != Kind.Static ? Theme.Orange : Theme.White;
        }

        // ------------------------------------------------------------------ heartbeat

        void OnTick()
        {
            ticks++;
            if (Scanning)
            {
                bar.Value = Math.Max(0.01, scanner.Progress);
                if (!scanThread.IsAlive) ScanFinished();
            }
            if (proc == null) return;
            foreach (Entry en in table) if (en.Frozen) proc.WriteVal(en.Addr, en.Type, en.FrozenBits);
            if (ticks % 5 == 0)
            {
                if (!Scanning && !proc.Alive)
                {
                    string n = proc.Name;
                    Detach();
                    lblStatus.Text = n + " has closed.";
                    return;
                }
                foreach (Entry en in table)
                {
                    long bits;
                    string s = proc.ReadVal(en.Addr, en.Type, out bits) ? Val.Format(en.Type, bits) : "??";
                    if (en.Item.SubItems[4].Text != s) en.Item.SubItems[4].Text = s;
                }
                if (shown.Count > 0 && !Scanning) lvFound.Invalidate();
            }
            if (ticks % 10 == 0 && tracker.Running && pnlInsight.Visible) RefreshInsight();
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            try { split.Panel1MinSize = Theme.S(250); split.Panel2MinSize = Theme.S(130); } catch { } // sizes WinForms does not scale itself
            if (DemoPid == 0) return;
            if (DemoShot != null) TopMost = true;
            Attach(DemoPid, "Target");
            if (DemoBetween != null)
            {
                string[] ab = DemoBetween.Split(':');
                cmbScan.SelectedIndex = scanChoices.IndexOf(Cmp.Between);
                fldValue.Value = ab[0]; fldValue2.Value = ab[1];
                StartScan(true);
                while (Scanning) { Thread.Sleep(20); OnTick(); }
            }
            if (DemoTrack) { SetTab(true); ToggleTracking(); }
            System.Windows.Forms.Timer t = new System.Windows.Forms.Timer();
            t.Interval = DemoDelay;
            t.Tick += delegate
            {
                t.Stop();
                if (DemoTrack) RefreshInsight();
                if (DemoShot != null)
                    using (Bitmap b = new Bitmap(Width, Height))
                    {
                        Activate(); Refresh();
                        using (Graphics g = Graphics.FromImage(b)) g.CopyFromScreen(Location, Point.Empty, Size);
                        b.Save(DemoShot, System.Drawing.Imaging.ImageFormat.Png);
                    }
                Close();
            };
            t.Start();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            timer.Stop();
            Detach();
            base.OnFormClosing(e);
        }
    }

    static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            try { Native.SetProcessDPIAware(); } catch { }
            using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) Theme.K = g.DpiX / 96f;
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            MainForm f = new MainForm();
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "--pid" && i + 1 < args.Length) f.DemoPid = int.Parse(args[++i]);
                else if (args[i] == "--between" && i + 1 < args.Length) f.DemoBetween = args[++i];
                else if (args[i] == "--shot" && i + 1 < args.Length) f.DemoShot = args[++i];
                else if (args[i] == "--delay" && i + 1 < args.Length) f.DemoDelay = int.Parse(args[++i]);
                else if (args[i] == "--track") f.DemoTrack = true;
            }
            Application.Run(f);
        }
    }
}
