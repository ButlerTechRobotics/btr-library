using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace BtrLibrary
{
    /// <summary>
    /// The Claude bridge: a Model Context Protocol server (Streamable HTTP transport, JSON responses) inside the add-in,
    /// on http://127.0.0.1:&lt;port&gt;/mcp. Claude Code connects to it with
    ///   claude mcp add --transport http btr-solidworks http://127.0.0.1:47115/mcp --header "Authorization: Bearer &lt;token&gt;"
    /// and then calls the tools in <see cref="BridgeTools"/>, which run on SOLIDWORKS's UI thread.
    ///
    /// Plain TcpListener on the loopback address, not HttpListener: http.sys needs a URL ACL (admin) for most prefixes.
    /// Only loopback connections, a Host of 127.0.0.1/localhost (DNS rebinding), no foreign Origin, and the bearer token.
    /// </summary>
    internal sealed class Bridge : IDisposable
    {
        public const int DefaultPort = 47115;
        public const string ServerName = "btr-solidworks";

        private static readonly string[] Protocols = { "2025-11-25", "2025-06-18", "2025-03-26", "2024-11-05" };
        private const int MaxHeader = 64 * 1024, MaxBody = 8 * 1024 * 1024;

        private readonly int _port;
        private readonly string _token;
        private readonly BridgeTools _tools;
        private TcpListener _listener;
        private Thread _thread;
        private volatile bool _stop;

        public Bridge(int port, string token, BridgeTools tools)
        {
            _port = port;
            _token = token ?? throw new ArgumentNullException(nameof(token));
            _tools = tools;
        }

        public int Port => _port;
        public string Url => $"http://127.0.0.1:{_port}/mcp";

        /// <summary>Throws if the port is taken.</summary>
        public void Start()
        {
            _listener = new TcpListener(IPAddress.Loopback, _port);
            _listener.Start();
            _thread = new Thread(AcceptLoop) { IsBackground = true, Name = "BTR Claude bridge" };
            _thread.Start();
        }

        public void Dispose()
        {
            _stop = true;
            try { _listener?.Stop(); } catch { }
            _listener = null;
        }

        private void AcceptLoop()
        {
            while (!_stop)
            {
                TcpClient client;
                try { client = _listener.AcceptTcpClient(); }
                catch { if (_stop) return; Thread.Sleep(50); continue; }
                ThreadPool.QueueUserWorkItem(_ => Serve(client));
            }
        }

        // ================================================================ HTTP

        private void Serve(TcpClient client)
        {
            using (client)
            {
                try
                {
                    client.ReceiveTimeout = 30000;
                    client.SendTimeout = 30000;
                    var stream = client.GetStream();
                    var req = HttpRequest.Read(stream);
                    if (req == null) return;
                    var res = Handle(req);
                    res.Write(stream);
                }
                catch (Exception ex)
                {
                    BridgeLog.Write("connection error: " + ex.Message);
                }
            }
        }

        private HttpResponse Handle(HttpRequest req)
        {
            if (!HostOk(req.Header("host"))) return HttpResponse.Text(403, "Forbidden host");
            var origin = req.Header("origin");
            if (origin != null && !OriginOk(origin)) return HttpResponse.Text(403, "Forbidden origin");

            string path = req.Path.Split('?')[0].TrimEnd('/');
            if (path != "/mcp") return HttpResponse.Text(404, "Not found. The MCP endpoint is /mcp.");

            if (!TokenOk(req.Header("authorization")))
                return HttpResponse.Text(401, "Missing or wrong token. In SOLIDWORKS: BTR pane › ⋯ › Claude bridge › Copy Claude Code setup command.");

            if (req.Method != "POST")
            {
                // No server-to-client stream (GET) and no sessions to end (DELETE).
                var r = HttpResponse.Text(405, "Use POST");
                r.Headers["Allow"] = "POST";
                return r;
            }

            object msg;
            try { msg = Json.Parse(req.Body); }
            catch (Exception ex) { return HttpResponse.Json(200, Json.Write(Error(null, -32700, "Parse error: " + ex.Message))); }

            if (msg is object[] batch)
            {
                var replies = new List<object>();
                foreach (var m in batch)
                {
                    var r = Dispatch(m as Dictionary<string, object>);
                    if (r != null) replies.Add(r);
                }
                return replies.Count == 0 ? HttpResponse.Empty(202) : HttpResponse.Json(200, Json.Write(replies));
            }

            var reply = Dispatch(msg as Dictionary<string, object>);
            return reply == null ? HttpResponse.Empty(202) : HttpResponse.Json(200, Json.Write(reply));
        }

        private bool HostOk(string host)
        {
            if (host == null) return false;
            host = host.Trim().ToLowerInvariant();
            return host == $"127.0.0.1:{_port}" || host == $"localhost:{_port}" || host == $"[::1]:{_port}";
        }

        private static bool OriginOk(string origin)
        {
            if (!Uri.TryCreate(origin.Trim(), UriKind.Absolute, out var u)) return false;
            return u.Host == "127.0.0.1" || u.Host == "localhost" || u.Host == "[::1]";
        }

        private bool TokenOk(string auth)
        {
            if (auth == null || !auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return false;
            var given = Encoding.UTF8.GetBytes(auth.Substring(7).Trim());
            var want = Encoding.UTF8.GetBytes(_token);
            if (given.Length != want.Length) return false;
            int diff = 0;
            for (int i = 0; i < want.Length; i++) diff |= given[i] ^ want[i];
            return diff == 0;
        }

        // ================================================================ JSON-RPC / MCP

        /// <summary>Returns the reply, or null for notifications and client responses.</summary>
        private Dictionary<string, object> Dispatch(Dictionary<string, object> m)
        {
            if (m == null) return Error(null, -32600, "Invalid request");
            m.TryGetValue("id", out var id);
            if (!m.TryGetValue("method", out var methodObj)) return null;     // a response from the client: ignore
            string method = methodObj as string;
            bool notification = !m.ContainsKey("id");
            var p = m.TryGetValue("params", out var po) ? po as Dictionary<string, object> : null;
            p = p ?? new Dictionary<string, object>();

            try
            {
                switch (method)
                {
                    case "initialize":
                        string asked = p.TryGetValue("protocolVersion", out var v) ? v as string : null;
                        return Result(id, new Dictionary<string, object>
                        {
                            ["protocolVersion"] = Protocols.Contains(asked) ? asked : Protocols[1],
                            ["capabilities"] = new Dictionary<string, object> { ["tools"] = new Dictionary<string, object>() },
                            ["serverInfo"] = new Dictionary<string, object>
                            {
                                ["name"] = ServerName,
                                ["title"] = "BTR Library for SOLIDWORKS",
                                ["version"] = typeof(Bridge).Assembly.GetName().Version.ToString(3),
                            },
                            ["instructions"] = BridgeTools.Instructions,
                        });
                    case "ping":
                        return notification ? null : Result(id, new Dictionary<string, object>());
                    case "tools/list":
                        return Result(id, new Dictionary<string, object> { ["tools"] = _tools.List() });
                    case "tools/call":
                        string name = p.TryGetValue("name", out var n) ? n as string : null;
                        var args = p.TryGetValue("arguments", out var a) ? a as Dictionary<string, object> : null;
                        return Result(id, _tools.Call(name, args ?? new Dictionary<string, object>()));
                    default:
                        if (notification) return null;   // notifications/initialized, notifications/cancelled, ...
                        return Error(id, -32601, "Method not found: " + method);
                }
            }
            catch (Exception ex)
            {
                return notification ? null : Error(id, -32603, ex.Message);
            }
        }

        private static Dictionary<string, object> Result(object id, object result) =>
            new Dictionary<string, object> { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = result };

        private static Dictionary<string, object> Error(object id, int code, string message) =>
            new Dictionary<string, object>
            {
                ["jsonrpc"] = "2.0", ["id"] = id,
                ["error"] = new Dictionary<string, object> { ["code"] = code, ["message"] = message },
            };

        public static string NewToken()
        {
            var bytes = new byte[24];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(bytes);
            return Convert.ToBase64String(bytes).Replace('+', '-').Replace('/', '_').TrimEnd('=');
        }

        public static string SetupCommand(int port, string token) =>
            $"claude mcp add --scope user --transport http {ServerName} http://127.0.0.1:{port}/mcp --header \"Authorization: Bearer {token}\"";
    }

    // ==================================================================== tiny HTTP/1.1

    internal sealed class HttpRequest
    {
        public string Method, Path;
        public Dictionary<string, string> Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public string Body = "";

        public string Header(string name) => Headers.TryGetValue(name, out var v) ? v : null;

        public static HttpRequest Read(Stream s)
        {
            // Headers: read up to the blank line.
            var head = new MemoryStream();
            int last4 = 0;                       // the last four bytes, packed
            while (last4 != 0x0D0A0D0A)          // "\r\n\r\n"
            {
                int b = s.ReadByte();
                if (b < 0) return null;
                head.WriteByte((byte)b);
                if (head.Length > 64 * 1024) throw new IOException("Header too large");
                last4 = (last4 << 8) | b;
            }
            var lines = Encoding.ASCII.GetString(head.ToArray()).Split(new[] { "\r\n" }, StringSplitOptions.None);
            var first = lines[0].Split(' ');
            if (first.Length < 2) throw new IOException("Bad request line");
            var req = new HttpRequest { Method = first[0].ToUpperInvariant(), Path = first[1] };
            foreach (var line in lines.Skip(1))
            {
                int c = line.IndexOf(':');
                if (c > 0) req.Headers[line.Substring(0, c).Trim()] = line.Substring(c + 1).Trim();
            }

            byte[] body;
            if (string.Equals(req.Header("transfer-encoding"), "chunked", StringComparison.OrdinalIgnoreCase))
                body = ReadChunked(s);
            else
            {
                int len = int.TryParse(req.Header("content-length"), out var l) ? l : 0;
                if (len < 0 || len > 8 * 1024 * 1024) throw new IOException("Body too large");
                body = ReadExactly(s, len);
            }
            req.Body = Encoding.UTF8.GetString(body);
            return req;
        }

        private static byte[] ReadExactly(Stream s, int len)
        {
            var buf = new byte[len];
            int got = 0;
            while (got < len)
            {
                int n = s.Read(buf, got, len - got);
                if (n <= 0) throw new IOException("Connection closed mid-body");
                got += n;
            }
            return buf;
        }

        private static string ReadLine(Stream s)
        {
            var sb = new StringBuilder();
            int b;
            while ((b = s.ReadByte()) >= 0 && b != '\n') if (b != '\r') sb.Append((char)b);
            return sb.ToString();
        }

        private static byte[] ReadChunked(Stream s)
        {
            var all = new MemoryStream();
            while (true)
            {
                var size = ReadLine(s).Split(';')[0].Trim();
                int n = Convert.ToInt32(size, 16);
                if (n == 0) { while (ReadLine(s).Length > 0) { } break; }
                if (all.Length + n > 8 * 1024 * 1024) throw new IOException("Body too large");
                var chunk = ReadExactly(s, n);
                all.Write(chunk, 0, n);
                ReadLine(s);
            }
            return all.ToArray();
        }
    }

    internal sealed class HttpResponse
    {
        public int Status;
        public string ContentType;
        public byte[] Body = new byte[0];
        public Dictionary<string, string> Headers = new Dictionary<string, string>();

        public static HttpResponse Json(int status, string json) =>
            new HttpResponse { Status = status, ContentType = "application/json; charset=utf-8", Body = Encoding.UTF8.GetBytes(json) };
        public static HttpResponse Text(int status, string text) =>
            new HttpResponse { Status = status, ContentType = "text/plain; charset=utf-8", Body = Encoding.UTF8.GetBytes(text) };
        public static HttpResponse Empty(int status) => new HttpResponse { Status = status };

        public void Write(Stream s)
        {
            var sb = new StringBuilder();
            sb.Append("HTTP/1.1 ").Append(Status).Append(' ').Append(Reason(Status)).Append("\r\n");
            if (ContentType != null) sb.Append("Content-Type: ").Append(ContentType).Append("\r\n");
            sb.Append("Content-Length: ").Append(Body.Length).Append("\r\n");
            sb.Append("Connection: close\r\n");
            foreach (var h in Headers) sb.Append(h.Key).Append(": ").Append(h.Value).Append("\r\n");
            sb.Append("\r\n");
            var head = Encoding.ASCII.GetBytes(sb.ToString());
            s.Write(head, 0, head.Length);
            if (Body.Length > 0) s.Write(Body, 0, Body.Length);
            s.Flush();
        }

        private static string Reason(int code)
        {
            switch (code)
            {
                case 200: return "OK";
                case 202: return "Accepted";
                case 401: return "Unauthorized";
                case 403: return "Forbidden";
                case 404: return "Not Found";
                case 405: return "Method Not Allowed";
                default: return "Status";
            }
        }
    }

    internal static class Json
    {
        private static JavaScriptSerializer New() => new JavaScriptSerializer { MaxJsonLength = int.MaxValue, RecursionLimit = 256 };
        public static object Parse(string s) => New().DeserializeObject(s);
        public static string Write(object o) => New().Serialize(o);

        public static string Str(Dictionary<string, object> a, string k, string def = null) =>
            a != null && a.TryGetValue(k, out var v) && v != null ? Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture) : def;
        public static double? Num(Dictionary<string, object> a, string k) =>
            a != null && a.TryGetValue(k, out var v) && v != null ? Convert.ToDouble(v, System.Globalization.CultureInfo.InvariantCulture) : (double?)null;
        public static bool Bool(Dictionary<string, object> a, string k, bool def) =>
            a != null && a.TryGetValue(k, out var v) && v is bool b ? b : def;
    }

    /// <summary>Bridge log at %LOCALAPPDATA%\BtrLibrary\bridge.log (last ~1 MB).</summary>
    internal static class BridgeLog
    {
        private static readonly object Gate = new object();
        public static string PathName => System.IO.Path.Combine(
            System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData), "BtrLibrary", "bridge.log");

        public static void Write(string line)
        {
            try
            {
                lock (Gate)
                {
                    Directory.CreateDirectory(System.IO.Path.GetDirectoryName(PathName));
                    var fi = new FileInfo(PathName);
                    if (fi.Exists && fi.Length > 1024 * 1024) File.Delete(PathName);
                    File.AppendAllText(PathName, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss ") + line + "\r\n");
                }
            }
            catch { }
        }
    }
}
