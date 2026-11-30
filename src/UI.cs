using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;

namespace Flare
{
    /// <summary>The whole palette: #000000, #FF6400, #FFFFFF.</summary>
    static class Theme
    {
        public static readonly Color Black = Color.FromArgb(0, 0, 0);
        public static readonly Color Orange = Color.FromArgb(0xFF, 0x64, 0x00);
        public static readonly Color White = Color.FromArgb(255, 255, 255);
        public static readonly Font Ui = new Font("Segoe UI", 9f);
        public static readonly Font Bold = new Font("Segoe UI", 9f, FontStyle.Bold);
        public static readonly Font Mono = new Font("Consolas", 9.75f);

        /// <summary>Display scale (1.0 at 96 DPI). Layout is written for 96 DPI and scaled by WinForms;
        /// S() covers the few sizes WinForms does not scale itself.</summary>
        public static float K = 1f;
        public static int S(int px) { return (int)Math.Round(px * K); }

        public static void Window(Form f)
        {
            f.AutoScaleDimensions = new SizeF(96f, 96f);
            f.AutoScaleMode = AutoScaleMode.Dpi;
            f.BackColor = Black; f.ForeColor = White; f.Font = Ui;
            f.HandleCreated += delegate
            {
                try
                {
                    int on = 1, black = 0x000000, orange = 0x0064FF, white = 0xFFFFFF; // COLORREF is BGR
                    Native.DwmSetWindowAttribute(f.Handle, 20, ref on, 4);     // dark title bar
                    Native.DwmSetWindowAttribute(f.Handle, 35, ref black, 4);  // caption colour (Win11)
                    Native.DwmSetWindowAttribute(f.Handle, 34, ref orange, 4); // border colour
                    Native.DwmSetWindowAttribute(f.Handle, 36, ref white, 4);  // caption text
                }
                catch { }
            };
        }

        public static Label Text(string s, int x, int y)
        {
            Label l = new Label();
            l.Text = s; l.AutoSize = true; l.Location = new Point(x, y);
            l.ForeColor = White; l.BackColor = Black;
            return l;
        }

        public static CheckBox Check(string s, int x, int y, bool on)
        {
            CheckBox c = new CheckBox();
            c.Text = s; c.AutoSize = true; c.Location = new Point(x, y); c.Checked = on;
            c.FlatStyle = FlatStyle.Flat; c.ForeColor = White; c.BackColor = Black;
            c.FlatAppearance.BorderColor = Orange;
            c.FlatAppearance.CheckedBackColor = Black;
            c.FlatAppearance.MouseOverBackColor = Black;
            c.FlatAppearance.MouseDownBackColor = Orange;
            return c;
        }
    }

    sealed class FlareButton : Button
    {
        bool primary, hover;

        public FlareButton(string text, int x, int y, int w, int h, bool primary)
        {
            this.primary = primary;
            Text = text; SetBounds(x, y, w, h);
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderColor = Theme.Orange;
            FlatAppearance.BorderSize = 1;
            Font = primary ? Theme.Bold : Theme.Ui;
            Cursor = Cursors.Hand;
            Paint2();
        }

        public bool Primary { get { return primary; } set { primary = value; Paint2(); } }

        void Paint2()
        {
            bool fill = primary != hover; // primary inverts on hover, secondary fills on hover
            Color bg = fill ? Theme.Orange : Theme.Black;
            if (primary && hover) bg = Theme.White;
            BackColor = bg;
            ForeColor = bg == Theme.Black ? Theme.White : Theme.Black;
            FlatAppearance.MouseOverBackColor = bg;
            FlatAppearance.MouseDownBackColor = Theme.White;
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Paint2(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; Paint2(); base.OnMouseLeave(e); }
    }

    /// <summary>Black text box with a 1px orange frame.</summary>
    sealed class Field : Panel
    {
        public TextBox Box = new TextBox();

