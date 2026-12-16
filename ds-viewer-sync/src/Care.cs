// Looks after the data on this PC: rereads every file on a schedule, makes daily database backups, watches free space, and moves everything to another drive.
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace DsvCompanion
{
    public class Care
    {
        public const long Low = 10L << 30;   // warn below 10 GB
        readonly Store st; readonly Action<string> log; volatile bool stop; Thread thread;
        public long Used, Free, Total; public volatile string BackupProblem = ""; public int EveryDays = 30, PauseMs = 60000;
        public readonly Outside Far;
        public event Action FoundDamage = delegate { };
        public Care(Store store, Action<string> logger) { st = store; log = logger; Far = new Outside(store, logger); }
        volatile bool soon; public void Soon() { soon = true; }   // do not wait for the next round
        public void Start() { thread = new Thread(Work) { IsBackground = true, Name = "care", Priority = ThreadPriority.BelowNormal }; thread.Start(); }
        public void Stop() { stop = true; if (thread != null) thread.Join(10000); }
        void Work()
        {
            DateTime space = DateTime.MinValue;
            while (!stop)
            {
                try
                {
                    if ((DateTime.UtcNow - space).TotalMinutes > 10) { Measure(); space = DateTime.UtcNow; }
                    string p = ""; try { if (st.Backup()) log("Daily database backup made"); } catch (Exception e) { p = e.Message; } if (p != "" && p != BackupProblem) log("Database backup failed: " + p); BackupProblem = p;
                    Far.Fill(); Far.Run(() => stop); CheckSome(300L << 20); if (st.DamagedCount > 0) Far.Fill();
                }
                catch (Exception e) { log("Checking files: " + e.Message); }
                for (int i = 0; i < PauseMs && !stop && !soon; i += 250) Thread.Sleep(250); soon = false;
            }
        }
        // rereads the files that were checked longest ago, up to so many bytes; returns how many were damaged
        public int CheckSome(long bytes)
        {
            int bad = 0; foreach (var n in st.DueForCheck(EveryDays, 500))
            {
                if (stop || bytes <= 0) break; if (st.Has(n)) { bytes -= new FileInfo(st.PathOf(n)).Length; if (!st.Check(n)) bad++; } else st.MarkChecked(n); Thread.Sleep(5);
            }
            if (bad > 0) FoundDamage(); return bad;
        }
        public void Measure() { long t; Free = FreeOn(st.Root, out t); Total = t; Used = SizeOf(st.Root); }
        public static long FreeOn(string folder, out long total) { var d = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(folder))); total = d.TotalSize; return d.AvailableFreeSpace; }
        public static long SizeOf(string folder) { long n = 0; if (Directory.Exists(folder)) foreach (var f in new DirectoryInfo(folder).EnumerateFiles("*", SearchOption.AllDirectories)) try { n += f.Length; } catch (IOException) { } return n; }
        public static string Size(long b) { return b >= 1L << 30 ? (b / 1073741824.0).ToString("0.0") + " GB" : Math.Max(b > 0 ? 1 : 0, b >> 20) + " MB"; }
        public Dictionary<string, object> Status() { if (Total == 0) Measure(); return Store.D("used", Used, "free", Free, "total", Total, "damaged", st.DamagedCount, "backup", st.LastBackup); }
    }

    // Where the data lives. The normal folder always stays the starting point; after a move it holds a note that points to the new one.
    public static class DataPlace
    {
        static string Note(string home) { return Path.Combine(home, "location.txt"); }
        public static string Resolve(string home) { return File.Exists(Note(home)) ? File.ReadAllText(Note(home)).Trim() : home; }
        // a moved database that cannot be found must never be replaced by a new empty one
        public static bool Lost(string home) { return File.Exists(Note(home)) && !File.Exists(Path.Combine(Resolve(home), "companion.db")); }
        public static void Point(string home, string root)
        {
            string n = Note(home), t = n + ".new"; if (Same(home, root)) { File.Delete(n); return; }
            using (var f = File.Create(t)) { var b = System.Text.Encoding.UTF8.GetBytes(root); f.Write(b, 0, b.Length); f.Flush(true); } if (File.Exists(n)) File.Replace(t, n, null); else File.Move(t, n);
        }
        public static bool Same(string a, string b) { return string.Equals(Path.GetFullPath(a).TrimEnd('\\'), Path.GetFullPath(b).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase); }
    }

    public static class Mover
    {
        // null = fine, otherwise the reason why not
        public static string Problem(Store st, string dest)
        {
            if (dest == null || !Path.IsPathRooted(dest) || dest.StartsWith("\\\\")) return "Choose a folder on a drive inside this PC. Network folders are not safe for a database.";
            if (!Directory.Exists(Path.GetPathRoot(dest))) return "That drive was not found.";
            var d = new DriveInfo(Path.GetPathRoot(dest)); if (d.DriveType == DriveType.Network) return "Network drives are not safe for a database. Choose a drive inside this PC."; if (d.DriveType == DriveType.CDRom) return "That drive cannot be used.";
            string a = Path.GetFullPath(dest).TrimEnd('\\') + "\\", b = Path.GetFullPath(st.Root).TrimEnd('\\') + "\\"; if (a.StartsWith(b, StringComparison.OrdinalIgnoreCase) || b.StartsWith(a, StringComparison.OrdinalIgnoreCase)) return "Choose a folder outside the current one.";
            if (File.Exists(Path.Combine(dest, "companion.db"))) return "That folder already holds a database. Choose another folder, or delete the old copy first.";
            long need = Care.SizeOf(st.Root), t; need += need / 20 + (1L << 30); long free = Care.FreeOn(dest, out t); if (free < need) return "Not enough space there: " + Care.Size(need) + " is needed, " + Care.Size(free) + " is free."; return null;
        }
        // Files never change once written, so they can be copied while everybody keeps working. Safe to repeat.
        public static int CopyFiles(Store st, string dest, Action<int, int> progress)
        {
            var all = new List<string>(st.AllFiles()); int copied = 0, i = 0;
            foreach (var n in all)
            {
                if (progress != null) progress(++i, all.Count); if (!st.Has(n)) continue; string to = Path.Combine(dest, "files", n.Substring(0, 2), n); if (File.Exists(to) && Store.HashOf(to) == n.Substring(0, 64)) continue;
                if (!st.Check(n)) continue;   // damaged here: set aside, and fetched again from the server at the new place
                Directory.CreateDirectory(Path.GetDirectoryName(to)); for (int tries = 0; ; tries++) { string tmp = to + ".part"; Store.CopyFlushed(st.PathOf(n), tmp); if (Store.HashOf(tmp) == n.Substring(0, 64)) { if (File.Exists(to)) File.Delete(to); File.Move(tmp, to); break; } File.Delete(tmp); if (tries == 2) throw new IOException("The new drive does not store files correctly. Nothing was switched."); }
                copied++;
            }
            string bad = Path.Combine(st.Root, "damaged"); if (Directory.Exists(bad)) foreach (var f in Directory.GetFiles(bad, "*", SearchOption.AllDirectories)) { string to = Path.Combine(dest, "damaged", f.Substring(bad.Length + 1)); Directory.CreateDirectory(Path.GetDirectoryName(to)); if (!File.Exists(to)) try { File.Copy(f, to); } catch (IOException) { } }
            return copied;
        }
        // Call with DS Viewer and syncing stopped. Copies what is new since, then the database, checks it, and only then points to the new place.
        public static void Finish(Store st, string dest, string home)
        {
            Directory.CreateDirectory(dest);   // a database without images has not made the folder yet
            CopyFiles(st, dest, null); string db = Path.Combine(dest, "companion.db"), tmp = db + ".part"; if (File.Exists(tmp)) File.Delete(tmp);
            lock (st.Gate)
            {
                st.Meta("old", st.Root); try { st.CopyDatabase(tmp); } catch { st.Meta("old", ""); throw; }
                string left = null; foreach (var n in st.AllFiles()) if (st.Has(n) && !File.Exists(Path.Combine(dest, "files", n.Substring(0, 2), n))) left = n; if (left != null) { st.Meta("old", ""); throw new IOException("A file is missing at the new place. Nothing was switched."); }
                string note = Path.Combine(st.Root, "backup-location.txt"); if (File.Exists(note)) File.Copy(note, Path.Combine(dest, "backup-location.txt"), true); File.Move(tmp, db); DataPlace.Point(home, dest);
            }
        }
        // removes the copy that stayed behind after a move; what the program needs there (the note, the log) is kept
        public static void DeleteOld(Store st)
        {
            string old = st.Meta("old"); if (string.IsNullOrEmpty(old) || DataPlace.Same(old, st.Root) || !File.Exists(Path.Combine(old, "companion.db"))) throw new InvalidOperationException("There is no old copy.");
            foreach (var n in st.AllFiles()) if (File.Exists(Path.Combine(old, "files", n.Substring(0, 2), n)) && !st.Check(n)) throw new IOException("A file here is missing or damaged, so the old copy was kept. Try again once everything is in step.");
            foreach (var f in new[] { "companion.db", "companion.db-wal", "companion.db-shm" }) File.Delete(Path.Combine(old, f)); foreach (var d in new[] { "files", "backups", "incoming", "damaged" }) if (Directory.Exists(Path.Combine(old, d))) Directory.Delete(Path.Combine(old, d), true); st.Meta("old", "");
        }
        public static bool HasOld(Store st) { string o = st.Meta("old"); return !string.IsNullOrEmpty(o) && !DataPlace.Same(o, st.Root) && File.Exists(Path.Combine(o, "companion.db")); }
    }
}
