// Speaks DS Viewer's remote-database protocol (see server-prototype/PROTOCOL.md) on this PC only, backed by the local Store.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

namespace DsvCompanion
{
    public class DsServer
    {
        readonly Store st; readonly int port; readonly Action<string> log; readonly bool trace; TcpListener a, b; volatile bool stop;
        public DateTime LastActivity = DateTime.MinValue, LastWrite = DateTime.MinValue;
        static JavaScriptSerializer J() { return new JavaScriptSerializer { MaxJsonLength = int.MaxValue }; }
        const string PC = "PatientID,PatientNo,FirstName,LastName,PCreatedOn,PComments";
        const string SC = "s.StudyID AS StudyID,p.PatientID AS PatientID,s.SAlignment AS SAlignment,s.StudyDate AS StudyDate,s.SDescription AS SDescription,s.SComments AS SComments";
        const string SF = " FROM (SELECT s.StudyID,p.PatientID,s.SAlignment,s.StudyDate,s.SDescription,s.SComments FROM Study s JOIN Patient p ON p.Uid=s.PatientUid WHERE s.Deleted=0 AND p.Deleted=0 AND COALESCE(p.Archived,0)=0 AND s.StudyID<=65535 AND p.PatientID<=65535) WHERE 1=1 ";
        const string IC = "SELECT i.ImageID AS ImageID,s.StudyID AS StudyID,p.PatientID AS PatientID,i.IArrayPos AS IArrayPos,i.AcquireMode AS AcquireMode,i.ImageType AS ImageType,i.bRecording AS bRecording,i.TLocation AS TLocation,i.ImageDate AS ImageDate,i.IComments AS IComments,i.File AS File FROM Image i JOIN Study s ON s.Uid=i.StudyUid JOIN Patient p ON p.Uid=i.PatientUid WHERE i.Deleted=0 AND i.File IS NOT NULL ";
        static readonly HashSet<string> NumCols = new HashSet<string> { "PatientID", "StudyID", "ImageID", "SAlignment", "IArrayPos", "AcquireMode", "ImageType", "bRecording" };