        public Field(int x, int y, int w)
        {
            SetBounds(x, y, w, 26);
            BackColor = Theme.Orange;
            Padding = new Padding(1);
            Panel inner = new Panel();
            inner.Dock = DockStyle.Fill; inner.BackColor = Theme.Black; inner.Padding = new Padding(5, 4, 5, 0);
            Box.BorderStyle = BorderStyle.None; Box.BackColor = Theme.Black; Box.ForeColor = Theme.White;
            Box.Font = Theme.Mono; Box.Dock = DockStyle.Fill;
            inner.Controls.Add(Box);
            Controls.Add(inner);
        }

        public string Value { get { return Box.Text; } set { Box.Text = value; } }
    }

    sealed class FlareCombo : ComboBox
    {
        public FlareCombo(int x, int y, int w)
        {
            SetBounds(x, y, w, 24);
            DropDownStyle = ComboBoxStyle.DropDownList;
            FlatStyle = FlatStyle.Flat;
            DrawMode = DrawMode.OwnerDrawFixed;
            ItemHeight = Theme.S(18);
            BackColor = Theme.Black; ForeColor = Theme.White;
        }

        protected override void OnDrawItem(DrawItemEventArgs e)
        {
            bool sel = (e.State & DrawItemState.Selected) != 0 && (e.State & DrawItemState.ComboBoxEdit) == 0;
            using (SolidBrush b = new SolidBrush(sel ? Theme.Orange : Theme.Black)) e.Graphics.FillRectangle(b, e.Bounds);
            if (e.Index >= 0)
                TextRenderer.DrawText(e.Graphics, Items[e.Index].ToString(), Font, e.Bounds, sel ? Theme.Black : Theme.White,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        }
    }

    /// <summary>Progress line: a thin orange rule that fills while a scan runs.</summary>
    sealed class Bar : Control
    {
        double v;
        public Bar() { DoubleBuffered = true; BackColor = Theme.Black; }
        public double Value { get { return v; } set { if (value != v) { v = value; Invalidate(); } } }

        protected override void OnPaint(PaintEventArgs e)
        {
            using (SolidBrush b = new SolidBrush(Theme.Orange))
            {
                e.Graphics.FillRectangle(b, 0, Height - 1, Width, 1);
                if (v > 0) e.Graphics.FillRectangle(b, 0, 0, (int)(Width * v), Height);
            }
        }
    }

    /// <summary>Details-view list drawn entirely in the palette.</summary>
    class FlareList : ListView
    {
        public FlareList()
        {
            View = View.Details; FullRowSelect = true; HideSelection = false; MultiSelect = true;
            BackColor = Theme.Black; ForeColor = Theme.White; BorderStyle = BorderStyle.FixedSingle;
            Font = Theme.Mono; OwnerDraw = true; DoubleBuffered = true;
            HeaderStyle = ColumnHeaderStyle.Nonclickable;
        }

        public void Cols(params object[] nameWidth)
        {
            for (int i = 0; i < nameWidth.Length; i += 2) Columns.Add((string)nameWidth[i], Theme.S((int)nameWidth[i + 1]));
        }

        bool filling;
        int dropLine = -1;

        /// <summary>Row index a drag would insert before (Items.Count = after the last row), -1 for none.</summary>
        public int DropLine { get { return dropLine; } set { if (value != dropLine) { dropLine = value; Invalidate(); } } }

        /// <summary>Stretch the last column so no unthemed header strip is left over.</summary>
        void FillLast()
        {
            if (filling || !IsHandleCreated || Columns.Count == 0) return;
            filling = true;
            int w = Width - SystemInformation.VerticalScrollBarWidth - 4; // always leave room for the scrollbar
            for (int i = 0; i < Columns.Count - 1; i++) w -= Columns[i].Width;
            if (w > Theme.S(60) && Columns[Columns.Count - 1].Width != w) Columns[Columns.Count - 1].Width = w;
            filling = false;
        }

        protected override void OnResize(EventArgs e) { base.OnResize(e); FillLast(); }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try
            {
                Native.SetWindowTheme(Handle, "DarkMode_Explorer", null); // dark scrollbars
                IntPtr header = Native.SendMessage(Handle, 0x101F, IntPtr.Zero, IntPtr.Zero);
                if (header != IntPtr.Zero) Native.SetWindowTheme(header, "DarkMode_ItemsView", null);
            }
            catch { }
            FillLast();
        }

