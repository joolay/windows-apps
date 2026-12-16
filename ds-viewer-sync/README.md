# DS Viewer Sync

Keeps DS Viewer (Handy Dentist) on several PCs in step through the DICOM Server app on the Umbrel. Every PC has a full copy, so X-rays can be taken while the Umbrel or the network is down.

`DS Viewer <-> DS Viewer Sync on the same PC <-> Umbrel <-> the other PCs`

## Install

- Download **[DS Viewer Sync Setup.exe](download/DS%20Viewer%20Sync%20Setup.exe)** on a PC that already has DS Viewer, and run it. No administrator rights needed. Run a newer one to update. Remove it under Windows Settings > Apps; the synced database stays.
- The installer is not signed, so Windows may warn about an unknown publisher.
- The complete setup for a new PC is not here on purpose: it holds the vendor's software, the calibration files and the registration.

## Set up a PC

The DICOM Server app on the Umbrel must be version 1.1.0 or later.

1. On the Umbrel open **DICOM Server > PC Sync > Add a PC**. You get an address and a code.
2. On the PC close DS Viewer and open **DS Viewer Sync** (Start menu, or it opens after the installer).
3. Under **Umbrel**, enter the address and code and click **Link**.
4. Under **DS Viewer**, click **Copy and switch over**. It copies DS Viewer's own database and images (they are only read), compares every file with the original, and switches DS Viewer only when everything is right. This needs about as much free disk space as the `Images` folder.
5. Open DS Viewer.

**Copy only** copies without switching, for example from another DS Viewer folder. Set the folder back to this PC's DS Viewer afterwards. Copy and switch in one go: changes made in the old database to records that were already copied are not picked up later.

Do one PC first and wait for "Everything is in step" before adding the next.

**Back to its own database** undoes the switch. Anything added after it is not in DS Viewer's own database.

## Good to know

- DS Viewer cannot open while DS Viewer Sync is not running. Keep **Start with Windows** ticked.
- When no study is open, DS Viewer is refreshed by itself after a change on another PC. When the open patient changed, a message offers to refresh.
- Two PCs changed the same detail: the newest is used and the other is listed under PC Sync. A deletion never removes work the deleting PC had not seen.
- If two PCs fill the same study while apart, pictures that do not fit go to an extra study named "Extra images: the study was full". DS Viewer crashes when a study has more pictures than frames.
- DS Viewer's editor deletes the original when you choose **Overwrite**. The original can be put back under PC Sync > Deleted in DS Viewer.
- DS Viewer handles at most 65 535 patients and 65 535 studies. A warning appears from 60 000.
- Syncing is not a backup: mistakes sync too. Keep Umbrel backups.
- Patient data is in `C:\ProgramData\DS Viewer Sync`. The connection to the Umbrel is encrypted, but the files on the PC are not: turn on disk encryption.

## Storage and safety

- **Space:** **Storage** shows the size of the database and the free space. Below 10 GB it warns, here and on the PC Sync page.
- **Move database** copies everything to another drive inside the PC, checks every file, switches, and starts again from there. The old copy stays until you click **Delete the old copy**. Never move the folder by hand. If the new drive is missing, the program waits for it and does not start with an empty database.
- **Files** are named after their contents, so a damaged file can never overwrite a good one. Each file is checked when it is opened, before it is sent, after it arrives, and about once a month. A damaged one is set aside in `damaged` and a good copy is fetched from the Umbrel or another PC.
- **Database backups** are made and checked daily, seven are kept, in the database folder. A damaged database is replaced by the newest good backup at the next start, and newer work comes back from the Umbrel.
- **Backup place** adds a second backup on another drive or a network folder: the daily database copies (thirty are kept) and, if ticked, every image. Damaged images are repaired from it. **Restore** rebuilds an empty PC from it.
- **Archive** moves patients without activity for 10 years or more into a zip file on a USB drive. The file is read back and checked first. Then the images leave the PCs, and 30 days later the Umbrel. The names stay searchable under PC Sync > Archive, which also says which file holds them. **Archive > Open an archive file** brings patients back. The pictures in the file open on any computer.
  - The file is not encrypted. Lock the drive away and keep a second copy.
  - New work on an archived patient brings the patient back by itself.
  - A second backup with images keeps its copies of archived images.
- **What this cannot save:** an image that was damaged before it had reached the Umbrel, changes that had not been sent when the database file itself was destroyed, or a drive that fails completely before its work was sent.

## Not tested yet

The complete setup on a new PC; a real sensor, plate scanner or camera; videos and voice notes; a real Umbrel and two real PCs; a large database.

## Older tools

`DSV Companion.exe` and `dsv-send.exe` send images one way to any DICOM server. **Do not use them together with PC Sync on the same server**: each image would be stored twice.

## For developers

- `build.ps1` builds everything with the compiler included in Windows; `installer\build.ps1` then makes the installer in `dist`.
- The server side is in github.com/joolay/umbrel-apps (`src/dicom-server`, `joolay-dicom-server`).
- Tests need Node 22, the `yauzl` package and a copy of `src/dicom-server` at `umbrel\dicom-server`: `node tests\two-pcs.js tests\bin\dsv-local.exe <empty folder>` and `node tests\damage.js tests\bin\dsv-local.exe <empty folder> <DS Viewer test folder>`.