        public DsServer(Store store, int basePort, Action<string> logger, bool traceOn) { st = store; port = basePort; log = logger; trace = traceOn; }
        public void Start()
        {
            a = new TcpListener(IPAddress.Loopback, port); b = new TcpListener(IPAddress.Loopback, port + 1); a.Start(); b.Start(); // this PC only
            Accept(a, Database); Accept(b, Files);
        }
        public void Stop() { stop = true; a.Stop(); b.Stop(); }
        void Accept(TcpListener l, Action<NetworkStream> handler)
        {
            new Thread(() =>
            {
                while (!stop)
                {
                    TcpClient c; try { c = l.AcceptTcpClient(); } catch (SocketException) { if (stop) return; continue; } catch (InvalidOperationException) { return; }
                    new Thread(() => { try { c.NoDelay = true; handler(c.GetStream()); } catch (IOException) { } catch (Exception e) { log("Connection problem: " + e.Message); } finally { c.Close(); } }) { IsBackground = true }.Start();
                }
            }) { IsBackground = true }.Start();
        }
        static string Line(Stream s)
        {
            var m = new MemoryStream(); int c;
            while ((c = s.ReadByte()) >= 0) { if (c == 10) return Encoding.UTF8.GetString(m.ToArray()); m.WriteByte((byte)c); if (m.Length > 4000000) throw new InvalidDataException("message too long"); if (m.Length == 3 && m.ToArray()[0] == 'E' && m.ToArray()[1] == 'O' && m.ToArray()[2] == 'F') return null; }
            return null;
        }
        void Reply(Stream s, int cmd, bool ok, object message)
        {
            string t = J().Serialize(new Dictionary<string, object> { { "command", cmd }, { "message", message }, { "success", ok }, { "version", 2 } });
            var x = Encoding.UTF8.GetBytes(t + "\n"); s.Write(x, 0, x.Length); if (trace) log("  -> " + (t.Length > 220 ? t.Substring(0, 220) + "..." : t));
        }
        static long I(Dictionary<string, object> p, string k) { object o; return p != null && p.TryGetValue(k, out o) && o != null && !(o is string && (string)o == "") ? Convert.ToInt64(o, CultureInfo.InvariantCulture) : 0; }
        static string T(Dictionary<string, object> p, string k) { object o; return p != null && p.TryGetValue(k, out o) && o != null ? Convert.ToString(o, CultureInfo.InvariantCulture) : ""; }
        // DS Viewer stops working if a number arrives as text or the other way round.
        static List<Dictionary<string, object>> Shape(List<Dictionary<string, object>> rows)
        { foreach (var r in rows) foreach (var k in new List<string>(r.Keys)) r[k] = NumCols.Contains(k) ? (object)Convert.ToInt64(r[k] ?? 0L) : Convert.ToString(r[k] ?? "", CultureInfo.InvariantCulture); return rows; }
        // DS Viewer doubles apostrophes in names itself (it expects them to be pasted into SQL), so O'Brien arrives as O''Brien.
        static string N(Dictionary<string, object> p, string k) { return T(p, k).Replace("''", "'"); }
        // Its second name search does the opposite and sends the apostrophe bare. Both copies of the typed text are put right here.
        static readonly Regex NameSearch = new Regex(@"^\s*AND \('(.*)' LIKE ''\|\|LastName\|\|FirstName\|\|'' OR '(.*)' LIKE ''\|\|LastName\|\|' '\|\|FirstName\|\|''\)\s*$", RegexOptions.Singleline);
        static string PatientFilter(string s)
        {
            var m = NameSearch.Match(s); if (m.Success && m.Groups[1].Value == m.Groups[2].Value) { string v = "'" + m.Groups[1].Value.Replace("''", "'").Replace("'", "''") + "'"; return " AND ( " + v + " LIKE LastName||FirstName OR " + v + " LIKE LastName||' '||FirstName )"; }
            string c = SafeSql.Clean(s); return Regex.IsMatch(c, @"^\s*AND PatientID > \d+\s*$") ? c + " ORDER BY PatientID DESC LIMIT 200" : c; // asked at every start: newest patients only
        }
        // Two PCs can fill the same frame while apart. DS Viewer would show only one, so the later picture moves to the next empty frame (same outcome on every PC).
        List<Dictionary<string, object>> Images(long pid, long sid)
        {
            List<Dictionary<string, object>> rows; object layout; lock (st.Gate) { rows = st.Db.Run(IC + "AND p.PatientID=? AND s.StudyID=? ORDER BY i.ImageDate,i.Uid", pid, sid); layout = st.Db.One("SELECT SAlignment FROM Study WHERE StudyID=?", sid); }
            rows.RemoveAll(r => !st.Has((string)r["File"])); foreach (var r in rows) r.Remove("File");
            foreach (var r in Store.Place(rows, Store.Frames(Convert.ToInt64(layout ?? 0L)))) rows.Remove(r);   // moved to an extra study by SpreadOverflow
            rows.Sort((x, y) => Convert.ToInt64(x["ImageID"]).CompareTo(Convert.ToInt64(y["ImageID"]))); return Shape(rows);
        }
        public long OpenPatient, OpenStudy;
        List<Dictionary<string, object>> Q(string sql, params object[] args) { lock (st.Gate) return Shape(st.Db.Run(sql, args)); }

