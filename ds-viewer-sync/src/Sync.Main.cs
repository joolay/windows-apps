// dsv-local: runs the local database server for DS Viewer (console form, used for testing and by the installer later).
using System;
using System.IO;
using System.Threading;

namespace DsvCompanion
{
    static class LocalMain
    {
        static int Main(string[] a)
        {
            string data = null, import = null, hub = null, code = null; int port = 7781, startAt = 0; bool trace = false; int check = 0; string move = null, far = null, restore = null, back = null, store = null; int years = 0; bool blank = false, doubles = false;
            for (int i = 0; i < a.Length; i++)
            {
                if (a[i] == "--trace") trace = true;
                else if (i + 1 < a.Length && a[i] == "--data") data = a[++i];
                else if (i + 1 < a.Length && a[i] == "--import") import = a[++i];
                else if (i + 1 < a.Length && a[i] == "--start-at") startAt = int.Parse(a[++i]);
                else if (i + 1 < a.Length && a[i] == "--hub") hub = a[++i];
                else if (i + 1 < a.Length && a[i] == "--code") code = a[++i];
                else if (i + 1 < a.Length && a[i] == "--check") check = int.Parse(a[++i]);   // tests: reread all files every so many milliseconds
                else if (i + 1 < a.Length && a[i] == "--backup-to") far = a[++i];
                else if (i + 1 < a.Length && a[i] == "--restore") restore = a[++i];
                else if (i + 1 < a.Length && a[i] == "--bring-back") back = a[++i];
                else if (i + 2 < a.Length && a[i] == "--archive") { years = int.Parse(a[++i]); store = a[++i]; }
                else if (i + 1 < a.Length && a[i] == "--part-size") ArchiveFile.PartSize = long.Parse(a[++i]);   // tests only
                else if (i + 1 < a.Length && a[i] == "--move") move = a[++i];
                else if (a[i] == "--clear-blank") blank = true; else if (a[i] == "--merge-doubles") doubles = true;
                else if (i + 1 < a.Length && a[i] == "--port") port = int.Parse(a[++i]);
                else { Console.WriteLine("Usage: dsv-local --data <folder> [--import <DS Viewer folder>] [--port 7781] [--hub <address> --code <pairing code>] [--trace]"); return 2; }
            }
            if (data == null) { Console.WriteLine("--data is required"); return 2; }
            object gate = new object(); Action<string> log = t => { lock (gate) { Console.WriteLine(DateTime.Now.ToString("HH:mm:ss.fff ") + t); Console.Out.Flush(); } };
            Directory.CreateDirectory(data); string home = data; if (DataPlace.Lost(home)) { log("LOST " + DataPlace.Resolve(home)); return 3; } data = DataPlace.Resolve(home); if (restore != null) log("Restored " + Outside.Restore(data, restore)); var st = new Store(data, log);
            if (startAt > 0) st.StartNumbersAt(startAt); if (import != null) { var r = st.ImportChecked(import, null); log("Imported " + r.NewImages + " image(s) of " + r.Images + ", " + r.Patients + " patients, missing " + r.Missing.Count + ", suspect " + r.Suspect.Count + ", wrong " + r.Wrong.Count + ", complete " + r.Complete); }
            if (move != null) { string p = Mover.Problem(st, move); if (p != null) { log("REFUSED " + p); return 4; } log("copied " + Mover.CopyFiles(st, move, null)); Mover.Finish(st, move, home); log("MOVED"); return 0; }
            var care = new Care(st, log); if (check > 0) { care.EveryDays = 0; care.PauseMs = check; } if (far != null) { string p = Outside.Check(data, far); if (p != null) { log("REFUSED " + p); return 4; } care.Far.Choose(Outside.Inside(far), true); Directory.CreateDirectory(Outside.Inside(far)); } care.Start();
            var srv = new DsServer(st, port, log, trace); srv.Start(); log("Ready on port " + port); if (hub != null) { var c = new SyncClient(st, HubLink.Parse(hub, code), log); c.Status = care.Status; c.MayRelease = care.Far.Holds; care.FoundDamage += c.Now; srv.FoundDamage += c.Now; c.Changed += u => log("Changed elsewhere: " + u.Count + " record(s)"); c.Start(); if (doubles) { while (!c.Caught || st.Pending > 0) Thread.Sleep(200); foreach (var d in c.Doubles()) log("DOUBLE " + d.Two[0].Label + " / " + d.Two[1].Label + " " + d.Score + " " + d.Two[1].Images + (st.Has(d.Two[1].Pictures.Count > 0 ? d.Two[1].Pictures[0] : new string((char)48, 64) + ".jpg") ? " here" : "")); var m = c.Doubles(); if (m.Count > 0) { long n = c.Merge(m[0].Two[1].Uid, m[0].Two[0].Uid); c.Unmerge(n); c.Merge(m[0].Two[1].Uid, m[0].Two[0].Uid); log("MERGED"); } } if (store != null) { while (!c.Caught || st.Pending > 0) Thread.Sleep(200); try { var r = ArchiveFile.Create(st, c, years, c.Quiet(years), store, t => { }); foreach (var f in r.Files) log("ARCHIVE " + f); log("ARCHIVED " + r.Done + " left " + r.Left.Count); c.Now(); } catch (Exception e) { log("REFUSED " + e.Message); } } }
            if (back != null) try { var u = new System.Collections.Generic.List<string>(); foreach (var p in ArchiveFile.Look(st, back)) u.Add(p.Uid); log("BACK " + ArchiveFile.BringBack(st, back, u, t => { })); } catch (Exception e) { log("REFUSED " + e.Message); }
            if (blank) { var u = new System.Collections.Generic.List<string>(); foreach (var p in st.Blanks()) { log("BLANK " + p.Label + (p.Keep ? " keep" : "")); if (!p.Keep) u.Add(p.Uid); } log("CLEARED " + st.ClearBlanks(u)); }
            Thread.Sleep(Timeout.Infinite); return 0;
        }
    }
}
