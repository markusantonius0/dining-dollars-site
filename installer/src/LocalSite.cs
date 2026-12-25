// The page served by this PC, for someone without a website: the same page, answers and rules as src/app.js and src/plan.js.
// Only this PC can reach it.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace DiningDollars
{
    // Everything this PC remembers, in one file. The password is locked to his Windows account.
    public class LocalData
    {
        public static string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Dining Dollars");
        static string FilePath { get { return Path.Combine(Folder, "data.json"); } }

        public string Address, Username = "", Password = "", Settings; // Settings is JSON, like the website keeps it
        public Dictionary<string, object> Problem;
        public List<long[]> Readings = new List<long[]>(); // time in ms, cents; oldest first

        public static LocalData Load()
        {
            if (!File.Exists(FilePath)) return null;
            try
            {
                object all = Json.Read(File.ReadAllText(FilePath));
                var data = new LocalData { Address = Json.Text(all, "address"), Username = Json.Text(all, "username") ?? "", Settings = Json.Text(all, "settings"), Problem = Json.Get(all, "problem") as Dictionary<string, object> };
                try { data.Password = Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(Json.Text(all, "password") ?? ""), null, DataProtectionScope.CurrentUser)); }
                catch (CryptographicException) { } catch (FormatException) { }
                foreach (object r in Json.List(all, "readings")) data.Readings.Add(((object[])r).Select(n => Convert.ToInt64(n)).ToArray());
                return data;
            }
            catch (ArgumentException) { return null; }
            catch (InvalidOperationException) { return null; }
        }

        public void Save()
        {
            Directory.CreateDirectory(Folder);
            string text = Json.Write(Json.Map("address", Address, "username", Username, "password",
                Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(Password), null, DataProtectionScope.CurrentUser)),
                "settings", Settings, "problem", Problem, "readings", Readings));
            // written beside it first, so a power cut can't leave half a file
            File.WriteAllText(FilePath + ".new", text);
            if (File.Exists(FilePath)) File.Replace(FilePath + ".new", FilePath, null); else File.Move(FilePath + ".new", FilePath);
        }

        public void AddReading(long at, long cents) { Readings.Add(new[] { at, cents }); Problem = null; }

        public static void Delete()
        {
            foreach (string file in new[] { FilePath, FilePath + ".new" }) try { File.Delete(file); } catch (IOException) { }
            try { Directory.Delete(Folder); } catch (IOException) { }
        }
    }

    public static class Plan
    {
        const long Day = 86400000;
        static readonly DateTime Start = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        public static long Now { get { return ToMs(DateTime.UtcNow); } }
        public static long ToMs(DateTime utc) { return (long)(utc - Start).TotalMilliseconds; }
        static DateTime Local(long ms) { return TimeZoneInfo.ConvertTimeFromUtc(Start.AddMilliseconds(ms), School.Zone); }
        static string LocalDate(long ms) { return Local(ms).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture); }
        static long DayNumber(string date) { return (long)(DateTime.ParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture) - Start).TotalDays; }
        static long Round(double n) { return (long)Math.Floor(n + 0.5); } // like Math.round in the browser

        // The latest 9 AM or 9 PM that has passed.
        public static long LastUpdateTime(long now)
        {
            var local = Local(now);
            for (int back = 0; ; back++)
                foreach (int hour in School.UpdateHours.OrderByDescending(h => h))
                {
                    long at = ToMs(TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(local.Date.AddDays(-back).AddHours(hour), DateTimeKind.Unspecified), School.Zone));
                    if (at <= now) return at;
                }
        }

        public static object Make(object settings, long? cents, string today)
        {
            if (settings == null) return null;
            string first = Json.Text(settings, "firstDay"), last = Json.Text(settings, "lastDay");
            double start = Convert.ToDouble(Json.Get(settings, "startCents"), CultureInfo.InvariantCulture);
            long total = DayNumber(last) - DayNumber(first), untilLast = DayNumber(last) - DayNumber(today);
            long idealWeek = Round(start / (total / 7.0));
            if (untilLast < 0) return Json.Map("phase", "over", "idealWeekCents", idealWeek);
            bool before = DayNumber(first) > DayNumber(today);
            long left = before ? total : untilLast, pace = Round(start * (left / (double)total));
            var plan = Json.Map("phase", before ? "before" : "during", "idealWeekCents", idealWeek, "daysLeft", left, "weeksLeft", left / 7.0, "paceCents", pace);
            if (cents == null) return plan;
            plan["weekCents"] = Math.Max(0, (long)Math.Floor(cents.Value / Math.Max(1, left / 7.0)));
            plan["aheadCents"] = cents.Value - pace;
            return plan;
        }

        // This week's spending: the same rules as makeWeek in src/plan.js. readings: day number, cents.
        static object Week(object settings, List<long[]> readings, string today)
        {
            if (settings == null) return null;
            long first = DayNumber(Json.Text(settings, "firstDay")), last = DayNumber(Json.Text(settings, "lastDay")), now = DayNumber(today);
            if (now < first) return Json.Map("startDay", Json.Text(settings, "firstDay"), "since", Json.Text(settings, "firstDay"),
                "allowanceCents", Round(Convert.ToInt64(Json.Get(settings, "startCents")) / Math.Max(1, (last - first) / 7.0)), "spentCents", 0, "upcoming", true);
            if (now > last || readings.Count == 0) return null;
            long start = Math.Max(first, now - (now + 4) % 7), since = start, begin, spent = 0;
            var inWeek = readings.Where(r => r[0] >= start).ToList();
            var before = readings.LastOrDefault(r => r[0] < start && r[0] >= start - 7);
            if (start == first)
            {
                if (inWeek.Count == 0) return null;
                begin = Convert.ToInt64(Json.Get(settings, "startCents"));
                spent = Math.Max(0, begin - inWeek.Last()[1]);
            }
            else
            {
                if (before != null) inWeek.Insert(0, before);
                if (inWeek.Count == 0) return null;
                begin = inWeek[0][1];
                for (int i = 1; i < inWeek.Count; i++) spent += Math.Max(0, inWeek[i - 1][1] - inWeek[i][1]);
                if (before == null || before[0] < start - 1) since = inWeek[0][0];
            }
            Func<long, string> iso = day => Start.AddDays(day).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            return Json.Map("startDay", iso(start), "since", iso(since), "allowanceCents", Math.Max(0, Round(begin / Math.Max(1, (last - start) / 7.0))), "spentCents", spent);
        }

        // The answer of /api/state
        public static Dictionary<string, object> State(LocalData data, long now, bool updating)
        {
            object settings = data.Settings == null ? null : Json.Read(data.Settings);
            string today = LocalDate(now);
            long[] current = data.Readings.LastOrDefault();
            var daily = new List<object>();
            var semester = new List<long[]>();
            long? total = null;
            if (settings != null)
            {
                string first = Json.Text(settings, "firstDay"), last = Json.Text(settings, "lastDay");
                total = DayNumber(last) - DayNumber(first);
                foreach (var day in data.Readings.Where(r => r[0] >= (DayNumber(first) - 1) * Day).GroupBy(r => LocalDate(r[0])))
                    if (string.CompareOrdinal(day.Key, first) >= 0 && string.CompareOrdinal(day.Key, last) <= 0)
                    {
                        daily.Add(Json.Map("date", day.Key, "day", DayNumber(day.Key) - DayNumber(first), "cents", day.Last()[1]));
                        semester.AddRange(day.Select(r => new[] { DayNumber(day.Key), r[1] }));
                    }
            }
            return Json.Map("today", today, "settings", settings, "current", current == null ? null : Json.Map("at", current[0], "cents", current[1]),
                "daily", daily, "problem", data.Problem, "plan", Make(settings, current == null ? (long?)null : current[1], today),
                "week", Week(settings, semester, today), "totalDays", total, "updating", updating, "hasLogin", data.Username != "" && data.Password != "");
        }
    }

    public class LocalSite : IDisposable
    {
        const string Security = "default-src 'none'; script-src 'self'; style-src 'self'; img-src 'self'; connect-src 'self'; base-uri 'none'; form-action 'none'; frame-ancestors 'none'";
        static readonly Dictionary<string, string> Types = new Dictionary<string, string>
        { { ".css", "text/css; charset=utf-8" }, { ".js", "text/javascript; charset=utf-8" }, { ".svg", "image/svg+xml" }, { ".png", "image/png" } };

        readonly HttpListener listener = new HttpListener();
        readonly LocalData data;
        readonly Func<string, string, Task<SchoolResult>> read;
        readonly object gate = new object();
        readonly Dictionary<string, byte[]> files = new Dictionary<string, byte[]>();
        Timer timer;
        bool updating;
        long triedSlot, triedAt;
        int tries;

        // read signs in to the school; the tests put a pretend one here
        public LocalSite(LocalData data, Func<string, string, Task<SchoolResult>> read)
        {
            this.data = data;
            this.read = read;
            foreach (string name in new[] { "theme.css", "styles.css", "client.js", "menu.js", "favicon.svg", "apple-touch-icon.png" }) files["/" + name] = Setup.ResourceBytes("app/public/" + name);
            string page = Setup.Resource("app/public/page.html");
            foreach (string part in new[] { "head", "header", "footer" }) page = page.Replace("<!--" + part.ToUpperInvariant() + "-->", Setup.Resource("app/public/" + part + ".html"));
            files["/"] = Encoding.UTF8.GetBytes(page.Replace("<!--ADDRESS-->", WebUtility.HtmlEncode(data.Address)).Replace("Only you can see this page.", "Only works on this PC."));
        }

        // Throws HttpListenerException when the address isn't allowed yet or another program has it.
        public void Start()
        {
            listener.Prefixes.Add("http://" + data.Address + "/");
            listener.Start();
            Task.Run((Func<Task>)Listen);
            timer = new Timer(delegate { UpdateIfDue(Plan.Now); }, null, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(30));
        }

        public void Dispose()
        {
            if (timer != null) timer.Dispose();
            listener.Close();
        }

        async Task Listen()
        {
            while (true)
            {
                HttpListenerContext context;
                try { context = await listener.GetContextAsync(); }
                catch (HttpListenerException) { return; }
                catch (ObjectDisposedException) { return; }
                catch (InvalidOperationException) { return; }
                var ignored = Task.Run(() => Answer(context));
            }
        }

        async Task Answer(HttpListenerContext context)
        {
            var request = context.Request;
            var response = context.Response;
            try
            {
                response.Headers["Cache-Control"] = "no-store";
                response.Headers["X-Content-Type-Options"] = "nosniff";
                response.Headers["X-Frame-Options"] = "DENY";
                response.Headers["Referrer-Policy"] = "same-origin";
                response.Headers["Content-Security-Policy"] = Security;
                string path = request.Url.AbsolutePath;
                // this PC only, and only under its own name: a website can't point its own address here to read the balance
                if (!IPAddress.IsLoopback(request.RemoteEndPoint.Address) || !string.Equals(request.UserHostName, data.Address, StringComparison.OrdinalIgnoreCase)) { Send(response, 403, Json.Map("error", "Not allowed")); return; }
                if (request.HttpMethod == "GET" || request.HttpMethod == "HEAD")
                {
                    byte[] file;
                    if (path == "/api/state") Send(response, 200, State());
                    else if (files.TryGetValue(path, out file))
                    {
                        string type;
                        response.ContentType = Types.TryGetValue(Path.GetExtension(path), out type) ? type : "text/html; charset=utf-8";
                        response.ContentLength64 = file.Length;
                        if (request.HttpMethod == "GET") response.OutputStream.Write(file, 0, file.Length);
                    }
                    else Send(response, 404, Json.Map("error", "Not found"));
                    return;
                }
                if (request.Headers["Origin"] != "http://" + data.Address) { Send(response, 403, Json.Map("error", "Not allowed")); return; }
                if (request.HttpMethod == "POST" && path == "/api/refresh")
                {
                    await Update();
                    Send(response, 200, State());
                }
                else if (request.HttpMethod == "PUT" && path == "/api/settings")
                {
                    string error = SaveSettings(request);
                    if (error != null) Send(response, 400, Json.Map("error", error)); else Send(response, 200, State());
                }
                else Send(response, 404, Json.Map("error", "Not found"));
            }
            catch (HttpListenerException) { /* the browser went away */ }
            catch (Exception) { try { Send(response, 500, Json.Map("error", "Something went wrong. Try again in a minute.")); } catch (Exception) { } }
            finally { try { response.Close(); } catch (Exception) { } }
        }

        static void Send(HttpListenerResponse response, int status, object body)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(Json.Write(body));
            response.StatusCode = status;
            response.ContentType = "application/json; charset=utf-8";
            response.ContentLength64 = bytes.Length;
            response.OutputStream.Write(bytes, 0, bytes.Length);
        }

        object State() { lock (gate) return Plan.State(data, Plan.Now, updating); }

        string SaveSettings(HttpListenerRequest request)
        {
            object body = null;
            if (request.ContentLength64 >= 0 && request.ContentLength64 <= 2000)
                using (var reader = new StreamReader(request.InputStream, Encoding.UTF8))
                    try { body = Json.Read(reader.ReadToEnd()); } catch (ArgumentException) { } catch (InvalidOperationException) { }
            string error, settings = Setup.MakeSettings(Convert.ToString(Json.Get(body, "start"), CultureInfo.InvariantCulture), Date(body, "firstDay"), Date(body, "lastDay"), out error);
            if (settings != null) lock (gate) { data.Settings = settings; data.Save(); }
            return error;
        }
        static DateTime? Date(object body, string name)
        {
            DateTime day;
            return DateTime.TryParseExact(Json.Text(body, name), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out day) ? day : (DateTime?)null;
        }

        // One at a time. Without waiting for it to finish: null when one is already running.
        public async Task<SchoolResult> Update()
        {
            string username, password;
            lock (gate) { if (updating) return null; updating = true; username = data.Username; password = data.Password; }
            SchoolResult result = null;
            try { result = await read(username, password); }
            finally
            {
                lock (gate)
                {
                    updating = false;
                    if (result != null && result.Cents != null) data.AddReading(Plan.Now, result.Cents.Value);
                    else if (result != null) data.Problem = Json.Map("code", result.Code, "message", result.WrongPassword
                        ? "The school sign-in said the username or password is wrong. Run Dining Dollars Setup again to change them." : result.Problem, "at", Plan.Now);
                    data.Save();
                }
            }
            return result;
        }

        // 9 AM and 9 PM, or as soon as the PC is on again after one was missed. A miss is tried again after 2 and 15 minutes.
        // A wrong password is never sent again by itself: that can lock the school account.
        public bool UpdateIfDue(long now)
        {
            long slot = Plan.LastUpdateTime(now);
            lock (gate)
            {
                if (updating || data.Password == "" || (data.Problem != null && Json.Text(data.Problem, "code") == "rejected")) return false;
                if (data.Readings.Count > 0 && data.Readings.Last()[0] >= slot) return false;
                if (slot != triedSlot) { triedSlot = slot; tries = 0; }
                if (tries >= 3 || (tries > 0 && now - triedAt < (tries == 1 ? 2 : 15) * 60000L)) return false;
                tries++; triedAt = now;
            }
            var ignored = Update();
            return true;
        }
    }
}