        void Database(NetworkStream s)
        {
            string l;
            while ((l = Line(s)) != null)
            {
                LastActivity = DateTime.UtcNow; if (trace) log("DB " + l);
                int cmd = 0;
                try
                {
                    var q = J().Deserialize<Dictionary<string, object>>(l); cmd = (int)I(q, "command"); object po; q.TryGetValue("params", out po);
                    object result = Handle(cmd, po as Dictionary<string, object>, po as string ?? ""); Reply(s, cmd, true, result);
                }
                catch (IOException e) { log("Command " + cmd + " failed: " + e.Message); Reply(s, cmd, false, e.Message); }
                catch (Exception e) { log("Command " + cmd + " refused: " + e.Message); Reply(s, cmd, false, e.Message); }
            }
        }
        object Handle(int cmd, Dictionary<string, object> p, string text)
        {
            switch (cmd)
            {
                case 1: if (Regex.IsMatch(text, @"PatientID\s*>")) OpenPatient = OpenStudy = 0; return Q("SELECT " + PC + " FROM Patient WHERE Deleted=0 AND COALESCE(Archived,0)=0 AND PatientID<=65535 " + PatientFilter(text));
                case 2: return Q("SELECT *" + SF + " AND PatientID=? " + SafeSql.Clean(T(p, "params")), I(p, "PatientID"));
                case 3: OpenPatient = I(p, "PatientID"); OpenStudy = I(p, "StudyID"); return Images(OpenPatient, OpenStudy);
                case 13: { var r = Q("SELECT " + PC + " FROM Patient WHERE PatientID=?", I(p, "PatientID")); if (r.Count == 0) throw new InvalidOperationException("Patient not found"); return r[0]; }
                case 14: { var r = Q("SELECT *" + SF + " AND PatientID=? AND StudyID=?", I(p, "PatientID"), I(p, "StudyID")); if (r.Count == 0) throw new InvalidOperationException("Study not found"); return r[0]; }
                case 15: lock (st.Gate) return new Dictionary<string, object> { { "count", st.Db.One("SELECT COUNT(*) FROM Patient WHERE Deleted=0 AND COALESCE(Archived,0)=0 " + SafeSql.Clean(text)) } };
                case 16: return Q("SELECT *" + SF + SafeSql.Clean(text).Replace("IN ( )", "IN ( -1 )"));
            }
            LastWrite = DateTime.UtcNow;
            if ((cmd == 4 || cmd == 5) && st.HighestId >= Store.MaxId) throw new InvalidOperationException("DS Viewer cannot hold more than 65535 patients or studies.");
            switch (cmd)
            {
                case 4: return New(st.Change("patient", Store.NewUid(), Store.D("PatientNo", T(p, "PatientNo"), "FirstName", N(p, "FirstName"), "LastName", N(p, "LastName"), "PComments", N(p, "PComments"), "PinYin", N(p, "PinYin"), "PCreatedOn", Store.Now(), "Deleted", 0), 0));
                case 5: return New(st.Change("study", Store.NewUid(), Store.D("PatientUid", st.UidOf("patient", I(p, "PatientID")), "StudyDate", Store.Now(), "SAlignment", I(p, "SAlignment"), "SDescription", T(p, "SDescription"), "SComments", T(p, "SComments"), "Deleted", 0), 0));
                case 6:
                    {
                        if (I(p, "OnlyGetNewID") != 0) { long r = st.ReserveImageId(); lock (reserved) reserved.Add(r); return New(r); }
                        long id = 0; lock (reserved) if (reserved.Count > 0) { id = reserved[reserved.Count - 1]; reserved.Remove(id); }
                        if (id == 0) id = st.ReserveImageId();
                        var f = Store.D("PatientUid", st.UidOf("patient", I(p, "PatientID")), "StudyUid", st.UidOf("study", I(p, "StudyID")), "IArrayPos", I(p, "IArrayPos"), "AcquireMode", I(p, "AcquireMode"), "ImageType", I(p, "ImageType"), "bRecording", 0, "TLocation", T(p, "TLocation"), "ImageDate", Store.Now(), "IComments", T(p, "IComments"), "Deleted", 0);
                        string file; lock (early) if (early.TryGetValue(id, out file)) { f["File"] = file; early.Remove(id); }
                        return New(st.Change("image", Store.NewUid(), f, id));
                    }
                case 7: st.Change("patient", st.UidOf("patient", I(p, "PatientID")), Store.D("Deleted", 1), 0); return "";
                case 8: st.Change("study", st.UidOf("study", I(p, "StudyID")), Store.D("Deleted", 1), 0); return "";
                case 9: st.Change("image", st.UidOf("image", I(p, "ImageID")), Store.D("Deleted", 1), 0); return "";
                case 10: return Edit("patient", p, "PatientID", "PatientNo", "FirstName", "LastName", "PinYin");
                case 12: return Edit("image", p, "ImageID", "TLocation", "IComments", "bRecording");
                default: throw new NotSupportedException("Command " + cmd + " is not supported");
            }
        }
        readonly List<long> reserved = new List<long>(); readonly Dictionary<long, string> early = new Dictionary<long, string>();
        static Dictionary<string, object> New(long id) { return new Dictionary<string, object> { { "NewID", id } }; }
        object Edit(string kind, Dictionary<string, object> p, string idName, params string[] fields)
        { var f = new Dictionary<string, object>(); foreach (var k in fields) if (p.ContainsKey(k)) f[k] = Store.Kinds[kind].Numbers.Contains(k) ? (object)I(p, k) : kind == "patient" ? N(p, k) : T(p, k); if (f.Count > 0) st.Change(kind, st.UidOf(kind, I(p, idName)), f, 0); return ""; }

