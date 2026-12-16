# Makes "DS Viewer Sync Setup.exe" in ..\dist. Run ..\build.ps1 first.
# The complete setup (DS Viewer, driver, calibration, registration) is not in this repository: it holds private and vendor files.
$ErrorActionPreference = 'Stop'; $csc = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'; $root = Split-Path $PSScriptRoot; $dist = Join-Path $root 'dist'
New-Item -ItemType Directory -Force $dist | Out-Null
& $csc /nologo /optimize+ /platform:x64 /target:winexe "/win32icon:$root\src\app.ico" /r:System.Drawing.dll /r:System.Windows.Forms.dll "/out:$dist\DS Viewer Sync Setup.exe" "/resource:$root\DS Viewer Sync.exe,app" "$PSScriptRoot\Setup.cs"; exit $LASTEXITCODE