        protected override void WndProc(ref Message m)
        {
            // A double click should edit, not toggle the freeze box.
            if (m.Msg == 0x203 && CheckBoxes) { OnDoubleClick(EventArgs.Empty); return; }
            base.WndProc(ref m);
        }

        protected override void OnDrawColumnHeader(DrawListViewColumnHeaderEventArgs e)
        {
            using (SolidBrush b = new SolidBrush(Theme.Black)) e.Graphics.FillRectangle(b, e.Bounds);
            using (SolidBrush o = new SolidBrush(Theme.Orange)) e.Graphics.FillRectangle(o, e.Bounds.X, e.Bounds.Bottom - 1, e.Bounds.Width, 1);
            Rectangle r = e.Bounds; r.X += 4; r.Width -= 4;
            TextRenderer.DrawText(e.Graphics, e.Header.Text, Theme.Bold, r, Theme.Orange,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        }

        protected override void OnDrawItem(DrawListViewItemEventArgs e) { }

        protected override void OnDrawSubItem(DrawListViewSubItemEventArgs e)
        {
            bool sel = e.Item.Selected;
            Color fg = sel ? Theme.Black : e.Item.ForeColor;
            using (SolidBrush b = new SolidBrush(sel ? Theme.Orange : Theme.Black)) e.Graphics.FillRectangle(b, e.Bounds);
            Rectangle r = e.Bounds;
            if (e.ColumnIndex == 0 && CheckBoxes)
            {
                int bs = Theme.S(12);
                Rectangle box = new Rectangle(r.X + 4, r.Y + (r.Height - bs) / 2, bs, bs);
                using (Pen p = new Pen(sel ? Theme.Black : Theme.Orange)) e.Graphics.DrawRectangle(p, box);
                if (e.Item.Checked)
                    using (SolidBrush b = new SolidBrush(sel ? Theme.Black : Theme.Orange))
                        e.Graphics.FillRectangle(b, box.X + 3, box.Y + 3, bs - 5, bs - 5);
                r.X += bs + 8; r.Width -= bs + 8;
            }
            r.X += 4; r.Width -= 4;
            TextRenderer.DrawText(e.Graphics, e.SubItem.Text, Font, r, fg,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            if (dropLine >= 0 && !VirtualMode)
            {
                bool above = e.ItemIndex == dropLine, below = dropLine >= Items.Count && e.ItemIndex == Items.Count - 1;
                if (above || below)
                    using (SolidBrush b = new SolidBrush(Theme.White))
                        e.Graphics.FillRectangle(b, e.Bounds.X, above ? e.Bounds.Y : e.Bounds.Bottom - 2, e.Bounds.Width, 2);
            }
        }
    }

    /// <summary>Two stacked panes with a bar between them that can be dragged up and down.</summary>
    sealed class FlareSplit : SplitContainer
    {
        bool hover;

        public FlareSplit()
        {
            Orientation = Orientation.Horizontal; Dock = DockStyle.Fill; TabStop = false;
            BackColor = Theme.Black; Panel1.BackColor = Theme.Black; Panel2.BackColor = Theme.Black;
            SplitterWidth = 7;
            DoubleBuffered = true;
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Rectangle r = SplitterRectangle;
            using (SolidBrush o = new SolidBrush(Theme.Orange))
            {
                if (hover) { e.Graphics.FillRectangle(o, r); return; }
                int mid = r.Y + r.Height / 2, grip = Theme.S(48);
                e.Graphics.FillRectangle(o, r.X, mid, r.Width, 1);
                e.Graphics.FillRectangle(o, r.X + (r.Width - grip) / 2, mid - 1, grip, 3);
            }
        }
    }

    static class Prompt
    {
        public static string Ask(IWin32Window owner, string title, string label, string initial)
        {
            using (Form f = new Form())
            {
                Theme.Window(f);
                f.Text = title; f.FormBorderStyle = FormBorderStyle.FixedDialog; f.StartPosition = FormStartPosition.CenterParent;
                f.MinimizeBox = false; f.MaximizeBox = false; f.ShowInTaskbar = false; f.ClientSize = new Size(360, 116);
                Field box = new Field(14, 36, 332);
                box.Value = initial;
                FlareButton ok = new FlareButton("OK", 166, 76, 86, 28, true);
                FlareButton cancel = new FlareButton("Cancel", 260, 76, 86, 28, false);
                ok.DialogResult = DialogResult.OK; cancel.DialogResult = DialogResult.Cancel;
                f.AcceptButton = ok; f.CancelButton = cancel;
                f.Controls.Add(Theme.Text(label, 12, 12)); f.Controls.Add(box); f.Controls.Add(ok); f.Controls.Add(cancel);
                f.Shown += delegate { box.Box.Focus(); box.Box.SelectAll(); };
                return f.ShowDialog(owner) == DialogResult.OK ? box.Value : null;
            }
        }
    }

    sealed class ProcessDialog : Form
    {
        struct Row { public int Pid; public string Name, Title; }

        List<Row> all = new List<Row>(), view = new List<Row>();
        FlareList list = new FlareList();
        Field filter = new Field(12, 12, 436);
        public int Pid;
        public string ProcName;

        public ProcessDialog()
        {
            Theme.Window(this);
            Text = "Select process"; StartPosition = FormStartPosition.CenterParent; ClientSize = new Size(460, 480);
            MinimizeBox = false; MaximizeBox = false; ShowInTaskbar = false; FormBorderStyle = FormBorderStyle.FixedDialog;
            list.SetBounds(12, 46, 436, 384);
            list.Cols("Process", 150, "PID", 60, "Window", 200);
            list.MultiSelect = false; list.VirtualMode = true;
            list.RetrieveVirtualItem += delegate(object s, RetrieveVirtualItemEventArgs e)
            {
                Row r = view[e.ItemIndex];
                e.Item = new ListViewItem(new string[] { r.Name, r.Pid.ToString(), r.Title });
                e.Item.ForeColor = r.Title.Length > 0 ? Theme.White : Theme.Orange;
            };
            list.DoubleClick += delegate { Accept(); };
            FlareButton ok = new FlareButton("Open", 268, 440, 86, 28, true);
            FlareButton cancel = new FlareButton("Cancel", 362, 440, 86, 28, false);
            ok.Click += delegate { Accept(); };
            cancel.DialogResult = DialogResult.Cancel; CancelButton = cancel; AcceptButton = ok;
            Controls.Add(filter); Controls.Add(list); Controls.Add(ok); Controls.Add(cancel);
            Controls.Add(Theme.Text("White = has a window. Type to filter.", 12, 446));
            filter.Box.TextChanged += delegate { Apply(); };

            int me = Process.GetCurrentProcess().Id;
            foreach (Process p in Process.GetProcesses())
            {
                try
                {
                    if (p.Id <= 4 || p.Id == me) continue;
                    Row r; r.Pid = p.Id; r.Name = p.ProcessName; r.Title = p.MainWindowTitle ?? "";
                    all.Add(r);
                }
                catch { }
                finally { p.Dispose(); }
            }
            all.Sort(delegate(Row a, Row b)
            {
                int wa = a.Title.Length > 0 ? 0 : 1, wb = b.Title.Length > 0 ? 0 : 1;
                return wa != wb ? wa - wb : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
            });
            Apply();
            Shown += delegate { filter.Box.Focus(); };
        }

        void Apply()
        {
            string q = filter.Value.Trim();
            view.Clear();
            foreach (Row r in all)
                if (q.Length == 0 || r.Name.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0 || r.Title.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0)
                    view.Add(r);
            list.VirtualListSize = view.Count;
            list.Invalidate();
        }

        void Accept()
        {
            int i = list.SelectedIndices.Count > 0 ? list.SelectedIndices[0] : (view.Count == 1 ? 0 : -1);
            if (i < 0) return;
            Pid = view[i].Pid; ProcName = view[i].Name;
            DialogResult = DialogResult.OK;
        }
    }
}
