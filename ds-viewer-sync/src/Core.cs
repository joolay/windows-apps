// DS Viewer companion: reads the DS Viewer database (read-only) and sends images to a DICOM server.
// Targets C# 5 / .NET Framework 4.x so it builds with the compiler included in Windows.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Net.Sockets;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace DsvCompanion
{
    // ---------------------------------------------------------------- SQLite (Windows' built-in winsqlite3.dll)
    public sealed class Db : IDisposable
    {
        const string L = "winsqlite3.dll";
        const CallingConvention C = CallingConvention.StdCall;
        [DllImport(L, CallingConvention = C)] static extern int sqlite3_open_v2(byte[] f, out IntPtr db, int flags, IntPtr vfs);
        [DllImport(L, CallingConvention = C)] static extern int sqlite3_close(IntPtr db);
        [DllImport(L, CallingConvention = C)] static extern int sqlite3_busy_timeout(IntPtr db, int ms);
        [DllImport(L, CallingConvention = C, CharSet = CharSet.Unicode)] static extern int sqlite3_prepare16_v2(IntPtr db, string sql, int n, out IntPtr st, IntPtr tail);
        [DllImport(L, CallingConvention = C)] static extern int sqlite3_step(IntPtr st);
        [DllImport(L, CallingConvention = C)] static extern int sqlite3_finalize(IntPtr st);
        [DllImport(L, CallingConvention = C)] static extern int sqlite3_column_count(IntPtr st);
        [DllImport(L, CallingConvention = C)] static extern IntPtr sqlite3_column_text16(IntPtr st, int i);
        [DllImport(L, CallingConvention = C)] static extern IntPtr sqlite3_errmsg16(IntPtr db);
        IntPtr db;

        public Db(string path)
        {
            if (!File.Exists(path)) throw new FileNotFoundException("Database not found: " + path);
            int rc = sqlite3_open_v2(Encoding.UTF8.GetBytes(path + "\0"), out db, 1 /* READONLY */, IntPtr.Zero);
            if (rc != 0) { Dispose(); throw new IOException("Cannot open database (SQLite error " + rc + ")"); }
            sqlite3_busy_timeout(db, 5000);
        }
        public List<string[]> Query(string sql)
        {
            IntPtr st;
            if (sqlite3_prepare16_v2(db, sql, -1, out st, IntPtr.Zero) != 0)
                throw new IOException("Database query failed: " + Marshal.PtrToStringUni(sqlite3_errmsg16(db)));
            var rows = new List<string[]>();
            try
            {
                int rc;
                while ((rc = sqlite3_step(st)) == 100)
                {
                    var r = new string[sqlite3_column_count(st)];
                    for (int i = 0; i < r.Length; i++) r[i] = Marshal.PtrToStringUni(sqlite3_column_text16(st, i)) ?? "";
                    rows.Add(r);
                }
                if (rc != 101) throw new IOException("Database read failed: " + Marshal.PtrToStringUni(sqlite3_errmsg16(db)));
            }
            finally { sqlite3_finalize(st); }
            return rows;
        }
        public void Dispose() { if (db != IntPtr.Zero) { sqlite3_close(db); db = IntPtr.Zero; } }
    }

    // ---------------------------------------------------------------- Catalog of patients and images
    public class ImageRec
    {
        public string PatientKey, PatientId, First, Last, PatientCreated;
        public string StudyKey, StudyDate, StudyDesc;
        public string ImageKey, ImageDate, Comments;
        public int Mode, Position;
        public string File;      // null when missing
        public string Label { get { return "Image " + PatientKey + "-" + StudyKey + "-" + ImageKey; } }
    }

    public class Catalog
    {
        public List<ImageRec> Images = new List<ImageRec>();
        public List<string> Warnings = new List<string>();

        public static Catalog Load(string root)
        {
            var c = new Catalog();
            using (var db = new Db(Path.Combine(root, "Data\\HData.db")))
            {
                // Two active patients sharing a number would be merged into one person on the server.
                var dup = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var r in db.Query("SELECT TRIM(PatientNo) FROM Patient WHERE COALESCE(PDeleted,0)=0 AND TRIM(COALESCE(PatientNo,''))<>'' GROUP BY UPPER(TRIM(PatientNo)) HAVING COUNT(*)>1"))
                {
                    dup.Add(r[0]);
                    c.Warnings.Add("Patient number '" + r[0] + "' is used by more than one patient; '-DSV<id>' is added to keep them separate.");
                }
                var rows = db.Query("SELECT p.PatientID, p.PatientNo, p.FirstName, p.LastName, p.PCreatedOn, s.StudyID, s.StudyDate, s.SDescription," +
                    " i.ImageID, i.ImageDate, i.IComments, i.AcquireMode, i.IArrayPos" +
                    " FROM Image i JOIN Study s ON s.StudyID=i.StudyID JOIN Patient p ON p.PatientID=s.PatientID" +
                    " WHERE COALESCE(i.IDeleted,0)=0 AND COALESCE(s.SDeleted,0)=0 AND COALESCE(p.PDeleted,0)=0" +
                    " ORDER BY p.PatientID, s.StudyID, i.ImageID");
                foreach (var r in rows)
                {
                    var m = new ImageRec();
                    m.PatientKey = r[0]; m.First = r[2].Trim(); m.Last = r[3].Trim(); m.PatientCreated = r[4];
                    string no = r[1].Trim();
                    m.PatientId = no == "" ? "DSV" + r[0] : dup.Contains(no) ? no + "-DSV" + r[0] : no;
                    m.StudyKey = r[5]; m.StudyDate = r[6]; m.StudyDesc = r[7];
                    m.ImageKey = r[8]; m.ImageDate = r[9]; m.Comments = r[10];
                    int.TryParse(r[11], out m.Mode); int.TryParse(r[12], out m.Position);
                    string stem = Path.Combine(root, "Images", r[0], r[5], r[0] + "-" + r[5] + "-" + r[8]);
                    foreach (var ext in new[] { ".dcm", ".jpg", ".bmp" })
                        if (File.Exists(stem + ext)) { m.File = stem + ext; break; }
                    if (m.File == null)
                        c.Warnings.Add(m.Label + (File.Exists(stem + ".mp4") ? ": video, not supported, skipped." : ": file is missing on disk, skipped."));
                    c.Images.Add(m);
                }
                var orphans = db.Query("SELECT COUNT(*) FROM Image i WHERE COALESCE(i.IDeleted,0)=0 AND NOT EXISTS (SELECT 1 FROM Study s JOIN Patient p ON p.PatientID=s.PatientID WHERE s.StudyID=i.StudyID)");
                if (orphans[0][0] != "0") c.Warnings.Add(orphans[0][0] + " image(s) have no patient record and were skipped.");
            }
            return c;
        }
    }

    // ---------------------------------------------------------------- DICOM data
    public static class Uid
    {
        public const string SecondaryCapture = "1.2.840.10008.5.1.4.1.1.7", Verification = "1.2.840.10008.1.1";
        public const string ImplicitLE = "1.2.840.10008.1.2", ExplicitLE = "1.2.840.10008.1.2.1", JpegBaseline = "1.2.840.10008.1.2.4.50";
        public const string Implementation = "2.25.208815432671890423764502983712045578123";
        // Same input always gives the same UID, so sending twice cannot create duplicates.
        public static string From(params string[] parts)
        {
            byte[] h;
            using (var s = SHA256.Create()) h = s.ComputeHash(Encoding.UTF8.GetBytes(string.Join("\u001f", parts)));
            var le = new byte[17];
            for (int i = 0; i < 16; i++) le[i] = h[15 - i];
            le[8] = (byte)((le[8] & 0x3F) | 0x80);
            return "2.25." + new BigInteger(le).ToString(CultureInfo.InvariantCulture);
        }
    }

    public class El { public ushort G, E; public string VR; public byte[] V; public bool Encapsulated; }

    public class Dataset
    {
        public SortedDictionary<uint, El> Els = new SortedDictionary<uint, El>();
        public string TransferSyntax = Uid.ExplicitLE, SopInstance;

        public void Put(ushort g, ushort e, string vr, byte[] v)
        {
            if (v.Length % 2 == 1)
            {
                var p = new byte[v.Length + 1]; Buffer.BlockCopy(v, 0, p, 0, v.Length);
                p[v.Length] = (byte)(vr == "UI" || vr == "OB" ? 0 : 32); v = p;
            }
            Els[((uint)g << 16) | e] = new El { G = g, E = e, VR = vr, V = v };
        }
        public void Str(ushort g, ushort e, string vr, string s) { Put(g, e, vr, Encoding.UTF8.GetBytes(s ?? "")); }
        public void US(ushort g, ushort e, int n) { Put(g, e, "US", BitConverter.GetBytes((ushort)n)); }
        static bool Long(string vr) { return vr == "OB" || vr == "OW" || vr == "OF" || vr == "SQ" || vr == "UN" || vr == "UT"; }

        public byte[] Encode(bool implicitVr)
        {
            var ms = new MemoryStream(); var w = new BinaryWriter(ms);
            foreach (var x in Els.Values)
            {
                w.Write(x.G); w.Write(x.E);
                uint len = x.Encapsulated ? 0xFFFFFFFF : (uint)x.V.Length;
                if (implicitVr) w.Write(len);
                else
                {
                    w.Write(Encoding.ASCII.GetBytes(x.VR));
                    if (Long(x.VR)) { w.Write((ushort)0); w.Write(len); }
                    else { if (x.V.Length > 65534) throw new InvalidDataException("Element too long"); w.Write((ushort)len); }
                }
                w.Write(x.V);
            }
            return ms.ToArray();
        }
        public void Save(string path)
        {
            var m = new Dataset();
            m.Put(2, 1, "OB", new byte[] { 0, 1 });
            m.Str(2, 2, "UI", Uid.SecondaryCapture); m.Str(2, 3, "UI", SopInstance);
            m.Str(2, 0x10, "UI", TransferSyntax); m.Str(2, 0x12, "UI", Uid.Implementation); m.Str(2, 0x13, "SH", "DSVCOMPANION1");
            var body = m.Encode(false);
            using (var f = File.Create(path))
            {
                f.Write(new byte[128], 0, 128); f.Write(Encoding.ASCII.GetBytes("DICM"), 0, 4);
                var g = new Dataset(); g.Put(2, 0, "UL", BitConverter.GetBytes((uint)body.Length));
                var gl = g.Encode(false); f.Write(gl, 0, gl.Length); f.Write(body, 0, body.Length);
                var d = Encode(TransferSyntax == Uid.ImplicitLE); f.Write(d, 0, d.Length);
            }
        }

        static string Clean(string s, int max)
        {
            var b = new StringBuilder();
            foreach (char ch in s ?? "") b.Append(char.IsControl(ch) || ch == '\\' || ch == '^' || ch == '=' ? ' ' : ch);
            var r = b.ToString().Trim(); return r.Length > max ? r.Substring(0, max).Trim() : r;
        }
        void Dates(string src, ushort dateEl, ushort timeEl)
        {
            DateTime t; bool ok = DateTime.TryParse(src, CultureInfo.InvariantCulture, DateTimeStyles.None, out t);
            Str(8, dateEl, "DA", ok ? t.ToString("yyyyMMdd", CultureInfo.InvariantCulture) : "");
            Str(8, timeEl, "TM", ok ? t.ToString("HHmmss", CultureInfo.InvariantCulture) : "");
        }
        static string HashOf(byte[] b) { using (var s = SHA256.Create()) return BitConverter.ToString(s.ComputeHash(b)); }
        public static string SopUid(ImageRec m, byte[] file)
        {
            // Includes the file contents: an image edited after sending counts as a new image.
            return Uid.From("image", m.PatientKey, m.PatientCreated, m.StudyKey, m.StudyDate, m.ImageKey, m.ImageDate, HashOf(file));
        }

        public static Dataset Build(ImageRec m, byte[] file, bool decode)
        {
            var d = new Dataset();
            string modality = m.Mode == 1 ? "IO" : m.Mode == 2 ? "XC" : "OT";
            if (file.Length > 132 && Encoding.ASCII.GetString(file, 128, 4) == "DICM") modality = d.PixelsFromDicom(file) ?? modality;
            else if (file.Length > 2 && file[0] == 0xFF && file[1] == 0xD8) { if (decode || !d.PixelsFromJpeg(file)) d.PixelsFromBitmap(file, true); }
            else d.PixelsFromBitmap(file, false);

            string studyUid = Uid.From("study", m.PatientKey, m.PatientCreated, m.StudyKey, m.StudyDate);
            d.SopInstance = SopUid(m, file);
            d.Str(8, 5, "CS", "ISO_IR 192");
            d.Str(8, 8, "CS", "DERIVED\\SECONDARY");
            d.Str(8, 0x16, "UI", Uid.SecondaryCapture); d.Str(8, 0x18, "UI", d.SopInstance);
            d.Dates(m.StudyDate, 0x20, 0x30); d.Dates(m.ImageDate, 0x23, 0x33);
            d.Str(8, 0x50, "SH", ""); d.Str(8, 0x60, "CS", modality); d.Str(8, 0x64, "CS", "WSD");
            d.Str(8, 0x70, "LO", ""); d.Str(8, 0x90, "PN", "");
            d.Str(8, 0x1030, "LO", Clean(m.StudyDesc, 64));
            d.Str(8, 0x103E, "LO", modality == "IO" ? "Intraoral X-ray" : modality == "XC" ? "Intraoral camera" : "Imported / other");
            d.Str(0x10, 0x10, "PN", Clean(m.Last, 31) + "^" + Clean(m.First, 31)); d.Str(0x10, 0x20, "LO", Clean(m.PatientId, 64));
            // DS Viewer does not store birth date or sex: leave them empty rather than invent them.
            d.Str(0x10, 0x30, "DA", ""); d.Str(0x10, 0x40, "CS", "");
            d.Str(0x20, 0xD, "UI", studyUid); d.Str(0x20, 0xE, "UI", Uid.From("series", studyUid, modality));
            d.Str(0x20, 0x10, "SH", Clean(m.StudyKey, 16));
            d.Str(0x20, 0x11, "IS", modality == "IO" ? "1" : modality == "XC" ? "2" : "3");
            d.Str(0x20, 0x13, "IS", m.ImageKey); d.Str(0x20, 0x20, "CS", "");
            if (!string.IsNullOrWhiteSpace(m.Comments))
                d.Str(0x20, 0x4000, "LT", m.Comments.Length > 2000 ? m.Comments.Substring(0, 2000) : m.Comments);
            return d;
        }

        void PixelInfo(int rows, int cols, int samples, string photometric)
        {
            US(0x28, 2, samples); Str(0x28, 4, "CS", photometric); if (samples > 1) US(0x28, 6, 0);
            US(0x28, 0x10, rows); US(0x28, 0x11, cols);
            US(0x28, 0x100, 8); US(0x28, 0x101, 8); US(0x28, 0x102, 7); US(0x28, 0x103, 0);
        }
        void MarkLossy() { Str(0x28, 0x2110, "CS", "01"); Str(0x28, 0x2114, "CS", "ISO_10918_1"); }

        // Baseline JPEGs are wrapped untouched, so no quality is lost.
        bool PixelsFromJpeg(byte[] j)
        {
            int p = 2, adobe = -1;
            while (p + 4 < j.Length)
            {
                if (j[p] != 0xFF) return false;
                byte k = j[p + 1];
                if (k == 0xFF) { p++; continue; }
                int len = (j[p + 2] << 8) | j[p + 3];
                if (k == 0xEE && len >= 14 && Encoding.ASCII.GetString(j, p + 4, 5) == "Adobe") adobe = j[p + 15];
                if (k == 0xC0)
                {
                    int bits = j[p + 4], rows = (j[p + 5] << 8) | j[p + 6], cols = (j[p + 7] << 8) | j[p + 8], n = j[p + 9];
                    if (bits != 8 || (n != 1 && n != 3) || rows == 0) return false;
                    PixelInfo(rows, cols, n, n == 1 ? "MONOCHROME2" : adobe == 0 ? "RGB" : "YBR_FULL_422");
                    MarkLossy();
                    var ms = new MemoryStream(); var w = new BinaryWriter(ms);
                    w.Write(0xE000FFFEu); w.Write(0u);                                   // empty offset table
                    int pad = j.Length % 2;
                    w.Write(0xE000FFFEu); w.Write((uint)(j.Length + pad)); w.Write(j); if (pad == 1) w.Write((byte)0);
                    w.Write(0xE0DDFFFEu); w.Write(0u);
                    Put(0x7FE0, 0x10, "OB", ms.ToArray()); Els[0x7FE00010].Encapsulated = true;
                    TransferSyntax = Uid.JpegBaseline; return true;
                }
                if ((k >= 0xC1 && k <= 0xCF && k != 0xC4 && k != 0xC8 && k != 0xCC) || k == 0xDA) return false;
                p += 2 + len;
            }
            return false;
        }
        void PixelsFromBitmap(byte[] file, bool lossy)
        {
            using (var bmp = new Bitmap(new MemoryStream(file)))
            {
                int w = bmp.Width, h = bmp.Height;
                var data = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
                var rgb = new byte[w * h * 3]; var line = new byte[w * 3];
                try
                {
                    for (int y = 0; y < h; y++)
                    {
                        Marshal.Copy(new IntPtr(data.Scan0.ToInt64() + (long)y * data.Stride), line, 0, line.Length);
                        for (int x = 0; x < w; x++)
                        { int o = (y * w + x) * 3; rgb[o] = line[x * 3 + 2]; rgb[o + 1] = line[x * 3 + 1]; rgb[o + 2] = line[x * 3]; }
                    }
                }
                finally { bmp.UnlockBits(data); }
                PixelInfo(h, w, 3, "RGB"); if (lossy) MarkLossy();
                Put(0x7FE0, 0x10, "OB", rgb); TransferSyntax = Uid.ExplicitLE;
            }
        }
        // Keeps only the pixel description and pixels; identity is rebuilt because DS Viewer writes a fixed sex and birth date.
        string PixelsFromDicom(byte[] f)
        {
            string ts = Uid.ExplicitLE, modality = null; int p = 132; bool gotPixels = false;
            while (p + 8 <= f.Length)
            {
                ushort g = BitConverter.ToUInt16(f, p), e = BitConverter.ToUInt16(f, p + 2);
                bool imp = g != 2 && ts == Uid.ImplicitLE; string vr; uint len; int h;
                if (imp) { vr = g == 0x7FE0 ? "OW" : "UN"; len = BitConverter.ToUInt32(f, p + 4); h = 8; }
                else
                {
                    vr = Encoding.ASCII.GetString(f, p + 4, 2);
                    if (Long(vr)) { len = BitConverter.ToUInt32(f, p + 8); h = 12; } else { len = BitConverter.ToUInt16(f, p + 6); h = 8; }
                }
                p += h;
                bool undefined = len == 0xFFFFFFFF;
                if (undefined && !(g == 0x7FE0 && e == 0x10 && ts == Uid.JpegBaseline)) throw new NotSupportedException("DICOM file uses an unsupported structure");
                int n = undefined ? f.Length - p : checked((int)len);
                if (n < 0 || p + n > f.Length) throw new InvalidDataException("DICOM file is damaged or incomplete");
                var v = new byte[n]; Buffer.BlockCopy(f, p, v, 0, n); p += n;
                string s = n < 200 ? Encoding.ASCII.GetString(v).Trim('\0', ' ') : "";
                if (g == 2 && e == 0x10)
                {
                    ts = s;
                    if (ts != Uid.ExplicitLE && ts != Uid.ImplicitLE && ts != Uid.JpegBaseline) throw new NotSupportedException("DICOM compression " + ts + " is not supported");
                }
                else if (g == 8 && e == 0x60 && s != "" && s != "OT") modality = s;
                else if (g == 0x28 && e != 0 && e != 0x301) Put(g, e, imp ? ImpVr(e) : vr, v);
                else if (g == 0x7FE0 && e == 0x10) { Put(g, e, vr, v); Els[0x7FE00010].Encapsulated = undefined; gotPixels = true; break; }
            }
            if (!gotPixels) throw new InvalidDataException("DICOM file contains no image");
            TransferSyntax = ts == Uid.JpegBaseline ? ts : Uid.ExplicitLE; return modality;
        }
        static string ImpVr(ushort e)
        {
            switch (e)
            {
                case 2: case 6: case 0x10: case 0x11: case 0x100: case 0x101: case 0x102: case 0x103: return "US";
                case 4: case 0x2110: case 0x2114: return "CS";
                case 8: return "IS";
                case 0x30: case 0x1050: case 0x1051: case 0x1052: case 0x1053: case 0x2112: return "DS";
                case 0x1054: case 0x1055: return "LO";
                default: return "UN";
            }
        }
    }

    // ---------------------------------------------------------------- DICOM network client (C-ECHO, C-STORE)
    public class DicomRejected : Exception { public DicomRejected(string m) : base(m) { } }

    public sealed class Scu : IDisposable
    {
        TcpClient tcp; NetworkStream s; int maxPdu = 16384; ushort msgId;
        readonly Dictionary<byte, string> accepted = new Dictionary<byte, string>();
        static readonly string[][] Contexts = {
            new[] { Uid.SecondaryCapture, Uid.JpegBaseline }, new[] { Uid.SecondaryCapture, Uid.ExplicitLE },
            new[] { Uid.SecondaryCapture, Uid.ImplicitLE }, new[] { Uid.Verification, Uid.ImplicitLE } };

        static void BE(Stream m, uint v, int n) { for (int i = n - 1; i >= 0; i--) m.WriteByte((byte)(v >> (8 * i))); }
        static void Item(Stream m, byte type, byte[] v) { m.WriteByte(type); m.WriteByte(0); BE(m, (uint)v.Length, 2); m.Write(v, 0, v.Length); }
        static byte[] A(string t) { return Encoding.ASCII.GetBytes(t); }

        public Scu(string host, int port, string called, string calling)
        {
            try
            {
                tcp = new TcpClient();
                var ar = tcp.BeginConnect(host, port, null, null);
                if (!ar.AsyncWaitHandle.WaitOne(10000)) throw new IOException("No answer from " + host + ":" + port + " after 10 seconds");
                tcp.EndConnect(ar);
                s = tcp.GetStream(); s.ReadTimeout = 60000; s.WriteTimeout = 60000;
                var m = new MemoryStream();
                BE(m, 1, 2); BE(m, 0, 2); m.Write(A(called.PadRight(16)), 0, 16); m.Write(A(calling.PadRight(16)), 0, 16); m.Write(new byte[32], 0, 32);
                Item(m, 0x10, A("1.2.840.10008.3.1.1.1"));
                for (int i = 0; i < Contexts.Length; i++)
                {
                    var c = new MemoryStream(); c.WriteByte((byte)(i * 2 + 1)); c.Write(new byte[3], 0, 3);
                    Item(c, 0x30, A(Contexts[i][0])); Item(c, 0x40, A(Contexts[i][1])); Item(m, 0x20, c.ToArray());
                }
                var u = new MemoryStream(); var mx = new MemoryStream(); BE(mx, 16384, 4);
                Item(u, 0x51, mx.ToArray()); Item(u, 0x52, A(Uid.Implementation)); Item(u, 0x55, A("DSVCOMPANION1"));
                Item(m, 0x50, u.ToArray());
                SendPdu(1, m.ToArray());
                byte t; var r = ReadPdu(out t);
                if (t == 3) throw new DicomRejected("The server refused the connection: " + RejectReason(r));
                if (t != 2) throw new DicomRejected("The server closed the connection during setup");
                for (int p = 68; p + 4 <= r.Length; )
                {
                    int len = (r[p + 2] << 8) | r[p + 3];
                    if (r[p] == 0x21 && r[p + 6] == 0) accepted[r[p + 4]] = Contexts[(r[p + 4] - 1) / 2][1];
                    if (r[p] == 0x50)
                        for (int q = p + 4; q + 4 <= p + 4 + len; )
                        {
                            int l2 = (r[q + 2] << 8) | r[q + 3];
                            if (r[q] == 0x51) { uint v = ((uint)r[q + 4] << 24) | ((uint)r[q + 5] << 16) | ((uint)r[q + 6] << 8) | r[q + 7]; maxPdu = v == 0 ? 65536 : (int)Math.Max(1024, Math.Min(v, 131072)); }
                            q += 4 + l2;
                        }
                    p += 4 + len;
                }
            }
            catch { Close(); throw; }
        }
        static string RejectReason(byte[] r)
        {
            if (r.Length >= 4 && r[2] == 1 && r[3] == 7) return "it does not recognise the server AE title you entered.";
            if (r.Length >= 4 && r[2] == 1 && r[3] == 3) return "it does not recognise this computer's AE title. Add it to the server's allowed list.";
            return r.Length >= 4 ? "source " + r[2] + ", reason " + r[3] : "no reason given";
        }
        void SendPdu(byte type, byte[] b)
        { var m = new MemoryStream(); m.WriteByte(type); m.WriteByte(0); BE(m, (uint)b.Length, 4); m.Write(b, 0, b.Length); var a = m.ToArray(); s.Write(a, 0, a.Length); }
        byte[] ReadN(int n)
        { var b = new byte[n]; int o = 0; while (o < n) { int k = s.Read(b, o, n - o); if (k <= 0) throw new IOException("The server closed the connection"); o += k; } return b; }
        byte[] ReadPdu(out byte type)
        {
            var h = ReadN(6); type = h[0]; uint len = ((uint)h[2] << 24) | ((uint)h[3] << 16) | ((uint)h[4] << 8) | h[5];
            if (len > 16 * 1024 * 1024) throw new IOException("Unexpected reply: this may not be a DICOM port");
            return ReadN((int)len);
        }
        void SendData(byte ctx, bool command, byte[] d)
        {
            int chunk = (maxPdu - 6) & ~1, o = 0;
            do
            {
                int n = Math.Min(chunk, d.Length - o); bool last = o + n >= d.Length;
                var m = new MemoryStream(n + 6); BE(m, (uint)(n + 2), 4); m.WriteByte(ctx); m.WriteByte((byte)((command ? 1 : 0) | (last ? 2 : 0))); m.Write(d, o, n);
                SendPdu(4, m.ToArray()); o += n;
            } while (o < d.Length);
        }
        static byte[] Command(Dataset c)
        {
            var body = c.Encode(true); var g = new Dataset(); g.Put(0, 0, "UL", BitConverter.GetBytes((uint)body.Length));
            var h = g.Encode(true); var all = new byte[h.Length + body.Length]; h.CopyTo(all, 0); body.CopyTo(all, h.Length); return all;
        }
        void Response(ushort expected)
        {
            var cmd = new MemoryStream(); bool done = false;
            while (!done)
            {
                byte t; var r = ReadPdu(out t);
                if (t != 4) throw new IOException("The server ended the connection");
                for (int p = 0; p + 6 <= r.Length; )
                {
                    int len = (r[p] << 24) | (r[p + 1] << 16) | (r[p + 2] << 8) | r[p + 3];
                    if (len < 2 || p + 4 + len > r.Length) throw new IOException("Invalid reply from the server");
                    if ((r[p + 5] & 1) == 1) { cmd.Write(r, p + 6, len - 2); if ((r[p + 5] & 2) == 2) done = true; }
                    p += 4 + len;
                }
            }
            var c = cmd.ToArray(); int status = -1, replyTo = -1; string comment = "";
            for (int p = 0; p + 8 <= c.Length; )
            {
                int g = BitConverter.ToUInt16(c, p), e = BitConverter.ToUInt16(c, p + 2), len = BitConverter.ToInt32(c, p + 4);
                if (len < 0 || p + 8 + len > c.Length) throw new IOException("Invalid reply from the server");
                if (g == 0 && e == 0x900) status = BitConverter.ToUInt16(c, p + 8);
                if (g == 0 && e == 0x120) replyTo = BitConverter.ToUInt16(c, p + 8);
                if (g == 0 && e == 0x902) comment = Encoding.ASCII.GetString(c, p + 8, len).Trim('\0', ' ');
                p += 8 + len;
            }
            if (status < 0 || replyTo != expected) throw new IOException("Unexpected reply from the server");
            if (status != 0 && (status & 0xF000) != 0xB000) throw new DicomRejected("Server refused it (status 0x" + status.ToString("X4") + ") " + comment);
        }
        byte Find(string ts, string sop) { foreach (var k in accepted) if (Contexts[(k.Key - 1) / 2][0] == sop && k.Value == ts) return k.Key; return 0; }

        public void Echo()
        {
            byte ctx = Find(Uid.ImplicitLE, Uid.Verification); if (ctx == 0) throw new DicomRejected("Connected, but the server does not accept a connection test (C-ECHO)");
            var c = new Dataset(); msgId++;
            c.Str(0, 2, "UI", Uid.Verification); c.US(0, 0x100, 0x30); c.US(0, 0x110, msgId); c.US(0, 0x800, 0x101);
            SendData(ctx, true, Command(c)); Response(msgId);
        }
        public void Store(ImageRec m, byte[] file)
        {
            var d = Dataset.Build(m, file, false); byte ctx = Find(d.TransferSyntax, Uid.SecondaryCapture); bool imp = false;
            if (ctx == 0)
            {
                if (d.TransferSyntax == Uid.JpegBaseline) d = Dataset.Build(m, file, true);
                if (d.TransferSyntax != Uid.JpegBaseline) { ctx = Find(Uid.ExplicitLE, Uid.SecondaryCapture); if (ctx == 0) { ctx = Find(Uid.ImplicitLE, Uid.SecondaryCapture); imp = true; } }
                if (ctx == 0) throw new DicomRejected("The server does not accept this image type (Secondary Capture)");
            }
            var c = new Dataset(); msgId++;
            c.Str(0, 2, "UI", Uid.SecondaryCapture); c.US(0, 0x100, 1); c.US(0, 0x110, msgId); c.US(0, 0x700, 0); c.US(0, 0x800, 1); c.Str(0, 0x1000, "UI", d.SopInstance);
            SendData(ctx, true, Command(c)); SendData(ctx, false, d.Encode(imp)); Response(msgId);
        }
        void Close() { if (tcp != null) { tcp.Close(); tcp = null; } }
        public void Dispose()
        {
            if (tcp == null) return;
            try { s.ReadTimeout = 3000; SendPdu(5, new byte[4]); byte t; ReadPdu(out t); } catch (Exception) { }
            Close();
        }
    }

    // ---------------------------------------------------------------- Settings, sent list, upload
    public class Settings
    {
        public string Root = "", Host = "", Called = "", Calling = "DSVIEWER"; public int Port = 4242;
        static string Folder { get { return AppDomain.CurrentDomain.BaseDirectory; } }
        public static string FilePath { get { return Path.Combine(Folder, "companion.ini"); } }
        public static string SentPath { get { return Path.Combine(Folder, "sent-images.csv"); } }
        public static Settings Load()
        {
            var s = new Settings(); s.Root = Path.GetFullPath(Path.Combine(Folder, ".."));
            if (File.Exists(FilePath))
                foreach (var l in File.ReadAllLines(FilePath))
                {
                    int i = l.IndexOf('='); if (i < 0) continue; string k = l.Substring(0, i).Trim(), v = l.Substring(i + 1).Trim();
                    if (k == "DSViewerFolder") s.Root = v; else if (k == "Host") s.Host = v; else if (k == "Port") int.TryParse(v, out s.Port);
                    else if (k == "ServerAETitle") s.Called = v; else if (k == "MyAETitle") s.Calling = v;
                }
            return s;
        }
        public void Save()
        { File.WriteAllLines(FilePath, new[] { "DSViewerFolder=" + Root, "Host=" + Host, "Port=" + Port, "ServerAETitle=" + Called, "MyAETitle=" + Calling }); }
        public string Problem()
        {
            if (Host.Trim() == "") return "Enter the server address.";
            if (Port < 1 || Port > 65535) return "Enter a valid port.";
            foreach (var a in new[] { Called, Calling })
            {
                if (a.Trim() == "" || a.Length > 16) return "AE titles must be 1 to 16 characters.";
                foreach (char ch in a) if (ch < 32 || ch > 126 || ch == '\\') return "AE titles can only use plain letters, numbers and symbols.";
            }
            return null;
        }
        public string Destination { get { return Host.Trim().ToLowerInvariant() + ":" + Port + "/" + Called.Trim(); } }
    }

    public class Result { public int Sent, Already, Skipped, Failed; }

    public class Uploader
    {
        readonly Settings cfg; readonly Action<string> log; readonly HashSet<string> sent = new HashSet<string>();
        readonly Dictionary<string, string> uidCache = new Dictionary<string, string>();
        public volatile bool Cancel;
        public Uploader(Settings c, Action<string> l)
        {
            cfg = c; log = l;
            if (File.Exists(Settings.SentPath))
                foreach (var x in File.ReadAllLines(Settings.SentPath)) { var f = x.Split(','); if (f.Length >= 3) sent.Add(f[1] + "|" + f[2]); }
        }
        public void Test() { using (var s = new Scu(cfg.Host.Trim(), cfg.Port, cfg.Called.Trim(), cfg.Calling.Trim())) s.Echo(); }
        static byte[] Read(string p) { using (var f = new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) { var b = new byte[f.Length]; int o = 0, n; while (o < b.Length && (n = f.Read(b, o, b.Length - o)) > 0) o += n; return b; } }
        string CachedUid(ImageRec m)
        {
            var fi = new FileInfo(m.File); string k = m.File + "|" + fi.Length + "|" + fi.LastWriteTimeUtc.Ticks, u;
            if (!uidCache.TryGetValue(k, out u)) uidCache[k] = u = Dataset.SopUid(m, Read(m.File));
            return u;
        }
        public bool IsSent(ImageRec m) { return m.File != null && sent.Contains(cfg.Destination + "|" + CachedUid(m)); }

        // settleSeconds: leave very recent files for the next pass, in case DS Viewer is still writing them.
        public Result Send(List<ImageRec> images, bool resend, int settleSeconds, Action<int, int> progress)
        {
            var r = new Result(); Scu scu = null; int n = 0, dropped = 0;
            try
            {
                foreach (var m in images)
                {
                    if (Cancel) { log("Stopped."); break; }
                    if (progress != null) progress(++n, images.Count);
                    if (m.File == null) { r.Skipped++; continue; }
                    string uid;
                    try
                    {
                        if (settleSeconds > 0 && File.GetLastWriteTimeUtc(m.File) > DateTime.UtcNow.AddSeconds(-settleSeconds)) { r.Skipped++; continue; }
                        if (!resend && IsSent(m)) { r.Already++; continue; }
                    }
                    catch (IOException e) { log(m.Label + ": " + e.Message); r.Failed++; continue; }
                    for (int attempt = 1; ; attempt++)
                    {
                        try
                        {
                            var bytes = Read(m.File); uid = Dataset.SopUid(m, bytes);
                            if (scu == null) scu = new Scu(cfg.Host.Trim(), cfg.Port, cfg.Called.Trim(), cfg.Calling.Trim());
                            scu.Store(m, bytes);
                            File.AppendAllText(Settings.SentPath, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "," + cfg.Destination + "," + uid + "," + m.PatientKey + "-" + m.StudyKey + "-" + m.ImageKey + "\r\n");
                            sent.Add(cfg.Destination + "|" + uid); r.Sent++; dropped = 0; log(m.Label + ": sent"); break;
                        }
                        catch (Exception e)
                        {
                            bool network = e is IOException || e is SocketException;
                            if (network) { if (scu != null) scu.Dispose(); scu = null; }
                            if (network && attempt < 2) continue;
                            r.Failed++; log(m.Label + ": FAILED - " + e.Message);
                            if (network && ++dropped >= 3) { log("Stopping: the server is not answering. Anything not sent will be picked up next time."); return r; }
                            if (scu == null && e is DicomRejected) { log("Stopping: check the server settings."); return r; }
                            break;
                        }
                    }
                }
            }
            finally { if (scu != null) scu.Dispose(); }
            return r;
        }
    }
}
