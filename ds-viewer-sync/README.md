# DS Viewer Sync

Keeps DS Viewer (Handy Dentist) on several PCs in step through one server: the DICOM Server app on an Umbrel, or one of the PCs. Every PC has a full copy, so X-rays can be taken while the server or the network is down.

`DS Viewer <-> DS Viewer Sync on the same PC <-> server <-> the other PCs`

## Install

- Download **[DS Viewer Sync Setup.exe](download/DS%20Viewer%20Sync%20Setup.exe)** on a PC that already has DS Viewer, and run it. No administrator rights needed. Run a newer one to update. Remove it under Windows Settings > Apps; the synced database stays.
- The installer is not signed, so Windows may warn about an unknown publisher.
- The complete setup for a new PC is not here on purpose: it holds the vendor's software, the calibration files and the registration.

## Set up a PC

With an Umbrel, its DICOM Server app must be version 1.1.0 or later. Editing on the DS Viewer page needs 1.3.0.

1. On the server open the **PC Sync** page and choose **Add a PC**. You get an address and a code.
2. On the PC close DS Viewer and open **DS Viewer Sync** (Start menu, or it opens after the installer).
3. Under **Server**, enter the address and code and click **Link**. The program says whether the server accepted the link. A code that is refused changes nothing.
4. Under **DS Viewer**, click **Copy and switch over**. It copies DS Viewer's own database and images (they are only read), compares every file with the original, and switches DS Viewer only when everything is right. This needs about as much free disk space as the `Images` folder.
5. Open DS Viewer.

**Copy only** copies without switching, for example from another DS Viewer folder. Set the folder back to this PC's DS Viewer afterwards. Copy and switch in one go: changes made in the old database to records that were already copied are not picked up later.

Do one PC first and wait for "Everything is in step" before adding the next.

**Back to its own database** undoes the switch. Anything added after it is not in DS Viewer's own database.

## Use a PC as the server

Under **Server**, choose **This PC is the server**. The other PCs then link to this PC's address.

- The first time, it downloads one part (Node.js, about 87 MB) from nodejs.org and checks it. Windows asks permission to let the other PCs in on port 7785, on the local network only.
- The PC must be on, with somebody signed in. While it is off, the other PCs keep working and catch up later.
- Images are stored twice on this PC: DS Viewer's copy and the server's copy.
- Its PC Sync page opens only on the server PC itself, from the button in DS Viewer Sync.
- It does not receive images from other imaging software. The DICOM Server app on the Umbrel does.
- In the router, reserve this PC's address so it does not change. A virtual PC needs "bridged" networking, or the other PCs cannot reach it.

## Edit on the server

The **DS Viewer** page of the server shows each study in its frames.

- **Edit** changes a patient, study or image. Tap an empty frame to add a photo.
- **Adjust images**: select one or more images, then rotate, flip, invert, or change brightness, contrast, midtones and sharpness. The original is always kept. **Original** puts it back. Mirrored images are marked on this page, but not in DS Viewer on the PCs.
- Deleted patients, studies and images go to the **Recycle bin** on the server, also when they were deleted in DS Viewer on a PC.
- Merging two records of one person keeps the oldest record. The studies of the newer one move to it.

## Updates

DS Viewer Sync looks for a new version in github.com/joolay/windows-apps every 6 hours and installs it when DS Viewer and its own window are closed and everything is in step. Only versions signed with the owner's key are accepted. Switch it off under **Updates**, where you can also go back to the previous version.

## Good to know

