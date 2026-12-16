using System;
using System.IO;

[assembly: System.Reflection.AssemblyTitle("dsv-send")]
[assembly: System.Reflection.AssemblyVersion("1.0.1.0")]

namespace DsvCompanion
{
    static class Cli
    {
        static int Main(string[] a)
        {
            var c = Settings.Load(); string cmd = a.Length > 0 ? a[0] : "", outDir = null; bool resend = false;
            try
            {
                for (int i = 1; i < a.Length; i++)
                {
                    if (a[i] == "--resend") { resend = true; continue; }
                    if (i + 1 >= a.Length) throw new ArgumentException("Missing value for " + a[i]);
                    string v = a[++i];
                    switch (a[i - 1])
                    {
                        case "--folder": c.Root = v; break;
                        case "--host": c.Host = v; break;
                        case "--port": c.Port = int.Parse(v); break;
                        case "--server-aet": c.Called = v; break;
                        case "--my-aet": c.Calling = v; break;
                        case "--out": outDir = v; break;
                        default: throw new ArgumentException("Unknown option " + a[i - 1]);
                    }
                }
                if (cmd == "list" || cmd == "export")
                {
                    var cat = Catalog.Load(c.Root); foreach (var w in cat.Warnings) Console.WriteLine("Note: " + w);
                    if (cmd == "export") { if (outDir == null) throw new ArgumentException("export needs --out <folder>"); Directory.CreateDirectory(outDir); }
                    int bad = 0;
                    foreach (var m in cat.Images)
                    {
                        if (cmd == "list") { Console.WriteLine(m.Label + "  patient " + m.PatientId + "  " + (m.File ?? "(missing)")); continue; }
                        if (m.File == null) continue;
                        try { Dataset.Build(m, File.ReadAllBytes(m.File), false).Save(Path.Combine(outDir, m.PatientKey + "-" + m.StudyKey + "-" + m.ImageKey + ".dcm")); Console.WriteLine(m.Label + ": exported"); }
                        catch (Exception e) { bad++; Console.WriteLine(m.Label + ": FAILED - " + e.Message); }
                    }
                    return bad == 0 ? 0 : 1;
                }
                if (cmd == "test" || cmd == "send")
                {
                    var p = c.Problem(); if (p != null) throw new ArgumentException(p);
                    var up = new Uploader(c, Console.WriteLine);
                    if (cmd == "test") { up.Test(); Console.WriteLine("Connection works: " + c.Destination); return 0; }
                    var cat = Catalog.Load(c.Root); foreach (var w in cat.Warnings) Console.WriteLine("Note: " + w);
                    var r = up.Send(cat.Images, resend, 0, null);
                    Console.WriteLine("Done. Sent " + r.Sent + ", already there " + r.Already + ", skipped " + r.Skipped + ", failed " + r.Failed + ".");
                    return r.Failed == 0 ? 0 : 1;
                }
                Console.WriteLine("dsv-send " + System.Reflection.Assembly.GetExecutingAssembly().GetName().Version.ToString(3)); if (cmd == "version" || cmd == "--version") return 0;
                Console.WriteLine("Usage: dsv-send list|export|test|send [--folder <DS Viewer>] [--host <ip>] [--port <n>] [--server-aet <name>] [--my-aet <name>] [--out <folder>] [--resend]");
                return 2;
            }
            catch (Exception e) { Console.WriteLine("Problem: " + e.Message); return 1; }
        }
    }
}
