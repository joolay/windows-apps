// The companion's own database: a full local copy of patients, studies and images that DS Viewer works from.
// Every local change is also written to an outbox so it can be synced when the hub is reachable.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;

namespace DsvCompanion
{
    public sealed class Sql : IDisposable
    {
        const string L = "winsqlite3.dll"; const CallingConvention C = CallingConvention.StdCall;
        [DllImport(L, CallingConvention = C)] static extern int sqlite3_open_v2(byte[] f, out IntPtr db, int flags, IntPtr vfs);
        [DllImport(L, CallingConvention = C)] static extern int sqlite3_close(IntPtr db);
        [DllImport(L, CallingConvention = C)] static extern int sqlite3_busy_timeout(IntPtr db, int ms);
        [DllImport(L, CallingConvention = C, CharSet = CharSet.Unicode)] static extern int sqlite3_prepare16_v2(IntPtr db, string sql, int n, out IntPtr st, IntPtr tail);
        [DllImport(L, CallingConvention = C)] static extern int sqlite3_step(IntPtr st);
        [DllImport(L, CallingConvention = C)] static extern int sqlite3_finalize(IntPtr st);
        [DllImport(L, CallingConvention = C)] static extern int sqlite3_column_count(IntPtr st);
        [DllImport(L, CallingConvention = C)] static extern int sqlite3_column_type(IntPtr st, int i);
        [DllImport(L, CallingConvention = C)] static extern long sqlite3_column_int64(IntPtr st, int i);
        [DllImport(L, CallingConvention = C)] static extern IntPtr sqlite3_column_text16(IntPtr st, int i);
        [DllImport(L, CallingConvention = C)] static extern IntPtr sqlite3_column_name16(IntPtr st, int i);
        [DllImport(L, CallingConvention = C, CharSet = CharSet.Unicode)] static extern int sqlite3_bind_text16(IntPtr st, int i, string v, int n, IntPtr d);
        [DllImport(L, CallingConvention = C)] static extern int sqlite3_bind_int64(IntPtr st, int i, long v);
        [DllImport(L, CallingConvention = C)] static extern int sqlite3_bind_null(IntPtr st, int i);
        [DllImport(L, CallingConvention = C)] static extern long sqlite3_last_insert_rowid(IntPtr db);
        [DllImport(L, CallingConvention = C)] static extern IntPtr sqlite3_errmsg16(IntPtr db);
        IntPtr db;
        public Sql(string path)
        {
            int rc = sqlite3_open_v2(Encoding.UTF8.GetBytes(path + "\0"), out db, 0x6 /* read-write, create */, IntPtr.Zero);
            if (rc != 0) { Dispose(); throw new IOException("Cannot open the companion database (error " + rc + ")"); }
            sqlite3_busy_timeout(db, 8000);
        }
        public long LastId { get { return sqlite3_last_insert_rowid(db); } }
        public List<Dictionary<string, object>> Run(string sql, params object[] args)
        {
            IntPtr st; var rows = new List<Dictionary<string, object>>();
            if (sqlite3_prepare16_v2(db, sql, -1, out st, IntPtr.Zero) != 0) throw new IOException("Database: " + Marshal.PtrToStringUni(sqlite3_errmsg16(db)));
            try
            {
                for (int i = 0; i < args.Length; i++)
                {
                    object a = args[i]; int rc;
                    if (a == null) rc = sqlite3_bind_null(st, i + 1);
                    else if (a is int || a is long || a is bool) rc = sqlite3_bind_int64(st, i + 1, Convert.ToInt64(a));
                    else rc = sqlite3_bind_text16(st, i + 1, Convert.ToString(a, CultureInfo.InvariantCulture), -1, new IntPtr(-1));
                    if (rc != 0) throw new IOException("Database: cannot bind value " + (i + 1));
                }
                int r;
                while ((r = sqlite3_step(st)) == 100)
                {
                    var o = new Dictionary<string, object>(); int n = sqlite3_column_count(st);
                    for (int i = 0; i < n; i++)
                    {
                        string name = Marshal.PtrToStringUni(sqlite3_column_name16(st, i)); int t = sqlite3_column_type(st, i);
                        o[name] = t == 5 ? null : t == 1 ? (object)sqlite3_column_int64(st, i) : Marshal.PtrToStringUni(sqlite3_column_text16(st, i));
                    }
                    rows.Add(o);
                }
                if (r != 101) throw new IOException("Database: " + Marshal.PtrToStringUni(sqlite3_errmsg16(db)));
            }
            finally { sqlite3_finalize(st); }
            return rows;
        }
        public object One(string sql, params object[] args) { var r = Run(sql, args); if (r.Count == 0) return null; foreach (var v in r[0].Values) return v; return null; }
        public void Dispose() { if (db != IntPtr.Zero) { sqlite3_close(db); db = IntPtr.Zero; } }
    }

