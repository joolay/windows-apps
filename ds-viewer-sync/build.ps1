# Builds all programs with the C# compiler included in Windows.
$csc = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$src = Join-Path $PSScriptRoot 'src'
$common = '/nologo', '/optimize+', '/platform:x64', '/r:System.Numerics.dll', '/r:System.Drawing.dll', '/r:System.Windows.Forms.dll', '/r:System.IO.Compression.dll'
& $csc $common /target:winexe "/out:$PSScriptRoot\DSV Companion.exe" "$src\Core.cs" "$src\Gui.cs"
if ($LASTEXITCODE) { exit 1 }
& $csc $common /target:exe "/out:$PSScriptRoot\dsv-send.exe" "$src\Core.cs" "$src\Cli.cs"
if ($LASTEXITCODE) { exit 1 }
$sync = "$src\Core.cs", "$src\Store.cs", "$src\DsServer.cs", "$src\SyncClient.cs", "$src\Care.cs", "$src\Outside.cs", "$src\Archive.cs"
& $csc $common /target:winexe /r:System.Web.Extensions.dll /r:System.Security.dll "/out:$PSScriptRoot\DS Viewer Sync.exe" $sync "$src\Refresher.cs" "$src\Look.cs" "$src\ArchiveForm.cs" "$src\Tray.cs"
if ($LASTEXITCODE) { exit 1 }
# console form of the same engine, used by tests\two-pcs.js
New-Item -ItemType Directory -Force "$PSScriptRoot\tests\bin" | Out-Null
& $csc $common /target:exe /r:System.Web.Extensions.dll "/out:$PSScriptRoot\tests\bin\dsv-local.exe" $sync "$src\Sync.Main.cs"
exit $LASTEXITCODE
