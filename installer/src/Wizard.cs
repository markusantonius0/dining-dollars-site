// The installer window: title band, one page at a time, Back / Next / Cancel. The pages themselves are in Pages.cs.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace DiningDollars
{
    public static class Look
    {
        public static readonly Color Accent = Color.FromArgb(0x2f, 0x5d, 0x9e), Soft = Color.FromArgb(0x50, 0x5c, 0x6e),
            Good = Color.FromArgb(0x1d, 0x6f, 0x42), Bad = Color.FromArgb(0xb3, 0x26, 0x1e), Line = Color.FromArgb(0xd5, 0xdb, 0xe5);
        public const int Width = 560; // of the text on a page, before scaling
    }

    // One screen. Entering starts anything it needs; Leaving checks what he typed and says whether to go on.
    public class Page
    {
        public string Title, Subtitle, Next = "Next >";
        public Control First; // gets the cursor
        public readonly FlowLayoutPanel Body = new FlowLayoutPanel
        { FlowDirection = FlowDirection.TopDown, WrapContents = false, Dock = DockStyle.Fill, Padding = new Padding(28, 18, 20, 4), BackColor = Color.White };
        public Action Entering = delegate { };
        public Func<Task<bool>> Leaving = () => Task.FromResult(true);
        public Func<bool> Skip = () => false;
        public bool CanGoBack = true, IsLast;

        public T Add<T>(T control, int gapAbove = 0) where T : Control
        {
            control.Margin = new Padding(0, gapAbove, 0, 6);
            Body.Controls.Add(control);
            Order.Add(control);
            return control;
        }
        // Windows moves a control to the end when it is shown for the first time: put everything back in the order it was added.
        public readonly List<Control> Order = new List<Control>();
        public void KeepOrder()
        {
            for (int i = 0; i < Order.Count; i++) if (Body.Controls.GetChildIndex(Order[i]) != i) Body.Controls.SetChildIndex(Order[i], i);
        }
        public Label AddText(string text, int gapAbove = 0)
        {
            return Add(new Label { Text = text, AutoSize = true, MaximumSize = new Size(Look.Width, 0), UseMnemonic = false }, gapAbove);
        }
        // A label right above its box, so a screen reader reads them together.
        public T AddField<T>(string label, T box, int width) where T : Control
        {
            var text = Add(new Label { Text = label, AutoSize = true }, 8);
            text.Margin = new Padding(0, 8, 0, 2);
            box.Width = width;
            box.AccessibleName = label.Replace("&", "");
            return Add(box);
        }
        public LinkLabel AddLink(string text, string url, int gapAbove = 0)
        {
            var link = new LinkLabel { Text = text, AutoSize = true, LinkColor = Look.Accent, MaximumSize = new Size(Look.Width, 0), UseMnemonic = false };
            link.LinkClicked += delegate { LocalApp.OpenLink(url); };
            return Add(link, gapAbove);
        }
    }

    public partial class Wizard : Form
    {
        readonly Label title = new Label { AutoSize = true, Location = new Point(28, 14) };
        readonly Label subtitle = new Label { AutoSize = true, Location = new Point(29, 42), ForeColor = Look.Soft, UseMnemonic = false };
        readonly Panel holder = new Panel { Dock = DockStyle.Fill };
        readonly Button back = new Button { Text = "< &Back" }, next = new Button(), cancel = new Button { Text = "Cancel", DialogResult = DialogResult.None };
        readonly List<Page> pages = new List<Page>();
        int at = -1;
        bool busy, finished;

        public Wizard() : this(delegate { return new HttpClientHandler { AllowAutoRedirect = false }; }) { }

        // newHandler makes the connection to Cloudflare; the tests put a pretend one here
        public Wizard(Func<HttpMessageHandler> newHandler)
        {
            this.newHandler = newHandler;
            SuspendLayout();
            Text = "Dining Dollars Setup";
            Font = new Font("Segoe UI", 9.75f);
            AutoScaleDimensions = new SizeF(96, 96);
            AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(620, 510);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            Icon = new Icon(new System.IO.MemoryStream(Setup.ResourceBytes("app.ico")));

            var top = new Panel { Dock = DockStyle.Top, Height = 74, BackColor = Color.FromArgb(0xf3, 0xf6, 0xfa) };
            title.Font = new Font("Segoe UI Semibold", 13f);
            var picture = new PictureBox { Size = new Size(44, 44), Location = new Point(552, 14), SizeMode = PictureBoxSizeMode.Zoom, Image = new Icon(Icon, 256, 256).ToBitmap() };
            top.Controls.AddRange(new Control[] { title, subtitle, picture, new Panel { Dock = DockStyle.Bottom, Height = 1, BackColor = Look.Line } });

            var bottom = new Panel { Dock = DockStyle.Bottom, Height = 56, BackColor = Color.FromArgb(0xf3, 0xf6, 0xfa) };
            back.SetBounds(292, 13, 92, 30); next.SetBounds(390, 13, 112, 30); cancel.SetBounds(510, 13, 92, 30);
            back.TabIndex = 1; next.TabIndex = 0; cancel.TabIndex = 2;
            foreach (var button in new[] { back, next, cancel }) button.UseVisualStyleBackColor = true;
            bottom.Controls.AddRange(new Control[] { next, back, cancel, new Panel { Dock = DockStyle.Top, Height = 1, BackColor = Look.Line } });

            holder.TabIndex = 0; bottom.TabIndex = 1; top.TabIndex = 2;
            Controls.AddRange(new Control[] { holder, top, bottom });
            AcceptButton = next;
            CancelButton = cancel;
            back.Click += delegate { Go(-1); };
            next.Click += async delegate { await GoNext(); };
            cancel.Click += delegate { Close(); };
            FormClosing += OnClosingWindow;

            BuildPages();
            // every page is made and scaled up front, so nothing jumps when it appears
            foreach (var page in pages) { page.Body.Visible = false; holder.Controls.Add(page.Body); }
            ResumeLayout(true);
            Go(1);
        }

        public bool Quiet; // the tests' windows must not take the keyboard from whoever is using the PC
        protected override bool ShowWithoutActivation { get { return Quiet; } }
        protected override CreateParams CreateParams { get { var p = base.CreateParams; if (Quiet) p.ExStyle |= 0x08000000; return p; } } // WS_EX_NOACTIVATE
        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            // Windows shrinks a window that is bigger than the screen; the tests need the full size on any screen
            if (Quiet && m.Msg == 0x24) { System.Runtime.InteropServices.Marshal.WriteInt32(m.LParam, 32, 4000); System.Runtime.InteropServices.Marshal.WriteInt32(m.LParam, 36, 4000); }
        }
        void ComeForward() { if (!Quiet) Activate(); }

        Page Current { get { return pages[at]; } }

        void Go(int step)
        {
            if (at >= 0) Current.Body.Visible = false;
            do at += step; while (Current.Skip());
            var page = Current;
            title.Text = page.Title;
            subtitle.Text = page.Subtitle;
            page.Body.Visible = true;
            page.Entering();
            UpdateButtons();
            if (page.First != null && page.First.CanSelect) page.First.Select(); else next.Select();
        }

        void SetBusy(bool on) { busy = on; UpdateButtons(); }

        void UpdateButtons()
        {
            Current.KeepOrder();
            next.Text = Current.Next;
            next.Enabled = !busy && canGoOn;
            back.Visible = Current.CanGoBack && at > 0;
            back.Enabled = !busy;
            cancel.Visible = !Current.IsLast;
            UseWaitCursor = busy;
        }

        async Task GoNext()
        {
            if (busy) return;
            var page = Current;
            SetBusy(true);
            bool go = false;
            try { go = await page.Leaving(); }
            finally { if (!IsDisposed) SetBusy(false); }
            if (!go || IsDisposed || page != Current) return;
            if (page.IsLast) { finished = true; Close(); }
            else Go(1);
        }

        void OnClosingWindow(object sender, FormClosingEventArgs e)
        {
            if (finished || Current.IsLast || at == 0 || e.CloseReason != CloseReason.UserClosing) { Stop(); return; }
            string text = installing
                ? "Setup isn't finished yet. If you stop now, run it again later and it carries on from here.\n\nStop anyway?"
                : "Dining Dollars isn't set up yet.\n\nLeave the setup?";
            if (MessageBox.Show(this, text, Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes) Stop();
            else e.Cancel = true;
        }

        void Stop()
        {
            stop.Cancel();
            // give Cloudflare's access back, without keeping the window waiting
            if (oauth != null) try { Task.Run(() => oauth.Disconnect()).Wait(3000); } catch (AggregateException) { }
        }
    }
}
