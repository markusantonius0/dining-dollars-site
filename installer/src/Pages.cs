// The installer's pages, in order: what each one says, asks for and checks.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace DiningDollars
{
    public partial class Wizard
    {
        // Known semesters fill themselves in. Anything else starts empty, with a link to the school's calendar.
        const string CalendarUrl = "https://coursecatalog.benedictine.edu/academic-calendar/";
        static readonly DateTime[][] Semesters = { new[] { new DateTime(2027, 1, 13), new DateTime(2027, 5, 11) } };

        readonly Func<HttpMessageHandler> newHandler;
        public Action<string> OpenBrowser = LocalApp.OpenLink;           // tests answer in the browser's place
        public Func<string, string, Task<SchoolResult>> ReadSchool = LocalBrowser.Read;
        public Action<string, bool> InstallWeb = LocalApp.InstallWeb;    // tests leave this PC alone
        public Action<LocalData, bool, Action<int>> InstallHere = LocalApp.InstallHere;
        public DateTime Today = DateTime.Today;
        public int RetryDelayMs = 4000;

        readonly CancellationTokenSource stop = new CancellationTokenSource();
        CancellationTokenSource connecting;
        OAuth oauth;
        Setup setup;
        readonly Choices choices = new Choices();
        ExistingSite existing;
        string workersName, siteAddress;
        List<Named> zones = new List<Named>();
        bool canGoOn = true, installing;
        bool here; // only on this PC, without a website
        readonly LocalData before = LocalData.Load(); // what an earlier install on this PC saved
        string hereAddress = LocalApp.DefaultAddress;

        void BuildPages()
        {
            pages.Add(WelcomePage());
            pages.Add(PlacePage());
            pages.Add(ConnectPage());
            pages.Add(SchoolPage());
            pages.Add(SemesterPage());
            pages.Add(AddressPage());
            pages.Add(HereAddressPage());
            pages.Add(OwnerPage());
            pages.Add(InstallPage());
            pages.Add(DonePage());
        }

        static void Say(Label label, string text, Color color) { label.ForeColor = color; label.Text = text; }

        Page WelcomePage()
        {
            var page = new Page { Title = "Welcome", Subtitle = "See your dining dollars on your own private page", CanGoBack = false };
            page.AddText("This sets up a private page with your balance, what you can spend each week, and a chart of the semester. It checks TouchNet for you at 9 AM and 9 PM.");
            page.AddText("It's free. You need your school username and password. A website is optional.");
            page.AddText("Takes about 5 minutes. Click Next to start.", 12);
            page.Entering = delegate { canGoOn = true; };
            return page;
        }

        Page PlacePage()
        {
            var page = new Page { Title = "Where should it live?", Subtitle = "You can run this setup again later to change it" };
            var web = page.Add(new RadioButton { Text = "On my &website", AutoSize = true, Checked = true });
            var webText = page.AddText("Open it on your phone and any computer, even when this PC is off. Your website has to be on Cloudflare (free).");
            var pc = page.Add(new RadioButton { Text = "Only on this &PC", AutoSize = true }, 14);
            var pcText = page.AddText("No website or account needed. It only works on this PC, not on your phone or any other computer. It starts by itself with Windows.");
            foreach (var choice in new[] { web, pc }) choice.Font = new Font("Segoe UI Semibold", 10.5f);
            foreach (var text in new[] { webText, pcText }) { text.Margin = new Padding(20, 0, 0, 6); text.MaximumSize = new Size(Look.Width - 20, 0); text.ForeColor = Look.Soft; }
            page.First = web;
            if (before != null) { pc.Checked = true; page.First = pc; }
            page.Entering = delegate { canGoOn = true; };
            page.Leaving = delegate { here = pc.Checked; if (here) existing = null; return Task.FromResult(true); };
            return page;
        }

        Page ConnectPage()
        {
            var page = new Page { Title = "Connect to Cloudflare", Subtitle = "This lets Setup put the page on your account" };
            page.AddText("1.  Click the button. Your browser opens Cloudflare.");
            page.AddText("2.  Sign in if it asks.");
            page.AddText("3.  Click Authorize, then come back here.");
            var connect = page.Add(new Button { Text = "&Connect to Cloudflare", Size = new Size(230, 40), UseVisualStyleBackColor = true }, 12);
            connect.Font = new Font("Segoe UI Semibold", 10.5f);
            var status = page.AddText("", 6);
            var which = page.AddText("Which account is your website on?", 6);
            var accounts = page.Add(new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 340, AccessibleName = "Cloudflare account" });
            which.Visible = accounts.Visible = false;
            var note = page.AddText("Setup uses this once and disconnects when it's done.", 12);
            note.ForeColor = Look.Soft;
            page.First = connect;

            Func<Task> connectNow = async delegate
            {
                if (connecting != null) connecting.Cancel(); // clicked again: start over with a fresh page
                var mine = connecting = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                canGoOn = false; setup = null; existing = null;
                which.Visible = accounts.Visible = false;
                accounts.Items.Clear();
                connect.Text = "Open the page &again";
                Say(status, "Waiting for you in the browser...", Look.Soft);
                UpdateButtons();
                try
                {
                    oauth = new OAuth(ClientId.Value, newHandler());
                    string token = await oauth.Connect(OpenBrowser, mine.Token);
                    Say(status, "Connected. Looking at your account...", Look.Soft);
                    ComeForward();
                    var found = new Setup(new CloudflareApi(token, newHandler()), new HttpClient(newHandler()) { Timeout = TimeSpan.FromSeconds(15) }) { RetryDelayMs = RetryDelayMs };
                    var list = await found.Accounts();
                    if (mine.IsCancellationRequested) return;
                    if (list.Count == 0) throw new ConnectException("Setup found no website on that Cloudflare account. Add your domain to Cloudflare first, or connect again with the account it's on.");
                    setup = found;
                    foreach (var account in list) accounts.Items.Add(account);
                    accounts.SelectedIndex = 0;
                    which.Visible = accounts.Visible = list.Count > 1;
                    Say(status, list.Count > 1 ? "\u2713  Connected" : "\u2713  Connected to " + list[0].Name, Look.Good);
                    connect.Text = "&Connect again";
                    canGoOn = true;
                    UpdateButtons();
                    if (list.Count == 1) await GoNext(); // nothing left to ask here
                    else accounts.Select();
                }
                catch (OperationCanceledException) { }
                catch (Exception e)
                {
                    if (mine.IsCancellationRequested) return;
                    if (!(e is ConnectException || e is CloudflareException)) throw;
                    Say(status, e.Message, Look.Bad);
                    connect.Text = "&Connect to Cloudflare";
                    connect.Select();
                    ComeForward();
                }
            };
            connect.Click += async delegate { if (!busy) await connectNow(); };
            page.AddLink("I don't have an account: make a free one", "https://dash.cloudflare.com/sign-up");
            page.Skip = () => here;
            page.Entering = delegate { canGoOn = setup != null; };
            page.Leaving = async delegate
            {
                choices.AccountId = ((Named)accounts.SelectedItem).Id;
                try
                {
                    existing = await setup.FindSite(choices.AccountId);
                    if (existing == null)
                    {
                        zones = await setup.Zones(choices.AccountId);
                        workersName = await setup.WorkersName(choices.AccountId);
                    }
                    return true;
                }
                catch (CloudflareException e) { Say(status, e.Message, Look.Bad); return false; }
            };
            return page;
        }

        Page SchoolPage()
        {
            var page = new Page { Title = "School login", Subtitle = "The same one you use for TouchNet" };
            var already = page.AddText("");
            already.Font = new Font("Segoe UI Semibold", 9.75f);
            var username = page.AddField("School &username (like you@ravens.benedictine.edu)", new TextBox(), 340);
            var password = page.AddField("School &password", new TextBox { UseSystemPasswordChar = true }, 340);
            var show = page.Add(new CheckBox { Text = "&Show password", AutoSize = true });
            show.CheckedChanged += delegate { password.UseSystemPasswordChar = !show.Checked; };
            var status = page.AddText("", 8);
            var skip = page.Add(new LinkLabel { Text = "Continue without checking", AutoSize = true, LinkColor = Look.Accent, Visible = false });
            var note = page.AddText("", 10);
            note.ForeColor = Look.Soft;
            page.First = username;
            if (before != null) username.Text = before.Username;

            bool passed = false;
            Action changed = delegate
            {
                passed = false; choices.Cents = null;
                page.Next = "Check login"; skip.Visible = false;
                Say(status, "", Look.Soft);
                UpdateButtons();
            };
            username.TextChanged += delegate { changed(); };
            password.TextChanged += delegate { changed(); };
            skip.LinkClicked += async delegate { if (busy) return; passed = true; await GoNext(); };
            page.Entering = delegate
            {
                canGoOn = true;
                already.Text = existing == null ? "" : "Dining Dollars is already set up at " + existing.Address + ". This changes its school login and nothing else.";
                already.Visible = existing != null;
                note.Text = here ? "Your login is only used to read your balance. It's kept on this PC, locked to your Windows account, and only sent to the school."
                    : "Your login is only used to read your balance. It's kept as a secret in your own Cloudflare account, and never saved on this PC.";
                page.Next = passed ? "Next >" : "Check login";
            };
            page.Leaving = async delegate
            {
                if (passed) { choices.Username = username.Text; choices.Password = password.Text; return true; }
                if (username.Text.Trim() == "" || password.Text == "") { Say(status, "Type your school username and password.", Look.Bad); return false; }
                username.Enabled = password.Enabled = false;
                skip.Visible = false;
                Say(status, "Signing in to TouchNet to check. This can take 20 seconds...", Look.Soft);
                var result = await ReadSchool(username.Text, password.Text);
                username.Enabled = password.Enabled = true;
                if (result.Cents != null)
                {
                    choices.Cents = result.Cents;
                    passed = true;
                    page.Next = "Next >";
                    Say(status, "\u2713  That works. Your balance is " + (result.Cents.Value / 100m).ToString("$#,##0.00;-$#,##0.00", CultureInfo.InvariantCulture) + ".", Look.Good);
                }
                else
                {
                    Say(status, result.Problem, Look.Bad);
                    skip.Visible = !result.WrongPassword;
                    if (result.WrongPassword) { password.Select(); password.SelectAll(); }
                }
                return false; // stay, so he can read it
            };
            return page;
        }

        // A date box that stays empty until he picks a day.
        class DateBox : DateTimePicker
        {
            bool picked;
            public DateBox() { Format = DateTimePickerFormat.Custom; CustomFormat = " "; }
            public DateTime? Day { get { return picked ? Value.Date : (DateTime?)null; } }
            public void Pick(DateTime day) { Value = day; SetPicked(); }
            void SetPicked() { picked = true; CustomFormat = "MMMM d, yyyy"; }
            protected override void OnValueChanged(EventArgs e) { base.OnValueChanged(e); SetPicked(); }
            protected override void OnCloseUp(EventArgs e) { base.OnCloseUp(e); SetPicked(); }
        }

        Page SemesterPage()
        {
            var page = new Page { Title = "Your semester", Subtitle = "Used to work out what you can spend each week" };
            var start = page.AddField("Dining dollars you &started the semester with", new TextBox(), 120);
            var first = page.AddField("&First day of the semester", new DateBox(), 220);
            var last = page.AddField("&Last day of the semester", new DateBox(), 220);
            page.AddLink("Look up the dates on the Benedictine calendar", CalendarUrl);
            var later = page.Add(new CheckBox { Text = "I'll fill this in &later, on the page", AutoSize = true }, 12);
            var status = page.AddText("", 6);
            page.First = start;
            later.CheckedChanged += delegate { start.Enabled = first.Enabled = last.Enabled = !later.Checked; status.Text = ""; };
            foreach (var semester in Semesters)
                if (Today >= semester[0].AddDays(-45) && Today <= semester[1]) { first.Pick(semester[0]); last.Pick(semester[1]); }
            if (before != null && before.Settings != null)
            {
                object old = Json.Read(before.Settings);
                DateTime a = DateTime.ParseExact(Json.Text(old, "firstDay"), "yyyy-MM-dd", CultureInfo.InvariantCulture), b = DateTime.ParseExact(Json.Text(old, "lastDay"), "yyyy-MM-dd", CultureInfo.InvariantCulture);
                if (b >= Today) { start.Text = (Convert.ToDecimal(Json.Get(old, "startCents")) / 100m).ToString("0.##", CultureInfo.InvariantCulture); first.Pick(a); last.Pick(b); }
            }
            page.Skip = () => existing != null;
            page.Entering = delegate { canGoOn = true; };
            page.Leaving = delegate
            {
                string error = null;
                choices.Settings = later.Checked ? null : Setup.MakeSettings(start.Text, first.Day, last.Day, out error);
                Say(status, error ?? "", Look.Bad);
                return Task.FromResult(error == null);
            };
            return page;
        }

        Page AddressPage()
        {
            var page = new Page { Title = "Web address", Subtitle = "Where you'll open it on your phone or any computer" };
            var where = page.AddField("Put it &on", new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList }, 340);
            var nameLabel = page.AddText("", 8);
            var name = page.Add(new TextBox { Width = 220, Text = "diningdollars", AccessibleName = "Name for the address" });
            var make = page.AddLink("Open Cloudflare once so it makes your free address, then come back and click Next", "https://dash.cloudflare.com/?to=/:account/workers-and-pages", 8);
            page.AddText("Your address will be:", 14).ForeColor = Look.Soft;
            var preview = page.AddText("");
            preview.Font = new Font("Segoe UI Semibold", 12f);
            page.AddText("Your page shows this address at the top. Change the name to anything you like.").ForeColor = Look.Soft;
            var status = page.AddText("", 8);
            page.First = name;
            
            Action update = delegate
            {
                var zone = where.SelectedItem as Named;
                if (zone == null) return;
                bool free = zone.Id == null;
                nameLabel.Text = "Name in front of it";
                nameLabel.Visible = name.Visible = !free;
                make.Visible = free && workersName == null;
                string text = name.Text.Trim().ToLowerInvariant();
                preview.Text = free ? (workersName == null ? "Not made yet" : "dining-dollars." + workersName + ".workers.dev") : (text == "" ? "..." : text) + "." + zone.Name;
                status.Text = "";
                page.KeepOrder();
            };
            where.SelectedIndexChanged += delegate { update(); };
            name.TextChanged += delegate { update(); };
            page.Skip = () => here || existing != null;
            page.Entering = delegate
            {
                canGoOn = true;
                string picked = where.SelectedItem == null ? null : ((Named)where.SelectedItem).Name;
                where.Items.Clear();
                foreach (var zone in zones) where.Items.Add(zone);
                where.Items.Add(new Named { Name = "A free Cloudflare address (workers.dev)" });
                int same = picked == null ? -1 : where.FindStringExact(picked);
                where.SelectedIndex = same < 0 ? 0 : same;
                update();
                if (addressProblem != null) { Say(status, addressProblem, Look.Bad); addressProblem = null; }
            };
            page.Leaving = async delegate
            {
                var zone = (Named)where.SelectedItem;
                if (zone.Id == null && workersName == null)
                {
                    try { workersName = await setup.WorkersName(choices.AccountId); }
                    catch (CloudflareException e) { Say(status, e.Message, Look.Bad); return false; }
                    update();
                    // stay either way: he should see the address before going on
                    Say(status, workersName != null ? "" : "Cloudflare hasn't made your free address yet. Click the link above, wait for the page to open, then try again.", Look.Bad);
                    return false;
                }
                string text = name.Text.Trim().ToLowerInvariant();
                if (name.Visible && !Setup.IsAddressName(text))
                {
                    Say(status, "Use only letters, numbers and dashes, like diningdollars.", Look.Bad);
                    name.Select();
                    return false;
                }
                choices.Zone = zone.Id == null ? null : zone;
                choices.Name = text;
                return true;
            };
            return page;
        }
        string addressProblem;

        Page HereAddressPage()
        {
            var page = new Page { Title = "Web address", Subtitle = "What you type in your browser on this PC", Next = "Install" };
            var box = page.AddField("&Address", new TextBox { Text = before != null && before.Address != LocalApp.NoPermissionAddress ? before.Address : LocalApp.DefaultAddress }, 300);
            page.AddText("Keep this one or type any other, like dining.home. Your page shows it at the top.").ForeColor = Look.Soft;
            var only = page.AddText("This address only works on this PC.", 14);
            only.Font = new Font("Segoe UI Semibold", 9.75f);
            page.AddText("Your phone and other computers can't open it. If a real website has the same name, this PC opens Dining Dollars instead until you uninstall it.");
            page.AddText("Windows will ask if this app can make changes. Click Yes: that's what sets the address.", 6);
            var desktop = page.Add(new CheckBox { Text = "Put Dining Dollars on my &desktop too", AutoSize = true, Checked = true }, 12);
            var status = page.AddText("", 6);
            page.First = box;
            page.Skip = () => !here;
            page.Entering = delegate { canGoOn = true; };
            page.Leaving = delegate
            {
                // people paste whole addresses
                string text = System.Text.RegularExpressions.Regex.Replace(box.Text.Trim().ToLowerInvariant(), "^https?://|/.*$", "");
                bool good = LocalApp.IsLocalName(text);
                Say(status, good ? "" : "Use a name with a dot in it, like diningdollars.com. School and big company sites can't be used.", Look.Bad);
                if (good) { box.Text = hereAddress = text; addToDesktop = desktop.Checked; }
                return Task.FromResult(good);
            };
            return page;
        }

        Page OwnerPage()
        {
            var page = new Page { Title = "Who can open it", Subtitle = "Everyone else only sees a sign-in page", Next = "Install" };
            var box = page.AddField("The &email you use for Cloudflare", new TextBox(), 340);
            page.AddText("When you open your page, Cloudflare checks that it's you with this email. It remembers you for a month.", 6);
            var desktop = page.Add(new CheckBox { Text = "Put Dining Dollars on my &desktop too", AutoSize = true, Checked = true }, 12);
            var status = page.AddText("", 6);
            page.First = box;
            page.Skip = () => here || existing != null;
            page.Entering = delegate { canGoOn = true; };
            page.Leaving = delegate
            {
                bool good = Setup.IsEmail(box.Text.Trim());
                Say(status, good ? "" : "Type your email address, like you@example.com.", Look.Bad);
                choices.Email = box.Text.Trim();
                addToDesktop = desktop.Checked;
                return Task.FromResult(good);
            };
            return page;
        }
        bool addToDesktop;

        Page InstallPage()
        {
            const string ToDo = "      ", Now = "\u2192   ", Done = "\u2713   ";
            var page = new Page { Title = "Installing", Subtitle = "This takes about a minute" };
            var lines = new List<Label>();
            string[] names = null;
            for (int i = 0; i <= Setup.Steps.Length; i++) lines.Add(page.AddText(""));
            var bar = page.Add(new ProgressBar { Width = Look.Width, Height = 14, AccessibleName = "Progress" }, 10);
            var status = page.AddText("", 6);
            var plan = page.Add(new Button { Text = "&Open Cloudflare's page", Size = new Size(200, 32), UseVisualStyleBackColor = true, Visible = false });
            plan.Click += delegate { OpenBrowser("https://dash.cloudflare.com/?to=/:account/one"); };
            var instead = page.Add(new LinkLabel { Text = "Or skip this and use http://" + LocalApp.NoPermissionAddress + " instead", AutoSize = true, LinkColor = Look.Accent, Visible = false });
            instead.LinkClicked += async delegate { if (busy) return; hereAddress = LocalApp.NoPermissionAddress; await GoNext(); };

            Action<int> show = delegate(int step)
            {
                for (int i = 0; i < lines.Count; i++)
                {
                    lines[i].Visible = i < names.Length;
                    if (i >= names.Length) continue;
                    lines[i].ForeColor = i < step ? Look.Good : i == step ? Color.Black : Look.Soft;
                    lines[i].Text = (i < step ? Done : i == step ? Now : ToDo) + names[i];
                }
                bar.Maximum = names.Length;
                bar.Value = Math.Min(step, names.Length);
            };
            page.Entering = async delegate
            {
                page.Next = "Try again";
                canGoOn = true;
                var list = here ? new List<string>(LocalApp.HereSteps)
                    : new List<string>(existing == null ? Setup.Steps : Setup.UpdateSteps) { "Adding Dining Dollars to your Start menu" };
                names = list.ToArray();
                page.Title = title.Text = existing == null ? "Installing" : "Saving";
                await GoNext(); // starts by itself; the button is only for trying again
            };
            page.Leaving = async delegate
            {
                installing = true;
                plan.Visible = instead.Visible = false;
                Say(status, "", Look.Bad);
                show(0);
                try
                {
                    if (here)
                    {
                        siteAddress = hereAddress;
                        var data = new LocalData { Address = hereAddress, Username = choices.Username.Trim(), Password = choices.Password, Settings = choices.Settings ?? (before == null ? null : before.Settings) };
                        if (before != null) data.Readings.AddRange(before.Readings);
                        if (choices.Cents != null) data.AddReading(Plan.Now, choices.Cents.Value);
                        await Task.Run(() => InstallHere(data, addToDesktop, step => BeginInvoke(show, step)));
                    }
                    else
                    {
                        if (existing == null) siteAddress = await setup.Install(choices, show);
                        else { await setup.UpdateLogin(choices, show); siteAddress = existing.Address; }
                        show(names.Length - 1);
                        await Task.Run(() => InstallWeb(siteAddress, addToDesktop));
                    }
                    show(names.Length);
                    installing = false;
                    choices.Password = null;
                    if (oauth != null) await oauth.Disconnect();
                    return true;
                }
                catch (NeedsZeroTrustException)
                {
                    Say(status, "Cloudflare couldn't add the lock. On a new account, you first pick its free plan for sign-in pages: click the button, choose a team name and the Free plan (it may ask for a card, but Free costs nothing), then come back and click Try again.", Look.Bad);
                    plan.Visible = true;
                }
                catch (AddressTakenException e)
                {
                    addressProblem = e.Message;
                    Say(status, e.Message + " Click Back and pick another address.", Look.Bad);
                }
                catch (CloudflareException e) { Say(status, e.Message, Look.Bad); }
                catch (WindowsException e) { Say(status, e.Message, Look.Bad); instead.Visible = here && hereAddress != LocalApp.NoPermissionAddress; }
                catch (UnauthorizedAccessException) { Say(status, "Windows didn't let Setup add the app to your Start menu. Click Try again.", Look.Bad); }
                catch (System.IO.IOException) { Say(status, "Couldn't copy the app. If Dining Dollars is open, close it and click Try again.", Look.Bad); }
                return false;
            };
            return page;
        }

        Page DonePage()
        {
            var page = new Page { Title = "Dining Dollars is ready", Subtitle = "It's in your Start menu", Next = "Finish", CanGoBack = false, IsLast = true };
            var open = page.Add(new Button { Text = "&Open Dining Dollars", Size = new Size(230, 40), UseVisualStyleBackColor = true });
            open.Font = new Font("Segoe UI Semibold", 10.5f);
            open.Click += delegate { OpenBrowser((here ? "http://" : "https://") + siteAddress + "/"); };
            var signIn = page.AddText("", 8);
            var how = page.AddText("", 14);
            var address = page.AddText("");
            address.Font = new Font("Segoe UI Semibold", 12f);
            var copy = page.Add(new LinkLabel { Text = "Copy the address", AutoSize = true, LinkColor = Look.Accent });
            copy.LinkClicked += delegate
            {
                try { Clipboard.SetText((here ? "http://" : "https://") + siteAddress + "/"); copy.Text = "Copied"; }
                catch (System.Runtime.InteropServices.ExternalException) { copy.Text = "Couldn't copy. Try again."; }
            };
            page.AddText("New school password later? Run this setup again and type the new one.", 14).ForeColor = Look.Soft;
            page.First = open;
            page.Entering = delegate
            {
                canGoOn = true;
                address.Text = siteAddress;
                how.Text = here ? "Or type this in your browser on this PC:" : "On your phone, open this address and add it to your Home Screen:";
                signIn.Text = here ? "It only works on this PC, and it starts by itself with Windows. The icon by the clock shows it's on." : existing != null ? "Your new school login is saved." :
                    "The first time, sign in as " + choices.Email + ". Cloudflare emails you a code, or uses your Cloudflare sign-in. A brand new address can take a few minutes to start working.";
            };
            return page;
        }
    }
}
