// The Connect button: Cloudflare's own approval page in the browser, answered to this PC only (OAuth with PKCE).
using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace DiningDollars
{
    // Message is safe to show.
    public class ConnectException : Exception { public ConnectException(string message) : base(message) { } }

    public class OAuth
    {
        const string Site = "https://dash.cloudflare.com/oauth2/";
        // must match the addresses registered with Cloudflare
        static readonly int[] Ports = { 47831, 47832, 47833 };
        public static readonly string[] Scopes =
        {
            "zone.read",               // lists his domains
            "workers-scripts.admin",   // puts the page up (Edit can only change pages that exist)
            "d1.write",                // keeps the balance history
            "access.write",            // locks the page
        };

        readonly string clientId;
        readonly HttpClient http;
        string token;

        public OAuth(string clientId, HttpMessageHandler handler)
        {
            this.clientId = clientId;
            http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30) };
        }

        static string Base64Url(byte[] bytes) { return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_'); }
        static string RandomText()
        {
            var bytes = new byte[32];
            using (var random = RandomNumberGenerator.Create()) random.GetBytes(bytes);
            return Base64Url(bytes);
        }
        public static string Challenge(string verifier)
        {
            using (var sha = SHA256.Create()) return Base64Url(sha.ComputeHash(Encoding.ASCII.GetBytes(verifier)));
        }

        // Opens the approval page with openBrowser and returns the access token once he clicks Authorize.
        public async Task<string> Connect(Action<string> openBrowser, CancellationToken cancel)
        {
            int port = 0;
            HttpListener listener = null;
            foreach (int candidate in Ports)
            {
                listener = new HttpListener();
                listener.Prefixes.Add("http://localhost:" + candidate + "/");
                try { listener.Start(); port = candidate; break; }
                catch (HttpListenerException) { listener.Close(); }
            }
            if (port == 0) throw new ConnectException("Another program is in the way. Restart your PC and try again.");

            string back = "http://localhost:" + port + "/callback", state = RandomText(), verifier = RandomText();
            using (listener)
            using (cancel.Register(listener.Close))
            {
                openBrowser(Site + "auth?" + Query(new Dictionary<string, string>
                {
                    { "response_type", "code" }, { "client_id", clientId }, { "redirect_uri", back }, { "scope", string.Join(" ", Scopes) },
                    { "state", state }, { "code_challenge", Challenge(verifier) }, { "code_challenge_method", "S256" },
                }));
                string code = await WaitForAnswer(listener, state, cancel);
                return await Exchange(new Dictionary<string, string>
                {
                    { "grant_type", "authorization_code" }, { "code", code }, { "redirect_uri", back },
                    { "client_id", clientId }, { "code_verifier", verifier },
                });
            }
        }

        static async Task<string> WaitForAnswer(HttpListener listener, string state, CancellationToken cancel)
        {
            while (true)
            {
                HttpListenerContext context;
                try { context = await listener.GetContextAsync(); }
                catch (Exception)
                {
                    if (cancel.IsCancellationRequested) throw new OperationCanceledException();
                    throw new ConnectException("The connection was interrupted. Click Connect to try again.");
                }
                var query = context.Request.QueryString;
                // anything without our own random "state" didn't come from this approval, so ignore it
                bool ours = context.Request.Url.AbsolutePath == "/callback" && query["state"] == state;
                string code = ours ? query["code"] : null;
                Reply(context, !ours ? null : code != null
                    ? new[] { "Connected", "You can close this tab and go back to Dining Dollars Setup." }
                    : new[] { "Not connected", "Go back to Dining Dollars Setup and click Connect to try again." });
                if (!ours) continue;
                if (code != null) return code;
                throw new ConnectException(query["error"] == "access_denied"
                    ? "Cloudflare wasn't connected, because the request was declined. Click Connect, then Authorize."
                    : "Cloudflare couldn't finish connecting. Click Connect to try again.");
            }
        }

        static void Reply(HttpListenerContext context, string[] page)
        {
            try
            {
                context.Response.StatusCode = page == null ? 404 : 200;
                context.Response.ContentType = "text/html; charset=utf-8";
                string html = page == null ? "Not found" :
                    "<!DOCTYPE html><html lang=\"en\"><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width\"><title>" + page[0] +
                    "</title><style>body{font:18px/1.5 'Segoe UI',sans-serif;background:#e4e9f1;color:#1b2536;display:grid;place-content:center;min-height:90vh;" +
                    "text-align:center;margin:1rem}h1{margin:0 0 .5rem}p{margin:0}</style><h1>" + page[0] + "</h1><p>" + page[1] + "</p></html>";
                byte[] body = Encoding.UTF8.GetBytes(html);
                context.Response.OutputStream.Write(body, 0, body.Length);
                context.Response.Close();
            }
            catch (HttpListenerException) { /* the browser closed the tab */ }
        }

        async Task<string> Exchange(Dictionary<string, string> form)
        {
            try
            {
                var response = await http.PostAsync(Site + "token", new FormUrlEncodedContent(form));
                object reply = Json.Read(await response.Content.ReadAsStringAsync());
                token = Json.Text(reply, "access_token");
                if (response.IsSuccessStatusCode && !string.IsNullOrEmpty(token)) return token;
            }
            catch (HttpRequestException) { }
            catch (TaskCanceledException) { }
            catch (ArgumentException) { }
            catch (InvalidOperationException) { }
            throw new ConnectException("Cloudflare couldn't finish connecting. Click Connect to try again.");
        }

        // Gives the access back once setup is done. Best effort: it also runs out by itself.
        public async Task Disconnect()
        {
            if (token == null) return;
            var form = new Dictionary<string, string> { { "token", token }, { "client_id", clientId } };
            token = null;
            try { await http.PostAsync(Site + "revoke", new FormUrlEncodedContent(form)); } catch (Exception) { }
        }

        static string Query(Dictionary<string, string> values)
        {
            var parts = new List<string>();
            foreach (var pair in values) parts.Add(pair.Key + "=" + Uri.EscapeDataString(pair.Value));
            return string.Join("&", parts);
        }
    }
}
