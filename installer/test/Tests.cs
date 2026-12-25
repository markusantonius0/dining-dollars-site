// Drives the real installer window against a pretend Cloudflare. Touches nothing outside installer/out/.
//   Tests.exe <folder>   also saves a picture of every screen there
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web;
using System.Windows.Forms;

namespace DiningDollars
{
    class FakeCloudflare : HttpMessageHandler
    {
        public List<string> Log = new List<string>();
        public List<object> Accounts = new List<object> { Json.Map("id", "acc1", "name", "Sam's account") };
        public List<object> Zones = new List<object> { Json.Map("id", "zone1", "name", "samsmith.com", "account", Json.Map("id", "acc1", "name", "Sam's account")), Json.Map("id", "zone2", "name", "samsband.net", "account", Json.Map("id", "acc1", "name", "Sam's account")) };
        public List<object> Databases = new List<object>(), Apps = new List<object>(), Domains = new List<object>(), Scripts = new List<object>();
        public bool ZeroTrust = true;
        public string Subdomain, Challenge, UploadType, SchoolPassword = "right \"pass\" </script> \u00e9";
        public bool SubdomainOn, Revoked, ListsAccounts;
        public byte[] Upload;
        public object Schedules;
        public Dictionary<string, string> Secrets = new Dictionary<string, string>();
        public List<object> Sql = new List<object>();
        public int DnsMisses = 1, SiteStatus = 302;
        public Func<string, string> Break = _ => null; // "METHOD path" -> an error text, once per call

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
        {
            await Task.Yield();
            byte[] body = request.Content == null ? new byte[0] : await request.Content.ReadAsByteArrayAsync();
            string text = Encoding.UTF8.GetString(body), host = request.RequestUri.Host, path = Uri.UnescapeDataString(request.RequestUri.PathAndQuery).Replace("/client/v4", "");
            string call = request.Method + " " + path;
            Log.Add(host == "api.cloudflare.com" ? call : request.Method + " " + host + path);
            if (host == "dash.cloudflare.com") return OAuthReply(path, HttpUtility.ParseQueryString(text));
            if (host == "cloudflare-dns.com") return Reply(200, DnsMisses-- > 0 ? "{\"Status\":3}" : "{\"Status\":0,\"Answer\":[{\"data\":\"1.2.3.4\"}]}");
            if (host != "api.cloudflare.com") return Reply(SiteStatus, "");
            if (request.Headers.Authorization == null || request.Headers.Authorization.ToString() != "Bearer tok") return Fail(401, "Invalid access token");
            string broken = Break(call);
            if (broken != null) return Fail(broken.StartsWith("5") ? 500 : 400, broken);
            object json = null;
            if (request.Content is StringContent) json = Json.Read(text);
            object result = Answer(request.Method.Method, path, json, request, body);
            return result is HttpResponseMessage ? (HttpResponseMessage)result : Reply(200, Json.Write(Json.Map("success", true, "errors", new object[0], "result", result)));
        }

        HttpResponseMessage OAuthReply(string path, System.Collections.Specialized.NameValueCollection form)
        {
            if (path == "/oauth2/revoke") { Revoked = form["token"] == "tok"; return Reply(200, ""); }
            bool good = path == "/oauth2/token" && form["code"] == "good" && OAuth.Challenge(form["code_verifier"]) == Challenge && form["client_id"] == "test-client";
            return good ? Reply(200, "{\"access_token\":\"tok\",\"token_type\":\"bearer\"}") : Reply(400, "{\"error\":\"invalid_grant\"}");
        }

        object Answer(string method, string path, object json, HttpRequestMessage request, byte[] body)
        {
            const string A = "/accounts/acc1", S = A + "/workers/scripts/dining-dollars";
            if (path.StartsWith("/accounts?")) return ListsAccounts ? (object)Accounts : Fail(403, "Unauthorized");
            if (path.StartsWith("/zones?")) return Zones;
            if (path == A + "/workers/subdomain" && method == "GET") return Subdomain == null ? (object)Fail(404, "none") : Json.Map("subdomain", Subdomain);
            if (path == A + "/workers/scripts") return Scripts;
            if (path.StartsWith(A + "/workers/domains") && method == "GET") return Domains;
            if (path == A + "/workers/domains")
            {
                if (Json.Text(json, "hostname").StartsWith("taken.")) return Fail(409, "Hostname already has externally managed DNS records.");
                Domains.Add(json); return json;
            }
            if (path == S + "/subdomain" && method == "GET") return Json.Map("enabled", SubdomainOn);
            if (path == S + "/subdomain") { SubdomainOn = Json.Yes(json, "enabled"); return json; }
            if (path == S && method == "PUT")
            {
                Upload = body; UploadType = request.Content.Headers.ContentType.ToString();
                string meta = Regex.Match(Encoding.UTF8.GetString(body), "\\{\"main_module\".*?\\}\\r\\n", RegexOptions.Singleline).Value;
                foreach (object b in Json.List(Json.Read(meta), "bindings")) if (Json.Text(b, "type") == "secret_text") Secrets[Json.Text(b, "name")] = Json.Text(b, "text");
                Scripts.Clear(); Scripts.Add(Json.Map("id", "dining-dollars", "tag", "tag1"));
                return Json.Map("id", "dining-dollars", "tag", "tag1");
            }
            if (path == S + "/schedules") { Schedules = json; return json; }
            if (path == S + "/secrets-bulk") { foreach (string n in new[] { "SCHOOL_USERNAME", "SCHOOL_PASSWORD" }) Secrets[n] = Json.Text(json, "secrets", n, "text"); return null; }
            if (path == S + "/settings") return Json.Map("bindings", new object[] { Json.Map("type", "d1", "name", "DB", "id", "db1") });
            if (path.StartsWith(A + "/d1/database?")) return Databases;
            if (path == A + "/d1/database") { Databases.Add(Json.Map("uuid", "db1", "name", Json.Text(json, "name"))); return Databases[0]; }
            if (path == A + "/d1/database/db1/query") { Sql.AddRange(Json.List(json, "batch")); return new object[0]; }
            if (path.StartsWith(A + "/access/") && !ZeroTrust) return Fail(403, "access.api.error.not_enabled");
            if (path.StartsWith(A + "/access/apps?")) return Apps;
            if (path == A + "/access/apps") { ((Dictionary<string, object>)json)["id"] = "app" + (Log.Count); Apps.Add(json); return json; }
            if (path.StartsWith(A + "/access/apps/") && method == "DELETE") { Apps.RemoveAll(a => path.EndsWith("/" + Json.Text(a, "id"))); return Reply(204, ""); }
            return Fail(404, "the pretend Cloudflare doesn't know " + method + " " + path);
        }