        public event Action FoundDamage = delegate { };
        // ---- files: 1 download, 2 upload, 3 delete, 4 voice note download, 5 voice note upload
        void Files(NetworkStream s)
        {
            string l;
            while ((l = Line(s)) != null)
            {
                LastActivity = DateTime.UtcNow; if (trace) log("FILE " + l);
                int cmd = 0;
                try
                {
                    var q = J().Deserialize<Dictionary<string, object>>(l); cmd = (int)I(q, "command"); object po; q.TryGetValue("params", out po); var p = po as Dictionary<string, object>; long iid = I(p, "iid");
                    if (cmd == 1 || cmd == 4)
                    {
                        var r = st.Row("image", iid); string name = r == null ? null : r[cmd == 1 ? "File" : "Wav"] as string; string path = name == null ? null : st.PathOf(name);
                        if (path == null || !File.Exists(path)) { Reply(s, cmd, false, "This file has not arrived on this PC yet."); continue; }
                        if (new FileInfo(path).Length < 64 << 20 && !st.Check(name)) { FoundDamage(); Reply(s, cmd, false, "This file was damaged on this PC. A good copy is being fetched from the Umbrel."); continue; }
                        using (var f = File.OpenRead(path)) { Reply(s, cmd, true, new Dictionary<string, object> { { "FileName", I(p, "pid") + "-" + I(p, "sid") + "-" + iid + Path.GetExtension(path) }, { "FileSize", f.Length } }); try { f.CopyTo(s); } catch (IOException) { return; } }   // DS Viewer hangs up once it sees that its cached copy has the same size
                    }
                    else if (cmd == 2 || cmd == 5)
                    {
                        LastWrite = DateTime.UtcNow; long size = I(p, "FileSize"); if (size <= 0 || size > 4L << 30) throw new InvalidDataException("bad file size " + size);
                        string tmp = st.TempFile();
                        try
                        {
                            using (var f = File.Create(tmp)) { var buf = new byte[65536]; long left = size; while (left > 0) { int n = s.Read(buf, 0, (int)Math.Min(left, buf.Length)); if (n <= 0) throw new IOException("upload stopped early"); f.Write(buf, 0, n); left -= n; } f.Flush(true); }
                            string name = st.Adopt(tmp); if (trace) log("  received " + size + " bytes " + name);
                            var r = st.Row("image", iid);
                            if (r == null) { if (cmd == 2) lock (early) early[iid] = name; }   // the file can arrive before the image record
                            else st.Change("image", (string)r["Uid"], Store.D(cmd == 2 ? "File" : "Wav", name), 0);
                        }
                        finally { if (File.Exists(tmp)) File.Delete(tmp); }
                        Reply(s, cmd, true, "");
                    }
                    else if (cmd == 3) Reply(s, cmd, true, "");   // the record is marked deleted separately; the file itself is always kept
                    else throw new NotSupportedException("File command " + cmd + " is not supported");
                }
                catch (IOException e) { log("File command " + cmd + " failed: " + e.Message); throw; }
                catch (Exception e) { log("File command " + cmd + " refused: " + e.Message); Reply(s, cmd, false, e.Message); }
            }
        }
    }
}
