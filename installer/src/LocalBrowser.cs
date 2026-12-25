// Signs in to TouchNet with this PC's own Edge or Chrome, hidden, and reads the balance.
// It uses a throwaway profile, so it never touches his own tabs, sign-ins or saved passwords.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace DiningDollars
{
    public class SchoolResult
    {
        public long? Cents;
        public string Code, Problem; // null when Cents is set. Never holds anything he typed.
        public bool WrongPassword { get { return Code == "rejected"; } }

        static readonly Dictionary<string, string> Messages = new Dictionary<string, string>
        {
            { "rejected", "The school says that username or password is wrong. Check both and try again." },
            { "stuck", "The balance didn't show up. TouchNet may be down, or the school may want an extra sign-in step." },
            { "failed", "Couldn't reach TouchNet. Check your internet connection and try again." },
            { "unreadable", "Signed in, but the balance on TouchNet's page couldn't be read." },
            { "no-browser", "This needs Microsoft Edge or Google Chrome on this PC." },
            { "browser", "The hidden browser didn't start. Try again in a minute." },
        };
        public static SchoolResult Fail(string code) { return new SchoolResult { Code = code, Problem = Messages[code] }; }
    }

    // What differs per school, from src/school.js.
    public static class School
    {
        public static object info = Json.Read(Setup.Resource("school.json"));
        public static string Get(string name) { return Json.Text(info, name); }
        public static readonly TimeZoneInfo Zone = TimeZoneInfo.FindSystemTimeZoneById("Central Standard Time"); // Windows' name for America/Chicago
        public static int[] UpdateHours { get { return Array.ConvertAll(Json.List(info, "updateHours"), h => (int)h); } }
        public static string AsJson { get { return Json.Write(info); } }
    }

    public class LocalBrowser : IDisposable
    {
        readonly Process process;
        readonly string profile;
        readonly ClientWebSocket socket = new ClientWebSocket();
        int lastId;

        public static string FindBrowser()
        {
            foreach (string name in new[] { "msedge.exe", "chrome.exe", "brave.exe" })
                foreach (var root in new[] { Registry.CurrentUser, Registry.LocalMachine })
                    using (var key = root.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\App Paths\" + name))
                    {
                        string path = key == null ? null : (key.GetValue(null) as string ?? "").Trim('"');
                        if (!string.IsNullOrEmpty(path) && File.Exists(path)) return path;
                    }
            return null;
        }

        LocalBrowser(string exe)
        {
            profile = Path.Combine(Path.GetTempPath(), "DiningDollars-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(profile);
            process = Process.Start(new ProcessStartInfo(exe, "--headless=new --remote-debugging-port=0 --user-data-dir=\"" + profile +
                "\" --no-first-run --no-default-browser-check --disable-extensions --disable-sync --window-size=1200,900 about:blank")
            { UseShellExecute = false, CreateNoWindow = true });
        }

        async Task Connect(CancellationToken cancel)
        {
            string file = Path.Combine(profile, "DevToolsActivePort"), port = null;
            while (port == null)
            {
                await Task.Delay(100, cancel);
                try { port = File.Exists(file) ? File.ReadAllLines(file)[0] : null; } catch (IOException) { } catch (IndexOutOfRangeException) { }
            }
            using (var http = new HttpClient())
                while (true)
                {
                    foreach (object tab in Json.Read(await http.GetStringAsync("http://127.0.0.1:" + port + "/json/list")) as object[] ?? new object[0])
                        if (Json.Text(tab, "type") == "page")
                        {
                            await socket.ConnectAsync(new Uri(Json.Text(tab, "webSocketDebuggerUrl")), cancel);
                            return;
                        }
                    await Task.Delay(100, cancel);
                }
        }

        async Task<object> Call(string method, object parameters, CancellationToken cancel)
        {
            int id = ++lastId;
            byte[] send = Encoding.UTF8.GetBytes(Json.Write(Json.Map("id", id, "method", method, "params", parameters)));
            await socket.SendAsync(new ArraySegment<byte>(send), WebSocketMessageType.Text, true, cancel);
            var buffer = new byte[16384];
            while (true)
            {
                using (var message = new MemoryStream())
                {
                    WebSocketReceiveResult part;
                    do
                    {
                        part = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), cancel);
                        if (part.MessageType == WebSocketMessageType.Close) throw new WebSocketException("closed");
                        message.Write(buffer, 0, part.Count);
                    } while (!part.EndOfMessage);
                    object reply = Json.Read(Encoding.UTF8.GetString(message.ToArray()));
                    if (id.Equals(Json.Get(reply, "id"))) return reply;
                }
            }
        }

        // Runs a function in the page with some values. Null while the page is changing.
        async Task<object> Run(string function, CancellationToken cancel, params object[] values)
        {
            string text = string.Join(",", Array.ConvertAll(values, v => v as string ?? Json.Write(v)));
            object reply = await Call("Runtime.evaluate", Json.Map("expression", "JSON.stringify((" + function + ")(" + text + "))", "returnByValue", true), cancel);
            string answer = Json.Text(reply, "result", "result", "value");
            return answer == null ? null : Json.Read(answer);
        }

        const string Look = @"function (s) {
            var shown = function (e) { return e && e.getClientRects().length ? e : null; };
            var rows = [].slice.call(document.querySelectorAll('tr')).filter(function (r) { return r.querySelector('td div[title=""' + s.account + '""]'); });
            var amount = rows.length ? shown(rows[0].querySelector('td.text-right')) : null, error = shown(document.querySelector(s.errorText));
            return { url: location.href, done: document.readyState === 'complete', amount: amount && amount.innerText,
                login: !!(shown(document.querySelector(s.usernameBox)) && shown(document.querySelector(s.passwordBox))), error: error ? error.innerText.trim() : '' };
        }";
        const string SignIn = @"function (s, username, password) {
            var put = function (box, text) {
                var e = document.querySelector(box); e.focus(); e.value = text;
                e.dispatchEvent(new Event('input', { bubbles: true })); e.dispatchEvent(new Event('change', { bubbles: true }));
            };
            put(s.usernameBox, username); put(s.passwordBox, password); document.querySelector(s.signInButton).click(); return true;
        }";

        async Task<SchoolResult> SignInAndRead(string username, string password, CancellationToken cancel)
        {
            string funds = School.Get("fundsUrl"), site = new Uri(funds).GetLeftPart(UriPartial.Authority);
            bool sent = false;
            int loads = 1;
            await Call("Page.navigate", Json.Map("url", funds), cancel);
            var clock = Stopwatch.StartNew();
            while (clock.Elapsed.TotalSeconds < 60)
            {
                await Task.Delay(400, cancel);
                object page = await Run(Look, cancel, (object)School.AsJson);
                string url = Json.Text(page, "url") ?? "";
                if (Json.Text(page, "amount") != null)
                {
                    long? cents = Setup.ParseAmount(Json.Text(page, "amount"));
                    return cents == null ? SchoolResult.Fail("unreadable") : new SchoolResult { Cents = cents };
                }
                if (url.StartsWith("chrome-error:"))
                {
                    // the connection dropped: try again, but never after the login was sent
                    if (sent || loads++ >= 3) return SchoolResult.Fail("failed");
                    await Task.Delay(1500, cancel);
                    await Call("Page.navigate", Json.Map("url", funds), cancel);
                }
                else if (Json.Yes(page, "login"))
                {
                    if (sent && Json.Text(page, "error") != "") return SchoolResult.Fail("rejected");
                    if (!sent && Json.Yes(page, "done"))
                    {
                        sent = true;
                        await Run(SignIn, cancel, School.AsJson, Json.Write(username.Trim()), Json.Write(password));
                    }
                }
                else if (sent && Json.Yes(page, "done") && url.StartsWith(site + "/") && !url.StartsWith(funds))
                    await Call("Page.navigate", Json.Map("url", funds), cancel); // TouchNet lands on its dashboard after sign-in
            }
            return SchoolResult.Fail(sent ? "stuck" : "failed");
        }

        public static async Task<SchoolResult> Read(string username, string password)
        {
            string exe = FindBrowser();
            if (exe == null) return SchoolResult.Fail("no-browser");
            try
            {
                using (var limit = new CancellationTokenSource(TimeSpan.FromSeconds(90)))
                using (var browser = new LocalBrowser(exe))
                {
                    await browser.Connect(limit.Token);
                    var result = await browser.SignInAndRead(username, password, limit.Token);
                    try { await browser.Call("Browser.close", Json.Map(), limit.Token); } catch (Exception) { }
                    return result;
                }
            }
            catch (Exception) { return SchoolResult.Fail("browser"); } // the details could quote the login, so they stay out
        }

        public void Dispose()
        {
            socket.Dispose();
            try { if (!process.WaitForExit(3000)) process.Kill(); process.WaitForExit(3000); } catch (Exception) { }
            process.Dispose();
            // the browser's helpers let go of their files a moment later
            for (int i = 0; i < 10 && Directory.Exists(profile); i++)
                try { Directory.Delete(profile, true); } catch (Exception) { Thread.Sleep(200); }
        }
    }
}
