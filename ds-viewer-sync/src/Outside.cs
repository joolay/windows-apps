// A second backup in a place the owner chooses, such as another drive: the daily database copies and, if wanted, every image.
// It is also used the other way round: a missing or damaged image is taken from here, and a whole PC can be restored from it.
using System;
using System.Collections.Generic;
using System.IO;

namespace DsvCompanion
{
    public class Outside
    {
        readonly Store st; readonly Action<string> log; public volatile string Problem = ""; public DateTime Done = DateTime.MinValue; public volatile int Left;
        public Outside(Store store, Action<string> logger) { st = store; log = logger; }
        static string Note(string root) { return Path.Combine(root, "backup-location.txt"); }
        // the chosen folder, or null; kept in a small file so that it is still known when the database is damaged
        public static string Folder(string root) { try { var l = File.ReadAllLines(Note(root)); return l.Length > 0 && l[0].Trim() != "" ? l[0].Trim() : null; } catch (IOException) { return null; } }
        public static bool WithImages(string root) { try { var l = File.ReadAllLines(Note(root)); return l.Length > 1 && l[1].Trim() == "images"; } catch (IOException) { return false; } }
        // every PC gets its own folder inside the chosen one
        public static string Inside(string chosen) { return Path.Combine(chosen, "DS Viewer Sync Backup", Environment.MachineName); }
        public static string Check(string root, string folder)
        {
            if (string.IsNullOrEmpty(folder) || !Path.IsPathRooted(folder)) return "Choose a folder."; string a = Path.GetFullPath(folder).TrimEnd('\\') + "\\", b = Path.GetFullPath(root).TrimEnd('\\') + "\\"; if (a.StartsWith(b, StringComparison.OrdinalIgnoreCase)) return "Choose a folder outside the database folder.";
            try { Directory.CreateDirectory(folder); string t = Path.Combine(folder, "write-test.tmp"); File.WriteAllText(t, "x"); File.Delete(t); return null; } catch (Exception e) { return "Nothing can be saved there: " + e.Message; }
        }
        public void Choose(string folder, bool images) { if (folder == null) { File.Delete(Note(st.Root)); Problem = ""; Left = 0; Done = DateTime.MinValue; return; } File.WriteAllLines(Note(st.Root), new[] { folder, images ? "images" : "records" }); Done = DateTime.MinValue; }
        static void Put(string from, string to, string hash)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(to)); string t = to + ".part"; Store.CopyFlushed(from, t); if (Store.HashOf(t) != hash) { File.Delete(t); throw new IOException("a file could not be written correctly"); } if (File.Exists(to)) File.Delete(to); File.Move(t, to);
        }
        // Copies what is not there yet. Nothing is ever removed except database copies beyond the newest thirty.
        public void Run(Func<bool> stop)
        {
            string f = Folder(st.Root); if (f == null) return;
            try
            {
                if (!Directory.Exists(f)) throw new IOException("The backup drive or folder is not connected (" + f + ")"); string d = Path.Combine(f, "database"); var l = Store.Backups(st.Root);
                if (l.Count > 0) { string to = Path.Combine(d, Path.GetFileName(l[0])), h = Store.HashOf(l[0]); if (!File.Exists(to) || Store.HashOf(to) != h) { Put(l[0], to, h); var old = Store.BackupsIn(d); for (int i = 30; i < old.Count; i++) File.Delete(old[i]); } }
                if (WithImages(st.Root))
                {
                    var todo = new List<string>(); foreach (var n in st.AllFiles()) if (st.Has(n) && !File.Exists(PathIn(f, n))) todo.Add(n); Left = todo.Count;
                    foreach (var n in todo) { if (stop()) return; if (st.Check(n)) Put(st.PathOf(n), PathIn(f, n), n.Substring(0, 64)); Left--; }
                }
                else Left = 0;
                if (Problem != "") log("Backups to " + f + " work again"); Problem = ""; Done = DateTime.Now;
            }
            catch (Exception e) { if (!(e is IOException || e is UnauthorizedAccessException)) throw; if (e.Message != Problem) log("Backup to the chosen place failed: " + e.Message); Problem = e.Message; }
        }
        // if a second backup with images was chosen, has this file safely arrived there?
        public bool Holds(string name) { string f = Folder(st.Root); if (f == null || !WithImages(st.Root)) return true; string p = PathIn(f, name); try { return File.Exists(p) && Store.HashOf(p) == name.Substring(0, 64); } catch (IOException) { return false; } }
        static string PathIn(string folder, string name) { return Path.Combine(folder, "files", name.Substring(0, 2), name); }
        // missing images that the backup holds; a damaged copy in the backup is never used
        public int Fill()
        {
            string f = Folder(st.Root); int n = 0; if (f == null || !Directory.Exists(Path.Combine(f, "files"))) return 0;
            foreach (var x in st.MissingFiles()) { string p = PathIn(f, x); if (!File.Exists(p)) continue; string t = st.TempFile(); try { Store.CopyFlushed(p, t); if (Store.HashOf(t) == x.Substring(0, 64) && !st.Has(x)) { Directory.CreateDirectory(Path.GetDirectoryName(st.PathOf(x))); File.Move(t, st.PathOf(x)); st.MarkChecked(x); n++; } } catch (IOException e) { log("Reading the backup: " + e.Message); } finally { if (File.Exists(t)) File.Delete(t); } }
            if (n > 0) log(n + " image(s) were taken from the backup"); return n;
        }
        // Prepares an empty database folder to start from a backup. The images follow by themselves (see Fill).
        public static string Restore(string root, string chosen)
        {
            string f = null; foreach (var c in Places(chosen)) if (f == null && Store.BackupsIn(Path.Combine(c, "database")).Count > 0) f = c; if (f == null) throw new IOException("No backup was found in that folder.");
            string db = Path.Combine(root, "companion.db"), good = null; foreach (var b in Store.BackupsIn(Path.Combine(f, "database"))) if (good == null && Store.SoundFile(b)) good = b; if (good == null) throw new IOException("The backups in that folder are damaged.");
            if (File.Exists(db)) { string aside = Path.Combine(root, "damaged", "database-before-restore-" + DateTime.Now.ToString("yyyyMMdd-HHmmss")); Directory.CreateDirectory(aside); foreach (var x in new[] { "", "-wal", "-shm" }) if (File.Exists(db + x)) File.Move(db + x, Path.Combine(aside, "companion.db" + x)); }
            Directory.CreateDirectory(root); Store.CopyFlushed(good, db + ".part"); if (Store.HashOf(db + ".part") != Store.HashOf(good)) throw new IOException("The backup could not be copied correctly."); File.Move(db + ".part", db);
            // pictures added after that backup get new numbers, so DS Viewer's cache cannot show an old picture under a reused number
            using (var q = new Sql(db)) { q.Run("UPDATE sqlite_sequence SET seq=seq+1000000 WHERE name='Image'"); q.Run("DELETE FROM Meta WHERE Key='old'"); }
            File.WriteAllLines(Note(root), new[] { f, Directory.Exists(Path.Combine(f, "files")) ? "images" : "records" }); return Path.GetFileName(good);
        }
        static List<string> Places(string c) { var l = new List<string> { c, Inside(c) }; foreach (var d in new[] { c, Path.Combine(c, "DS Viewer Sync Backup") }) if (Directory.Exists(d)) l.AddRange(Directory.GetDirectories(d)); return l; }
    }
}
