# Builds all programs with the C# compiler included in Windows.
$csc = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$src = Join-Path $PSScriptRoot 'src'
$common = '/nologo', '/optimize+', '/platform:x64', '/r:System.Numerics.dll', '/r:System.Drawing.dll', '/r:System.Windows.Forms.dll', '/r:System.IO.Compression.dll'
& $csc $common /target:winexe "/out:$PSScriptRoot\DSV Companion.exe" "$src\Core.cs" "$src\Gui.cs"
if ($LASTEXITCODE) { exit 1 }
& $csc $common /target:exe "/out:$PSScriptRoot\dsv-send.exe" "$src\Core.cs" "$src\Cli.cs"
if ($LASTEXITCODE) { exit 1 }
# the server for a PC that is chosen to be one travels inside the program (its own files only, no patient data)
$hub = "$PSScriptRoot\umbrel\dicom-server"; $zip = "$PSScriptRoot\tests\bin\server.zip"; New-Item -ItemType Directory -Force "$PSScriptRoot\tests\bin" | Out-Null; if (Test-Path $zip) { Remove-Item $zip }
if (-not (Test-Path "$hub\node_modules\yauzl")) { throw 'Run npm ci in umbrel\dicom-server first.' }
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem; $z = [IO.Compression.ZipFile]::Open($zip, 'Create')
$list = @(Get-ChildItem $hub -File | Where-Object { $_.Name -match '\.(js|py)$|^package\.json$' -and $_.Name -notmatch '^(test-|fake-)' }) + @(Get-ChildItem "$hub\public", "$hub\node_modules\yauzl", "$hub\node_modules\pend" -File -Recurse)
foreach ($f in $list) { [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($z, $f.FullName, $f.FullName.Substring($hub.Length + 1).Replace('\', '/')) }; $z.Dispose()
$sync = "$src\Core.cs", "$src\Store.cs", "$src\DsServer.cs", "$src\SyncClient.cs", "$src\Care.cs", "$src\Outside.cs", "$src\Archive.cs"
& $csc $common /target:winexe /r:System.Web.Extensions.dll /r:System.Security.dll "/out:$PSScriptRoot\DS Viewer Sync.exe" "/win32icon:$src\app.ico" "/resource:$src\app.ico,icon" "/resource:$zip,server" $sync "$src\Refresher.cs" "$src\Look.cs" "$src\Drives.cs" "$src\Updater.cs" "$src\UpdateKey.cs" "$src\HubHost.cs" "$src\ArchiveForm.cs" "$src\BlankForm.cs" "$src\DoublesForm.cs" "$src\Tray.cs"
if ($LASTEXITCODE) { exit 1 }
# console form of the same engine, used by tests\two-pcs.js
New-Item -ItemType Directory -Force "$PSScriptRoot\tests\bin" | Out-Null
& $csc $common /target:exe /r:System.Web.Extensions.dll "/out:$PSScriptRoot\tests\bin\dsv-local.exe" $sync "$src\Sync.Main.cs"
exit $LASTEXITCODE