        static HttpResponseMessage Reply(int status, string text) { return new HttpResponseMessage((HttpStatusCode)status) { Content = new StringContent(text, Encoding.UTF8, "application/json") }; }
        static HttpResponseMessage Fail(int status, string message) { return Reply(status, Json.Write(Json.Map("success", false, "errors", new object[] { Json.Map("code", 1, "message", message) }))); }
    }

    // One run of the installer, driven through its real buttons and boxes.
    class Run : IDisposable
    {
        public readonly FakeCloudflare Cloud;
        public readonly Wizard Window;
        public string Installed, Opened;
        public LocalData Here; // what was installed on this PC only
        public int HereRefusals, SignIns; // how often Windows' permission is refused first
        public Queue<string> SchoolReplies = new Queue<string>(); // codes to answer before the normal answer
        public bool Desktop;
        public string Answer = "allow"; // what he does on Cloudflare's page

        public Run(FakeCloudflare cloud, DateTime? today = null)
        {
            Cloud = cloud;
            Window = new Wizard(() => cloud) { Quiet = true, RetryDelayMs = 5, InstallWeb = (address, desktop) => { Installed = address; Desktop = desktop; }, InstallHere = PutHere, ReadSchool = ReadSchool };
            Window.OpenBrowser = Browser;
            typeof(Control).GetMethod("RecreateHandle", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).Invoke(Window, null);
            Window.StartPosition = FormStartPosition.Manual;
            Window.Location = new Point(-3000, -3000);
            Window.ShowInTaskbar = false;
            if (Tests.Zoom != 1)
            {
                // what Windows does on a screen set to 150%: everything bigger, letters included
                var fonts = Everything(Window).Select(c => new { c, font = new Font(c.Font.FontFamily, c.Font.SizeInPoints * Tests.Zoom, c.Font.Style) }).ToList();
                Window.AutoScaleMode = AutoScaleMode.None;
                Window.Scale(new SizeF(Tests.Zoom, Tests.Zoom));
                foreach (var f in fonts) f.c.Font = f.font;
            }
            Window.Show();
            // on a screen smaller than the window, Windows would shrink it: ask for the full size directly
            Size full = new Size((int)(620 * Tests.Zoom) + Window.Width - Window.ClientSize.Width, (int)(510 * Tests.Zoom) + Window.Height - Window.ClientSize.Height);
            if (Window.Size != full) SetWindowPos(Window.Handle, IntPtr.Zero, -3000, -3000, full.Width, full.Height, 0x14); // keep order, don't activate
            Pump(() => true);
        }
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);

        static IEnumerable<Control> Everything(Control c) { return new[] { c }.Concat(c.Controls.Cast<Control>().SelectMany(Everything)); }

        Task<SchoolResult> ReadSchool(string username, string password)
        {
            SignIns++;
            if (SchoolReplies.Count > 0) return Task.FromResult(SchoolResult.Fail(SchoolReplies.Dequeue()));
            return Task.FromResult(username.Trim() == "sam@ravens.benedictine.edu" && password == Cloud.SchoolPassword ? new SchoolResult { Cents = 108433 } : SchoolResult.Fail("rejected"));
        }

        void PutHere(LocalData data, bool desktop, Action<int> progress)
        {
            progress(0); progress(1);
            if (data.Address != LocalApp.NoPermissionAddress && HereRefusals-- > 0) throw new WindowsException("Windows needs your permission for this. Click Try again, then Yes.");
            progress(2); progress(3);
            Here = data; Desktop = desktop; Installed = data.Address;
        }

        void Browser(string url)
        {
            Opened = url;
            if (!url.Contains("/oauth2/auth?") || Answer == "wait") return;
            var q = HttpUtility.ParseQueryString(new Uri(url).Query);
            Cloud.Challenge = q["code_challenge"];
            string back = q["redirect_uri"], state = q["state"], answer = Answer;
            Task.Run(async () =>
            {
                using (var http = new HttpClient())
                {
                    await http.GetAsync(back.Replace("/callback", "/favicon.ico"));
                    await http.GetAsync(back + "?code=evil&state=guess"); // not from our approval: must be ignored
                    await http.GetAsync(back + (answer == "allow" ? "?code=good&state=" : "?error=access_denied&state=") + state);
                }
            });
        }

        public IEnumerable<Control> All(Control under = null)
        {
            foreach (Control c in (under ?? Window).Controls) { if (!c.Visible) continue; yield return c; foreach (var d in All(c)) yield return d; }
        }
        static string Clean(string s) { return s.Replace("&", "").Replace("<", "").Replace(">", "").Trim(); }
        public Button Button(string text) { return All().OfType<Button>().FirstOrDefault(b => Clean(b.Text) == text); }
        public Control Box(string label) { return All().First(c => !(c is Label) && c.AccessibleName != null && c.AccessibleName.StartsWith(label)); }
        public string Words { get { return string.Join("\n", All().Where(c => c is Label || c is Button || c is CheckBox).Select(c => c.Text)); } }
        public bool Shows(string text) { return Words.Contains(text); }

