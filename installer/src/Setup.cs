// Everything the installer does in the friend's Cloudflare account. No windows in here: Pages.cs shows it, tests call it.
// Every step first looks for what an earlier try left behind, so it can always be run again.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace DiningDollars
{
    public class Named
    {
        public string Id, Name;
        public override string ToString() { return Name; }
    }

    // Cloudflare needs its free Zero Trust plan picked by hand first.
    public class NeedsZeroTrustException : Exception
    {
        public NeedsZeroTrustException(string message) : base(message) { }
    }
    public class AddressTakenException : Exception
    {
        public AddressTakenException(string message) : base(message) { }
    }

    public class Choices
    {
        public string AccountId, Username, Password, Email;
        public Named Zone;         // null: a free workers.dev address
        public string Name;        // "dining" in dining.example.com
        public string Settings;    // the page's settings as JSON, or null to fill in later
        public long? Cents;        // the balance read while checking the login
    }

    public class ExistingSite { public string Address; }

    public class Setup
    {
        public static readonly string[] Steps =
        {
            "Making a place to keep your balance", "Uploading Dining Dollars", "Locking it so only you can open it",
            "Turning on the 9 AM and 9 PM updates", "Saving your semester", "Setting up your web address", "Checking that it's locked",
        };
        public static readonly string[] UpdateSteps = { "Saving your school login", "Saving your balance" };

        readonly CloudflareApi api;
        readonly HttpClient web; // for looking at the finished site, signed out
        readonly string site;    // the app's name in Cloudflare
        public int RetryDelayMs = 4000;

        public Setup(CloudflareApi api, HttpClient web, string site = "dining-dollars")
        {
            this.api = api; this.web = web; this.site = site;
        }

        // ---------- looking around ----------

        // The accounts he approved. Without permission to list accounts, his domains say which account they are on.
        public async Task<List<Named>> Accounts()
        {
            var list = new List<Named>();
            try { list = Names(await api.Get("/accounts?per_page=50")); }
            catch (CloudflareException e) { if (!IsNo(e)) throw; }
            if (list.Count > 0) return list;
            foreach (object zone in Json.List(await api.Get("/zones?per_page=50"), "result"))
            {
                string id = Json.Text(zone, "account", "id");
                if (id != null && !list.Exists(a => a.Id == id)) list.Add(new Named { Id = id, Name = Json.Text(zone, "account", "name") });
            }
            return list;
        }

        // Cloudflare answered and said no, as opposed to being unreachable, busy, or out of approval.
        static bool IsNo(CloudflareException e) { return e.Status >= 400 && e.Status != 401 && e.Status < 429; }

        public async Task<List<Named>> Zones(string account)
        {
            return Names(await api.Get("/zones?status=active&per_page=50&account.id=" + account));
        }

        static List<Named> Names(object reply)
        {
            var list = new List<Named>();
            foreach (object item in Json.List(reply, "result")) list.Add(new Named { Id = Json.Text(item, "id"), Name = Json.Text(item, "name") });
            return list;
        }

        // The account's free address ("name" in name.workers.dev), or null when it has none yet.
        public async Task<string> WorkersName(string account)
        {
            try { return Json.Text(await api.Get("/accounts/" + account + "/workers/subdomain"), "result", "subdomain"); }
            catch (CloudflareException e) { if (e.Status == 404 || e.Status == 400) return null; throw; }
        }

        // A site that is finished: uploaded, locked and with an address. Null for none, or one an earlier try left half done.
        public async Task<ExistingSite> FindSite(string account)
        {
            string tag = await Tag(account);
            if (tag == null) return null;
            string address = await Address(account);
            if (address == null) return null;
            try { return await Lock(account, tag) == null ? null : new ExistingSite { Address = address }; }
            catch (CloudflareException e) { if (!IsNo(e)) throw; return null; } // no Zero Trust plan yet, so no lock either
        }

        async Task<string> Tag(string account)
        {
            foreach (object script in Json.List(await api.Get("/accounts/" + account + "/workers/scripts"), "result"))
                if (Json.Text(script, "id") == site) return Json.Text(script, "tag");
            return null;
        }

        async Task<string> Address(string account)
        {
            foreach (object domain in Json.List(await api.Get("/accounts/" + account + "/workers/domains?service=" + site), "result"))
                if (Json.Text(domain, "service") == site) return Json.Text(domain, "hostname");
            if (!Json.Yes(await api.Get(Script(account) + "/subdomain"), "result", "enabled")) return null;
            return site + "." + await WorkersName(account) + ".workers.dev";
        }

        async Task<object> Lock(string account, string tag)
        {
            for (int page = 1; page <= 20; page++)
            {
                object[] apps = Json.List(await api.Get("/accounts/" + account + "/access/apps?per_page=100&page=" + page), "result");
                foreach (object app in apps)
                    foreach (object target in Json.List(app, "destinations"))
                        if (Json.Text(target, "worker_id") == tag && Json.List(app, "policies").Length > 0) return app;
                if (apps.Length < 100) break;
            }
            return null;
        }

        string Script(string account) { return "/accounts/" + account + "/workers/scripts/" + site; }

        // ---------- what he types ----------

        // "$1,234.56" -> 123456, "($1.20)" or "-$1.20" -> -120
        public static long? ParseAmount(string text)
        {
            var m = Regex.Match(text ?? "", @"([0-9][0-9,]*)\.([0-9]{2})(?![0-9])");
            if (!m.Success) return null;
            long cents;
            if (!long.TryParse(m.Groups[1].Value.Replace(",", "") + m.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out cents)) return null;
            return text.Substring(0, m.Index).IndexOfAny(new[] { '-', '(', '\u2212' }) >= 0 ? -cents : cents;
        }

        // The settings the page saves, or an error to show.
        public static string MakeSettings(string start, DateTime? first, DateTime? last, out string error)
        {
            decimal dollars;
            error = null;
            if (!decimal.TryParse((start ?? "").Replace("$", "").Replace(",", "").Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out dollars)
                || dollars < 0.01m || dollars > 10000m) error = "Type the starting balance as a number, like 150.";
            else if (first == null || last == null) error = "Pick the first and last day of the semester.";
            else if (last.Value.Date <= first.Value.Date) error = "The last day has to be after the first day.";
            else if ((last.Value.Date - first.Value.Date).TotalDays > 400) error = "Those dates are more than a year apart.";
            if (error != null) return null;
            return Json.Write(Json.Map("startCents", (long)Math.Round(dollars * 100),
                "firstDay", first.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), "lastDay", last.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));
        }

        // One part of a web address: letters, numbers and dashes.
        public static bool IsAddressName(string name) { return Regex.IsMatch(name, "^[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?$"); }
        public static bool IsEmail(string text) { return Regex.IsMatch(text, @"^[^\s@]+@[^\s@]+\.[^\s@]+$"); }

        // ---------- setting it up ----------

        // Returns the site's address. progress gets the number of each step as it starts.
        public async Task<string> Install(Choices c, Action<int> progress)
        {
            string account = "/accounts/" + c.AccountId;

            progress(0);
            string database = null;
            foreach (object db in Json.List(await api.Get(account + "/d1/database?per_page=100&name=" + site), "result"))
                if (Json.Text(db, "name") == site) database = Json.Text(db, "uuid");
            if (database == null) database = Json.Text(await api.Post(account + "/d1/database", Json.Map("name", site)), "result", "uuid");

            progress(1);
            object info = Json.Read(Resource("app.json"));
            string tag = Json.Text(await api.Put(Script(c.AccountId), Upload(info, database, c)), "result", "tag") ?? await Tag(c.AccountId);

            progress(2);
            await EnsureLock(c, account, tag);

            progress(3);
            var crons = new List<object>();
            foreach (object cron in Json.List(info, "crons")) crons.Add(Json.Map("cron", cron));
            await api.Put(Script(c.AccountId) + "/schedules", crons);

            progress(4);
            await SaveData(account, database, c.Settings, c.Cents);

            progress(5);
            string address = await EnsureAddress(c, account);

            progress(6);
            await CheckLocked(address);
            return address;
        }

        // Changes only the school login of a site that is already there.
        public async Task UpdateLogin(Choices c, Action<int> progress)
        {
            progress(0);
            await api.Patch(Script(c.AccountId) + "/secrets-bulk", Json.Map("secrets", Json.Map(
                "SCHOOL_USERNAME", Secret("SCHOOL_USERNAME", c.Username.Trim()), "SCHOOL_PASSWORD", Secret("SCHOOL_PASSWORD", c.Password))));
            progress(1);
            foreach (object binding in Json.List(await api.Get(Script(c.AccountId) + "/settings"), "result", "bindings"))
                if (Json.Text(binding, "type") == "d1" && Json.Text(binding, "name") == "DB")
                    await SaveData("/accounts/" + c.AccountId, Json.Text(binding, "id") ?? Json.Text(binding, "database_id"), null, c.Cents);
        }

        static Dictionary<string, object> Secret(string name, string text) { return Json.Map("type", "secret_text", "name", name, "text", text); }

        MultipartFormDataContent Upload(object info, string database, Choices c)
        {
            var form = new MultipartFormDataContent("----DiningDollars" + Guid.NewGuid().ToString("N"));
            AddPart(form, "metadata", null, "application/json", Encoding.UTF8.GetBytes(Json.Write(Json.Map(
                "main_module", "src/index.js", "compatibility_date", Json.Text(info, "compatibilityDate"),
                "bindings", new object[]
                {
                    Json.Map("type", "d1", "name", "DB", "id", database), Json.Map("type", "browser", "name", "BROWSER"),
                    Secret("SCHOOL_USERNAME", c.Username.Trim()), Secret("SCHOOL_PASSWORD", c.Password),
                },
                "observability", Json.Map("enabled", true, "traces", Json.Map("enabled", true))))));
            foreach (object file in Json.List(info, "files"))
            {
                string name = (string)file;
                string type = name.StartsWith("src/") ? "application/javascript+module" : name.EndsWith(".png") ? "application/octet-stream" : "text/plain";
                AddPart(form, name, name, type, ResourceBytes("app/" + name));
            }
            return form;
        }

        static void AddPart(MultipartFormDataContent form, string name, string fileName, string type, byte[] bytes)
        {
            var part = new ByteArrayContent(bytes);
            part.Headers.ContentType = new MediaTypeHeaderValue(type);
            part.Headers.ContentDisposition = new ContentDispositionHeaderValue("form-data") { Name = "\"" + name + "\"" };
            if (fileName != null) part.Headers.ContentDisposition.FileName = "\"" + fileName + "\"";
            form.Add(part);
        }

        // Sign-in pages need Cloudflare's free Zero Trust plan. If it isn't picked yet, Cloudflare refuses the lock.
        async Task EnsureLock(Choices c, string account, string tag)
        {
            try { await MakeLock(c, account, tag); }
            catch (CloudflareException e) { if (!IsNo(e)) throw; throw new NeedsZeroTrustException(e.Message); }
        }

        async Task MakeLock(Choices c, string account, string tag)
        {
            object app = await Lock(c.AccountId, tag);
            if (app != null)
            {
                object[] policies = Json.List(app, "policies");
                object[] who = policies.Length == 1 ? Json.List(policies[0], "include") : new object[0];
                if (who.Length == 1 && string.Equals(Json.Text(who[0], "email", "email"), c.Email, StringComparison.OrdinalIgnoreCase)) return;
                // left by an earlier try with another email. The site shows nothing in between: it needs a lock to open.
                await api.Delete(account + "/access/apps/" + Json.Text(app, "id"));
            }
            await api.Post(account + "/access/apps", Json.Map(
                "type", "self_hosted", "name", "Dining Dollars", "session_duration", "720h", "app_launcher_visible", false,
                "http_only_cookie_attribute", true, "same_site_cookie_attribute", "lax",
                "destinations", new object[] { Json.Map("type", "worker", "worker_id", tag) },
                "policies", new object[] { Json.Map("name", "Dining Dollars: owner only", "decision", "allow",
                    "include", new object[] { Json.Map("email", Json.Map("email", c.Email)) }) }));
        }

        // The same tables as src/store.js. A reading also clears an old "wrong password" note, so updates start again.
        async Task SaveData(string account, string database, string settings, long? cents)
        {
            var batch = new List<object>
            {
                Json.Map("sql", "CREATE TABLE IF NOT EXISTS kv (key TEXT PRIMARY KEY, value TEXT NOT NULL)"),
                Json.Map("sql", "CREATE TABLE IF NOT EXISTS readings (at INTEGER PRIMARY KEY, cents INTEGER NOT NULL)"),
                Json.Map("sql", "DELETE FROM kv WHERE key = 'problem'"),
            };
            if (settings != null) batch.Add(Json.Map("sql",
                "INSERT INTO kv (key, value) VALUES ('settings', ?1) ON CONFLICT(key) DO UPDATE SET value = excluded.value", "params", new[] { settings }));
            if (cents != null)
            {
                long now = (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds;
                batch.Add(Json.Map("sql", "INSERT OR REPLACE INTO readings (at, cents) VALUES (?1, ?2)", "params",
                    new[] { now.ToString(CultureInfo.InvariantCulture), cents.Value.ToString(CultureInfo.InvariantCulture) }));
            }
            await api.Post(account + "/d1/database/" + database + "/query", Json.Map("batch", batch));
        }

        async Task<string> EnsureAddress(Choices c, string account)
        {
            string address = await Address(c.AccountId);
            string wanted = c.Zone == null ? null : c.Name + "." + c.Zone.Name;
            if (c.Zone != null)
            {
                if (address == wanted) return address;
                try { await api.Put(account + "/workers/domains", Json.Map("hostname", wanted, "service", site, "zone_id", c.Zone.Id)); }
                catch (CloudflareException e)
                {
                    if (!IsNo(e)) throw;
                    throw new AddressTakenException(wanted + " can't be used. Cloudflare says: " + e.Message);
                }
                await api.Post(Script(c.AccountId) + "/subdomain", Json.Map("enabled", false, "previews_enabled", false));
                return wanted;
            }
            string name = await WorkersName(c.AccountId);
            if (name == null) throw new AddressTakenException("Your account has no free address yet.");
            await api.Post(Script(c.AccountId) + "/subdomain", Json.Map("enabled", true, "previews_enabled", false));
            return site + "." + name + ".workers.dev";
        }

        // Opens the new site like a stranger would. It must send them to Cloudflare's sign-in, or say it's locked.
        async Task CheckLocked(string address)
        {
            for (int attempt = 0; attempt < 15; attempt++)
            {
                if (attempt > 0) await Task.Delay(RetryDelayMs);
                try
                {
                    // Ask Cloudflare's name service first. Asking Windows too early makes it remember "no such site" for a while.
                    var ask = new HttpRequestMessage(HttpMethod.Get, "https://cloudflare-dns.com/dns-query?type=A&name=" + address);
                    ask.Headers.Accept.ParseAdd("application/dns-json");
                    object names = Json.Read(await (await web.SendAsync(ask)).Content.ReadAsStringAsync());
                    if (Json.List(names, "Answer").Length == 0) continue;
                    using (var page = await web.GetAsync("https://" + address + "/"))
                    {
                        int status = (int)page.StatusCode;
                        if (status == 200) throw new CloudflareException(200, "The site opened without asking who you are. Click Try again.");
                        if (status == 302 || status == 403) return;
                    }
                }
                catch (HttpRequestException) { }
                catch (TaskCanceledException) { }
                catch (ArgumentException) { }
            }
            // A new address can take a few minutes. That's fine: the app shows nothing to anyone who isn't signed in.
        }

        // ---------- files packed into this program ----------

        public static byte[] ResourceBytes(string name)
        {
            using (Stream from = Assembly.GetExecutingAssembly().GetManifestResourceStream(name))
            {
                if (from == null) throw new InvalidOperationException("Missing file in the installer: " + name);
                using (var copy = new MemoryStream()) { from.CopyTo(copy); return copy.ToArray(); }
            }
        }
        public static string Resource(string name) { return Encoding.UTF8.GetString(ResourceBytes(name)); }
    }
}
