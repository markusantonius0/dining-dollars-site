// Calls to Cloudflare's API with the access the Connect button gave us.
using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace DiningDollars
{
    // Message is safe to show: it holds only Cloudflare's error text, never what was sent.
    public class CloudflareException : Exception
    {
        public readonly int Status;
        public CloudflareException(int status, string message) : base(message) { Status = status; }
    }

    public static class Json
    {
        static JavaScriptSerializer New() { return new JavaScriptSerializer { MaxJsonLength = 20000000 }; }
        public static string Write(object value) { return New().Serialize(value); }
        public static object Read(string text) { return New().DeserializeObject(text); }

        // Json.Get(reply, "result", "name") is null when any part is missing
        public static object Get(object from, params string[] path)
        {
            foreach (string key in path)
            {
                var map = from as Dictionary<string, object>;
                if (map == null || !map.TryGetValue(key, out from)) return null;
            }
            return from;
        }
        public static string Text(object from, params string[] path) { return Get(from, path) as string; }
        public static object[] List(object from, params string[] path) { return Get(from, path) as object[] ?? new object[0]; }
        public static bool Yes(object from, params string[] path) { return Get(from, path) is bool && (bool)Get(from, path); }
        public static Dictionary<string, object> Map(params object[] pairs)
        {
            var map = new Dictionary<string, object>();
            for (int i = 0; i < pairs.Length; i += 2) map[(string)pairs[i]] = pairs[i + 1];
            return map;
        }
    }

    public class CloudflareApi : IDisposable
    {
        const string Root = "https://api.cloudflare.com/client/v4";
        readonly HttpClient http;

        public CloudflareApi(string token, HttpMessageHandler handler)
        {
            http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(150) };
            http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
            http.DefaultRequestHeaders.UserAgent.ParseAdd("DiningDollarsSetup/1.0");
        }

        public Task<object> Get(string path) { return Send(HttpMethod.Get, path, null); }
        public Task<object> Post(string path, object body) { return Send(HttpMethod.Post, path, ToContent(body)); }
        public Task<object> Put(string path, object body) { return Send(HttpMethod.Put, path, body as HttpContent ?? ToContent(body)); }
        public Task<object> Patch(string path, object body) { return Send(new HttpMethod("PATCH"), path, ToContent(body)); }
        public Task<object> Delete(string path) { return Send(HttpMethod.Delete, path, null); }

        static HttpContent ToContent(object body) { return new StringContent(Json.Write(body), Encoding.UTF8, "application/json"); }

        // The whole reply. Throws CloudflareException when Cloudflare says no or can't be reached.
        async Task<object> Send(HttpMethod method, string path, HttpContent content)
        {
            HttpResponseMessage response;
            string text;
            try
            {
                response = await http.SendAsync(new HttpRequestMessage(method, Root + path) { Content = content });
                text = await response.Content.ReadAsStringAsync();
            }
            catch (HttpRequestException) { throw new CloudflareException(0, "Couldn't reach Cloudflare. Check your internet connection."); }
            catch (TaskCanceledException) { throw new CloudflareException(0, "Cloudflare took too long to answer."); }

            if (response.IsSuccessStatusCode && text.Trim() == "") return null; // some deletions answer with nothing
            object reply = null;
            try { reply = Json.Read(text); } catch (ArgumentException) { } catch (InvalidOperationException) { }
            if (response.IsSuccessStatusCode && reply != null && !false.Equals(Json.Get(reply, "success"))) return reply;

            int status = (int)response.StatusCode;
            if (status == 401) throw new CloudflareException(status, "Cloudflare's approval ran out. Go back and connect again.");
            var messages = new List<string>();
            foreach (object error in Json.List(reply, "errors")) if (Json.Text(error, "message") != null) messages.Add(Json.Text(error, "message"));
            throw new CloudflareException(status, messages.Count > 0 ? string.Join(" ", messages) : "Cloudflare answered with error " + status + ".");
        }

        public void Dispose() { http.Dispose(); }
    }
}