        public static void Pump(Func<bool> until, string waitingFor = "")
        {
            var clock = Stopwatch.StartNew();
            do { Application.DoEvents(); Thread.Sleep(2); if (clock.ElapsedMilliseconds > 4000) throw new Exception("Waited too long for: " + waitingFor); } while (!until());
        }
        public void WaitFor(string text) { try { Pump(() => Shows(text), text); } catch (Exception e) { throw new Exception(e.Message + "\n--- on screen:\n" + Words); } }
        public void Click(string text)
        {
            Pump(() => Button(text) != null && Button(text).Enabled, "button " + text + "\n--- on screen:\n" + Words);
            Button(text).PerformClick();
            Pump(() => true);
        }
        public void Check(string text) { var box = All().OfType<CheckBox>().First(c => Clean(c.Text) == text); box.Checked = !box.Checked; }

        // from the start up to the named page
        public void GoTo(string page)
        {
            Click("Next"); WaitFor("Where should it live"); if (page == "place") return;
            Click("Next"); if (page == "connect") return;
            Click("Connect to Cloudflare"); WaitFor("School login"); if (page == "school") return;
            Login(); Click("Next"); WaitFor("Your semester"); if (page == "semester") return;
            Box("Dining dollars").Text = "$150"; Click("Next"); WaitFor("Web address"); if (page == "address") return;
            Click("Next"); WaitFor("Who can open it"); Box("The email").Text = "sam@example.com";
        }
        public void Login()
        {
            Box("School username").Text = " sam@ravens.benedictine.edu "; Box("School password").Text = Cloud.SchoolPassword;
            Click("Check login"); WaitFor("Your balance is $1,084.33.");
        }

