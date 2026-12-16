// Lets this PC be the server for the other PCs: the same server program as the DICOM Server app, started and watched by DS Viewer Sync.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace DsvCompanion
{
    public class HubHost
    {
        // the program that runs the server (Node.js), straight from its makers; a file with another fingerprint is refused
        public const string NodeHash = "f691be7921d1e32d13307f3ed4ef16958d2ea36b69586c5a51043cbd220ca825"; public const long NodeSize = 87428936;
        public static string NodeUrl = "https://nodejs.org/dist/v22.24.0/win-x64/node.exe", Parts = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DS Viewer Sync", "server");
        public static int SyncPort = 7785, WebPort = 3947; public static bool OnlyHere;   // OnlyHere: for tests, not open to the network
        public const int Off = 0, Fetching = 1, Starting = 2, Running = 3, Failed = 4;
        public volatile int State; public volatile int Percent; public volatile string Problem = ""; public readonly string Data;
        readonly Func<bool> made; readonly Action<string> log; readonly string token; volatile bool stop; Process p; Thread thread; volatile string lastError = ""; readonly object gate = new object();

        // existing: true when the server data was made before, so a missing folder is a missing drive and never a fresh start
        public HubHost(string data, Func<bool> existing, Action<string> logger) { Data = data; made = existing; log = logger; var b = new byte[32]; using (var r = RandomNumberGenerator.Create()) r.GetBytes(b); token = BitConverter.ToString(b).Replace("-", "").ToLowerInvariant(); }
        static string Node { get { return Path.Combine(Parts, "node-22.24.0", "node.exe"); } }
        public static bool HasNode { get { return File.Exists(Node); } }
        public void Start() { State = Starting; thread = new Thread(Work) { IsBackground = true, Name = "server" }; thread.Start(); }
        public void Stop() { stop = true; Process q; lock (gate) q = p; if (q != null) try { q.StandardInput.Close(); if (!q.WaitForExit(8000)) q.Kill(); } catch (InvalidOperationException) { } catch (IOException) { } if (thread != null) thread.Join(3000); State = Off; }

        void Work()
        {
            int wait = 2000; while (!stop)
            {
                try
                {
                    if (made() && !File.Exists(Path.Combine(Data, "sync", "sync.db"))) throw new IOException("The server data was not found in " + Data + ". Connect that drive.");
                    GetNode(); if (stop) return; State = Starting; string app = Unpack(); Directory.CreateDirectory(Data); var began = DateTime.UtcNow; RunOnce(app); if (stop) return;
                    if ((DateTime.UtcNow - began).TotalMinutes > 5) wait = 2000; throw new IOException(lastError == "" ? "The server stopped unexpectedly and is started again." : lastError);
                }
                catch (Exception e) { if (stop) return; if (e.Message != Problem) log("Server: " + e.Message); Problem = e is WebException ? "Could not fetch a part from nodejs.org. Is this PC on the internet?" : e.Message; State = Failed; }
                for (int i = 0; i < wait && !stop; i += 250) Thread.Sleep(250); wait = Math.Min(wait * 2, 30000);
            }
        }
        void RunOnce(string app)
        {
            var i = new ProcessStartInfo(Node, "--no-warnings pc.js") { WorkingDirectory = app, UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true }; var e = i.EnvironmentVariables;
            e["PORT"] = WebPort.ToString(); e["SYNC_PORT"] = SyncPort.ToString(); e["SYNC_HOST"] = OnlyHere ? "127.0.0.1" : "0.0.0.0"; e["TOKEN"] = token; e["LAN"] = Address; e["DATA_DIR"] = Data; e["ORTHANC_URL"] = "none"; e["NO_WATCH"] = "1"; e["SERVER_PC"] = "1"; e["NODE_ENV"] = "production"; e.Remove("NODE_OPTIONS");
            lastError = ""; var q = new Process { StartInfo = i }; q.OutputDataReceived += (o, a) => { if (a.Data == "READY") { Problem = ""; State = Running; log("This PC is the server for the other PCs"); } }; q.ErrorDataReceived += (o, a) => { if (!string.IsNullOrWhiteSpace(a.Data) && lastError == "") { lastError = a.Data.Trim(); } };
            lock (gate) { if (stop) return; q.Start(); p = q; } q.BeginOutputReadLine(); q.BeginErrorReadLine(); q.WaitForExit(); lock (gate) p = null; q.Dispose();
        }
        // the server's own files travel inside this program and are written afresh at every start
        static string Unpack()
        {
            string to = Path.Combine(Parts, "app"); if (Directory.Exists(to)) Directory.Delete(to, true);
            using (var s = System.Reflection.Assembly.GetExecutingAssembly().GetManifestResourceStream("server")) using (var z = new ZipArchive(s, ZipArchiveMode.Read)) foreach (var f in z.Entries) { string n = f.FullName.Replace('/', '\\'); if (n.EndsWith("\\")) continue; string t = Path.Combine(to, n); Directory.CreateDirectory(Path.GetDirectoryName(t)); using (var a = f.Open()) using (var b = File.Create(t)) a.CopyTo(b); }
            return to;
        }
        void GetNode()
        {
            if (File.Exists(Node) && Store.HashOf(Node) == NodeHash) return; State = Fetching; Percent = 0; log("Fetching the server part from " + new Uri(NodeUrl).Host); Directory.CreateDirectory(Path.GetDirectoryName(Node)); string t = Node + ".part"; ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            var r = (HttpWebRequest)WebRequest.Create(NodeUrl); r.UserAgent = "DS Viewer Sync"; r.Timeout = r.ReadWriteTimeout = 60000;
            using (var a = r.GetResponse()) using (var s = a.GetResponseStream()) using (var f = File.Create(t)) { var b = new byte[65536]; long n = 0; for (int k; (k = s.Read(b, 0, b.Length)) > 0;) { if (stop) return; if ((n += k) > NodeSize) break; f.Write(b, 0, k); Percent = (int)(n * 100 / NodeSize); } f.Flush(true); }
            if (Store.HashOf(t) != NodeHash) { File.Delete(t); throw new IOException("The server part did not arrive correctly. It is fetched again."); } if (File.Exists(Node)) File.Delete(Node); File.Move(t, Node);
        }

        // ---- what DS Viewer Sync asks its own server
        string Ask(string path, string body)
        {
            var r = (HttpWebRequest)WebRequest.Create("http://127.0.0.1:" + WebPort + path); r.Proxy = null; r.Timeout = 15000; r.Method = "POST"; r.Headers["x-token"] = token; r.Headers["x-requested-with"] = "jz"; r.ContentType = "application/json"; var b = Encoding.UTF8.GetBytes(body); r.ContentLength = b.Length; using (var s = r.GetRequestStream()) s.Write(b, 0, b.Length);
            using (var a = r.GetResponse()) using (var t = new StreamReader(a.GetResponseStream(), Encoding.UTF8)) return t.ReadToEnd();
        }
        public string AddPc(string name) { var j = new JavaScriptSerializer(); return (string)j.Deserialize<Dictionary<string, object>>(Ask("/api/sync/devices", j.Serialize(new Dictionary<string, object> { { "name", name } })))["code"]; }
        public string Page() { return "http://127.0.0.1:" + WebPort + "/open?t=" + Ask("/ticket", ""); }

        // ---- the address for the other PCs: the one on the network card that leads to the router
        public static string Address
        {
            get
            {
                string any = ""; try { foreach (var n in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (n.OperationalStatus != OperationalStatus.Up || n.NetworkInterfaceType == NetworkInterfaceType.Loopback || n.NetworkInterfaceType == NetworkInterfaceType.Tunnel) continue; var p = n.GetIPProperties(); bool gate = false; foreach (var g in p.GatewayAddresses) if (g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any)) gate = true;
                    foreach (var a in p.UnicastAddresses) if (a.Address.AddressFamily == AddressFamily.InterNetwork && !a.Address.ToString().StartsWith("169.254.")) { if (gate) return a.Address.ToString(); any = a.Address.ToString(); }
                } } catch (NetworkInformationException) { } return any;
            }
        }

        // ---- Windows Firewall: only this program, only its sync port, only PCs on the same local network
        const string Rule = "DS Viewer Server";
        public static bool Allowed()
        {
            if (OnlyHere) return true; using (var q = Process.Start(new ProcessStartInfo("netsh.exe", "advfirewall firewall show rule name=\"" + Rule + "\"") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })) { q.StandardOutput.ReadToEnd(); q.WaitForExit(); return q.ExitCode == 0; }
        }
        public static string RuleCommand { get { return "/c netsh advfirewall firewall delete rule name=all dir=in program=\"" + Node + "\" & netsh advfirewall firewall add rule name=\"" + Rule + "\" dir=in action=allow protocol=TCP localport=" + SyncPort + " remoteip=localsubnet profile=any program=\"" + Node + "\""; } }
        // Windows asks the user for permission; returns false when they say no
        public static bool Allow() { try { using (var q = Process.Start(new ProcessStartInfo("cmd.exe", RuleCommand) { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden })) q.WaitForExit(); } catch (System.ComponentModel.Win32Exception) { return false; } return Allowed(); }

        // a server that falls asleep is no use to the other PCs (the screen may still switch off)
        [DllImport("kernel32.dll")] static extern uint SetThreadExecutionState(uint f); public static void Awake(bool on) { SetThreadExecutionState(on ? 0x80000001u : 0x80000000u); }
    }
}
