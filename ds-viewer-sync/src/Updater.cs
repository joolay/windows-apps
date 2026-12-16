// Looks for a newer version in the owner's repository on GitHub, and fetches it. Only a file signed with the owner's key is ever accepted.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace DsvCompanion
{
    public class UpdateInfo
    {
        public Version Number; public long Size; public string Hash, Signature; public List<string> Notes = new List<string>();
        // exactly what is signed: changing any part of the announcement breaks the signature
        public string Signed { get { return "DS Viewer Sync update\n" + Number + "\n" + Size + "\n" + Hash + "\n" + string.Join("\n", Notes.ToArray()); } }
        public static UpdateInfo Parse(string json, string key)
        {
            var d = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(json); var u = new UpdateInfo { Number = new Version((string)d["version"]), Size = Convert.ToInt64(d["size"]), Hash = (string)d["sha256"], Signature = (string)d["signature"] }; foreach (string n in (ArrayList)d["notes"]) u.Notes.Add(n);
            using (var r = new RSACryptoServiceProvider()) { r.PersistKeyInCsp = false; r.FromXmlString(key); if (!r.VerifyData(Encoding.UTF8.GetBytes(u.Signed), "SHA256", Convert.FromBase64String(u.Signature))) throw new CryptographicException("The update is not signed by the owner and was refused."); }
            if (u.Size < 1 || u.Size > 200L << 20) throw new FormatException("The update announcement is not valid."); return u;
        }
    }

    public class Updater
    {
        public const string Feed = "https://raw.githubusercontent.com/joolay/windows-apps/main/ds-viewer-sync/download/";
        const string Setup = "DS Viewer Sync Setup.exe";
        readonly string feed, key, folder; readonly Action<string> log; readonly Version now; volatile bool busy, stop; Timer timer;
        public volatile UpdateInfo Ready; public volatile string Problem = ""; public DateTime Looked = DateTime.MinValue;
        public bool Busy { get { return busy; } }
        // folder: private to this Windows user, so nobody else on the PC can put a file there
        public Updater(string address, string publicKey, string place, Version current, Action<string> logger) { feed = address; key = publicKey; folder = place; now = current; log = logger; }
        public void Start(int firstSeconds) { timer = new Timer(o => Look(), null, firstSeconds * 1000, 6 * 60 * 60 * 1000); }
        public void Stop() { stop = true; if (timer != null) timer.Dispose(); }
        public void Now() { ThreadPool.QueueUserWorkItem(o => Look()); }
        static Version Tidy(Version v) { return new Version(v.Major, v.Minor, Math.Max(0, v.Build)); }
        string Fetched(UpdateInfo u) { return Path.Combine(folder, u.Number.ToString(3), Setup); }

        HttpWebRequest Request(string name) { var r = (HttpWebRequest)WebRequest.Create(feed + Uri.EscapeDataString(name)); r.UserAgent = "DS Viewer Sync"; r.Timeout = r.ReadWriteTimeout = 60000; r.CachePolicy = new System.Net.Cache.RequestCachePolicy(System.Net.Cache.RequestCacheLevel.NoCacheNoStore); return r; }
        void Look()
        {
            lock (this) { if (busy || stop) return; busy = true; }
            try
            {
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; string json; using (var a = Request("update.json").GetResponse()) using (var t = new StreamReader(a.GetResponseStream(), Encoding.UTF8)) json = t.ReadToEnd();
                var u = UpdateInfo.Parse(json, key); if (Tidy(u.Number) > Tidy(now)) { if (!Good(Fetched(u), u)) Fetch(u); if (Ready == null || Ready.Number != u.Number) log("Version " + u.Number + " is ready to install"); Ready = u; } else Ready = null; Problem = ""; Looked = DateTime.Now;
            }
            catch (Exception e)
            {
                var w = e as WebException; var h = w == null ? null : w.Response as HttpWebResponse; string p = h != null ? "The update page answered with error " + (int)h.StatusCode + "." : w != null ? "The update page cannot be reached. Is this PC on the internet?" : e.Message; if (p != Problem) log("Looking for updates: " + p); Problem = p;
            }
            finally { busy = false; }
        }
        void Fetch(UpdateInfo u)
        {
            string to = Fetched(u), t = to + ".part"; Directory.CreateDirectory(Path.GetDirectoryName(to)); if (Care.FreeOn(to, out dummy) < u.Size * 3 + (50L << 20)) throw new IOException("There is too little space for the update.");
            using (var a = Request(Setup).GetResponse()) using (var s = a.GetResponseStream()) using (var f = File.Create(t)) { var b = new byte[65536]; long n = 0; for (int k; (k = s.Read(b, 0, b.Length)) > 0 && !stop;) { if ((n += k) > u.Size) throw new IOException("The update did not arrive correctly and will be fetched again."); f.Write(b, 0, k); } f.Flush(true); }
            if (!Good(t, u)) { File.Delete(t); throw new IOException("The update did not arrive correctly and will be fetched again."); } if (File.Exists(to)) File.Delete(to); File.Move(t, to);
        }
        long dummy;
        static bool Good(string file, UpdateInfo u) { return File.Exists(file) && new FileInfo(file).Length == u.Size && Store.HashOf(file) == u.Hash; }

        // ---- installing. The file is checked once more and kept locked, so it cannot be swapped between the check and the start.
        public void Install(UpdateInfo u, string ownSetup, string arguments) { Keep(ownSetup); Run(Fetched(u), u.Hash, arguments); }
        static void Run(string file, string hash, string arguments)
        {
            using (var f = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read)) { using (var h = SHA256.Create()) if (BitConverter.ToString(h.ComputeHash(f)).Replace("-", "").ToLowerInvariant() != hash) throw new IOException("The installer was changed after it was checked. Nothing was installed."); Process.Start(new ProcessStartInfo(file, arguments) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(file) }).Dispose(); }
        }
        // the installer of the version now in use stays available, to go back to
        string Old { get { return Path.Combine(folder, "previous"); } }
        void Keep(string ownSetup) { Directory.CreateDirectory(Old); string to = Path.Combine(Old, Setup), note = Path.Combine(Old, "version.txt"); File.Delete(note); Store.CopyFlushed(ownSetup, to); File.WriteAllLines(note, new[] { now.ToString(3), Store.HashOf(to) }); }
        public string Previous { get { try { string n = Path.Combine(Old, "version.txt"); if (!File.Exists(n)) return null; var l = File.ReadAllLines(n); return l.Length == 2 && l[0] != now.ToString(3) && File.Exists(Path.Combine(Old, Setup)) ? l[0] : null; } catch (IOException) { return null; } } }
        public void Back(string arguments) { var l = File.ReadAllLines(Path.Combine(Old, "version.txt")); Run(Path.Combine(Old, Setup), l[1], arguments); }
        // installers that are not needed any more
        public void Tidy() { try { if (Directory.Exists(folder)) foreach (var d in Directory.GetDirectories(folder)) { Version v; if (Version.TryParse(Path.GetFileName(d), out v) && Tidy(v) <= Tidy(now)) Directory.Delete(d, true); } } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    }
}