        public void Picture(string name)
        {
            if (Tests.Folder == null) return;
            Pump(() => true);
            using (var image = new Bitmap(Window.Width, Window.Height)) { Window.DrawToBitmap(image, new Rectangle(Point.Empty, Window.Size)); image.Save(Path.Combine(Tests.Folder, name + ".png"), ImageFormat.Png); }
        }
        // text cut off by the window or lying over other text
        public void CheckLayout(string where)
        {
            var body = All().OfType<FlowLayoutPanel>().First();
            foreach (Control c in body.Controls)
                if (c.Visible && (c.Bottom > body.ClientSize.Height || c.Right > body.ClientSize.Width)) throw new Exception(where + ": doesn't fit: " + c.GetType().Name + " " + c.Text + " " + c.Bounds + " in " + body.ClientSize);
            var order = body.Controls.Cast<Control>().Where(c => c.Visible).ToList();
            for (int i = 1; i < order.Count; i++) if (order[i].Top < order[i - 1].Bottom) throw new Exception(where + ": out of order: " + order[i].Text);
            var page = ((System.Collections.IEnumerable)typeof(Wizard).GetField("pages", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).GetValue(Window)).Cast<Page>().First(p => p.Body == body);
            if (!order.SequenceEqual(page.Order.Where(c => c.Visible))) throw new Exception(where + ": not in the order it was written");
            foreach (var b in All().OfType<Button>()) if (TextRenderer.MeasureText(b.Text.Replace("&", ""), b.Font).Width > b.Width - 6) throw new Exception(where + ": button too small: " + b.Text);
        }
        public void Dispose() { Window.GetType().GetField("finished", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).SetValue(Window, true); Window.Close(); Window.Dispose(); }
    }

    static class Tests
    {
        public static string Folder;
        public static float Zoom = 1;
        static int failed;

        static void True(bool ok, string what) { if (!ok) throw new Exception(what); }
        static void Same(object expected, object got, string what) { if (!Equals(expected, got)) throw new Exception(what + ": expected " + expected + ", got " + got); }
        static int part, parts = 1, count;
        static void Test(string name, Action body)
        {
            if (count++ % parts != part) return; // "Tests.exe <folder> 1 3" runs the second third of them
            var clock = Stopwatch.StartNew();
            try { body(); Console.WriteLine("ok    " + name + " (" + clock.ElapsedMilliseconds + " ms)"); }
            catch (Exception e) { failed++; Console.WriteLine("FAIL  " + name + "\n      " + e.Message); }
        }
        // the login must never leave for anywhere but Cloudflare's API, or show up on screen
        static void NoLeak(Run run) { True(!run.Words.Contains(run.Cloud.SchoolPassword) && !run.Cloud.Log.Any(l => l.Contains("pass")), "the password leaked"); }

        [STAThread]
        static int Main(string[] args)
        {
            Application.EnableVisualStyles();
            // DoEvents would otherwise take this away between messages, and awaited work would come back on another thread
            WindowsFormsSynchronizationContext.AutoInstall = false;
            SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
            LocalApp.Copy = " Test";
            if (args.Length > 0 && args[0] == "/address") return LocalApp.ChangeAddress(args);
            if (args.Length > 0 && args[0] == "--address") return Address();
            if (args.Length > 3 && args[0] == "--browser") return Browse(args);
            if (args.Length > 3 && args[0] == "--live") return Live(args[1], args[2], args[3]).GetAwaiter().GetResult();
            if (args.Length > 2) { part = int.Parse(args[1]); parts = int.Parse(args[2]); }
            if (args.Length > 3) Zoom = float.Parse(args[3], System.Globalization.CultureInfo.InvariantCulture);
            LocalData.Folder = Path.Combine(Path.GetTempPath(), "dining-test-none");
            if (args.Length > 0 && (args[0] == "/serve" || args[0] == "/open")) { LocalData.Folder = RealFolder; if (args[0] == "/serve") LocalApp.Serve(); else LocalApp.Open(); return 0; }
            if (args.Length > 1 && args[0] == "--state") return States(args[1]);
            if (args.Length > 0 && args[0].StartsWith("--local")) return Local(args[0]);
            if (args.Length > 0) { Folder = args[0]; Directory.CreateDirectory(Folder); }

            Test("whole install on his own domain, with a picture of every page", () =>
            {
                var cloud = new FakeCloudflare();
                using (var run = new Run(cloud))
                {
                    run.Picture("1-welcome"); run.CheckLayout("welcome");
                    run.Click("Next"); run.WaitFor("Where should it live"); run.Picture("1-place"); run.CheckLayout("place");
                    run.Click("Next"); run.Picture("2-connect"); run.CheckLayout("connect");
                    run.Click("Connect to Cloudflare"); run.WaitFor("School login"); run.Picture("3-school"); run.CheckLayout("school");
                    True(run.Opened.StartsWith("https://dash.cloudflare.com/oauth2/auth?response_type=code&client_id=test-client&redirect_uri=http%3A%2F%2Flocalhost%3A4783"), "wrong approval page: " + run.Opened);
                    run.Login(); run.Picture("3-school-ok"); run.CheckLayout("school ok");
                    run.Click("Next"); run.WaitFor("Your semester"); run.Box("Dining dollars").Text = "$150"; run.Picture("4-semester"); run.CheckLayout("semester");
                    run.Click("Next"); run.WaitFor("diningdollars.samsmith.com"); run.Picture("5-address"); run.CheckLayout("address");
                    run.Click("Next"); run.WaitFor("Who can open it"); run.Box("The email").Text = "sam@example.com"; run.Picture("6-owner"); run.CheckLayout("owner");
                    run.Click("Install"); run.WaitFor("Dining Dollars is ready"); run.Picture("8-done"); run.CheckLayout("done");
                    Same("diningdollars.samsmith.com", run.Installed, "address"); True(run.Desktop, "desktop icon");
                    NoLeak(run);
                }
                Same("sam@ravens.benedictine.edu", cloud.Secrets["SCHOOL_USERNAME"], "username"); Same(cloud.SchoolPassword, cloud.Secrets["SCHOOL_PASSWORD"], "password");
                Same("sam@example.com", Json.Text(Json.List(Json.List(cloud.Apps[0], "policies")[0], "include")[0], "email", "email"), "who can open it");
                Same("tag1", Json.Text(Json.List(cloud.Apps[0], "destinations")[0], "worker_id"), "what is locked");
                Same("zone.read workers-scripts.admin d1.write access.write", string.Join(" ", OAuth.Scopes), "permissions asked for");
                True(!cloud.SubdomainOn, "the workers.dev address should be off"); True(cloud.Revoked, "access given back");
                True(cloud.Log.FindIndex(l => l.StartsWith("POST /accounts/acc1/access/apps")) < cloud.Log.FindIndex(l => l.StartsWith("PUT /accounts/acc1/workers/domains")), "locked before it gets an address");
                string sql = Json.Write(cloud.Sql);
                True(sql.Contains("108433") && sql.Contains("15000") && sql.Contains("2027-01-13") && sql.Contains("2027-05-11"), "saved data: " + sql);
                if (Folder != null) { File.WriteAllBytes(Path.Combine(Folder, "upload.bin"), cloud.Upload); File.WriteAllText(Path.Combine(Folder, "upload.txt"), cloud.UploadType); File.WriteAllText(Path.Combine(Folder, "sql.json"), sql); }
            });

            Test("free workers.dev address, no domains, no name yet", () =>
            {
                var cloud = new FakeCloudflare { Zones = new List<object>(), ListsAccounts = true };
                using (var run = new Run(cloud))
                {
                    run.GoTo("address"); run.WaitFor("Open Cloudflare once"); run.Picture("5-address-free"); run.CheckLayout("no free address yet");
                    run.Click("Next"); run.WaitFor("hasn't made your free address yet"); run.CheckLayout("still no free address");
                    cloud.Subdomain = "sam-1"; run.Click("Next"); run.WaitFor("dining-dollars.sam-1.workers.dev"); run.CheckLayout("free address");
                    run.Click("Next"); run.Box("The email").Text = "sam@example.com"; run.Check("Put Dining Dollars on my desktop too"); run.Click("Install"); run.WaitFor("Dining Dollars is ready");
                    Same("dining-dollars.sam-1.workers.dev", run.Installed, "address"); True(cloud.SubdomainOn && !run.Desktop, "on, no desktop icon");
                }
            });

            Test("running it again only changes the login", () =>
            {
                var cloud = Existing();
                using (var run = new Run(cloud))
                {
                    run.GoTo("school"); run.WaitFor("already set up at dining.samsmith.com"); run.Picture("9-again"); run.CheckLayout("again");
                    run.Login(); run.Click("Next"); run.WaitFor("Dining Dollars is ready"); run.WaitFor("new school login is saved");
                    Same("dining.samsmith.com", run.Installed, "address");
                }
                Same(cloud.SchoolPassword, cloud.Secrets["SCHOOL_PASSWORD"], "password");
                var writes = cloud.Log.Where(l => !l.StartsWith("GET") && l.Contains("/accounts/")).ToArray();
                Same("PATCH /accounts/acc1/workers/scripts/dining-dollars/secrets-bulk|POST /accounts/acc1/d1/database/db1/query", string.Join("|", writes), "nothing else changed");
                True(!Json.Write(cloud.Sql).Contains("settings"), "semester settings left alone");
            });

            Test("wrong password is said plainly and sent once per click", () =>
            {
                var cloud = new FakeCloudflare();
                using (var run = new Run(cloud))
                {
                    run.GoTo("school"); run.Click("Check login"); run.WaitFor("Type your school username and password.");
                    run.Box("School username").Text = "sam@ravens.benedictine.edu"; run.Box("School password").Text = "wrong";
                    run.Click("Check login"); run.WaitFor("username or password is wrong"); run.Picture("3-school-wrong"); run.CheckLayout("wrong password");
                    Same(1, run.SignIns, "sign-ins"); True(!run.Shows("Continue without checking"), "can't skip a wrong password");
                    run.Login();
                    run.Box("School password").Text = "changed"; True(run.Button("Check login") != null, "a changed password is checked again");
                }
            });

            Test("school site down: he can go on; errors never quote the login", () =>
            {
                var cloud = new FakeCloudflare();
                using (var run = new Run(cloud))
                {
                    foreach (string s in new[] { "failed", "stuck", "no-browser", "browser" }) run.SchoolReplies.Enqueue(s);
                    run.GoTo("school"); run.Box("School username").Text = "sam@ravens.benedictine.edu"; run.Box("School password").Text = cloud.SchoolPassword;
                    run.Click("Check login"); run.WaitFor("Couldn't reach TouchNet");
                    run.Click("Check login"); run.WaitFor("balance didn't show up"); NoLeak(run);
                    run.Click("Check login"); run.WaitFor("needs Microsoft Edge or Google Chrome"); NoLeak(run);
                    run.Click("Check login"); run.WaitFor("browser didn't start"); NoLeak(run); run.CheckLayout("school down");
                    var skip = run.All().OfType<LinkLabel>().First(l => l.Text == "Continue without checking");
                    typeof(LinkLabel).GetMethod("OnLinkClicked", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).Invoke(skip, new object[] { new LinkLabelLinkClickedEventArgs(skip.Links[0]) });
                    run.WaitFor("Your semester");
                }
            });

            Test("declined, abandoned, and tried again on Cloudflare's page", () =>
            {
                using (var run = new Run(new FakeCloudflare()))
                {
                    run.GoTo("connect"); True(!run.Button("Next").Enabled, "Next waits for the connection");
                    run.Answer = "deny"; run.Click("Connect to Cloudflare"); run.WaitFor("the request was declined"); run.CheckLayout("declined");
                    run.Answer = "wait"; run.Click("Connect to Cloudflare"); run.WaitFor("Waiting for you"); run.Picture("2-connect-waiting"); run.CheckLayout("waiting");
                    run.Answer = "allow"; run.Click("Open the page again"); run.WaitFor("School login");
                }
            });

            Test("more than one account asks which", () =>
            {
                var cloud = new FakeCloudflare { ListsAccounts = true }; cloud.Accounts.Insert(0, Json.Map("id", "other", "name", "Band"));
                using (var run = new Run(cloud))
                {
                    run.GoTo("connect"); run.Click("Connect to Cloudflare"); run.WaitFor("Which account"); run.Picture("2-connect-accounts"); run.CheckLayout("accounts");
                    ((ComboBox)run.Box("Cloudflare account")).SelectedIndex = 1; run.Click("Next"); run.WaitFor("School login");
                }
            });

            Test("semester checks, and filling it in later", () =>
            {
                var cloud = new FakeCloudflare();
                using (var run = new Run(cloud))
                {
                    run.GoTo("semester"); run.Click("Next"); run.WaitFor("as a number");
                    run.Box("Dining dollars").Text = "lots"; run.Click("Next"); run.WaitFor("as a number");
                    run.Check("I'll fill this in later, on the page"); run.Click("Next"); run.WaitFor("Web address"); run.Click("Next"); run.Box("The email").Text = "sam@example.com"; run.Click("Install"); run.WaitFor("Dining Dollars is ready");
                    True(!Json.Write(cloud.Sql).Contains("startCents"), "no settings saved");
                }
                string error;
                var a = new DateTime(2027, 1, 13);
                Same(null, Setup.MakeSettings("150", null, a, out error), "no first day"); True(error.StartsWith("Pick"), error);
                Same(null, Setup.MakeSettings("150", a, a, out error), "same day"); True(error.Contains("after"), error);
                Same(null, Setup.MakeSettings("150", a, a.AddYears(2), out error), "two years"); Same(null, Setup.MakeSettings("0", a, a.AddDays(9), out error), "zero");
                Same("{\"startCents\":120050,\"firstDay\":\"2027-01-13\",\"lastDay\":\"2027-05-11\"}", Setup.MakeSettings("$1,200.50", a, new DateTime(2027, 5, 11), out error), "settings");
            });

            Test("address already used: back, pick another, carry on", () =>
            {
                var cloud = new FakeCloudflare();
                using (var run = new Run(cloud))
                {
                    run.GoTo("address"); run.Box("Name for").Text = "taken"; run.Click("Next"); run.Box("The email").Text = "sam@example.com"; run.Click("Install");
                    run.WaitFor("taken.samsmith.com can't be used"); run.Picture("7-taken"); run.CheckLayout("taken");
                    run.Click("Back"); run.Click("Back"); run.WaitFor("already has externally managed"); run.CheckLayout("taken, address page");
                    run.Box("Name for").Text = "food"; run.Click("Next"); run.Box("The email").Text = "sam2@example.com"; run.Click("Install"); run.WaitFor("Dining Dollars is ready");
                    Same("food.samsmith.com", run.Installed, "address");
                    Same(1, cloud.Databases.Count, "databases"); Same(1, cloud.Apps.Count, "locks");
                    Same("sam2@example.com", Json.Text(Json.List(Json.List(cloud.Apps[0], "policies")[0], "include")[0], "email", "email"), "who can open it");
                }
            });

            Test("Cloudflare wants its free plan picked first", () =>
            {
                var cloud = new FakeCloudflare { ZeroTrust = false };
                using (var run = new Run(cloud))
                {
                    run.GoTo("owner"); run.Click("Install"); run.WaitFor("pick its free plan"); run.Picture("7-plan"); run.CheckLayout("plan");
                    True(cloud.Domains.Count == 0, "no address before the lock"); run.Click("Open Cloudflare's page"); True(run.Opened.Contains("dash.cloudflare.com"), run.Opened);
                    cloud.ZeroTrust = true; run.Click("Try again"); run.WaitFor("Dining Dollars is ready");
                }
                cloud.ZeroTrust = false; // half set up, then opened again: a normal install, not an error
                using (var run = new Run(cloud)) run.GoTo("semester");
            });

            Test("every step can fail once and be tried again", () =>
            {
                var cloud = new FakeCloudflare();
                var seen = new HashSet<string>(); bool on = false;
                cloud.Break = call => on && seen.Add(Regex.Replace(call, @"\?.*", "")) ? "500 hiccup" : null;
                using (var run = new Run(cloud))
                {
                    run.GoTo("owner"); on = true; run.Click("Install");
                    int tries = 0;
                    while (!run.Shows("Dining Dollars is ready") && tries++ < 40) { Run.Pump(() => run.Button("Finish") != null || (run.Button("Try again") != null && run.Button("Try again").Enabled), "an end"); if (run.Button("Try again") != null) { run.CheckLayout("failed"); run.Click("Try again"); } }
                    True(run.Shows("Dining Dollars is ready"), "never finished"); True(tries > 8, "only " + tries + " failures seen");
                    Same(1, cloud.Databases.Count, "databases"); Same(1, cloud.Apps.Count, "locks"); Same(1, cloud.Domains.Count, "addresses");
                }
            });

            Test("a site that opens without signing in is not called done", () =>
            {
                var cloud = new FakeCloudflare { SiteStatus = 200 };
                using (var run = new Run(cloud)) { run.GoTo("owner"); run.Box("The email").Text = "nope"; run.Click("Install"); run.WaitFor("Type your email"); run.Box("The email").Text = "sam@example.com"; run.Click("Install"); run.WaitFor("without asking who you are"); True(run.Installed == null, "not installed"); }
            });

            Test("only on this PC: no Cloudflare at all, and the address is his choice", () =>
            {
                var cloud = new FakeCloudflare();
                using (var run = new Run(cloud))
                {
                    run.HereRefusals = 1;
                    run.GoTo("place"); run.All().OfType<RadioButton>().First(r => r.Text.Contains("&PC")).Checked = true;
                    run.Click("Next"); run.WaitFor("School login"); run.WaitFor("kept on this PC"); run.CheckLayout("school, this PC"); run.Login();
                    run.Click("Next"); run.WaitFor("Your semester"); run.Box("Dining dollars").Text = "150"; run.Click("Next"); run.WaitFor("only works on this PC");
                    Same("diningdollars.com", run.Box("Address").Text, "suggested address"); run.Picture("5-here"); run.CheckLayout("address, this PC");
                    foreach (string bad in new[] { "dining", "secure.touchnet.net", "a b.com", "" }) { run.Box("Address").Text = bad; run.Click("Install"); run.WaitFor("Use a name with a dot"); }
                    run.CheckLayout("bad address"); run.Box("Address").Text = "HTTP://Food.Home/"; run.Click("Install");
                    run.WaitFor("Windows needs your permission"); run.Picture("7-permission"); run.CheckLayout("permission");
                    True(run.All().OfType<LinkLabel>().Any(l => l.Text.Contains("localhost:47840")), "a way without permission");
                    run.Click("Try again"); run.WaitFor("Dining Dollars is ready"); run.WaitFor("starts by itself with Windows"); run.Picture("8-done-here"); run.CheckLayout("done, this PC");
                    run.Click("Open Dining Dollars"); Same("http://food.home/", run.Opened, "opens");
                    Same("food.home", run.Here.Address, "address"); Same(108433L, run.Here.Readings.Single()[1], "first balance"); True(run.Here.Settings.Contains("15000"), "semester");
                }
                Same(0, cloud.Log.Count, "calls to Cloudflare");
            });

            Test("the PC's own page: answers, refuses strangers, saves, and updates by itself", LocalPage);
            Test("the hosts file keeps everything else", () =>
            {
                string before = "# my notes\r\n127.0.0.1 other.test\r\n\r\n", with = LocalApp.EditHosts(before, "diningdollars.com");
                Same("# my notes\r\n127.0.0.1 other.test\r\n127.0.0.1 diningdollars.com # Dining Dollars\r\n::1 diningdollars.com # Dining Dollars\r\n", with, "added");
                Same("# my notes\r\n127.0.0.1 other.test\r\n127.0.0.1 food.home # Dining Dollars\r\n::1 food.home # Dining Dollars\r\n", LocalApp.EditHosts(with, "food.home"), "changed");
                Same("# my notes\r\n127.0.0.1 other.test\r\n", LocalApp.EditHosts(with, null), "removed"); Same(before, LocalApp.EditHosts(before, null), "untouched"); Same("a\nb", LocalApp.EditHosts("a\nb", null), "other line endings");
                foreach (string[] bad in new[] { new[] { "/address", "evil & calc.com", "-", "S-1-5-21" }, new[] { "/address", "ok.com", "-", "S-1;x" }, new[] { "/address", "ok.com" }, new[] { "/address", "www.benedictine.edu", "-", "S-1-5-21" } })
                    Same(2, LocalApp.ChangeAddress(bad), "refuses " + bad[1]);
            });

            Test("money and names", () =>
            {
                Same(123456L, Setup.ParseAmount("$1,234.56"), "amount"); Same(-120L, Setup.ParseAmount("($1.20)"), "negative"); Same(null, Setup.ParseAmount("n/a"), "none"); Same(null, Setup.ParseAmount(null), "null");
                foreach (string good in new[] { "dining", "a", "my-food2" }) True(Setup.IsAddressName(good), good);
                foreach (string bad in new[] { "", "-a", "a-", "a b", "a.b", "caf\u00e9", new string('a', 64) }) True(!Setup.IsAddressName(bad), bad);
                Same("E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM", OAuth.Challenge("dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk"), "PKCE example from RFC 7636");
            });

            Console.WriteLine(failed == 0 ? "All passed" : failed + " failed");
            return failed == 0 ? 0 : 1;
        }

        static void LocalPage()
        {
            LocalData.Folder = Path.Combine(Path.GetTempPath(), "dining-test-" + Guid.NewGuid().ToString("N"));
            var clock = new DateTime(2027, 2, 3, 20, 0, 0, DateTimeKind.Utc); // 2 PM in Kansas
            try
            {
                string address = "localhost:" + (47850 + part), root = "http://" + address, secret = "p\"w \u00e9";
                var data = new LocalData { Address = address, Username = "sam", Password = secret };
                data.Save();
                True(!File.ReadAllText(Path.Combine(LocalData.Folder, "data.json")).Contains("p\\\"w"), "the password is not readable in the file");
                Same(secret, LocalData.Load().Password, "password comes back");
                var answers = new Queue<SchoolResult>(new[] { new SchoolResult { Cents = 8433 }, SchoolResult.Fail("rejected") });
                int reads = 0;
                using (var site = new LocalSite(data, (u, p) => { reads++; Same(secret, p, "password used"); return Task.FromResult(answers.Dequeue()); }))
                {
                    site.Start();
                    Func<string, string, string, string, string, string> ask = (method, path, origin, host, body) => Task.Run(async () =>
                    {
                        using (var http = new HttpClient())
                        {
                            var request = new HttpRequestMessage(new HttpMethod(method), root + path);
                            if (origin != null) request.Headers.Add("Origin", origin);
                            if (host != null) request.Headers.Host = host;
                            if (body != null) request.Content = new StringContent(body, Encoding.UTF8, "application/json");
                            var reply = await http.SendAsync(request);
                            return (int)reply.StatusCode + " " + await reply.Content.ReadAsStringAsync();
                        }
                    }).Result;
                    string page = ask("GET", "/", null, null, null);
                    True(page.StartsWith("200") && page.Contains("<span class=\"brand-name\">" + address + "</span>") && page.Contains("Only works on this PC") && !page.Contains("<!--"), "page: " + page.Substring(0, 60));
                    foreach (string file in new[] { "/client.js", "/styles.css", "/theme.css", "/menu.js", "/favicon.svg", "/apple-touch-icon.png" }) True(ask("GET", file, null, null, null).StartsWith("200"), file);
                    True(ask("GET", "/data.json", null, null, null).StartsWith("404"), "nothing else is served");
                    True(!ask("GET", "/api/state", null, "evil.example:" + address.Split(':')[1], null).StartsWith("200"), "another site's name");
                    True(ask("POST", "/api/refresh", "http://evil.example", null, "").StartsWith("403") && ask("POST", "/api/refresh", null, null, "").StartsWith("403"), "another site's button"); Same(0, reads, "sign-ins");
                    True(ask("PUT", "/api/settings", root, null, "{\"start\":\"0\"}").StartsWith("400"), "bad settings");
                    True(ask("PUT", "/api/settings", root, null, "{\"start\":\"150\",\"firstDay\":\"2027-01-13\",\"lastDay\":\"2027-05-11\"}").Contains("15000"), "good settings");
                    True(ask("POST", "/api/refresh", root, null, "").Contains("\"cents\":8433"), "refresh"); Same(8433L, LocalData.Load().Readings.Single()[1], "saved");
                    True(ask("POST", "/api/refresh", root, null, "").Contains("Run Dining Dollars Setup again"), "wrong password"); Same(2, reads, "sign-ins");
                    True(!site.UpdateIfDue(Plan.Now + 999999999), "a wrong password is never sent again by itself");
                }

                // the schedule, with a clock of our own
                Same(Plan.ToMs(new DateTime(2027, 2, 3, 15, 0, 0, DateTimeKind.Utc)), Plan.LastUpdateTime(Plan.ToMs(clock)), "9 AM in winter");
                Same(Plan.ToMs(new DateTime(2027, 7, 1, 2, 0, 0, DateTimeKind.Utc)), Plan.LastUpdateTime(Plan.ToMs(new DateTime(2027, 7, 1, 13, 59, 0, DateTimeKind.Utc))), "9 PM the day before, in summer");
                data = new LocalData { Address = address, Username = "sam", Password = secret };
                reads = 0;
                long now = Plan.ToMs(clock), minute = 60000;
                using (var site = new LocalSite(data, (u, p) => { reads++; return Task.FromResult(SchoolResult.Fail("failed")); }))
                {
                    True(site.UpdateIfDue(now) && !site.UpdateIfDue(now + minute) && site.UpdateIfDue(now + 2 * minute) && !site.UpdateIfDue(now + 10 * minute) && site.UpdateIfDue(now + 18 * minute) && !site.UpdateIfDue(now + 60 * minute), "three tries, spaced out");
                    True(site.UpdateIfDue(now + 8 * 60 * minute), "and again at 9 PM"); Same(4, reads, "sign-ins");
                    data.AddReading(now + 9 * 60 * minute, 5); True(!site.UpdateIfDue(now + 10 * 60 * minute), "not when it's fresh");
                }
            }
            finally { LocalData.Delete(); }
        }

        // "--state <file>": this PC's answer for the numbers in the file, to compare with the website's (test/installer.test.js).
        static int States(string file)
        {
            foreach (object one in (object[])Json.Read(File.ReadAllText(file)))
            {
                var data = new LocalData { Username = "a", Password = "b", Settings = Json.Get(one, "settings") == null ? null : Json.Write(Json.Get(one, "settings")) };
                foreach (object r in Json.List(one, "readings")) data.Readings.Add(((object[])r).Select(n => Convert.ToInt64(n)).ToArray());
                Console.WriteLine(Json.Write(Plan.State(data, Convert.ToInt64(Json.Get(one, "now")), false)));
            }
            return 0;
        }

        // "--live <client id> <domain> <email>": the whole setup on the real Cloudflare under a throwaway name, with a made-up school login.
        // Waits up to 30 minutes for Authorize in the browser. Deletes everything it made, and only that.
        static async Task<int> Live(string clientId, string domain, string email)
        {
            const string site = "dining-dollars-check", name = "dining-check";
            SynchronizationContext.SetSynchronizationContext(null);
            Func<HttpMessageHandler> handler = () => new HttpClientHandler { AllowAutoRedirect = false };
            var oauth = new OAuth(clientId, handler());
            int result = 1;
            string token = await oauth.Connect(url => { LocalApp.OpenLink(url); Console.WriteLine("approval page opened"); }, new CancellationTokenSource(TimeSpan.FromMinutes(30)).Token);
            Console.WriteLine("connected");
            using (var api = new CloudflareApi(token, handler()))
            {
                var setup = new Setup(api, new HttpClient(handler()) { Timeout = TimeSpan.FromSeconds(15) }, site);
                try { Console.WriteLine("lists accounts directly: " + Json.List(await api.Get("/accounts?per_page=50"), "result").Length); } catch (CloudflareException e) { Console.WriteLine("lists accounts directly: no, " + e.Message); }
                var account = (await setup.Accounts()).Single();
                string A = "/accounts/" + account.Id;
                if (Json.List(await api.Get(A + "/workers/scripts"), "result").Any(s => Json.Text(s, "id") == site)) { Console.WriteLine("the throwaway name is in use"); return 1; }
                var real = await new Setup(api, null).FindSite(account.Id);
                Console.WriteLine("finds the finished site: " + (real == null ? "NO" : real.Address));
                string tag = null;
                try
                {
                    var choices = new Choices { AccountId = account.Id, Username = "nobody", Password = "made \"up\" \u00e9", Email = email, Cents = 8433,
                        Zone = (await setup.Zones(account.Id)).Single(z => z.Name == domain), Name = name, Settings = "{\"startCents\":15000,\"firstDay\":\"2027-01-13\",\"lastDay\":\"2027-05-11\"}" };
                    Console.WriteLine("workers.dev name: " + (await setup.WorkersName(account.Id) != null));
                    var clock = Stopwatch.StartNew();
                    string address = await setup.Install(choices, step => Console.WriteLine("  " + clock.Elapsed.TotalSeconds.ToString("0.0") + " s  " + Setup.Steps[step]));
                    Console.WriteLine("installed at " + address + " in " + clock.Elapsed.TotalSeconds.ToString("0") + " s");
                    tag = Json.Text(Json.List(await api.Get(A + "/workers/scripts"), "result").Single(s => Json.Text(s, "id") == site), "tag");
                    var found = await setup.FindSite(account.Id);
                    Console.WriteLine("found again: " + (found == null ? "NO" : found.Address));
                    await setup.UpdateLogin(choices, delegate { });
                    Console.WriteLine("login changed");
                    using (var web = new HttpClient(handler())) Console.WriteLine("signed out: " + (int)(await web.GetAsync("https://" + address + "/")).StatusCode);
                    result = found != null && real != null ? 0 : 1;
                }
                catch (Exception e) { Console.WriteLine("FAILED: " + e.GetType().Name + ": " + e.Message); }
                foreach (object d in Json.List(await api.Get(A + "/workers/domains?service=" + site), "result"))
                    if (Json.Text(d, "service") == site) { await api.Delete(A + "/workers/domains/" + Json.Text(d, "id")); Console.WriteLine("deleted " + Json.Text(d, "hostname")); }
                foreach (object a in Json.List(await api.Get(A + "/access/apps?per_page=100"), "result"))
                    if (tag != null && Json.List(a, "destinations").Any(t => Json.Text(t, "worker_id") == tag)) { await api.Delete(A + "/access/apps/" + Json.Text(a, "id")); Console.WriteLine("deleted its lock"); }
                foreach (object s in Json.List(await api.Get(A + "/workers/scripts"), "result"))
                    if (Json.Text(s, "id") == site) { await api.Delete(A + "/workers/scripts/" + site); Console.WriteLine("deleted " + site); }
                foreach (object d in Json.List(await api.Get(A + "/d1/database?per_page=100&name=" + site), "result"))
                    if (Json.Text(d, "name") == site) { await api.Delete(A + "/d1/database/" + Json.Text(d, "uuid")); Console.WriteLine("deleted its database"); }
            }
            await oauth.Disconnect();
            Console.WriteLine(result == 0 ? "All good" : "Not good");
            return result;
        }

        // "--address": points a made-up name at this PC for real, opens it, and takes it back. Windows asks for permission twice.
        static int Address()
        {
            const string name = "dining-test.home";
            LocalData.Folder = Path.Combine(Path.GetTempPath(), "dining-test-address");
            int result = 1;
            try
            {
                LocalApp.SetAddress(name);
                Console.WriteLine("permission given");
                using (var site = new LocalSite(new LocalData { Address = name }, (u, p) => Task.FromResult(SchoolResult.Fail("failed"))))
                {
                    site.Start();
                    string page = Task.Run(() => new HttpClient().GetStringAsync("http://" + name + "/")).Result;
                    bool good = page.Contains("brand-name\">" + name);
                    Console.WriteLine("http://" + name + "/ opens the page: " + good);
                    result = good ? 0 : 1;
                }
            }
            catch (Exception e) { Console.WriteLine("FAILED: " + (e.InnerException ?? e).Message); }
            try { LocalApp.SetAddress(null); Console.WriteLine("taken back: " + !File.ReadAllText(Path.Combine(Environment.SystemDirectory, @"drivers\etc\hosts")).Contains(name)); }
            catch (Exception e) { Console.WriteLine("NOT taken back: " + e.Message); result = 1; }
            return result;
        }

        // Puts the Start menu app on this PC for real ("--local"), then takes it off again ("--local-remove").
        // "--browser <json that changes the school's details> <username> <password>": the real hidden browser
        static int Browse(string[] args)
        {
            foreach (var change in (Dictionary<string, object>)Json.Read(args[1])) ((Dictionary<string, object>)School.info)[change.Key] = change.Value;
            var clock = Stopwatch.StartNew();
            var result = Task.Run(() => LocalBrowser.Read(args[2], args[3])).Result;
            Console.WriteLine((result.Cents == null ? result.Code : result.Cents.ToString()) + " in " + clock.Elapsed.TotalSeconds.ToString("0.0") + " s");
            return 0;
        }

        static readonly string RealFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Dining Dollars Test");
        static int Local(string what)
        {
            LocalData.Folder = RealFolder;
            if (what != "--local") { LocalApp.Remove(); return 0; }
            if (LocalData.Load() != null) { Console.WriteLine("already in use"); return 1; }
            LocalApp.InstallHere(new LocalData { Address = LocalApp.NoPermissionAddress, Username = "nobody", Password = "" }, false, delegate { });
            return 0;
        }

        static FakeCloudflare Existing()
        {
            var cloud = new FakeCloudflare();
            cloud.Scripts.Add(Json.Map("id", "dining-dollars", "tag", "tag1"));
            cloud.Domains.Add(Json.Map("hostname", "dining.samsmith.com", "service", "dining-dollars"));
            cloud.Apps.Add(Json.Map("id", "app1", "destinations", new object[] { Json.Map("type", "worker", "worker_id", "tag1") }, "policies", new object[] { Json.Map("decision", "allow") }));
            return cloud;
        }
    }
}
