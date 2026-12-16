// Archived patients in a file of their own, for a USB drive that is kept elsewhere.
// It is an ordinary zip: the pictures can be opened on any computer, and archive.json holds everything needed to bring a patient back, even into a new system.
// Order matters: write, flush, read everything back and compare, and only then tell the Umbrel, which is what frees the space.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace DsvCompanion
{
    public class ArchivePatient { public string Uid, Label, Last; public int Images; public long Size; public bool Hidden; }

    public static class ArchiveFile
    {
        public const int MinYears = 10; public static long PartSize = 3200L << 20;   // USB drives are often FAT32, which cannot hold files above 4 GB
        static readonly JavaScriptSerializer J = new JavaScriptSerializer { MaxJsonLength = int.MaxValue, RecursionLimit = 50 };
        public class Report { public int Done; public readonly List<string> Files = new List<string>(), Left = new List<string>(); }

        static string Safe(string s, int max) { var b = new StringBuilder(); foreach (char c in s ?? "") b.Append(c < 32 || "\\/:*?\"<>|".IndexOf(c) >= 0 ? '_' : c); s = b.ToString().Trim(); if (s.Length > max) s = s.Substring(0, max); s = s.Trim('.', ' '); return s == "" ? "unknown" : s; }
        static string Text(Dictionary<string, object> r, string k) { object v; return r.TryGetValue(k, out v) && v != null ? Convert.ToString(v, CultureInfo.InvariantCulture) : ""; }
        static Dictionary<string, object> Plain(string kind, Dictionary<string, object> r) { var o = new Dictionary<string, object> { { "Uid", r["Uid"] } }; foreach (var k in Store.Kinds[kind].Fields) if (r[k] != null && k != "Archived" && k != "ArchivedIn") o[k] = r[k]; return o; }
        static string HashOf(Stream s) { using (var h = SHA256.Create()) return BitConverter.ToString(h.ComputeHash(s)).Replace("-", "").ToLowerInvariant(); }

        public static Report Create(Store st, SyncClient sync, int years, List<ArchivePatient> who, string folder, Action<string> tell)
        {
            if (years < MinYears) throw new ArgumentException("Choose " + MinYears + " years or more."); if (who.Count == 0) throw new ArgumentException("Nobody is ticked.");
            if (sync == null || !sync.Caught || st.Pending > 0) throw new InvalidOperationException("This PC must be connected to the Umbrel and in step with it first.");
            string p = Outside.Check(st.Root, folder); if (p != null) throw new IOException(p); long need = 64L << 20, total; foreach (var x in who) need += x.Size; if (!folder.StartsWith("\\\\") && Care.FreeOn(folder, out total) < need) throw new IOException("Not enough space there: " + Care.Size(need) + " is needed.");
            var rep = new Report(); string stamp = DateTime.Now.ToString("yyyy-MM-dd HHmmss", CultureInfo.InvariantCulture); int at = 0, part = 0;
            while (at < who.Count)
            {
                string name = "DS Viewer Archive " + stamp + (++part > 1 ? " part " + part : "") + ".zip", path = Path.Combine(folder, name), tmp = path + ".part"; var uids = new List<string>(); var files = new Dictionary<string, object>();
                try
                {
                    using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.ReadWrite))
                    {
                        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create, true))
                        {
                            var list = new List<object>();
                            for (; at < who.Count && (uids.Count == 0 || fs.Length < PartSize); at++)
                            {
                                tell("Writing patient " + (at + 1) + " of " + who.Count + "..."); var one = One(st, sync, zip, who[at], files); if (one == null) { rep.Left.Add(who[at].Label); continue; } list.Add(one); uids.Add(who[at].Uid);
                            }
                            if (uids.Count > 0)
                            {
                                Put(zip, "archive.json", J.Serialize(new Dictionary<string, object> { { "format", "dsviewer-archive" }, { "version", 1 }, { "made", Store.Now() }, { "patients", list }, { "files", files } }));
                                Put(zip, "READ ME.txt", "Archived DS Viewer patients. This file contains patient data and is not encrypted: keep it in a safe place.\r\n\r\nThe folder \"Patients\" holds the X-rays as ordinary pictures.\r\nTo bring a patient back into DS Viewer: DS Viewer Sync, button \"Archive...\", then \"Open an archive file...\".\r\nDo not change or repack this file. Keep a second copy on another drive.\r\n");
                            }
                        }
                        fs.Flush(true);
                    }
                    if (uids.Count == 0) { File.Delete(tmp); continue; }
                    tell("Reading the file back and checking it..."); int seen = 0;
                    using (var zip = new ZipArchive(File.OpenRead(tmp), ZipArchiveMode.Read)) { Manifest(zip); foreach (var f in files) { using (var s = zip.GetEntry((string)f.Value).Open()) if (HashOf(s) != f.Key.Substring(0, 64)) throw new IOException("The file could not be written correctly. Use another drive."); if (++seen % 50 == 0) tell("Checking file " + seen + " of " + files.Count + "..."); } }
                    File.Move(tmp, path);
                }
                catch { try { if (File.Exists(tmp)) File.Delete(tmp); } catch (IOException) { } throw; }
                tell("Telling the Umbrel..."); var skipped = sync.Stored(years, name, uids, new List<string>(files.Keys)); rep.Files.Add(path); rep.Done += uids.Count - skipped.Count; foreach (var u in skipped) rep.Left.Add(who.Find(x => x.Uid == u).Label);
            }
            return rep;
        }
        // writes one patient; null when a file of this patient cannot be found anywhere, so that nothing incomplete is archived
        static Dictionary<string, object> One(Store st, SyncClient sync, ZipArchive zip, ArchivePatient who, Dictionary<string, object> files)
        {
            var pa = st.Row("patient", who.Uid); if (pa == null) return null; List<Dictionary<string, object>> studies, images; lock (st.Gate) { studies = st.Db.Run("SELECT * FROM Study WHERE PatientUid=? ORDER BY StudyDate,Uid", who.Uid); images = st.Db.Run("SELECT * FROM Image WHERE PatientUid=? ORDER BY ImageDate,Uid", who.Uid); }
            var dates = new Dictionary<string, string>(); foreach (var s in studies) dates[(string)s["Uid"]] = Text(s, "StudyDate"); var have = new Dictionary<string, string>(); var fetched = new List<string>();
            try
            {
                foreach (var i in images) foreach (var k in new[] { "File", "Wav" })
                {
                    var n = i[k] as string; if (n == null || files.ContainsKey(n) || have.ContainsKey(n)) continue; if (st.Has(n) && st.Check(n)) { have[n] = st.PathOf(n); continue; }
                    string t = st.TempFile(); fetched.Add(t); if (sync.Fetch(n, t)) have[n] = t; else if ((long)i["Deleted"] == 0) return null;
                }
                string dir = "Patients/" + Safe(Text(pa, "LastName") + ", " + Text(pa, "FirstName") + (Text(pa, "PatientNo") != "" ? " (" + Text(pa, "PatientNo") + ")" : ""), 80) + " " + who.Uid.Substring(0, 6) + "/"; int c = 0;
                foreach (var i in images) foreach (var k in new[] { "File", "Wav" })
                {
                    var n = i[k] as string; string from; if (n == null || files.ContainsKey(n) || !have.TryGetValue(n, out from)) continue; string d; if (!dates.TryGetValue(Text(i, "StudyUid"), out d)) d = "";
                    string e = dir + ((long)i["Deleted"] != 0 ? "Deleted images/" : Safe(d.Length >= 10 ? d.Substring(0, 10) : d, 20) + "/") + (++c).ToString("000") + " " + Safe(Text(i, "ImageDate").Replace(":", "."), 30) + Path.GetExtension(n);
                    using (var a = File.OpenRead(from)) using (var b = zip.CreateEntry(e, CompressionLevel.NoCompression).Open()) a.CopyTo(b); files[n] = e;
                }
            }
            finally { foreach (var t in fetched) if (File.Exists(t)) File.Delete(t); }
            var o = new Dictionary<string, object> { { "patient", Plain("patient", pa) } }; foreach (var g in new[] { new { K = "study", N = "studies", L = studies }, new { K = "image", N = "images", L = images } }) { var l = new List<object>(); foreach (var r in g.L) l.Add(Plain(g.K, r)); o[g.N] = l; } return o;
        }
        static void Put(ZipArchive z, string name, string text) { using (var w = new StreamWriter(z.CreateEntry(name, CompressionLevel.Optimal).Open(), new UTF8Encoding(false))) w.Write(text); }

        static Dictionary<string, object> Manifest(ZipArchive z)
        {
            var e = z.GetEntry("archive.json"); if (e == null) throw new IOException("This is not an archive file of DS Viewer Sync."); using (var r = new StreamReader(e.Open(), Encoding.UTF8)) { var m = J.Deserialize<Dictionary<string, object>>(r.ReadToEnd()); object f; if (m == null || !m.TryGetValue("format", out f) || f as string != "dsviewer-archive") throw new IOException("This is not an archive file of DS Viewer Sync."); if (Convert.ToInt32(m["version"]) != 1) throw new IOException("This archive was made by a newer version. Update this program first."); return m; }
        }
        static ZipArchive OpenZip(string path) { try { return new ZipArchive(File.OpenRead(path), ZipArchiveMode.Read); } catch (InvalidDataException) { throw new IOException("This file is damaged or is not an archive file."); } }
        static IEnumerable<Dictionary<string, object>> Rows(object l) { foreach (Dictionary<string, object> r in (System.Collections.ArrayList)l) yield return r; }
        static List<string> FilesOf(Dictionary<string, object> p, Dictionary<string, object> files) { var l = new List<string>(); foreach (var i in Rows(p["images"])) foreach (var k in new[] { "File", "Wav" }) { var n = Text(i, k); if (n != "" && files.ContainsKey(n) && !l.Contains(n)) l.Add(n); } return l; }

        public static List<ArchivePatient> Look(Store st, string path)
        {
            using (var z = OpenZip(path))
            {
                var m = Manifest(z); var l = new List<ArchivePatient>();
                foreach (var p in Rows(m["patients"])) { var f = (Dictionary<string, object>)p["patient"]; string last = Text(f, "PCreatedOn"); int n = 0; foreach (var i in Rows(p["images"])) { if (Text(i, "Deleted") != "1") n++; if (string.CompareOrdinal(Text(i, "ImageDate"), last) > 0) last = Text(i, "ImageDate"); } var cur = st.Row("patient", Text(f, "Uid")); l.Add(new ArchivePatient { Uid = Text(f, "Uid"), Label = (Text(f, "FirstName") + " " + Text(f, "LastName")).Trim() + (Text(f, "PatientNo") != "" ? " (" + Text(f, "PatientNo") + ")" : ""), Last = last.Length >= 10 ? last.Substring(0, 10) : last, Images = n, Hidden = cur == null || Text(cur, "Archived") != "" && Text(cur, "Archived") != "0" }); }
                return l;
            }
        }
        // Everything is taken out and compared first. What is already in the database is never overwritten by the older values from the file.
        public static int BringBack(Store st, string path, ICollection<string> uids, Action<string> tell)
        {
            int done = 0; using (var z = OpenZip(path))
            {
                var m = Manifest(z); var files = (Dictionary<string, object>)m["files"];
                foreach (var p in Rows(m["patients"]))
                {
                    var pf = (Dictionary<string, object>)p["patient"]; string uid = Text(pf, "Uid"); if (!uids.Contains(uid)) continue; tell("Bringing back patient " + (done + 1) + " of " + uids.Count + "..."); var ready = new Dictionary<string, string>();
                    try
                    {
                        foreach (var n in FilesOf(p, files))
                        {
                            st.PathOf(n); if (st.Has(n) && st.Check(n)) continue; var e = z.GetEntry((string)files[n]); if (e == null) throw new IOException("The archive file is damaged: a picture is missing. Try your second copy."); string t = st.TempFile(); ready[n] = t;
                            try { using (var a = e.Open()) using (var b = File.Create(t)) { a.CopyTo(b); b.Flush(true); } } catch (InvalidDataException) { throw new IOException("The archive file is damaged. Try your second copy."); } if (Store.HashOf(t) != n.Substring(0, 64)) throw new IOException("The archive file is damaged: a picture has changed. Try your second copy.");
                        }
                        Record(st, "patient", pf); st.Change("patient", uid, Store.D("Archived", 0, "ArchivedIn", null, "Deleted", 0), 0);
                        foreach (var r in Rows(p["studies"])) Record(st, "study", r); foreach (var r in Rows(p["images"])) Record(st, "image", r);
                        foreach (var f in ready) { string to = st.PathOf(f.Key); Directory.CreateDirectory(Path.GetDirectoryName(to)); if (!File.Exists(to)) File.Move(f.Value, to); st.MarkChecked(f.Key); } done++;
                    }
                    finally { foreach (var t in ready.Values) if (File.Exists(t)) File.Delete(t); }
                }
            }
            return done;
        }
        static void Record(Store st, string kind, Dictionary<string, object> r)
        {
            string uid = Text(r, "Uid"); if (!Regex.IsMatch(uid, "^[0-9a-f]{32}$")) throw new IOException("The archive file is damaged."); if (st.Row(kind, uid) != null) return; var f = new Dictionary<string, object>(); foreach (var k in Store.Kinds[kind].Fields) { object v; if (r.TryGetValue(k, out v)) f[k] = v; } st.Change(kind, uid, f, 0);
        }
    }
}
