// Keeps this PC's database in step with the hub on the server. Works in the background; DS Viewer never waits for it.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace DsvCompanion
{
    public class HubLink
    {
        public string Host, Key, Fingerprint; public int Port;
        public string Secret { get { return Key + "." + Fingerprint; } }
        // "192.168.1.20:7785" (port optional) and the pairing code from the PC Sync page
        public static HubLink Parse(string address, string code)
        {
            address = (address ?? "").Trim(); code = (code ?? "").Trim(); int c = address.LastIndexOf(':'), port = 7785; string host = address;
            if (c > 0) { host = address.Substring(0, c); if (!int.TryParse(address.Substring(c + 1), out port) || port < 1 || port > 65535) throw new FormatException("The port number is not valid."); }
            if (Uri.CheckHostName(host) == UriHostNameType.Unknown) throw new FormatException("The address of the server is not valid.");
            var m = System.Text.RegularExpressions.Regex.Match(code, "^([0-9a-f]{48})\\.([0-9a-f]{64})$"); if (!m.Success) throw new FormatException("The pairing code is not complete.");
            return new HubLink { Host = host, Port = port, Key = m.Groups[1].Value, Fingerprint = m.Groups[2].Value };
        }
    }

    public class DoublePatient { public string Uid, Label, Name, Number, Comment, Created, Latest; public int Studies, Images; public bool Archived; public readonly List<string> Pictures = new List<string>(); }
    public class DoubleItem { public string Key, Reason; public int Score; public bool Group; public DoublePatient[] Two; }
    public class SyncClient
    {
        readonly Store st; readonly HubLink hub; readonly Action<string> log; readonly AutoResetEvent wake = new AutoResetEvent(false); volatile bool stop; HttpWebRequest waiting;
        static readonly JavaScriptSerializer J = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
        public volatile bool Online, Caught;   // reachable; and everything exchanged at least once since then
        public volatile int Handed;   // changes of the batch under way whose pictures have arrived, so progress does not jump by a hundred
        void Reached() { if (Online) return; log("Connected to the server"); Online = true; Problem = ""; }
        public volatile string Problem = ""; public volatile int MissingCount; public DateTime LastSync = DateTime.MinValue;
        public volatile int Decisions;   // conflicts and possible duplicates waiting for the owner on the PC Sync page
        public Func<string, bool> MayRelease;
        // why there is no connection: 0 = nothing wrong, 1 = the server does not know this code, 2 = another server answered, 3 = no answer, 4 = something else
        public volatile int Fault; public volatile string Name;   // Name: what this PC is called on the server
        static int FaultOf(WebException e) { int s = StatusOf(e); return s == 401 ? 1 : e.Status == WebExceptionStatus.TrustFailure || e.Status == WebExceptionStatus.SecureChannelFailure ? 2 : s == 0 ? 3 : 4; }
        // asks the server whether it accepts this PC; returns the fault (0 = accepted)
        public int Hello(out string name, out string why)
        {
            name = null; why = ""; try { name = AskName(15000); return 0; } catch (WebException e) { why = Explain(e); return FaultOf(e); } catch (Exception e) { why = e.Message; return 4; }
        }
        string AskName(int timeout) { var r = Read(Request("GET", "/sync/hello", timeout)); object pc; ServerIsPc = r.TryGetValue("pc", out pc) && pc is bool && (bool)pc; return Convert.ToString(r["name"]); }
        public volatile bool ServerIsPc;   // the server is another PC; its PC Sync page only opens there
        public Func<Dictionary<string, object>> Status; DateTime told = DateTime.MinValue; string toldDamaged = ""; readonly HashSet<string> refused = new HashSet<string>();
        public event Action<HashSet<string>> Changed = delegate { };   // records (and their study and patient) changed by another PC

        public SyncClient(Store store, HubLink link, Action<string> logger)
        {
            st = store; hub = link; log = logger; ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; if (ServicePointManager.DefaultConnectionLimit < 8) ServicePointManager.DefaultConnectionLimit = 8;
        }
        public void Start() { st.LocalChange += () => wake.Set(); new Thread(Work) { IsBackground = true, Name = "sync" }.Start(); new Thread(Listen) { IsBackground = true, Name = "sync-news" }.Start(); }
        public void Stop() { stop = true; wake.Set(); var w = waiting; if (w != null) try { w.Abort(); } catch (Exception) { } }
        public void Now() { wake.Set(); }

        HttpWebRequest Request(string method, string path, int timeout)
        {
            var r = (HttpWebRequest)WebRequest.Create("https://" + (hub.Host.Contains(":") ? "[" + hub.Host + "]" : hub.Host) + ":" + hub.Port + path);
            r.Method = method; r.Proxy = null; r.Timeout = timeout; r.ReadWriteTimeout = 60000; r.Headers["Authorization"] = "Bearer " + hub.Key; r.AllowAutoRedirect = false; r.ServicePoint.Expect100Continue = false;
            // only the hub's own certificate is accepted, whatever Windows thinks of it
            r.ServerCertificateValidationCallback = (o, cert, chain, errors) => { if (cert == null) return false; using (var h = SHA256.Create()) return BitConverter.ToString(h.ComputeHash(cert.GetRawCertData())).Replace("-", "").Equals(hub.Fingerprint, StringComparison.OrdinalIgnoreCase); };
            return r;
        }
        static Dictionary<string, object> Read(HttpWebRequest r) { using (var a = r.GetResponse()) using (var t = new StreamReader(a.GetResponseStream(), Encoding.UTF8)) return J.Deserialize<Dictionary<string, object>>(t.ReadToEnd()); }
        static int StatusOf(WebException e) { var h = e.Response as HttpWebResponse; return h == null ? 0 : (int)h.StatusCode; }
        static string Explain(WebException e)
        {
            int s = StatusOf(e); if (s == 401) return "The server does not know this PC any more. Link it again."; if (e.Status == WebExceptionStatus.TrustFailure || e.Status == WebExceptionStatus.SecureChannelFailure) return "Another server answered, not the one this PC was linked to (wrong certificate).";
            if (s == 0) return "The server cannot be reached."; try { using (var t = new StreamReader(e.Response.GetResponseStream())) { object m; if (J.Deserialize<Dictionary<string, object>>(t.ReadToEnd()).TryGetValue("error", out m)) return "The server answered: " + m; } } catch (Exception) { } return "The server answered with error " + s + ".";
        }

        void Work()
        {
            int delay = 2000;
            while (!stop)
            {
                try { if (st.Meta("hub") != hub.Fingerprint) { if (st.Meta("hub") != null) st.SendEverything(); st.Meta("hub", hub.Fingerprint); } Cycle(); Reached(); if (Name == null) Name = AskName(30000); Caught = true; Problem = ""; Fault = 0; LastSync = DateTime.Now; delay = 2000; wake.WaitOne(MissingCount > 0 ? 5000 : 30000); }
                catch (WebException e)
                {
                    if (stop) return; if (StatusOf(e) == 409) { log("The server was restored from an older copy; sending everything again"); st.SendEverything(); continue; }
                    string p = Explain(e); if (Online || p != Problem) log(p); Online = Caught = false; Problem = p; Fault = FaultOf(e); Pause(delay); delay = Math.Min(delay * 2, 30000);
                }
                catch (Exception e) { if (stop) return; if (e.Message != Problem) log("Sync problem: " + e.Message); Online = Caught = false; Problem = e.Message; Fault = 4; Pause(delay); delay = Math.Min(delay * 2, 60000); }
            }
        }
        void Pause(int ms) { for (int i = 0; i < ms && !stop; i += 250) Thread.Sleep(250); }
        void Cycle()
        {
            for (var b = st.NextBatch(100); b.Count > 0 && !stop; b = st.NextBatch(100))
            {
                var list = new List<object>(); Handed = 0;
                foreach (var x in b)
                {
                    var f = (Dictionary<string, object>)x["Fields"]; foreach (var k in new[] { "File", "Wav" }) { object n; if (f.TryGetValue(k, out n) && n != null && st.Has((string)n)) Upload((string)n); }
                    list.Add(new Dictionary<string, object> { { "id", x["Id"] }, { "kind", x["Kind"] }, { "uid", x["Uid"] }, { "fields", f }, { "seen", x["Seen"] }, { "at", x["At"] }, { "ats", x["Stamps"] } }); Handed++;
                }
                var body = Encoding.UTF8.GetBytes(J.Serialize(new Dictionary<string, object> { { "now", Store.UnixMs() }, { "changes", list } }));
                var r = Request("POST", "/sync/push", 60000); r.ContentType = "application/json"; r.ContentLength = body.Length; using (var s = r.GetRequestStream()) s.Write(body, 0, body.Length); Read(r); Reached(); st.Sent((long)b[b.Count - 1]["Seq"]); Handed = 0;
            }
            Pull();
            foreach (string n in (System.Collections.ArrayList)Read(Request("GET", "/sync/need", 60000))["files"]) { if (stop) return; if (st.Has(n)) Upload(n); }
            Download(); Release(); Tell();
        }
        // Archived patients whose space may be freed: a file leaves this PC only after the server has reread its own copy and found it good.
        void Release()
        {
            if (st.Pending > 0) return; int n = 0;
            foreach (var f in st.Releasable(200)) { if (stop) break; if (MayRelease != null && !MayRelease(f)) continue; if (!(bool)Read(Request("GET", "/sync/verify/" + f, 120000))["good"]) continue; File.Delete(st.PathOf(f)); n++; }
            if (n > 0) log(n + " image file(s) of archived patients were removed from this PC");
        }
        // ---- for the Archive window; these run beside the sync
        T Ask<T>(Func<T> f) { try { return f(); } catch (WebException e) { throw new IOException(Explain(e)); } }
        public List<ArchivePatient> Quiet(int years)
        {
            return Ask(() => { var l = new List<ArchivePatient>(); foreach (Dictionary<string, object> x in (System.Collections.ArrayList)Read(Request("GET", "/sync/quiet?years=" + years, 120000))["items"]) l.Add(new ArchivePatient { Uid = (string)x["uid"], Label = (string)x["label"], Last = (string)x["last"], Images = Convert.ToInt32(x["images"]), Size = Convert.ToInt64(x["size"]), Hidden = (bool)x["hidden"] }); return l; });
        }
        // ---- for the Possible duplicates window
        Dictionary<string, object> Post(string path, Dictionary<string, object> d) { var b = Encoding.UTF8.GetBytes(J.Serialize(d)); var r = Request("POST", path, 120000); r.ContentType = "application/json"; r.ContentLength = b.Length; using (var s = r.GetRequestStream()) s.Write(b, 0, b.Length); return Read(r); }
        public List<DoubleItem> Doubles()
        {
            return Ask(() =>
            {
                Dictionary<string, object> a; try { a = Read(Request("GET", "/sync/doubles", 120000)); } catch (WebException e) { if (StatusOf(e) == 404) throw new IOException("Update the DICOM Server app first: this needs version 1.7.0 or newer."); throw; }
                var l = new List<DoubleItem>(); foreach (Dictionary<string, object> x in (System.Collections.ArrayList)a["items"])
                {
                    var p = new List<DoublePatient>(); foreach (Dictionary<string, object> y in (System.Collections.ArrayList)x["patients"]) { var q = new DoublePatient { Uid = (string)y["uid"], Label = (string)y["label"], Name = ((string)y["first"] + " " + (string)y["last"]).Trim(), Number = Convert.ToString(y["number"]), Comment = Convert.ToString(y["comment"]), Created = (string)y["created"], Latest = (string)y["latest"], Studies = Convert.ToInt32(y["studies"]), Images = Convert.ToInt32(y["images"]), Archived = (bool)y["archived"] }; foreach (string f in (System.Collections.ArrayList)y["pictures"]) q.Pictures.Add(f); p.Add(q); }
                    object score; x.TryGetValue("score", out score); for (int i = 1; i < p.Count; i++) l.Add(new DoubleItem { Key = (string)x["key"], Reason = (string)x["reason"], Score = Convert.ToInt32(score ?? 0), Two = new[] { p[0], p[i] }, Group = p.Count > 2 });      // three or more: each with the oldest
                }
                return l;
            });
        }
        public long Merge(string from, string to) { return Ask(() => Convert.ToInt64(Post("/sync/merge", new Dictionary<string, object> { { "from", from }, { "to", to } })["n"])); }
        public void Unmerge(long n) { Ask(() => Post("/sync/merge", new Dictionary<string, object> { { "undo", n } })); }
        public void NotDouble(string key) { Ask(() => Post("/sync/notduplicate", new Dictionary<string, object> { { "key", key } })); }
        // one file straight from the server, checked; false when the server does not have it
        public bool Fetch(string name, string to)
        {
            return Ask(() => { try { using (var a = Request("GET", "/sync/files/" + name, 60000).GetResponse()) using (var s = a.GetResponseStream()) using (var f = File.Create(to)) s.CopyTo(f); } catch (WebException e) { if (StatusOf(e) == 404) return false; throw; } return Store.HashOf(to) == name.Substring(0, 64); });
        }
        // the archive file was written and checked; returns the patients that the server did not archive after all
        public List<string> Stored(int years, string archive, List<string> patients, List<string> files)
        {
            return Ask(() => { var b = Encoding.UTF8.GetBytes(J.Serialize(new Dictionary<string, object> { { "years", years }, { "archive", archive }, { "patients", patients }, { "files", files } })); var r = Request("POST", "/sync/stored", 300000); r.ContentType = "application/json"; r.ContentLength = b.Length; using (var s = r.GetRequestStream()) s.Write(b, 0, b.Length); var l = new List<string>(); foreach (string u in (System.Collections.ArrayList)Read(r)["skipped"]) l.Add(u); return l; });
        }
        // how this PC is doing, for the PC Sync page
        void Tell()
        {
            if (Status == null) return; var s = Status(); if ((DateTime.UtcNow - told).TotalMinutes < 2 && toldDamaged == Convert.ToString(s["damaged"])) return;
            var b = Encoding.UTF8.GetBytes(J.Serialize(s)); var r = Request("POST", "/sync/status", 30000); r.ContentType = "application/json"; r.ContentLength = b.Length;
            try { using (var o = r.GetRequestStream()) o.Write(b, 0, b.Length); object n; if (Read(r).TryGetValue("decisions", out n)) Decisions = Convert.ToInt32(n); } catch (WebException e) { if (StatusOf(e) != 404) throw; } told = DateTime.UtcNow; toldDamaged = Convert.ToString(s["damaged"]);
        }
        void Pull()
        {
            var changed = new HashSet<string>();
            while (!stop)
            {
                var r = Read(Request("GET", "/sync/pull?since=" + st.Cursor, 60000)); Reached(); var recs = new List<Dictionary<string, object>>(); foreach (Dictionary<string, object> x in (System.Collections.ArrayList)r["records"]) recs.Add(x);
                if (recs.Count > 0) st.ApplyRemote(recs, Convert.ToInt64(r["last"]), changed); if (!(bool)r["more"]) break;
            }
            if (changed.Count > 0) { st.SpreadOverflow(changed); Changed(changed); }
        }
        // One bad file must never hold up the rest: a damaged one is set aside, a refused one is tried again in the next round.
        void Upload(string name)
        {
            if (!st.Check(name)) return;
            try { Send(name); refused.Remove(name); } catch (WebException e) { int s = StatusOf(e); if (s != 422 && s != 413) throw; if (refused.Add(name)) log("The server refused a file (" + (s == 413 ? "too large" : "it arrived damaged") + "); the rest continues"); }
        }
        void Send(string name)
        {
            var r = Request("PUT", "/sync/files/" + name, 30 * 60000); r.AllowWriteStreamBuffering = false; r.ContentType = "application/octet-stream";
            using (var f = File.OpenRead(st.PathOf(name))) { r.ContentLength = f.Length; using (var s = r.GetRequestStream()) f.CopyTo(s); } Read(r); Reached();
        }
        void Download()
        {
            var list = st.MissingFiles(); MissingCount = list.Count; var got = new HashSet<string>();
            foreach (var n in list)
            {
                if (stop) return; string tmp = st.TempFile();
                try
                {
                    using (var a = Request("GET", "/sync/files/" + n, 60000).GetResponse()) using (var s = a.GetResponseStream()) using (var f = File.Create(tmp)) { s.CopyTo(f); f.Flush(true); }
                    string sha; using (var f = File.OpenRead(tmp)) using (var h = SHA256.Create()) sha = BitConverter.ToString(h.ComputeHash(f)).Replace("-", "").ToLowerInvariant();
                    if (!n.StartsWith(sha)) { log("A file arrived damaged and will be fetched again"); continue; }
                    Directory.CreateDirectory(Path.GetDirectoryName(st.PathOf(n))); if (!st.Has(n)) File.Move(tmp, st.PathOf(n)); st.MarkChecked(n); MissingCount--; foreach (var u in st.OwnersOf(n)) got.Add(u); if (got.Count > 40) { Changed(got); got = new HashSet<string>(); }
                    if (st.Pending > 0) { if (got.Count > 0) Changed(got); wake.Set(); return; }   // new local work goes first
                }
                catch (WebException e) { if (StatusOf(e) != 404) { if (got.Count > 0) Changed(got); throw; } }
                finally { if (File.Exists(tmp)) File.Delete(tmp); }
            }
            if (got.Count > 0) Changed(got);
        }
        // one request stays open; the hub answers it the moment something changes
        void Listen()
        {
            while (!stop)
            {
                if (!Online) { Thread.Sleep(500); continue; }
                try { waiting = Request("GET", "/sync/wait?since=" + st.Cursor, 45000); long last = Convert.ToInt64(Read(waiting)["last"]); if (last > st.Cursor || MissingCount > 0) { wake.Set(); Thread.Sleep(300); } }
                catch (Exception) { if (!stop) { wake.Set(); Thread.Sleep(1000); } }
            }
        }
    }
}