    // DS Viewer sends pieces of SQL text. Nothing is passed on as received: the text is cut into tokens, each checked against a short list, and rebuilt.
    public static class SafeSql
    {
        static readonly HashSet<string> Words = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
            "AND", "OR", "LIKE", "IN", "ORDER", "BY", "ASC", "DESC", "LIMIT", "NOT", "BETWEEN", "INSTR",
            "PatientID", "PatientNo", "FirstName", "LastName", "PinYin", "PComments", "PCreatedOn",
            "StudyID", "StudyDate", "SComments", "SDescription", "SAlignment" };
        public static string Clean(string s)
        {
            var o = new StringBuilder(" "); int depth = 0; s = s ?? "";
            if (s.Length > 200000) throw new FormatException("query too long");
            for (int i = 0; i < s.Length; )
            {
                char c = s[i];
                if (char.IsWhiteSpace(c)) { i++; continue; }
                if (c == '\'')
                {
                    int j = i + 1; while (true) { if (j >= s.Length) throw new FormatException("unfinished text"); if (s[j] == '\'') { if (j + 1 < s.Length && s[j + 1] == '\'') { j += 2; continue; } break; } j++; }
                    o.Append(s, i, j - i + 1).Append(' '); i = j + 1; continue;
                }
                if (char.IsDigit(c)) { int j = i; while (j < s.Length && char.IsDigit(s[j])) j++; o.Append(s, i, j - i).Append(' '); i = j; continue; }
                if (char.IsLetter(c))
                {
                    int j = i; while (j < s.Length && (char.IsLetterOrDigit(s[j]) || s[j] == '_')) j++; string w = s.Substring(i, j - i);
                    if (!Words.Contains(w)) throw new FormatException("word not allowed: " + w);
                    o.Append(w).Append(' '); i = j; continue;
                }
                if (c == '(') depth++; if (c == ')' && --depth < 0) throw new FormatException("brackets do not match");
                string two = i + 1 < s.Length ? s.Substring(i, 2) : "";
                if (two == ">=" || two == "<=" || two == "<>" || two == "||" || two == "!=") { o.Append(two).Append(' '); i += 2; continue; }
                if ("(),=<>".IndexOf(c) >= 0) { o.Append(c).Append(' '); i++; continue; }
                throw new FormatException("character not allowed: " + c);
            }
            if (depth != 0) throw new FormatException("brackets do not match");
            return o.ToString();
        }
    }

    public class Kind { public string Table, Id; public string[] Fields; public HashSet<string> Numbers; }

    public class BlankPatient { public string Uid, Label, Added, Note; public long Studies, Binned; public bool New; public bool Keep { get { return New || Note != "" || Binned > 0; } } }

    public class Store : IDisposable
    {
        public readonly string Root; public readonly object Gate = new object(); public readonly Sql Db; readonly Action<string> log;
        public event Action LocalChange = delegate { };
        static readonly JavaScriptSerializer J = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
        public static readonly Dictionary<string, Kind> Kinds = new Dictionary<string, Kind> {
            { "patient", new Kind { Table = "Patient", Id = "PatientID", Fields = new[] { "PatientNo", "FirstName", "LastName", "PComments", "PinYin", "PCreatedOn", "Deleted", "Archived", "ArchivedIn" }, Numbers = new HashSet<string> { "Deleted", "Archived" } } },
            { "study", new Kind { Table = "Study", Id = "StudyID", Fields = new[] { "PatientUid", "StudyDate", "SAlignment", "SDescription", "SComments", "Deleted" }, Numbers = new HashSet<string> { "Deleted", "SAlignment" } } },
            { "image", new Kind { Table = "Image", Id = "ImageID", Fields = new[] { "PatientUid", "StudyUid", "IArrayPos", "AcquireMode", "ImageType", "bRecording", "TLocation", "ImageDate", "IComments", "File", "Wav", "Deleted" }, Numbers = new HashSet<string> { "Deleted", "IArrayPos", "AcquireMode", "ImageType", "bRecording" } } } };

        public Store(string root, Action<string> logger)
        {
            Root = root; log = logger; Directory.CreateDirectory(Path.Combine(root, "files"));
            string broken; Db = OpenSafe(root, logger, out broken);
            Db.Run("PRAGMA journal_mode=WAL"); Db.Run("PRAGMA synchronous=FULL");
            Db.Run("CREATE TABLE IF NOT EXISTS Patient(PatientID INTEGER PRIMARY KEY AUTOINCREMENT, Uid TEXT UNIQUE NOT NULL, PatientNo TEXT, FirstName TEXT, LastName TEXT, PComments TEXT, PinYin TEXT, PCreatedOn TEXT, Deleted INTEGER DEFAULT 0, Stamps TEXT)");
            Db.Run("CREATE TABLE IF NOT EXISTS Study(StudyID INTEGER PRIMARY KEY AUTOINCREMENT, Uid TEXT UNIQUE NOT NULL, PatientUid TEXT, StudyDate TEXT, SAlignment INTEGER, SDescription TEXT, SComments TEXT, Deleted INTEGER DEFAULT 0, Stamps TEXT)");
            Db.Run("CREATE TABLE IF NOT EXISTS Image(ImageID INTEGER PRIMARY KEY AUTOINCREMENT, Uid TEXT UNIQUE NOT NULL, PatientUid TEXT, StudyUid TEXT, IArrayPos INTEGER, AcquireMode INTEGER, ImageType INTEGER, bRecording INTEGER, TLocation TEXT, ImageDate TEXT, IComments TEXT, File TEXT, Wav TEXT, Deleted INTEGER DEFAULT 0, Stamps TEXT)");
            // Archived (set on the PC Sync page): 1 = hidden in DS Viewer, 2 = hidden and its image files need not be kept on the PCs, 3 = its images are in an archive file (ArchivedIn)
            if (Db.One("SELECT 1 FROM pragma_table_info('Patient') WHERE name='Archived'") == null) Db.Run("ALTER TABLE Patient ADD COLUMN Archived INTEGER DEFAULT 0");
            if (Db.One("SELECT 1 FROM pragma_table_info('Patient') WHERE name='ArchivedIn'") == null) Db.Run("ALTER TABLE Patient ADD COLUMN ArchivedIn TEXT");
            Db.Run("CREATE INDEX IF NOT EXISTS StudyByPatient ON Study(PatientUid)"); Db.Run("CREATE INDEX IF NOT EXISTS ImageByStudy ON Image(StudyUid)");
            // Outbox: local changes not yet confirmed by the hub. Seen: how much of the hub's history this PC had when the change was made (used to spot conflicts).
            Db.Run("CREATE TABLE IF NOT EXISTS Outbox(Seq INTEGER PRIMARY KEY AUTOINCREMENT, Id TEXT NOT NULL, Kind TEXT, Uid TEXT, Fields TEXT, Seen INTEGER, At INTEGER, Stamps TEXT)"); Db.Run("CREATE INDEX IF NOT EXISTS OutboxUid ON Outbox(Uid)");
            Db.Run("CREATE TABLE IF NOT EXISTS Meta(Key TEXT PRIMARY KEY, Value TEXT)");
            if (Meta("base") == null)
            {
                // DS Viewer caches pictures by number. A new database numbers its images from its own range, so an old cached picture can never show up under another patient.
                // Patient and study numbers must stay small: DS Viewer keeps only 16 bits of them (see MaxId).
                long start = (1 + BitConverter.ToUInt32(Guid.NewGuid().ToByteArray(), 0) % 1500) * 1000000L;
                Tx(() => { Db.Run("INSERT INTO sqlite_sequence(name,seq) VALUES('Image',?)", start); Db.Run("INSERT INTO Meta(Key,Value) VALUES('base',?)", start.ToString()); return 0; });
            }
            Db.Run("CREATE TABLE IF NOT EXISTS FileCheck(Name TEXT PRIMARY KEY, At INTEGER)"); if (broken != null) Salvage(broken);
        }

        // ---- the database file itself: checked at every start, replaced by the newest good backup when it is damaged
        static bool Sound(Sql d) { return d.One("PRAGMA quick_check") as string == "ok"; }
        public static bool SoundFile(string f) { try { using (var d = new Sql(f)) return Sound(d) && d.One("SELECT 1 FROM sqlite_master WHERE name='Image'") != null; } catch (IOException) { return false; } }
        static Sql OpenSafe(string root, Action<string> log, out string broken)
        {
            string f = Path.Combine(root, "companion.db"); broken = null; var d = new Sql(f);
            try { if (Sound(d)) return d; } catch (IOException e) { if (e.Message.IndexOf("malformed") < 0 && e.Message.IndexOf("not a database") < 0) { d.Dispose(); throw; } }
            d.Dispose(); string good = null, far = Outside.Folder(root); var all = Backups(root); if (far != null) all.AddRange(BackupsIn(Path.Combine(far, "database"))); foreach (var b in all) if (good == null && SoundFile(b)) good = b;
            if (good == null) throw new IOException("The database on this PC is damaged and there is no good backup of it. Nothing was changed. The files are in " + root);
            string aside = Path.Combine(root, "damaged", "database-" + DateTime.Now.ToString("yyyyMMdd-HHmmss")); Directory.CreateDirectory(aside); foreach (var x in new[] { "", "-wal", "-shm" }) if (File.Exists(f + x)) File.Move(f + x, Path.Combine(aside, "companion.db" + x));
            File.Copy(good, f); broken = Path.Combine(aside, "companion.db"); log("The database was damaged. The backup " + Path.GetFileName(good) + " is now used; the damaged one was kept."); return new Sql(f);
        }
        // Newer work comes back from the server. What had not been sent yet is read from the damaged database as far as possible.
        void Salvage(string broken)
        {
            int n = 0; try
            {
                // pictures added since the backup get new numbers, so DS Viewer's own cache cannot show an old picture under a reused number
                Db.Run("UPDATE sqlite_sequence SET seq=seq+1000000 WHERE name='Image'");
                using (var d = new Sql(broken)) foreach (var r in d.Run("SELECT Id,Kind,Uid,Fields,Seen,At,Stamps FROM Outbox ORDER BY Seq"))
                {
                    if (Db.One("SELECT 1 FROM Outbox WHERE Id=?", r["Id"]) != null) continue; var f = J.Deserialize<Dictionary<string, object>>((string)r["Fields"]);
                    Tx(() => { Write((string)r["Kind"], (string)r["Uid"], f, 0); var s = new Dictionary<string, object>(); foreach (var k in f.Keys) s[k] = r["At"]; Stamp((string)r["Kind"], (string)r["Uid"], s); Db.Run("INSERT INTO Outbox(Id,Kind,Uid,Fields,Seen,At,Stamps) VALUES(?,?,?,?,?,?,?)", r["Id"], r["Kind"], r["Uid"], r["Fields"], r["Seen"], r["At"], r["Stamps"]); return 0; }); n++;
                }
                log("Recovered " + n + " change(s) that had not been sent yet");
            }
            catch (Exception e) { log("Unsent changes could only be recovered in part (" + n + "): " + e.Message); }
        }
        public static List<string> Backups(string root) { return BackupsIn(Path.Combine(root, "backups")); }
        public static List<string> BackupsIn(string d) { var l = Directory.Exists(d) ? new List<string>(Directory.GetFiles(d, "companion-*.db")) : new List<string>(); l.Sort(StringComparer.Ordinal); l.Reverse(); return l; }
        public string LastBackup { get { var l = Backups(Root); return l.Count == 0 ? "" : File.GetLastWriteTime(l[0]).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture); } }
        // a complete, checked copy of the database in one file
        public void CopyDatabase(string to)
        {
            lock (Gate)
            {
                if (!Sound(Db)) throw new IOException("the database has an error. Restart this program: it will go back to the last good backup."); Db.Run("VACUUM INTO ?", to);
                using (var d = new Sql(to)) { if (!Sound(d)) throw new IOException("the copy is not correct"); foreach (var t in new[] { "Patient", "Study", "Image", "Outbox", "Meta" }) if (Convert.ToInt64(d.One("SELECT COUNT(*) FROM " + t)) != Convert.ToInt64(Db.One("SELECT COUNT(*) FROM " + t))) throw new IOException("the copy is not complete"); }
            }
        }
        public bool Backup(bool again = false)
        {
            string d = Path.Combine(Root, "backups"), f = Path.Combine(d, "companion-" + DateTime.Now.ToString("yyyyMMdd", CultureInfo.InvariantCulture) + ".db"), t = f + ".part"; if (File.Exists(f) && !again) return false;
            Directory.CreateDirectory(d); if (File.Exists(t)) File.Delete(t); CopyDatabase(t); using (var s = new FileStream(t, FileMode.Open, FileAccess.ReadWrite)) s.Flush(true); if (File.Exists(f)) File.Delete(f); File.Move(t, f);
            var l = Backups(Root); for (int i = 7; i < l.Count; i++) File.Delete(l[i]); return true;
        }
        public void Dispose() { lock (Gate) Db.Dispose(); }
        // DS Viewer opens number 65537 as number 1, which is another patient. Records above the limit are therefore never shown to it.
        public const int MaxId = 65535;
        public long HighestId { get { lock (Gate) return Math.Max(Convert.ToInt64(Db.One("SELECT COALESCE(MAX(PatientID),0) FROM Patient")), Convert.ToInt64(Db.One("SELECT COALESCE(MAX(StudyID),0) FROM Study"))); } }
        public long HighestPatient { get { lock (Gate) return Convert.ToInt64(Db.One("SELECT COALESCE(MAX(PatientID),0) FROM Patient")); } }
        // is there a patient among these records that was not here before? knownTo: the highest number seen until now
        public bool NewPatients(ICollection<string> uids, ref long knownTo)
        {
            lock (Gate) { var r = Db.Run("SELECT Uid FROM Patient WHERE PatientID>? AND Deleted=0 AND COALESCE(Archived,0)=0", knownTo); knownTo = HighestPatient; foreach (var x in r) if (uids.Contains((string)x["Uid"])) return true; return false; }
        }
        public void StartNumbersAt(long n) { lock (Gate) foreach (var t in new[] { "Patient", "Study" }) { Db.Run("DELETE FROM sqlite_sequence WHERE name=?", t); Db.Run("INSERT INTO sqlite_sequence(name,seq) VALUES(?,?)", t, n - 1); } }   // tests only
        public string Meta(string k) { lock (Gate) return Db.One("SELECT Value FROM Meta WHERE Key=?", k) as string; }
        public void Meta(string k, string v) { lock (Gate) Db.Run("INSERT OR REPLACE INTO Meta(Key,Value) VALUES(?,?)", k, v); }
        public static string Now() { return DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture); }
        public T Tx<T>(Func<T> f)
        {
            lock (Gate)
            {
                Db.Run("BEGIN IMMEDIATE");
                try { var r = f(); Db.Run("COMMIT"); return r; } catch { try { Db.Run("ROLLBACK"); } catch (IOException) { } throw; }
            }
        }
        public Dictionary<string, object> Row(string kind, long id) { lock (Gate) { var k = Kinds[kind]; var r = Db.Run("SELECT * FROM " + k.Table + " WHERE " + k.Id + "=?", id); return r.Count > 0 ? r[0] : null; } }
        public Dictionary<string, object> Row(string kind, string uid) { lock (Gate) { var r = Db.Run("SELECT * FROM " + Kinds[kind].Table + " WHERE Uid=?", uid); return r.Count > 0 ? r[0] : null; } }
        public string UidOf(string kind, long id) { var r = Row(kind, id); if (r == null) throw new InvalidOperationException("That " + kind + " no longer exists."); return (string)r["Uid"]; }

        // Writes the fields to the table without recording a change (used for both local edits and changes coming from the hub).
        public void Write(string kind, string uid, Dictionary<string, object> f, long forceId)
        {
            var k = Kinds[kind]; var cols = new List<string>(); var vals = new List<object>();
            foreach (var n in k.Fields) if (f.ContainsKey(n)) { cols.Add(n); object v = f[n]; vals.Add(v == null ? null : k.Numbers.Contains(n) ? (object)Convert.ToInt64(v) : Convert.ToString(v, CultureInfo.InvariantCulture)); }
            if (Db.One("SELECT 1 FROM " + k.Table + " WHERE Uid=?", uid) != null)
            {
                if (cols.Count == 0) return; vals.Add(uid);
                Db.Run("UPDATE " + k.Table + " SET " + string.Join("=?,", cols) + "=? WHERE Uid=?", vals.ToArray()); return;
            }
            cols.Add("Uid"); vals.Add(uid); if (forceId > 0) { cols.Add(k.Id); vals.Add(forceId); }
            var q = new string[cols.Count]; for (int i = 0; i < q.Length; i++) q[i] = "?";
            Db.Run("INSERT INTO " + k.Table + "(" + string.Join(",", cols) + ") VALUES(" + string.Join(",", q) + ")", vals.ToArray());
        }
        // A change made on this PC: stored and queued for the hub in one transaction.
        public long Change(string kind, string uid, Dictionary<string, object> f, long forceId)
        {
            long id = Tx(() =>
            {
                var cur = Row(kind, uid);
                if (cur != null) { var same = new List<string>(); foreach (var x in f) if (cur.ContainsKey(x.Key) && Convert.ToString(cur[x.Key], CultureInfo.InvariantCulture) == Convert.ToString(x.Value, CultureInfo.InvariantCulture)) same.Add(x.Key); foreach (var s in same) f.Remove(s); if (f.Count == 0) return (long)cur[Kinds[kind].Id]; }
                Write(kind, uid, f, forceId); var now = new Dictionary<string, object>(); foreach (var k in f.Keys) now[k] = UnixMs(); Stamp(kind, uid, now);
                Queue(kind, uid, f, Cursor);
                return (long)Row(kind, uid)[Kinds[kind].Id];
            });
            LocalChange(); return id;
        }
        void Queue(string kind, string uid, Dictionary<string, object> f, long seen, string stamps = null) { Db.Run("INSERT INTO Outbox(Id,Kind,Uid,Fields,Seen,At,Stamps) VALUES(?,?,?,?,?,?,?)", Guid.NewGuid().ToString("N"), kind, uid, J.Serialize(f), seen, stamps == null ? UnixMs() : 1L, stamps); }
        // when each value was really set, so that a restored or new hub can still tell old from new
        void Stamp(string kind, string uid, Dictionary<string, object> at)
        { string t = Kinds[kind].Table, o = Db.One("SELECT Stamps FROM " + t + " WHERE Uid=?", uid) as string; var s = o == null ? new Dictionary<string, object>() : J.Deserialize<Dictionary<string, object>>(o); foreach (var x in at) s[x.Key] = x.Value; Db.Run("UPDATE " + t + " SET Stamps=? WHERE Uid=?", J.Serialize(s), uid); }
        public static long UnixMs() { return (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds; }

        // ---- sync
        public long Cursor { get { long n; long.TryParse(Meta("cursor") ?? "0", out n); return n; } }
        public long Pending { get { lock (Gate) return (long)Db.One("SELECT COUNT(*) FROM Outbox"); } }
        public List<Dictionary<string, object>> NextBatch(int n)
        { lock (Gate) { var r = Db.Run("SELECT Seq,Id,Kind,Uid,Fields,Seen,At,Stamps FROM Outbox ORDER BY Seq LIMIT ?", n); foreach (var x in r) { x["Fields"] = J.Deserialize<Dictionary<string, object>>((string)x["Fields"]); if (x["Stamps"] != null) x["Stamps"] = J.Deserialize<Dictionary<string, object>>((string)x["Stamps"]); } return r; } }
        public void Sent(long upToSeq) { lock (Gate) Db.Run("DELETE FROM Outbox WHERE Seq<=?", upToSeq); }
        // News from the hub. A field with a change still waiting to be sent is left alone: the hub decides once it has seen that change, and tells us.
        public void ApplyRemote(List<Dictionary<string, object>> recs, long cursor, HashSet<string> changed)
        {
            Tx(() =>
            {
                foreach (var r in recs)
                {
                    string kind = (string)r["kind"], uid = (string)r["uid"]; if (!Kinds.ContainsKey(kind)) continue; var f = new Dictionary<string, object>((Dictionary<string, object>)r["fields"]);
                    foreach (var o in Db.Run("SELECT Fields FROM Outbox WHERE Uid=?", uid)) foreach (var k in J.Deserialize<Dictionary<string, object>>((string)o["Fields"]).Keys) f.Remove(k);
                    var cur = Row(kind, uid); bool diff = cur == null; if (!diff) foreach (var x in f) if (cur.ContainsKey(x.Key) && Convert.ToString(cur[x.Key], CultureInfo.InvariantCulture) != Convert.ToString(x.Value, CultureInfo.InvariantCulture)) diff = true;
                    if (diff) Write(kind, uid, f, 0);
                    object at; if (r.TryGetValue("at", out at)) { var s = new Dictionary<string, object>(); foreach (var x in (Dictionary<string, object>)at) if (f.ContainsKey(x.Key)) s[x.Key] = x.Value; Stamp(kind, uid, s); }
                    if (!diff) continue; changed.Add(uid); if (cur != null && cur.ContainsKey("StudyUid")) changed.Add((string)cur["StudyUid"]);
                    foreach (var k in new[] { "StudyUid", "PatientUid" }) { object p; if (f.TryGetValue(k, out p) && p != null) changed.Add((string)p); }
                }
                Db.Run("INSERT OR REPLACE INTO Meta(Key,Value) VALUES('cursor',?)", cursor.ToString()); return 0;
            });
        }
        // Linked to a new or restored hub: offer it everything this PC has.
        public void SendEverything()
        {
            Tx(() =>
            {
                Db.Run("UPDATE Outbox SET Seen=0"); Db.Run("INSERT OR REPLACE INTO Meta(Key,Value) VALUES('cursor','0')");
                foreach (var kind in new[] { "patient", "study", "image" }) foreach (var r in Db.Run("SELECT * FROM " + Kinds[kind].Table))
                { var f = new Dictionary<string, object>(); foreach (var n in Kinds[kind].Fields) if (r[n] != null) f[n] = r[n]; Queue(kind, (string)r["Uid"], f, 0, r["Stamps"] as string); }
                return 0;
            });
        }
        // Frames in each DS Viewer layout, counted on screen. More pictures than frames crashes DS Viewer.
        public static int Frames(long layout) { switch (layout) { case 6: return 4; case 7: return 6; case 2: case 4: case 5: case 15: case 18: case 20: return (int)layout; default: return 1; } }
        // Gives every picture its own frame; the earliest keeps the frame it was saved in. Returns the ones that do not fit. Rows must be sorted by date and id, so all PCs agree.
        public static List<Dictionary<string, object>> Place(List<Dictionary<string, object>> rows, int frames)
        {
            var used = new HashSet<long>(); var late = new List<Dictionary<string, object>>(); var left = new List<Dictionary<string, object>>();
            foreach (var r in rows) { long n = Convert.ToInt64(r["IArrayPos"] ?? 0L); if (n < 0 || n >= frames || !used.Add(n)) late.Add(r); }
            foreach (var r in late) { long n = 0; while (n < frames && used.Contains(n)) n++; if (n < frames) { used.Add(n); r["IArrayPos"] = n; } else left.Add(r); }
            return left;
        }
        // Two PCs filled one study while apart: what does not fit moves to an extra study. Every PC makes the same one, so it is created once.
        public int SpreadOverflow(IEnumerable<string> studies)
        {
            int moved = 0;
            foreach (var first in studies)
            {
                var s = Row("study", first); if (s == null || (long)s["Deleted"] != 0 || s["PatientUid"] == null) continue;
                List<Dictionary<string, object>> rows; lock (Gate) rows = Db.Run("SELECT Uid,IArrayPos FROM Image WHERE StudyUid=? AND Deleted=0 AND File IS NOT NULL ORDER BY ImageDate,Uid", first);
                var left = Place(rows, Frames(Convert.ToInt64(s["SAlignment"] ?? 0L))); if (left.Count == 0) continue;
                for (int n = 1, k = 0; k < left.Count; n++)
                {
                    string uid = Stable("extra", first, n.ToString()); var x = Row("study", uid); if (x != null && (long)x["Deleted"] != 0) continue;
                    if (x == null) Change("study", uid, D("PatientUid", s["PatientUid"], "StudyDate", s["StudyDate"], "SAlignment", 18, "SDescription", "18 pictures", "SComments", "Extra images: the study was full", "Deleted", 0), 0);
                    long room; lock (Gate) room = 18 - (long)Db.One("SELECT COUNT(*) FROM Image WHERE StudyUid=? AND Deleted=0", uid);
                    for (; room > 0 && k < left.Count; room--, k++) { Change("image", (string)left[k]["Uid"], D("StudyUid", uid), 0); moved++; }
                }
            }
            if (moved > 0) log(moved + " image(s) did not fit and were moved to an extra study"); return moved;
        }
        public long Count(string table) { lock (Gate) return (long)Db.One("SELECT COUNT(*) FROM " + table + " WHERE Deleted=0" + (table == "Patient" ? " AND COALESCE(Archived,0)=0" : table == "Image" ? " AND COALESCE(PatientUid,'') NOT IN (SELECT Uid FROM Patient WHERE Archived>0)" : "")); }
        // Patients without a single image. Counted apart: images in the recycle bin (deleted themselves, or with their study).
        public List<BlankPatient> Blanks()
        {
            var l = new List<BlankPatient>(); string since = DateTime.Now.AddDays(-14).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            lock (Gate) foreach (var r in Db.Run("SELECT p.Uid,p.PatientNo,p.FirstName,p.LastName,p.PComments,p.PCreatedOn,COALESCE(s.n,0) Studies,COALESCE(i.gone,0) Binned FROM Patient p LEFT JOIN (SELECT PatientUid u,COUNT(*) n FROM Study WHERE Deleted=0 GROUP BY PatientUid) s ON s.u=p.Uid LEFT JOIN (SELECT m.PatientUid u,SUM(CASE WHEN m.Deleted=0 AND COALESCE(t.Deleted,0)=0 THEN 1 ELSE 0 END) live,SUM(CASE WHEN m.Deleted=0 AND COALESCE(t.Deleted,0)=0 THEN 0 ELSE 1 END) gone FROM Image m LEFT JOIN Study t ON t.Uid=m.StudyUid GROUP BY m.PatientUid) i ON i.u=p.Uid WHERE p.Deleted=0 AND COALESCE(i.live,0)=0 ORDER BY p.PCreatedOn,p.LastName,p.FirstName"))
            {
                string made = r["PCreatedOn"] as string ?? ""; var b = new BlankPatient { Uid = (string)r["Uid"], Label = ((r["LastName"] as string ?? "") + ", " + (r["FirstName"] as string ?? "")).Trim(',', ' '), Added = made, Note = (r["PComments"] as string ?? "").Trim(), Studies = Convert.ToInt64(r["Studies"]), Binned = Convert.ToInt64(r["Binned"]), New = string.CompareOrdinal(made, since) >= 0 };
                string no = (r["PatientNo"] as string ?? "").Trim(); if (no != "") b.Label += (b.Label == "" ? "" : "  ") + "(" + no + ")"; if (b.Label == "") b.Label = "(no name)"; l.Add(b);
            }
            return l;
        }
        // Marks them deleted, like deleting in DS Viewer. Whoever got an image since the list was made stays.
        public int ClearBlanks(ICollection<string> uids)
        {
            int n = 0; var still = new HashSet<string>(); foreach (var b in Blanks()) still.Add(b.Uid);
            foreach (var u in uids) if (still.Contains(u) && Tx(() => (long)Db.One("SELECT COUNT(*) FROM Image m LEFT JOIN Study t ON t.Uid=m.StudyUid WHERE m.PatientUid=? AND m.Deleted=0 AND COALESCE(t.Deleted,0)=0", u)) == 0) { Change("patient", u, D("Deleted", 1), 0); n++; } return n;
        }
        public long ArchivedCount { get { lock (Gate) return (long)Db.One("SELECT COUNT(*) FROM Patient WHERE Deleted=0 AND Archived>0"); } }
        // files that only archived patients use, where the owner chose to free the space on the PCs
        public List<string> Releasable(int limit) { var l = new List<string>(); lock (Gate) foreach (var r in Db.Run("SELECT n FROM (SELECT File n, PatientUid p FROM Image UNION ALL SELECT Wav, PatientUid FROM Image) WHERE n IS NOT NULL GROUP BY n HAVING SUM(CASE WHEN p IN (SELECT Uid FROM Patient WHERE Archived>=2) THEN 0 ELSE 1 END)=0")) if (l.Count < limit && Has((string)r["n"])) l.Add((string)r["n"]); return l; }
        public bool Has(string file) { return File.Exists(PathOf(file)); }
        public List<string> MissingFiles()
        {
            var l = new List<string>(); lock (Gate) foreach (var r in Db.Run("SELECT File,Wav FROM Image WHERE Deleted=0 AND COALESCE(PatientUid,'') NOT IN (SELECT Uid FROM Patient WHERE Archived>0) ORDER BY ImageDate DESC")) foreach (var k in new[] { "File", "Wav" }) { var n = r[k] as string; if (n != null && !l.Contains(n) && !Has(n)) l.Add(n); }
            return l;
        }
        public List<string> AllFiles() { var l = new List<string>(); lock (Gate) foreach (var r in Db.Run("SELECT File n FROM Image WHERE File IS NOT NULL UNION SELECT Wav FROM Image WHERE Wav IS NOT NULL")) l.Add((string)r["n"]); return l; }
        public List<string> DueForCheck(int days, int limit) { var l = new List<string>(); lock (Gate) foreach (var r in Db.Run("SELECT n FROM (SELECT File n FROM Image UNION SELECT Wav FROM Image) LEFT JOIN FileCheck ON Name=n WHERE n IS NOT NULL AND COALESCE(At,0)<=? ORDER BY COALESCE(At,0) LIMIT ?", UnixMs() - days * 86400000L, limit)) l.Add((string)r["n"]); return l; }
        public void MarkChecked(string file) { lock (Gate) Db.Run("INSERT OR REPLACE INTO FileCheck(Name,At) VALUES(?,?)", file, UnixMs()); }
        public static string HashOf(string path) { using (var f = File.OpenRead(path)) using (var s = SHA256.Create()) return BitConverter.ToString(s.ComputeHash(f)).Replace("-", "").ToLowerInvariant(); }
        public static void CopyFlushed(string from, string to) { using (var a = File.OpenRead(from)) using (var b = File.Create(to)) { a.CopyTo(b); b.Flush(true); } }
        static bool SameAsName(string path, string file)
        {
            try { return HashOf(path) == file.Substring(0, 64); }
            catch (IOException e) { int w = e.HResult & 0xFFFF; if (w == 23 || w == 1117 || w == 1392) return false; throw; }   // unreadable sectors; anything else (file in use) is not damage
        }
        // Is the file still exactly what was saved? A damaged one is set aside, never deleted, and a good copy is then fetched from the server.
        public bool Check(string file)
        {
            string p = PathOf(file); if (!File.Exists(p)) return false; if (SameAsName(p, file) || SameAsName(p, file)) { MarkChecked(file); return true; }
            string d = Path.Combine(Root, "damaged"); Directory.CreateDirectory(d); string to = Path.Combine(d, file); if (File.Exists(to)) File.Delete(p); else File.Move(p, to);
            log("A stored file was damaged on this disk and was set aside: " + file.Substring(0, 12) + ". A good copy will be fetched."); return false;
        }
        // damaged files for which no good copy has come back yet
        public int DamagedCount { get { var d = Path.Combine(Root, "damaged"); int n = 0; if (Directory.Exists(d)) foreach (var f in Directory.GetFiles(d)) if (System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(f), "^[0-9a-f]{64}\\.[a-z0-9]{2,4}$") && !Has(Path.GetFileName(f))) n++; return n; } }
        public List<string> OwnersOf(string file) { var l = new List<string>(); lock (Gate) foreach (var r in Db.Run("SELECT Uid,StudyUid,PatientUid FROM Image WHERE File=? OR Wav=?", file, file)) foreach (var v in r.Values) if (v != null) l.Add((string)v); return l; }
        public static string NewUid() { return Guid.NewGuid().ToString("N"); }

        // Image ids are handed out before the image is saved. They are reserved so a synced image can never take the same number.
        public long ReserveImageId()
        {
            return Tx(() =>
            {
                long n = Math.Max(Convert.ToInt64(Db.One("SELECT COALESCE(MAX(ImageID),0) FROM Image")), Convert.ToInt64(Db.One("SELECT COALESCE((SELECT seq FROM sqlite_sequence WHERE name='Image'),0)"))) + 1;
                if (Db.One("SELECT 1 FROM sqlite_sequence WHERE name='Image'") == null) Db.Run("INSERT INTO sqlite_sequence(name,seq) VALUES('Image',?)", n); else Db.Run("UPDATE sqlite_sequence SET seq=? WHERE name='Image'", n);
                return n;
            });
        }

        // ---- files: stored by content (SHA-256), so nothing is ever overwritten and the same file is kept once
        public string PathOf(string file) { if (file == null || !System.Text.RegularExpressions.Regex.IsMatch(file, "^[0-9a-f]{64}\\.[a-z0-9]{2,4}$")) throw new FormatException("bad file name"); return Path.Combine(Root, "files", file.Substring(0, 2), file); }
        public static string Ext(byte[] h)
        {
            if (h.Length > 2 && h[0] == 0xFF && h[1] == 0xD8) return "jpg"; if (h.Length > 132 && Encoding.ASCII.GetString(h, 128, 4) == "DICM") return "dcm";
            if (h.Length > 12 && Encoding.ASCII.GetString(h, 0, 4) == "RIFF") return Encoding.ASCII.GetString(h, 8, 4) == "WAVE" ? "wav" : "avi";
            if (h.Length > 12 && Encoding.ASCII.GetString(h, 4, 4) == "ftyp") return "mp4"; if (h.Length > 2 && h[0] == 'B' && h[1] == 'M') return "bmp"; if (h.Length > 4 && h[0] == 0x89 && h[1] == 'P') return "png"; return "bin";
        }
        public string TempFile() { var d = Path.Combine(Root, "incoming"); Directory.CreateDirectory(d); return Path.Combine(d, Guid.NewGuid().ToString("N")); }
        public string Adopt(string temp)
        {
            string sha, ext; using (var f = File.OpenRead(temp)) { var h = new byte[Math.Min(f.Length, 160)]; int o = 0, n; while (o < h.Length && (n = f.Read(h, o, h.Length - o)) > 0) o += n; ext = Ext(h); f.Position = 0; using (var s = SHA256.Create()) sha = BitConverter.ToString(s.ComputeHash(f)).Replace("-", "").ToLowerInvariant(); }
            string name = sha + "." + ext, to = PathOf(name); Directory.CreateDirectory(Path.GetDirectoryName(to));
            if (File.Exists(to) && Check(name)) File.Delete(temp); else File.Move(temp, to); return name;   // a damaged older copy is replaced by this good one
        }

        // ---- first start: copy an existing DS Viewer database (read-only on the original)
        public class ImportReport { public int Patients, Studies, Images, NewImages; public readonly List<string> Missing = new List<string>(), Suspect = new List<string>(), Wrong = new List<string>(); public bool Complete { get { return Wrong.Count == 0; } } }
        public int ImportFrom(string dsv) { return ImportChecked(dsv, null).NewImages; }
        // Copies what is not here yet, compares every file with the original, and then checks that each record of the original is present.
        public ImportReport ImportChecked(string dsv, Action<int, int> progress)
        {
            var rep = new ImportReport(); var pid = new Dictionary<string, string>(); var sid = new Dictionary<string, string>();
            using (var db = new Db(Path.Combine(dsv, "Data\\HData.db")))
            {
                foreach (var r in db.Query("SELECT PatientID,PatientNo,FirstName,LastName,PComments,PinYin,PCreatedOn FROM Patient WHERE COALESCE(PDeleted,0)=0"))
                { string u = Stable("patient", r[0], r[6] + "|" + r[1] + "|" + r[2] + "|" + r[3]); pid[r[0]] = u; if (Row("patient", u) == null) Change("patient", u, D("PatientNo", r[1], "FirstName", r[2], "LastName", r[3], "PComments", r[4], "PinYin", r[5], "PCreatedOn", r[6], "Deleted", 0), 0); }
                foreach (var r in db.Query("SELECT StudyID,PatientID,StudyDate,SAlignment,SDescription,SComments FROM Study WHERE COALESCE(SDeleted,0)=0"))
                { if (!pid.ContainsKey(r[1])) continue; string u = Stable("study", r[0], pid[r[1]] + r[2]); sid[r[0]] = u; if (Row("study", u) == null) Change("study", u, D("PatientUid", pid[r[1]], "StudyDate", r[2], "SAlignment", Num(r[3]), "SDescription", r[4], "SComments", r[5], "Deleted", 0), 0); }
                var images = new List<string[]>(); foreach (var r in db.Query("SELECT ImageID,StudyID,PatientID,IArrayPos,AcquireMode,TLocation,ImageDate,IComments,ImageType,bRecording FROM Image WHERE COALESCE(IDeleted,0)=0")) if (sid.ContainsKey(r[1]) && pid.ContainsKey(r[2])) images.Add(r);
                foreach (var r in images)
                {
                    if (progress != null) progress(++rep.Images, images.Count); else rep.Images++;
                    string label = r[2] + "-" + r[1] + "-" + r[0], u = Stable("image", r[0], sid[r[1]] + r[6]), stem = Path.Combine(dsv, "Images", r[2], r[1], label), src = null; foreach (var e in new[] { ".dcm", ".jpg", ".bmp", ".mp4", ".avi" }) if (File.Exists(stem + e)) { src = stem + e; break; }
                    var have = Row("image", u); if (have != null && Has((string)have["File"]) && Check((string)have["File"])) continue;
                    if (src == null) { if (have == null) { rep.Missing.Add(label); log("Not copied, the file is missing in the old database: " + label); } continue; }
                    try
                    {
                        string file = CopyIn(src), wav = File.Exists(stem + ".wav") ? CopyIn(stem + ".wav") : null; if (have != null) continue;   // only the file was needed again
                        if (!LooksWhole(PathOf(file))) { rep.Suspect.Add(label); log("Copied as it is, but this picture was probably already damaged in the old database: " + label); }
                        Change("image", u, D("PatientUid", pid[r[2]], "StudyUid", sid[r[1]], "IArrayPos", Num(r[3]), "AcquireMode", Num(r[4]), "ImageType", Num(r[8]) != 0 ? Num(r[8]) : src.EndsWith(".dcm") ? 1 : 2, "bRecording", wav != null ? Num(r[9]) : 0, "Wav", wav, "TLocation", r[5], "ImageDate", r[6], "IComments", r[7], "File", file, "Deleted", 0), 0); rep.NewImages++;
                    }
                    catch (IOException e) { rep.Wrong.Add(label + ": " + e.Message); log("Could not copy " + label + ": " + e.Message); }
                }
                foreach (var u in pid.Values) if (Row("patient", u) == null) rep.Wrong.Add("a patient"); foreach (var u in sid.Values) if (Row("study", u) == null) rep.Wrong.Add("a study");
                foreach (var r in images) { string label = r[2] + "-" + r[1] + "-" + r[0]; var x = Row("image", Stable("image", r[0], sid[r[1]] + r[6])); if (x == null ? !rep.Missing.Contains(label) && !rep.Wrong.Exists(w => w.StartsWith(label + ":")) : (long)x["Deleted"] == 0 && !Has((string)x["File"])) rep.Wrong.Add(label + ": not here after copying"); }
                rep.Patients = pid.Count; rep.Studies = sid.Count;
            }
            return rep;
        }
        // copies one file in and proves the copy equals the original
        string CopyIn(string src)
        {
            for (int tries = 0; ; tries++)
            {
                string t = TempFile(); try { string want = HashOf(src); CopyFlushed(src, t); if (HashOf(t) == want) return Adopt(t); } finally { if (File.Exists(t)) File.Delete(t); }
                if (tries == 2) throw new IOException("the copy differs from the original");
            }
        }
        // can the picture be read to the end? Other types are only checked for being empty.
        public static bool LooksWhole(string path)
        {
            var i = new FileInfo(path); if (i.Length < 100) return false; string e = i.Extension; if (e != ".jpg" && e != ".bmp") return e != ".bin";
            try
            {
                if (e == ".jpg") using (var f = File.OpenRead(path)) { var b = new byte[(int)Math.Min(f.Length, 65536)]; f.Position = f.Length - b.Length; int o = 0, n; while (o < b.Length && (n = f.Read(b, o, b.Length - o)) > 0) o += n; bool end = false; for (int k = b.Length - 2; k >= 0 && !end; k--) end = b[k] == 0xFF && b[k + 1] == 0xD9; if (!end) return false; }
                using (var f = File.OpenRead(path)) using (var p = System.Drawing.Image.FromStream(f, false, true)) return p.Width > 0;
            }
            catch (ArgumentException) { return false; } catch (OutOfMemoryException) { return false; }
        }
        static string Stable(string a, string b, string c) { using (var m = SHA256.Create()) return BitConverter.ToString(m.ComputeHash(Encoding.UTF8.GetBytes(a + "|" + b + "|" + c)), 0, 16).Replace("-", "").ToLowerInvariant(); }
        static long Num(string s) { long n; long.TryParse(s, out n); return n; }
        public static Dictionary<string, object> D(params object[] kv) { var d = new Dictionary<string, object>(); for (int i = 0; i < kv.Length; i += 2) d[(string)kv[i]] = kv[i + 1]; return d; }
    }
}
