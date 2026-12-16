"use strict";
// Two PCs and the Umbrel app, all real programs on this machine (Orthanc is the stand-in). Talks to the companions exactly like DS Viewer does.
// node two-pcs.js <dsv-local.exe> <empty work folder>
const net = require("net"), fs = require("fs"), path = require("path"), { spawn } = require("child_process"), http = require("http"), crypto = require("crypto"), assert = require("assert");
const [exe, work] = process.argv.slice(2), app = path.join(__dirname, "../umbrel/dicom-server"), fakeOrthanc = require(path.join(app, "fake-orthanc"));
const WEB = 17947, SYNC = 17785, sleep = ms => new Promise(r => setTimeout(r, ms)); let n = 0; const ok = (c, m) => { assert.ok(c, m); n++; console.log("  ok  " + m); };
const procs = {}; const stop = k => new Promise(r => { const p = procs[k]; if (!p) return r(); delete procs[k]; if (p.exitCode !== null || p.signalCode) return r(); p.once("exit", r); p.kill("SIGKILL"); });
const run = (k, file, args, env) => { const out = fs.openSync(path.join(work, k + ".log"), "a"), p = spawn(file, args, { env: Object.assign({}, process.env, env), stdio: ["ignore", out, out] }); procs[k] = p; };
const jpeg = t => Buffer.concat([Buffer.from([0xff, 0xd8, 0xff, 0xc0, 0, 11, 8, 0, 40, 0, 60, 1, 1, 0x11, 0, 0xff, 0xda, 0, 2]), crypto.createHash("sha512").update(String(t)).digest(), crypto.randomBytes(40000), Buffer.from([0xff, 0xd9])]);
class Viewer { // DS Viewer's side of the protocol
  constructor(port) { this.port = port; }
  talk(port, msg, data, binary) {
    return new Promise((res, rej) => { const s = net.connect(port, "127.0.0.1"); let b = Buffer.alloc(0); s.setTimeout(15000, () => s.destroy(new Error("no answer"))); s.on("error", rej); s.write(JSON.stringify(Object.assign({ version: 2 }, msg)) + "\n"); if (data) s.write(data);
      s.on("data", d => { b = Buffer.concat([b, d]); const i = b.indexOf(10); if (i < 0) return; const r = JSON.parse(b.subarray(0, i)); if (binary && r.success) { if (b.length < i + 1 + r.message.FileSize) return; r.data = b.subarray(i + 1); } s.end("EOF"); res(r); }); });
  }
  async db(command, params) { const r = await this.talk(this.port, { command, params }); if (!r.success) throw new Error(r.message); return r.message; }
  patients(f = "") { return this.db(1, f); }
  async find(no) { return (await this.patients(" AND PatientNo = '" + no + "'"))[0]; }
  studies(p) { return this.db(2, { PatientID: p, params: "" }); }
  images(p, s) { return this.db(3, { PatientID: p, StudyID: s }); }
  async addPatient(no, first, last) { return (await this.db(4, { FirstName: first, LastName: last.replace(/'/g, "''"), PComments: "", PatientNo: no, PinYin: "" })).NewID; }
  async addStudy(p) { return (await this.db(5, { PatientID: p, SAlignment: 18, SComments: "", SDescription: "18 pictures" })).NewID; }
  async addImage(p, s, pos, buf) { const q = { AcquireMode: 1, IArrayPos: pos, IComments: "", ImageType: 2, PatientID: p, StudyID: s, TLocation: "" }, i = (await this.db(6, Object.assign({ OnlyGetNewID: 1 }, q))).NewID; const r = await this.talk(this.port + 1, { command: 2, params: { FileSize: buf.length, ImageType: 2, iid: i, pid: p, sid: s } }, buf); assert.ok(r.success); assert.strictEqual((await this.db(6, Object.assign({ OnlyGetNewID: 0 }, q))).NewID, i); return i; }
  async file(p, s, i) { const r = await this.talk(this.port + 1, { command: 1, params: { ImageType: 2, iid: i, pid: p, sid: s } }, null, true); return r.success ? r.data : null; }
}
const until = async (f, what, ms = 45000) => { const t = Date.now(); for (;;) { let r; try { r = await f(); } catch { r = false; } if (r) return r; if (Date.now() - t > ms) throw new Error("waited too long: " + what); await sleep(100); } };
const web = (m, p, body) => new Promise((res, rej) => { const r = http.request({ port: WEB, method: m, path: p, headers: { "x-requested-with": "jz", "content-type": "application/json" } }, x => { const c = []; x.on("data", d => c.push(d)); x.on("end", () => { try { res(JSON.parse(Buffer.concat(c))); } catch (e) { rej(e); } }); }); r.on("error", rej); r.end(body ? JSON.stringify(body) : undefined); });

(async () => {
  fs.mkdirSync(work, { recursive: true }); const fo = fakeOrthanc(), op = await fo.listen();
  const hub = async () => { run("hub", process.execPath, ["--no-warnings", path.join(app, "server.js")], { PORT: WEB, SYNC_PORT: SYNC, DATA_DIR: path.join(work, "hub"), IMPORT_DIR: path.join(work, "in"), EXPORT_DIR: path.join(work, "out"), NO_WATCH: "1", ORTHANC_URL: "http://127.0.0.1:" + op }); await until(() => web("GET", "/api/sync"), "hub start"); };
  await hub(); const codes = {}; for (const k of ["pc1", "pc2"]) codes[k] = (await web("POST", "/api/sync/devices", { name: k })).code;
  const V = { pc1: new Viewer(17801), pc2: new Viewer(17811) }, A = V.pc1, B = V.pc2;
  const pc = async k => { run(k, exe, ["--data", path.join(work, k), "--port", String(V[k].port), "--start-at", k === "pc2" ? "500" : "1", "--hub", "127.0.0.1:" + SYNC, "--code", codes[k]]); await until(() => V[k].patients(), k + " start"); };
  await pc("pc1"); await pc("pc2");

  console.log("online"); const x1 = jpeg("x1"); let p = await A.addPatient("N1", "Ann", "O'Brien"), s = await A.addStudy(p), i = await A.addImage(p, s, 0, x1), t = Date.now();
  const bp = await until(() => B.find("N1"), "patient on pc2"), bs = (await until(async () => (await B.studies(bp.PatientID)).length && B.studies(bp.PatientID), "study"))[0], bi = (await until(async () => { const l = await B.images(bp.PatientID, bs.StudyID); return l.length && l; }, "image"))[0];
  ok(true, "a new patient with an X-ray reached the other PC in " + ((Date.now() - t) / 1000).toFixed(1) + " s"); ok(bp.LastName === "O'Brien", "apostrophe is right"); ok(Buffer.compare(await B.file(bp.PatientID, bs.StudyID, bi.ImageID), x1) === 0, "the X-ray is identical"); ok(bp.PatientID !== p, "each PC may use different numbers for the same patient");
  await until(() => fo.instances.size === 1, "orthanc"); ok(!fs.readdirSync(path.join(work, "hub/sync/files")).some(d => fs.readdirSync(path.join(work, "hub/sync/files", d)).length), "the Umbrel keeps one copy, in Orthanc");

  console.log("Umbrel off, both PCs keep working"); await stop("hub"); await sleep(500);
  const x2 = jpeg("x2"), x3 = jpeg("x3"); await A.addImage(p, s, 1, x2); await B.addImage(bp.PatientID, bs.StudyID, 1, x3); // same empty frame on both PCs
  await A.db(12, { ImageID: i, IComments: "comment from pc1", TLocation: "0001" + "0".repeat(29), bRecording: 0 }); await sleep(50); await B.db(12, { ImageID: bi.ImageID, IComments: "comment from pc2", TLocation: "", bRecording: 0 });
  await A.addPatient("A-off", "Same", "Name"); await B.addPatient("B-off", "Same", "Name"); await A.db(10, { PatientID: p, FirstName: "Anna", LastName: "O''Brien", PatientNo: "N1", PinYin: "" });
  ok((await A.images(p, s)).length === 2 && (await B.images(bp.PatientID, bs.StudyID)).length === 2, "X-rays were saved on both PCs");
  // pc1 is switched off at the plug while offline
  await stop("pc1"); await pc("pc1"); ok((await A.images(p, s)).length === 2 && !!(await A.find("A-off")), "a PC that loses power while offline keeps its work");

  console.log("Umbrel back"); t = Date.now(); await hub();
  const la = await until(async () => { const l = await A.images(p, s); return l.length === 3 && l; }, "pc1 has 3"), lb = await until(async () => { const l = await B.images(bp.PatientID, bs.StudyID); return l.length === 3 && l; }, "pc2 has 3"); ok(true, "both PCs caught up in " + ((Date.now() - t) / 1000).toFixed(1) + " s");
  ok([la, lb].every(l => l.map(x => x.IArrayPos).sort().join() === "0,1,2"), "two X-rays in the same frame: both visible");
  const at = async (v, P, S, l) => { const o = {}; for (const x of l) o[x.IArrayPos] = crypto.createHash("sha1").update(await v.file(P, S, x.ImageID)).digest("hex"); return JSON.stringify(Object.entries(o).sort()); }; ok(await at(A, p, s, la) === await at(B, bp.PatientID, bs.StudyID, lb), "and in the same places on both PCs");
  await until(async () => (await A.find("B-off")) && (await B.find("A-off")), "offline patients"); ok(true, "patients made offline are on both PCs");
  await until(async () => (await A.images(p, s)).find(x => x.ImageID === i).IComments === "comment from pc2", "newest comment"); ok((await B.find("N1")).FirstName === "Anna", "the newest comment is used; the rename arrived");
  let o = await web("GET", "/api/sync"); ok(o.conflicts.some(c => c.field === "IComments" && c.kept === "comment from pc2" && c.other === "comment from pc1"), "the other comment is listed for the owner"); ok(o.duplicates.length === 1 && o.duplicates[0].reason === "same name", "the two 'Same Name' patients are listed as a possible duplicate");
  const [u1, u2] = o.duplicates[0].patients.map(x => x.uid); await web("POST", "/api/sync/merge", { from: u2, to: u1 }); await until(async () => (await A.patients(" AND LastName = 'Name'")).length === 1 && (await B.patients(" AND LastName = 'Name'")).length === 1, "merge"); ok(true, "merging them on the Umbrel reached both PCs");

  console.log("deleting"); await B.db(9, { ImageID: lb.find(x => x.IArrayPos === 0).ImageID }); await until(async () => (await A.images(p, s)).length === 2, "deletion"); ok(true, "a deleted X-ray disappears on the other PC"); await until(() => fo.instances.size === 2, "orthanc delete"); o = await web("GET", "/api/sync/bin"); ok(o.items.some(x => x.kind === "image"), "and waits in the bin"); await web("POST", "/api/sync/restore", { uid: o.items.find(x => x.kind === "image").uid }); await until(async () => (await A.images(p, s)).length === 3 && (await B.images(bp.PatientID, bs.StudyID)).length === 3, "restore"); ok(true, "restoring works");
  await stop("hub"); await B.db(7, { PatientID: bp.PatientID }); await A.addImage(p, await A.addStudy(p), 0, jpeg("x5")); await hub(); await until(async () => (await B.find("N1")) && (await B.studies((await B.find("N1")).PatientID)).length === 2, "patient back"); ok(!!(await A.find("N1")), "deleted on one PC, new X-ray on the other: the patient is kept");

  console.log("a full study"); const fp = await A.addPatient("FULL", "Full", "Study"), fs1 = await A.addStudy(fp); for (let k = 0; k < 10; k++) await A.addImage(fp, fs1, k, jpeg("f" + k)); const gp = await until(() => B.find("FULL"), "full"), gs = (await until(async () => { const l = await B.studies(gp.PatientID); return l.length && l; }, "full study"))[0].StudyID; await until(async () => (await B.images(gp.PatientID, gs)).length === 10, "ten");
  await stop("hub"); for (let k = 10; k < 18; k++) { await A.addImage(fp, fs1, k, jpeg("a" + k)); await B.addImage(gp.PatientID, gs, k, jpeg("b" + k)); } await hub();
  for (const [v, P, S] of [[A, fp, fs1], [B, gp.PatientID, gs]]) { await until(async () => { const l = await v.studies(P); if (l.length !== 2) return false; const c = []; for (const z of l) c.push((await v.images(P, z.StudyID)).length); return c.sort((a, b) => a - b).join() === "8,18"; }, "overflow"); const all = []; for (const z of await v.studies(P)) { const l = await v.images(P, z.StudyID); assert.ok(l.every(x => x.IArrayPos >= 0 && x.IArrayPos < 18) && new Set(l.map(x => x.IArrayPos)).size === l.length); all.push(...l); } ok(all.length === 26, "18 frames filled on both PCs while apart: all 26 X-rays are there, 8 in an extra study"); }

  console.log("a new PC, and a bigger load"); const many = []; for (let k = 0; k < 60; k++) { const q = await A.addPatient("L" + k, "First" + k, "Last" + k), z = await A.addStudy(q); await A.addImage(q, z, 0, jpeg("L" + k)); many.push(q); }
  codes.pc3 = (await web("POST", "/api/sync/devices", { name: "pc3" })).code; V.pc3 = new Viewer(17821); t = Date.now(); await pc("pc3"); await until(async () => { const l = await V.pc3.patients(" AND PatientNo = 'L0'"); if (!l.length) return false; const z = await V.pc3.studies(l[0].PatientID); return z.length && (await V.pc3.images(l[0].PatientID, z[0].StudyID)).length; }, "pc3"); ok((await V.pc3.db(15, "")).count === (await A.db(15, "")).count, "a third PC received the full copy in " + ((Date.now() - t) / 1000).toFixed(1) + " s");
  console.log("the Umbrel loses its data"); await until(async () => (await web("GET", "/api/sync")).waiting === 0, "feed"); const full = await web("GET", "/api/sync"); for (const k of ["hub", "pc3"]) await stop(k); await sleep(300); fs.rmSync(path.join(work, "hub/sync/sync.db"), { force: true }); for (const e of ["-wal", "-shm"]) fs.rmSync(path.join(work, "hub/sync/sync.db" + e), { force: true }); fo.instances.clear(); await hub();
  for (const k of ["pc1", "pc2"]) { codes[k] = (await web("POST", "/api/sync/devices", { name: k })).code; await stop(k); await pc(k); }
  await until(async () => { const z = await web("GET", "/api/sync"); return z.patients === full.patients && z.images === full.images && z.missing === 0 && z.waiting === 0; }, "refill", 90000); o = await web("GET", "/api/sync"); ok(o.images >= 64 && fo.instances.size === o.images && o.conflicts.length === 0, "the PCs filled the empty Umbrel again: " + o.patients + " patients, " + o.images + " X-rays");
  console.log("PASSED " + n + " checks");
})().then(() => 0, e => { console.error("FAILED", e); return 1; }).then(async c => { for (const k of Object.keys(procs)) await stop(k); process.exit(c); });