- DS Viewer cannot open while DS Viewer Sync is not running. Keep **Start with Windows** ticked.
- When no study is open, DS Viewer is refreshed by itself after a change on another PC. When the open patient changed, a message offers to refresh.
- **New patients**: when a new patient comes from the server, DS Viewer is refreshed by itself, also with a study open (after 10 seconds without mouse or keyboard). It waits while an X-ray or photo is being taken, while a DS Viewer window with details is open and while a comment is being typed.
- Two PCs changed the same detail: the newest is used and the other is listed under PC Sync. A deletion never removes work the deleting PC had not seen.
- If two PCs fill the same study while apart, pictures that do not fit go to an extra study named "Extra images: the study was full". DS Viewer crashes when a study has more pictures than frames.
- DS Viewer's editor deletes the original when you choose **Overwrite**. The original can be put back from the Recycle bin on the server.
- DS Viewer handles at most 65 535 patients and 65 535 studies. A warning appears from 60 000.
- Syncing is not a backup: mistakes sync too. Keep backups of the server.
- Patient data is in `C:\ProgramData\DS Viewer Sync`. The connection to the server is encrypted, but the files on the PC are not: turn on disk encryption.

## Storage and safety

- **Space:** **Storage** shows every suitable drive, its free space, and on which one the database is. Below 10 GB it warns, here and on the PC Sync page.
- **Move database** copies everything to another drive inside the PC, checks every file, switches, and starts again from there. The old copy stays until you click **Delete the old copy**. Never move the folder by hand. If the new drive is missing, the program waits for it and does not start with an empty database.
- **Files** are named after their contents, so a damaged file can never overwrite a good one. Each file is checked when it is opened, before it is sent, after it arrives, and about once a month. A damaged one is set aside in `damaged` and a good copy is fetched from the server or another PC.
- **Database backups** are made and checked daily, seven are kept, in the database folder. A damaged database is replaced by the newest good backup at the next start, and newer work comes back from the server.
- **Backup place** adds a second backup on another drive or a network folder: the daily database copies (thirty are kept) and, if ticked, every image. Damaged images are repaired from it. **Restore** rebuilds an empty PC from it.
- **Archive** moves patients without activity for 10 years or more into a zip file on a USB drive. The file is read back and checked first. Then the images leave the PCs, and 30 days later the server. The names stay searchable under PC Sync > Archive, which also says which file holds them. **Archive > Open an archive file** brings patients back. The pictures in the file open on any computer.
  - The file is not encrypted. Lock the drive away and keep a second copy.
  - New work on an archived patient brings the patient back by itself.
  - A second backup with images keeps its copies of archived images.
- **Archive > Possible duplicates** lists records with the same name or number, and names that differ by a few letters (the server compares them). Both are shown with their X-rays; merge them or say that they are different people. A merge can be undone. Nothing is merged by itself. Needs DICOM Server 1.7.0.
- **Archive > Patients without images** lists everyone without an X-ray or photo and clears the ones you tick. Patients added in the last 14 days, with a comment, or with images in the recycle bin are not ticked by themselves. Cleared patients go to the recycle bin on the server. The PC Sync page has the same list (DICOM Server 1.6.0).
- **What this cannot save:** an image that was damaged before it had reached the server, changes that had not been sent when the database file itself was destroyed, or a drive that fails completely before its work was sent.

## Not tested yet

The complete setup on a new PC; a real sensor, plate scanner or camera; videos and voice notes; two real PCs; a PC as the server with a second real PC; a large database.

## Older tools

`DSV Companion.exe` and `dsv-send.exe` send images one way to any DICOM server. **Do not use them together with PC Sync on the same server**: each image would be stored twice.

## For developers

- `build.ps1` builds everything with the compiler included in Windows; `installer\build.ps1` then makes the installer in `dist`.
- The server side is in github.com/joolay/umbrel-apps (`src/dicom-server`, `joolay-dicom-server`).
- Tests need Node 22, the `yauzl` package and a copy of `src/dicom-server` at `umbrel\dicom-server`: `node tests\two-pcs.js tests\bin\dsv-local.exe <empty folder>` and `node tests\damage.js tests\bin\dsv-local.exe <empty folder> <DS Viewer test folder>`.
- `build.ps1` also packs the server for a PC into the program: copy `src/dicom-server` to `umbrel\dicom-server` and run `npm ci` there first. `tests\server-pc.js` and `tests\update.js` test the server PC and the updates. `tests\refresh.js` tests the refresh with a stand-in DS Viewer.
- `installer\release.ps1` signs `update.json` with the owner's key, which is not in this repository. Upload the installer first, then `update.json`.
